using System;
using System.Threading;
using DP.Vision.Algorithms;
#if HALCON_SDK
using HalconDotNet;
#endif

namespace DP.Vision.Halcon;

/// <summary>
/// HALCON 点云滤波（<c>halcon.3d-cloud-filter</c>）：裁剪用 select_points_object_model_3d（三个坐标属性同时限定），
/// 体素下采样用 sample_object_model_3d（method=fast，同一体素内的点合并为一个点）。
/// 关键差异：HALCON 的体素网格原点与托管实现（坐标原点）不同，输出点数可能有少量差异；HALCON 没有统计离群点算子，
/// 这一步调用中立 <see cref="PointCloudFiltering.StatisticalInliers"/>，与托管实现完全一致。
/// 点云带强度/法向/颜色时，HALCON 路径不搬运这些扩展属性，整个滤波改用中立参考实现，避免属性丢失。
/// </summary>
public sealed class HalconPointCloudFilter : IPointCloudFilter
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "halcon.3d-cloud-filter";

    /// <inheritdoc/>
    public PointCloudFilterResult Filter(VisionPointCloud cloud, PointCloudFilterOptions options, CancellationToken token = default)
    {
        if (cloud == null) throw new ArgumentNullException(nameof(cloud));
        if (options == null) throw new ArgumentNullException(nameof(options));
        options.Validate();
#if HALCON_SDK
        if (cloud.HasIntensities || cloud.HasNormals || cloud.HasColors) return FilterNeutral(cloud, options, token);
        HalconMemoryPolicy.Apply();
        var current = cloud.RemoveInvalid();
        int valid = current.Count;
        token.ThrowIfCancellationRequested();
        if (options.CropBox is Box3D box && current.Count > 0)
        {
            HTuple? model = null, selected = null;
            try
            {
                model = HalconObjectModel3D.FromCloud(current);
                HOperatorSet.SelectPointsObjectModel3d(model, new HTuple("point_coord_x", "point_coord_y", "point_coord_z"),
                    new HTuple(box.Min.X, box.Min.Y, box.Min.Z), new HTuple(box.Max.X, box.Max.Y, box.Max.Z), out selected);
                current = HalconObjectModel3D.ToCloud(selected, cloud.Unit);
            }
            finally { HalconObjectModel3D.Clear(selected); HalconObjectModel3D.Clear(model); }
        }
        int cropped = current.Count;
        token.ThrowIfCancellationRequested();
        if (options.VoxelSize > 0 && current.Count > 0)
        {
            HTuple? model = null, sampled = null;
            try
            {
                model = HalconObjectModel3D.FromCloud(current);
                HOperatorSet.SampleObjectModel3d(model, "fast", options.VoxelSize, new HTuple(), new HTuple(), out sampled);
                current = HalconObjectModel3D.ToCloud(sampled, cloud.Unit);
            }
            finally { HalconObjectModel3D.Clear(sampled); HalconObjectModel3D.Clear(model); }
        }
        int voxel = current.Count, removed = 0;
        if (options.OutlierNeighbors > 0 && current.Count > options.OutlierNeighbors)
        {
            var keep = PointCloudFiltering.StatisticalInliers(current, options.OutlierNeighbors, options.OutlierStdRatio, token);
            removed = current.Count - keep.Count; current = current.Select(keep);
        }
        return new PointCloudFilterResult(current, cloud.Count, valid, cropped, voxel, removed);
#else
        throw HalconPixels.MissingSdk();
#endif
    }

#if HALCON_SDK
    private static PointCloudFilterResult FilterNeutral(VisionPointCloud cloud, PointCloudFilterOptions options, CancellationToken token)
    {
        var current = cloud.RemoveInvalid(); int valid = current.Count;
        if (options.CropBox is Box3D box)
        {
            var keep = new System.Collections.Generic.List<int>(current.Count);
            for (int i = 0; i < current.Count; i++) { var p = current[i]; if (box.Contains(p.X, p.Y, p.Z)) keep.Add(i); }
            current = current.Select(keep);
        }
        int cropped = current.Count;
        if (options.VoxelSize > 0) current = PointCloudFiltering.VoxelDownsample(current, options.VoxelSize, token);
        int voxel = current.Count, removed = 0;
        if (options.OutlierNeighbors > 0 && current.Count > options.OutlierNeighbors)
        {
            var keep = PointCloudFiltering.StatisticalInliers(current, options.OutlierNeighbors, options.OutlierStdRatio, token);
            removed = current.Count - keep.Count; current = current.Select(keep);
        }
        return new PointCloudFilterResult(current, cloud.Count, valid, cropped, voxel, removed);
    }
#endif
}
