using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace DP.Vision.Algorithms;

/// <summary>float 张量（行优先）。</summary>
public sealed class DeepTensor
{
    /// <summary>创建张量；各维乘积必须等于数据长度。</summary>
    public DeepTensor(IReadOnlyList<int> shape, float[] data)
    {
        if (shape == null) throw new ArgumentNullException(nameof(shape));
        if (data == null) throw new ArgumentNullException(nameof(data));
        if (shape.Count == 0 || shape.Any(d => d < 1)) throw new ArgumentException("张量维度必须为正。", nameof(shape));
        long size = 1; foreach (var d in shape) size *= d;
        if (size != data.Length) throw new ArgumentException("张量维度与数据长度不符。", nameof(data));
        Shape = shape.ToArray(); Data = data;
    }

    /// <summary>形状。</summary>
    public IReadOnlyList<int> Shape { get; }
    /// <summary>数据，行优先。</summary>
    public float[] Data { get; }
    /// <summary>最后一维。</summary>
    public int LastDimension => Shape[Shape.Count - 1];
}

/// <summary>
/// 深度学习网络推理（算子层）：引擎只负责“输入张量 → 输出张量”，图像缩放归一化与分类、检测、分割的后处理由
/// <see cref="DeepVision"/> 统一完成，换引擎不改变结果的含义。模型由实现的初始化参数（模型路径）决定，准备时载入一次。
/// </summary>
[VisionCapability("dl.network", VisionDomains.Recognition, "深度学习推理")]
public interface IDeepNetwork
{
    /// <summary>运行一次。</summary>
    /// <param name="input">NCHW 输入张量，N = 1。</param><param name="token">取消。</param>
    /// <returns>模型的全部输出，按模型声明顺序。</returns>
    IReadOnlyList<DeepTensor> Run(DeepTensor input, CancellationToken token = default);
}

/// <summary>输入缩放方式。</summary>
public enum EDeepResize
{
    /// <summary>直接拉伸到网络尺寸（分类、多数分割模型）。</summary>
    [Description("拉伸")] Stretch,
    /// <summary>等比缩放后居中补边（YOLO 等检测模型），补边灰度 114。</summary>
    [Description("等比补边")] Letterbox
}

/// <summary>网络输入通道顺序。</summary>
public enum EDeepChannels
{
    /// <summary>RGB 三通道（多数 PyTorch 模型）。</summary>
    [Description("RGB")] Rgb,
    /// <summary>BGR 三通道（OpenCV/Caffe 系模型）。</summary>
    [Description("BGR")] Bgr,
    /// <summary>单通道灰度。</summary>
    [Description("灰度")] Gray
}

/// <summary>网络输入预处理：缩放到网络尺寸，按通道 (像素×比例 − 均值)/标准差。</summary>
public sealed class DeepPreprocessing
{
    /// <summary>创建预处理参数。</summary>
    public DeepPreprocessing(int width, int height, EDeepResize resize = EDeepResize.Stretch, EDeepChannels channels = EDeepChannels.Rgb,
        double scale = 1.0 / 255, IReadOnlyList<double>? mean = null, IReadOnlyList<double>? std = null)
    {
        if (width < 8 || width > 4096 || height < 8 || height > 4096) throw new ArgumentOutOfRangeException(nameof(width), "网络输入尺寸须在 8..4096。");
        if (!Enum.IsDefined(typeof(EDeepResize), resize) || !Enum.IsDefined(typeof(EDeepChannels), channels)) throw new ArgumentOutOfRangeException(nameof(resize));
        if (double.IsNaN(scale) || double.IsInfinity(scale) || scale <= 0) throw new ArgumentOutOfRangeException(nameof(scale));
        int c = channels == EDeepChannels.Gray ? 1 : 3;
        Mean = Fill(mean, c, 0, nameof(mean)); Std = Fill(std, c, 1, nameof(std));
        if (Std.Any(s => s <= 0)) throw new ArgumentOutOfRangeException(nameof(std));
        Width = width; Height = height; Resize = resize; Channels = channels; Scale = scale;
    }

