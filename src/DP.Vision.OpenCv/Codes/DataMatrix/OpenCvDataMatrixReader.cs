using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using DP.Vision.Algorithms;
using OpenCvSharp;

namespace DP.Vision.OpenCv;

/// <summary>
/// OpenCV Data Matrix ECC 200 读码（<c>opencv.data-matrix</c>）。定位与取样在这里，码字布放、纠错与数据编码用中立的
/// <see cref="DataMatrixDecoder"/>。支持正方形与长方形符号、任意旋转、深色或浅色模块、镜像；每个读出的码附带实测模块网格。
/// 掩码模式下掩码外像素按白色背景处理，不做修复预处理。
/// </summary>
/// <remarks>
/// 定位：二值图外轮廓的最小外接矩形作候选（寻边 L 的外接矩形就是整个符号），沿四边向内找边缘点拟合直线求四角（容许透视）；
/// 再对 8 种方向（4 旋转 × 镜像）和比例相符的尺寸按固定图形（L 与时序）打分，高分者逐模块取样交给解码规则，纠错校验通过才算读出。
/// </remarks>
public sealed class OpenCvDataMatrixReader : IMaskedBarcodeReader
{
    /// <inheritdoc/>
    public BarcodeReadResult Read(IImageSource frame, PixelBounds bounds, CancellationToken token = default) =>
        new BarcodeReadResult(Decode(frame, bounds, null, token));

    /// <inheritdoc/>
    public BarcodeReadResult Read(IImageSource frame, PixelBounds bounds, RegionGeometry regionMask, CancellationToken token = default)
    {
        if (regionMask == null) throw new ArgumentNullException(nameof(regionMask));
        return new BarcodeReadResult(Decode(frame, bounds, regionMask, token));
    }

    private static IReadOnlyList<BarcodeObservation> Decode(IImageSource frame, PixelBounds bounds, RegionGeometry? mask, CancellationToken token)
    {
        if (frame == null) throw new ArgumentNullException(nameof(frame));
        if (!bounds.Fits(frame)) throw new ArgumentException("Barcode ROI outside image.");
        token.ThrowIfCancellationRequested();
        if (frame.Info.Layout != EPixelLayout.Gray8 && frame.Info.Layout != EPixelLayout.Bgr24)
            throw new NotSupportedException("Reader supports Gray8 and Bgr24.");
        if (mask != null && (mask.AreaPixels == 0 || mask.Runs.Any(r =>
            r.Row < 0 || r.Row >= frame.Info.Height || r.Start < 0 || r.EndExclusive > frame.Info.Width)))
            throw new ArgumentException("Mask must be nonempty and inside the original image.", nameof(mask));

        using var gray = CvPixels.Gray(frame);
        using var view = new Mat(gray, CvPixels.Rect(bounds));
        using var work = mask == null ? view.Clone() : CodeImages.Masked(view, bounds, mask);
        token.ThrowIfCancellationRequested();

        var found = Locate(work, 1, "", token, out bool nearMiss);
        if (found.Count > 0 || mask != null) return ToObservations(found, bounds);
        // 原图读不出时尝试有限的修复预处理（点阵打标的离散点、墨迹扩散/收缩、椒盐），只接受唯一结果并记下预处理名。
        // 大范围里没有像 Data Matrix 的候选时不做（每种修复都要整图重找一遍，500 万像素约 100 ms）。
        if (!nearMiss && (long)work.Cols * work.Rows > RepairAreaLimit) return Array.Empty<BarcodeObservation>();
        foreach (var (name, repair) in Repairs)
        {
            token.ThrowIfCancellationRequested();
            using var repaired = repair(work);
            found = Locate(repaired, work.Cols / (double)repaired.Cols, name, token, out _);
            if (found.Count == 1) return ToObservations(found, bounds);
        }
        return Array.Empty<BarcodeObservation>();
    }

    /// <summary>没有近似候选时仍做修复预处理的最大搜索面积（像素）。</summary>
    private const long RepairAreaLimit = 1_000_000;

