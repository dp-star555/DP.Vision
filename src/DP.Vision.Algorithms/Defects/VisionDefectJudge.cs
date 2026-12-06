using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;

namespace DP.Vision.Algorithms;

/// <summary>
/// 一个缺陷等级：满足全部下限条件的缺陷归入该等级；再用允许个数和允许总面积判定该等级是否超限。
/// 条件为 0（或类别为空）表示不限制。等级按列表顺序匹配，排在前面的优先，所以应把严重等级放在前面。
/// </summary>
public sealed class VisionDefectGrade
{
    /// <summary>创建等级。</summary>
    /// <param name="name">等级名，例如“严重”“一般”“轻微”。</param>
    /// <param name="code">只匹配该类别，空表示任何类别。</param>
    /// <param name="minimumArea">最小面积（像素），0 不限。</param>
    /// <param name="minimumLength">最小长度（像素），0 不限。</param>
    /// <param name="minimumWidth">最小宽度（像素），0 不限。</param>
    /// <param name="minimumContrast">最小对比度（灰度），0 不限。</param>
    /// <param name="minimumScore">最小异常分数，0 不限。</param>
    /// <param name="allowedCount">该等级允许的缺陷个数；超过即不合格。0 表示出现一个就不合格。</param>
    /// <param name="allowedTotalArea">该等级允许的总面积（像素）；超过即不合格。负数不限。</param>
    public VisionDefectGrade(string name, string? code = null, double minimumArea = 0, double minimumLength = 0, double minimumWidth = 0,
        double minimumContrast = 0, double minimumScore = 0, int allowedCount = 0, double allowedTotalArea = -1)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("等级名不能为空。", nameof(name));
        foreach (var (value, label) in new[] { (minimumArea, "最小面积"), (minimumLength, "最小长度"), (minimumWidth, "最小宽度"), (minimumContrast, "最小对比度"), (minimumScore, "最小分数") })
            if (double.IsNaN(value) || double.IsInfinity(value) || value < 0) throw new ArgumentException($"等级“{name}”的{label}必须是非负有限数。");
        if (allowedCount < 0) throw new ArgumentException($"等级“{name}”的允许个数不能为负。");
        if (double.IsNaN(allowedTotalArea) || double.IsPositiveInfinity(allowedTotalArea)) throw new ArgumentException($"等级“{name}”的允许总面积无效。");
        Name = name.Trim(); Code = string.IsNullOrWhiteSpace(code) ? "" : code!.Trim();
        MinimumArea = minimumArea; MinimumLength = minimumLength; MinimumWidth = minimumWidth; MinimumContrast = minimumContrast; MinimumScore = minimumScore;
        AllowedCount = allowedCount; AllowedTotalArea = allowedTotalArea;
    }

    /// <summary>等级名。</summary>
    public string Name { get; }
    /// <summary>限定类别，空为任何类别。</summary>
    public string Code { get; }
    /// <summary>最小面积。</summary>
    public double MinimumArea { get; }
    /// <summary>最小长度。</summary>
    public double MinimumLength { get; }
    /// <summary>最小宽度。</summary>
    public double MinimumWidth { get; }
    /// <summary>最小对比度。</summary>
    public double MinimumContrast { get; }
    /// <summary>最小异常分数。</summary>
    public double MinimumScore { get; }
    /// <summary>允许个数。</summary>
    public int AllowedCount { get; }
    /// <summary>允许总面积，负数不限。</summary>
    public double AllowedTotalArea { get; }

    /// <summary>缺陷是否满足本等级的全部条件；条件要求的量未测量时抛出异常（配置与来源不匹配，不能静默当成不满足）。</summary>
    internal bool Matches(VisionDefect d)
    {
        if (Code.Length > 0 && !string.Equals(Code, d.Code, StringComparison.Ordinal)) return false;
        return d.AreaPixels >= MinimumArea && d.Length >= MinimumLength && d.Width >= MinimumWidth
            && AtLeast(d.Contrast, MinimumContrast, "对比度", d) && AtLeast(d.Score, MinimumScore, "异常分数", d);
    }

    private bool AtLeast(double value, double minimum, string label, VisionDefect d)
    {
        if (minimum <= 0) return true;
        if (double.IsNaN(value)) throw new InvalidOperationException($"等级“{Name}”要求{label}，但缺陷来源没有测量{label}（类别 {d.Code}）。请开启测量或去掉该条件。");
        return value >= minimum;
    }
}

/// <summary>判定结论。</summary>
public enum EVisionDefectVerdict
{
    /// <summary>合格：检测完成且没有等级超限。</summary>
    [Description("合格")] Ok,
    /// <summary>不合格：至少一个等级超限。</summary>
    [Description("不合格")] Ng,
    /// <summary>无法判定：来源检测未完成，不能当作合格。</summary>
    [Description("无法判定")] Incomplete
}

/// <summary>一个等级的统计和是否超限。</summary>
public sealed class VisionDefectGradeSummary
{
    internal VisionDefectGradeSummary(VisionDefectGrade grade, int count, long area)
    {
        Name = grade.Name; Count = count; TotalArea = area; AllowedCount = grade.AllowedCount; AllowedTotalArea = grade.AllowedTotalArea;
        Exceeded = count > grade.AllowedCount || grade.AllowedTotalArea >= 0 && area > grade.AllowedTotalArea;
    }
    /// <summary>等级名。</summary>
    public string Name { get; }
    /// <summary>归入该等级的缺陷个数。</summary>
    public int Count { get; }
    /// <summary>归入该等级的缺陷总面积。</summary>
    public long TotalArea { get; }
    /// <summary>允许个数。</summary>
    public int AllowedCount { get; }
    /// <summary>允许总面积，负数不限。</summary>
    public double AllowedTotalArea { get; }
    /// <summary>是否超限（导致不合格）。</summary>
    public bool Exceeded { get; }
}

