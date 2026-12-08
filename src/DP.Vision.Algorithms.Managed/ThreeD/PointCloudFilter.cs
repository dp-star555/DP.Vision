using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace DP.Vision.Algorithms;

/// <summary>
/// 托管点云滤波（<c>managed.3d-cloud-filter</c>）。体素下采样按体素整数坐标分组取质心（输出顺序按体素首次出现的顺序，结果确定）；
/// 统计离群点用均匀网格做 k 近邻搜索，逐点并行计算，结果与线程数无关。
/// </summary>
public sealed class PointCloudFilter : IPointCloudFilter
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "managed.3d-cloud-filter";

    /// <inheritdoc/>
    public PointCloudFilterResult Filter(VisionPointCloud cloud, PointCloudFilterOptions options, CancellationToken token = default)
    {
        if (cloud == null) throw new ArgumentNullException(nameof(cloud));
        if (options == null) throw new ArgumentNullException(nameof(options));
        options.Validate();
        var current = cloud.RemoveInvalid();
        int valid = current.Count;
        token.ThrowIfCancellationRequested();
        if (options.CropBox is Box3D box)
        {
            var keep = new List<int>(current.Count);
            for (int i = 0; i < current.Count; i++) { var p = current[i]; if (box.Contains(p.X, p.Y, p.Z)) keep.Add(i); }
            current = current.Select(keep);
        }
        int cropped = current.Count;
        token.ThrowIfCancellationRequested();
        if (options.VoxelSize > 0) current = PointCloudFiltering.VoxelDownsample(current, options.VoxelSize, token);
        int voxel = current.Count;
        int removed = 0;
        if (options.OutlierNeighbors > 0 && current.Count > options.OutlierNeighbors)
        {
            var keep = PointCloudFiltering.StatisticalInliers(current, options.OutlierNeighbors, options.OutlierStdRatio, token);
            removed = current.Count - keep.Count;
            current = current.Select(keep);
        }
        return new PointCloudFilterResult(current, cloud.Count, valid, cropped, voxel, removed);
    }
}
