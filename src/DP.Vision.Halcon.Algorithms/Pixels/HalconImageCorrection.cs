using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using DP.Vision.Algorithms;
#if HALCON_SDK
using HalconDotNet;
#endif

namespace DP.Vision.Halcon;

/// <summary>
/// HALCON 灰度直方图（<c>halcon.histogram</c>）：<c>gray_histo</c> 在矩形（与掩码 Region 的交集）上统计。
/// 阈值规则不交给 HALCON（<c>binary_threshold</c> 的 smooth_histo 与三角法不同），统一由 <see cref="ImageHistogram"/> 计算。
/// </summary>
public sealed class HalconImageHistogram : IImageHistogramProvider
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "halcon.histogram";

    /// <inheritdoc/>
    public ImageHistogram Compute(IImageSource image, PixelBounds bounds, RegionGeometry? mask = null, CancellationToken token = default)
    {
        ImageHistogramChecks.Validate(image, bounds, mask);
        token.ThrowIfCancellationRequested();
#if HALCON_SDK
        HalconMemoryPolicy.Apply();
        using var source = HalconPixels.Object(image, token);
        using var input = new HImage(source);
        using var rectangle = new HRegion();
        rectangle.GenRectangle1((double)bounds.Y, bounds.X, bounds.Y + bounds.Height - 1, bounds.X + bounds.Width - 1);
        using var region = mask == null ? rectangle.CopyObj(1, -1) : Intersect(rectangle, mask);
        var counts = new long[256];
        if (region.Area.L > 0)
        {
            HTuple absolute = input.GrayHisto(region, out HTuple _);
            for (int g = 0; g < 256 && g < absolute.Length; g++) counts[g] = absolute[g].L;
        }
        return new ImageHistogram(counts);
#else
        throw HalconPixels.MissingSdk();
#endif
    }

#if HALCON_SDK
    private static HRegion Intersect(HRegion rectangle, RegionGeometry mask)
    {
        using var region = HalconPixels.Region(mask.Runs);
        return rectangle.Intersection(region);
    }
#endif
}

/// <summary>
/// HALCON 动态阈值（<c>halcon.dynamic-threshold</c>）。与 OpenCV 实现的差异与处理：
/// <list type="bullet">
/// <item>不直接用 <c>dyn_threshold</c>：它的 'light'/'dark' 是非严格比较、'not_equal' 却是严格比较，且比较的是 8 位均值图（取整方式未公开）。
/// 这里在实数图上算 g − mean（<c>mean_image</c> 输出实数均值，不取整），再用闭区间 <c>threshold</c> 判断 g − m &gt; d − ½（亮）/ &lt; −(d − ½)（暗）。
/// 窗口像素数为奇数，精确均值不会落在 .5 上，所以这与契约的 round(m) 比较等价（窗口很大时 float 精度可能在 .5 附近差一级）。</item>
/// <item>边界：只取矩形外扩 r 的支撑区，再按契约 Reflect101 补 r 宽的边，HALCON 自身的边界镜像不会进入结果。</item>
/// </list>
/// </summary>
public sealed class HalconDynamicThreshold : IRegionDynamicThreshold
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "halcon.dynamic-threshold";

    /// <inheritdoc/>
    public RegionAnalysisResult Threshold(ImageFrame frame, PixelBounds bounds, int radius, int offset, EDynamicThresholdPolarity polarity,
        RegionGeometry? mask = null, CancellationToken token = default)
    {
        DynamicThresholdChecks.Validate(frame, bounds, radius, offset, polarity, mask);
        token.ThrowIfCancellationRequested();
#if HALCON_SDK
        HalconMemoryPolicy.Apply();
        var info = frame.Image.Info;
        var support = DynamicThresholdChecks.Support(bounds, radius, info.Width, info.Height);
        var padded = HalconPixels.Pad(HalconPixels.Gray8(frame.Image, support, token), support.Width, support.Height, radius, reflect101: true);
        int size = 2 * radius + 1;
        using var bytes = HalconPixels.Image(padded, support.Width + 2 * radius, support.Height + 2 * radius);
        using var real = bytes.ConvertImageType("real");
        using var mean = real.MeanImage(size, size);
        using var difference = real.SubImage(mean, 1.0, 0.0);
        int left = bounds.X - support.X + radius, top = bounds.Y - support.Y + radius;
        using var rectangle = new HRegion();
        rectangle.GenRectangle1((double)top, left, top + bounds.Height - 1, left + bounds.Width - 1);
        using var inside = difference.ReduceDomain(rectangle);
        token.ThrowIfCancellationRequested();
        double limit = offset - .5;
        HRegion selected;
        if (polarity == EDynamicThresholdPolarity.Light) selected = inside.Threshold(limit, 1e30);
        else if (polarity == EDynamicThresholdPolarity.Dark) selected = inside.Threshold(-1e30, -limit);
        else
        {
            using var light = inside.Threshold(limit, 1e30);
            using var dark = inside.Threshold(-1e30, -limit);
            selected = light.Union2(dark);
        }
        RegionGeometry region;
        using (selected) region = HalconPixels.Runs(selected, support.X - radius, support.Y - radius, token);
        if (mask != null) region = RegionAnalysisResult.Intersect(region, mask, token);
        return new RegionAnalysisResult(frame.FrameId, info.Width, info.Height, region);
#else
        throw HalconPixels.MissingSdk();
#endif
    }
}

