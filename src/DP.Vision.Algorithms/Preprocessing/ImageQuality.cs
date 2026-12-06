using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>
/// 清晰度测量结果（对焦评价）。两种常用指标，都只在“3×3 邻域完全落在图像内”的像素上统计（图像最外一圈像素不参与），
/// 邻域取自整幅图，不被矩形范围截断：
/// <list type="bullet">
/// <item>拉普拉斯方差：L = 上 + 下 + 左 + 右 − 4·中心，取 L 的总体方差。对噪声敏感，适合纹理细的画面。</item>
/// <item>Tenengrad：3×3 Sobel 的 Gx² + Gy² 的平均值。对噪声较稳，适合边缘清楚的画面。</item>
/// </list>
/// 两个值都随画面内容和亮度变化，只能在同一场景下比较（如调焦时取最大、生产中与清晰样图的读数比较）。
/// </summary>
public sealed class SharpnessResult
{
    /// <summary>创建结果。</summary>
    public SharpnessResult(string frameId, long pixelCount, double laplacianVariance, double tenengrad)
    {
        if (string.IsNullOrWhiteSpace(frameId) || pixelCount < 0 || double.IsNaN(laplacianVariance) || laplacianVariance < 0 || double.IsNaN(tenengrad) || tenengrad < 0)
            throw new ArgumentException("Invalid sharpness statistics.");
        FrameId = frameId; PixelCount = pixelCount; LaplacianVariance = laplacianVariance; Tenengrad = tenengrad;
    }

    /// <summary>图像身份。</summary>
    public string FrameId { get; }
    /// <summary>参与统计的像素数；为 0 时两个指标都为 0。</summary>
    public long PixelCount { get; }
    /// <summary>拉普拉斯方差。</summary>
    public double LaplacianVariance { get; }
    /// <summary>Tenengrad（Sobel 梯度平方均值）。</summary>
    public double Tenengrad { get; }

    /// <summary>由整数累加量得到结果（各实现共用，保证同样的像素得到同样的值）。</summary>
    /// <param name="frameId">图像身份。</param><param name="count">像素数。</param>
    /// <param name="laplacianSum">ΣL。</param><param name="laplacianSquares">ΣL²。</param><param name="gradientSquares">Σ(Gx²+Gy²)。</param>
    public static SharpnessResult FromSums(string frameId, long count, double laplacianSum, double laplacianSquares, double gradientSquares)
    {
        if (count == 0) return new SharpnessResult(frameId, 0, 0, 0);
        double mean = laplacianSum / count;
        return new SharpnessResult(frameId, count, Math.Max(0, laplacianSquares / count - mean * mean), gradientSquares / count);
    }

    /// <inheritdoc/>
    public override string ToString() => string.Format(CultureInfo.InvariantCulture, "拉普拉斯方差 {0:F1}，Tenengrad {1:F1}（{2} 像素）", LaplacianVariance, Tenengrad, PixelCount);
}

/// <summary>清晰度测量（对焦评价）。</summary>
[VisionCapability("image.sharpness", VisionDomains.Image, "清晰度")]
public interface IImageSharpnessMeter
{
    /// <summary>在矩形（与可选掩码的交集）内测量清晰度。</summary>
    /// <param name="frame">借用的 Gray8 帧。</param><param name="bounds">原图矩形。</param>
    /// <param name="mask">可选原图 Region。</param><param name="token">取消。</param>
    SharpnessResult Measure(ImageFrame frame, PixelBounds bounds, RegionGeometry? mask = null, CancellationToken token = default);
}

/// <summary>
/// 多帧平均：同尺寸 Gray8 图逐像素求平均，降低随机噪声（N 帧噪声约降为 1/√N），用于静止画面的高精度测量或标定。
/// 结果 = floor((Σ + ⌊N/2⌋) / N)，即平均值四舍五入（.5 向上），各引擎逐像素相同。
/// </summary>
[VisionCapability("image.average", VisionDomains.Image, "多帧平均")]
public interface IImageAverager
{
    /// <summary>求平均。</summary>
    /// <param name="images">2..64 幅同尺寸 Gray8 图像（借用）。</param><param name="token">取消。</param>
    /// <returns>新 Gray8 图像，调用者拥有。</returns>
    IImageSource Average(IReadOnlyList<IImageSource> images, CancellationToken token = default);
}

/// <summary>成像质量能力共用的检查与规则。</summary>
public static class ImageQualityChecks
{
    /// <summary>最多平均帧数。</summary>
    public const int MaximumFrames = 64;