    private static double[] Fill(IReadOnlyList<double>? values, int count, double fallback, string name)
    {
        if (values == null || values.Count == 0) return Enumerable.Repeat(fallback, count).ToArray();
        if (values.Count != 1 && values.Count != count || values.Any(v => double.IsNaN(v) || double.IsInfinity(v))) throw new ArgumentException("每个通道一个有限值（或全部共用一个）。", name);
        return values.Count == 1 ? Enumerable.Repeat(values[0], count).ToArray() : values.ToArray();
    }

    /// <summary>网络输入宽。</summary>
    public int Width { get; }
    /// <summary>网络输入高。</summary>
    public int Height { get; }
    /// <summary>缩放方式。</summary>
    public EDeepResize Resize { get; }
    /// <summary>通道顺序。</summary>
    public EDeepChannels Channels { get; }
    /// <summary>像素比例（默认 1/255）。</summary>
    public double Scale { get; }
    /// <summary>各通道均值（在乘比例之后减）。</summary>
    public IReadOnlyList<double> Mean { get; }
    /// <summary>各通道标准差。</summary>
    public IReadOnlyList<double> Std { get; }
    /// <summary>通道数。</summary>
    public int ChannelCount => Channels == EDeepChannels.Gray ? 1 : 3;
}

/// <summary>网络坐标与原图坐标的映射：原图 x = 范围.X + (网络 x − 补边X) / 比例X（像素边界坐标）。</summary>
public sealed class DeepImageMap
{
    internal DeepImageMap(PixelBounds bounds, double scaleX, double scaleY, double padX, double padY, int width, int height)
    { Bounds = bounds; ScaleX = scaleX; ScaleY = scaleY; PadX = padX; PadY = padY; NetworkWidth = width; NetworkHeight = height; }
    /// <summary>原图范围。</summary>
    public PixelBounds Bounds { get; }
    /// <summary>水平比例（网络/原图）。</summary>
    public double ScaleX { get; }
    /// <summary>垂直比例。</summary>
    public double ScaleY { get; }
    /// <summary>左补边，网络像素。</summary>
    public double PadX { get; }
    /// <summary>上补边，网络像素。</summary>
    public double PadY { get; }
    /// <summary>网络输入宽。</summary>
    public int NetworkWidth { get; }
    /// <summary>网络输入高。</summary>
    public int NetworkHeight { get; }
    /// <summary>网络坐标转原图坐标。</summary>
    public PointD ToImage(double x, double y) => new(Bounds.X + (x - PadX) / ScaleX, Bounds.Y + (y - PadY) / ScaleY);
}

/// <summary>一个类别的分数。</summary>
public sealed class DeepClassScore
{
    /// <summary>创建。</summary>
    public DeepClassScore(string label, double score) { Label = label; Score = score; }
    /// <summary>类别名。</summary>
    public string Label { get; }
    /// <summary>概率 0..1。</summary>
    public double Score { get; }
    /// <inheritdoc/>
    public override string ToString() => $"{Label} {Score:P1}";
}

/// <summary>分类结果：最高分类别达到最小分数时完成，否则 low_score。</summary>
public sealed class DeepClassificationResult : IVisionDisplayFact
{
    internal DeepClassificationResult(string frameId, IReadOnlyList<DeepClassScore> classes, double minimumScore, Geometry? area)
    {
        FrameId = frameId; Classes = classes; MinimumScore = minimumScore;
        DisplayItems = area == null ? Array.Empty<VisionDisplayItem>()
            : new[] { new VisionDisplayItem(area, EVisionDisplayRole.Region, Trim(Classes.Count == 0 ? "无类别" : Classes[0].ToString()))
                .WithTone(Status == EAlgorithmStatus.Completed ? EVisionDisplayTone.Ok : EVisionDisplayTone.Ng) };
    }

    internal static string Trim(string s) => s.Length > 64 ? s.Substring(0, 64) : s;

