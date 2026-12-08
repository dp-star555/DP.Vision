namespace DP.Vision;

/// <summary>点云着色方式。</summary>
public enum EPointCloudColoring
{
    /// <summary>按 Z 高度伪彩色。</summary>
    Height,
    /// <summary>按强度灰度；没有强度时退回按高度。</summary>
    Intensity,
    /// <summary>按点自带 RGB；没有颜色时退回按高度。</summary>
    Rgb,
    /// <summary>单一颜色。</summary>
    Solid,
}
