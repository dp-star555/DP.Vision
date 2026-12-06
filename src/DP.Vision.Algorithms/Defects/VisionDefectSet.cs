using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>
/// 一帧的缺陷集合与完成状态。缺陷为空不等于合格：只有 <see cref="Status"/> 为完成时，空集合才说明“没有发现缺陷”。
/// 各种检测来源都转换成它，再交给 <see cref="VisionDefectJudge"/> 按同一套规则分级判定。
/// </summary>
public sealed class VisionDefectSet : IVisionDisplayFact
{
    /// <summary>创建缺陷集合。</summary>
    /// <param name="frameId">图像身份。</param><param name="status">来源的完成状态。</param>
    /// <param name="defects">缺陷，须同帧。</param><param name="reason">未完成时的原因。</param>
    public VisionDefectSet(string frameId, EAlgorithmStatus status, IEnumerable<VisionDefect> defects, string reason = "")
    {
        if (string.IsNullOrWhiteSpace(frameId)) throw new ArgumentException("缺陷集合需要图像身份。", nameof(frameId));
        if (!Enum.IsDefined(typeof(EAlgorithmStatus), status)) throw new ArgumentOutOfRangeException(nameof(status));
        var copy = (defects ?? throw new ArgumentNullException(nameof(defects))).ToArray();
        if (copy.Any(d => d == null || d.FrameId != frameId)) throw new ArgumentException("缺陷为空或不属于该帧。", nameof(defects));
        if (status != EAlgorithmStatus.Completed && string.IsNullOrWhiteSpace(reason)) throw new ArgumentException("未完成的检测需要原因。", nameof(reason));
        FrameId = frameId; Status = status; Reason = reason ?? ""; Defects = Array.AsReadOnly(copy);
    }

    /// <summary>由连通域结果建立：每个连通域一个缺陷；给出原图时测量平均灰度和对比度。</summary>
    /// <param name="blobs">连通域结果。</param><param name="code">缺陷类别。</param>
    /// <param name="image">可选 Gray8 原图，用于灰度量；为空时灰度量为 NaN。</param>
    /// <param name="ring">背景环宽，像素。</param><param name="token">取消。</param>
    public static VisionDefectSet FromBlobs(BlobAnalysisResult blobs, string code, IImageSource? image = null, int ring = 3, CancellationToken token = default)
    {
        if (blobs == null) throw new ArgumentNullException(nameof(blobs));
        return FromRegions(blobs.FrameId, code, blobs.Blobs.Select(b => b.Region), image, ring, token);
    }

    /// <summary>由区域建立：每个非空区域一个缺陷。</summary>
    /// <param name="frameId">图像身份。</param><param name="code">缺陷类别。</param><param name="regions">原图区域。</param>
    /// <param name="image">可选 Gray8 原图。</param><param name="ring">背景环宽。</param><param name="token">取消。</param>
    public static VisionDefectSet FromRegions(string frameId, string code, IEnumerable<RegionGeometry> regions, IImageSource? image = null, int ring = 3, CancellationToken token = default)
    {
        if (regions == null) throw new ArgumentNullException(nameof(regions));
        var defects = new List<VisionDefect>();
        foreach (var region in regions)
        {
            token.ThrowIfCancellationRequested();
            if (region == null || region.AreaPixels == 0) continue;
            var (mean, contrast) = image == null ? (double.NaN, double.NaN) : VisionDefectGray.Measure(image, region, ring, token);
            defects.Add(VisionDefect.FromRegion(frameId, code, region, mean, contrast));
        }
        return new VisionDefectSet(frameId, EAlgorithmStatus.Completed, defects);
    }

    /// <summary>由印刷墨迹检查结果建立，类别沿用其异常码。</summary>
    /// <param name="frameId">图像身份。</param><param name="result">墨迹检查结果。</param>
    public static VisionDefectSet FromInk(string frameId, InkInspectionResult result)
    {
        if (result == null) throw new ArgumentNullException(nameof(result));
        return new VisionDefectSet(frameId, result.Status, result.Defects.Select(d => VisionDefect.FromBounds(frameId, d.Code, d.Bounds, d.Area)),
            result.Status == EAlgorithmStatus.Completed ? "" : string.IsNullOrWhiteSpace(result.Reason) ? result.ReasonCode : result.Reason);
    }

