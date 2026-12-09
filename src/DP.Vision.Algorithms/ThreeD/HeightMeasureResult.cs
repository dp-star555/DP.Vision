using System;
using System.Collections.Generic;

namespace DP.Vision.Algorithms;

/// <summary>
/// 高度图区域的高度统计。有基准面时高度 = 到基准面的有向垂直距离（高于基准为正），否则为原始 Z。
/// 显示坐标与二维图像一致（像素中心 = 列/行 + 0.5），可以直接叠加在伪彩高度图上。
/// </summary>
public sealed class HeightMeasureResult : IVisionDisplayFact
{
    /// <summary>创建结果；任何引擎都可以构造。</summary>
    /// <param name="regionCount">区域像素数。</param><param name="validCount">其中有效点数。</param>
    /// <param name="min">最低。</param><param name="max">最高。</param><param name="mean">均值。</param><param name="median">中位数。</param><param name="standardDeviation">标准差。</param>
    /// <param name="flatness">区域自身最小二乘平面下的峰谷值。</param><param name="volumeAbove">高于 0 的体积。</param><param name="volumeBelow">低于 0 的体积（正值）。</param>
    /// <param name="lowest">最低点像素。</param><param name="highest">最高点像素。</param><param name="relativeToReference">是否相对基准面。</param><param name="unit">单位。</param>
    public HeightMeasureResult(int regionCount, int validCount, double min, double max, double mean, double median, double standardDeviation,
        double flatness, double volumeAbove, double volumeBelow, PointD lowest, PointD highest, bool relativeToReference, string unit)
    {
        if (regionCount < 0 || validCount < 0 || validCount > regionCount) throw new ArgumentOutOfRangeException(nameof(validCount));
        RegionCount = regionCount; ValidCount = validCount; Min = min; Max = max; Mean = mean; Median = median; StandardDeviation = standardDeviation;
        Flatness = flatness; VolumeAbove = volumeAbove; VolumeBelow = volumeBelow; Lowest = lowest; Highest = highest; RelativeToReference = relativeToReference;
        Unit = unit ?? throw new ArgumentNullException(nameof(unit));
    }
    /// <summary>区域像素数。</summary>
    public int RegionCount { get; }
    /// <summary>有效点数。</summary>
    public int ValidCount { get; }
    /// <summary>有效点比例；遮挡、无回波越多越低，可作为数据可信度判据。</summary>
    public double ValidRatio => RegionCount == 0 ? 0 : (double)ValidCount / RegionCount;
    /// <summary>最低高度。</summary>
    public double Min { get; }
    /// <summary>最高高度。</summary>
    public double Max { get; }
    /// <summary>峰谷值 Max − Min。</summary>
    public double PeakToValley => Max - Min;
    /// <summary>平均高度。</summary>
    public double Mean { get; }
    /// <summary>高度中位数，对飞点不敏感，段差测量推荐用它。</summary>
    public double Median { get; }
    /// <summary>标准差。</summary>
    public double StandardDeviation { get; }
    /// <summary>平面度：区域点到其自身最小二乘平面的有向距离峰谷值（与基准面无关）；少于 3 点或区域在 XY 上共线（单行、单列）时为 NaN。</summary>
    public double Flatness { get; }
    /// <summary>高于 0 部分的体积（高度×单元面积求和）。</summary>
    public double VolumeAbove { get; }
    /// <summary>低于 0 部分的体积（正值）。</summary>
    public double VolumeBelow { get; }
    /// <summary>最低点像素中心。</summary>
    public PointD Lowest { get; }
    /// <summary>最高点像素中心。</summary>
    public PointD Highest { get; }
    /// <summary>高度是否相对基准面。</summary>
    public bool RelativeToReference { get; }
    /// <summary>单位。</summary>
    public string Unit { get; }
    /// <inheritdoc/>
    public string Summary => FormattableString.Invariant($"有效 {ValidCount}/{RegionCount}；高度 {Min:G5}..{Max:G5}{Unit}，均值 {Mean:G5}，中位 {Median:G5}；平面度 {Flatness:G4}；体积 +{VolumeAbove:G5}/−{VolumeBelow:G5}。");
    /// <inheritdoc/>
    public IReadOnlyList<VisionDisplayItem> DisplayItems => ValidCount == 0 ? Array.Empty<VisionDisplayItem>() : new[]
    {
        VisionDisplayItem.Point(Highest, EVisionDisplayRole.Result, FormattableString.Invariant($"最高 {Max:G5}")),
        VisionDisplayItem.Point(Lowest, EVisionDisplayRole.Result, FormattableString.Invariant($"最低 {Min:G5}")),
    };
}
