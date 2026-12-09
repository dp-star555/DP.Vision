using System;

namespace DP.Vision.Algorithms;

/// <summary>高度阈值分割结果。</summary>
public sealed class HeightThresholdResult
{
    /// <summary>创建结果。</summary>
    /// <param name="region">选中区域（行列下标）。</param><param name="examinedCount">参与比较的点数（区域内全部点）。</param><param name="validCount">其中有效点数。</param>
    public HeightThresholdResult(RegionGeometry region, long examinedCount, long validCount)
    {
        Region = region ?? throw new ArgumentNullException(nameof(region));
        if (examinedCount < 0 || validCount < 0 || validCount > examinedCount) throw new ArgumentOutOfRangeException(nameof(validCount));
        ExaminedCount = examinedCount; ValidCount = validCount;
    }
    /// <summary>选中区域。</summary>
    public RegionGeometry Region { get; }
    /// <summary>选中点数。</summary>
    public long SelectedCount => Region.AreaPixels;
    /// <summary>参与比较的点数。</summary>
    public long ExaminedCount { get; }
    /// <summary>其中有效点数。</summary>
    public long ValidCount { get; }
    /// <summary>说明。</summary>
    public string Summary => FormattableString.Invariant($"选中 {SelectedCount}/{ExaminedCount} 点（有效 {ValidCount}）");
}
