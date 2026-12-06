using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using DP.Vision.Algorithms;
#if HALCON_SDK
using HalconDotNet;
#endif

namespace DP.Vision.Halcon;

/// <summary>
/// HALCON 一维码等级（<c>halcon.barcode-grade</c>）：<c>find_bar_code</c>（码制自动识别，<c>persistence</c>=1 保留分级所需的扫描数据）
/// 后取 <c>get_bar_code_result</c> 的 <c>quality_isoiec15416</c>（等级）、<c>_labels</c>（参数名）和 <c>_values</c>（实测值）。
/// 设计要点（与 OpenCV 实现的差异）：扫描线由 HALCON 内部决定，<see cref="LinearBarcodeGradeResult.ScanCount"/> 为 0；
/// 参数按 HALCON 给出的标签映射到中立 Id，未知标签忽略；HALCON 实测值若为 0..1 的小数，反射率类参数换算为百分比，与中立定义一致。
/// 两个实现都以灰度代替反射率，属相对等级。
/// </summary>
public sealed class HalconLinearBarcodeGrader : ILinearBarcodeGrader
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "halcon.barcode-grade";

    /// <summary>HALCON 参数标签到中立 Id。</summary>
    internal static string? NeutralParameter(string label) => label.Trim().ToLowerInvariant() switch
    {
        "decode" => LinearBarcodeGrading.Decode,
        "symbol contrast" => LinearBarcodeGrading.SymbolContrast,
        "minimal reflectance" => LinearBarcodeGrading.MinimumReflectance,
        "minimal edge contrast" => LinearBarcodeGrading.MinimumEdgeContrast,
        "modulation" => LinearBarcodeGrading.Modulation,
        "defects" => LinearBarcodeGrading.Defects,
        "decodability" => LinearBarcodeGrading.Decodability,
        "additional requirements" => LinearBarcodeGrading.AdditionalRequirements,
        _ => null,
    };

    /// <summary>HALCON 实测值的顺序（不含总等级、译码、附加要求）。</summary>
    internal static readonly string[] ValueOrder =
    {
        LinearBarcodeGrading.SymbolContrast, LinearBarcodeGrading.MinimumReflectance, LinearBarcodeGrading.MinimumEdgeContrast,
        LinearBarcodeGrading.Modulation, LinearBarcodeGrading.Defects, LinearBarcodeGrading.Decodability,
    };

    /// <summary>把 HALCON 的标签、等级、实测值整理成中立参数；总等级标签为 "Overall Quality"。</summary>
    internal static (double Overall, List<BarcodeGradeParameter> Parameters) Map(IReadOnlyList<string> labels, IReadOnlyList<double> grades, IReadOnlyList<double> values)
    {
        var measured = new Dictionary<string, double>();
        bool fraction = values.Count >= 3 && values.Take(3).All(v => v <= 1.0);
        for (int i = 0; i < Math.Min(values.Count, ValueOrder.Length); i++)
        {
            bool reflectance = i < 3;
            measured[ValueOrder[i]] = reflectance && fraction ? values[i] * 100 : values[i];
        }
        double overall = 0;
        var parameters = new List<BarcodeGradeParameter>();
        for (int i = 0; i < Math.Min(labels.Count, grades.Count); i++)
        {
            double grade = Math.Max(0, Math.Min(4, grades[i]));
            if (labels[i].Trim().Equals("Overall Quality", StringComparison.OrdinalIgnoreCase)) { overall = grade; continue; }
            var id = NeutralParameter(labels[i]);
            if (id == null) continue;
            parameters.Add(new BarcodeGradeParameter(id, measured.TryGetValue(id, out var v) ? v : null, grade));
        }
        if (labels.Count == 0 || !labels.Any(l => l.Trim().Equals("Overall Quality", StringComparison.OrdinalIgnoreCase)))
            overall = parameters.Count == 0 ? 0 : parameters.Min(p => p.Grade);
        parameters.Sort((a, b) => IndexOf(a.Id).CompareTo(IndexOf(b.Id)));
        return (overall, parameters);
    }

    private static int IndexOf(string id)
    {
        for (int i = 0; i < LinearBarcodeGrading.ParameterIds.Count; i++) if (LinearBarcodeGrading.ParameterIds[i] == id) return i;
        return int.MaxValue;
    }

    /// <inheritdoc/>
    public LinearBarcodeGradeResult Grade(IImageSource frame, PixelBounds bounds, RegionGeometry? mask = null, CancellationToken token = default)
    {
        var runs = HalconBarcodeReader.Validate(frame, bounds, mask, token);
#if HALCON_SDK
        HalconMemoryPolicy.Apply();
        var gray = HalconBarcodeReader.GrayBytes(frame, bounds, token);
        using var full = HalconTemplateNative.Image(gray, bounds.Width, bounds.Height);
        using var reduced = runs == null ? null : HalconBarcodeReader.Reduce(full, runs);
        var image = reduced ?? full;
        using var model = new HBarCode(new HTuple(), new HTuple());
        model.SetBarCodeParam("persistence", 1);
        token.ThrowIfCancellationRequested();
        using var symbols = model.FindBarCode(image, new HTuple("auto"), out HTuple texts);
        token.ThrowIfCancellationRequested();
        if (texts.Length == 0) return new LinearBarcodeGradeResult("not_decoded");
        if (texts.Length > 1) return new LinearBarcodeGradeResult("ambiguous");
        var type = model.GetBarCodeResult(new HTuple(0), "decoded_types");
        var labels = model.GetBarCodeResult(new HTuple(0), "quality_isoiec15416_labels");
        var grades = model.GetBarCodeResult(new HTuple(0), "quality_isoiec15416");
        var values = model.GetBarCodeResult(new HTuple(0), "quality_isoiec15416_values");
        var (overall, parameters) = Map(
            Enumerable.Range(0, labels.Length).Select(i => labels[i].S).ToArray(),
            Enumerable.Range(0, grades.Length).Select(i => grades[i].D).ToArray(),
            Enumerable.Range(0, values.Length).Select(i => values[i].D).ToArray());
        using var symbol = symbols.SelectObj(1);
        var observation = new BarcodeObservation(texts[0].S, HalconBarcodeReader.NeutralFormat(type[0].S), bounds, null, "", HalconBarcodeReader.Corners(symbol, bounds));
        return new LinearBarcodeGradeResult(observation, overall, parameters, 0);
#else
        throw new PlatformNotSupportedException("HALCON一维码等级未装配SDK。请以HalconDotNetPath构建引擎，并部署匹配版本的HALCON运行环境和许可。");
#endif
    }
}