/// <summary>分级判定结果：结论、各等级统计、带等级的缺陷和不合格原因。</summary>
public sealed class VisionDefectJudgement : IVisionDisplayFact
{
    internal VisionDefectJudgement(VisionDefectSet source, EVisionDefectVerdict verdict, IReadOnlyList<VisionDefectGradeSummary> grades,
        IReadOnlyList<VisionDefect> defects, IReadOnlyList<string> reasons)
    {
        FrameId = source.FrameId; Verdict = verdict; Grades = grades; Defects = defects; Reasons = reasons;
    }

    /// <summary>是否合格；无法判定时为否。</summary>
    public bool Passed => Verdict == EVisionDefectVerdict.Ok;
    /// <summary>结论。</summary>
    public EVisionDefectVerdict Verdict { get; }
    /// <summary>归入任一等级的缺陷个数（可忽略的不计）。</summary>
    public int Count => Defects.Count(d => d.Grade.Length > 0);
    /// <summary>不合格或无法判定的原因；合格时为空。</summary>
    public string Reason => string.Join("；", Reasons);
    /// <summary>原因列表。</summary>
    public IReadOnlyList<string> Reasons { get; }
    /// <summary>各等级统计，与规则顺序一致。</summary>
    public IReadOnlyList<VisionDefectGradeSummary> Grades { get; }
    /// <summary>全部缺陷（带等级，可忽略的等级为空）。</summary>
    public IReadOnlyList<VisionDefect> Defects { get; }
    /// <summary>图像身份。</summary>
    [Browsable(false)] public string FrameId { get; }
    /// <inheritdoc/>
    public string Summary => Verdict switch
    {
        EVisionDefectVerdict.Ok => Defects.Count == 0 ? "合格 · 未发现缺陷" : string.Format(CultureInfo.InvariantCulture, "合格 · {0} 个缺陷均在允许范围内", Defects.Count),
        EVisionDefectVerdict.Ng => "不合格 · " + Reason,
        _ => "无法判定 · " + Reason
    };
    /// <inheritdoc/>
    [Browsable(false)]
    public IReadOnlyList<VisionDisplayItem> DisplayItems
    {
        get
        {
            var exceeded = new HashSet<string>(Grades.Where(g => g.Exceeded).Select(g => g.Name), StringComparer.Ordinal);
            return Array.AsReadOnly(Defects.Select((d, i) =>
            {
                var tone = d.Grade.Length == 0 ? EVisionDisplayTone.Ok : exceeded.Contains(d.Grade) ? EVisionDisplayTone.Ng : EVisionDisplayTone.Warning;
                return new VisionDisplayItem(d.Geometry, EVisionDisplayRole.Rejected, d.Grade.Length == 0 ? $"#{i}" : $"#{i} {d.Grade}", VisionDefectText.Describe(d)).WithTone(tone);
            }).ToArray());
        }
    }
}

/// <summary>
/// 缺陷分级判定：与引擎无关的纯规则（不是能力契约，没有 OpenCV/HALCON 两种实现）。
/// 每个缺陷归入第一个满足条件的等级，不满足任何等级的可忽略；任一等级个数或总面积超限即不合格；来源未完成为无法判定。
/// </summary>
public static class VisionDefectJudge
{
    /// <summary>判定。</summary>
    /// <param name="defects">缺陷集合。</param><param name="grades">等级，严重的在前；至少一个。</param>
    public static VisionDefectJudgement Judge(VisionDefectSet defects, IReadOnlyList<VisionDefectGrade> grades)
    {
        if (defects == null) throw new ArgumentNullException(nameof(defects));
        if (grades == null || grades.Count == 0 || grades.Any(g => g == null)) throw new ArgumentException("至少需要一个缺陷等级。", nameof(grades));
        var duplicate = grades.GroupBy(g => g.Name, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        if (duplicate != null) throw new ArgumentException($"等级名“{duplicate.Key}”重复。", nameof(grades));
        var graded = new VisionDefect[defects.Count];
        var counts = new int[grades.Count]; var areas = new long[grades.Count];
        for (int i = 0; i < graded.Length; i++)
        {
            var d = defects.Defects[i]; int g = -1;
            for (int k = 0; k < grades.Count && g < 0; k++) if (grades[k].Matches(d)) g = k;
            if (g >= 0) { counts[g]++; areas[g] += d.AreaPixels; }
            graded[i] = d.WithGrade(g >= 0 ? grades[g].Name : "");
        }
        var summaries = grades.Select((g, k) => new VisionDefectGradeSummary(g, counts[k], areas[k])).ToArray();
        var reasons = new List<string>();
        EVisionDefectVerdict verdict;
        if (defects.Status != EAlgorithmStatus.Completed) { verdict = EVisionDefectVerdict.Incomplete; reasons.Add("检测未完成：" + defects.Reason); }
        else
        {
            foreach (var s in summaries.Where(s => s.Exceeded))
                reasons.Add(s.Count > s.AllowedCount
                    ? string.Format(CultureInfo.InvariantCulture, "{0} {1} 个（允许 {2}）", s.Name, s.Count, s.AllowedCount)
                    : string.Format(CultureInfo.InvariantCulture, "{0} 总面积 {1}（允许 {2}）", s.Name, s.TotalArea, s.AllowedTotalArea));
            verdict = reasons.Count == 0 ? EVisionDefectVerdict.Ok : EVisionDefectVerdict.Ng;
        }
        return new VisionDefectJudgement(defects, verdict, Array.AsReadOnly(summaries), Array.AsReadOnly(graded), reasons.AsReadOnly());
    }
}
