using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>差异模型的来源。</summary>
public enum EVariationModelKind
{
    /// <summary>多张已对齐良品：逐像素均值和标准差。</summary>
    [Description("多张良品统计")]
    Statistical,
    /// <summary>单张金样：均值即金样，允许偏差取像素与 8 邻域的最大灰度差（边缘处容差自动变大）。</summary>
    [Description("单张金样")]
    Golden
}

/// <summary>
/// 差异模型（变化模型）：逐像素的期望灰度和允许偏差，是与引擎无关的数据，可以保存、复用。
/// 训练图与检测图必须已对齐、同尺寸（例如都取自“摆正/裁剪”的输出）。
/// </summary>
public sealed class VariationModel
{
    private readonly float[] _mean, _deviation;

    private VariationModel(int width, int height, float[] mean, float[] deviation, int count, EVariationModelKind kind)
    { Width = width; Height = height; _mean = mean; _deviation = deviation; TrainingCount = count; Kind = kind; }

    /// <summary>宽。</summary>
    public int Width { get; }
    /// <summary>高。</summary>
    public int Height { get; }
    /// <summary>训练图数量。</summary>
    public int TrainingCount { get; }
    /// <summary>模型来源。</summary>
    public EVariationModelKind Kind { get; }
    /// <summary>复制期望灰度（行优先）。</summary>
    public float[] CopyMean() => (float[])_mean.Clone();
    /// <summary>复制允许偏差（行优先）。</summary>
    public float[] CopyDeviation() => (float[])_deviation.Clone();

    /// <summary>由多张已对齐良品训练：均值与总体标准差（双精度累加）。</summary>
    /// <param name="goods">至少 2 张同尺寸 Gray8 图像。</param><param name="token">取消。</param>
    public static VariationModel Train(IReadOnlyList<IImageSource> goods, CancellationToken token = default)
    {
        if (goods == null) throw new ArgumentNullException(nameof(goods));
        if (goods.Count < 2) throw new ArgumentException("多张良品统计至少需要 2 张图像；只有一张时请用单张金样。", nameof(goods));
        var (width, height) = Size(goods[0]);
        foreach (var good in goods)
        {
            if (good == null) throw new ArgumentNullException(nameof(goods));
            VisionImage.RequireGray8(good, "差异模型训练");
            if (good.Info.Width != width || good.Info.Height != height) throw new ArgumentException("训练图尺寸必须一致。", nameof(goods));
        }
        var sum = new double[width * height]; var squares = new double[width * height]; var row = new byte[width];
        foreach (var good in goods)
            for (int y = 0; y < height; y++)
            {
                token.ThrowIfCancellationRequested();
                good.CopyTo(y * good.Info.Stride, row, 0, width);
                int offset = y * width;
                for (int x = 0; x < width; x++) { double v = row[x]; sum[offset + x] += v; squares[offset + x] += v * v; }
            }
        var mean = new float[sum.Length]; var deviation = new float[sum.Length]; double n = goods.Count;
        for (int i = 0; i < sum.Length; i++)
        {
            double m = sum[i] / n;
            mean[i] = (float)m; deviation[i] = (float)Math.Sqrt(Math.Max(0, squares[i] / n - m * m));
        }
        return new VariationModel(width, height, mean, deviation, goods.Count, EVariationModelKind.Statistical);
    }

    /// <summary>由单张金样建立：允许偏差 = 该像素与图内 8 邻域的最大灰度差（覆盖边缘处的亚像素错位）。</summary>
    /// <param name="golden">Gray8 金样。</param><param name="token">取消。</param>
    public static VariationModel FromGolden(IImageSource golden, CancellationToken token = default)
    {
        if (golden == null) throw new ArgumentNullException(nameof(golden));
        VisionImage.RequireGray8(golden, "差异模型金样");
        var (width, height) = Size(golden);
        var pixels = new byte[width * height]; var row = new byte[width];
        for (int y = 0; y < height; y++) { golden.CopyTo(y * golden.Info.Stride, row, 0, width); Buffer.BlockCopy(row, 0, pixels, y * width, width); }
        // 8 邻域最大差 = max(3×3 最大值 − g, g − 3×3 最小值)；3×3 极值按行、列可分离计算（只取图内邻点）。
        var rowMax = new byte[pixels.Length]; var rowMin = new byte[pixels.Length];
        for (int y = 0; y < height; y++)
        {
            int o = y * width;
            for (int x = 0; x < width; x++)
            {
                byte a = pixels[o + x], hi = a, lo = a;
                if (x > 0) { byte l = pixels[o + x - 1]; if (l > hi) hi = l; if (l < lo) lo = l; }
                if (x + 1 < width) { byte r = pixels[o + x + 1]; if (r > hi) hi = r; if (r < lo) lo = r; }
                rowMax[o + x] = hi; rowMin[o + x] = lo;
            }
        }
        var mean = new float[pixels.Length]; var deviation = new float[pixels.Length];
        for (int y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            int o = y * width, up = y > 0 ? o - width : o, down = y + 1 < height ? o + width : o;
            for (int x = 0; x < width; x++)
            {
                int hi = Math.Max(rowMax[o + x], Math.Max(rowMax[up + x], rowMax[down + x]));
                int lo = Math.Min(rowMin[o + x], Math.Min(rowMin[up + x], rowMin[down + x]));
                int g = pixels[o + x];
                mean[o + x] = g; deviation[o + x] = Math.Max(hi - g, g - lo);
            }
        }
        return new VariationModel(width, height, mean, deviation, 1, EVariationModelKind.Golden);
    }