/// <summary>
/// HALCON 平场校正（<c>halcon.flat-field</c>）。增益表和暗参考按模型实例缓存成 HALCON 实数图（只转换一次）；
/// 每帧：转实数 → 减暗参考 → <c>mult_image</c>（同时加 0.5）→ 转 byte。HALCON 实数转 byte 截断并钳位，加 0.5 后等于就近舍入。
/// </summary>
public sealed class HalconFlatFieldCorrector : IFlatFieldCorrector
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "halcon.flat-field";
#if HALCON_SDK
    private static readonly ConditionalWeakTable<FlatFieldModel, Prepared> Cache = new ConditionalWeakTable<FlatFieldModel, Prepared>();
#endif

    /// <inheritdoc/>
    public IImageSource Correct(IImageSource image, FlatFieldModel model, CancellationToken token = default)
    {
        ImageCorrectionChecks.FlatField(image, model);
        token.ThrowIfCancellationRequested();
#if HALCON_SDK
        HalconMemoryPolicy.Apply();
        var prepared = Cache.GetValue(model, m => new Prepared(m));
        using var source = HalconPixels.Object(image, token);
        using var input = new HImage(source);
        using var real = input.ConvertImageType("real");
        using var difference = prepared.Dark == null ? real.CopyImage() : real.SubImage(prepared.Dark, 1.0, 0.0);
        using var scaled = difference.MultImage(prepared.Gain, 1.0, .5);
        using var bytes = scaled.ConvertImageType("byte");
        token.ThrowIfCancellationRequested();
        return HalconPixels.Publish(bytes, token);
#else
        throw HalconPixels.MissingSdk();
#endif
    }

#if HALCON_SDK
    private sealed class Prepared
    {
        public Prepared(FlatFieldModel model)
        {
            Gain = Real(model.CopyGain(), model.Width, model.Height);
            var dark = model.CopyDark();
            if (dark != null) { using var bytes = HalconPixels.Image(dark, model.Width, model.Height); Dark = bytes.ConvertImageType("real"); }
        }
        public HImage Gain { get; }
        public HImage? Dark { get; }

        private static HImage Real(float[] values, int width, int height)
        {
            var pin = GCHandle.Alloc(values, GCHandleType.Pinned);
            try { var image = new HImage(); image.GenImage1("real", width, height, pin.AddrOfPinnedObject()); return image; }
            finally { pin.Free(); }
        }
    }
#endif
}