    /// <summary>图像身份。</summary>
    public string FrameId { get; }
    /// <summary>完成状态。</summary>
    public EAlgorithmStatus Status => Classes.Count > 0 && Classes[0].Score >= MinimumScore ? EAlgorithmStatus.Completed : EAlgorithmStatus.InsufficientEvidence;
    /// <summary>未完成原因。</summary>
    public string ReasonCode => Status == EAlgorithmStatus.Completed ? "" : "low_score";
    /// <summary>结果类别；未完成时为空字符串。</summary>
    public string Label => Status == EAlgorithmStatus.Completed ? Classes[0].Label : string.Empty;
    /// <summary>最高概率。</summary>
    public double Score => Classes.Count == 0 ? 0 : Classes[0].Score;
    /// <summary>最小分数。</summary>
    public double MinimumScore { get; }
    /// <summary>各类别概率，从高到低。</summary>
    public IReadOnlyList<DeepClassScore> Classes { get; }
    /// <inheritdoc/>
    public string Summary => Classes.Count == 0 ? "没有类别。" : Status == EAlgorithmStatus.Completed
        ? $"类别 {Label}（{Score:P1}）。" : $"最高 {Classes[0]} 低于最小分数 {MinimumScore:P0}。";
    /// <inheritdoc/>
    public IReadOnlyList<VisionDisplayItem> DisplayItems { get; }
}

/// <summary>一个检测目标（原图坐标的框；跟随定位时框随范围旋转）。</summary>
public sealed class DeepDetection
{
    /// <summary>创建轴对齐框。</summary>
    public DeepDetection(string label, double score, double x, double y, double width, double height)
        : this(label, score, new PointD(x + width / 2, y + height / 2), width, height, 0) { }

    /// <summary>创建可旋转框。</summary>
    /// <param name="label">类别名。</param><param name="score">置信度。</param><param name="center">原图中心。</param>
    /// <param name="width">沿框方向的宽。</param><param name="height">高。</param><param name="angle">框方向（弧度，原图中顺时针为正）。</param>
    public DeepDetection(string label, double score, PointD center, double width, double height, double angle)
    {
        Label = label; Score = score; Width = width; Height = height; Angle = angle;
        X = center.X - width / 2; Y = center.Y - height / 2;
    }
    /// <summary>类别名。</summary>
    public string Label { get; }
    /// <summary>置信度。</summary>
    public double Score { get; }
    /// <summary>未旋转时的左边界（中心 X − 宽/2）。</summary>
    public double X { get; }
    /// <summary>未旋转时的上边界（中心 Y − 高/2）。</summary>
    public double Y { get; }
    /// <summary>宽。</summary>
    public double Width { get; }
    /// <summary>高。</summary>
    public double Height { get; }
    /// <summary>框方向（弧度，原图中顺时针为正）；不跟随定位时为 0。</summary>
    public double Angle { get; }
    /// <summary>中心。</summary>
    public PointD Center => new(X + Width / 2, Y + Height / 2);
    /// <summary>框几何。</summary>
    public RectangleGeometry Box => new(Center, Width, Height, Angle);
    /// <inheritdoc/>
    public override string ToString() => $"{Label} {Score:P0}";
}

/// <summary>检测结果。</summary>
public sealed class DeepDetectionResult : IVisionDisplayFact
{
    internal DeepDetectionResult(string frameId, IReadOnlyList<DeepDetection> detections) { FrameId = frameId; Detections = detections; }
    /// <summary>图像身份。</summary>
    public string FrameId { get; }
    /// <summary>目标，按置信度从高到低。</summary>
    public IReadOnlyList<DeepDetection> Detections { get; }
    /// <summary>目标数。</summary>
    public int Count => Detections.Count;
    /// <inheritdoc/>
    public string Summary => Count == 0 ? "没有目标。" : $"{Count} 个目标：" + string.Join("，", Detections.Take(5)) + (Count > 5 ? "…" : "。");
    /// <inheritdoc/>
    public IReadOnlyList<VisionDisplayItem> DisplayItems => Detections.Select(d => new VisionDisplayItem(d.Box, EVisionDisplayRole.Result, DeepClassificationResult.Trim(d.ToString()))).ToArray();
}

