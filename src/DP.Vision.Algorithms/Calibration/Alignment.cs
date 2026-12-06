using System;
using System.Collections.Generic;
using System.Linq;

namespace DP.Vision.Algorithms;

/// <summary>机械坐标中的特征位姿：位置与方向角（度，从机械 +X 转向 +Y 为正）。</summary>
public readonly struct AlignmentPose
{
    /// <summary>创建位姿。</summary>
    public AlignmentPose(Coordinate2D position, double angleDegrees)
    {
        if (double.IsNaN(angleDegrees) || double.IsInfinity(angleDegrees)) throw new ArgumentOutOfRangeException(nameof(angleDegrees));
        Position = position; AngleDegrees = angleDegrees;
    }

    /// <summary>位置。</summary>
    public Coordinate2D Position { get; }
    /// <summary>方向角（度）。</summary>
    public double AngleDegrees { get; }
}

/// <summary>运动平台的一根驱动轴（UVW、XXY 等多轴对位平台）：轴作用点在机械坐标中的位置和驱动方向。</summary>
public readonly struct AlignmentAxis
{
    /// <summary>创建轴。</summary>
    /// <param name="position">轴与平台的作用点（与旋转中心同一机械坐标）。</param><param name="directionDegrees">驱动正方向（度，从 +X 转向 +Y）。</param>
    public AlignmentAxis(Coordinate2D position, double directionDegrees)
    {
        if (double.IsNaN(directionDegrees) || double.IsInfinity(directionDegrees)) throw new ArgumentOutOfRangeException(nameof(directionDegrees));
        Position = position; DirectionDegrees = directionDegrees;
    }

    /// <summary>作用点。</summary>
    public Coordinate2D Position { get; }
    /// <summary>驱动方向（度）。</summary>
    public double DirectionDegrees { get; }
}

/// <summary>
/// 对位补偿量：平台先绕旋转中心转 <see cref="DeltaAngleDegrees"/>，再平移 (<see cref="DeltaX"/>, <see cref="DeltaY"/>)，当前位姿即与目标位姿重合。
/// 两种顺序（先转后移、先移后绕移动后的中心转）结果相同。
/// </summary>
public sealed class AlignmentCorrection
{
    internal AlignmentCorrection(double dx, double dy, double da, double spanDifference)
    {
        DeltaX = dx; DeltaY = dy; DeltaAngleDegrees = da; SpanDifference = spanDifference;
    }

    /// <summary>X 平移（机械单位）。</summary>
    public double DeltaX { get; }
    /// <summary>Y 平移（机械单位）。</summary>
    public double DeltaY { get; }
    /// <summary>旋转（度，从 +X 转向 +Y 为正），在 (−180, 180]。</summary>
    public double DeltaAngleDegrees { get; }
    /// <summary>两点对位时当前两点距离减目标两点距离（产品尺寸或识别偏差）；单点对位为 0。</summary>
    public double SpanDifference { get; }
}

/// <summary>
/// XYθ / UVW 对位计算（纯几何，与引擎无关）：特征位姿先用标定映射到机械坐标，再求让当前位姿与目标位姿重合的平台补偿量。
/// 位姿可以来自单点 + 角度（如模板定位的中心与角度），或两点（如两个 Mark 点；位置取中点、方向取 A→B）。
/// </summary>
public static class AlignmentSolver
{
    /// <summary>两点位姿：位置为中点，方向为 A→B。</summary>
    public static AlignmentPose FromPoints(Coordinate2D a, Coordinate2D b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        if (dx == 0 && dy == 0) throw new InvalidOperationException("两点重合，无法确定方向。");
        return new AlignmentPose(new Coordinate2D((a.X + b.X) / 2, (a.Y + b.Y) / 2), Math.Atan2(dy, dx) * 180 / Math.PI);
    }

