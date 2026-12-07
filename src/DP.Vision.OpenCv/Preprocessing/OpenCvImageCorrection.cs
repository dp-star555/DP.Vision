using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using DP.Vision.Algorithms;
using OpenCvSharp;

namespace DP.Vision.OpenCv;

/// <summary>
/// OpenCV 灰度直方图（<c>opencv.histogram</c>）。整块用 <c>calcHist</c>（零拷贝借用原图）；有掩码时把掩码在矩形内渲染成 8 位图作 calcHist 的 mask。
/// calcHist 输出 float 计数，像素预算 1600 万 ≤ 2²⁴，计数精确。
/// </summary>
public sealed class OpenCvImageHistogram : IImageHistogramProvider
{
    /// <inheritdoc/>
    public ImageHistogram Compute(IImageSource image, PixelBounds bounds, RegionGeometry? mask = null, CancellationToken token = default)
    {
        ImageHistogramChecks.Validate(image, bounds, mask);
        token.ThrowIfCancellationRequested();
        using var source = CvPixels.Borrow(image);
        using var roi = new Mat(source, CvPixels.Rect(bounds));
        using var hist = new Mat();
        if (mask == null) Cv2.CalcHist(new[] { roi }, new[] { 0 }, null, hist, 1, new[] { 256 }, new[] { new Rangef(0, 256) });
        else
        {
            using var rendered = InspectionMask.ToImage(mask, bounds, token);
            using var maskMat = CvPixels.Borrow(rendered);
            Cv2.CalcHist(new[] { roi }, new[] { 0 }, maskMat, hist, 1, new[] { 256 }, new[] { new Rangef(0, 256) });
        }
        var counts = new long[256];
        for (int g = 0; g < 256; g++) counts[g] = (long)Math.Round(hist.At<float>(g));
        return new ImageHistogram(counts);
    }
}

/// <summary>
/// OpenCV 动态阈值（<c>opencv.dynamic-threshold</c>）。设计要点：
/// <list type="bullet">
/// <item>不用 8 位 <c>blur</c> 再比较：它用浮点比例舍入，大窗口时可能和精确的 round(S/n) 差 1。这里用 <c>boxFilter</c>(CV_32S, 不归一) 得到精确窗口和 S，
/// 把 "round(S/n) 与 g 比较" 化成纯整数不等式（n 为奇数）：亮 S ≤ (g−d)·n + (n−1)/2，暗 S ≥ (g+d)·n − (n−1)/2，每个极性一次 convertTo + compare，全部是 SIMD 整块运算。</item>
/// <item>只在矩形外扩 r 的支撑区内计算，原图边界用 Reflect101，与契约一致。</item>
/// </list>
/// </summary>
public sealed class OpenCvDynamicThreshold : IRegionDynamicThreshold
{
    /// <inheritdoc/>
    public RegionAnalysisResult Threshold(ImageFrame frame, PixelBounds bounds, int radius, int offset, EDynamicThresholdPolarity polarity,
        RegionGeometry? mask = null, CancellationToken token = default)
    {
        DynamicThresholdChecks.Validate(frame, bounds, radius, offset, polarity, mask);
        token.ThrowIfCancellationRequested();
        var info = frame.Image.Info;
        int n = (2 * radius + 1) * (2 * radius + 1), size = 2 * radius + 1, half = (n - 1) / 2;
        using var source = CvPixels.Borrow(frame.Image);
        using var sums = new Mat(); using var limit = new Mat(); using var selected = new Mat(); using var dark = new Mat();
        var runs = new List<RegionRun>();
        // 按行条带处理：32S 的窗口和与界限图只有条带大小，留在缓存里（整幅 32S 中间图 5MP 就是 2×20 MB，分配和搬运比计算还慢）。
        // 条带是原图的子矩阵：BoxFilter 在非 BORDER_ISOLATED 时直接读父图里条带外的真实邻域，只有原图边界按 Reflect101 外推，
        // 所以与整幅计算逐像素相同（契约的支撑区 = 范围外扩半径，正是这些邻域）。
        for (int y0 = 0; y0 < bounds.Height; y0 += StripRows)
        {
            token.ThrowIfCancellationRequested();
            int rows = Math.Min(StripRows, bounds.Height - y0);
            using var gray = new Mat(source, new Rect(bounds.X, bounds.Y + y0, bounds.Width, rows));
            Cv2.BoxFilter(gray, sums, MatType.CV_32S, new Size(size, size), new Point(-1, -1), normalize: false, BorderTypes.Reflect101);
            if (polarity != EDynamicThresholdPolarity.Dark)
            {
                // 亮：g − round(S/n) ≥ d ⇔ S < (g − d + ½)·n ⇔ S ≤ (g − d)·n + (n−1)/2（S 为整数、n 为奇数）
                gray.ConvertTo(limit, MatType.CV_32S, n, -(double)offset * n + half);
                Cv2.Compare(sums, limit, selected, CmpType.LE);
            }
            if (polarity != EDynamicThresholdPolarity.Light)
            {
                // 暗：round(S/n) − g ≥ d ⇔ S ≥ (g + d − ½)·n ⇔ S ≥ (g + d)·n − (n−1)/2
                gray.ConvertTo(limit, MatType.CV_32S, n, (double)offset * n - half);
                if (polarity == EDynamicThresholdPolarity.Dark) Cv2.Compare(sums, limit, selected, CmpType.GE);
                else
                {
                    Cv2.Compare(sums, limit, dark, CmpType.GE);
                    Cv2.BitwiseOr(selected, dark, selected);
                }
            }
            OpenCvRegionProcessor.ReadInto(runs, selected, bounds.X, bounds.Y + y0, token);
        }
        var region = new RegionGeometry(runs);
        if (mask != null) region = RegionAnalysisResult.Intersect(region, mask, token);
        return new RegionAnalysisResult(frame.FrameId, info.Width, info.Height, region);
    }

