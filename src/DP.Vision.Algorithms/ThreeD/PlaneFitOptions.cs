using System;

namespace DP.Vision.Algorithms;

/// <summary>基准平面拟合参数。距离单位与点云单位相同。</summary>
public sealed class PlaneFitOptions
{
    /// <summary>内点到平面的最大垂直距离，必须为正。按传感器噪声的 3 倍左右设置。</summary>
    public double DistanceThreshold { get; set; } = .05;
    /// <summary>RANSAC 采样次数 1..10000；数据干净时少量即可，外点比例高时加大。</summary>
    public int Iterations { get; set; } = 200;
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
    }
}
