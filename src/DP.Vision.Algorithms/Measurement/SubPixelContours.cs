using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>亚像素轮廓提取参数。边缘强度与 <see cref="EdgeMeasurementOptions"/> 的定义相同：3×3 Sobel 的 L1 幅值 |Gx|+|Gy|，非极大值抑制后滞后阈值。</summary>
public sealed class ContourOptions
{
    /// <summary>创建参数。</summary>
    /// <param name="lowThreshold">边缘强度低阈值。</param><param name="highThreshold">边缘强度高阈值，不低于低阈值。</param>
    /// <param name="minimumPoints">少于该点数的轮廓丢弃，≥2。</param>
    public ContourOptions(double lowThreshold = 50, double highThreshold = 100, int minimumPoints = 5)
    {
        if (double.IsNaN(lowThreshold) || double.IsNaN(highThreshold) || lowThreshold < 0 || highThreshold < lowThreshold || double.IsInfinity(highThreshold))
            throw new ArgumentException("边缘阈值无效。");
        if (minimumPoints < 2) throw new ArgumentOutOfRangeException(nameof(minimumPoints));
        LowThreshold = lowThreshold; HighThreshold = highThreshold; MinimumPoints = minimumPoints;
    }

    /// <summary>低阈值。</summary>
    public double LowThreshold { get; }
    /// <summary>高阈值。</summary>
    public double HighThreshold { get; }
    /// <summary>最少点数。</summary>
    public int MinimumPoints { get; }
}

/// <summary>亚像素轮廓结果：每条轮廓是有序的原图坐标点（像素边界坐标），闭合轮廓不重复首点。</summary>
public sealed class ContourExtractionResult : IVisionDisplayFact
{
    /// <summary>创建结果。</summary>
    public ContourExtractionResult(string frameId, IReadOnlyList<ContourGeometry> contours)
    {
        FrameId = frameId ?? throw new ArgumentNullException(nameof(frameId));
        Contours = (contours ?? throw new ArgumentNullException(nameof(contours))).ToArray();
        TotalLength = Contours.Sum(SubPixelContours.Length);
    }

    /// <summary>帧身份。</summary>
    public string FrameId { get; }
    /// <summary>轮廓，按起点的行、列顺序。</summary>
    public IReadOnlyList<ContourGeometry> Contours { get; }
    /// <summary>轮廓数。</summary>
    public int Count => Contours.Count;
    /// <summary>总长度（像素）。</summary>
    public double TotalLength { get; }
    /// <summary>完成不等于产品合格。</summary>
    public EAlgorithmStatus Status => EAlgorithmStatus.Completed;
    /// <inheritdoc/>
    public string Summary => FormattableString.Invariant($"亚像素轮廓 {Count} 条，总长 {TotalLength:F1}px。");
    /// <inheritdoc/>
    public IReadOnlyList<VisionDisplayItem> DisplayItems => Contours.Select(c => new VisionDisplayItem(c, EVisionDisplayRole.Result)).ToArray();
}

/// <summary>从矩形（∩掩码）中提取亚像素边缘轮廓。</summary>
[VisionCapability("measurement.contours", VisionDomains.Measurement, "亚像素轮廓")]
public interface IContourExtractor
{
    /// <summary>提取轮廓。</summary>
    /// <param name="frame">输入帧（Gray8）。</param><param name="bounds">原图范围。</param><param name="options">参数。</param>
    /// <param name="mask">可选精确范围：先提取再按像素中心筛选，不在掩码边界产生伪边缘。</param><param name="token">取消。</param>
    ContourExtractionResult Extract(ImageFrame frame, PixelBounds bounds, ContourOptions options, RegionGeometry? mask = null, CancellationToken token = default);
}