    /// <summary>条带行数：32S 中间图每条约 width×128×4B，5MP/16MP 下都在 L2/L3 内。</summary>
    private const int StripRows = 128;
}

/// <summary>
/// OpenCV 平场校正（<c>opencv.flat-field</c>）。设计要点：增益表按模型实例缓存成 CV_32F Mat（只转换一次）；
/// 每帧只有一次 <c>multiply</c>(8U × 32F → 8U，OpenCV 内部按块转换，不生成整幅浮点中间图)，有暗参考时先做一次饱和减法
/// （g − 暗 为负时乘正增益仍为负，饱和到 0 与先减后饱和等价）。结果直接写进池化输出缓冲。
/// </summary>
public sealed class OpenCvFlatFieldCorrector : IFlatFieldCorrector
{
    private static readonly ConditionalWeakTable<FlatFieldModel, Prepared> Cache = new ConditionalWeakTable<FlatFieldModel, Prepared>();

    /// <inheritdoc/>
    public IImageSource Correct(IImageSource image, FlatFieldModel model, CancellationToken token = default)
    {
        ImageCorrectionChecks.FlatField(image, model);
        token.ThrowIfCancellationRequested();
        var prepared = Cache.GetValue(model, m => new Prepared(m));
        using var source = CvPixels.Borrow(image);
        using var output = CvPixels.Output(new ImageInfo(model.Width, model.Height, EPixelLayout.Gray8), out var writer);
        if (prepared.Dark == null) Cv2.Multiply(source, prepared.Gain, output, 1, MatType.CV_8U);
        else
        {
            using var difference = new Mat();
            Cv2.Subtract(source, prepared.Dark, difference);
            Cv2.Multiply(difference, prepared.Gain, output, 1, MatType.CV_8U);
        }
        token.ThrowIfCancellationRequested();
        return CvPixels.Publish(writer, output);
    }

    private sealed class Prepared
    {
        public Prepared(FlatFieldModel model)
        {
            Gain = new Mat(model.Height, model.Width, MatType.CV_32FC1);
            Gain.SetArray(model.CopyGain());
            var dark = model.CopyDark();
            if (dark != null) { Dark = new Mat(model.Height, model.Width, MatType.CV_8UC1); Dark.SetArray(dark); }
        }
        public Mat Gain { get; }
        public Mat? Dark { get; }
    }
}

/// <summary>
/// OpenCV 高斯频带滤波（<c>opencv.band-pass</c>）。设计要点：
/// <list type="bullet">
/// <item>σ ≤ 8：直接可分离 <c>GaussianBlur</c>（核覆盖 ±4σ，Reflect101）。只做低通且增益 1、偏置 0 时直接走 8 位定点路径，最快。
/// 差和增益/偏置用一次 <c>addWeighted</c>（8U 与 32F 混合输入，直接写 8 位输出），不生成整幅浮点差图。</item>
/// <item>σ &gt; 8（去背景常用 20..100）：空域卷积代价随 σ 线性增长，改用金字塔近似——INTER_AREA 按整数倍 f 降采样（σ/f ∈ [4,8)），
/// 在小图上用补偿后的 σ' = √(σ² − (f²−1)/12)/f 平滑（扣除块平均自带的方差），再 INTER_LINEAR 放大回原尺寸。补边在原分辨率按 Reflect101 做（边距为 f 的整数倍），放大时多取一圈小图像素，边缘也满足误差契约。代价与 σ 基本无关，
/// 与精确卷积的差异约 0.5 个灰度级，在契约 2 级以内。HALCON 实现走频域（FFT），两者都满足同一误差契约。</item>
/// </list>
/// </summary>
public sealed class OpenCvBandPassFilter : IImageBandPassFilter
{
    private const double DirectSigma = 8;

