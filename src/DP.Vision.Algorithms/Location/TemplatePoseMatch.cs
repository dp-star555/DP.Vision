using System;
using System.ComponentModel;

namespace DP.Vision.Algorithms;

/// <summary>模板匹配结果中的一个匹配：位姿、分数和模板参考点在本帧的位置与方向。角度为度，顺时针为正。</summary>
public sealed class TemplatePoseMatch
{
    internal TemplatePoseMatch(string frameId, int index, double score, TemplatePoseTransform transform, TemplateReference reference)
    {
        FrameId = frameId; Index = index; Score = score;
        Transform = transform ?? throw new ArgumentNullException(nameof(transform));
        Reference = reference ?? throw new ArgumentNullException(nameof(reference));
    }

    /// <summary>序号，从 0 开始，按分数从高到低。</summary>
    public int Index { get; }
    /// <summary>分数，由引擎定义，不是概率。</summary>
    public double Score { get; }
    /// <summary>匹配中心X，原图像素。</summary>
    public double CenterX => Transform.Center.X;
    /// <summary>匹配中心Y，原图像素。</summary>
    public double CenterY => Transform.Center.Y;
    /// <summary>相对模板样图的旋转角度，度，顺时针为正，范围(-180,180]。</summary>
    public double AngleDegrees => TemplatePoseResult.Degrees(Transform.AngleRadians);
    /// <summary>相对模板样图的缩放。</summary>
    public double Scale => Transform.Scale;
    /// <summary>模板参考原点在本帧的X，原图像素。</summary>
    public double ReferenceX => ReferenceToImage.Tx;
    /// <summary>模板参考原点在本帧的Y，原图像素。</summary>
    public double ReferenceY => ReferenceToImage.Ty;
    /// <summary>模板参考X轴在本帧的方向，度，顺时针为正。</summary>
    public double ReferenceAngleDegrees => TemplatePoseResult.Degrees(Transform.AngleRadians + Reference.AxisAngleRadians);

    /// <summary>图像身份。</summary>
    [Browsable(false)] public string FrameId { get; }
    /// <summary>模板到原图的变换。</summary>
    [Browsable(false)] public TemplatePoseTransform Transform { get; }
    /// <summary>所用模板的参考。</summary>
    [Browsable(false)] public TemplateReference Reference { get; }
    /// <summary>匹配中心视觉点。</summary>
    [Browsable(false)] public VisionPoint CenterPoint => new VisionPoint(FrameId, Transform.Center);
    /// <summary>模板参考原点视觉点。</summary>
    [Browsable(false)] public VisionPoint ReferencePoint => new VisionPoint(FrameId, new PointD(ReferenceToImage.Tx, ReferenceToImage.Ty));
    /// <summary>参考坐标（原点在参考点、X轴沿参考方向、单位为模板像素）到原图的映射。</summary>
    [Browsable(false)]
    public CoordinateMatrix2D ReferenceToImage
    {
        get
        {
            var origin = Transform.ToImage(new Coordinate2D(Reference.OriginX, Reference.OriginY));
            return VisionCoordinateBuilder.PoseMatrix(new PointD(origin.X, origin.Y), Transform.AngleRadians + Reference.AxisAngleRadians, Transform.Scale);
        }
    }
    /// <summary>匹配框，原图坐标。</summary>
    [Browsable(false)]
    public Geometry MatchGeometry => new RectangleGeometry(Transform.Center, Transform.TemplateWidth * Transform.Scale, Transform.TemplateHeight * Transform.Scale, Transform.AngleRadians);
}