/// <summary>
/// 亚像素轮廓的通用规则，所有引擎共用：引擎只负责“像素级边缘”（契约边缘强度 + 非极大值抑制 + 滞后阈值，在范围外扩 2 像素的图上计算），
/// 亚像素定位与连接在这里统一完成，所以同一组边缘像素在任何引擎下得到同一组轮廓。
/// <list type="bullet">
/// <item>亚像素：沿该点 3×3 Sobel 梯度方向，每 0.5 像素双线性取灰度（−2 … +2 像素），两端各两点平均作暗、亮侧电平，取灰度穿过两者中点、离本像素最近的位置；
/// 找不到或偏离超过 0.75 像素（阶梯边缘上的陪衬像素，邻点已代表这一处）时该点不输出。直接用 Sobel 幅值做抛物线插值在 45° 边缘上偏差可达 0.23 像素，这一做法在各方向都在 0.11 像素以内。</item>
/// <item>连接：8 连通；先从端点（只有一个邻点）按行列顺序出发，再处理剩余的环；走向优先 4 邻域（右、下、左、上），再对角；分叉处只延续一支，其余分支各自成为新轮廓。
/// 首尾 8 邻接且至少 4 点的轮廓视为闭合。</item>
/// </list>
/// </summary>
public static class SubPixelContours
{
    private static readonly (int X, int Y)[] Steps = { (1, 0), (0, 1), (-1, 0), (0, -1), (1, 1), (-1, 1), (-1, -1), (1, -1) };

    /// <summary>引擎计算像素级边缘时使用的外扩范围（Sobel 1 像素 + 非极大值抑制 1 像素）。</summary>
    public static PixelBounds Margin(PixelBounds bounds, ImageInfo info)
    {
        int left = Math.Max(0, bounds.X - 2), top = Math.Max(0, bounds.Y - 2);
        int right = Math.Min(info.Width, bounds.X + bounds.Width + 2), bottom = Math.Min(info.Height, bounds.Y + bounds.Height + 2);
        return new PixelBounds(left, top, right - left, bottom - top);
    }

    /// <summary>检查参数。</summary>
    public static void Check(ImageFrame frame, PixelBounds bounds, ContourOptions options, RegionGeometry? mask)
    {
        if (frame == null) throw new ArgumentNullException(nameof(frame));
        if (options == null) throw new ArgumentNullException(nameof(options));
        if (!bounds.Fits(frame.Image)) throw new ArgumentOutOfRangeException(nameof(bounds));
        VisionImage.RequireGray8(frame.Image, "亚像素轮廓");
        InspectionMask.Validate(mask, frame.Image);
    }

    /// <summary>折线长度（闭合时含首尾段）。</summary>
    public static double Length(ContourGeometry contour)
    {
        if (contour == null) throw new ArgumentNullException(nameof(contour));
        var p = contour.Points;
        double sum = 0;
        for (int i = 1; i < p.Count; i++) sum += Dist(p[i - 1], p[i]);
        if (contour.Closed && p.Count > 2) sum += Dist(p[p.Count - 1], p[0]);
        return sum;
    }