/// <summary>一个分割类别的区域。</summary>
public sealed class DeepSegment
{
    /// <summary>创建。</summary>
    public DeepSegment(string label, RegionGeometry region) { Label = label; Region = region; }
    /// <summary>类别名。</summary>
    public string Label { get; }
    /// <summary>原图精确区域。</summary>
    public RegionGeometry Region { get; }
    /// <summary>面积，像素。</summary>
    public long Area => Region.AreaPixels;
}

/// <summary>语义分割结果：每个前景类别一个区域（类别 0 为背景，不输出）。</summary>
public sealed class DeepSegmentationResult : IVisionDisplayFact
{
    internal DeepSegmentationResult(string frameId, IReadOnlyList<DeepSegment> segments) { FrameId = frameId; Segments = segments; }
    /// <summary>图像身份。</summary>
    public string FrameId { get; }
    /// <summary>各前景类别区域（含空区域）。</summary>
    public IReadOnlyList<DeepSegment> Segments { get; }
    /// <summary>前景总面积。</summary>
    public long Area => Segments.Sum(s => s.Area);
    /// <inheritdoc/>
    public string Summary => Area == 0 ? "没有前景。" : string.Join("，", Segments.Where(s => s.Area > 0).Select(s => $"{s.Label} {s.Area} 像素")) + "。";
    /// <inheritdoc/>
    public IReadOnlyList<VisionDisplayItem> DisplayItems => Segments.Where(s => s.Area > 0)
        .Select(s => new VisionDisplayItem(s.Region, EVisionDisplayRole.Region, DeepClassificationResult.Trim(s.Label))).ToArray();
}

