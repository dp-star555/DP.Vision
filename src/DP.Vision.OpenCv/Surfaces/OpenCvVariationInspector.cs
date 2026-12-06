using System.Runtime.CompilerServices;
using System.Threading;
using DP.Vision.Algorithms;
using OpenCvSharp;

namespace DP.Vision.OpenCv;

/// <summary>
/// OpenCV 差异模型比较（<c>opencv.variation</c>）。设计要点：上下限是模型准备好的整数图，按 <see cref="VariationLimits"/> 实例缓存成 8 位 Mat（只转换一次）；
/// 每帧在矩形范围内各做一次 <c>compare</c>（GT 上限、LT 下限），零拷贝借用输入，逐像素与契约一致。
/// </summary>
public sealed class OpenCvVariationInspector : IVariationInspector
{
    private static readonly ConditionalWeakTable<VariationLimits, Prepared> Cache = new ConditionalWeakTable<VariationLimits, Prepared>();

    /// <inheritdoc/>
    public VariationComparison Compare(ImageFrame frame, VariationLimits limits, PixelBounds bounds, RegionGeometry? mask = null, CancellationToken token = default)
    {
        VariationChecks.Validate(frame, limits, bounds, mask);
        token.ThrowIfCancellationRequested();
        var prepared = Cache.GetValue(limits, l => new Prepared(l));
        var rect = CvPixels.Rect(bounds);
        using var source = CvPixels.Borrow(frame.Image);
        using var roi = new Mat(source, rect);
        using var upper = new Mat(prepared.Upper, rect);
        using var lower = new Mat(prepared.Lower, rect);
        using var selected = new Mat();
        Cv2.Compare(roi, upper, selected, CmpType.GT);
        var brighter = OpenCvRegionProcessor.Read(selected, bounds.X, bounds.Y, token);
        Cv2.Compare(roi, lower, selected, CmpType.LT);
        var darker = OpenCvRegionProcessor.Read(selected, bounds.X, bounds.Y, token);
        if (mask != null) { brighter = brighter.Intersect(mask, token); darker = darker.Intersect(mask, token); }
        return new VariationComparison(frame.FrameId, limits.Width, limits.Height, brighter, darker);
    }

    private sealed class Prepared
    {
        public Prepared(VariationLimits limits)
        {
            Upper = new Mat(limits.Height, limits.Width, MatType.CV_8UC1); Upper.SetArray(limits.CopyUpper());
            Lower = new Mat(limits.Height, limits.Width, MatType.CV_8UC1); Lower.SetArray(limits.CopyLower());
        }
        public Mat Upper { get; }
        public Mat Lower { get; }
    }
}
