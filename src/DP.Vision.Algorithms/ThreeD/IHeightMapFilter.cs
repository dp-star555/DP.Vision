using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>
/// 高度图预处理：先按行、列线性插值补小孔（两侧都有有效点、孔长不超过上限才补；贴边缺口不补），
/// 再做忽略无效点的平滑（均值、高斯、中值）。平滑不会把原本无效的点变成有效，补洞是唯一会新增有效点的步骤。
/// 输出与输入同尺寸、同标定；输入不被修改。
/// </summary>
[VisionCapability("3d.heightmap-filter", VisionDomains.ThreeD, "高度图滤波")]
public interface IHeightMapFilter
{
    /// <summary>滤波。</summary>
    /// <param name="map">高度图。</param><param name="options">参数。</param><param name="token">取消。</param><returns>结果。</returns>
    HeightMapFilterResult Filter(VisionHeightMap map, HeightMapFilterOptions options, CancellationToken token = default);
}
