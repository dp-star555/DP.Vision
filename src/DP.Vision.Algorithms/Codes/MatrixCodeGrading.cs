using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>二维矩阵码等级结果：恰好读到一个带模块网格的码时完成；等级不等于产品判定，阈值由调用方给出。</summary>
public sealed class MatrixCodeGradeResult : IVisionDisplayFact
{
    /// <summary>创建已分级的结果。</summary>
    public MatrixCodeGradeResult(BarcodeObservation symbol, double overallGrade, IEnumerable<BarcodeGradeParameter> parameters)
    {
        Symbol = symbol ?? throw new ArgumentNullException(nameof(symbol));
        if (double.IsNaN(overallGrade) || overallGrade < 0 || overallGrade > 4) throw new ArgumentOutOfRangeException(nameof(overallGrade));
        OverallGrade = overallGrade;
        Parameters = (parameters ?? throw new ArgumentNullException(nameof(parameters))).ToArray();
        ReasonCode = "";
    }

    /// <summary>没有可分级的码。</summary>
    /// <param name="reasonCode">"not_decoded"、"ambiguous" 或 "no_module_grid"（读出但没有模块网格，如镜像 QR）。</param>
    public MatrixCodeGradeResult(string reasonCode)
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
    /// <summary>总等级 0..4（各参数最低等级）。</summary>
    public double OverallGrade { get; }
    /// <summary>总等级字母。未完成时为 F。</summary>
    public string OverallLetter => LinearBarcodeGrading.Letter(OverallGrade);
    /// <summary>各参数。</summary>
    public IReadOnlyList<BarcodeGradeParameter> Parameters { get; }

    /// <summary>按 Id 取参数。</summary>
    public BarcodeGradeParameter? Parameter(string id) => Parameters.FirstOrDefault(p => p.Id == id);

    /// <inheritdoc/>
    public string Summary => Symbol == null
        ? ReasonCode switch
        {
            "ambiguous" => "范围内不止一个码，无法分级。",
            "no_module_grid" => "读出了码但没有模块网格（如镜像 QR），无法分级。",
            _ => "未读到二维码，无法分级。",
        }
        : string.Format(CultureInfo.InvariantCulture, "{0} {1}：等级 {2}（{3:0.0}）", Symbol.Format, Symbol.Text, OverallLetter, OverallGrade);

    /// <inheritdoc/>
    public IReadOnlyList<VisionDisplayItem> DisplayItems => Symbol == null || Symbol.LocatorPoints.Count < 3
        ? Array.Empty<VisionDisplayItem>()
        : new[] { new VisionDisplayItem(new ContourGeometry(Symbol.LocatorPoints, closed: true), EVisionDisplayRole.Result, OverallLetter) };
}

/// <summary>
/// 二维矩阵码等级（ISO/IEC 15415，QR Code 与 Data Matrix），框选一个码并按等级输出。
/// 与一维码等级相同，以图像灰度代替经过标定的反射率，是相对等级；需要绝对等级时须用标准反射率卡校准成像。
/// </summary>
[VisionCapability("code.grade-2d", VisionDomains.Inspection, "二维码等级")]
public interface IMatrixCodeGrader
{
    /// <summary>在搜索范围（∩可选掩码）中找到一个二维码并分级。读不到或不止一个码时不分级。</summary>
    /// <param name="frame">借用的原图，调用期间保持有效。</param><param name="bounds">原图搜索范围。</param>
    /// <param name="mask">可选精确掩码。</param><param name="token">取消标记。</param>
    MatrixCodeGradeResult Grade(IImageSource frame, PixelBounds bounds, RegionGeometry? mask = null, CancellationToken token = default);
}

