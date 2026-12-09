using System;

namespace DP.Vision.Algorithms;

/// <summary>间隙面差参数（长度、高度都是世界单位）。</summary>
public sealed class GapFlushOptions
{
    /// <summary>每侧用于拟合表面直线的长度（从截面端点算起）。</summary>
    public double SurfaceLength { get; set; } = 1;
    /// <summary>低于表面直线多少算进入间隙。</summary>
    public double GapDepth { get; set; } = 0.1;
    /// <summary>表面段至少需要的有效采样数，默认 5。</summary>
    public int MinSurfaceSamples { get; set; } = 5;

    /// <summary>检查参数。</summary>
    public void Validate()
    {
        if (!(SurfaceLength > 0) || double.IsInfinity(SurfaceLength)) throw new ArgumentOutOfRangeException(nameof(SurfaceLength), "表面长度必须是正数。");
        if (!(GapDepth > 0) || double.IsInfinity(GapDepth)) throw new ArgumentOutOfRangeException(nameof(GapDepth), "间隙深度阈值必须是正数。");
        if (MinSurfaceSamples < 2) throw new ArgumentOutOfRangeException(nameof(MinSurfaceSamples), "表面段至少 2 个采样。");
    }
}
