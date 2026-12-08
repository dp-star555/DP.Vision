using System;

namespace DP.Vision.Algorithms;

/// <summary>
/// 点云滤波参数，按固定顺序执行：去无效点 → 裁剪盒 → 体素下采样 → 统计离群点剔除。未设置的步骤跳过。
/// </summary>
public sealed class PointCloudFilterOptions
{
    /// <summary>只保留盒内的点；null 不裁剪。</summary>
    public Box3D? CropBox { get; set; }
    /// <summary>体素边长；大于 0 时每个体素输出一个点（体素内点的质心），用于均匀降采样。</summary>
    public double VoxelSize { get; set; }
    /// <summary>统计离群点剔除的近邻数 k；0 不执行。常用 8..30。</summary>
    public int OutlierNeighbors { get; set; }
    /// <summary>
    /// 统计离群点阈值：某点到 k 个近邻的平均距离大于 全体均值 + 倍数×标准差 时剔除。常用 1..3，越小剔除越多。
    /// </summary>
    public double OutlierStdRatio { get; set; } = 2;

    /// <summary>检查参数范围。</summary>
    public void Validate()
    {
        if (VoxelSize < 0 || double.IsNaN(VoxelSize) || double.IsInfinity(VoxelSize)) throw new ArgumentOutOfRangeException(nameof(VoxelSize));
        if (OutlierNeighbors < 0 || OutlierNeighbors > 100) throw new ArgumentOutOfRangeException(nameof(OutlierNeighbors), "近邻数必须在 0..100。");
        if (OutlierNeighbors > 0 && (!(OutlierStdRatio >= 0) || double.IsInfinity(OutlierStdRatio))) throw new ArgumentOutOfRangeException(nameof(OutlierStdRatio));
    }
}