/// <summary>
/// ISO/IEC 15415 矩阵码分级规则（引擎无关）。输入是读码器给出的模块网格（四角）、解码得到的结构
/// （<see cref="MatrixSymbolStructure"/>）和按原图像素边界坐标取反射率（0..100%）的函数。
/// </summary>
/// <remarks>
/// 实现要点与简化：
/// 参考反射率在模块中心取直径 0.8X 圆孔内 9 点的平均；Rmax/Rmin 取符号与一模块宽静区内各模块的最大/最小值，GT = (Rmax+Rmin)/2。
/// 调制比与反射率余量先按模块分级、码字取所含模块最低等级，再按各等级"把低于该等级的码字当作错误"的名义未用纠错量给出（7.8.3 的码字分级法）。
/// 固定图形损伤按段：模块颜色错误或调制比低于当前等级即为损伤，按个数（0/1/2/3/≥4）或比例（0、≤9%、≤13%、≤17%）分级，取各等级下的最好结果，再取各段最低。
/// 轴向不均匀度用四角网格的平均模块宽高；网格不均匀度只沿时序/定位时序测量模块中心偏离（沿轨道方向），比标准的二维网格拟合宽松。
/// 印刷增长不分级，未输出。分段阈值来自对标准的整理，须用标准样张与认证校验器（或 HALCON quality_isoiec15415）比对确认。
/// </remarks>
public static class MatrixCodeGrading
{
    /// <summary>译码。</summary>
    public const string Decode = LinearBarcodeGrading.Decode;
    /// <summary>符号反差 SC = Rmax − Rmin。</summary>
    public const string SymbolContrast = LinearBarcodeGrading.SymbolContrast;
    /// <summary>调制比（码字分级）。</summary>
    public const string Modulation = LinearBarcodeGrading.Modulation;
    /// <summary>反射率余量（码字分级，颜色错误的模块为 F）。</summary>
    public const string ReflectanceMargin = "reflectance_margin";
    /// <summary>固定图形损伤。</summary>
    public const string FixedPatternDamage = "fixed_pattern_damage";
    /// <summary>轴向不均匀度 |X−Y| / ((X+Y)/2)。</summary>
    public const string AxialNonuniformity = "axial_nonuniformity";
    /// <summary>网格不均匀度（模块中心最大偏离，单位 X）。</summary>
    public const string GridNonuniformity = "grid_nonuniformity";
    /// <summary>未用纠错量 1 − 2t/(d − p)，各块取最小。</summary>
    public const string UnusedErrorCorrection = "unused_error_correction";

    /// <summary>参数的固定输出顺序。</summary>
    public static IReadOnlyList<string> ParameterIds { get; } = new[] { Decode, SymbolContrast, Modulation, ReflectanceMargin, FixedPatternDamage, AxialNonuniformity, GridNonuniformity, UnusedErrorCorrection };

    /// <summary>参数中文名称。</summary>
    public static string NameOf(string id) => id switch
    {
        ReflectanceMargin => "反射率余量",
        FixedPatternDamage => "固定图形损伤",
        AxialNonuniformity => "轴向不均匀度",
        GridNonuniformity => "网格不均匀度",
        UnusedErrorCorrection => "未用纠错量",
        _ => id == Decode || id == SymbolContrast || id == Modulation ? LinearBarcodeGrading.NameOf(id) : id,
    };

    /// <summary>模块调制比 / 反射率余量等级：A ≥0.50，B ≥0.40，C ≥0.30，D ≥0.20。</summary>
    public static int GradeModuleMargin(double margin) => margin >= .50 ? 4 : margin >= .40 ? 3 : margin >= .30 ? 2 : margin >= .20 ? 1 : 0;
    /// <summary>轴向不均匀度等级：A ≤0.06，B ≤0.08，C ≤0.10，D ≤0.12。</summary>
    public static int GradeAxialNonuniformity(double v) => v <= .06 ? 4 : v <= .08 ? 3 : v <= .10 ? 2 : v <= .12 ? 1 : 0;
    /// <summary>网格不均匀度等级：A ≤0.38，B ≤0.50，C ≤0.63，D ≤0.75。</summary>
    public static int GradeGridNonuniformity(double v) => v <= .38 ? 4 : v <= .50 ? 3 : v <= .63 ? 2 : v <= .75 ? 1 : 0;
    /// <summary>未用纠错量等级：A ≥0.62，B ≥0.50，C ≥0.37，D ≥0.25。</summary>
    public static int GradeUnusedErrorCorrection(double v) => v >= .62 ? 4 : v >= .50 ? 3 : v >= .37 ? 2 : v >= .25 ? 1 : 0;
    /// <summary>固定图形一段的损伤等级：按个数 0/1/2/3/≥4，或按比例 0、≤9%、≤13%、≤17%、更多。</summary>
    public static int GradeDamage(int damaged, int total, bool countBased)
    {
        if (countBased) return damaged >= 4 ? 0 : 4 - damaged;
        double ratio = total == 0 ? 0 : damaged / (double)total;
        return damaged == 0 ? 4 : ratio <= .09 ? 3 : ratio <= .13 ? 2 : ratio <= .17 ? 1 : 0;
    }

