using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>一项码质量参数：实测值与等级（0..4 对应 F..A；多条扫描线时为平均等级）。</summary>
public sealed class BarcodeGradeParameter
{
    /// <summary>创建参数。</summary>
    /// <param name="id">中立参数 Id，见 <see cref="LinearBarcodeGrading"/> 的常量。</param>
    /// <param name="value">实测值；该项只有等级时为空。</param><param name="grade">等级 0..4。</param>
    public BarcodeGradeParameter(string id, double? value, double grade)
    {
        if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("参数 Id 不能为空。", nameof(id));
        if (double.IsNaN(grade) || grade < 0 || grade > 4) throw new ArgumentOutOfRangeException(nameof(grade));
        Id = id; Value = value; Grade = grade;
    }

    /// <summary>中立参数 Id。</summary>
    public string Id { get; }
    /// <summary>中文名称。</summary>
    public string Name => LinearBarcodeGrading.NameOf(Id);
    /// <summary>实测值（反射率类为 0..100%，比值类为 0..1）；只有等级时为空。</summary>
    public double? Value { get; }
    /// <summary>等级 0..4。</summary>
    public double Grade { get; }
    /// <summary>等级字母 A..F。</summary>
    public string Letter => LinearBarcodeGrading.Letter(Grade);

    /// <inheritdoc/>
    public override string ToString() => Value is { } v
        ? string.Format(CultureInfo.InvariantCulture, "{0} {1:0.###} ({2})", Name, v, Letter)
        : $"{Name} ({Letter})";
}

/// <summary>一维码等级结果：恰好读到一个码时 <see cref="Status"/> 为完成；等级不等于产品判定，判定阈值由调用方给出。</summary>
public sealed class LinearBarcodeGradeResult : IVisionDisplayFact
{
    /// <summary>创建已分级的结果。</summary>
    /// <param name="symbol">被分级的码。</param><param name="overallGrade">总等级 0..4。</param>
    /// <param name="parameters">各参数。</param><param name="scanCount">参与分级的扫描线数。</param>
    public LinearBarcodeGradeResult(BarcodeObservation symbol, double overallGrade, IEnumerable<BarcodeGradeParameter> parameters, int scanCount)
    {
        Symbol = symbol ?? throw new ArgumentNullException(nameof(symbol));
        if (double.IsNaN(overallGrade) || overallGrade < 0 || overallGrade > 4) throw new ArgumentOutOfRangeException(nameof(overallGrade));
        OverallGrade = overallGrade;
        Parameters = (parameters ?? throw new ArgumentNullException(nameof(parameters))).ToArray();
        ScanCount = scanCount;
        ReasonCode = "";
    }

    /// <summary>没有可分级的码（读不到或不止一个）。</summary>
    /// <param name="reasonCode">"not_decoded" 或 "ambiguous"。</param>
    public LinearBarcodeGradeResult(string reasonCode)
    {
        ReasonCode = string.IsNullOrEmpty(reasonCode) ? throw new ArgumentException("须给出原因。", nameof(reasonCode)) : reasonCode;
        Parameters = Array.Empty<BarcodeGradeParameter>();
    }

    /// <summary>恰好一个码时完成，否则证据不足。</summary>
    public EAlgorithmStatus Status => Symbol == null ? EAlgorithmStatus.InsufficientEvidence : EAlgorithmStatus.Completed;
    /// <summary>未完成的原因。</summary>
    public string ReasonCode { get; }
    /// <summary>被分级的码；未完成时为空。</summary>
    public BarcodeObservation? Symbol { get; }
    /// <summary>总等级 0..4（ISO 15416：各扫描线等级的平均值）。</summary>
    public double OverallGrade { get; }
    /// <summary>总等级字母。未完成时为 F。</summary>
    public string OverallLetter => LinearBarcodeGrading.Letter(OverallGrade);
    /// <summary>各参数。</summary>
    public IReadOnlyList<BarcodeGradeParameter> Parameters { get; }
    /// <summary>扫描线数；引擎内部分级（不公开扫描线）时为 0。</summary>
    public int ScanCount { get; }

