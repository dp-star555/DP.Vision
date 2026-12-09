using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>三维基本形状。</summary>
public enum EPrimitiveKind
{
    /// <summary>球。</summary>
    [Description("球")] Sphere,
    /// <summary>圆柱（无限长，结果给出内点沿轴的范围）。</summary>
    [Description("圆柱")] Cylinder,
    /// <summary>空间直线。</summary>
    [Description("直线")] Line
}

/// <summary>
/// 三维基本形状拟合（球、圆柱、直线）：鲁棒采样找候选，再对内点做几何距离最小二乘精修。
/// 内点 = 到形状表面（直线为到直线）的距离 ≤ 阈值；无效点忽略。圆柱需要法向，点云没有时实现自行估计。
/// </summary>
[VisionCapability("3d.primitive-fit", VisionDomains.ThreeD, "形状拟合")]
public interface IPrimitiveFitter
{
    /// <summary>拟合。</summary>
    /// <param name="cloud">点云。</param><param name="options">参数。</param><param name="token">取消。</param><returns>结果。</returns>
    PrimitiveFitResult Fit(VisionPointCloud cloud, PrimitiveFitOptions options, CancellationToken token = default);
}

/// <summary>形状拟合参数。</summary>
public sealed class PrimitiveFitOptions
{
    /// <summary>形状。</summary>
    public EPrimitiveKind Kind { get; set; }
    /// <summary>内点距离阈值（世界单位，&gt; 0）。</summary>
    public double DistanceThreshold { get; set; } = 0.1;
    /// <summary>最小半径（球、圆柱），0 不限。</summary>
    public double MinRadius { get; set; }
    /// <summary>最大半径（球、圆柱），0 不限。</summary>
    public double MaxRadius { get; set; }
    /// <summary>最多采样次数，默认 2000（按 99% 置信度提前结束）。</summary>
    public int MaxIterations { get; set; } = 2000;
    /// <summary>圆柱：法向与径向夹角上限（度），超过的不算内点；0 不检查。默认 30。</summary>
    public double MaxNormalAngle { get; set; } = 30;
    /// <summary>至少需要的内点数，默认 10。</summary>
    public int MinInliers { get; set; } = 10;

    /// <summary>检查参数。</summary>
    public void Validate()
    {
        if (!Enum.IsDefined(typeof(EPrimitiveKind), Kind)) throw new ArgumentOutOfRangeException(nameof(Kind));
        if (!(DistanceThreshold > 0) || double.IsInfinity(DistanceThreshold)) throw new ArgumentOutOfRangeException(nameof(DistanceThreshold), "距离阈值必须是正数。");
        if (!(MinRadius >= 0) || !(MaxRadius >= 0) || double.IsInfinity(MinRadius) || double.IsInfinity(MaxRadius)) throw new ArgumentOutOfRangeException(nameof(MinRadius), "半径范围必须是非负有限数。");
        if (MaxRadius > 0 && MaxRadius < MinRadius) throw new ArgumentOutOfRangeException(nameof(MaxRadius), "最大半径不能小于最小半径。");
        if (MaxIterations < 1 || MaxIterations > 100_000) throw new ArgumentOutOfRangeException(nameof(MaxIterations), "最大迭代次数必须在 1..100000。");
        if (!(MaxNormalAngle >= 0 && MaxNormalAngle <= 90)) throw new ArgumentOutOfRangeException(nameof(MaxNormalAngle), "角度必须在 0..90。");
        if (MinInliers < 2) throw new ArgumentOutOfRangeException(nameof(MinInliers));
    }
}

/// <summary>形状拟合结果。</summary>
public sealed class PrimitiveFitResult
{
    private readonly int[] _inliers;
    /// <summary>创建。</summary>
    public PrimitiveFitResult(EPrimitiveKind kind, Point3D center, Point3D direction, double radius, double length, int[] inliers, int validCount, double rms)
    {
        Kind = kind; Center = center; Direction = direction; Radius = radius; Length = length;
        _inliers = inliers ?? throw new ArgumentNullException(nameof(inliers)); ValidCount = validCount; Rms = rms;
    }
    /// <summary>形状。</summary>
    public EPrimitiveKind Kind { get; }
    /// <summary>球心；圆柱、直线为内点沿轴范围的中点（在轴上）。</summary>
    public Point3D Center { get; }
    /// <summary>圆柱轴、直线的单位方向（Z ≥ 0；Z = 0 时 Y ≥ 0）；球为 (0, 0, 1)。</summary>
    public Point3D Direction { get; }
    /// <summary>半径；直线为 0。</summary>
    public double Radius { get; }
    /// <summary>圆柱、直线：内点沿轴的长度；球为 0。</summary>
    public double Length { get; }
    /// <summary>内点（原点云下标，升序）。</summary>
    public IReadOnlyList<int> Inliers => _inliers;
    /// <summary>内点数。</summary>
    public int InlierCount => _inliers.Length;
    /// <summary>有效点数。</summary>
    public int ValidCount { get; }
    /// <summary>内点比例。</summary>
    public double InlierRatio => ValidCount == 0 ? 0 : (double)InlierCount / ValidCount;
    /// <summary>内点几何距离均方根。</summary>
    public double Rms { get; }
    /// <summary>以 Center 为原点、Direction 为 Z 轴的位姿（X 轴取与 Z 垂直的任意确定方向）。</summary>
    public Pose3D Pose
    {
        get
        {
            var z = Direction;
            var helper = Math.Abs(z.X) < .9 ? new Point3D(1, 0, 0) : new Point3D(0, 1, 0);
            double xx = helper.X - z.X * (helper.X * z.X + helper.Y * z.Y + helper.Z * z.Z), xy = helper.Y - z.Y * (helper.X * z.X + helper.Y * z.Y + helper.Z * z.Z), xz = helper.Z - z.Z * (helper.X * z.X + helper.Y * z.Y + helper.Z * z.Z);
            double l = Math.Sqrt(xx * xx + xy * xy + xz * xz); xx /= l; xy /= l; xz /= l;
            double yx = z.Y * xz - z.Z * xy, yy = z.Z * xx - z.X * xz, yz = z.X * xy - z.Y * xx;
            return Pose3D.FromMatrix(new[] { xx, yx, z.X, xy, yy, z.Y, xz, yz, z.Z }, Center.X, Center.Y, Center.Z, orthonormalize: true);
        }
    }
    /// <summary>说明。</summary>
    public string Summary => Kind switch
    {
        EPrimitiveKind.Sphere => FormattableString.Invariant($"球 中心 {Center} 半径 {Radius:G6}，内点 {InlierCount}/{ValidCount}，RMS {Rms:G4}"),
        EPrimitiveKind.Cylinder => FormattableString.Invariant($"圆柱 轴 {Center} 方向 {Direction} 半径 {Radius:G6} 长 {Length:G5}，内点 {InlierCount}/{ValidCount}，RMS {Rms:G4}"),
        _ => FormattableString.Invariant($"直线 {Center} 方向 {Direction} 长 {Length:G5}，内点 {InlierCount}/{ValidCount}，RMS {Rms:G4}")
    };
}