    /// <summary>分级。</summary>
    /// <param name="grid">读码器的模块网格（四角为原图像素边界坐标，标准方向）。</param>
    /// <param name="structure">解码得到的结构，行列数须与网格一致。</param>
    /// <param name="reflectance">按原图像素边界坐标取反射率（0..100%）。</param>
    /// <param name="token">取消标记。</param>
    /// <returns>总等级（各参数最低）与按 <see cref="ParameterIds"/> 顺序的参数。</returns>
    public static (double Overall, IReadOnlyList<BarcodeGradeParameter> Parameters) Grade(
        BarcodeModuleGrid grid, MatrixSymbolStructure structure, Func<double, double, double> reflectance, CancellationToken token = default)
    {
        if (grid == null) throw new ArgumentNullException(nameof(grid));
        if (structure == null) throw new ArgumentNullException(nameof(structure));
        if (reflectance == null) throw new ArgumentNullException(nameof(reflectance));
        if (grid.Rows != structure.Rows || grid.Columns != structure.Columns) throw new ArgumentException("网格与结构的行列数不一致。", nameof(structure));
        int rows = structure.Rows, columns = structure.Columns;
        var map = QuadMap.FromCorners(grid.Corners);

        // 参考反射率：符号及外围一圈（静区）每个模块。
        double ModuleReflectance(int r, int c)
        {
            double sum = 0;
            foreach (var (du, dv) in Aperture)
            {
                var p = map.Map((c + .5 + du) / columns, (r + .5 + dv) / rows);
                sum += reflectance(p.X, p.Y);
            }
            return sum / Aperture.Length;
        }
        var values = new double[(rows + 2) * (columns + 2)];
        double R(int r, int c) => values[(r + 1) * (columns + 2) + c + 1];
        double rmax = double.MinValue, rmin = double.MaxValue;
        for (int r = -1; r <= rows; r++)
        {
            token.ThrowIfCancellationRequested();
            for (int c = -1; c <= columns; c++)
            {
                double v = ModuleReflectance(r, c);
                values[(r + 1) * (columns + 2) + c + 1] = v;
                rmax = Math.Max(rmax, v); rmin = Math.Min(rmin, v);
            }
        }
        double sc = rmax - rmin, gt = (rmax + rmin) / 2;
        double ModuleModulation(int r, int c) => sc <= 0 ? 0 : 2 * Math.Abs(R(r, c) - gt) / sc;
        double Margin(int r, int c, bool dark) => sc <= 0 ? 0 : Math.Max(0, 2 * (dark ? gt - R(r, c) : R(r, c) - gt) / sc);

        var parameters = new List<BarcodeGradeParameter> { new(Decode, null, 4), new(SymbolContrast, sc, LinearBarcodeGrading.GradeSymbolContrast(sc)) };

        // 码字分级：码字等级 = 所含模块最低等级。
        var modulationGrades = new int[structure.Codewords.Count];
        var marginGrades = new int[structure.Codewords.Count];
        for (int k = 0; k < structure.Codewords.Count; k++)
        {
            int mod = 4, margin = 4;
            foreach (int index in structure.Codewords[k])
            {
                int r = index / columns, c = index % columns;
                mod = Math.Min(mod, GradeModuleMargin(ModuleModulation(r, c)));
                margin = Math.Min(margin, GradeModuleMargin(Margin(r, c, structure.IdealModules[index])));
            }
            modulationGrades[k] = mod; marginGrades[k] = margin;
        }
        parameters.Add(new BarcodeGradeParameter(Modulation, null, CodewordGrade(structure, modulationGrades)));
        parameters.Add(new BarcodeGradeParameter(ReflectanceMargin, null, CodewordGrade(structure, marginGrades)));

        // 固定图形损伤。
        int fpd = 4;
        foreach (var segment in structure.Segments)
        {
            int best = 0;
            for (int level = 4; level >= 1; level--)
            {
                int damaged = segment.Modules.Count(m =>
                    (R(m.Row, m.Column) < gt) != m.Dark || GradeModuleMargin(ModuleModulation(m.Row, m.Column)) < level);
                best = Math.Max(best, Math.Min(level, GradeDamage(damaged, segment.Modules.Count, segment.CountBased)));
            }
            fpd = Math.Min(fpd, best);
        }
        parameters.Add(new BarcodeGradeParameter(FixedPatternDamage, null, fpd));

        // 轴向不均匀度：平均模块宽、高。
        var corners = Enumerable.Range(0, 4).Select(i => new PointD(grid.Corners[2 * i], grid.Corners[2 * i + 1])).ToArray();
        double x = (Distance(corners[0], corners[1]) + Distance(corners[3], corners[2])) / 2 / columns;
        double y = (Distance(corners[0], corners[3]) + Distance(corners[1], corners[2])) / 2 / rows;
        double an = Math.Abs(x - y) / ((x + y) / 2);
        parameters.Add(new BarcodeGradeParameter(AxialNonuniformity, an, GradeAxialNonuniformity(an)));

        // 网格不均匀度：时序轨道上实测模块边界（GT 穿越点）求模块中心，与网格预测中心比较。
        double gn = 0;
        foreach (var track in Tracks(structure))
        {
            token.ThrowIfCancellationRequested();
            gn = Math.Max(gn, TrackDeviation(map, track, rows, columns, reflectance, gt));
        }
        parameters.Add(new BarcodeGradeParameter(GridNonuniformity, gn, GradeGridNonuniformity(gn)));

        double uec = structure.Blocks.Count == 0 ? 1 : structure.Blocks.Min(b => Unused(b, b.CorrectedErrors));
        parameters.Add(new BarcodeGradeParameter(UnusedErrorCorrection, uec, GradeUnusedErrorCorrection(uec)));
        return (parameters.Min(p => p.Grade), parameters);
    }