    /// <summary>按 Id 取参数。</summary>
    public BarcodeGradeParameter? Parameter(string id) => Parameters.FirstOrDefault(p => p.Id == id);

    /// <inheritdoc/>
    public string Summary => Symbol == null
        ? (ReasonCode == "ambiguous" ? "范围内不止一个码，无法分级。" : "未读到一维码，无法分级。")
        : string.Format(CultureInfo.InvariantCulture, "{0} {1}：等级 {2}（{3:0.0}）", Symbol.Format, Symbol.Text, OverallLetter, OverallGrade);

    /// <inheritdoc/>
    public IReadOnlyList<VisionDisplayItem> DisplayItems => Symbol == null || Symbol.LocatorPoints.Count < 3
        ? Array.Empty<VisionDisplayItem>()
        : new[] { new VisionDisplayItem(new ContourGeometry(Symbol.LocatorPoints, closed: true), EVisionDisplayRole.Result, OverallLetter) };
}

/// <summary>
/// 一维码等级（ISO/IEC 15416 扫描反射率曲线法），框选一个码并按等级输出。
/// 等级以图像灰度代替经过标定的反射率（灰度/255 = 反射率），因此是相对等级：
/// 光源、曝光、镜头不同的系统之间不可直接比较，需要绝对等级时须用标准反射率卡校准成像。
/// </summary>
[VisionCapability("code.grade-linear", VisionDomains.Inspection, "一维码等级")]
public interface ILinearBarcodeGrader
{
    /// <summary>在搜索范围（∩可选掩码）中找到一个一维码并分级。读不到或不止一个码时不分级。</summary>
    /// <param name="frame">借用的原图，调用期间保持有效。</param><param name="bounds">原图搜索范围。</param>
    /// <param name="mask">可选精确掩码，掩码外像素不参与。</param><param name="token">取消标记。</param>
    LinearBarcodeGradeResult Grade(IImageSource frame, PixelBounds bounds, RegionGeometry? mask = null, CancellationToken token = default);
}

/// <summary>ISO/IEC 15416 的参数、等级阈值与单条扫描线分级规则（引擎无关）。</summary>
public static class LinearBarcodeGrading
{
    /// <summary>译码。</summary>
    public const string Decode = "decode";
    /// <summary>符号反差 SC = Rmax − Rmin。</summary>
    public const string SymbolContrast = "symbol_contrast";
    /// <summary>最小反射率 Rmin（须 ≤ 0.5 Rmax）。</summary>
    public const string MinimumReflectance = "minimum_reflectance";
    /// <summary>最小边缘反差 ECmin（须 ≥ 15%）。</summary>
    public const string MinimumEdgeContrast = "minimum_edge_contrast";
    /// <summary>调制比 MOD = ECmin / SC。</summary>
    public const string Modulation = "modulation";
    /// <summary>缺陷度 = ERNmax / SC。</summary>
    public const string Defects = "defects";
    /// <summary>可译码度 V。</summary>
    public const string Decodability = "decodability";
    /// <summary>附加要求（静区等码制规定）。</summary>
    public const string AdditionalRequirements = "additional_requirements";

    /// <summary>参数的固定输出顺序。</summary>
    public static IReadOnlyList<string> ParameterIds { get; } = new[] { Decode, SymbolContrast, MinimumReflectance, MinimumEdgeContrast, Modulation, Defects, Decodability, AdditionalRequirements };

    /// <summary>参数中文名称。</summary>
    public static string NameOf(string id) => id switch
    {
        Decode => "译码",
        SymbolContrast => "符号反差",
        MinimumReflectance => "最小反射率",
        MinimumEdgeContrast => "最小边缘反差",
        Modulation => "调制比",
        Defects => "缺陷度",
        Decodability => "可译码度",
        AdditionalRequirements => "附加要求",
        _ => MatrixCodeGrading.NameOf(id),
    };

