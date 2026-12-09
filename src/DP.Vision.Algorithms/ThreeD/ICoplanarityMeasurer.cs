using System.Collections.Generic;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>
/// 多特征共面度：每个特征区域（引脚、焊球、凸台、螺柱……）取一个代表高度，与基准面比较，得到各特征偏差和共面度（最大偏差 − 最小偏差）。
/// 基准面可为最小二乘面、贴合面（零件放在平面上时接触的三点：其三角形包含各特征中心的重心，其他特征都在同一侧，即 JEDEC 意义的 seating plane）或给定平面。
/// 偏差为到基准面的有向垂直距离（向 +Z 为正）。
/// </summary>
[VisionCapability("3d.coplanarity", VisionDomains.ThreeD, "共面度")]
public interface ICoplanarityMeasurer
{
    /// <summary>测量。</summary>
    /// <param name="map">高度图。</param><param name="features">特征区域（行列下标），至少 3 个。</param>
    /// <param name="options">参数；null 用默认值。</param><param name="token">取消。</param><returns>结果。</returns>
    CoplanarityResult Measure(VisionHeightMap map, IReadOnlyList<RegionGeometry> features, CoplanarityOptions? options = null, CancellationToken token = default);
}
