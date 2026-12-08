using System;
using System.Collections.Generic;

namespace DP.Vision.Algorithms;

/// <summary>截面上的一个采样。</summary>
public readonly struct HeightProfileSample
{
    /// <summary>创建采样。</summary><param name="distance">沿线距离（世界单位）。</param><param name="height">高度；无效为 NaN。</param><param name="position">图像坐标。</param>
    public HeightProfileSample(double distance, double height, PointD position) { Distance = distance; Height = height; Position = position; }
    /// <summary>从起点起的距离（按高度图列/行间距换算的世界单位）。</summary>
    public double Distance { get; }
    /// <summary>高度；无效为 NaN。</summary>
    public double Height { get; }
    /// <summary>采样点图像坐标。</summary>
    public PointD Position { get; }
    /// <summary>是否有效。</summary>
    public bool IsValid => !double.IsNaN(Height);
}

/// <summary>截面轮廓：采样序列及其统计。</summary>
public sealed class HeightProfile : IVisionDisplayFact
{
    private readonly HeightProfileSample[] _samples;

    /// <summary>创建截面；统计量由采样计算。</summary>
    /// <param name="start">起点。</param><param name="end">终点。</param><param name="samples">按距离递增的采样。</param>
    /// <param name="relativeToReference">是否相对基准面。</param><param name="unit">单位。</param>
    public HeightProfile(PointD start, PointD end, IEnumerable<HeightProfileSample> samples, bool relativeToReference, string unit)
    {
        if (samples == null) throw new ArgumentNullException(nameof(samples));
        Start = start; End = end; RelativeToReference = relativeToReference; Unit = unit ?? throw new ArgumentNullException(nameof(unit));
        _samples = new List<HeightProfileSample>(samples).ToArray();
        double min = double.PositiveInfinity, max = double.NegativeInfinity, sum = 0; int n = 0, lo = -1, hi = -1;
        for (int i = 0; i < _samples.Length; i++)
        {
            double h = _samples[i].Height;
            if (double.IsNaN(h)) continue;
            n++; sum += h;
            if (h < min) { min = h; lo = i; }
            if (h > max) { max = h; hi = i; }
        }
        ValidCount = n; LowestIndex = lo; HighestIndex = hi;
        Min = n == 0 ? double.NaN : min; Max = n == 0 ? double.NaN : max; Mean = n == 0 ? double.NaN : sum / n;
    }
    /// <summary>起点。</summary>
    public PointD Start { get; }
    /// <summary>终点。</summary>
    public PointD End { get; }
    /// <summary>采样。</summary>
    public IReadOnlyList<HeightProfileSample> Samples => _samples;
    /// <summary>截面长度（世界单位）。</summary>
    public double Length => _samples.Length == 0 ? 0 : _samples[_samples.Length - 1].Distance;
    /// <summary>有效采样数。</summary>
    public int ValidCount { get; }
    /// <summary>有效比例。</summary>
    public double ValidRatio => _samples.Length == 0 ? 0 : (double)ValidCount / _samples.Length;
    /// <summary>最低。</summary>
    public double Min { get; }
    /// <summary>最高。</summary>
    public double Max { get; }
    /// <summary>均值。</summary>
    public double Mean { get; }
    /// <summary>峰谷值。</summary>
    public double PeakToValley => Max - Min;
    /// <summary>最低点下标；没有有效点为 -1。</summary>
    public int LowestIndex { get; }
    /// <summary>最高点下标；没有有效点为 -1。</summary>
    public int HighestIndex { get; }
    /// <summary>是否相对基准面。</summary>
    public bool RelativeToReference { get; }
    /// <summary>单位。</summary>
    public string Unit { get; }
    /// <inheritdoc/>
    public string Summary => FormattableString.Invariant($"截面 {_samples.Length} 点（有效 {ValidCount}），长 {Length:G5}{Unit}；高度 {Min:G5}..{Max:G5}，均值 {Mean:G5}，峰谷 {PeakToValley:G4}。");
    /// <inheritdoc/>
    public IReadOnlyList<VisionDisplayItem> DisplayItems
    {
        get
        {
            var items = new List<VisionDisplayItem> { VisionDisplayItem.Segment(Start, End, EVisionDisplayRole.Result, "截面") };
            if (HighestIndex >= 0) items.Add(VisionDisplayItem.Point(_samples[HighestIndex].Position, EVisionDisplayRole.Result, FormattableString.Invariant($"最高 {Max:G5}")));
            if (LowestIndex >= 0) items.Add(VisionDisplayItem.Point(_samples[LowestIndex].Position, EVisionDisplayRole.Result, FormattableString.Invariant($"最低 {Min:G5}")));
            return items;
        }
    }
}