    private static double Dist(PointD a, PointD b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    /// <summary>
    /// 由像素级边缘生成轮廓。
    /// </summary>
    /// <param name="frame">输入帧。</param><param name="bounds">原图范围。</param>
    /// <param name="edge">范围内的边缘标记，行优先，长度 = bounds 面积，非 0 为边缘；调用后内容被改写（用作访问标记）。</param>
    /// <param name="minimumPoints">最少点数。</param><param name="mask">可选掩码。</param><param name="token">取消。</param>
    public static ContourExtractionResult Build(ImageFrame frame, PixelBounds bounds, byte[] edge, int minimumPoints, RegionGeometry? mask = null, CancellationToken token = default)
    {
        if (frame == null) throw new ArgumentNullException(nameof(frame));
        if (edge == null || edge.Length != bounds.Width * bounds.Height) throw new ArgumentException("边缘标记与范围大小不一致。", nameof(edge));
        int w = bounds.Width, h = bounds.Height;
        // 先收集边缘像素（通常只占百分之几），后面只在这些像素上工作；标记值 1 = 未访问的边缘，2 = 已访问。
        var indices = new List<int>();
        for (int i = 0; i < edge.Length; i++)
        {
            if ((i & 7) == 0 && i + 8 <= edge.Length && BitConverter.ToUInt64(edge, i) == 0) { i += 7; continue; }
            if (edge[i] == 0) continue;
            if (mask != null && !mask.Contains(new PointD(bounds.X + i % w + .5, bounds.Y + i / w + .5))) { edge[i] = 0; continue; }
            edge[i] = 1;
            indices.Add(i);
        }
        token.ThrowIfCancellationRequested();
        var gradient = new Gradient(frame.Image, bounds);
        var marks = edge;
        var chains = new List<(List<(int X, int Y)> Pixels, bool Closed)>();
        bool Edge(int x, int y) => (uint)x < (uint)w && (uint)y < (uint)h && marks[y * w + x] != 0;
        bool Free(int x, int y) => (uint)x < (uint)w && (uint)y < (uint)h && marks[y * w + x] == 1;
        int Degree(int x, int y)
        {
            int n = 0;
            foreach (var (dx, dy) in Steps) if (Edge(x + dx, y + dy)) n++;
            return n;
        }
        List<(int X, int Y)> Walk(int x, int y)
        {
            var chain = new List<(int, int)>();
            while (true)
            {
                bool moved = false;
                foreach (var (dx, dy) in Steps)
                {
                    int nx = x + dx, ny = y + dy;
                    if (!Free(nx, ny)) continue;
                    marks[ny * w + nx] = 2; chain.Add((nx, ny)); x = nx; y = ny; moved = true;
                    break;
                }
                if (!moved) return chain;
            }
        }
        void Trace(int x, int y)
        {
            marks[y * w + x] = 2;
            var forward = Walk(x, y);
            var backward = Walk(x, y);
            var pixels = new List<(int X, int Y)>(backward.Count + forward.Count + 1);
            for (int i = backward.Count - 1; i >= 0; i--) pixels.Add(backward[i]);
            pixels.Add((x, y));
            pixels.AddRange(forward);
            if (pixels.Count < minimumPoints) return;
            var first = pixels[0]; var last = pixels[pixels.Count - 1];
            bool closed = pixels.Count >= 4 && Math.Abs(first.X - last.X) <= 1 && Math.Abs(first.Y - last.Y) <= 1;
            chains.Add((pixels, closed));
        }
        for (int pass = 0; pass < 2; pass++)
            for (int k = 0; k < indices.Count; k++)
            {
                if ((k & 65535) == 0) token.ThrowIfCancellationRequested();
                int x = indices[k] % w, y = indices[k] / w;
                if (Free(x, y) && (pass == 1 || Degree(x, y) == 1)) Trace(x, y);
            }
        // 亚像素定位各点独立，按轮廓并行。
        var built = new ContourGeometry?[chains.Count];
        System.Threading.Tasks.Parallel.For(0, chains.Count, new System.Threading.Tasks.ParallelOptions { CancellationToken = token }, c =>
        {
            var samples = new double[9];
            var points = new List<PointD>(chains[c].Pixels.Count);
            foreach (var p in chains[c].Pixels) if (gradient.SubPixel(p.X, p.Y, samples) is PointD q) points.Add(q);
            if (points.Count >= minimumPoints) built[c] = new ContourGeometry(points, chains[c].Closed);
        });
        var contours = built.Where(c => c != null).Select(c => c!).ToList();
        // 按起点的行、列排序，使结果与遍历方式无关。
        var ordered = contours.OrderBy(c => Math.Floor(c.Points[0].Y)).ThenBy(c => c.Points[0].X).ToArray();
        return new ContourExtractionResult(frame.FrameId, ordered);
    }

    /// <summary>按需计算 3×3 Sobel 与双线性灰度（图像边界复制），只在边缘像素上求值。</summary>
    private sealed class Gradient
    {
        private readonly byte[] _pixels;
        private readonly int _x0, _y0, _w, _h, _ox, _oy;

        public Gradient(IImageSource image, PixelBounds bounds)
        {
            var info = image.Info;
            // 读取范围外扩 2 像素（不超出图像），使范围边上的 Sobel 与插值都用真实邻域。
            _x0 = Math.Max(0, bounds.X - 2); _y0 = Math.Max(0, bounds.Y - 2);
            int x1 = Math.Min(info.Width, bounds.X + bounds.Width + 2), y1 = Math.Min(info.Height, bounds.Y + bounds.Height + 2);
            _w = x1 - _x0; _h = y1 - _y0; _ox = bounds.X; _oy = bounds.Y;
            _pixels = new byte[_w * _h];
            for (int y = 0; y < _h; y++)
            {
                image.CopyTo((_y0 + y) * info.Stride + _x0, _pixels, y * _w, _w);
            }
            _imageWidth = info.Width; _imageHeight = info.Height;
        }

        private readonly int _imageWidth, _imageHeight;

        private int P(int gx, int gy)
        {
            // 全图坐标，图像边界复制。
            gx = Math.Max(0, Math.Min(_imageWidth - 1, gx)); gy = Math.Max(0, Math.Min(_imageHeight - 1, gy));
            return _pixels[(gy - _y0) * _w + (gx - _x0)];
        }

        private (double Gx, double Gy) Sobel(int gx, int gy)
        {
            int a = P(gx - 1, gy - 1), b = P(gx, gy - 1), c = P(gx + 1, gy - 1);
            int d = P(gx - 1, gy), f = P(gx + 1, gy);
            int g = P(gx - 1, gy + 1), hh = P(gx, gy + 1), i = P(gx + 1, gy + 1);
            return (c + 2 * f + i - a - 2 * d - g, g + 2 * hh + i - a - 2 * b - c);
        }

        private double Gray(double fx, double fy)
        {
            // 像素中心坐标上的双线性灰度（图像边界复制）；离边界较远时直接索引。
            int x0 = (int)Math.Floor(fx), y0 = (int)Math.Floor(fy);
            double ax = fx - x0, ay = fy - y0;
            int lx = x0 - _x0, ly = y0 - _y0;
            if (x0 >= 0 && y0 >= 0 && x0 + 1 < _imageWidth && y0 + 1 < _imageHeight && lx >= 0 && ly >= 0 && lx + 1 < _w && ly + 1 < _h)
            {
                int i = ly * _w + lx;
                return (_pixels[i] * (1 - ax) + _pixels[i + 1] * ax) * (1 - ay) + (_pixels[i + _w] * (1 - ax) + _pixels[i + _w + 1] * ax) * ay;
            }
            return (P(x0, y0) * (1 - ax) + P(x0 + 1, y0) * ax) * (1 - ay) + (P(x0, y0 + 1) * (1 - ax) + P(x0 + 1, y0 + 1) * ax) * ay;
        }

        public PointD? SubPixel(int x, int y, double[] g)
        {
            int gx = _ox + x, gy = _oy + y;
            var (sx, sy) = Sobel(gx, gy);
            double norm = Math.Sqrt(sx * sx + sy * sy);
            if (norm == 0) return new PointD(gx + .5, gy + .5);
            double ux = sx / norm, uy = sy / norm;
            // 沿梯度方向每 0.5 像素取灰度（t = −2 … 2），两端各两点的平均作暗、亮侧电平，求灰度穿过两者中点的位置（离本像素最近的一处）。
            for (int k = 0; k < 9; k++) { double t = (k - 4) * .5; g[k] = Gray(gx + t * ux, gy + t * uy); }
            double level = (g[0] + g[1] + g[7] + g[8]) / 4;
            double best = double.NaN;
            for (int k = 0; k < 8; k++)
            {
                double d0 = g[k] - level, d1 = g[k + 1] - level;
                if (d0 > 0 || d1 <= 0 || d1 == d0) continue;
                double t = (k - 4) * .5 + .5 * (-d0 / (d1 - d0));
                if (double.IsNaN(best) || Math.Abs(t) < Math.Abs(best)) best = t;
            }
            if (double.IsNaN(best) || Math.Abs(best) > .75) return null;
            return new PointD(gx + .5 + best * ux, gy + .5 + best * uy);
        }
    }
}
