namespace DP.Vision;

/// <summary>点云软件渲染设置。</summary>
public sealed class PointCloudRenderOptions
{
    /// <summary>着色方式。</summary>
    public EPointCloudColoring Coloring { get; set; } = EPointCloudColoring.Height;
    /// <summary>高度调色板。</summary>
    public EHeightPalette Palette { get; set; } = EHeightPalette.Jet;
    /// <summary>色阶下限；null 取 0.5% 分位。</summary>
    public double? Low { get; set; }
    /// <summary>色阶上限；null 取 99.5% 分位。</summary>
    public double? High { get; set; }
    /// <summary>点的边长（像素，1..8）。</summary>
    public int PointSize { get; set; } = 2;
    /// <summary>最多绘制的点数，超出时等间隔抽稀（交互拖动时可调小保证帧率）；0 表示不限制。</summary>
    public int MaxPoints { get; set; }
    /// <summary>背景色 0xRRGGBB。</summary>
    public int Background { get; set; } = 0x202428;
    /// <summary>单一颜色 0xRRGGBB。</summary>
    public int SolidColor { get; set; } = 0xE0E0E0;
    /// <summary>
    /// 关注区域（有序点云的列/行，与二维 ROI、高度图像素一致）：区域外的点按 <see cref="FocusDim"/> 变暗，用来突出 ROI 或分割出的缺陷。
    /// null 或无序点云时不生效。
    /// </summary>
    public RegionGeometry? Focus { get; set; }
    /// <summary>关注区域外点的亮度系数，0..1，默认 0.3。</summary>
    public double FocusDim { get; set; } = .3;
}