    /// <summary>
    /// 按容差生成逐像素上下限：上限 U = 均值 + max(绝对容差, 相对容差·偏差)，下限 L = 均值 − max(绝对容差, 相对容差·偏差)。
    /// 灰度 &gt; U 为偏亮、&lt; L 为偏暗；为让各引擎逐像素一致，上下限预先换成整数：偏亮 ⇔ g &gt; floor(U)，偏暗 ⇔ g &lt; ceil(L)，钳位到 0..255。
    /// </summary>
    /// <param name="absoluteTolerance">绝对容差（灰度级），0..255；防止偏差很小的平坦区域过敏。</param>
    /// <param name="relativeTolerance">相对容差（偏差的倍数），0..100；多张良品常取 2..4，金样常取 1..2。</param>
    public VariationLimits Prepare(double absoluteTolerance, double relativeTolerance)
    {
        if (double.IsNaN(absoluteTolerance) || absoluteTolerance < 0 || absoluteTolerance > 255) throw new ArgumentOutOfRangeException(nameof(absoluteTolerance), "绝对容差必须为0..255。");
        if (double.IsNaN(relativeTolerance) || relativeTolerance < 0 || relativeTolerance > 100) throw new ArgumentOutOfRangeException(nameof(relativeTolerance), "相对容差必须为0..100。");
        var upper = new byte[_mean.Length]; var lower = new byte[_mean.Length];
        for (int i = 0; i < upper.Length; i++)
        {
            double tolerance = Math.Max(absoluteTolerance, relativeTolerance * _deviation[i]);
            double high = Math.Floor(_mean[i] + tolerance), low = Math.Ceiling(_mean[i] - tolerance);
            upper[i] = high >= 255 ? (byte)255 : high <= 0 ? (byte)0 : (byte)high;
            lower[i] = low >= 255 ? (byte)255 : low <= 0 ? (byte)0 : (byte)low;
        }
        return new VariationLimits(Width, Height, upper, lower, absoluteTolerance, relativeTolerance);
    }

    private static (int Width, int Height) Size(IImageSource image)
    {
        if ((long)image.Info.Width * image.Info.Height > 16777216) throw new ArgumentException("图像超过1600万像素预算。");
        return (image.Info.Width, image.Info.Height);
    }
}

/// <summary>差异模型按容差准备好的整数上下限：偏亮 ⇔ g &gt; 上限，偏暗 ⇔ g &lt; 下限。引擎按实例缓存自己的内部表示。</summary>
public sealed class VariationLimits
{
    private readonly byte[] _upper, _lower;

    internal VariationLimits(int width, int height, byte[] upper, byte[] lower, double absolute, double relative)
    { Width = width; Height = height; _upper = upper; _lower = lower; AbsoluteTolerance = absolute; RelativeTolerance = relative; }

    /// <summary>宽。</summary>
    public int Width { get; }
    /// <summary>高。</summary>
    public int Height { get; }
    /// <summary>绝对容差。</summary>
    public double AbsoluteTolerance { get; }
    /// <summary>相对容差。</summary>
    public double RelativeTolerance { get; }
    /// <summary>复制上限（行优先）。</summary>
    public byte[] CopyUpper() => (byte[])_upper.Clone();
    /// <summary>复制下限（行优先）。</summary>
    public byte[] CopyLower() => (byte[])_lower.Clone();
    /// <summary>托管参考：像素是否偏亮。</summary>
    public bool IsBrighter(int index, byte gray) => gray > _upper[index];
    /// <summary>托管参考：像素是否偏暗。</summary>
    public bool IsDarker(int index, byte gray) => gray < _lower[index];
}

