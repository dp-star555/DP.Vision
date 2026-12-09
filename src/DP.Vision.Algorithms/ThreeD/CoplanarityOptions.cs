using System;
using System.ComponentModel;

namespace DP.Vision.Algorithms;

/// <summary>特征的代表高度。</summary>
public enum EFeatureHeight
{
    /// <summary>最高点。</summary>
    [Description("最高")] Max,
    /// <summary>均值。</summary>
    [Description("均值")] Mean,
    /// <summary>中值。</summary>
    [Description("中位数")] Median,
    /// <summary>百分位（见 <see cref="CoplanarityOptions.Percentile"/>），比最高点抗噪。</summary>
    [Description("百分位")] Percentile,
    /// <summary>最低点。</summary>
    [Description("最低")] Min
}

/// <summary>共面度基准面。</summary>
public enum ECoplanarityReference
{
    /// <summary>各特征代表点的最小二乘面。</summary>
    [Description("最小二乘面")] LeastSquares,
    /// <summary>贴合面：零件放在平面上时的接触面（三点支撑，重心落在三角形内）。</summary>
    [Description("贴合面")] Seating,
    /// <summary>给定平面（<see cref="CoplanarityOptions.Plane"/>）。</summary>
    [Description("给定平面")] Given
}

/// <summary>贴合面在特征的哪一侧。</summary>
public enum ESeatingSide
{
    /// <summary>特征朝 +Z（朝传感器）伸出，平面从上方压在最高的特征上。</summary>
    [Description("朝上(压在顶点上)")] Top,
    /// <summary>特征朝 −Z 伸出，平面从下方托住最低的特征。</summary>
    [Description("朝下(托在底点上)")] Bottom
}

/// <summary>共面度参数。</summary>
public sealed class CoplanarityOptions
{
    /// <summary>代表高度，默认百分位。</summary>
    public EFeatureHeight FeatureHeight { get; set; } = EFeatureHeight.Percentile;
    /// <summary>百分位（0..100），默认 95。</summary>
    public double Percentile { get; set; } = 95;
    /// <summary>基准面，默认贴合面。</summary>
    public ECoplanarityReference Reference { get; set; } = ECoplanarityReference.Seating;
    /// <summary>贴合面方向，默认 Top。</summary>
    public ESeatingSide SeatingSide { get; set; } = ESeatingSide.Top;
    /// <summary>给定平面（Reference = Given 时必填）。</summary>
    public VisionPlane? Plane { get; set; }
    /// <summary>特征至少需要的有效点数，少于它的特征判为无效、不参与基准面和共面度，默认 1。</summary>
    public int MinValidPoints { get; set; } = 1;

    /// <summary>检查参数。</summary>
    public void Validate()
    {
        if (!Enum.IsDefined(typeof(EFeatureHeight), FeatureHeight)) throw new ArgumentOutOfRangeException(nameof(FeatureHeight));
        if (!Enum.IsDefined(typeof(ECoplanarityReference), Reference)) throw new ArgumentOutOfRangeException(nameof(Reference));
        if (!Enum.IsDefined(typeof(ESeatingSide), SeatingSide)) throw new ArgumentOutOfRangeException(nameof(SeatingSide));
        if (!(Percentile >= 0 && Percentile <= 100)) throw new ArgumentOutOfRangeException(nameof(Percentile), "百分位必须在 0..100。");
        if (MinValidPoints < 1) throw new ArgumentOutOfRangeException(nameof(MinValidPoints));
        if (Reference == ECoplanarityReference.Given)
        {
            if (Plane == null) throw new ArgumentException("给定基准面时必须提供平面。");
            if (Plane.NormalZ < 1e-6) throw new ArgumentException("基准面不能是竖直面。");
        }
    }
}
