using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>
/// 高度图区域测量：高度极值/均值/中位数、平面度、体积。区域使用与二维图像相同的 <see cref="RegionGeometry"/>（行列下标），
/// 因此二维 ROI、定位跟随与掩码组合规则都直接适用。段差 = 两个区域中位数（或均值）之差，由工具层组合。
/// </summary>
[VisionCapability("3d.height-measure", VisionDomains.ThreeD, "高度测量")]
public interface IHeightMeasurer
{
    /// <summary>测量区域高度。</summary>
    /// <param name="map">高度图。</param><param name="region">区域；null 为整幅高度图。越界游程拒绝。</param>
    /// <param name="reference">基准面；null 时直接用 Z。</param><param name="token">取消。</param>
    /// <returns>结果；区域内没有有效点时各统计量为 NaN、ValidCount 为 0。</returns>
    HeightMeasureResult Measure(VisionHeightMap map, RegionGeometry? region = null, VisionPlane? reference = null, CancellationToken token = default);
}
