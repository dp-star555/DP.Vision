using System;
using System.ComponentModel;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>ICP 误差度量。</summary>
public enum ERegistrationMetric
{
    /// <summary>点到面（需要目标法向，没有时实现自行估计），收敛快，平面多的工件首选。</summary>
    [Description("点到面")] PointToPlane,
    /// <summary>点到点。</summary>
    [Description("点到点")] PointToPoint
}

/// <summary>
/// 点云精配准（ICP）：从初始位姿出发，迭代“最近点对应 → 求刚体变换”，得到把源点云（模型）变到目标点云（场景）的位姿。
/// 只做局部精配准，初始位姿需要大致正确（粗定位用 <see cref="ISurfaceMatcher"/>）。距离超过上限的对应点不参与。
/// </summary>
[VisionCapability("3d.register", VisionDomains.ThreeD, "点云配准")]
public interface IPointCloudRegistrar
{
    /// <summary>配准。</summary>
    /// <param name="source">源点云（模型）。</param><param name="target">目标点云（场景）。</param>
    /// <param name="options">参数。</param><param name="token">取消。</param><returns>结果，位姿为 源 → 目标。</returns>
    RegistrationResult Register(VisionPointCloud source, VisionPointCloud target, RegistrationOptions options, CancellationToken token = default);
}

/// <summary>配准参数。</summary>
public sealed class RegistrationOptions
{
    /// <summary>初始位姿（源 → 目标），默认单位。</summary>
    public Pose3D InitialPose { get; set; } = Pose3D.Identity;
    /// <summary>对应点最大距离（世界单位，&gt; 0）。</summary>
    public double MaxCorrespondenceDistance { get; set; } = 1;
    /// <summary>误差度量。</summary>
    public ERegistrationMetric Metric { get; set; } = ERegistrationMetric.PointToPlane;
    /// <summary>最多迭代次数，默认 50。</summary>
    public int MaxIterations { get; set; } = 50;
    /// <summary>收敛：单次平移变化小于它（世界单位），默认 1e-6。</summary>
    public double TranslationTolerance { get; set; } = 1e-6;
    /// <summary>收敛：单次旋转变化小于它（度），默认 1e-5。</summary>
    public double RotationTolerance { get; set; } = 1e-5;
    /// <summary>源点云最多参与的点数（等距抽取），默认 20000。</summary>
    public int MaxSourcePoints { get; set; } = 20_000;
    /// <summary>
    /// 对应点法向夹角上限（度），默认 60；0 为不检查。源点云带法向时才生效（目标没有法向时自行估计）：
    /// 完整模型对单视角扫描时，模型背面、被遮挡的侧面没有真实对应，不剔除会把位姿拉偏。模型法向朝外、场景法向朝传感器。
    /// </summary>
    public double MaxNormalAngle { get; set; } = 60;

    /// <summary>检查参数。</summary>
    public void Validate()
    {
        if (InitialPose == null) throw new ArgumentNullException(nameof(InitialPose));
        if (!(MaxCorrespondenceDistance > 0) || double.IsInfinity(MaxCorrespondenceDistance)) throw new ArgumentOutOfRangeException(nameof(MaxCorrespondenceDistance), "对应点距离必须是正数。");
        if (!Enum.IsDefined(typeof(ERegistrationMetric), Metric)) throw new ArgumentOutOfRangeException(nameof(Metric));
        if (MaxIterations < 1 || MaxIterations > 10_000) throw new ArgumentOutOfRangeException(nameof(MaxIterations), "最大迭代次数必须在 1..10000。");
        if (!(TranslationTolerance >= 0) || !(RotationTolerance >= 0)) throw new ArgumentOutOfRangeException(nameof(TranslationTolerance));
        if (MaxSourcePoints < 3) throw new ArgumentOutOfRangeException(nameof(MaxSourcePoints));
        if (!(MaxNormalAngle >= 0) || MaxNormalAngle > 180) throw new ArgumentOutOfRangeException(nameof(MaxNormalAngle), "法向夹角上限必须在 0..180 度。");
    }
}

/// <summary>配准结果。</summary>
public sealed class RegistrationResult
{
    /// <summary>创建。</summary>
    public RegistrationResult(Pose3D pose, double rms, int correspondences, int sourceCount, int iterations, bool converged)
    {
        Pose = pose ?? throw new ArgumentNullException(nameof(pose));
        Rms = rms; Correspondences = correspondences; SourceCount = sourceCount; Iterations = iterations; Converged = converged;
    }
    /// <summary>位姿：源 → 目标。</summary>
    public Pose3D Pose { get; }
    /// <summary>对应点距离均方根（最后一次迭代，按度量：点到面为法向距离）。</summary>
    public double Rms { get; }
    /// <summary>有对应点的源点数。</summary>
    public int Correspondences { get; }
    /// <summary>参与的源点数。</summary>
    public int SourceCount { get; }
    /// <summary>重合度 = 有对应点的比例。</summary>
    public double Fitness => SourceCount == 0 ? 0 : (double)Correspondences / SourceCount;
    /// <summary>迭代次数。</summary>
    public int Iterations { get; }
    /// <summary>是否在迭代上限内收敛。</summary>
    public bool Converged { get; }
    /// <summary>说明。</summary>
    public string Summary => FormattableString.Invariant($"{(Converged ? "收敛" : "未收敛")}，{Iterations} 次，RMS {Rms:G4}，重合 {Fitness:P1}；{Pose}");
}
