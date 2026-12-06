using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;

namespace DP.Vision.Algorithms;

/// <summary>色差公式。</summary>
public enum EColorDifference
{
    /// <summary>CIEDE2000，接近人眼感受，推荐。</summary>
    [Description("ΔE2000")] Ciede2000,
    /// <summary>CIE76，Lab 欧氏距离。</summary>
    [Description("ΔE76")] Cie76
}

/// <summary>一个参考颜色（通常从同一相机、同一光源下的良品取样）。</summary>
public sealed class ColorReference
{
    /// <summary>用 Lab 创建参考。</summary>
    public ColorReference(string name, LabColor lab)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("参考颜色需要名称。", nameof(name));
        if (double.IsNaN(lab.L) || double.IsNaN(lab.A) || double.IsNaN(lab.B)) throw new ArgumentOutOfRangeException(nameof(lab));
        Name = name; Lab = lab;
    }

    /// <summary>用 sRGB 编码均值（0..255）创建参考。</summary>
    public static ColorReference FromRgb(string name, double red, double green, double blue) => new ColorReference(name, ColorMath.ToLab(red, green, blue));

    /// <summary>名称。</summary>
    public string Name { get; }
    /// <summary>Lab。</summary>
    public LabColor Lab { get; }
}

/// <summary>与一个参考颜色的色差。</summary>
public sealed class ColorCandidate
{
    /// <summary>创建候选。</summary>
    public ColorCandidate(string name, double deltaE) { Name = name; DeltaE = deltaE; }
    /// <summary>参考名称。</summary>
    public string Name { get; }
    /// <summary>色差。</summary>
    public double DeltaE { get; }
    /// <inheritdoc/>
    public override string ToString() => string.Format(CultureInfo.InvariantCulture, "{0} ΔE {1:F2}", Name, DeltaE);
}

/// <summary>
/// 颜色判定结果：区域均值与各参考颜色的色差，最近且不超过最大色差的参考胜出。
/// 只有一个参考时就是“与标准色比较，ΔE 超限即 NG”。
/// </summary>
public sealed class ColorJudgeResult : IVisionDisplayFact
{
    internal ColorJudgeResult(ColorAnalysisResult measured, LabColor lab, EColorDifference metric, double maximum, IReadOnlyList<ColorCandidate> candidates, Geometry? area)
    {
        Measured = measured; Lab = lab; Metric = metric; MaximumDeltaE = maximum; Candidates = candidates;
        Hsv = ColorMath.ToHsv(measured.Red, measured.Green, measured.Blue);
        bool ok = candidates.Count > 0 && candidates[0].DeltaE <= maximum;
        ReasonCode = ok ? "" : "no_match";
        var label = ok ? candidates[0].ToString() : candidates.Count == 0 ? "无参考" : "超差 " + candidates[0];
        DisplayItems = area == null
            ? Array.Empty<VisionDisplayItem>()
            : new[] { new VisionDisplayItem(area, EVisionDisplayRole.Region, label.Length > 64 ? label.Substring(0, 64) : label).WithTone(ok ? EVisionDisplayTone.Ok : EVisionDisplayTone.Ng) };
    }

    /// <summary>图像身份。</summary>
    public string FrameId => Measured.FrameId;
    /// <summary>完成表示有参考颜色在最大色差以内。</summary>
    public EAlgorithmStatus Status => ReasonCode.Length == 0 ? EAlgorithmStatus.Completed : EAlgorithmStatus.InsufficientEvidence;
    /// <summary>未完成原因：no_match（最近的参考也超过最大色差，或没有参考）。</summary>
    public string ReasonCode { get; }
    /// <summary>胜出参考名；未完成时为空字符串。</summary>
    public string Label => ReasonCode.Length == 0 ? Candidates[0].Name : string.Empty;
    /// <summary>与最近参考的色差；没有参考时为正无穷。</summary>
    public double DeltaE => Candidates.Count == 0 ? double.PositiveInfinity : Candidates[0].DeltaE;
    /// <summary>判定所用公式。</summary>
    public EColorDifference Metric { get; }
    /// <summary>最大允许色差。</summary>
    public double MaximumDeltaE { get; }
    /// <summary>区域 RGB 均值。</summary>
    public ColorAnalysisResult Measured { get; }
    /// <summary>均值换算的 Lab。</summary>
    public LabColor Lab { get; }
    /// <summary>均值换算的 HSV。</summary>
    public HsvColor Hsv { get; }
    /// <summary>各参考的色差，从小到大。</summary>
    public IReadOnlyList<ColorCandidate> Candidates { get; }

    /// <inheritdoc/>
    public string Summary => Candidates.Count == 0 ? "没有参考颜色。"
        : ReasonCode.Length == 0
            ? string.Format(CultureInfo.InvariantCulture, "颜色 {0}，{1}（上限 {2:F2}），{3}。", Label, Candidates[0], MaximumDeltaE, Lab)
            : string.Format(CultureInfo.InvariantCulture, "最近的参考 {0} 超过上限 {1:F2}，{2}。", Candidates[0], MaximumDeltaE, Lab);

    /// <inheritdoc/>
    [Browsable(false)]
    public IReadOnlyList<VisionDisplayItem> DisplayItems { get; }
}

/// <summary>
/// 颜色判定规则（与引擎无关）：引擎只给出区域 RGB 均值（<see cref="IColorAnalyzer"/>），这里换算 Lab 并按色差选最近参考。
/// 先求 RGB 均值再换算，与多数商用颜色工具一致；区域内颜色不均（花纹、反光）时应先用颜色提取或掩码挑出要比较的像素。
/// </summary>
public static class ColorJudge
{
    /// <summary>判定。</summary>
    /// <param name="measured">区域 RGB 均值。</param><param name="references">参考颜色，名称不能重复。</param>
    /// <param name="maximumDeltaE">最大允许色差，&gt; 0。</param><param name="metric">色差公式。</param>
    /// <param name="area">可选显示区域（原图坐标），用 OK/NG 色显示。</param>
    public static ColorJudgeResult Judge(ColorAnalysisResult measured, IEnumerable<ColorReference> references, double maximumDeltaE,
        EColorDifference metric = EColorDifference.Ciede2000, Geometry? area = null)
    {
        if (measured == null) throw new ArgumentNullException(nameof(measured));
        if (references == null) throw new ArgumentNullException(nameof(references));
        if (double.IsNaN(maximumDeltaE) || maximumDeltaE <= 0 || double.IsInfinity(maximumDeltaE)) throw new ArgumentOutOfRangeException(nameof(maximumDeltaE));
        if (!Enum.IsDefined(typeof(EColorDifference), metric)) throw new ArgumentOutOfRangeException(nameof(metric));
        var list = references.ToArray();
        if (list.Any(r => r == null)) throw new ArgumentNullException(nameof(references));
        if (list.Select(r => r.Name).Distinct(StringComparer.Ordinal).Count() != list.Length) throw new ArgumentException("参考颜色名称不能重复。", nameof(references));
        var lab = ColorMath.ToLab(measured.Red, measured.Green, measured.Blue);
        var candidates = list
            .Select(r => new ColorCandidate(r.Name, metric == EColorDifference.Cie76 ? ColorMath.DeltaE76(lab, r.Lab) : ColorMath.DeltaE2000(lab, r.Lab)))
            .OrderBy(c => c.DeltaE).ThenBy(c => c.Name, StringComparer.Ordinal).ToArray();
        return new ColorJudgeResult(measured, lab, metric, maximumDeltaE, candidates, area);
    }
}