    /// <summary>清晰度参数检查。</summary>
    public static void Sharpness(ImageFrame frame, PixelBounds bounds, RegionGeometry? mask)
    {
        if (frame == null) throw new ArgumentNullException(nameof(frame));
        VisionImage.RequireGray8(frame.Image, "清晰度");
        if (!bounds.Fits(frame.Image)) throw new ArgumentOutOfRangeException(nameof(bounds));
        if ((long)frame.Image.Info.Width * frame.Image.Info.Height > 16777216) throw new ArgumentException("Image exceeds the 16M pixel budget.");
        InspectionMask.Validate(mask, frame.Image);
    }

    /// <summary>参与清晰度统计的矩形：范围去掉图像最外一圈；没有像素时为空。</summary>
    public static PixelBounds? Interior(PixelBounds bounds, int width, int height)
    {
        int x0 = Math.Max(bounds.X, 1), y0 = Math.Max(bounds.Y, 1);
        int x1 = Math.Min(bounds.X + bounds.Width, width - 1), y1 = Math.Min(bounds.Y + bounds.Height, height - 1);
        return x1 <= x0 || y1 <= y0 ? null : new PixelBounds(x0, y0, x1 - x0, y1 - y0);
    }

    /// <summary>多帧平均参数检查。</summary>
    public static void Average(IReadOnlyList<IImageSource> images)
    {
        if (images == null) throw new ArgumentNullException(nameof(images));
        if (images.Count < 2 || images.Count > MaximumFrames) throw new ArgumentOutOfRangeException(nameof(images), "多帧平均需要2..64幅图像。");
        var first = images[0] ?? throw new ArgumentNullException(nameof(images));
        foreach (var image in images)
        {
            if (image == null) throw new ArgumentNullException(nameof(images));
            VisionImage.RequireGray8(image, "多帧平均");
            if (image.Info.Width != first.Info.Width || image.Info.Height != first.Info.Height) throw new ArgumentException("多帧平均的图像尺寸必须相同。", nameof(images));
        }
        if ((long)first.Info.Width * first.Info.Height > 16777216) throw new ArgumentException("Image exceeds the 16M pixel budget.");
    }
}

/// <summary>成像质量判定限值；为空的项不判定。</summary>
public sealed class ImageQualityLimits
{
    /// <summary>平均灰度下限。</summary>
    public double? MinimumMean { get; set; }
    /// <summary>平均灰度上限。</summary>
    public double? MaximumMean { get; set; }
    /// <summary>过曝比例上限（灰度 ≥ <see cref="BrightLevel"/> 的像素占比，0..1）。</summary>
    public double? MaximumBrightFraction { get; set; }
    /// <summary>欠曝比例上限（灰度 ≤ <see cref="DarkLevel"/> 的像素占比，0..1）。</summary>
    public double? MaximumDarkFraction { get; set; }
    /// <summary>算作过曝的灰度。</summary>
    public int BrightLevel { get; set; } = 250;
    /// <summary>算作欠曝的灰度。</summary>
    public int DarkLevel { get; set; } = 5;
    /// <summary>拉普拉斯方差下限。</summary>
    public double? MinimumLaplacianVariance { get; set; }
    /// <summary>Tenengrad 下限。</summary>
    public double? MinimumTenengrad { get; set; }
}

