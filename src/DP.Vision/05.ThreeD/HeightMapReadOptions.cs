namespace DP.Vision;

/// <summary>读取深度图文件时的换算设置。文件由本库写出时，横向分辨率、偏移和单位从文件描述读取，这里的对应值被忽略。</summary>
public sealed class HeightMapReadOptions
{
    /// <summary>每个原始值单位对应的高度；浮点文件通常为 1。</summary>
    public double ZScale { get; set; } = 1;
    /// <summary>原始值 0 对应的高度。</summary>
    public double ZOffset { get; set; }
    /// <summary>表示无效的原始值（如 0、-9999、-1e6）；null 表示只有 NaN 无效。</summary>
    public double? InvalidValue { get; set; }
    /// <summary>列方向采样间距。</summary>
    public double ScaleX { get; set; } = 1;
    /// <summary>行方向采样间距。</summary>
    public double ScaleY { get; set; } = 1;
    /// <summary>单位。</summary>
    public string Unit { get; set; } = "mm";
}
