using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using DP.Vision.Algorithms;
using OpenCvSharp;

namespace DP.Vision.OpenCv;

/// <summary>
/// OpenCV 一维码读取（<c>opencv.barcode</c>）：Code 128、Code 39、EAN-13/UPC-A、EAN-8、ITF，任意角度。
/// 设计要点（与 HALCON <c>find_bar_code</c> 的差异）：
/// <list type="bullet">
/// <item>OpenCvSharp 4.10 没有封装 OpenCV 的 BarcodeDetector（且它只支持 EAN/UPC），因此定位用结构张量：全分辨率 Sobel 梯度，
/// 每 4×4 像素用 INTER_AREA 求平均（正好是盒式积分，按 512 行分带计算，16MP 只占约 40MB），再 5×5 平滑；
/// 梯度一致度 ≥0.75 且能量足够的区域就是条码，其主梯度方向就是扫描方向。</item>
/// <item>沿扫描方向用一次 warpAffine 把候选区重采样成水平条带，取多条扫描线（每条平均 3 行抑制噪声），
/// 交给与引擎无关的 <see cref="LinearBarcodeDecoder"/> 解码；带校验位的码一条扫描线读出即可，Code 39/ITF 须两条一致。</item>
/// <item>结构张量没有候选或候选都读不出时，再对整个范围做水平、竖直扫描兜底（范围紧贴码时张量窗口可能不够）。</item>
/// <item>OpenCV 以像素中心为整数坐标，中立几何用像素边界坐标：重采样矩阵与输出定位点都做 0.5 换算。</item>
/// </list>
/// 掩码模式把掩码外像素涂白再读，与 QR 读码一致。定位点为码的四个角（条的两端 × 首末条）。
/// </summary>
public sealed class OpenCvLinearBarcodeReader : IMaskedBarcodeReader
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "opencv.barcode";

    /// <inheritdoc/>
    public BarcodeReadResult Read(IImageSource frame, PixelBounds bounds, CancellationToken token = default)
    {
        using var search = LinearSearchImage.Create(frame, bounds, null, token);
        return new BarcodeReadResult(LinearSymbolLocator.Find(search, token).Select(s => s.Observation));
    }

    /// <inheritdoc/>
    public BarcodeReadResult Read(IImageSource frame, PixelBounds bounds, RegionGeometry regionMask, CancellationToken token = default)
    {
        if (regionMask == null) throw new ArgumentNullException(nameof(regionMask));
        using var search = LinearSearchImage.Create(frame, bounds, regionMask, token);
        return new BarcodeReadResult(LinearSymbolLocator.Find(search, token).Select(s => s.Observation));
    }
}

/// <summary>读码用的搜索图：范围内的灰度（借用或掩码副本）。</summary>
internal sealed class LinearSearchImage : IDisposable
{
    private readonly Mat _gray, _view;
    private readonly Mat? _masked;

    private LinearSearchImage(Mat gray, Mat view, Mat? masked, PixelBounds bounds)
    {
        _gray = gray; _view = view; _masked = masked; Bounds = bounds;
    }

    /// <summary>原图搜索范围。</summary>
    public PixelBounds Bounds { get; }
    /// <summary>范围内灰度，只读。</summary>
    public Mat Image => _masked ?? _view;

    public static LinearSearchImage Create(IImageSource frame, PixelBounds bounds, RegionGeometry? mask, CancellationToken token)
    {
        if (frame == null) throw new ArgumentNullException(nameof(frame));
        if (!bounds.Fits(frame)) throw new ArgumentException("Barcode ROI outside image.");
        token.ThrowIfCancellationRequested();
        if (frame.Info.Layout != EPixelLayout.Gray8 && frame.Info.Layout != EPixelLayout.Bgr24)
            throw new NotSupportedException("Reader supports Gray8 and Bgr24.");
        if (mask != null && (mask.AreaPixels == 0 || mask.Runs.Any(r =>
            r.Row < 0 || r.Row >= frame.Info.Height || r.Start < 0 || r.EndExclusive > frame.Info.Width)))
            throw new ArgumentException("Mask must be nonempty and inside the original image.", nameof(mask));
        var gray = CvPixels.Gray(frame);
        Mat? view = null, masked = null;
        try
        {
            view = new Mat(gray, CvPixels.Rect(bounds));
            if (mask != null) masked = Masked(view, bounds, mask);
            return new LinearSearchImage(gray, view, masked, bounds);
        }
        catch
        {
            masked?.Dispose(); view?.Dispose(); gray.Dispose();
            throw;
        }
    }

