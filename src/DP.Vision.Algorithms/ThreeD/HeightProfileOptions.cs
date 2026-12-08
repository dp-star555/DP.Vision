using System;

namespace DP.Vision.Algorithms;

/// <summary>截面参数。</summary>
public sealed class HeightProfileOptions
{
    /// <summary>采样间隔（像素），默认 1。</summary>
    public double Step { get; set; } = 1;
    /// <summary>垂直于线段方向的平均带宽（像素，取整后的平行线条数），默认 1 只取中心线。</summary>
    public int BandWidth { get; set; } = 1;
    /// <summary>基准面；null 时为原始 Z。</summary>
    public VisionPlane? Reference { get; set; }
    /// <summary>最多采样点数。</summary>
    public int MaxSamples { get; set; } = 100_000;

    /// <summary>检查参数。</summary>
    public void Validate()
    {
        if (!(Step >= 0.05) || double.IsInfinity(Step)) throw new ArgumentOutOfRangeException(nameof(Step), "采样间隔至少 0.05 像素。");
        if (BandWidth < 1 || BandWidth > 1001) throw new ArgumentOutOfRangeException(nameof(BandWidth), "带宽必须在 1..1001。");
        if (MaxSamples < 2) throw new ArgumentOutOfRangeException(nameof(MaxSamples));
        if (Reference != null && Reference.NormalZ < 1e-6) throw new ArgumentException("基准面不能是竖直面。");
    }
}