/// <summary>
/// 深度学习工具规则（与引擎无关）：图像 → 输入张量（双线性缩放，像素中心对齐，与 OpenCV INTER_LINEAR 约定相同），
/// 以及分类（softmax 可选）、检测（YOLOv8 输出 [1, 4+C, N] 或 [1, N, 4+C]，逐类 NMS）、分割（[1, C, h, w] 取最大类；C = 1 时按 logit &gt; 0）的后处理。
/// </summary>
public static class DeepVision
{
    /// <summary>把原图范围做成网络输入。</summary>
    public static unsafe DeepTensor Prepare(ImageFrame frame, PixelBounds bounds, DeepPreprocessing options, out DeepImageMap map, CancellationToken token = default)
    {
        if (frame == null) throw new ArgumentNullException(nameof(frame));
        if (options == null) throw new ArgumentNullException(nameof(options));
        if (!bounds.Fits(frame.Image)) throw new ArgumentOutOfRangeException(nameof(bounds));
        var info = frame.Image.Info;
        if (info.Layout == EPixelLayout.Gray16) throw new NotSupportedException("深度学习输入需要8位图像。");
        int w = options.Width, h = options.Height, c = options.ChannelCount, bpp = info.BytesPerPixel;
        double sx = (double)w / bounds.Width, sy = (double)h / bounds.Height, padX = 0, padY = 0;
        int innerW = w, innerH = h;
        if (options.Resize == EDeepResize.Letterbox)
        {
            sx = sy = Math.Min(sx, sy);
            innerW = Math.Max(1, (int)Math.Round(bounds.Width * sx)); innerH = Math.Max(1, (int)Math.Round(bounds.Height * sy));
            padX = (w - innerW) / 2; padY = (h - innerH) / 2;
            sx = (double)innerW / bounds.Width; sy = (double)innerH / bounds.Height;
        }
        map = new DeepImageMap(bounds, sx, sy, padX, padY, w, h);
        var data = new float[c * w * h];
        // 每个通道的仿射：(v·scale − mean)/std = v·a + b；补边灰度 114。
        var a = new float[c]; var b = new float[c]; var pad = new float[c];
        for (int k = 0; k < c; k++) { a[k] = (float)(options.Scale / options.Std[k]); b[k] = (float)(-options.Mean[k] / options.Std[k]); pad[k] = 114 * a[k] + b[k]; }
        for (int k = 0; k < c; k++) for (int i = 0; i < w * h; i++) data[k * w * h + i] = pad[k];
        // 源通道序号：中立布局 → R、G、B。
        bool bgr = info.Layout == EPixelLayout.Bgr24 || info.Layout == EPixelLayout.Bgra32, gray = info.Layout == EPixelLayout.Gray8;
        int ri = gray ? 0 : bgr ? 2 : 0, gi = gray ? 0 : 1, bi = gray ? 0 : bgr ? 0 : 2;
        var source = options.Channels switch { EDeepChannels.Rgb => new[] { ri, gi, bi }, EDeepChannels.Bgr => new[] { bi, gi, ri }, _ => new[] { -1 } };
        // 预先算好列的取样位置与权重。
        var x0 = new int[innerW]; var x1 = new int[innerW]; var fx = new float[innerW];
        for (int x = 0; x < innerW; x++)
        {
            double s = (x + .5) / sx - .5; if (s < 0) s = 0;
            int i0 = Math.Min((int)s, bounds.Width - 1); x0[x] = (bounds.X + i0) * bpp; x1[x] = (bounds.X + Math.Min(i0 + 1, bounds.Width - 1)) * bpp; fx[x] = (float)Math.Min(1, s - i0);
        }
        int ox = (int)padX, oy = (int)padY, plane = w * h;
        using var lease = frame.Image.AcquirePixels();
        byte* basePtr = (byte*)lease.Pointer;
        for (int y = 0; y < innerH; y++)
        {
            if ((y & 63) == 0) token.ThrowIfCancellationRequested();
            double s = (y + .5) / sy - .5; if (s < 0) s = 0;
            int j0 = Math.Min((int)s, bounds.Height - 1), j1 = Math.Min(j0 + 1, bounds.Height - 1);
            float fy = (float)Math.Min(1, s - j0);
            byte* r0 = basePtr + (long)(bounds.Y + j0) * lease.Stride, r1 = basePtr + (long)(bounds.Y + j1) * lease.Stride;
            int row = (oy + y) * w + ox;
            for (int x = 0; x < innerW; x++)
            {
                int p0 = x0[x], p1 = x1[x]; float wx = fx[x];
                for (int k = 0; k < c; k++)
                {
                    float v;
                    if (source[0] < 0)
                    {
                        float t = Gray(r0 + p0, bpp, ri, gi, bi) * (1 - wx) + Gray(r0 + p1, bpp, ri, gi, bi) * wx;
                        float u = Gray(r1 + p0, bpp, ri, gi, bi) * (1 - wx) + Gray(r1 + p1, bpp, ri, gi, bi) * wx;
                        v = t + (u - t) * fy;
                    }
                    else
                    {
                        int ch = source[k];
                        float t = r0[p0 + ch] + (r0[p1 + ch] - r0[p0 + ch]) * wx;
                        float u = r1[p0 + ch] + (r1[p1 + ch] - r1[p0 + ch]) * wx;
                        v = t + (u - t) * fy;
                    }
                    data[k * plane + row + x] = v * a[k] + b[k];
                }
            }
        }
        return new DeepTensor(new[] { 1, c, h, w }, data);
    }

    private static unsafe float Gray(byte* p, int bpp, int ri, int gi, int bi) => bpp == 1 ? p[0] : .299f * p[ri] + .587f * p[gi] + .114f * p[bi];

