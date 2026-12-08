using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>
/// 基准平面拟合：在点云中找出最大的平面内点集并精修。结果用于高度/段差测量的基准面、去倾斜和平面度判定。
/// 契约语义：内点 = 到平面垂直距离不超过阈值的有效点；精修为内点的正交最小二乘（总体最小二乘）；无效点（NaN）忽略。
/// 内点不足时抛出 <see cref="AlgorithmStatusException"/>（状态 InsufficientEvidence）。
/// </summary>
[VisionCapability("3d.plane-fit", VisionDomains.ThreeD, "基准平面拟合")]
public interface IPlaneFitter
{
    /// <summary>拟合平面。</summary>
    /// <param name="cloud">点云（有序或无序）。用高度图的局部区域拟合时用 <see cref="HeightMapRegion.FitPlane"/>（局部坐标拟合，避免大偏移下单精度丢位）。</param>
    /// <param name="options">参数；null 用默认值。</param><param name="token">取消。</param><returns>结果。</returns>
    PlaneFitResult Fit(VisionPointCloud cloud, PlaneFitOptions? options = null, CancellationToken token = default);
}
