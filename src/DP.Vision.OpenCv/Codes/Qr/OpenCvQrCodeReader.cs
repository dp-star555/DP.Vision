using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using DP.Vision.Algorithms;
using OpenCvSharp;

namespace DP.Vision.OpenCv;

/// <summary>
/// OpenCV QR 读码（<c>opencv.qr-code</c>）。只读 QR Code；一维码、DataMatrix 等请选 HALCON 读码实现。
/// 每个读出的码都附带实测模块网格，可直接交给 QR 印刷质量检查。掩码模式下掩码外像素按白色背景处理，不做修复预处理。
/// </summary>
public sealed class OpenCvQrCodeReader : IMaskedBarcodeReader
{
    /// <summary>与其他读码实现一致的中立码制名称。</summary>
    public const string QrFormat = "QR_CODE";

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
        // 借用的原图只读：掩码模式在副本上把掩码外像素涂白。
        using var work = mask == null ? view.Clone() : Masked(view, bounds, mask);
        token.ThrowIfCancellationRequested();

        var direct = DecodeImage(work, 1, "", bounds, token);
        if (direct.Count > 0) return direct;
        // OpenCV 的定位器对高版本码（模块密、校正图形多）常常失败：自己按三个位置探测图形定出四角再解码，仍是原图直接读出。
        direct = DecodeByFinders(work, bounds, token);
        if (direct.Count > 0) return direct;
        // 固定结构受损（如时序图形整模块翻转）时 OpenCV 解不出：恢复固定结构后再解，并标为辅助读出。
        var restored = DecodeRestored(work, bounds, token);
        if (restored.Count == 1) return restored;
        // 掩码内读取不做修复滤波，避免把墨迹扩散进排除区域；直接读取失败就保留未读出。
        if (mask != null) return direct;