    /// <summary>分类后处理。</summary>
    /// <param name="frameId">图像身份。</param><param name="output">网络输出（长度 = 类别数）。</param>
    /// <param name="labels">类别名；为空时用序号。</param><param name="softmax">输出是 logit 时为真。</param>
    /// <param name="minimumScore">最小概率。</param><param name="area">可选显示区域。</param>
    public static DeepClassificationResult Classify(string frameId, DeepTensor output, IReadOnlyList<string> labels, bool softmax, double minimumScore, Geometry? area = null)
    {
        if (output == null) throw new ArgumentNullException(nameof(output));
        var names = Names(labels, output.Data.Length);
        var p = output.Data.Select(v => (double)v).ToArray();
        if (softmax)
        {
            double max = p.Max(), sum = 0;
            for (int i = 0; i < p.Length; i++) sum += p[i] = Math.Exp(p[i] - max);
            for (int i = 0; i < p.Length; i++) p[i] /= sum;
        }
        var classes = p.Select((s, i) => new DeepClassScore(names[i], s)).OrderByDescending(s => s.Score).ToArray();
        return new DeepClassificationResult(frameId, classes, minimumScore, area);
    }

    /// <summary>
    /// 把在摆正裁图上得到的检测框换回原图：中心按 <paramref name="cropToImage"/> 映射，框方向加上裁图方向，
    /// 宽高按裁图两轴的尺度换算（裁图须为相似映射，摆正裁剪满足）。
    /// </summary>
    /// <param name="cropResult">裁图上的检测结果。</param><param name="frameId">原图身份。</param>
    /// <param name="cropToImage">裁图坐标到原图坐标。</param><returns>原图坐标的检测结果。</returns>
    public static DeepDetectionResult MapDetections(DeepDetectionResult cropResult, string frameId, CoordinateMatrix2D cropToImage)
    {
        if (cropResult == null) throw new ArgumentNullException(nameof(cropResult));
        if (cropToImage == null) throw new ArgumentNullException(nameof(cropToImage));
        double angle = Math.Atan2(cropToImage.M21, cropToImage.M11);
        double su = Math.Sqrt(cropToImage.M11 * cropToImage.M11 + cropToImage.M21 * cropToImage.M21);
        double sv = Math.Sqrt(cropToImage.M12 * cropToImage.M12 + cropToImage.M22 * cropToImage.M22);
        var mapped = cropResult.Detections.Select(d =>
        {
            var c = cropToImage.Map(new Coordinate2D(d.Center.X, d.Center.Y));
            return new DeepDetection(d.Label, d.Score, new PointD(c.X, c.Y), d.Width * su, d.Height * sv, d.Angle + angle);
        }).ToArray();
        return new DeepDetectionResult(frameId, mapped);
    }