/// <summary>
/// 成像质量结果：曝光（来自直方图）+ 清晰度，并按限值给出合格与不合格原因。用于产线自检：
/// 光源衰减、曝光漂移、镜头脏污或失焦时及早报警，而不是让后面的检测静默出错。
/// </summary>
public sealed class ImageQualityResult : IVisionDisplayFact
{
    internal ImageQualityResult(string frameId, ImageHistogram histogram, SharpnessResult? sharpness, ImageQualityLimits limits, Geometry? area)
    {
        FrameId = frameId; Sharpness = sharpness;
        PixelCount = histogram.Total;
        Mean = histogram.Mean; StandardDeviation = histogram.StandardDeviation; Minimum = histogram.Minimum; Maximum = histogram.Maximum;
        long bright = 0, dark = 0;
        for (int g = 0; g < 256; g++)
        {
            if (g >= limits.BrightLevel) bright += histogram.Counts[g];
            if (g <= limits.DarkLevel) dark += histogram.Counts[g];
        }
        BrightFraction = PixelCount == 0 ? 0 : (double)bright / PixelCount;
        DarkFraction = PixelCount == 0 ? 0 : (double)dark / PixelCount;
        var reasons = new List<string>();
        if (PixelCount == 0) reasons.Add("范围内没有像素");
        else
        {
            if (limits.MinimumMean is double lo && Mean < lo) reasons.Add(F("偏暗：平均灰度 {0:F1} < {1:F1}", Mean, lo));
            if (limits.MaximumMean is double hi && Mean > hi) reasons.Add(F("偏亮：平均灰度 {0:F1} > {1:F1}", Mean, hi));
            if (limits.MaximumBrightFraction is double b && BrightFraction > b) reasons.Add(F("过曝 {0:P2} > {1:P2}", BrightFraction, b));
            if (limits.MaximumDarkFraction is double d && DarkFraction > d) reasons.Add(F("欠曝 {0:P2} > {1:P2}", DarkFraction, d));
        }
        if (limits.MinimumLaplacianVariance is double lv && (sharpness == null || sharpness.LaplacianVariance < lv))
            reasons.Add(F("拉普拉斯方差 {0:F1} < {1:F1}", sharpness?.LaplacianVariance ?? 0, lv));
        if (limits.MinimumTenengrad is double tg && (sharpness == null || sharpness.Tenengrad < tg))
            reasons.Add(F("Tenengrad {0:F1} < {1:F1}", sharpness?.Tenengrad ?? 0, tg));
        Reasons = reasons;
        DisplayItems = area == null ? Array.Empty<VisionDisplayItem>()
            : new[] { new VisionDisplayItem(area, EVisionDisplayRole.Region, Passed ? "成像OK" : "成像NG").WithTone(Passed ? EVisionDisplayTone.Ok : EVisionDisplayTone.Ng) };
    }

    private static string F(string format, params object[] args) => string.Format(CultureInfo.InvariantCulture, format, args);

    /// <summary>图像身份。</summary>
    public string FrameId { get; }
    /// <summary>是否全部限值合格。</summary>
    public bool Passed => Reasons.Count == 0;
    /// <summary>不合格原因。</summary>
    public IReadOnlyList<string> Reasons { get; }
    /// <summary>统计像素数。</summary>
    public long PixelCount { get; }
    /// <summary>平均灰度。</summary>
    public double Mean { get; }
    /// <summary>灰度标准差（对比度）。</summary>
    public double StandardDeviation { get; }
    /// <summary>最小灰度。</summary>
    public int Minimum { get; }
    /// <summary>最大灰度。</summary>
    public int Maximum { get; }
    /// <summary>过曝像素比例。</summary>
    public double BrightFraction { get; }
    /// <summary>欠曝像素比例。</summary>
    public double DarkFraction { get; }
    /// <summary>清晰度；没有测量时为空。</summary>
    public SharpnessResult? Sharpness { get; }

    /// <inheritdoc/>
    public string Summary => F("平均 {0:F1}，标准差 {1:F1}，过曝 {2:P2}，欠曝 {3:P2}{4}；{5}", Mean, StandardDeviation, BrightFraction, DarkFraction,
        Sharpness == null ? "" : "，" + Sharpness, Passed ? "合格" : string.Join("；", Reasons));

    /// <inheritdoc/>
    public IReadOnlyList<VisionDisplayItem> DisplayItems { get; }
}

/// <summary>成像质量判定规则（与引擎无关）：引擎只给出直方图和清晰度累加量。</summary>
public static class ImageQuality
{
    /// <summary>判定。</summary>
    /// <param name="frameId">图像身份。</param><param name="histogram">范围内直方图。</param>
    /// <param name="sharpness">可选清晰度。</param><param name="limits">限值。</param><param name="area">可选显示区域。</param>
    public static ImageQualityResult Judge(string frameId, ImageHistogram histogram, SharpnessResult? sharpness, ImageQualityLimits limits, Geometry? area = null)
    {
        if (string.IsNullOrWhiteSpace(frameId)) throw new ArgumentException("需要图像身份。", nameof(frameId));
        if (histogram == null) throw new ArgumentNullException(nameof(histogram));
        if (limits == null) throw new ArgumentNullException(nameof(limits));
        if (limits.BrightLevel < 0 || limits.BrightLevel > 255 || limits.DarkLevel < 0 || limits.DarkLevel > 255) throw new ArgumentOutOfRangeException(nameof(limits));
        if (sharpness != null && sharpness.FrameId != frameId) throw new ArgumentException("清晰度不属于同一帧。", nameof(sharpness));
        return new ImageQualityResult(frameId, histogram, sharpness, limits, area);
    }
}