        // 原图读不出时依次尝试有限的修复预处理，只接受唯一结果，并在观测里记下所用预处理，
        // 由质量检查报告"原图可读性余量不足"，而不是当作原图直接可读。
        foreach (var (name, repair) in Repairs)
        {
            token.ThrowIfCancellationRequested();
            using var repaired = repair(work);
            double scale = work.Cols / (double)repaired.Cols;
            var result = DecodeImage(repaired, scale, name, bounds, token);
            if (result.Count == 1) return result;
        }
        return Array.Empty<BarcodeObservation>();
    }

    /// <summary>修复预处理，按代价从低到高：去椒盐、收缩外扩墨迹、补细墨迹、全局二值化、缩小（大版本码）、放大（小模块）。</summary>
    private static readonly (string Name, Func<Mat, Mat> Repair)[] Repairs =
    {
        ("median5", src => { var d = new Mat(); Cv2.MedianBlur(src, d, 5); return d; }),
        ("ink_shrink3", src => { var d = new Mat(); using var k = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3)); Cv2.Dilate(src, d, k); return d; }),
        ("ink_grow3", src => { var d = new Mat(); using var k = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3)); Cv2.Erode(src, d, k); return d; }),
        ("otsu", src => { var d = new Mat(); Cv2.Threshold(src, d, 0, 255, ThresholdTypes.Binary | ThresholdTypes.Otsu); return d; }),
        ("half", src => { var d = new Mat(); Cv2.Resize(src, d, new Size(Math.Max(1, src.Cols / 2), Math.Max(1, src.Rows / 2)), 0, 0, InterpolationFlags.Area); return d; }),
        ("double", src => { var d = new Mat(); Cv2.Resize(src, d, new Size(src.Cols * 2, src.Rows * 2), 0, 0, InterpolationFlags.Nearest); return d; }),
    };

    private static IReadOnlyList<BarcodeObservation> DecodeImage(Mat work, double scale, string preprocessing, PixelBounds bounds, CancellationToken token)
    {
        using var detector = new QRCodeDetector();
        if (!detector.DetectMulti(work, out var points) || points.Length < 4) return Array.Empty<BarcodeObservation>();
        token.ThrowIfCancellationRequested();
        detector.DecodeMulti(work, points, out var texts, out var straight);
        try
        {
            var result = new List<BarcodeObservation>();
            for (int i = 0; i < texts.Length && (i + 1) * 4 <= points.Length; i++)
            {
                if (string.IsNullOrEmpty(texts[i])) continue;
                var corners = BoundaryCorners(points.Skip(i * 4).Take(4).ToArray(), scale, bounds);
                var grid = straight != null && i < straight.Length ? Grid(straight[i], corners, work, scale, bounds) : null;
                result.Add(new BarcodeObservation(texts[i]!, QrFormat, bounds, grid, preprocessing, corners));
            }
            return result;
        }
        finally
        {
            if (straight != null) foreach (var m in straight) m?.Dispose();
        }
    }

    /// <summary>按三个位置探测图形定出四角，交给 OpenCV 按给定四角解码。</summary>
    private static IReadOnlyList<BarcodeObservation> DecodeByFinders(Mat work, PixelBounds bounds, CancellationToken token)
    {
        if (FinderQuad(work, token) is not { } found) return Array.Empty<BarcodeObservation>();
        using var detector = new QRCodeDetector();
        using var straight = new Mat();
        string text = detector.Decode(work, found.Quad, straight);
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(text)) return Array.Empty<BarcodeObservation>();
        // 轮廓点是外缘像素的整数位置，与 OpenCV 定位器的四角同一约定。
        var corners = BoundaryCorners(found.Quad, 1, bounds);
        return new[] { new BarcodeObservation(text, QrFormat, bounds, Grid(straight, corners, work, 1, bounds), "", corners) };
    }

    /// <summary>
    /// 位置探测图形完好、但时序或校正图形受损时 OpenCV 解不出：按三个探测图形定出网格，在原图上逐模块取样，
    /// 把固定结构（探测图形、分隔符、时序、校正图形、暗模块）恢复成标准形状，重画一幅干净的码再解码。
    /// 数据区一位不改，所以读出的内容仍由原图的数据模块决定；网格保留原图取样，固定结构的缺陷照样交给印刷检查。
    /// </summary>
    private static IReadOnlyList<BarcodeObservation> DecodeRestored(Mat work, PixelBounds bounds, CancellationToken token)
    {
        if (FinderQuad(work, token) is not { } found) return Array.Empty<BarcodeObservation>();
        var quad = found.Quad;
        double side = Math.Sqrt((quad[1].X - quad[0].X) * (quad[1].X - quad[0].X) + (quad[1].Y - quad[0].Y) * (quad[1].Y - quad[0].Y));
        int estimate = (int)Math.Round(side / found.Module);
        int n = 21 + 4 * (int)Math.Round((estimate - 21) / 4.0);
        if (n < 21 || n > 177) return Array.Empty<BarcodeObservation>();
        const int cell = 8;
        using var toGrid = Cv2.GetPerspectiveTransform(quad, new[] { new Point2f(0, 0), new Point2f(n * cell, 0), new Point2f(n * cell, n * cell), new Point2f(0, n * cell) });
        using var warped = new Mat();
        Cv2.WarpPerspective(work, warped, toGrid, new Size(n * cell, n * cell), InterpolationFlags.Linear, BorderTypes.Replicate);
        using var binary = new Mat();
        Cv2.Threshold(warped, binary, 0, 255, ThresholdTypes.Binary | ThresholdTypes.Otsu);
        token.ThrowIfCancellationRequested();
        var pixels = binary.GetUnsafeGenericIndexer<byte>();
        var sampled = new bool[n * n];
        for (int y = 0; y < n; y++) for (int x = 0; x < n; x++)
        {
            int dark = 0;
            for (int dy = 3; dy <= 4; dy++) for (int dx = 3; dx <= 4; dx++) if (pixels[y * cell + dy, x * cell + dx] < 128) dark++;
            sampled[y * n + x] = dark >= 2;
        }
        var expected = QrFunctionalPattern.Create(n);
        int margin = 4, size = (n + 2 * margin) * cell;
        using var clean = new Mat(size, size, MatType.CV_8UC1, Scalar.All(255));
        for (int y = 0; y < n; y++) for (int x = 0; x < n; x++)
        {
            bool ink = expected[y * n + x] ?? sampled[y * n + x];
            if (ink) clean[new Rect((x + margin) * cell, (y + margin) * cell, cell, cell)].SetTo(Scalar.All(0));
        }
        token.ThrowIfCancellationRequested();
        using var detector = new QRCodeDetector();
        string text = detector.DetectAndDecode(clean, out _, null);
        if (string.IsNullOrEmpty(text)) return Array.Empty<BarcodeObservation>();
        var corners = BoundaryCorners(quad, 1, bounds);
        bool mirrored = FormatDistance(sampled, n, transposed: true) < FormatDistance(sampled, n, transposed: false);
        var grid = mirrored ? null : new BarcodeModuleGrid(n, corners.SelectMany(c => new[] { c.X, c.Y }), sampled);
        return new[] { new BarcodeObservation(text, QrFormat, bounds, grid, "function_patterns", corners) };
    }

    /// <summary>
    /// 用轮廓层级找位置探测图形（外框里套一层、再套一层，最内实心块约占外框面积的 9/49），恰好三个时
    /// 以直角处为左上、按叉积分出右上和左下，取各图形离码心最远的角作为码的外角，右下角取平行四边形。
    /// 只处理单个码；找不到或多于三个时放弃。同时给出由探测图形边长估计的模块尺寸。
    /// </summary>
    private static (Point2f[] Quad, double Module)? FinderQuad(Mat work, CancellationToken token)
    {
        using var binary = new Mat();
        Cv2.Threshold(work, binary, 0, 255, ThresholdTypes.BinaryInv | ThresholdTypes.Otsu);
        Cv2.FindContours(binary, out var contours, out var hierarchy, RetrievalModes.Tree, ContourApproximationModes.ApproxSimple);
        token.ThrowIfCancellationRequested();
        var finders = new List<Point2f[]>();
        double sides = 0;
        for (int i = 0; i < contours.Length && finders.Count <= 3; i++)
        {
            int child = hierarchy[i].Child;
            if (child < 0 || hierarchy[child].Child < 0) continue;
            int inner = hierarchy[child].Child;
            var box = Cv2.MinAreaRect(contours[i]);
            if (box.Size.Width < 7 || box.Size.Height < 7 || Math.Abs(box.Size.Width / box.Size.Height - 1) > .3) continue;
            double area = Cv2.ContourArea(contours[i]);
            double ratio = area > 0 ? Cv2.ContourArea(contours[inner]) / area : 0;
            if (ratio < .12 || ratio > .26) continue;
            finders.Add(box.Points());
            sides += (box.Size.Width + box.Size.Height + 2) / 2;
        }
        if (finders.Count != 3) return null;
        var centers = finders.Select(f => new Point2f(f.Average(p => p.X), f.Average(p => p.Y))).ToArray();
        int tl = Enumerable.Range(0, 3).OrderBy(i =>
        {
            Point2f a = centers[(i + 1) % 3] - centers[i], b = centers[(i + 2) % 3] - centers[i];
            return Math.Abs(a.X * b.X + a.Y * b.Y) / (Math.Sqrt(a.X * a.X + a.Y * a.Y) * Math.Sqrt(b.X * b.X + b.Y * b.Y));
        }).First();
        int first = (tl + 1) % 3, second = (tl + 2) % 3;
        Point2f u = centers[first] - centers[tl], v = centers[second] - centers[tl];
        int tr = u.X * v.Y - u.Y * v.X > 0 ? first : second, bl = tr == first ? second : first;
        var middle = new Point2f((centers[tr].X + centers[bl].X) / 2, (centers[tr].Y + centers[bl].Y) / 2);
        Point2f Far(Point2f[] f) => f.OrderByDescending(p => (p.X - middle.X) * (p.X - middle.X) + (p.Y - middle.Y) * (p.Y - middle.Y)).First();
        Point2f topLeft = Far(finders[tl]), topRight = Far(finders[tr]), bottomLeft = Far(finders[bl]);
        // 外缘像素位置 → 边界坐标，供透视取样（外推方向与 BoundaryCorners 相同）。
        var quad = new[] { topLeft, topRight, topRight + bottomLeft - topLeft, bottomLeft };
        return (quad, sides / 3 / 7);
    }

    /// <summary>
    /// OpenCV 给出的四角是码外缘那一圈像素的整数位置（码自身方向的 左上、右上、右下、左下）。
    /// 中立几何用像素边界坐标：每个角沿远离码中心的方向外推半个像素，轴对齐时恰好落在外缘边界上。
    /// 修复预处理缩放过的图按比例换回原图。
    /// </summary>
    private static PointD[] BoundaryCorners(Point2f[] points, double scale, PixelBounds bounds)
    {
        double cx = points.Average(p => p.X), cy = points.Average(p => p.Y);
        return points.Select(p =>
        {
            double x = p.X + .5 + .5 * Math.Sign(p.X - cx), y = p.Y + .5 + .5 * Math.Sign(p.Y - cy);
            return new PointD(bounds.X + x * scale, bounds.Y + y * scale);
        }).ToArray();
    }

    /// <summary>复制搜索范围，并把不在掩码内的像素设为白色；掩码与搜索范围不相交时报错。</summary>
    private static Mat Masked(Mat view, PixelBounds bounds, RegionGeometry mask)
    {
        var work = new Mat(view.Rows, view.Cols, MatType.CV_8UC1, Scalar.All(255));
        try
        {
            using var inside = new Mat(view.Rows, view.Cols, MatType.CV_8UC1, Scalar.All(0));
            // 直接写行指针（原来每个游程 Row/ColRange 建两个子矩阵且未释放）。
            bool intersects = CvPixels.FillRuns(inside, mask.Runs, bounds.X, bounds.Y, 255) > 0;
            if (!intersects) throw new ArgumentException("Mask and search bounds do not intersect.", nameof(mask));
            view.CopyTo(work, inside);
            return work;
        }
        catch { work.Dispose(); throw; }
    }

    /// <summary>
    /// OpenCV 输出的矫正码图每个模块一个像素、深色为 0；转成中立模块网格，尺寸不合法时不给网格。
    /// 镜像码不给网格：OpenCV 会把镜像码翻正后解码，但四角仍按图像里的几何给出，两者对不上；
    /// 用四角在图像里按模块中心采样，与矫正码图比较，转置后更吻合就是镜像。功能图形规则按标准方向定义，不能套在镜像网格上。
    /// 版本 7 以上 OpenCV 估计的右下角可能偏出一个模块以上，这时用平行四边形（右上 + 左下 − 左上）代替。
    /// </summary>
    private static BarcodeModuleGrid? Grid(Mat straight, PointD[] corners, Mat image, double scale, PixelBounds bounds)
    {
        if (straight == null || straight.Empty() || straight.Rows != straight.Cols || straight.Type() != MatType.CV_8UC1) return null;
        int n = straight.Rows;
        if (n < 21 || n > 177 || (n - 21) % 4 != 0) return null;
        PointD tl = corners[0], tr = corners[1], br = corners[2], bl = corners[3];
        double cross = (tr.X - tl.X) * (bl.Y - tl.Y) - (tr.Y - tl.Y) * (bl.X - tl.X);
        if (cross <= 0) return null;
        var parallel = new PointD(tr.X + bl.X - tl.X, tr.Y + bl.Y - tl.Y);
        double module = Math.Sqrt(cross) / n;
        if (Math.Sqrt((br.X - parallel.X) * (br.X - parallel.X) + (br.Y - parallel.Y) * (br.Y - parallel.Y)) > module) br = parallel;
        var bits = new bool[n * n];
        var indexer = straight.GetUnsafeGenericIndexer<byte>();
        for (int y = 0; y < n; y++) for (int x = 0; x < n; x++) bits[y * n + x] = indexer[y, x] < 128;
        if (FormatDistance(bits, n, transposed: true) < FormatDistance(bits, n, transposed: false)
            || IsMirrored(bits, n, tl, tr, br, bl, image, scale, bounds)) return null;
        return new BarcodeModuleGrid(n, new[] { tl.X, tl.Y, tr.X, tr.Y, br.X, br.Y, bl.X, bl.Y }, bits);
    }

    /// <summary>按四角双线性插值到每个模块中心，在（修复后的）读码图上取样，比较矫正码图与其转置哪个更吻合。</summary>
    private static bool IsMirrored(bool[] bits, int n, PointD tl, PointD tr, PointD br, PointD bl, Mat image, double scale, PixelBounds bounds)
    {
        var pixels = image.GetUnsafeGenericIndexer<byte>();
        int same = 0, transposed = 0;
        for (int y = 0; y < n; y++)
        {
            for (int x = 0; x < n; x++)
            {
                double u = (x + .5) / n, v = (y + .5) / n;
                double px = (1 - u) * (1 - v) * tl.X + u * (1 - v) * tr.X + u * v * br.X + (1 - u) * v * bl.X;
                double py = (1 - u) * (1 - v) * tl.Y + u * (1 - v) * tr.Y + u * v * br.Y + (1 - u) * v * bl.Y;
                int ix = (int)Math.Floor((px - bounds.X) / scale), iy = (int)Math.Floor((py - bounds.Y) / scale);
                if (ix < 0 || iy < 0 || ix >= image.Cols || iy >= image.Rows) continue;
                bool dark = pixels[iy, ix] < 128;
                if (dark == bits[y * n + x]) same++;
                if (dark == bits[x * n + y]) transposed++;
            }
        }
        return transposed > same;
    }

    /// <summary>32 个合法格式信息码（BCH(15,5)，已异或掩码 0x5412）。</summary>
    private static readonly int[] FormatCodes = Enumerable.Range(0, 32).Select(d =>
    {
        int value = d << 10;
        for (int bit = 14; bit >= 10; bit--) if ((value >> bit & 1) != 0) value ^= 0x537 << (bit - 10);
        return ((d << 10) | value) ^ 0x5412;
    }).ToArray();

    /// <summary>
    /// 左上角第一份格式信息与最近合法码的汉明距离。按标准方向读（transposed=false）应接近 0；
    /// 矫正码图本身是镜像时，按转置方向读才接近 0。
    /// </summary>
    private static int FormatDistance(bool[] bits, int n, bool transposed)
    {
        bool At(int x, int y) => transposed ? bits[x * n + y] : bits[y * n + x];
        int code = 0;
        for (int i = 0; i < 6; i++) code = code << 1 | (At(i, 8) ? 1 : 0);
        code = code << 1 | (At(7, 8) ? 1 : 0);
        code = code << 1 | (At(8, 8) ? 1 : 0);
        code = code << 1 | (At(8, 7) ? 1 : 0);
        for (int j = 5; j >= 0; j--) code = code << 1 | (At(8, j) ? 1 : 0);
        int best = 15;
        foreach (int valid in FormatCodes)
        {
            int x = code ^ valid, count = 0;
            while (x != 0) { count += x & 1; x >>= 1; }
            best = Math.Min(best, count);
        }
        return best;
    }
}
