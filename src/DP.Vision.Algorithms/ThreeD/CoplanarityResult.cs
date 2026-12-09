using System;
using System.Collections.Generic;
using System.ComponentModel;

namespace DP.Vision.Algorithms;

/// <summary>一个特征的共面度测量。</summary>
public sealed class CoplanarityFeature
{
    /// <summary>创建。</summary>
    /// <param name="index">特征序号。</param><param name="center">有效点中心（图像坐标）。</param><param name="position">代表点世界坐标（X、Y 为中心，Z 为代表高度）。</param>
    /// <param name="deviation">到基准面的有向距离；无效为 NaN。</param><param name="validCount">有效点数。</param><param name="pixelCount">区域点数。</param><param name="isSeating">是否为贴合面支撑点。</param>
    public CoplanarityFeature(int index, PointD center, Point3D position, double deviation, int validCount, int pixelCount, bool isSeating)
    {
        Index = index; Center = center; Position = position; Deviation = deviation; ValidCount = validCount; PixelCount = pixelCount; IsSeating = isSeating;
    }
    /// <summary>序号。</summary>
    [DisplayName("序号")] public int Index { get; }
    /// <summary>中心（图像坐标）。</summary>
    [DisplayName("中心")] public PointD Center { get; }
    /// <summary>代表点世界坐标。</summary>
    [DisplayName("代表点")] public Point3D Position { get; }
    /// <summary>代表高度。</summary>
    [DisplayName("高度")] public double Height => Position.Z;
    /// <summary>到基准面的有向距离。</summary>
    [DisplayName("偏差")] public double Deviation { get; }
    /// <summary>有效点数。</summary>
    [DisplayName("有效点")] public int ValidCount { get; }
    /// <summary>区域点数。</summary>
    [DisplayName("区域点")] public int PixelCount { get; }
    /// <summary>是否参与计算。</summary>
    [DisplayName("有效")] public bool IsValid => !double.IsNaN(Deviation);
    /// <summary>是否为贴合面支撑点。</summary>
    [DisplayName("支撑点")] public bool IsSeating { get; }
}

/// <summary>共面度结果。</summary>
public sealed class CoplanarityResult : IVisionDisplayFact
{
    private readonly CoplanarityFeature[] _features;

    /// <summary>创建结果。</summary><param name="features">各特征。</param><param name="plane">基准面。</param><param name="reference">基准面类型。</param><param name="unit">单位。</param>
    public CoplanarityResult(IEnumerable<CoplanarityFeature> features, VisionPlane plane, ECoplanarityReference reference, string unit)
    {
        if (features == null) throw new ArgumentNullException(nameof(features));
        _features = new List<CoplanarityFeature>(features).ToArray();
        Plane = plane ?? throw new ArgumentNullException(nameof(plane));
        Reference = reference; Unit = unit ?? throw new ArgumentNullException(nameof(unit));
        double min = double.PositiveInfinity, max = double.NegativeInfinity; int n = 0, lo = -1, hi = -1;
        for (int i = 0; i < _features.Length; i++)
        {
            double d = _features[i].Deviation;
            if (double.IsNaN(d)) continue;
            n++;
            if (d < min) { min = d; lo = i; }
            if (d > max) { max = d; hi = i; }
        }
        ValidCount = n; MinDeviation = n == 0 ? double.NaN : min; MaxDeviation = n == 0 ? double.NaN : max; LowestIndex = lo; HighestIndex = hi;
    }
    /// <summary>各特征。</summary>
    public IReadOnlyList<CoplanarityFeature> Features => _features;
    /// <summary>基准面。</summary>
    public VisionPlane Plane { get; }
    /// <summary>基准面类型。</summary>
    public ECoplanarityReference Reference { get; }
    /// <summary>有效特征数。</summary>
    public int ValidCount { get; }
    /// <summary>最小偏差。</summary>
    public double MinDeviation { get; }
    /// <summary>最大偏差。</summary>
    public double MaxDeviation { get; }
    /// <summary>共面度 = 最大偏差 − 最小偏差。</summary>
    public double Coplanarity => MaxDeviation - MinDeviation;
    /// <summary>最小偏差的特征下标，-1 为无。</summary>
    public int LowestIndex { get; }
    /// <summary>最大偏差的特征下标，-1 为无。</summary>
    public int HighestIndex { get; }
    /// <summary>单位。</summary>
    public string Unit { get; }
    /// <inheritdoc/>
    public string Summary => FormattableString.Invariant($"{_features.Length} 个特征（有效 {ValidCount}），共面度 {Coplanarity:G5}{Unit}，偏差 {MinDeviation:G5}..{MaxDeviation:G5}");
    /// <inheritdoc/>
    public IReadOnlyList<VisionDisplayItem> DisplayItems
    {
        get
        {
            var items = new List<VisionDisplayItem>(_features.Length);
            foreach (var f in _features)
            {
                var item = VisionDisplayItem.Point(f.Center, f.IsSeating ? EVisionDisplayRole.Input : EVisionDisplayRole.Result,
                    f.IsValid ? FormattableString.Invariant($"{f.Index}: {f.Deviation:G4}") : FormattableString.Invariant($"{f.Index}: 无效"));
                items.Add(f.IsValid ? item : item.WithTone(EVisionDisplayTone.Warning));
            }
            return items;
        }
    }
}
