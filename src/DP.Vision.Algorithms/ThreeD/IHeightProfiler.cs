using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>
/// 截面轮廓：沿高度图上的一条线段等距采样高度，得到“距离—高度”曲线，用于测台阶、槽深、焊缝余高、翘曲等截面尺寸。
/// 坐标与二维图像一致（像素中心 = 列/行 + 0.5）；采样点高度为双线性插值（只用有效邻点，全无效为 NaN）；
/// 带宽大于 1 时在垂直于线段方向取多条平行线的有效值平均，抑制噪声。有基准面时高度为到基准面的有向垂直距离。
/// </summary>
[VisionCapability("3d.profile", VisionDomains.ThreeD, "截面轮廓")]
public interface IHeightProfiler
{
    /// <summary>提取截面。</summary>
    /// <param name="map">高度图。</param><param name="start">起点（图像坐标）。</param><param name="end">终点（图像坐标）。</param>
    /// <param name="options">参数；null 用默认值。</param><param name="token">取消。</param><returns>截面。</returns>
    HeightProfile Extract(VisionHeightMap map, PointD start, PointD end, HeightProfileOptions? options = null, CancellationToken token = default);
}