    /// <summary>等级字母：≥3.5 A，≥2.5 B，≥1.5 C，≥0.5 D，否则 F（ISO 15416 的平均等级换算）。</summary>
    public static string Letter(double grade) => grade >= 3.5 ? "A" : grade >= 2.5 ? "B" : grade >= 1.5 ? "C" : grade >= .5 ? "D" : "F";

    /// <summary>符号反差等级：A ≥70%，B ≥55%，C ≥40%，D ≥20%。</summary>
    public static int GradeSymbolContrast(double percent) => percent >= 70 ? 4 : percent >= 55 ? 3 : percent >= 40 ? 2 : percent >= 20 ? 1 : 0;
    /// <summary>调制比等级：A ≥0.70，B ≥0.60，C ≥0.50，D ≥0.40。</summary>
    public static int GradeModulation(double ratio) => ratio >= .70 ? 4 : ratio >= .60 ? 3 : ratio >= .50 ? 2 : ratio >= .40 ? 1 : 0;
    /// <summary>缺陷度等级：A ≤0.15，B ≤0.20，C ≤0.25，D ≤0.30。</summary>
    public static int GradeDefects(double ratio) => ratio <= .15 ? 4 : ratio <= .20 ? 3 : ratio <= .25 ? 2 : ratio <= .30 ? 1 : 0;
    /// <summary>可译码度等级：A ≥0.62，B ≥0.50，C ≥0.37，D ≥0.25。</summary>
    public static int GradeDecodability(double v) => v >= .62 ? 4 : v >= .50 ? 3 : v >= .37 ? 2 : v >= .25 ? 1 : 0;

    /// <summary>码制规定的静区模块数（ISO 15417/16388/16390 为 10X，EAN/UPC 取较小一侧 7X）。</summary>
    public static double RequiredQuietZone(string format) =>
        format == LinearBarcodeDecoder.Ean13 || format == LinearBarcodeDecoder.Ean8 || format == LinearBarcodeDecoder.UpcA ? 7 : 10;

    /// <summary>
    /// 单条扫描线分级。剖面为反射率（0..100%），须包含整个码及两侧静区；<paramref name="text"/> 与 <paramref name="format"/> 是期望的码，
    /// 本扫描线须用参考译码规则（<see cref="LinearBarcodeDecoder"/>）读出同样内容才算译码合格。
    /// </summary>
    /// <returns>按 <see cref="ParameterIds"/> 顺序的等级与实测值，以及扫描线等级（各参数最低等级）。</returns>
    public static ScanGrade GradeScan(IReadOnlyList<float> profile, string text, string format)
    {
        if (profile == null) throw new ArgumentNullException(nameof(profile));
        float rmax = profile.Max(), rmin = profile.Min();
        double sc = rmax - rmin;
        var values = new double?[ParameterIds.Count];
        var grades = new int[ParameterIds.Count];
        values[1] = sc; grades[1] = GradeSymbolContrast(sc);
        values[2] = rmin; grades[2] = rmin <= .5 * rmax ? 4 : 0;
        var decode = sc < LinearBarcodeDecoder.MinimumContrast * 100 / 255.0 ? null
            : LinearBarcodeDecoder.Decode(profile).FirstOrDefault(d => d.Text == text && d.Format == format);
        if (decode == null)
        {
            // 未译出：译码 F，依赖元素边界的参数无从计算，按 F 计。
            grades[0] = 0;
            return new ScanGrade(values, grades);
        }
        grades[0] = 4;
        var edges = LinearBarcodeDecoder.Edges(profile, (rmax + rmin) / 2.0, sc * .05, out _);
        // 码元素 + 两侧静区（静区最多取 10X 参与缺陷度）。
        int first = decode.FirstElement, last = first + decode.ElementCount - 1;
        double x = decode.ModuleWidth;
        double ecmin = double.MaxValue, ern = 0;
        for (int e = first - 1; e <= last + 1; e++)
        {
            int a = (int)Math.Ceiling(edges[e] - .5), b = (int)Math.Floor(edges[e + 1] - .5);
            if (e == first - 1) a = Math.Max(a, (int)Math.Ceiling(edges[first] - .5 - 10 * x));
            if (e == last + 1) b = Math.Min(b, (int)Math.Floor(edges[e] - .5 + 10 * x));
            bool dark = ((e - first) & 1) == 0;
            ern = Math.Max(ern, ElementNonuniformity(profile, a, b, dark));
            if (e < last + 1)
            {
                // 相邻元素：亮元素最高反射率 − 暗元素最低反射率。
                double ec = dark ? Extreme(profile, edges, e + 1, true) - Extreme(profile, edges, e, false)
                                 : Extreme(profile, edges, e, true) - Extreme(profile, edges, e + 1, false);
                ecmin = Math.Min(ecmin, ec);
            }
        }
        values[3] = ecmin; grades[3] = ecmin >= 15 ? 4 : 0;
        double mod = sc > 0 ? ecmin / sc : 0;
        values[4] = mod; grades[4] = GradeModulation(mod);
        double defects = sc > 0 ? ern / sc : 1;
        values[5] = defects; grades[5] = GradeDefects(defects);
        double v = DecodabilityOf(edges, first, last, format);
        values[6] = v; grades[6] = GradeDecodability(v);
        double quiet = Math.Min(edges[first] - edges[first - 1], edges[last + 2] - edges[last + 1]) / x;
        values[7] = quiet; grades[7] = quiet >= RequiredQuietZone(format) - .5 ? 4 : 0;
        return new ScanGrade(values, grades);
    }