    /// <summary>9 点圆孔（直径 0.8X）：中心、半径 0.2X 的 4 点、半径 0.35X 的 4 点（单位：模块）。</summary>
    private static readonly (double U, double V)[] Aperture =
    {
        (0, 0), (.2, 0), (-.2, 0), (0, .2), (0, -.2), (.25, .25), (-.25, .25), (.25, -.25), (-.25, -.25),
    };

    private static double Unused(MatrixCodeBlock block, int errors)
    {
        int capacity = block.EccCodewords - block.MisdecodeProtection;
        return capacity <= 0 ? (errors == 0 ? 1 : 0) : Math.Max(0, 1 - 2.0 * errors / capacity);
    }

    /// <summary>码字分级：对每个等级 L，把等级低于 L 的码字当作错误求各块的名义未用纠错量，取 min(L, 该量的等级)，各等级取最好。</summary>
    private static int CodewordGrade(MatrixSymbolStructure structure, int[] codewordGrades)
    {
        int best = 0;
        for (int level = 4; level >= 1; level--)
        {
            double notional = structure.Blocks.Count == 0 ? 1 : structure.Blocks.Min(b => Unused(b, b.Codewords.Count(k => codewordGrades[k] < level)));
            best = Math.Max(best, Math.Min(level, GradeUnusedErrorCorrection(notional)));
        }
        return best;
    }