    /// <inheritdoc/>
    public IImageSource Filter(IImageSource image, double lowPassSigma, double highPassSigma, double gain = 1, double offset = 0, CancellationToken token = default)
    {
        ImageCorrectionChecks.BandPass(image, lowPassSigma, highPassSigma, gain, offset);
        token.ThrowIfCancellationRequested();
        var info = image.Info;
        using var source = CvPixels.Borrow(image);
        using var output = CvPixels.Output(new ImageInfo(info.Width, info.Height, EPixelLayout.Gray8), out var writer);
        if (highPassSigma == 0 && lowPassSigma <= DirectSigma && gain == 1 && offset == 0)
        {
            Cv2.GaussianBlur(source, output, Kernel(lowPassSigma), lowPassSigma, lowPassSigma, BorderTypes.Reflect101);
            return CvPixels.Publish(writer, output);
        }
        if (highPassSigma == 0)
        {
            using var low = Smooth(source, lowPassSigma);
            low.ConvertTo(output, MatType.CV_8U, gain, offset);
        }
        else
        {
            using var high = Smooth(source, highPassSigma);
            token.ThrowIfCancellationRequested();
            if (lowPassSigma == 0) Cv2.AddWeighted(source, gain, high, -gain, offset, output, MatType.CV_8U);
            else
            {
                using var low = Smooth(source, lowPassSigma);
                Cv2.AddWeighted(low, gain, high, -gain, offset, output, MatType.CV_8U);
            }
        }
        token.ThrowIfCancellationRequested();
        return CvPixels.Publish(writer, output);
    }

    private static Size Kernel(double sigma) { int half = (int)Math.Ceiling(4 * sigma); return new Size(2 * half + 1, 2 * half + 1); }

    /// <summary>8 位输入，返回 CV_32F 的高斯平滑结果。</summary>
    private static Mat Smooth(Mat gray, double sigma)
    {
        if (sigma <= DirectSigma)
        {
            var direct = new Mat(); gray.ConvertTo(direct, MatType.CV_32F);
            Cv2.GaussianBlur(direct, direct, Kernel(sigma), sigma, sigma, BorderTypes.Reflect101);
            return direct;
        }
        int factor = 1;
        while (sigma / (factor * 2) >= 4) factor *= 2;
        // 块平均本身相当于方差 (f²−1)/12 的平滑，补偿后小图上的 σ。
        double reduced = Math.Sqrt(Math.Max(sigma * sigma - (factor * factor - 1) / 12.0, .25)) / factor;
        int width = gray.Cols, height = gray.Rows;
        // 先在原分辨率按 Reflect101 补边（边距是 f 的整数倍，右/下补到 f 的整数倍），保证降采样的块网格与原图对齐、
        // 镜像发生在原图像素上；小图上高斯需要的邻域全部来自补边，放大时多取一圈小图像素，避免边带被钳位。
        int margin = factor * ((int)Math.Ceiling(4 * reduced) + 1);
        int right = margin + (factor - width % factor) % factor, bottom = margin + (factor - height % factor) % factor;
        using var padded = new Mat();
        Cv2.CopyMakeBorder(gray, padded, margin, bottom, margin, right, BorderTypes.Reflect101);
        // 在 8 位上补边和块平均（带宽只有浮点的 1/4）；块均值取整的 ±0.5 误差被随后的大σ平滑平均掉。
        using var reducedBytes = new Mat();
        Cv2.Resize(padded, reducedBytes, new Size(padded.Cols / factor, padded.Rows / factor), 0, 0, InterpolationFlags.Area);
        using var small = new Mat(); reducedBytes.ConvertTo(small, MatType.CV_32F);
        Cv2.GaussianBlur(small, small, Kernel(reduced), reduced, reduced, BorderTypes.Reflect101);
        int cells = margin / factor;
        var window = new Rect(cells - 1, cells - 1, (width + factor - 1) / factor + 2, (height + factor - 1) / factor + 2);
        using var part = new Mat(small, window);
        using var up = new Mat();
        Cv2.Resize(part, up, new Size(window.Width * factor, window.Height * factor), 0, 0, InterpolationFlags.Linear);
        var smoothed = new Mat(up, new Rect(factor, factor, width, height));
        return smoothed;
    }
}