    /// <summary>一个元素采样区间内的最高（亮）或最低（暗）反射率。</summary>
    private static double Extreme(IReadOnlyList<float> p, double[] edges, int element, bool light)
    {
        int a = Math.Max(0, (int)Math.Floor(edges[element] - .5)), b = Math.Min(p.Count - 1, (int)Math.Ceiling(edges[element + 1] - .5));
        double r = light ? double.MinValue : double.MaxValue;
        for (int i = a; i <= b; i++) r = light ? Math.Max(r, p[i]) : Math.Min(r, p[i]);
        return r;
    }

    /// <summary>元素内反射率不均匀度 ERN：暗元素内凸起（或亮元素内凹陷）相对两侧较低（较高）峰的高度，取最大。</summary>
    private static double ElementNonuniformity(IReadOnlyList<float> p, int a, int b, bool dark)
    {
        if (b - a < 2) return 0;
        double worst = 0;
        for (int m = a + 1; m < b; m++)
        {
            double v = p[m];
            bool extremum = dark ? v >= p[m - 1] && v > p[m + 1] : v <= p[m - 1] && v < p[m + 1];
            if (!extremum) continue;
            double left = v, right = v;
            for (int i = a; i < m; i++) left = dark ? Math.Min(left, p[i]) : Math.Max(left, p[i]);
            for (int i = m + 1; i <= b; i++) right = dark ? Math.Min(right, p[i]) : Math.Max(right, p[i]);
            double depth = dark ? v - Math.Max(left, right) : Math.Min(left, right) - v;
            worst = Math.Max(worst, depth);
        }
        return worst;
    }

