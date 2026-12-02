using System;
using System.Threading;
using DP.Vision.Algorithms;
#if HALCON_SDK
using HalconDotNet;
#endif

namespace DP.Vision.Halcon;

/// <summary>
/// HALCON 区域算子（<c>halcon.region</c>）：阈值与形态学。结构元素按中立定义逐行构造，不使用 HALCON 自带的圆形；
/// 画布外恒为背景，闭运算在膨胀后先裁回画布再腐蚀，与契约一致。填孔是纯拓扑运算，按中立定义在游程上完成。
/// </summary>
public sealed class HalconRegionProcessor : IRegionProcessor
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "halcon.region";

    /// <inheritdoc/>
    public RegionAnalysisResult Threshold(ImageFrame frame, PixelBounds bounds, int minimumGray, int maximumGray, RegionGeometry? mask = null, CancellationToken token = default)
    {
        if (frame == null) throw new ArgumentNullException(nameof(frame));
        if (!bounds.Fits(frame.Image) || minimumGray < 0 || maximumGray > 255 || minimumGray > maximumGray)
            throw new ArgumentOutOfRangeException(nameof(bounds));
        VisionImage.RequireGray8(frame.Image, "阈值分割");
        var info = frame.Image.Info;
        if ((long)info.Width * info.Height > HalconPixels.PixelBudget) throw new ArgumentException("Region pixel budget exceeded.");
        InspectionMask.Validate(mask, frame.Image);
        token.ThrowIfCancellationRequested();
#if HALCON_SDK
        HalconMemoryPolicy.Apply();
        var pixels = HalconPixels.Gray8(frame.Image, bounds, token);
        using var image = HalconPixels.Image(pixels, bounds.Width, bounds.Height);
        using var region = image.Threshold((double)minimumGray, maximumGray);
        var result = HalconPixels.Runs(region, bounds.X, bounds.Y, token);
        if (mask != null) result = RegionAnalysisResult.Intersect(result, mask, token);
        return new RegionAnalysisResult(frame.FrameId, info.Width, info.Height, result);
#else
        throw HalconPixels.MissingSdk();
#endif
    }

    /// <inheritdoc/>
    public RegionAnalysisResult Morphology(RegionAnalysisResult input, ERegionMorphology operation, int radius = 1, ERegionKernel kernel = ERegionKernel.Rectangle, CancellationToken token = default)
    {
        if (input == null) throw new ArgumentNullException(nameof(input));
        if (!Enum.IsDefined(typeof(ERegionMorphology), operation) || !Enum.IsDefined(typeof(ERegionKernel), kernel) || radius < 0 || radius > 31)
            throw new ArgumentOutOfRangeException(nameof(operation));
        token.ThrowIfCancellationRequested();
        RegionGeometry output;
        if (operation == ERegionMorphology.FillHoles)
        {
            output = HalconPixels.FillHoles(input.Region, input.Width, input.Height, token);
        }
        else if (radius == 0)
        {
            output = input.Region;
        }
        else
        {
#if HALCON_SDK
            HalconMemoryPolicy.Apply();
            using var region = HalconPixels.Region(input.Region.Runs);
            using var element = HalconPixels.Region(HalconPixels.Kernel(kernel, radius));
            using var canvas = HalconPixels.Canvas(input.Width, input.Height);
            HRegion Dilate(HRegion r) { using var d = r.Dilation2(element, radius, radius, 1); return d.Intersection(canvas); }
            HRegion Erode(HRegion r) => r.Erosion2(element, radius, radius, 1);
            HRegion result;
            switch (operation)
            {
                case ERegionMorphology.Dilate: result = Dilate(region); break;
                case ERegionMorphology.Erode: result = Erode(region); break;
                case ERegionMorphology.Open: { using var eroded = Erode(region); result = Dilate(eroded); break; }
                default: { using var dilated = Dilate(region); result = Erode(dilated); break; }
            }

            using (result) output = HalconPixels.Runs(result, 0, 0, token);
#else
            throw HalconPixels.MissingSdk();
#endif
        }

        var analysis = new RegionAnalysisResult(input.FrameId, input.Width, input.Height, output);
        return input.CoordinateSystem is null ? analysis : analysis.InCoordinates(input.CoordinateSystem);
    }
}