/// <summary>
/// HALCON 高斯频带滤波（<c>halcon.band-pass</c>）。与 OpenCV 实现的差异与处理：
/// <list type="bullet">
/// <item>σ ≤ 8：<c>derivate_gauss</c>(…, 'none') 空域平滑。</item>
/// <item>σ &gt; 8：频域实现——<c>rft_generic</c> 正变换一次，把低通、高通两个 <c>gen_gauss_filter</c>（σ 为空域标准差）合成一个带通滤波器，
/// <c>convol_fft</c> 后逆变换一次。滤波器用 'none' 归一（直流增益 1，可以直接与常数 1 相减得到高通），正变换不归一、逆变换 'n' 归一，
/// 整个往返只除一次像素数。代价与 σ 无关，适合去背景这类大 σ。OpenCV 实现走降采样金字塔，两者都满足契约的 2 级误差。</item>
/// <item>边界：先按契约 Reflect101 补 ⌈4σ⌉ 宽的边（频域卷积是循环卷积，补边同时防止左右回绕），算完再裁回；HALCON 自身的边界处理不进入结果。</item>
/// <item>增益/偏置用 <c>scale_image</c>（偏置加 0.5）后转 byte，截断加钳位等于就近舍入。</item>
/// </list>
/// </summary>
public sealed class HalconBandPassFilter : IImageBandPassFilter
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "halcon.band-pass";
    private const double DirectSigma = 8;

    /// <inheritdoc/>
    public IImageSource Filter(IImageSource image, double lowPassSigma, double highPassSigma, double gain = 1, double offset = 0, CancellationToken token = default)
    {
        ImageCorrectionChecks.BandPass(image, lowPassSigma, highPassSigma, gain, offset);
        token.ThrowIfCancellationRequested();
#if HALCON_SDK
        HalconMemoryPolicy.Apply();
        var info = image.Info;
        double widest = Math.Max(lowPassSigma, highPassSigma);
        int margin = (int)Math.Ceiling(4 * widest);
        int width = info.Width + 2 * margin, height = info.Height + 2 * margin;
        var padded = HalconPixels.Pad(HalconPixels.Gray8(image, new PixelBounds(0, 0, info.Width, info.Height), token), info.Width, info.Height, margin, reflect101: true);
        using var bytes = HalconPixels.Image(padded, width, height);
        using var real = bytes.ConvertImageType("real");
        token.ThrowIfCancellationRequested();
        HImage filtered;
        if (widest <= DirectSigma)
        {
            using var low = lowPassSigma > 0 ? real.DerivateGauss(lowPassSigma, "none") : real.CopyImage();
            if (highPassSigma > 0)
            {
                using var high = real.DerivateGauss(highPassSigma, "none");
                filtered = low.SubImage(high, 1.0, 0.0);
            }
            else filtered = low.CopyImage();
        }
        else filtered = Frequency(real, lowPassSigma, highPassSigma, width, height);
        using (filtered)
        {
            token.ThrowIfCancellationRequested();
            using var scaled = filtered.ScaleImage(gain, offset + .5);
            using var result = scaled.ConvertImageType("byte");
            using var cropped = result.CropPart(margin, margin, info.Width, info.Height);
            return HalconPixels.Publish(cropped, token);
        }
#else
        throw HalconPixels.MissingSdk();
#endif
    }

#if HALCON_SDK
    /// <summary>频域：H(f) = G_low(f)（或 1）− G_high(f)（或 0），一次正变换、一次逆变换。</summary>
    private static HImage Frequency(HImage real, double lowSigma, double highSigma, int width, int height)
    {
        using var spectrum = real.RftGeneric("to_freq", "none", "complex", width);
        var lowFilter = new HImage(); var highFilter = new HImage();
        try
        {
            if (lowSigma > 0) lowFilter.GenGaussFilter(lowSigma, lowSigma, 0.0, "none", "rft", width, height);
            else { using var zero = GenConstant(width, height); lowFilter = zero.ScaleImage(0.0, 1.0); }
            HImage combined;
            if (highSigma > 0)
            {
                highFilter.GenGaussFilter(highSigma, highSigma, 0.0, "none", "rft", width, height);
                combined = lowFilter.SubImage(highFilter, 1.0, 0.0);
            }
            else combined = lowFilter.CopyImage();
            using (combined)
            using (var convolved = spectrum.ConvolFft(combined))
                return convolved.RftGeneric("from_freq", "n", "real", width);
        }
        finally { lowFilter.Dispose(); highFilter.Dispose(); }
    }

    /// <summary>rft 模式滤波器的尺寸：宽为 width/2+1。</summary>
    private static HImage GenConstant(int width, int height)
    {
        var image = new HImage();
        image.GenImageConst("real", width / 2 + 1, height);
        return image;
    }
#endif
}
