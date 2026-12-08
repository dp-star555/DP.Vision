using System;

namespace DP.Vision.Algorithms;

/// <summary>基准平面拟合结果。平面已按 <see cref="VisionPlane"/> 约定规范化（法向朝上），所有引擎的结果可直接比较。</summary>
public sealed class PlaneFitResult
{
    /// <summary>创建结果；任何引擎都可以构造。</summary>
    /// <param name="plane">平面。</param><param name="pointCount">参与拟合的有效点数。</param><param name="inlierCount">内点数。</param>
    /// <param name="rmsError">内点垂直距离 RMS。</param><param name="flatness">内点到平面有向距离的最大值减最小值。</param><param name="unit">单位。</param>
    public PlaneFitResult(VisionPlane plane, int pointCount, int inlierCount, double rmsError, double flatness, string unit)
    {
        Plane = plane ?? throw new ArgumentNullException(nameof(plane));
        if (pointCount < 0 || inlierCount < 0 || inlierCount > pointCount) throw new ArgumentOutOfRangeException(nameof(inlierCount));
        PointCount = pointCount; InlierCount = inlierCount; RmsError = rmsError; Flatness = flatness; Unit = unit ?? throw new ArgumentNullException(nameof(unit));
    }
    /// <summary>拟合平面。</summary>
    public VisionPlane Plane { get; }
    /// <summary>参与拟合的有效点数。</summary>
    public int PointCount { get; }
    /// <summary>内点数。</summary>
    public int InlierCount { get; }
    /// <summary>内点比例。</summary>
    public double InlierRatio => PointCount == 0 ? 0 : (double)InlierCount / PointCount;
    /// <summary>内点垂直距离 RMS。</summary>
    public double RmsError { get; }
    /// <summary>内点的平面度（最小二乘基准下的峰谷值）。</summary>
    public double Flatness { get; }
    /// <summary>平面相对水平面的倾角，度。</summary>
    public double TiltDegrees => Plane.TiltRadians * 180 / Math.PI;
    /// <summary>单位。</summary>
    public string Unit { get; }
    /// <summary>一行说明。</summary>
    public string Summary => FormattableString.Invariant($"基准面内点 {InlierCount}/{PointCount}；RMS {RmsError:G4}{Unit}；平面度 {Flatness:G4}{Unit}；倾角 {TiltDegrees:F3}°。");
}