    /// <summary>复制搜索范围并把掩码外像素设为白色（借用的原图只读）；掩码与范围不相交时报错。</summary>
    private static Mat Masked(Mat view, PixelBounds bounds, RegionGeometry mask)
    {
        var work = new Mat(view.Rows, view.Cols, MatType.CV_8UC1, Scalar.All(255));
        try
        {
            using var inside = new Mat(view.Rows, view.Cols, MatType.CV_8UC1, Scalar.All(0));
            bool intersects = false;
            foreach (var run in mask.Runs)
            {
                int y = run.Row - bounds.Y;
                if (y < 0 || y >= bounds.Height) continue;
                int start = Math.Max(run.Start, bounds.X) - bounds.X, end = Math.Min(run.EndExclusive, bounds.X + bounds.Width) - bounds.X;
                if (end <= start) continue;
                using var row = inside.Row(y);
                using var span = row.ColRange(start, end);
                span.SetTo(Scalar.All(255));
                intersects = true;
            }
            if (!intersects) throw new ArgumentException("Mask and search bounds do not intersect.", nameof(mask));
            view.CopyTo(work, inside);
            return work;
        }
        catch { work.Dispose(); throw; }
    }

    public void Dispose()
    {
        _masked?.Dispose(); _view.Dispose(); _gray.Dispose();
    }
}

/// <summary>定位到并读出的一维码，及其在搜索图中的条带几何（像素边界坐标，相对搜索范围左上角）。</summary>
internal sealed class LinearSymbol
{
    public LinearSymbol(BarcodeObservation observation, PointD origin, PointD u, PointD v, double start, double end, double top, double bottom, double module, int votes)
    {
        Observation = observation; Origin = origin; U = u; V = v; Start = start; End = end; Top = top; Bottom = bottom; Module = module; Votes = votes;
    }

    public BarcodeObservation Observation { get; }
    /// <summary>条带原点。</summary>
    public PointD Origin { get; }
    /// <summary>扫描方向（垂直于条）。</summary>
    public PointD U { get; }
    /// <summary>条的方向。</summary>
    public PointD V { get; }
    /// <summary>首条前沿、末条后沿沿 U 的位置。</summary>
    public double Start { get; }
    public double End { get; }
    /// <summary>条高范围沿 V 的位置。</summary>
    public double Top { get; }
    public double Bottom { get; }
    /// <summary>模块宽度（像素）。</summary>
    public double Module { get; }
    public int Votes { get; }

    /// <summary>条带坐标 (s, t) 换算到搜索图坐标。</summary>
    public PointD At(double s, double t) => new(Origin.X + s * U.X + t * V.X, Origin.Y + s * U.Y + t * V.Y);
}

/// <summary>结构张量定位 + 条带扫描线解码。</summary>
internal static class LinearSymbolLocator
{
    private const double Coherence = .75, RegionCoherence = .6, MinimumEnergy = 250;

    public static IReadOnlyList<LinearSymbol> Find(LinearSearchImage search, CancellationToken token)
    {
        var image = search.Image;
        var found = new List<LinearSymbol>();
        foreach (var candidate in Candidates(image, token))
        {
            token.ThrowIfCancellationRequested();
            found.AddRange(Scan(image, search.Bounds, candidate, token));
        }
        if (found.Count == 0)
        {
            int w = image.Cols, h = image.Rows;
            found.AddRange(Scan(image, search.Bounds, new Candidate(new PointD(0, 0), new PointD(1, 0), new PointD(0, 1), w, h), token));
            found.AddRange(Scan(image, search.Bounds, new Candidate(new PointD(0, 0), new PointD(0, 1), new PointD(1, 0), h, w), token));
        }
        // 同一码可能被多个候选读出：同码制同内容且中心相近时保留票数多的。
        var kept = new List<LinearSymbol>();
        foreach (var symbol in found.OrderByDescending(s => s.Votes))
        {
            var c = symbol.Observation.Location!.Value;
            double reach = (symbol.End - symbol.Start) / 2;
            if (kept.Any(k => k.Observation.Format == symbol.Observation.Format && k.Observation.Text == symbol.Observation.Text
                && Distance(k.Observation.Location!.Value, c) < Math.Max(reach, (k.End - k.Start) / 2))) continue;
            kept.Add(symbol);
        }
        return kept;
    }

