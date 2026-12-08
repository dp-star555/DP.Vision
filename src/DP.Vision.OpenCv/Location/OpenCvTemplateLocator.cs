using System;
using System.Threading;
using DP.Vision.Algorithms;
using OpenCvSharp;

namespace DP.Vision.OpenCv;

/// <summary>固定方向/尺度的灰度平移定位；归一化均方差对黑色和常量模板同样有定义。</summary>
/// <remarks>
/// 给定父坐标系时，平移搜索交给姿态定位器在固定角度/尺度下完成；这个依赖由构造函数显式注入，
/// 默认是同引擎的 <see cref="OpenCvTemplatePoseLocator"/>，不再在方法里私自创建。
/// 默认阈值 0.95：平方差分数不对对比度归一，平坦区域对花纹模板也能得 0.9 以上。
/// </remarks>
public sealed class OpenCvTemplateLocator : ITemplateLocator
{
    private readonly ITemplatePoseLocator _poseLocator;

    /// <summary>使用同引擎的姿态定位器处理带父坐标系的搜索。</summary>
    public OpenCvTemplateLocator() : this(new OpenCvTemplatePoseLocator()) { }

    /// <summary>指定带父坐标系搜索时使用的姿态定位器。</summary>
    /// <param name="poseLocator">固定姿态下做平移搜索的定位器。</param>
    public OpenCvTemplateLocator(ITemplatePoseLocator poseLocator) =>
        _poseLocator = poseLocator ?? throw new ArgumentNullException(nameof(poseLocator));

    /// <inheritdoc/>
    public TemplatePoseResult Locate(ImageFrame frame, PixelBounds search, ImageFrame template,
        PixelBounds templateBounds, double minimumScore = .95, CancellationToken token = default, RegionGeometry? regionMask = null, VisionCoordinateSystem? searchCoordinates = null)
    {
        if (frame == null) throw new ArgumentNullException(nameof(frame));
        if (template == null) throw new ArgumentNullException(nameof(template));
        InspectionMask.Validate(regionMask, frame.Image);
        if (searchCoordinates != null)
        {
            searchCoordinates.ValidateFrame(frame);
            if (templateBounds.X != 0 || templateBounds.Y != 0 || templateBounds.Width != template.Image.Info.Width || templateBounds.Height != template.Image.Info.Height)
                throw new ArgumentException("Located translation search requires the complete template.");
            return _poseLocator.Locate(frame, template, search,
                new TemplatePoseOptions(searchCoordinates.RotationRadians, searchCoordinates.RotationRadians, searchCoordinates.SimilarityScale, searchCoordinates.SimilarityScale, minimumScore), token, regionMask);
        }
        if (!search.Fits(frame.Image) || !templateBounds.Fits(template.Image)
            || templateBounds.Width > search.Width || templateBounds.Height > search.Height)
            throw new ArgumentOutOfRangeException(nameof(search));
        if (double.IsNaN(minimumScore) || minimumScore < 0 || minimumScore > 1) throw new ArgumentOutOfRangeException(nameof(minimumScore));
        VisionImage.RequireGray8(frame.Image, "模板匹配"); VisionImage.RequireGray8(template.Image, "模板匹配的模板图像");
        token.ThrowIfCancellationRequested();
        var templateReference = TemplateReference.FromImage(template.Image, templateBounds, token);
        // 模板必须整体落在区域内：搜索矩形收缩到区域外接框，结果不变、比较面积更小。
        if (RegionMatchMinimum.Narrow(search, regionMask) is not { } narrowed || narrowed.Width < templateBounds.Width || narrowed.Height < templateBounds.Height)
            return new TemplatePoseResult(frame.FrameId, template.FrameId, 0, null, templateReference);
        search = narrowed;
        using var window = RegionWindow.Create(regionMask, frame, search, token);
        using var image = CvPixels.Gray(frame.Image);
        using var reference = CvPixels.Gray(template.Image);
        using var roi = new Mat(image, CvPixels.Rect(search));
        using var pattern = new Mat(reference, CvPixels.Rect(templateBounds));
        using var scores = new Mat();
        Cv2.MatchTemplate(roi, pattern, scores, TemplateMatchModes.SqDiff);
        token.ThrowIfCancellationRequested();
        if (!RegionMatchMinimum.Find(scores, window, templateBounds.Width, templateBounds.Height, null, token, out double min, out var location))
            return new TemplatePoseResult(frame.FrameId, template.FrameId, 0, null, templateReference);
        double score = Math.Max(0, Math.Min(1, 1 - min / (65025d * templateBounds.Width * templateBounds.Height)));
        var transform = score >= minimumScore ? new TemplatePoseTransform(templateBounds.Width, templateBounds.Height,
            new PointD(search.X + location.X + templateBounds.Width / 2d, search.Y + location.Y + templateBounds.Height / 2d), 0, 1) : null;
        return new TemplatePoseResult(frame.FrameId, template.FrameId, score, transform, templateReference);
    }
}
