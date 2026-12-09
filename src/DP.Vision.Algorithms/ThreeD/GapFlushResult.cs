using System;
using System.Collections.Generic;

namespace DP.Vision.Algorithms;

/// <summary>截面上拟合的表面直线 height = Intercept + Slope·distance。</summary>
public readonly struct ProfileLine
{
    /// <summary>创建。</summary><param name="intercept">截距。</param><param name="slope">斜率。</param><param name="rms">残差均方根。</param><param name="count">参与点数。</param>
    public ProfileLine(double intercept, double slope, double rms, int count) { Intercept = intercept; Slope = slope; Rms = rms; Count = count; }
    /// <summary>截距。</summary>
    public double Intercept { get; }
    /// <summary>斜率。</summary>
    public double Slope { get; }
    /// <summary>残差均方根。</summary>
    public double Rms { get; }
    /// <summary>参与点数。</summary>
    public int Count { get; }
    /// <summary>倾角（度）。</summary>
    public double AngleDegrees => Math.Atan(Slope) * 180 / Math.PI;
    /// <summary>距离处的高度。</summary><param name="distance">沿截面距离。</param><returns>高度。</returns>
    public double At(double distance) => Intercept + Slope * distance;
}

/// <summary>间隙面差结果。</summary>
public sealed class GapFlushResult : IVisionDisplayFact
{
    /// <summary>创建结果。</summary>
    public GapFlushResult(ProfileLine left, ProfileLine right, double leftEdge, double rightEdge, PointD leftEdgePosition, PointD rightEdgePosition, double leftEdgeHeight, double rightEdgeHeight, string unit)
    {
        Left = left; Right = right; LeftEdge = leftEdge; RightEdge = rightEdge; LeftEdgePosition = leftEdgePosition; RightEdgePosition = rightEdgePosition;
        LeftEdgeHeight = leftEdgeHeight; RightEdgeHeight = rightEdgeHeight; Unit = unit ?? throw new ArgumentNullException(nameof(unit));
    }
    /// <summary>左表面直线。</summary>
    public ProfileLine Left { get; }
    /// <summary>右表面直线。</summary>
    public ProfileLine Right { get; }
    /// <summary>左边缘沿截面距离。</summary>
    public double LeftEdge { get; }
    /// <summary>右边缘沿截面距离。</summary>
    public double RightEdge { get; }
    /// <summary>左边缘图像坐标。</summary>
    public PointD LeftEdgePosition { get; }
    /// <summary>右边缘图像坐标。</summary>
    public PointD RightEdgePosition { get; }
    /// <summary>左边缘高度（左表面直线上）。</summary>
    public double LeftEdgeHeight { get; }
    /// <summary>右边缘高度（右表面直线上）。</summary>
    public double RightEdgeHeight { get; }
    /// <summary>间隙：两边缘沿截面的距离。</summary>
    public double Gap => RightEdge - LeftEdge;
    /// <summary>面差：间隙中点处右表面高度减左表面高度。</summary>
    public double Flush => Right.At((LeftEdge + RightEdge) / 2) - Left.At((LeftEdge + RightEdge) / 2);
    /// <summary>两边缘点的空间距离（含高度差）。</summary>
    public double EdgeDistance { get { double dz = RightEdgeHeight - LeftEdgeHeight; return Math.Sqrt(Gap * Gap + dz * dz); } }
    /// <summary>两表面夹角（度，右相对左）。</summary>
    public double AngleDegrees => Right.AngleDegrees - Left.AngleDegrees;
    /// <summary>单位。</summary>
    public string Unit { get; }
    /// <inheritdoc/>
    public string Summary => FormattableString.Invariant($"间隙 {Gap:G5}{Unit}，面差 {Flush:G5}{Unit}，夹角 {AngleDegrees:G4}°");
    /// <inheritdoc/>
    public IReadOnlyList<VisionDisplayItem> DisplayItems => new[]
    {
        VisionDisplayItem.Segment(LeftEdgePosition, RightEdgePosition, EVisionDisplayRole.Measurement, FormattableString.Invariant($"间隙 {Gap:G4}")),
        VisionDisplayItem.Point(LeftEdgePosition, EVisionDisplayRole.Result, "左边缘"),
        VisionDisplayItem.Point(RightEdgePosition, EVisionDisplayRole.Result, FormattableString.Invariant($"面差 {Flush:G4}"))
    };
}