    /// <summary>
    /// 把图像中的单点 + 方向角映射成机械位姿：方向向量 (cos, sin)（图像坐标中从 +X 转向 +Y，即图像上顺时针为正）沿 1 个图像单位映射，
    /// 对仿射与透视标定都成立（透视时取该点处的局部方向）。
    /// </summary>
    /// <param name="map">图像 → 机械坐标映射，例如 <see cref="AffineCalibration.Transform"/> 或 <see cref="PlaneCalibration.Transform"/>。</param>
    /// <param name="point">图像点。</param><param name="angleDegrees">图像中的方向角（度）。</param>
    public static AlignmentPose MapPose(Func<Coordinate2D, Coordinate2D> map, Coordinate2D point, double angleDegrees)
    {
        if (map == null) throw new ArgumentNullException(nameof(map));
        if (double.IsNaN(angleDegrees) || double.IsInfinity(angleDegrees)) throw new ArgumentOutOfRangeException(nameof(angleDegrees));
        double a = angleDegrees * Math.PI / 180;
        var p = map(point);
        var q = map(new Coordinate2D(point.X + Math.Cos(a), point.Y + Math.Sin(a)));
        if (q.X == p.X && q.Y == p.Y) throw new InvalidOperationException("标定映射退化。");
        return new AlignmentPose(p, Math.Atan2(q.Y - p.Y, q.X - p.X) * 180 / Math.PI);
    }

    /// <summary>位姿对位：dθ = 目标角 − 当前角（归一化到 (−180, 180]），d = 目标位置 − 当前位置绕旋转中心转 dθ 后的位置。</summary>
    public static AlignmentCorrection Solve(AlignmentPose current, AlignmentPose target, Coordinate2D rotationCenter) =>
        Solve(current, target, rotationCenter, 0);

    /// <summary>两点对位：两组点各自取中点和 A→B 方向后按位姿对位，并报告两点距离差。</summary>
    public static AlignmentCorrection Solve(Coordinate2D currentA, Coordinate2D currentB, Coordinate2D targetA, Coordinate2D targetB, Coordinate2D rotationCenter)
    {
        double span(Coordinate2D a, Coordinate2D b) => Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
        return Solve(FromPoints(currentA, currentB), FromPoints(targetA, targetB), rotationCenter, span(currentA, currentB) - span(targetA, targetB));
    }

    private static AlignmentCorrection Solve(AlignmentPose current, AlignmentPose target, Coordinate2D center, double spanDifference)
    {
        double da = Normalize(target.AngleDegrees - current.AngleDegrees), r = da * Math.PI / 180;
        double cos = Math.Cos(r), sin = Math.Sin(r);
        double px = current.Position.X - center.X, py = current.Position.Y - center.Y;
        double rx = center.X + px * cos - py * sin, ry = center.Y + px * sin + py * cos;
        return new AlignmentCorrection(target.Position.X - rx, target.Position.Y - ry, da, spanDifference);
    }

    /// <summary>
    /// 多轴平台的各轴位移：平台按补偿量运动后，每个作用点的位移在其驱动方向上的分量（UVW 三轴、XXY 等通用；大角度时也精确）。
    /// </summary>
    public static double[] AxisMoves(AlignmentCorrection correction, Coordinate2D rotationCenter, IReadOnlyList<AlignmentAxis> axes)
    {
        if (correction == null) throw new ArgumentNullException(nameof(correction));
        if (axes == null) throw new ArgumentNullException(nameof(axes));
        double r = correction.DeltaAngleDegrees * Math.PI / 180, cos = Math.Cos(r), sin = Math.Sin(r);
        return axes.Select(axis =>
        {
            double px = axis.Position.X - rotationCenter.X, py = axis.Position.Y - rotationCenter.Y;
            double mx = rotationCenter.X + px * cos - py * sin + correction.DeltaX - axis.Position.X;
            double my = rotationCenter.Y + px * sin + py * cos + correction.DeltaY - axis.Position.Y;
            double d = axis.DirectionDegrees * Math.PI / 180;
            return mx * Math.Cos(d) + my * Math.Sin(d);
        }).ToArray();
    }

    private static double Normalize(double degrees)
    {
        double a = degrees % 360;
        if (a <= -180) a += 360;
        else if (a > 180) a -= 360;
        return a;
    }
}
