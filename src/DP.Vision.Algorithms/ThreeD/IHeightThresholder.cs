using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>
/// 高度阈值分割：选出高度落在 [下限, 上限] 内的有效点，结果是与高度图同行同列的二维区域，
/// 可以直接交给连通域、区域运算、掩膜等二维算子（凸起、凹坑、异物、缺料检测）。
/// 有基准面时高度为到基准面的有向垂直距离（与 <see cref="IHeightMeasurer"/> 一致）；
/// 也可以改为选无效点（无回波、遮挡），用来查缺数据区域。
/// </summary>
[VisionCapability("3d.height-threshold", VisionDomains.ThreeD, "高度阈值分割")]
public interface IHeightThresholder
{
    /// <summary>分割。</summary>
    /// <param name="map">高度图。</param><param name="options">阈值。</param>
    /// <param name="region">只在该区域内分割；null 为整幅。越界游程拒绝。</param><param name="token">取消。</param>
    /// <returns>结果。</returns>
    HeightThresholdResult Threshold(VisionHeightMap map, HeightThresholdOptions options, RegionGeometry? region = null, CancellationToken token = default);
}