    /// <summary>
    /// 可译码度：判读余量占理想余量的比例，取全码最小。
    /// 多宽度码（Code 128、EAN/UPC）用边到相似边 e 值：归一化到字符模块数后与最近判读阈值（半整数）的距离 / 0.5；
    /// 两宽度码（Code 39、ITF）用宽窄阈值 RT=(窄均值+宽均值)/2：min((RT−最宽窄元素)/(RT−窄均值), (最窄宽元素−RT)/(宽均值−RT))。
    /// </summary>
    private static double DecodabilityOf(double[] edges, int first, int last, string format)
    {
        int n = last - first + 1;
        var w = new double[n];
        for (int i = 0; i < n; i++) w[i] = edges[first + i + 1] - edges[first + i];
        double v = 1;
        void MultiWidth(int start, int elements, int modules)
        {
            double p = 0;
            for (int j = 0; j < elements; j++) p += w[start + j];
            for (int j = 0; j + 1 < elements; j++)
            {
                double e = (w[start + j] + w[start + j + 1]) * modules / p;
                v = Math.Min(v, Math.Max(0, (.5 - Math.Abs(e - Math.Round(e))) / .5));
            }
        }
        void TwoWidth(IReadOnlyList<double> elements, int wide)
        {
            var sorted = elements.OrderBy(e => e).ToArray();
            var narrow = sorted.Take(sorted.Length - wide).ToArray();
            var wides = sorted.Skip(sorted.Length - wide).ToArray();
            double nm = narrow.Average(), wm = wides.Average(), rt = (nm + wm) / 2;
            double a = rt - nm > 0 ? (rt - narrow.Max()) / (rt - nm) : 0, b = wm - rt > 0 ? (wides.Min() - rt) / (wm - rt) : 0;
            v = Math.Min(v, Math.Max(0, Math.Min(a, b)));
        }
        switch (format)
        {
            case LinearBarcodeDecoder.Code128:
                for (int k = 0; k + 6 < n; k += 6) MultiWidth(k, 6, 11);
                break;
            case LinearBarcodeDecoder.Ean13:
            case LinearBarcodeDecoder.UpcA:
            case LinearBarcodeDecoder.Ean8:
            {
                int side = format == LinearBarcodeDecoder.Ean8 ? 4 : 6;
                for (int d = 0; d < side; d++) { MultiWidth(3 + 4 * d, 4, 7); MultiWidth(3 + 4 * side + 5 + 4 * d, 4, 7); }
                break;
            }
            case LinearBarcodeDecoder.Code93:
                for (int k = 0; k + 6 < n; k += 6) MultiWidth(k, 6, 9);
                break;
            case LinearBarcodeDecoder.Code39:
                for (int k = 0; k + 9 <= n; k += 10) TwoWidth(new ArraySegment<double>(w, k, 9), 3);
                break;
            case LinearBarcodeDecoder.Itf:
                for (int k = 4; k + 10 <= n - 3; k += 10)
                {
                    TwoWidth(Enumerable.Range(0, 5).Select(j => w[k + 2 * j]).ToArray(), 2);
                    TwoWidth(Enumerable.Range(0, 5).Select(j => w[k + 1 + 2 * j]).ToArray(), 2);
                }
                break;
        }
        return v;
    }

    /// <summary>
    /// 汇总多条扫描线（ISO 15416：总等级 = 各扫描线等级的平均值；参数报告平均值与平均等级）。
    /// </summary>
    public static (double Overall, IReadOnlyList<BarcodeGradeParameter> Parameters) Combine(IReadOnlyList<ScanGrade> scans)
    {
        if (scans == null || scans.Count == 0) throw new ArgumentException("至少一条扫描线。", nameof(scans));
        var parameters = new List<BarcodeGradeParameter>();
        for (int i = 0; i < ParameterIds.Count; i++)
        {
            var measured = scans.Where(s => s.Values[i].HasValue).Select(s => s.Values[i]!.Value).ToArray();
            parameters.Add(new BarcodeGradeParameter(ParameterIds[i], measured.Length == 0 ? null : measured.Average(), scans.Average(s => s.Grades[i])));
        }
        return (scans.Average(s => s.Grade), parameters);
    }
}

/// <summary>单条扫描线的分级。</summary>
public sealed class ScanGrade
{
    internal ScanGrade(double?[] values, int[] grades) { Values = values; Grades = grades; Grade = grades.Min(); }

    /// <summary>按 <see cref="LinearBarcodeGrading.ParameterIds"/> 顺序的实测值。</summary>
    public IReadOnlyList<double?> Values { get; }
    /// <summary>按 <see cref="LinearBarcodeGrading.ParameterIds"/> 顺序的等级 0..4。</summary>
    public IReadOnlyList<int> Grades { get; }
    /// <summary>扫描线等级：各参数最低等级。</summary>
    public int Grade { get; }
}