    private static double Distance(PointD a, PointD b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    internal readonly struct Candidate
    {
        public Candidate(PointD origin, PointD u, PointD v, double length, double height) { Origin = origin; U = u; V = v; Length = length; Height = height; }
        public PointD Origin { get; }
        public PointD U { get; }
        public PointD V { get; }
        public double Length { get; }
        public double Height { get; }
    }

    /// <summary>结构张量候选区：梯度方向一致且能量足够的连通区域，按其主方向给出条带。</summary>
    internal static IReadOnlyList<Candidate> Candidates(Mat image, CancellationToken token)
    {
        int width = image.Cols, height = image.Rows;
        int d = Math.Min(width, height) >= 128 ? 4 : 2;
        int cw = width / d, ch = height / d;
        if (cw < 4 || ch < 3) return Array.Empty<Candidate>();
        using var jxx = new Mat(ch, cw, MatType.CV_32FC1);
        using var jyy = new Mat(ch, cw, MatType.CV_32FC1);
        using var jxy = new Mat(ch, cw, MatType.CV_32FC1);
        int band = d * Math.Max(1, 512 / d);
        using (var gx = new Mat())
        using (var gy = new Mat())
        using (var product = new Mat())
            for (int y0 = 0; y0 < ch * d; y0 += band)
            {
                token.ThrowIfCancellationRequested();
                int rows = Math.Min(band, ch * d - y0);
                int top = Math.Max(0, y0 - 1), bottom = Math.Min(height, y0 + rows + 1);
                using var extended = new Mat(image, new Rect(0, top, width, bottom - top));
                Cv2.Sobel(extended, gx, MatType.CV_32F, 1, 0, 3);
                Cv2.Sobel(extended, gy, MatType.CV_32F, 0, 1, 3);
                var inner = new Rect(0, y0 - top, cw * d, rows);
                using var ix = new Mat(gx, inner);
                using var iy = new Mat(gy, inner);
                var cells = new Rect(0, y0 / d, cw, rows / d);
                foreach (var (a, b, target) in new[] { (ix, ix, jxx), (iy, iy, jyy), (ix, iy, jxy) })
                {
                    Cv2.Multiply(a, b, product);
                    using var destination = new Mat(target, cells);
                    Cv2.Resize(product, destination, new Size(cw, rows / d), 0, 0, InterpolationFlags.Area);
                }
            }
        foreach (var m in new[] { jxx, jyy, jxy }) Cv2.Blur(m, m, new Size(5, 5));
        token.ThrowIfCancellationRequested();
        jxx.GetArray(out float[] xx);
        jyy.GetArray(out float[] yy);
        jxy.GetArray(out float[] xy);
        var flags = new byte[cw * ch];
        for (int i = 0; i < flags.Length; i++)
        {
            double e = xx[i] + yy[i], diff = xx[i] - yy[i];
            if (e >= MinimumEnergy && diff * diff + 4 * xy[i] * xy[i] >= Coherence * Coherence * e * e) flags[i] = 255;
        }
        using var binary = new Mat(ch, cw, MatType.CV_8UC1);
        binary.SetArray(flags);
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
        Cv2.MorphologyEx(binary, binary, MorphTypes.Close, kernel);
        using var labels = new Mat();
        using var stats = new Mat();
        using var centroids = new Mat();
        int count = Cv2.ConnectedComponentsWithStats(binary, labels, stats, centroids, PixelConnectivity.Connectivity8, MatType.CV_32S);
        if (count <= 1) return Array.Empty<Candidate>();
        labels.GetArray(out int[] label);
        // 每个区域的张量和（主方向），再在主方向坐标系里求投影范围。
        var sxx = new double[count]; var syy = new double[count]; var sxy = new double[count]; var area = new int[count];
        for (int i = 0; i < label.Length; i++)
        {
            int l = label[i];
            if (l == 0) continue;
            sxx[l] += xx[i]; syy[l] += yy[i]; sxy[l] += xy[i]; area[l]++;
        }
        var u = new PointD[count]; var v = new PointD[count];
        var umin = new double[count]; var umax = new double[count]; var vmin = new double[count]; var vmax = new double[count];
        for (int l = 1; l < count; l++)
        {
            // 整个区域的张量仍须方向一致：圆、角等弯曲边缘局部一致但整体方向分散，在此排除。
            double total = sxx[l] + syy[l], spread = sxx[l] - syy[l];
            if (area[l] >= 6 && spread * spread + 4 * sxy[l] * sxy[l] < RegionCoherence * RegionCoherence * total * total) area[l] = 0;
            double theta = .5 * Math.Atan2(2 * sxy[l], sxx[l] - syy[l]);
            u[l] = new PointD(Math.Cos(theta), Math.Sin(theta));
            v[l] = new PointD(-Math.Sin(theta), Math.Cos(theta));
            umin[l] = vmin[l] = double.MaxValue; umax[l] = vmax[l] = double.MinValue;
        }
        for (int i = 0; i < label.Length; i++)
        {
            int l = label[i];
            if (l == 0 || area[l] < 6) continue;
            double x = (i % cw + .5) * d, y = (i / cw + .5) * d;
            double pu = x * u[l].X + y * u[l].Y, pv = x * v[l].X + y * v[l].Y;
            umin[l] = Math.Min(umin[l], pu); umax[l] = Math.Max(umax[l], pu);
            vmin[l] = Math.Min(vmin[l], pv); vmax[l] = Math.Max(vmax[l], pv);
        }
        var result = new List<Candidate>();
        for (int l = 1; l < count; l++)
        {
            if (area[l] < 6) continue;
            // 张量窗口约 5 个格子：区域沿条方向向内收半个窗口；沿扫描方向外扩以包含静区。
            double length = umax[l] - umin[l] + d, extent = vmax[l] - vmin[l] + d;
            double margin = .15 * length + 8 * d, shrink = Math.Min(2 * d, extent / 4);
            double s0 = umin[l] - d / 2.0 - margin, t0 = vmin[l] - d / 2.0 + shrink;
            var origin = new PointD(s0 * u[l].X + t0 * v[l].X, s0 * u[l].Y + t0 * v[l].Y);
            result.Add(new Candidate(origin, u[l], v[l], length + 2 * margin, Math.Max(1, extent - 2 * shrink)));
        }
        return result.OrderByDescending(c => c.Length * c.Height).Take(64).ToArray();
    }

    /// <summary>把候选区重采样为条带（行沿 U，列沿 V 递增）。条带像素 (i,j) 的中心对应原点 + (i+0.5)U + (j+0.5)V。</summary>
    internal static Mat Strip(Mat image, PointD origin, PointD u, PointD v, int length, int height)
    {
        // OpenCV 坐标 = 像素边界坐标 − 0.5。
        double cx = origin.X + .5 * u.X + .5 * v.X - .5, cy = origin.Y + .5 * u.Y + .5 * v.Y - .5;
        using var map = new Mat(2, 3, MatType.CV_64FC1);
        map.SetArray(new[] { u.X, v.X, cx, u.Y, v.Y, cy });
        var strip = new Mat();
        Cv2.WarpAffine(image, strip, map, new Size(length, height), InterpolationFlags.Linear | InterpolationFlags.WarpInverseMap, BorderTypes.Replicate);
        return strip;
    }

    private static IEnumerable<LinearSymbol> Scan(Mat image, PixelBounds bounds, Candidate candidate, CancellationToken token)
    {
        int length = (int)Math.Ceiling(candidate.Length), height = (int)Math.Ceiling(candidate.Height);
        if (length < 20 || height < 1) yield break;
        using var strip = Strip(image, candidate.Origin, candidate.U, candidate.V, length, height);
        strip.GetArray(out byte[] pixels);
        int lines = Math.Max(3, Math.Min(15, height / 4));
        if (height < 3) lines = 1;
        var votes = new Dictionary<(string Format, string Text), List<(double Row, LinearScanDecode Decode)>>();
        var profile = new float[length];
        for (int k = 0; k < lines; k++)
        {
            token.ThrowIfCancellationRequested();
            double row = (k + .5) * height / lines;
            int center = Math.Min(height - 1, (int)row);
            int from = Math.Max(0, center - 1), to = Math.Min(height - 1, center + 1);
            Array.Clear(profile, 0, length);
            for (int r = from; r <= to; r++)
                for (int i = 0; i < length; i++) profile[i] += pixels[r * length + i];
            for (int i = 0; i < length; i++) profile[i] /= to - from + 1;
            foreach (var decode in LinearBarcodeDecoder.Decode(profile))
            {
                var key = (decode.Format, decode.Text);
                if (!votes.TryGetValue(key, out var list)) votes[key] = list = new List<(double, LinearScanDecode)>();
                list.Add((row, decode));
            }
        }
        double spacing = (double)height / lines;
        foreach (var pair in votes)
        {
            var hits = pair.Value;
            bool checksummed = pair.Key.Format != LinearBarcodeDecoder.Code39 && pair.Key.Format != LinearBarcodeDecoder.Itf;
            if (hits.Count < (checksummed || lines < 3 ? 1 : 2)) continue;
            double start = Median(hits.Select(h => h.Decode.Start)), end = Median(hits.Select(h => h.Decode.End));
            double top = Math.Max(0, hits.Min(h => h.Row) - spacing / 2), bottom = Math.Min(height, hits.Max(h => h.Row) + spacing / 2);
            var o = candidate.Origin; var u = candidate.U; var v = candidate.V;
            // 条带坐标 → 搜索图坐标，再加上范围起点即原图像素边界坐标。
            PointD At(double s, double t) => new(o.X + s * u.X + t * v.X + bounds.X, o.Y + s * u.Y + t * v.Y + bounds.Y);
            var corners = new[] { At(start, top), At(end, top), At(end, bottom), At(start, bottom) };
            var observation = new BarcodeObservation(pair.Key.Text, pair.Key.Format, bounds, null, "", corners);
            yield return new LinearSymbol(observation, o, u, v, start, end, top, bottom, Median(hits.Select(h => h.Decode.ModuleWidth)), hits.Count);
        }
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.OrderBy(v => v).ToArray();
        return sorted.Length % 2 == 1 ? sorted[sorted.Length / 2] : (sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]) / 2;
    }
}
