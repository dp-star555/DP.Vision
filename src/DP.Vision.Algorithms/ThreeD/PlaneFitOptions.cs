using System;

namespace DP.Vision.Algorithms;

/// <summary>基准平面拟合参数。距离单位与点云单位相同。</summary>
public sealed class PlaneFitOptions
{
    /// <summary>内点到平面的最大垂直距离，必须为正。按传感器噪声的 3 倍左右设置。</summary>
    public double DistanceThreshold { get; set; } = .05;
    /// <summary>RANSAC 采样次数 1..10000；数据干净时少量即可，外点比例高时加大。开启 <see cref="Confidence"/> 时这是最少次数。</summary>
    public int Iterations { get; set; } = 200;
    /// <summary>
    /// 自适应采样的置信度（0..1，默认 0.99；0 表示固定 <see cref="Iterations"/> 次）：按目前最好候选的内点比例 w 估计需要的次数
    /// log(1−置信度)/log(1−w³)，不够就继续采样，最多 <see cref="MaxAdaptiveIterations"/> 次。外点比例高时（如 ROI 里九成不是基准面）
    /// 固定 200 次找到正确平面的概率只有约 18%，自适应后约 99.99%；数据干净时次数不变。
    /// </summary>
    public double Confidence { get; set; } = .99;
    /// <summary>自适应采样的总次数上限。</summary>
    public const int MaxAdaptiveIterations = 10000;
    /// <summary>最少内点数，不少于 3。</summary>
    public int MinimumInliers { get; set; } = 3;
    /// <summary>
    /// 参与打分的最大点数；点数更多时用等间隔子集给候选平面打分，最后的内点判定与最小二乘精修仍用全部点。0 表示不限制。
    /// </summary>
    public int MaxScoringPoints { get; set; } = 50000;

    /// <summary>检查参数范围。</summary>
    public void Validate()
    {
        if (!(DistanceThreshold > 0) || double.IsInfinity(DistanceThreshold)) throw new ArgumentOutOfRangeException(nameof(DistanceThreshold), "内点距离阈值必须为正。");
        if (Iterations < 1 || Iterations > 10000) throw new ArgumentOutOfRangeException(nameof(Iterations), "采样次数必须在 1..10000。");
        if (MinimumInliers < 3) throw new ArgumentOutOfRangeException(nameof(MinimumInliers), "最少内点数不能少于 3。");
        if (MaxScoringPoints < 0) throw new ArgumentOutOfRangeException(nameof(MaxScoringPoints));
        if (!(Confidence >= 0 && Confidence < 1)) throw new ArgumentOutOfRangeException(nameof(Confidence), "置信度必须在 [0, 1)。");
    }
}
