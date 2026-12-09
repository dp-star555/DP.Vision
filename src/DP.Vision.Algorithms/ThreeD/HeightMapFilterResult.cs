using System;

namespace DP.Vision.Algorithms;

/// <summary>高度图滤波结果。</summary>
public sealed class HeightMapFilterResult
{
    /// <summary>创建结果。</summary><param name="heightMap">输出高度图。</param><param name="filledCount">补上的点数。</param><param name="validCount">输出有效点数。</param>
    public HeightMapFilterResult(VisionHeightMap heightMap, long filledCount, long validCount)
    {
        HeightMap = heightMap ?? throw new ArgumentNullException(nameof(heightMap));
        if (filledCount < 0 || validCount < 0) throw new ArgumentOutOfRangeException(nameof(filledCount));
        FilledCount = filledCount; ValidCount = validCount;
    }
    /// <summary>输出高度图。</summary>
    public VisionHeightMap HeightMap { get; }
    /// <summary>补上的点数。</summary>
    public long FilledCount { get; }
    /// <summary>输出有效点数。</summary>
    public long ValidCount { get; }
    /// <summary>说明。</summary>
    public string Summary => FormattableString.Invariant($"补洞 {FilledCount} 点，输出有效 {ValidCount}/{(long)HeightMap.Width * HeightMap.Height}");
}
