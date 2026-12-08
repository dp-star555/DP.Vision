using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>
/// 点云滤波：裁剪、体素下采样、统计离群点剔除（见 <see cref="PointCloudFilterOptions"/> 的语义与执行顺序）。
/// 输出为无序点云；体素输出点是体素内点的质心，强度/法向/颜色同样取平均（法向再单位化）。
/// </summary>
[VisionCapability("3d.cloud-filter", VisionDomains.ThreeD, "点云滤波")]
public interface IPointCloudFilter
{
    /// <summary>执行滤波。</summary><param name="cloud">输入。</param><param name="options">参数。</param><param name="token">取消。</param><returns>结果。</returns>
    PointCloudFilterResult Filter(VisionPointCloud cloud, PointCloudFilterOptions options, CancellationToken token = default);
}