    /// <summary>由质量诊断（异常检测、码/文字质量）建立：只取缺陷角色且带范围的记录；阻断记录使集合未完成。</summary>
    /// <param name="frameId">图像身份。</param><param name="status">来源完成状态。</param>
    /// <param name="findings">诊断记录。</param><param name="score">异常分数（例如热力图最大值），没有为 NaN。</param>
    public static VisionDefectSet FromFindings(string frameId, EAlgorithmStatus status, IEnumerable<QualityFinding> findings, double score = double.NaN)
    {
        if (findings == null) throw new ArgumentNullException(nameof(findings));
        var list = findings.ToArray();
        var blocker = list.FirstOrDefault(f => f.Kind == EQualityFindingKind.Blocker);
        if (blocker != null && status == EAlgorithmStatus.Completed) status = EAlgorithmStatus.InsufficientEvidence;
        var defects = list.Where(f => f.Kind == EQualityFindingKind.Defect && f.Bounds is { Width: > 0, Height: > 0 })
            .Select(f => VisionDefect.FromBounds(frameId, f.Code, new RectD(f.Bounds!.Value.X, f.Bounds.Value.Y, f.Bounds.Value.Width, f.Bounds.Value.Height),
                Math.Max(1, f.AreaPixels ?? (long)f.Bounds.Value.Width * f.Bounds.Value.Height), score));
        string reason = status == EAlgorithmStatus.Completed ? "" : blocker?.Message ?? list.FirstOrDefault()?.Message ?? "来源检测未完成。";
        return new VisionDefectSet(frameId, status, defects, reason);
    }

    /// <summary>缺陷个数。</summary>
    public int Count => Defects.Count;
    /// <summary>缺陷总面积，原图像素。</summary>
    public long TotalArea => Defects.Sum(d => d.AreaPixels);
    /// <summary>最大单个缺陷面积；没有缺陷为 0。</summary>
    public long MaximumArea => Defects.Count == 0 ? 0 : Defects.Max(d => d.AreaPixels);
    /// <summary>全部缺陷。</summary>
    public IReadOnlyList<VisionDefect> Defects { get; }
    /// <summary>完成状态。</summary>
    public EAlgorithmStatus Status { get; }
    /// <summary>未完成原因；完成时为空。</summary>
    public string Reason { get; }
    /// <summary>图像身份。</summary>
    [Browsable(false)] public string FrameId { get; }
    /// <inheritdoc/>
    public string Summary => Status != EAlgorithmStatus.Completed ? $"检测未完成：{Reason}"
        : Count == 0 ? "未发现缺陷" : string.Format(CultureInfo.InvariantCulture, "缺陷 {0} 个 · 总面积 {1} · 最大 {2}", Count, TotalArea, MaximumArea);
    /// <inheritdoc/>
    [Browsable(false)]
    public IReadOnlyList<VisionDisplayItem> DisplayItems => Array.AsReadOnly(Defects.Select((d, i) =>
        new VisionDisplayItem(d.Geometry, EVisionDisplayRole.Rejected, $"#{i} {d.Code}", VisionDefectText.Describe(d))).ToArray());
}

internal static class VisionDefectText
{
    internal static string Describe(VisionDefect d)
    {
        var parts = new List<string> { d.Code };
        if (d.Grade.Length > 0) parts.Add("等级 " + d.Grade);
        parts.Add(string.Format(CultureInfo.InvariantCulture, "面积 {0}", d.AreaPixels));
        parts.Add(string.Format(CultureInfo.InvariantCulture, "长 {0:F1} 宽 {1:F1}", d.Length, d.Width));
        if (!double.IsNaN(d.Contrast)) parts.Add(string.Format(CultureInfo.InvariantCulture, "对比度 {0:F1}", d.Contrast));
        if (!double.IsNaN(d.Score)) parts.Add(string.Format(CultureInfo.InvariantCulture, "分数 {0:F3}", d.Score));
        parts.Add(string.Format(CultureInfo.InvariantCulture, "中心 ({0:F1}, {1:F1})", d.CenterX, d.CenterY));
        return string.Join(" · ", parts);
    }
}
