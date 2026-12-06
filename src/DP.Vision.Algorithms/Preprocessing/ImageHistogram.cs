using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>自动阈值方法。</summary>
public enum EAutoThresholdMethod
{
    /// <summary>最大类间方差（Otsu）：适合前景、背景两个峰都明显的直方图。</summary>
    [Description("最大类间方差(Otsu)")]
    Otsu,
    /// <summary>三角法：适合一个大峰（背景）加一条长尾（小目标）的直方图。</summary>
    [Description("三角法")]
    Triangle
}

/// <summary>
/// 8 位灰度直方图及从它派生的统计量和自动阈值。阈值规则只依赖直方图，所以各引擎只负责数像素，
/// 阈值由这里统一计算，换引擎不会改变阈值。阈值 t 的含义统一为：暗类 = 灰度 ≤ t，亮类 = 灰度 &gt; t。
/// </summary>
public sealed class ImageHistogram
{
    private readonly long[] _counts;

    /// <summary>由 256 个计数构造。</summary>
    /// <param name="counts">第 g 项为灰度 g 的像素数。</param>
    public ImageHistogram(IReadOnlyList<long> counts)
    {
        if (counts == null) throw new ArgumentNullException(nameof(counts));
        if (counts.Count != 256) throw new ArgumentException("直方图必须有256个灰度级。", nameof(counts));
        _counts = new long[256];
        for (int g = 0; g < 256; g++)
        {
            if (counts[g] < 0) throw new ArgumentOutOfRangeException(nameof(counts));
            _counts[g] = counts[g]; Total += counts[g];
        }
    }

    /// <summary>各灰度级像素数。</summary>
    public IReadOnlyList<long> Counts => _counts;
    /// <summary>参与统计的像素数。</summary>
    public long Total { get; }

    /// <summary>平均灰度；没有像素时为 NaN。</summary>
    public double Mean
    {
        get
        {
            if (Total == 0) return double.NaN;
            double sum = 0; for (int g = 0; g < 256; g++) sum += (double)g * _counts[g];
            return sum / Total;
        }
    }

    /// <summary>总体标准差；没有像素时为 NaN。</summary>
    public double StandardDeviation
    {
        get
        {
            if (Total == 0) return double.NaN;
            double mean = Mean, sum = 0;
            for (int g = 0; g < 256; g++) sum += (g - mean) * (g - mean) * _counts[g];
            return Math.Sqrt(sum / Total);
        }
    }

    /// <summary>最小灰度；没有像素时为 -1。</summary>
    public int Minimum { get { for (int g = 0; g < 256; g++) if (_counts[g] > 0) return g; return -1; } }
    /// <summary>最大灰度；没有像素时为 -1。</summary>
    public int Maximum { get { for (int g = 255; g >= 0; g--) if (_counts[g] > 0) return g; return -1; } }

    /// <summary>分位数：累计像素数首次达到 fraction·Total 的灰度级（fraction=0 取最小灰度）。</summary>
    /// <param name="fraction">0..1。</param><returns>灰度级；没有像素时为 -1。</returns>
    public int Percentile(double fraction)
    {
        if (double.IsNaN(fraction) || fraction < 0 || fraction > 1) throw new ArgumentOutOfRangeException(nameof(fraction));
        if (Total == 0) return -1;
        double target = Math.Max(1, Math.Ceiling(fraction * Total)); long sum = 0;
        for (int g = 0; g < 256; g++) { sum += _counts[g]; if (sum >= target) return g; }
        return 255;
    }

    /// <summary>按方法计算阈值。</summary>
    /// <param name="method">方法。</param><returns>阈值 t（暗类 ≤ t）；没有像素时为 -1。</returns>
    public int Threshold(EAutoThresholdMethod method) => method switch
    {
        EAutoThresholdMethod.Otsu => OtsuThreshold(),
        EAutoThresholdMethod.Triangle => TriangleThreshold(),
        _ => throw new ArgumentOutOfRangeException(nameof(method))
    };

