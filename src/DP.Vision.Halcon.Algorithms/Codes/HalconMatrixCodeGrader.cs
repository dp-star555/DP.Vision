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
/// HALCON 二维码等级（<c>halcon.matrix-grade</c>，ISO/IEC 15415）：依次用 QR Code 与 Data Matrix ECC 200 模型
/// （<c>persistence</c>=1，Data Matrix 允许任意形状/极性/镜像）读码，恰好一个码时取 <c>get_data_code_2d_results</c>
/// 的 <c>quality_isoiec15415</c>（等级）与 <c>quality_isoiec15415_labels</c>（参数名），按标签映射到中立 Id，未知标签忽略。
/// HALCON 不公开各参数的实测值，参数值为空。与 OpenCV 实现一样以灰度代替反射率，属相对等级。
/// </summary>
public sealed class HalconMatrixCodeGrader : IMatrixCodeGrader
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "halcon.matrix-grade";

    /// <summary>HALCON 参数标签到中立 Id。</summary>
    internal static string? NeutralParameter(string label) => label.Trim().ToLowerInvariant() switch
    {
        "decode" => MatrixCodeGrading.Decode,
        "contrast" or "symbol contrast" => MatrixCodeGrading.SymbolContrast,
        "modulation" => MatrixCodeGrading.Modulation,
        "reflectance margin" => MatrixCodeGrading.ReflectanceMargin,
        "fixed pattern damage" => MatrixCodeGrading.FixedPatternDamage,
        "axial nonuniformity" => MatrixCodeGrading.AxialNonuniformity,
        "grid nonuniformity" => MatrixCodeGrading.GridNonuniformity,
        "unused error correction" => MatrixCodeGrading.UnusedErrorCorrection,
        _ => null,
    };

    /// <summary>把 HALCON 的标签与等级整理成中立参数；总等级标签为 "Overall Quality"，没有时取各参数最低。</summary>
    internal static (double Overall, List<BarcodeGradeParameter> Parameters) Map(IReadOnlyList<string> labels, IReadOnlyList<double> grades)
    {
        double? overall = null;
        var parameters = new List<BarcodeGradeParameter>();
        for (int i = 0; i < Math.Min(labels.Count, grades.Count); i++)
        {
            double grade = Math.Max(0, Math.Min(4, grades[i]));
            if (labels[i].Trim().Equals("Overall Quality", StringComparison.OrdinalIgnoreCase)) { overall = grade; continue; }
            var id = NeutralParameter(labels[i]);
            if (id != null && parameters.All(p => p.Id != id)) parameters.Add(new BarcodeGradeParameter(id, null, grade));
        }
        parameters.Sort((a, b) => IndexOf(a.Id).CompareTo(IndexOf(b.Id)));
        return (overall ?? (parameters.Count == 0 ? 0 : parameters.Min(p => p.Grade)), parameters);
    }

    private static int IndexOf(string id)
    {
        for (int i = 0; i < MatrixCodeGrading.ParameterIds.Count; i++) if (MatrixCodeGrading.ParameterIds[i] == id) return i;
        return int.MaxValue;
    }

    /// <inheritdoc/>
    public MatrixCodeGradeResult Grade(IImageSource frame, PixelBounds bounds, RegionGeometry? mask = null, CancellationToken token = default)
    {
        var runs = HalconBarcodeReader.Validate(frame, bounds, mask, token);
#if HALCON_SDK
        HalconMemoryPolicy.Apply();
        var gray = HalconBarcodeReader.GrayBytes(frame, bounds, token);
        using var full = HalconTemplateNative.Image(gray, bounds.Width, bounds.Height);
        using var reduced = runs == null ? null : HalconBarcodeReader.Reduce(full, runs);
        var image = reduced ?? full;
        var found = new List<(BarcodeObservation Symbol, string[] Labels, double[] Grades)>();
        foreach (var type in new[] { "QR Code", "Data Matrix ECC 200" })
        {
            token.ThrowIfCancellationRequested();
            using var model = new HDataCode2D(type, new HTuple(), new HTuple());
            model.SetDataCode2dParam("persistence", 1);
            if (type == "Data Matrix ECC 200")
                model.SetDataCode2dParam(new HTuple("symbol_shape", "polarity", "mirrored"), new HTuple("any", "any", "any"));
            using var symbols = model.FindDataCode2d(image, new HTuple(), new HTuple(), out HTuple handles, out HTuple texts);
            for (int i = 0; i < texts.Length; i++)
            {
                using var contour = symbols.SelectObj(i + 1);
                contour.GetContourXld(out HTuple rows, out HTuple columns);
                int n = rows.Length > 1 && rows[0].D == rows[rows.Length - 1].D && columns[0].D == columns[columns.Length - 1].D ? rows.Length - 1 : rows.Length;
                var corners = Enumerable.Range(0, n).Select(k => new PointD(bounds.X + columns[k].D + .5, bounds.Y + rows[k].D + .5));
                var labels = model.GetDataCode2dResults(handles[i], "quality_isoiec15415_labels");
                var grades = model.GetDataCode2dResults(handles[i], "quality_isoiec15415");
                found.Add((new BarcodeObservation(texts[i].S, HalconBarcodeReader.NeutralFormat(type), bounds, null, "", corners),
                    Enumerable.Range(0, labels.Length).Select(k => labels[k].S).ToArray(),
                    Enumerable.Range(0, grades.Length).Select(k => grades[k].D).ToArray()));
            }
        }
        if (found.Count == 0) return new MatrixCodeGradeResult("not_decoded");
        if (found.Count > 1) return new MatrixCodeGradeResult("ambiguous");
        var (overall, parameters) = Map(found[0].Labels, found[0].Grades);
        return new MatrixCodeGradeResult(found[0].Symbol, overall, parameters);
#else
        throw new PlatformNotSupportedException("HALCON二维码等级未装配SDK。请以HalconDotNetPath构建引擎，并部署匹配版本的HALCON运行环境和许可。");
#endif
    }
}