/// <summary>差异比较结果：同帧的偏亮、偏暗区域（原图坐标）。</summary>
public sealed class VariationComparison : IVisionDisplayFact
{
    /// <summary>创建结果。</summary>
    public VariationComparison(string frameId, int width, int height, RegionGeometry brighter, RegionGeometry darker)
    {
        if (string.IsNullOrWhiteSpace(frameId)) throw new ArgumentException("需要图像身份。", nameof(frameId));
        FrameId = frameId; Width = width; Height = height;
        Brighter = brighter ?? throw new ArgumentNullException(nameof(brighter));
        Darker = darker ?? throw new ArgumentNullException(nameof(darker));
    }
    /// <summary>图像身份。</summary>
    public string FrameId { get; }
    /// <summary>宽。</summary>
    public int Width { get; }
    /// <summary>高。</summary>
    public int Height { get; }
    /// <summary>比上限亮的像素。</summary>
    public RegionGeometry Brighter { get; }
    /// <summary>比下限暗的像素。</summary>
    public RegionGeometry Darker { get; }
    /// <inheritdoc/>
    public string Summary => $"偏亮 {Brighter.AreaPixels} 像素，偏暗 {Darker.AreaPixels} 像素。";
    /// <inheritdoc/>
    [Browsable(false)]
    public IReadOnlyList<VisionDisplayItem> DisplayItems => new[]
    {
        new VisionDisplayItem(Brighter, EVisionDisplayRole.Region, $"偏亮 {Brighter.AreaPixels}"),
        new VisionDisplayItem(Darker, EVisionDisplayRole.Region, $"偏暗 {Darker.AreaPixels}")
    };
    /// <inheritdoc/>
    public EAlgorithmStatus Status => EAlgorithmStatus.Completed;

    /// <summary>把偏亮、偏暗区域按连通分量转成统一缺陷（可测灰度与对比度）。</summary>
    /// <param name="brightCode">偏亮缺陷类别。</param><param name="darkCode">偏暗缺陷类别。</param>
    /// <param name="minimumArea">最小缺陷面积。</param><param name="image">可选原图，用于测灰度。</param><param name="token">取消。</param>
    public VisionDefectSet ToDefects(string brightCode = "偏亮", string darkCode = "偏暗", int minimumArea = 1, IImageSource? image = null, CancellationToken token = default)
    {
        var bright = VisionDefectSet.FromRegions(FrameId, brightCode, RegionConnectivity.Split(Brighter, true, minimumArea, token), image, token: token);
        var dark = VisionDefectSet.FromRegions(FrameId, darkCode, RegionConnectivity.Split(Darker, true, minimumArea, token), image, token: token);
        return new VisionDefectSet(FrameId, EAlgorithmStatus.Completed, bright.Defects.Concat(dark.Defects));
    }
}

/// <summary>差异模型比较：逐像素与准备好的上下限比较，结果限定在矩形（与可选掩码的交集）内。</summary>
[VisionCapability("surface.variation", VisionDomains.Inspection, "差异模型检测")]
public interface IVariationInspector
{
    /// <summary>比较一帧。</summary>
    /// <param name="frame">已对齐、与模型同尺寸的 Gray8 帧。</param><param name="limits">准备好的上下限。</param>
    /// <param name="bounds">原图矩形范围。</param><param name="mask">可选原图 Region。</param><param name="token">取消。</param>
    VariationComparison Compare(ImageFrame frame, VariationLimits limits, PixelBounds bounds, RegionGeometry? mask = null, CancellationToken token = default);
}

/// <summary>两个引擎共用的参数检查。</summary>
public static class VariationChecks
{
    /// <summary>检查参数。</summary>
    public static void Validate(ImageFrame frame, VariationLimits limits, PixelBounds bounds, RegionGeometry? mask)
    {
        if (frame == null) throw new ArgumentNullException(nameof(frame));
        if (limits == null) throw new ArgumentNullException(nameof(limits));
        VisionImage.RequireGray8(frame.Image, "差异模型检测");
        if (frame.Image.Info.Width != limits.Width || frame.Image.Info.Height != limits.Height) throw new ArgumentException("图像尺寸与差异模型不一致（检测图需与训练图同样对齐、裁剪）。");
        if (!bounds.Fits(frame.Image)) throw new ArgumentOutOfRangeException(nameof(bounds));
        InspectionMask.Validate(mask, frame.Image);
    }
}
