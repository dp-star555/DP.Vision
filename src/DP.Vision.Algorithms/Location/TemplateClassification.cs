using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;

namespace DP.Vision.Algorithms;

/// <summary>一个类别的匹配证据：同一类别可有多个模板（如正反面、版本差异），类别分数取其中最高者。</summary>
public sealed class TemplateClassScore
{
    /// <summary>创建类别证据。</summary>
    public TemplateClassScore(string label, double score, bool found, TemplatePoseResult best)
    {
        Label = label; Score = score; Found = found; Best = best;
    }

    /// <summary>类别名。</summary>
    public string Label { get; }
    /// <summary>类别分数：该类各模板最佳候选分数的最大值（引擎定义，非概率）。</summary>
    public double Score { get; }
    /// <summary>是否有模板达到最小分数。</summary>
    public bool Found { get; }
    /// <summary>得分最高的模板匹配结果。</summary>
    public TemplatePoseResult Best { get; }

    /// <inheritdoc/>
    public override string ToString() => string.Format(CultureInfo.InvariantCulture, "{0} {1:F4}{2}", Label, Score, Found ? "" : "（未达标）");
}

/// <summary>
/// 多模板分类结果：恰好一个类别胜出时完成。
/// 胜出须同时满足：该类有模板达到最小分数，且领先第二名类别至少“最小分差”；否则证据不足（no_match 或 ambiguous），
/// 此时 <see cref="Label"/> 为空，候选仍保留以便查看。
/// </summary>
public sealed class TemplateClassificationResult : IVisionGeometryFact, IVisionDisplayFact
{
    internal TemplateClassificationResult(string frameId, IReadOnlyList<TemplateClassScore> classes, string reasonCode, double margin)
    {
        FrameId = frameId; Classes = classes; ReasonCode = reasonCode; Margin = margin;
    }

    /// <inheritdoc/>
    public string FrameId { get; }
    /// <summary>完成表示有唯一胜出类别。</summary>
    public EAlgorithmStatus Status => ReasonCode.Length == 0 ? EAlgorithmStatus.Completed : EAlgorithmStatus.InsufficientEvidence;
    /// <summary>未完成原因：no_match（没有类别达到最小分数）或 ambiguous（领先不足最小分差）。</summary>
    public string ReasonCode { get; }
    /// <summary>胜出类别；未完成时为空字符串。</summary>
    public string Label => ReasonCode.Length == 0 ? Classes[0].Label : string.Empty;
    /// <summary>最高类别分数；没有类别时为 0。</summary>
    public double Score => Classes.Count == 0 ? 0 : Classes[0].Score;
    /// <summary>最高与第二名类别的分数差；只有一个类别时为最高分本身。</summary>
    public double Margin { get; }
    /// <summary>各类别证据，按分数从高到低。</summary>
    public IReadOnlyList<TemplateClassScore> Classes { get; }
    /// <summary>胜出类别的最佳匹配；未完成时为空。</summary>
    public TemplatePoseResult? Match => ReasonCode.Length == 0 ? Classes[0].Best : null;

    /// <inheritdoc/>
    public string Summary => Classes.Count == 0 ? "没有类别。"
        : ReasonCode == "no_match" ? string.Format(CultureInfo.InvariantCulture, "没有类别达到最小分数（最高 {0}）。", Classes[0])
        : ReasonCode == "ambiguous" ? string.Format(CultureInfo.InvariantCulture, "{0} 与 {1} 分差 {2:F4} 不足，无法区分。", Classes[0], Classes[1], Margin)
        : string.Format(CultureInfo.InvariantCulture, "类别 {0}，分数 {1:F4}，领先 {2:F4}。", Label, Score, Margin);

    /// <inheritdoc/>
    [Browsable(false)]
    public IReadOnlyList<VisionDisplayItem> DisplayItems => Match?.DisplayItems ?? Array.Empty<VisionDisplayItem>();

    /// <inheritdoc/>
    [Browsable(false)]
    public IReadOnlyList<Geometry> DisplayGeometry => VisionDisplay.Geometries(DisplayItems);
}

/// <summary>
/// 多模板分类规则（与引擎无关）：每个模板各自匹配（引擎只产生分数），按类别取最高分，再判胜出。
/// 模板分数由引擎定义，不同实现之间不可比较，所以同一次分类的模板须使用同一个匹配实现。
/// </summary>
public static class TemplateClassification
{
    /// <summary>按类别汇总并判定。</summary>
    /// <param name="frameId">图像身份，各匹配结果须属于同一帧。</param>
    /// <param name="results">(类别名, 该模板的匹配结果)；同名类别合并。</param>
    /// <param name="minimumMargin">胜出类别须领先第二名的最小分差，0..1。</param>
    public static TemplateClassificationResult Classify(string frameId, IEnumerable<(string Label, TemplatePoseResult Result)> results, double minimumMargin)
    {
        if (string.IsNullOrWhiteSpace(frameId)) throw new ArgumentException("需要图像身份。", nameof(frameId));
        if (results == null) throw new ArgumentNullException(nameof(results));
        if (double.IsNaN(minimumMargin) || minimumMargin < 0 || minimumMargin > 1) throw new ArgumentOutOfRangeException(nameof(minimumMargin));
        var list = results.ToArray();
        foreach (var (label, result) in list)
        {
            if (string.IsNullOrWhiteSpace(label)) throw new ArgumentException("类别名不能为空。", nameof(results));
            if (result == null) throw new ArgumentNullException(nameof(results));
            if (result.FrameId != frameId) throw new ArgumentException("匹配结果不属于同一帧。", nameof(results));
        }
        var classes = list.GroupBy(r => r.Label, StringComparer.Ordinal)
            .Select(g =>
            {
                // 达标模板优先，其次分数。
                var best = g.OrderByDescending(r => r.Result.Found).ThenByDescending(r => r.Result.Score).First().Result;
                return new TemplateClassScore(g.Key, g.Max(r => r.Result.Score), g.Any(r => r.Result.Found), best);
            })
            .OrderByDescending(c => c.Found).ThenByDescending(c => c.Score).ThenBy(c => c.Label, StringComparer.Ordinal)
            .ToArray();
        if (classes.Length == 0 || !classes[0].Found) return new TemplateClassificationResult(frameId, classes, "no_match", classes.Length == 0 ? 0 : classes[0].Score);
        double second = classes.Skip(1).Select(c => c.Score).DefaultIfEmpty(0).Max();
        double margin = classes[0].Score - second;
        return new TemplateClassificationResult(frameId, classes, margin < minimumMargin ? "ambiguous" : "", margin);
    }
}
