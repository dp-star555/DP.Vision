using System;
using System.ComponentModel;

namespace DP.Vision.Algorithms;

/// <summary>高度图平滑方式。</summary>
public enum EHeightSmoothing
{
    /// <summary>不平滑。</summary>
    [Description("不平滑")] None,
    /// <summary>窗口内有效点均值。</summary>
    [Description("均值")] Mean,
    /// <summary>窗口内有效点高斯加权平均（σ 由窗口大小决定）。</summary>
    [Description("高斯")] Gaussian,
    /// <summary>窗口内有效点中值，去尖峰噪声并保留台阶边缘。</summary>
    [Description("中值")] Median
}

/// <summary>高度图滤波参数。</summary>
public sealed class HeightMapFilterOptions
{
    /// <summary>最大补洞长度（格数，按行、列分别计）；0 不补洞。</summary>
    public int MaxHoleSize { get; set; }
    /// <summary>平滑方式。</summary>
    public EHeightSmoothing Smoothing { get; set; }
    /// <summary>平滑窗口边长（奇数）。均值、高斯 3..31，中值 3..11。</summary>
    public int KernelSize { get; set; } = 3;

    /// <summary>检查参数。</summary>
    public void Validate()
    {
        if (MaxHoleSize < 0 || MaxHoleSize > 4096) throw new ArgumentOutOfRangeException(nameof(MaxHoleSize), "补洞长度必须在 0..4096。");
        if (!Enum.IsDefined(typeof(EHeightSmoothing), Smoothing)) throw new ArgumentOutOfRangeException(nameof(Smoothing));
        if (Smoothing == EHeightSmoothing.None) { if (MaxHoleSize == 0) throw new ArgumentException("没有选择任何处理（补洞长度为 0 且不平滑）。"); return; }
        int max = Smoothing == EHeightSmoothing.Median ? 11 : 31;
        if (KernelSize < 3 || KernelSize > max || KernelSize % 2 == 0) throw new ArgumentOutOfRangeException(nameof(KernelSize), $"窗口必须是 3..{max} 的奇数。");
    }
}