    private static readonly (string Name, Func<Mat, Mat> Repair)[] Repairs =
    {
        ("median5", src => { var d = new Mat(); Cv2.MedianBlur(src, d, 5); return d; }),
        // 浅底深码时腐蚀（取最小值）让深色模块长大，能把点阵打标的离散点连成模块；浅色模块的码在反相后同样处理。
        ("ink_grow3", src => { var d = new Mat(); using var k = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3)); Cv2.Erode(src, d, k); return d; }),
        ("ink_shrink3", src => { var d = new Mat(); using var k = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3)); Cv2.Dilate(src, d, k); return d; }),
        ("half", src => { var d = new Mat(); Cv2.Resize(src, d, new Size(Math.Max(1, src.Cols / 2), Math.Max(1, src.Rows / 2)), 0, 0, InterpolationFlags.Area); return d; }),
    };

    private static IReadOnlyList<BarcodeObservation> ToObservations(List<Symbol> found, PixelBounds bounds) =>
        found.Select(s =>
        {
            // OpenCV 坐标以像素中心为整数；中立坐标是像素边界，+0.5 后再加上搜索范围起点。
            var corners = s.Corners.Select(p => new PointD(p.X + .5 + bounds.X, p.Y + .5 + bounds.Y)).ToArray();
            var grid = new BarcodeModuleGrid(s.Size.Rows, s.Size.Columns, corners.SelectMany(c => new[] { c.X, c.Y }), s.Modules);
            return new BarcodeObservation(s.Text, DataMatrixDecoder.Format, bounds, grid, s.Preprocessing, corners);
        }).ToArray();

    private sealed class Symbol
    {
        public Symbol(string text, DataMatrixSymbolSize size, Point2d[] corners, bool[] modules, string preprocessing)
        {
            Text = text; Size = size; Corners = corners; Modules = modules; Preprocessing = preprocessing;
        }

        public string Text { get; }
        public DataMatrixSymbolSize Size { get; }
        /// <summary>左上、右上、右下、左下（标准方向，OpenCV 像素坐标）。</summary>
        public Point2d[] Corners { get; }
        public bool[] Modules { get; }
        public string Preprocessing { get; }
    }

    #region 定位

    /// <summary>每种极性、每种二值化下最多检查的候选数（按面积从大到小）。</summary>
    private const int MaximumCandidates = 60;

    /// <param name="image">灰度搜索图。</param><param name="scale">搜索图到原搜索范围的缩放。</param>
    /// <param name="preprocessing">记入观测的预处理名。</param><param name="token">取消标记。</param>
    /// <param name="nearMiss">有固定图形吻合、但没有解出的候选。</param>
    private static List<Symbol> Locate(Mat image, double scale, string preprocessing, CancellationToken token, out bool nearMiss)
    {
        var found = new List<Symbol>();
        nearMiss = false;
        foreach (bool lightModules in new[] { false, true })
        {
            using var polar = new Mat();
            if (lightModules) Cv2.BitwiseNot(image, polar); else image.CopyTo(polar);
            var gray = new GrayPlane(polar);
            foreach (var binarize in Binarizations)
            {
                token.ThrowIfCancellationRequested();
                using var binary = binarize(polar);
                Cv2.FindContours(binary, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
                var candidates = contours
                    .Where(c => c.Length >= 4)
                    .Select(c => Cv2.MinAreaRect(c))
                    .Where(r => Math.Min(r.Size.Width, r.Size.Height) >= 8 && Math.Max(r.Size.Width, r.Size.Height) <= 5.5 * Math.Min(r.Size.Width, r.Size.Height))
                    .OrderByDescending(r => r.Size.Width * r.Size.Height)
                    .Take(MaximumCandidates);
                foreach (var rect in candidates)
                {
                    token.ThrowIfCancellationRequested();
                    var center = new Point2d(rect.Center.X, rect.Center.Y);
                    if (found.Any(f => Inside(f.Corners, center))) continue;
                    var symbol = TryCandidate(gray, rect, preprocessing, token, out bool plausible);
                    if (symbol != null) found.Add(symbol);
                    else nearMiss |= plausible;
                }
            }
            if (found.Count > 0) break;
        }
        if (scale != 1)
            for (int i = 0; i < found.Count; i++)
            {
                var s = found[i];
                // 缩放后的坐标换回原图：像素中心约定下 x' = (x + .5)·s − .5。
                var corners = s.Corners.Select(p => new Point2d((p.X + .5) * scale - .5, (p.Y + .5) * scale - .5)).ToArray();
                found[i] = new Symbol(s.Text, s.Size, corners, s.Modules, s.Preprocessing);
            }
        return found;
    }

    /// <summary>深色为前景（255）的二值化：全局 Otsu；局部均值（光照不均）。</summary>
    private static readonly Func<Mat, Mat>[] Binarizations =
    {
        src => { var d = new Mat(); Cv2.Threshold(src, d, 0, 255, ThresholdTypes.BinaryInv | ThresholdTypes.Otsu); return d; },
        src =>
        {
            var d = new Mat();
            int block = Math.Max(15, Math.Min(src.Cols, src.Rows) / 16) | 1;
            Cv2.AdaptiveThreshold(src, d, 255, AdaptiveThresholdTypes.MeanC, ThresholdTypes.BinaryInv, block, 7);
            return d;
        },
    };

    private static Symbol? TryCandidate(GrayPlane gray, RotatedRect rect, string preprocessing, CancellationToken token, out bool plausible)
    {
        plausible = false;
        var box = rect.Points().Select(p => new Point2d(p.X, p.Y)).ToArray();
        if (SignedArea(box) < 0) Array.Reverse(box);
        // 外接矩形穿过最外层深色像素的中心，边界在外侧半个像素。
        var quad = Expand(box, .5);
        double threshold = LocalThreshold(gray, quad);
        if (double.IsNaN(threshold)) return null;
        // 透视下外接矩形与符号边不平行，先按边缘点拟合四边再检查寻边 L。
        // 先从远处起步容纳明显的透视，再从粗结果附近细化一次。
        if (Refine(gray, quad, threshold, .06) is { } coarse) quad = Refine(gray, coarse, threshold, .015) ?? coarse;
        threshold = LocalThreshold(gray, quad);
        if (double.IsNaN(threshold)) return null;
        // 须有两条相邻边几乎全深（寻边 L）。
        var dark = Enumerable.Range(0, 4).Select(i => SideDarkness(gray, quad, i, threshold)).ToArray();
        if (!Enumerable.Range(0, 4).Any(i => dark[i] >= .6 && dark[(i + 1) % 4] >= .6)) return null;
        token.ThrowIfCancellationRequested();

        // 8 种方向 × 比例相符的尺寸，按固定图形吻合度排序。
        var options = new List<(double Score, Point2d[] Corners, DataMatrixSymbolSize Size)>();
        for (int k = 0; k < 4; k++)
        {
            foreach (bool mirrored in new[] { false, true })
            {
                // 标准方向：左上、右上、右下、左下顺时针；镜像时逆时针。左边与下边是实线。
                var corners = mirrored
                    ? new[] { quad[k], quad[(k + 3) % 4], quad[(k + 2) % 4], quad[(k + 1) % 4] }
                    : new[] { quad[k], quad[(k + 1) % 4], quad[(k + 2) % 4], quad[(k + 3) % 4] };
                int left = mirrored ? k : (k + 3) % 4, bottom = mirrored ? (k + 1) % 4 : (k + 2) % 4;
                if (dark[left] < .6 || dark[bottom] < .6) continue;
                double width = (Distance(corners[0], corners[1]) + Distance(corners[3], corners[2])) / 2;
                double height = (Distance(corners[0], corners[3]) + Distance(corners[1], corners[2])) / 2;
                var map = Homography.FromUnitSquare(corners);
                foreach (var size in DataMatrixDecoder.Sizes)
                {
                    if (Math.Abs(Math.Log(size.Columns / (double)size.Rows * height / width)) > .3) continue;
                    if (width / size.Columns < 1.2 || height / size.Rows < 1.2) continue;
                    double score = FixedPatternScore(gray, map, size, threshold);
                    if (score >= .8) options.Add((score, corners, size));
                }
            }
        }
        plausible = options.Count > 0;
        foreach (var option in options.OrderByDescending(o => o.Score).Take(4))
        {
            token.ThrowIfCancellationRequested();
            var map = Homography.FromUnitSquare(option.Corners);
            var modules = Sample(gray, map, option.Size);
            var text = DataMatrixDecoder.Decode(modules, option.Size.Rows, option.Size.Columns, out _);
            if (text != null) return new Symbol(text, option.Size, option.Corners, modules, preprocessing);
        }
        return null;
    }

    /// <summary>候选四边形内 32×32 取样点按 Otsu 分成深浅两类，取两类均值的中点；对比度太低时返回 NaN。</summary>
    private static double LocalThreshold(GrayPlane gray, Point2d[] quad)
    {
        var map = Homography.FromUnitSquare(quad);
        var histogram = new int[256];
        const int n = 32;
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                var p = map.Map((j + .5) / n, (i + .5) / n);
                histogram[(int)Math.Round(gray.At(p.X, p.Y))]++;
            }
        int total = n * n;
        double sum = 0;
        for (int v = 0; v < 256; v++) sum += v * histogram[v];
        double sumB = 0, best = -1; int weightB = 0, threshold = -1;
        for (int t = 0; t < 256; t++)
        {
            weightB += histogram[t];
            if (weightB == 0) continue;
            int weightF = total - weightB;
            if (weightF == 0) break;
            sumB += t * histogram[t];
            double mB = sumB / weightB, mF = (sum - sumB) / weightF;
            double between = (double)weightB * weightF * (mB - mF) * (mB - mF);
            if (between > best) { best = between; threshold = t; }
        }
        if (threshold < 0) return double.NaN;
        // 深浅两类均值差太小（< 20 灰度）视为没有码。
        double darkMean = 0, lightMean = 0; int darkCount = 0, lightCount = 0;
        for (int v = 0; v < 256; v++)
        {
            if (v <= threshold) { darkMean += v * histogram[v]; darkCount += histogram[v]; }
            else { lightMean += v * histogram[v]; lightCount += histogram[v]; }
        }
        if (darkCount == 0 || lightCount == 0 || lightMean / lightCount - darkMean / darkCount < 20) return double.NaN;
        // 两峰之间空档里每个分割点的类间方差相同，Otsu 取到的是贴着深峰的那个；用两类均值的中点更稳。
        return (lightMean / lightCount + darkMean / darkCount) / 2;
    }

    /// <summary>第 i 条边（quad[i]→quad[i+1]）向内 1 像素处深色取样的比例。</summary>
    private static double SideDarkness(GrayPlane gray, Point2d[] quad, int side, double threshold)
    {
        var a = quad[side]; var b = quad[(side + 1) % 4];
        var inward = InwardNormal(quad, side);
        int samples = Math.Max(12, Math.Min(80, (int)Distance(a, b)));
        int darkCount = 0;
        for (int s = 0; s < samples; s++)
        {
            double t = .05 + .9 * (s + .5) / samples;
            var p = new Point2d(a.X + (b.X - a.X) * t + inward.X, a.Y + (b.Y - a.Y) * t + inward.Y);
            if (gray.At(p.X, p.Y) < threshold) darkCount++;
        }
        return darkCount / (double)samples;
    }

    /// <summary>
    /// 沿每条边从外向内找第一个深色边缘点：实线边全部命中边界，时序边只有深色模块命中、浅色模块会穿进去更深；
    /// 用一致性取样找边缘直线后拟合，四线相交得到四角。失败时返回 null。
    /// </summary>
    /// <param name="gray">灰度。</param><param name="quad">当前四角。</param><param name="threshold">深浅阈值。</param>
    /// <param name="slack">射线起点在边外的距离占长边的比例（容许的边位置误差）。</param>
    private static Point2d[]? Refine(GrayPlane gray, Point2d[] quad, double threshold, double slack)
    {
        double shortSide = Math.Min(Distance(quad[0], quad[1]), Distance(quad[1], quad[2]));
        double longSide = Math.Max(Distance(quad[0], quad[1]), Distance(quad[1], quad[2]));
        var lines = new (Point2d Point, Point2d Direction)[4];
        for (int side = 0; side < 4; side++)
        {
            var a = quad[side]; var b = quad[(side + 1) % 4];
            double length = Distance(a, b);
            var inward = InwardNormal(quad, side);
            double outside = 2 + slack * longSide, reach = outside + Math.Max(3, .15 * shortSide);
            int rays = Math.Max(16, Math.Min(120, (int)(length / 1.5)));
            var hits = new List<(Point2d Point, double Depth)>();
            for (int s = 0; s < rays; s++)
            {
                double t = .04 + .92 * (s + .5) / rays;
                var start = new Point2d(a.X + (b.X - a.X) * t - inward.X * outside, a.Y + (b.Y - a.Y) * t - inward.Y * outside);
                double previous = gray.At(start.X, start.Y);
                if (previous < threshold) continue;
                for (double d = .5; d <= reach; d += .5)
                {
                    double value = gray.At(start.X + inward.X * d, start.Y + inward.Y * d);
                    if (value < threshold)
                    {
                        double depth = d - .5 + .5 * (previous - threshold) / Math.Max(1e-6, previous - value);
                        hits.Add((new Point2d(start.X + inward.X * depth, start.Y + inward.Y * depth), depth));
                        break;
                    }
                    previous = value;
                }
            }
            var points = hits.Count < Math.Max(4, rays / 6) ? null : EdgeLinePoints(hits, inward);
            if (points == null) return null;
            lines[side] = FitLine(points);
        }
        var refined = new Point2d[4];
        for (int i = 0; i < 4; i++)
        {
            // 角 i 是边 i-1 与边 i 的交点。
            var corner = Intersect(lines[(i + 3) % 4], lines[i]);
            if (corner == null || Distance(corner.Value, quad[i]) > slack * longSide + .1 * shortSide + 2) return null;
            refined[i] = corner.Value;
        }
        return SignedArea(refined) > 0 ? refined : null;
    }

    /// <summary>
    /// 从边缘点中找符号外边：两点定线，数 1 像素内的点；时序边约一半点在外边上，穿过浅色模块的点落在更深的平行线上（更少），
    /// 所以取内点最多的线，内点数相近（≥ 80%）时取更靠外的。取样对是确定的伪随机序列，结果可复现。
    /// </summary>
    private static Point2d[]? EdgeLinePoints(List<(Point2d Point, double Depth)> hits, Point2d inward)
    {
        const double tolerance = 1.0;
        int n = hits.Count;
        var best = new List<(int Inliers, double Offset, int A, int B)>();
        uint state = 2463534242;
        uint Next() { state ^= state << 13; state ^= state >> 17; state ^= state << 5; return state; }
        for (int trial = 0; trial < 160; trial++)
        {
            int a = (int)(Next() % (uint)n), b = (int)(Next() % (uint)n);
            if (Math.Abs(a - b) < n / 5) continue;
            var pa = hits[a].Point; var pb = hits[b].Point;
            double dx = pb.X - pa.X, dy = pb.Y - pa.Y, length = Math.Sqrt(dx * dx + dy * dy);
            if (length < 1e-6) continue;
            double nx = -dy / length, ny = dx / length;
            int inliers = 0;
            foreach (var h in hits) if (Math.Abs((h.Point.X - pa.X) * nx + (h.Point.Y - pa.Y) * ny) <= tolerance) inliers++;
            // 越靠外，沿向内法线的投影越小。
            best.Add((inliers, pa.X * inward.X + pa.Y * inward.Y + pb.X * inward.X + pb.Y * inward.Y, a, b));
        }
        if (best.Count == 0) return null;
        int most = best.Max(c => c.Inliers);
        if (most < Math.Max(4, n / 4)) return null;
        var chosen = best.Where(c => c.Inliers >= .8 * most).OrderBy(c => c.Offset).First();
        var p0 = hits[chosen.A].Point; var p1 = hits[chosen.B].Point;
        double ex = p1.X - p0.X, ey = p1.Y - p0.Y, el = Math.Sqrt(ex * ex + ey * ey);
        double mx = -ey / el, my = ex / el;
        return hits.Where(h => Math.Abs((h.Point.X - p0.X) * mx + (h.Point.Y - p0.Y) * my) <= tolerance).Select(h => h.Point).ToArray();
    }

    /// <summary>固定图形模块（按区块的 L 与时序）取样与标准值吻合的比例。</summary>
    private static double FixedPatternScore(GrayPlane gray, Homography map, DataMatrixSymbolSize size, double threshold)
    {
        int match = 0, total = 0;
        for (int r = 0; r < size.Rows; r++)
            for (int c = 0; c < size.Columns; c++)
            {
                if (DataMatrixDecoder.FixedPattern(size, r, c) is not { } expected) continue;
                var p = map.Map((c + .5) / size.Columns, (r + .5) / size.Rows);
                if ((gray.At(p.X, p.Y) < threshold) == expected) match++;
                total++;
            }
        return match / (double)total;
    }

    /// <summary>逐模块取样（中心及四周 ±0.2 模块的平均灰度），阈值取固定图形深、浅模块中位数的中点。</summary>
    private static bool[] Sample(GrayPlane gray, Homography map, DataMatrixSymbolSize size)
    {
        var values = new double[size.Rows * size.Columns];
        var darkValues = new List<double>(); var lightValues = new List<double>();
        for (int r = 0; r < size.Rows; r++)
            for (int c = 0; c < size.Columns; c++)
            {
                double u = (c + .5) / size.Columns, v = (r + .5) / size.Rows, du = .2 / size.Columns, dv = .2 / size.Rows;
                double sum = 0;
                foreach (var (x, y) in new[] { (u, v), (u - du, v), (u + du, v), (u, v - dv), (u, v + dv) })
                {
                    var p = map.Map(x, y);
                    sum += gray.At(p.X, p.Y);
                }
                double value = sum / 5;
                values[r * size.Columns + c] = value;
                if (DataMatrixDecoder.FixedPattern(size, r, c) is { } expected) (expected ? darkValues : lightValues).Add(value);
            }
        double threshold = (Median(darkValues) + Median(lightValues)) / 2;
        return values.Select(v => v < threshold).ToArray();
    }

    #endregion

    #region 几何

    private static double Median(List<double> values)
    {
        values.Sort();
        return values.Count == 0 ? 128 : values[values.Count / 2];
    }

    private static double Distance(Point2d a, Point2d b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    /// <summary>图像坐标（y 向下）中视觉顺时针为正。</summary>
    private static double SignedArea(Point2d[] q)
    {
        double area = 0;
        for (int i = 0; i < q.Length; i++) { var a = q[i]; var b = q[(i + 1) % q.Length]; area += a.X * b.Y - b.X * a.Y; }
        return area / 2;
    }

    private static Point2d Centroid(Point2d[] q) => new(q.Average(p => p.X), q.Average(p => p.Y));

    private static Point2d[] Expand(Point2d[] quad, double amount)
    {
        var result = new Point2d[4];
        for (int i = 0; i < 4; i++)
        {
            // 角沿两条相邻边的外法线各移 amount。
            var n1 = InwardNormal(quad, (i + 3) % 4); var n2 = InwardNormal(quad, i);
            result[i] = new Point2d(quad[i].X - (n1.X + n2.X) * amount, quad[i].Y - (n1.Y + n2.Y) * amount);
        }
        return result;
    }

    private static Point2d InwardNormal(Point2d[] quad, int side)
    {
        var a = quad[side]; var b = quad[(side + 1) % 4];
        double dx = b.X - a.X, dy = b.Y - a.Y, length = Math.Max(1e-9, Math.Sqrt(dx * dx + dy * dy));
        var normal = new Point2d(-dy / length, dx / length);
        var center = Centroid(quad);
        double toCenter = (center.X - a.X) * normal.X + (center.Y - a.Y) * normal.Y;
        return toCenter >= 0 ? normal : new Point2d(-normal.X, -normal.Y);
    }

    private static bool Inside(Point2d[] quad, Point2d p)
    {
        bool inside = false;
        for (int i = 0, j = quad.Length - 1; i < quad.Length; j = i++)
            if ((quad[i].Y > p.Y) != (quad[j].Y > p.Y) && p.X < (quad[j].X - quad[i].X) * (p.Y - quad[i].Y) / (quad[j].Y - quad[i].Y) + quad[i].X)
                inside = !inside;
        return inside;
    }

    /// <summary>主成分方向拟合直线。</summary>
    private static (Point2d Point, Point2d Direction) FitLine(Point2d[] points)
    {
        double mx = points.Average(p => p.X), my = points.Average(p => p.Y);
        double sxx = 0, sxy = 0, syy = 0;
        foreach (var p in points) { double dx = p.X - mx, dy = p.Y - my; sxx += dx * dx; sxy += dx * dy; syy += dy * dy; }
        double angle = .5 * Math.Atan2(2 * sxy, sxx - syy);
        return (new Point2d(mx, my), new Point2d(Math.Cos(angle), Math.Sin(angle)));
    }

    private static Point2d? Intersect((Point2d Point, Point2d Direction) a, (Point2d Point, Point2d Direction) b)
    {
        double det = a.Direction.X * b.Direction.Y - a.Direction.Y * b.Direction.X;
        if (Math.Abs(det) < 1e-6) return null;
        double dx = b.Point.X - a.Point.X, dy = b.Point.Y - a.Point.Y;
        double t = (dx * b.Direction.Y - dy * b.Direction.X) / det;
        return new Point2d(a.Point.X + t * a.Direction.X, a.Point.Y + t * a.Direction.Y);
    }

    /// <summary>单位正方形 → 图像四边形（左上、右上、右下、左下）的透视映射。</summary>
    private readonly struct Homography
    {
        private readonly double _a, _b, _c, _d, _e, _f, _g, _h;

        private Homography(double a, double b, double c, double d, double e, double f, double g, double h)
        {
            _a = a; _b = b; _c = c; _d = d; _e = e; _f = f; _g = g; _h = h;
        }

        /// <summary>Heckbert 的正方形到四边形闭式解。</summary>
        public static Homography FromUnitSquare(Point2d[] q)
        {
            double x0 = q[0].X, y0 = q[0].Y, x1 = q[1].X, y1 = q[1].Y, x2 = q[2].X, y2 = q[2].Y, x3 = q[3].X, y3 = q[3].Y;
            double sx = x0 - x1 + x2 - x3, sy = y0 - y1 + y2 - y3;
            if (Math.Abs(sx) < 1e-9 && Math.Abs(sy) < 1e-9)
                return new Homography(x1 - x0, x3 - x0, x0, y1 - y0, y3 - y0, y0, 0, 0);
            double dx1 = x1 - x2, dx2 = x3 - x2, dy1 = y1 - y2, dy2 = y3 - y2;
            double det = dx1 * dy2 - dx2 * dy1;
            double g = (sx * dy2 - dx2 * sy) / det, h = (dx1 * sy - sx * dy1) / det;
            return new Homography(x1 - x0 + g * x1, x3 - x0 + h * x3, x0, y1 - y0 + g * y1, y3 - y0 + h * y3, y0, g, h);
        }

        public Point2d Map(double u, double v)
        {
            double w = _g * u + _h * v + 1;
            return new Point2d((_a * u + _b * v + _c) / w, (_d * u + _e * v + _f) / w);
        }
    }

    /// <summary>灰度图的托管副本，双线性取样，越界按边缘复制。</summary>
    private sealed class GrayPlane
    {
        private readonly byte[] _pixels;
        private readonly int _width, _height;

        public GrayPlane(Mat image)
        {
            _width = image.Cols; _height = image.Rows;
            _pixels = new byte[_width * _height];
            using var continuous = image.IsContinuous() ? null : image.Clone();
            System.Runtime.InteropServices.Marshal.Copy((continuous ?? image).Data, _pixels, 0, _pixels.Length);
        }

        public double At(double x, double y)
        {
            if (x < 0) x = 0; else if (x > _width - 1) x = _width - 1;
            if (y < 0) y = 0; else if (y > _height - 1) y = _height - 1;
            int x0 = (int)x, y0 = (int)y, x1 = Math.Min(x0 + 1, _width - 1), y1 = Math.Min(y0 + 1, _height - 1);
            double fx = x - x0, fy = y - y0;
            int row0 = y0 * _width, row1 = y1 * _width;
            double top = _pixels[row0 + x0] + (_pixels[row0 + x1] - _pixels[row0 + x0]) * fx;
            double bottom = _pixels[row1 + x0] + (_pixels[row1 + x1] - _pixels[row1 + x0]) * fx;
            return top + (bottom - top) * fy;
        }
    }

    #endregion
}
