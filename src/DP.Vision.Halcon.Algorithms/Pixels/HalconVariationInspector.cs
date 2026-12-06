using System.Runtime.CompilerServices;
using System.Threading;
using DP.Vision.Algorithms;
#if HALCON_SDK
using HalconDotNet;
#endif

namespace DP.Vision.Halcon;

/// <summary>
/// HALCON 差异模型比较（<c>halcon.variation-compare</c>）。与 HALCON 自带变化模型的差异与处理：
/// <list type="bullet">
/// <item>不使用 <c>compare_variation_model</c>：HALCON 的上下限是内部实数图、训练方式也不同，两引擎无法逐像素一致。
/// 这里用契约准备好的整数上下限（按 <see cref="VariationLimits"/> 实例缓存成 byte 图），模型本身与引擎无关。
/// 需要 HALCON 原生变化模型资产时仍可用 <c>halcon.variation</c>（异常检测模型）。</item>
/// <item>比较用 <c>dyn_threshold</c>(偏差 1)：'light' 选 g ≥ U + 1 即 g &gt; U，'dark' 选 g ≤ L − 1 即 g &lt; L，与契约严格不等式一致；
/// U = 255 或 L = 0 时自然选不到。输入先 <c>reduce_domain</c> 到矩形。</item>
/// </list>
/// </summary>
public sealed class HalconVariationInspector : IVariationInspector
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "halcon.variation-compare";
#if HALCON_SDK
    private static readonly ConditionalWeakTable<VariationLimits, Prepared> Cache = new ConditionalWeakTable<VariationLimits, Prepared>();
#endif

    /// <inheritdoc/>
    public VariationComparison Compare(ImageFrame frame, VariationLimits limits, PixelBounds bounds, RegionGeometry? mask = null, CancellationToken token = default)
    {
        VariationChecks.Validate(frame, limits, bounds, mask);
        token.ThrowIfCancellationRequested();
#if HALCON_SDK
        HalconMemoryPolicy.Apply();
        var prepared = Cache.GetValue(limits, l => new Prepared(l));
        using var source = HalconPixels.Object(frame.Image, token);
        using var image = new HImage(source);
        using var rectangle = new HRegion();
        rectangle.GenRectangle1((double)bounds.Y, bounds.X, bounds.Y + bounds.Height - 1, bounds.X + bounds.Width - 1);
        using var inside = image.ReduceDomain(rectangle);
        RegionGeometry brighter, darker;
        using (var light = inside.DynThreshold(prepared.Upper, 1.0, "light")) brighter = HalconPixels.Runs(light, 0, 0, token);
        using (var dark = inside.DynThreshold(prepared.Lower, 1.0, "dark")) darker = HalconPixels.Runs(dark, 0, 0, token);
        if (mask != null) { brighter = brighter.Intersect(mask, token); darker = darker.Intersect(mask, token); }
        return new VariationComparison(frame.FrameId, limits.Width, limits.Height, brighter, darker);
#else
        throw HalconPixels.MissingSdk();
#endif
    }

#if HALCON_SDK
    private sealed class Prepared
    {
        public Prepared(VariationLimits limits)
        {
            Upper = HalconPixels.Image(limits.CopyUpper(), limits.Width, limits.Height);
            Lower = HalconPixels.Image(limits.CopyLower(), limits.Width, limits.Height);
        }
        public HImage Upper { get; }
        public HImage Lower { get; }
    }
#endif
}
