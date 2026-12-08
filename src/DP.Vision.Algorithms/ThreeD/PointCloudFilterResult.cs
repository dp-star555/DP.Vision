using System;

namespace DP.Vision.Algorithms;

/// <summary>点云滤波结果与各步骤后的点数，便于调参时看清每一步去掉了多少点。</summary>
public sealed class PointCloudFilterResult
{
    /// <summary>创建结果。</summary>
    /// <param name="cloud">输出点云（无序）。</param><param name="inputCount">输入点数（含无效点）。</param><param name="validCount">去无效点后。</param>
    /// <param name="croppedCount">裁剪后。</param><param name="voxelCount">体素下采样后。</param><param name="outlierRemovedCount">离群点剔除的点数。</param>
    public PointCloudFilterResult(VisionPointCloud cloud, int inputCount, int validCount, int croppedCount, int voxelCount, int outlierRemovedCount)
    {
        Cloud = cloud ?? throw new ArgumentNullException(nameof(cloud));
        InputCount = inputCount; ValidCount = validCount; CroppedCount = croppedCount; VoxelCount = voxelCount; OutlierRemovedCount = outlierRemovedCount;
    }
    /// <summary>输出点云。</summary>
    public VisionPointCloud Cloud { get; }
    /// <summary>输入点数。</summary>
    public int InputCount { get; }
    /// <summary>有效点数。</summary>
    public int ValidCount { get; }
    /// <summary>裁剪后点数。</summary>
    public int CroppedCount { get; }
    /// <summary>下采样后点数。</summary>
    public int VoxelCount { get; }
    /// <summary>离群点剔除数。</summary>
    public int OutlierRemovedCount { get; }
    /// <summary>一行说明。</summary>
    public string Summary => FormattableString.Invariant($"点数 {InputCount} → 有效 {ValidCount} → 裁剪 {CroppedCount} → 下采样 {VoxelCount} → 去离群 {Cloud.Count}");
}