    /// <summary>YOLOv8 风格检测后处理：每个候选取最高类别分数，达到置信度后逐类 NMS，映射回原图。</summary>
    /// <param name="frameId">图像身份。</param><param name="output">网络输出，长度 = (4 + 类别数) × 候选数。</param>
    /// <param name="labels">类别名（决定类别数）。</param><param name="map">输入映射。</param>
    /// <param name="confidence">置信度下限。</param><param name="iou">NMS 交并比上限。</param><param name="maximumCount">最多目标数。</param>
    public static DeepDetectionResult Detect(string frameId, DeepTensor output, IReadOnlyList<string> labels, DeepImageMap map, double confidence, double iou, int maximumCount = 300)
    {
        if (output == null) throw new ArgumentNullException(nameof(output));
        if (labels == null || labels.Count == 0) throw new ArgumentException("检测需要类别名（决定类别数）。", nameof(labels));
        if (map == null) throw new ArgumentNullException(nameof(map));
        int attributes = 4 + labels.Count;
        if (output.Data.Length % attributes != 0) throw new ArgumentException($"检测输出长度 {output.Data.Length} 不是 4+类别数({attributes}) 的整数倍；类别数与模型不符。", nameof(output));
        int n = output.Data.Length / attributes;
        bool rows = output.LastDimension == attributes && n != attributes; // [1, N, 4+C]
        float At(int k, int i) => rows ? output.Data[i * attributes + k] : output.Data[k * n + i];
        var candidates = new List<(int Class, double Score, double X0, double Y0, double X1, double Y1)>();
        for (int i = 0; i < n; i++)
        {
            int best = 0; double score = double.NegativeInfinity;
            for (int k = 0; k < labels.Count; k++) { double s = At(4 + k, i); if (s > score) { score = s; best = k; } }
            if (score < confidence) continue;
            double cx = At(0, i), cy = At(1, i), bw = At(2, i), bh = At(3, i);
            candidates.Add((best, score, cx - bw / 2, cy - bh / 2, cx + bw / 2, cy + bh / 2));
        }
        var kept = new List<(int Class, double Score, double X0, double Y0, double X1, double Y1)>();
        foreach (var c in candidates.OrderByDescending(c => c.Score))
        {
            if (kept.Count >= maximumCount) break;
            if (kept.Any(k => k.Class == c.Class && Iou(k, c) > iou)) continue;
            kept.Add(c);
        }
        var detections = kept.Select(k =>
        {
            var p0 = map.ToImage(k.X0, k.Y0); var p1 = map.ToImage(k.X1, k.Y1);
            double x0 = Clamp(p0.X, map.Bounds.X, map.Bounds.X + map.Bounds.Width), y0 = Clamp(p0.Y, map.Bounds.Y, map.Bounds.Y + map.Bounds.Height);
            double x1 = Clamp(p1.X, map.Bounds.X, map.Bounds.X + map.Bounds.Width), y1 = Clamp(p1.Y, map.Bounds.Y, map.Bounds.Y + map.Bounds.Height);
            return new DeepDetection(labels[k.Class], k.Score, x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0));
        }).Where(d => d.Width > 0 && d.Height > 0).ToArray();
        return new DeepDetectionResult(frameId, detections);
    }

    private static double Clamp(double v, double lo, double hi) => Math.Max(lo, Math.Min(hi, v));

    private static double Iou((int, double, double X0, double Y0, double X1, double Y1) a, (int, double, double X0, double Y0, double X1, double Y1) b)
    {
        double w = Math.Min(a.X1, b.X1) - Math.Max(a.X0, b.X0), h = Math.Min(a.Y1, b.Y1) - Math.Max(a.Y0, b.Y0);
        if (w <= 0 || h <= 0) return 0;
        double inter = w * h, union = (a.X1 - a.X0) * (a.Y1 - a.Y0) + (b.X1 - b.X0) * (b.Y1 - b.Y0) - inter;
        return union <= 0 ? 0 : inter / union;
    }

    /// <summary>语义分割后处理：原图范围内每个像素按其中心映射到输出图（最近邻），取最大类；单类别输出按 logit &gt; 0。</summary>
    /// <param name="frameId">图像身份。</param><param name="output">网络输出 [1, C, h, w]。</param>
    /// <param name="labels">前景类别名：C &gt; 1 时对应类别 1..C−1（类别 0 为背景）；C = 1 时一个名字。为空时用序号。</param>
    /// <param name="map">输入映射。</param><param name="mask">可选原图 Region，与范围取交集。</param><param name="token">取消。</param>
    public static DeepSegmentationResult Segment(string frameId, DeepTensor output, IReadOnlyList<string> labels, DeepImageMap map, RegionGeometry? mask = null, CancellationToken token = default)
    {
        if (output == null) throw new ArgumentNullException(nameof(output));
        if (map == null) throw new ArgumentNullException(nameof(map));
        if (output.Shape.Count != 4 || output.Shape[0] != 1) throw new ArgumentException("分割输出须为 [1, C, h, w]。", nameof(output));
        int classes = output.Shape[1], oh = output.Shape[2], ow = output.Shape[3], plane = oh * ow;
        int foreground = classes == 1 ? 1 : classes - 1;
        var names = Names(labels, foreground);
        // 输出图相对网络输入的比例（输出可比输入小）。
        double kx = (double)ow / map.NetworkWidth, ky = (double)oh / map.NetworkHeight;
        var runs = Enumerable.Range(0, foreground).Select(_ => new List<RegionRun>()).ToArray();
        var bounds = map.Bounds;
        // 性能：先对输出图逐点取一次最大类（输出通常远小于原图），再按“原图列 → 输出列”的单调映射把原图一行
        // 切成若干等列段；连续映射到同一输出行的原图行共享同一组游程，只换行号。结果与逐像素最近邻取类完全相同。
        var classMap = new int[plane];
        for (int o = 0; o < plane; o++)
        {
            if ((o & 65535) == 0) token.ThrowIfCancellationRequested();
            if (classes == 1) { classMap[o] = output.Data[o] > 0 ? 0 : -1; continue; }
            int best = 0; float v = output.Data[o];
            for (int k = 1; k < classes; k++) { float u = output.Data[k * plane + o]; if (u > v) { v = u; best = k; } }
            classMap[o] = best - 1;
        }
        // 等列段：段 i 覆盖原图局部列 [segStart[i], segStart[i+1])，对应输出列 segColumn[i]。
        var segStart = new List<int>(); var segColumn = new List<int>();
        for (int x = 0; x < bounds.Width; x++)
        {
            int column = Math.Max(0, Math.Min(ow - 1, (int)Math.Floor(((x + .5) * map.ScaleX + map.PadX) * kx)));
            if (segColumn.Count == 0 || segColumn[segColumn.Count - 1] != column) { segStart.Add(x); segColumn.Add(column); }
        }
        segStart.Add(bounds.Width);
        var rowRuns = new List<(int Class, int Start, int End)>();
        int cachedRow = -1;
        for (int y = 0; y < bounds.Height; y++)
        {
            if ((y & 63) == 0) token.ThrowIfCancellationRequested();
            int oy = Math.Max(0, Math.Min(oh - 1, (int)Math.Floor(((y + .5) * map.ScaleY + map.PadY) * ky)));
            if (oy != cachedRow)
            {
                cachedRow = oy; rowRuns.Clear();
                int current = -1, start = 0, rowOffset = oy * ow;
                for (int i = 0; i < segColumn.Count; i++)
                {
                    int cls = classMap[rowOffset + segColumn[i]];
                    if (cls == current) continue;
                    if (current >= 0) rowRuns.Add((current, start, segStart[i]));
                    current = cls; start = segStart[i];
                }
                if (current >= 0) rowRuns.Add((current, start, bounds.Width));
            }
            foreach (var r in rowRuns) runs[r.Class].Add(new RegionRun(bounds.Y + y, bounds.X + r.Start, bounds.X + r.End));
        }
        var segments = runs.Select((r, i) =>
        {
            var region = new RegionGeometry(r);
            if (mask != null) region = RegionAnalysisResult.Intersect(region, mask, token);
            return new DeepSegment(names[i], region);
        }).ToArray();
        return new DeepSegmentationResult(frameId, segments);
    }

    private static string[] Names(IReadOnlyList<string>? labels, int count)
    {
        if (labels != null && labels.Count > 0 && labels.Count != count) throw new ArgumentException($"类别名有 {labels.Count} 个，模型输出 {count} 个类别。", nameof(labels));
        return Enumerable.Range(0, count).Select(i => labels != null && labels.Count > 0 ? labels[i] : i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();
    }
}

/// <summary>模型文件读取（各引擎的初始化共用）：限制大小、计算 SHA256 作为身份，可校验期望哈希。</summary>
public static class DeepModelFile
{
    /// <summary>读取模型字节。</summary>
    public static async Task<(byte[] Bytes, string Sha256)> ReadAsync(string path, string? expectedSha256, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("需要模型路径 modelPath。", nameof(path));
        byte[] bytes;
        using (var stream = new FileStream(Path.GetFullPath(path), FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true))
        {
            if (stream.Length < 1 || stream.Length > 1024L * 1024 * 1024) throw new ArgumentException("模型大小不支持（1 B..1 GB）。");
            bytes = new byte[checked((int)stream.Length)]; var offset = 0;
            while (offset < bytes.Length) { var read = await stream.ReadAsync(bytes, offset, bytes.Length - offset, token).ConfigureAwait(false); if (read == 0) throw new EndOfStreamException(); offset += read; }
        }
        string hash;
        using (var sha = SHA256.Create()) hash = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(expectedSha256) && !string.Equals(expectedSha256, hash, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("模型SHA256不匹配。");
        return (bytes, hash);
    }
}