    /// <summary>时序轨道：每条为一串相邻模块（行、列），颜色交替。QR 为第 6 行与第 6 列；Data Matrix 为上边行与右边列。</summary>
    private static IEnumerable<(int Row, int Column)[]> Tracks(MatrixSymbolStructure structure)
    {
        int rows = structure.Rows, columns = structure.Columns;
        if (structure.Format == QrCodeStructure.Format)
        {
            yield return Enumerable.Range(7, columns - 14).Select(c => (6, c)).ToArray();
            yield return Enumerable.Range(7, rows - 14).Select(r => (r, 6)).ToArray();
        }
        else
        {
            yield return Enumerable.Range(0, columns).Select(c => (0, c)).ToArray();
            yield return Enumerable.Range(0, rows).Select(r => (r, columns - 1)).ToArray();
        }
    }

    /// <summary>沿轨道在每个预测边界 ±0.5X 内找 GT 穿越点，相邻两边界的中点为实测中心，返回与预测中心的最大偏离（单位 X）。</summary>
    private static double TrackDeviation(QuadMap map, (int Row, int Column)[] track, int rows, int columns, Func<double, double, double> reflectance, double gt)
    {
        if (track.Length < 3) return 0;
        bool horizontal = track[0].Row == track[1].Row;
        int fixedIndex = horizontal ? track[0].Row : track[0].Column;
        // 轨道参数 t（模块单位）→ 原图点。
        PointD At(double t) => horizontal ? map.Map(t / columns, (fixedIndex + .5) / rows) : map.Map((fixedIndex + .5) / columns, t / rows);
        int start = horizontal ? track[0].Column : track[0].Row;
        var boundaries = new double?[track.Length + 1];
        for (int k = 1; k < track.Length; k++)
        {
            double predicted = start + k;
            double? found = null, nearest = double.MaxValue;
            double previous = Sample(At(predicted - .5));
            for (double t = predicted - .45; t <= predicted + .5 + 1e-9; t += .05)
            {
                double value = Sample(At(t));
                if ((previous - gt) * (value - gt) <= 0 && previous != value)
                {
                    double crossing = t - .05 + .05 * (previous - gt) / (previous - value);
                    if (Math.Abs(crossing - predicted) < nearest) { nearest = Math.Abs(crossing - predicted); found = crossing; }
                }
                previous = value;
            }
            boundaries[k] = found;
        }
        double worst = 0;
        for (int k = 1; k + 1 < track.Length; k++)
            if (boundaries[k] is { } a && boundaries[k + 1] is { } b)
                worst = Math.Max(worst, Math.Abs((a + b) / 2 - (start + k + .5)));
        return worst;

        double Sample(PointD p) => reflectance(p.X, p.Y);
    }

    private static double Distance(PointD a, PointD b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    /// <summary>单位正方形 → 四边形（左上、右上、右下、左下）的透视映射。</summary>
    private readonly struct QuadMap
    {
        private readonly double _a, _b, _c, _d, _e, _f, _g, _h;

        private QuadMap(double a, double b, double c, double d, double e, double f, double g, double h)
        { _a = a; _b = b; _c = c; _d = d; _e = e; _f = f; _g = g; _h = h; }

        public static QuadMap FromCorners(IReadOnlyList<double> q)
        {
            double x0 = q[0], y0 = q[1], x1 = q[2], y1 = q[3], x2 = q[4], y2 = q[5], x3 = q[6], y3 = q[7];
            double sx = x0 - x1 + x2 - x3, sy = y0 - y1 + y2 - y3;
            if (Math.Abs(sx) < 1e-9 && Math.Abs(sy) < 1e-9) return new QuadMap(x1 - x0, x3 - x0, x0, y1 - y0, y3 - y0, y0, 0, 0);
            double dx1 = x1 - x2, dx2 = x3 - x2, dy1 = y1 - y2, dy2 = y3 - y2, det = dx1 * dy2 - dx2 * dy1;
            double g = (sx * dy2 - dx2 * sy) / det, h = (dx1 * sy - sx * dy1) / det;
            return new QuadMap(x1 - x0 + g * x1, x3 - x0 + h * x3, x0, y1 - y0 + g * y1, y3 - y0 + h * y3, y0, g, h);
        }

        public PointD Map(double u, double v)
        {
            double w = _g * u + _h * v + 1;
            return new PointD((_a * u + _b * v + _c) / w, (_d * u + _e * v + _f) / w);
        }
    }
}
