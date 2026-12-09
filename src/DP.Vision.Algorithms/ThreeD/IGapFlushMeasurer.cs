namespace DP.Vision.Algorithms;

/// <summary>
/// 间隙面差：在一条横跨缝隙的截面上，两端各拟合一段表面直线，从两侧向中间找表面边缘（数据缺失或低于表面直线超过深度阈值处），
/// 间隙 = 两边缘沿截面的距离，面差 = 右表面减左表面在间隙中点处的高度差（右高为正）。用于车身、壳体、拼板的缝宽和高低差。
/// </summary>
[VisionCapability("3d.gap-flush", VisionDomains.ThreeD, "间隙面差")]
public interface IGapFlushMeasurer
{
    /// <summary>测量。</summary>
    /// <param name="profile">截面（起点在左表面、终点在右表面）。</param><param name="options">参数。</param><returns>结果。</returns>
    GapFlushResult Measure(HeightProfile profile, GapFlushOptions options);
}