    /// <summary>
    /// Otsu：t 使暗类（≤ t）与亮类（&gt; t）的类间方差最大；并列时取最小的 t。
    /// 只有一个灰度级时返回该灰度（整幅归入暗类）。
    /// </summary>
    public int OtsuThreshold()
    {
        if (Total == 0) return -1;
        double total = Total, sumAll = 0;
        for (int g = 0; g < 256; g++) sumAll += (double)g * _counts[g];
        double weight0 = 0, sum0 = 0, best = -1; int threshold = Maximum;
        for (int t = 0; t < 255; t++)
        {
            weight0 += _counts[t]; sum0 += (double)t * _counts[t];
            double weight1 = total - weight0;
            if (weight0 == 0) continue;
            if (weight1 == 0) break;
            double mean0 = sum0 / weight0, mean1 = (sumAll - sum0) / weight1;
            double between = weight0 * weight1 * (mean0 - mean1) * (mean0 - mean1);
            // 相对容差避免浮点抖动让并列结果随引擎或平台变化。
            if (between > best * (1 + 1e-12)) { best = between; threshold = t; }
        }
        return threshold;
    }

    /// <summary>
    /// 三角法（Zack）：从直方图最高峰向距离更远的一端（最远的非零灰度级）连线，
    /// 取峰与该端之间离连线最远的灰度级 b。尾在亮侧时 t = b（暗类含峰），尾在暗侧时 t = b − 1（亮类含峰）。
    /// 并列时取离峰最近的级。只有一个灰度级时返回该灰度。
    /// </summary>
    public int TriangleThreshold()
    {
        if (Total == 0) return -1;
        int min = Minimum, max = Maximum, peak = min;
        for (int g = min; g <= max; g++) if (_counts[g] > _counts[peak]) peak = g;
        if (min == max) return min;
        bool tailBright = max - peak >= peak - min;
        int end = tailBright ? max : min;
        // 连线 (peak, h_peak) → (end, h_end)；距离只比较大小，不必归一。
        double x0 = peak, y0 = _counts[peak], x1 = end, y1 = _counts[end];
        double best = -1; int found = peak;
        int step = tailBright ? 1 : -1;
        for (int g = peak; g != end + step; g += step)
        {
            double distance = Math.Abs((y1 - y0) * g - (x1 - x0) * _counts[g] + x1 * y0 - y1 * x0);
            if (distance > best * (1 + 1e-12)) { best = distance; found = g; }
        }
        return tailBright ? found : Math.Max(0, found - 1);
    }
}

/// <summary>
/// 灰度直方图。只数像素，不做阈值：阈值规则统一在 <see cref="ImageHistogram"/> 里，引擎差异不影响结果。
/// </summary>
[VisionCapability("image.histogram", VisionDomains.Image, "灰度直方图")]
public interface IImageHistogramProvider
{
    /// <summary>统计矩形范围（与可选掩码的交集）内的 Gray8 像素。</summary>
    /// <param name="image">借用的 Gray8 图像。</param><param name="bounds">原图矩形。</param>
    /// <param name="mask">可选原图 Region，与矩形取交集。</param><param name="token">取消。</param>
    /// <returns>直方图；范围内没有像素时 Total 为 0。</returns>
    ImageHistogram Compute(IImageSource image, PixelBounds bounds, RegionGeometry? mask = null, CancellationToken token = default);
}

/// <summary>两个引擎共用的参数检查和托管参考实现。</summary>
public static class ImageHistogramChecks
{
    /// <summary>检查直方图参数。</summary>
    public static void Validate(IImageSource image, PixelBounds bounds, RegionGeometry? mask)
    {
        if (image == null) throw new ArgumentNullException(nameof(image));
        VisionImage.RequireGray8(image, "灰度直方图");
        if (!bounds.Fits(image)) throw new ArgumentOutOfRangeException(nameof(bounds));
        InspectionMask.Validate(mask, image);
    }

    /// <summary>按掩码游程逐行统计（掩码很稀疏时比整块统计快）。</summary>
    public static ImageHistogram FromRuns(IImageSource image, PixelBounds bounds, RegionGeometry mask, CancellationToken token)
    {
        var counts = new long[256]; var row = new byte[image.Info.Width]; int stride = image.Info.Stride, lastRow = -1;
        foreach (var run in mask.Runs)
        {
            token.ThrowIfCancellationRequested();
            if (run.Row < bounds.Y || run.Row >= bounds.Y + bounds.Height) continue;
            int start = Math.Max(run.Start, bounds.X), end = Math.Min(run.EndExclusive, bounds.X + bounds.Width);
            if (end <= start) continue;
            if (run.Row != lastRow) { image.CopyTo(run.Row * stride, row, 0, image.Info.Width); lastRow = run.Row; }
            for (int x = start; x < end; x++) counts[row[x]]++;
        }
        return new ImageHistogram(counts);
    }
}
