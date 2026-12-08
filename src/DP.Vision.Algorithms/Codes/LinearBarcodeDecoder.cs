using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace DP.Vision.Algorithms;

/// <summary>一条扫描线上解出的一维码。位置是扫描线采样坐标（第 i 个采样覆盖 [i, i+1)）。</summary>
public sealed class LinearScanDecode
{
    internal LinearScanDecode(string text, string format, double start, double end, double moduleWidth, bool reversed, int firstElement, int elementCount)
    {
        Text = text; Format = format; Start = start; End = end; ModuleWidth = moduleWidth; Reversed = reversed;
        FirstElement = firstElement; ElementCount = elementCount;
    }

    /// <summary>解码内容（不含起止符和校验符）。</summary>
    public string Text { get; }
    /// <summary>中立码制名称。</summary>
    public string Format { get; }
    /// <summary>码在扫描线上的起点（首条的前沿）。</summary>
    public double Start { get; }
    /// <summary>码在扫描线上的终点（末条的后沿）。</summary>
    public double End { get; }
    /// <summary>平均模块宽度（采样数）。</summary>
    public double ModuleWidth { get; }
    /// <summary>码是否按扫描线反方向读出。</summary>
    public bool Reversed { get; }
    /// <summary>首个条在扫描线元素序列（正向）中的序号。</summary>
    internal int FirstElement { get; }
    /// <summary>码占用的元素数（条与空），不含静区。</summary>
    internal int ElementCount { get; }
}

/// <summary>
/// 扫描线上的一维码解码规则（ISO/IEC 15417 Code 128、16388 Code 39、AIM USS Code 93、15420 EAN/UPC、16390 ITF）。
/// 与引擎无关：引擎只负责定位码并给出垂直于条的灰度剖面，解码规则在此统一，保证不同引擎对同一剖面给出同样结果。
/// 元素边界取剖面越过全局阈值（ISO 15416 的 GT=(Rmax+Rmin)/2）的线性插值位置，带 5% 对比度的滞回以抑制噪声；
/// 宽度按字符宽度归一化后判读，允许整体缩放和轻度印刷增减。静区要求至少 5 个模块。
/// </summary>
public static class LinearBarcodeDecoder
{
    /// <summary>Code 128。</summary>
    public const string Code128 = "CODE_128";
    /// <summary>Code 39。</summary>
    public const string Code39 = "CODE_39";
    /// <summary>Code 93（含全 ASCII 扩展）。</summary>
    public const string Code93 = "CODE_93";
    /// <summary>EAN-13。</summary>
    public const string Ean13 = "EAN_13";
    /// <summary>EAN-8。</summary>
    public const string Ean8 = "EAN_8";
    /// <summary>UPC-A（EAN-13 首位为 0 时报告为 UPC-A，内容 12 位）。</summary>
    public const string UpcA = "UPC_A";
    /// <summary>交叉 25 码。</summary>
    public const string Itf = "ITF";

    /// <summary>支持的码制。</summary>
    public static IReadOnlyList<string> SupportedFormats { get; } = new[] { Code128, Code39, Code93, Ean13, Ean8, UpcA, Itf };

    /// <summary>可解码的最小剖面对比度（灰度级）。</summary>
    public const double MinimumContrast = 20;

    /// <summary>静区最少模块数。</summary>
    public const double QuietZoneModules = 5;

    /// <summary>ITF 最少位数（无校验位，短码误读风险高）。</summary>
    public const int MinimumItfDigits = 6;

    /// <summary>解码一条灰度剖面上的全部码（深色为条）。</summary>
    /// <param name="profile">沿扫描方向的灰度采样。</param>
    /// <returns>互不重叠的解码结果，按扫描线正向位置排序。</returns>
    public static IReadOnlyList<LinearScanDecode> Decode(IReadOnlyList<float> profile)
    {
        if (profile == null) throw new ArgumentNullException(nameof(profile));
        if (profile.Count < 20) return Array.Empty<LinearScanDecode>();
        float min = float.MaxValue, max = float.MinValue;
        for (int i = 0; i < profile.Count; i++) { min = Math.Min(min, profile[i]); max = Math.Max(max, profile[i]); }
        if (max - min < MinimumContrast) return Array.Empty<LinearScanDecode>();
        var edges = Edges(profile, (min + max) / 2.0, (max - min) * .05, out bool firstDark);
        return Decode(edges, firstDark);
    }

    /// <summary>剖面越过阈值的位置（带滞回）。返回的边界数组首尾为剖面两端 0 和 Count，相邻两项之间是一个元素。</summary>
    /// <param name="profile">灰度剖面。</param><param name="threshold">全局阈值。</param><param name="hysteresis">滞回半宽。</param>
    /// <param name="firstDark">首个元素是否为深色。</param>
    public static double[] Edges(IReadOnlyList<float> profile, double threshold, double hysteresis, out bool firstDark)
    {
        var edges = new List<double> { 0 };
        bool dark = profile[0] < threshold;
        firstDark = dark;
        int last = 0; // 上一个与阈值同侧的采样
        for (int i = 1; i < profile.Count; i++)
        {
            double v = profile[i];
            bool crossed = dark ? v > threshold + hysteresis : v < threshold - hysteresis;
            if (!crossed) { if (dark ? v < threshold : v >= threshold) last = i; continue; }
            // 在最近一段跨越阈值的相邻采样间插值。
            int k = i - 1;
            while (k > last && (dark ? profile[k] >= threshold : profile[k] < threshold)) k--;
            double a = profile[k], b = profile[k + 1];
            double t = b == a ? .5 : (threshold - a) / (b - a);
            edges.Add(k + .5 + Math.Max(0, Math.Min(1, t)));
            dark = !dark;
            last = i;
        }
        edges.Add(profile.Count);
        return edges.ToArray();
    }

    /// <summary>按元素边界解码，正反两个方向都尝试。</summary>
    internal static IReadOnlyList<LinearScanDecode> Decode(double[] edges, bool firstDark)
    {
        int n = edges.Length - 1;
        if (n < 10) return Array.Empty<LinearScanDecode>();
        var widths = new double[n];
        for (int i = 0; i < n; i++) widths[i] = edges[i + 1] - edges[i];
        var found = new List<LinearScanDecode>();
        foreach (bool reversed in new[] { false, true })
        {
            var w = reversed ? widths.Reverse().ToArray() : widths;
            bool firstIsDark = reversed ? (firstDark ^ ((n - 1) % 2 == 1)) : firstDark;
            for (int s = 1; s < n - 1; s++)
            {
                bool dark = firstIsDark ^ (s % 2 == 1);
                if (!dark) continue;
                var hit = TryAt(w, s);
                if (hit == null) continue;
                int first = reversed ? n - (hit.Value.End + 1) : s, last = reversed ? n - 1 - s : hit.Value.End;
                double start = edges[first], end = edges[last + 1];
                if (found.Any(f => f.Start < end && start < f.End)) { s = hit.Value.End; continue; }
                found.Add(new LinearScanDecode(hit.Value.Text, hit.Value.Format, start, end, hit.Value.Module, reversed, first, last - first + 1));
                s = hit.Value.End;
            }
        }
        return found.OrderBy(f => f.Start).ToArray();
    }

    private struct Hit
    {
        public string Text, Format; public int End; public double Module;
    }

    private static Hit? TryAt(double[] w, int s)
    {
        foreach (var decoder in Decoders)
        {
            var hit = decoder(w, s);
            if (hit == null) continue;
            // 静区：首条前、末条后的空至少 5 个模块（剖面端点截断的空按实际可见宽度计）。
            var h = hit.Value;
            if (h.End + 1 >= w.Length) continue;
            if (w[s - 1] < QuietZoneModules * h.Module || w[h.End + 1] < QuietZoneModules * h.Module) continue;
            return h;
        }
        return null;
    }

    private static readonly Func<double[], int, Hit?>[] Decoders = { DecodeCode128, DecodeEan13, DecodeEan8, DecodeCode39, DecodeCode93, DecodeItf };

    #region Code 128

    /// <summary>Code 128 符号 0..106 的条空模块宽度（106 为终止符前 6 个元素，其后还有 2 模块宽的终止条）。</summary>
    internal static readonly string[] Code128Patterns =
    {
        "212222", "222122", "222221", "121223", "121322", "131222", "122213", "122312", "132212", "221213",
        "221312", "231212", "112232", "122132", "122231", "113222", "123122", "123221", "223211", "221132",
        "221231", "213212", "223112", "312131", "311222", "321122", "321221", "312212", "322112", "322211",
        "212123", "212321", "232121", "111323", "131123", "131321", "112313", "132113", "132311", "211313",
        "231113", "231311", "112133", "112331", "132131", "113123", "113321", "133121", "313121", "211331",
        "231131", "213113", "213311", "213131", "311123", "311321", "331121", "312113", "312311", "332111",
        "314111", "221411", "431111", "111224", "111422", "121124", "121421", "141122", "141221", "112214",
        "112412", "122114", "122411", "142112", "142211", "241211", "221114", "413111", "241112", "134111",
        "111242", "121142", "121241", "114212", "124112", "124211", "411212", "421112", "421211", "212141",
        "214121", "412121", "111143", "111341", "131141", "114113", "114311", "411113", "411311", "113141",
        "114131", "311141", "411131", "211412", "211214", "211232", "233111",
    };

    /// <summary>边到相似边（e 值）索引：Code 128 设计上可仅凭 4 个 e 值区分，抗条宽整体增减。</summary>
    private static readonly Dictionary<int, int> Code128ByEdges = BuildCode128Index();

    private static Dictionary<int, int> BuildCode128Index()
    {
        var index = new Dictionary<int, int>();
        for (int v = 0; v < Code128Patterns.Length; v++)
        {
            var p = Code128Patterns[v].Select(c => c - '0').ToArray();
            int key = 0;
            for (int j = 0; j < 4; j++) key = key * 8 + p[j] + p[j + 1];
            index.Add(key, v);
        }
        return index;
    }

    /// <summary>以 e 值判读一个 6 元素字符；字符宽度 p 归一化到 11 模块。</summary>
    private static int Code128Symbol(double[] w, int k, out double width)
    {
        width = 0;
        if (k + 6 > w.Length) return -1;
        for (int j = 0; j < 6; j++) width += w[k + j];
        double scale = 11 / width;
        int key = 0;
        for (int j = 0; j < 4; j++)
        {
            double e = (w[k + j] + w[k + j + 1]) * scale;
            int r = (int)Math.Round(e);
            if (r < 2 || r > 7) return -1; // 只取整：边缘量化（低至 2 像素/模块）可使 e 值偏差接近 0.5，由校验字符兜底。
            key = key * 8 + r;
        }
        // 单元素不得超出 1..4 模块的合理范围（e 值相同但元素失真的情形）。
        for (int j = 0; j < 6; j++) { double m = w[k + j] * scale; if (m < .4 || m > 4.6) return -1; }
        return Code128ByEdges.TryGetValue(key, out int value) ? value : -1;
    }

    private static Hit? DecodeCode128(double[] w, int s)
    {
        int start = Code128Symbol(w, s, out double reference);
        if (start < 103 || start > 105) return null;
        var values = new List<int> { start };
        int k = s + 6;
        while (true)
        {
            int v = Code128Symbol(w, k, out double width);
            if (v < 0 || Math.Abs(width - reference) > .25 * reference) return null;
            if (v == 106)
            {
                // 终止符第 7 个元素：2 模块宽的条。
                if (k + 6 >= w.Length) return null;
                double bar = w[k + 6] * 11 / width;
                if (bar < 1.2 || bar > 3) return null;
                k += 7;
                break;
            }
            if (v > 102) return null;
            values.Add(v);
            k += 6;
            if (values.Count > 200) return null;
        }
        if (values.Count < 3) return null; // 起始符 + 至少一个数据 + 校验符
        int sum = values[0];
        for (int i = 1; i < values.Count - 1; i++) sum += i * values[i];
        if (sum % 103 != values[values.Count - 1]) return null;
        var text = Code128Text(values);
        if (text == null) return null;
        return new Hit { Text = text, Format = Code128, End = k - 1, Module = EdgesWidth(w, s, k) / (values.Count * 11 + 13) };

    }

    private static double EdgesWidth(double[] w, int from, int to) { double t = 0; for (int i = from; i < to; i++) t += w[i]; return t; }

    /// <summary>按 A/B/C 字符集翻译数据值；首个 FNC1 表示 GS1-128 而不输出，其余 FNC1 输出 GS（0x1D），FNC2/3/4 忽略。</summary>
    private static string? Code128Text(List<int> values)
    {
        var text = new StringBuilder();
        int set = values[0] - 103; // 0=A 1=B 2=C
        bool shift = false;
        for (int i = 1; i < values.Count - 1; i++)
        {
            int v = values[i];
            int current = shift ? (set == 0 ? 1 : 0) : set;
            shift = false;
            if (current == 2)
            {
                if (v < 100) { text.Append(v.ToString("00")); continue; }
                if (v == 100) set = 1;
                else if (v == 101) set = 0;
                else if (v == 102) { if (i > 1) text.Append('\u001d'); }
                else return null;
                continue;
            }
            if (v < 96)
            {
                if (current == 1) text.Append((char)(v + 32));
                else text.Append((char)(v < 64 ? v + 32 : v - 64));
                continue;
            }
            switch (v)
            {
                case 98: shift = true; break;
                case 99: set = 2; break;
                case 100: if (current == 0) set = 1; break; // B 中的 100 为 FNC4
                case 101: if (current == 1) set = 0; break; // A 中的 101 为 FNC4
                case 102: if (i > 1) text.Append('\u001d'); break;
            }
        }
        return text.ToString();
    }

    #endregion

    #region EAN / UPC

    /// <summary>L 码（奇校验）0..9 的空-条-空-条模块宽度；R 码宽度相同但颜色相反，G 码为 L 码倒序。</summary>
    internal static readonly int[][] EanL =
    {
        new[] { 3, 2, 1, 1 }, new[] { 2, 2, 2, 1 }, new[] { 2, 1, 2, 2 }, new[] { 1, 4, 1, 1 }, new[] { 1, 1, 3, 2 },
        new[] { 1, 2, 3, 1 }, new[] { 1, 1, 1, 4 }, new[] { 1, 3, 1, 2 }, new[] { 1, 2, 1, 3 }, new[] { 3, 1, 1, 2 },
    };

    /// <summary>EAN-13 首位数字对应的左侧 6 位奇偶模式（G=1）。</summary>
    internal static readonly int[] EanFirstDigitParity = { 0x00, 0x0B, 0x0D, 0x0E, 0x13, 0x19, 0x1C, 0x15, 0x16, 0x1A };

    /// <summary>判读一个 4 元素数字：按 7 模块归一化后与 L/G 模式比对，取误差最小者。</summary>
    private static int EanDigit(double[] w, int k, bool allowG, out bool g, out double width)
    {
        g = false; width = 0;
        for (int j = 0; j < 4; j++) width += w[k + j];
        double scale = 7 / width, best = double.MaxValue, second = double.MaxValue;
        int digit = -1;
        for (int d = 0; d < 10; d++)
            for (int parity = 0; parity < (allowG ? 2 : 1); parity++)
            {
                double err = 0;
                for (int j = 0; j < 4; j++)
                {
                    double m = w[k + j] * scale - EanL[d][parity == 0 ? j : 3 - j];
                    err += m * m;
                }
                if (err < best) { second = best; best = err; digit = d; g = parity == 1; }
                else if (err < second) second = err;
            }
        // 误差须足够小且明显优于次优（1/7、2/8 仅差一个模块的分配）。
        return best < .7 && best < second * .7 ? digit : -1;
    }

    private static bool Guard(double[] w, int k, int count, double module)
    {
        for (int j = 0; j < count; j++) { double m = w[k + j] / module; if (m < .4 || m > 1.9) return false; }
        return true;
    }

    private static Hit? DecodeEan(double[] w, int s, int digitsPerSide, bool ean13)
    {
        int elements = 3 + 4 * digitsPerSide + 5 + 4 * digitsPerSide + 3;
        if (s + elements > w.Length) return null;
        double total = 0;
        for (int j = 0; j < elements; j++) total += w[s + j];
        double module = total / (7 * 2 * digitsPerSide + 11);
        if (!Guard(w, s, 3, module)) return null;
        var digits = new List<int>();
        int parity = 0, k = s + 3;
        for (int i = 0; i < digitsPerSide; i++, k += 4)
        {
            int d = EanDigit(w, k, ean13, out bool g, out double width);
            if (d < 0 || Math.Abs(width - 7 * module) > 2 * module) return null;
            parity = (parity << 1) | (g ? 1 : 0);
            digits.Add(d);
        }
        if (!Guard(w, k, 5, module)) return null;
        k += 5;
        for (int i = 0; i < digitsPerSide; i++, k += 4)
        {
            int d = EanDigit(w, k, false, out _, out double width);
            if (d < 0 || Math.Abs(width - 7 * module) > 2 * module) return null;
            digits.Add(d);
        }
        if (!Guard(w, k, 3, module)) return null;
        if (ean13)
        {
            int first = Array.IndexOf(EanFirstDigitParity, parity);
            if (first < 0) return null;
            digits.Insert(0, first);
        }
        // 校验：从右往左奇数位权 3。
        int sum = 0;
        for (int i = 0; i < digits.Count - 1; i++) sum += digits[digits.Count - 2 - i] * (i % 2 == 0 ? 3 : 1);
        if ((10 - sum % 10) % 10 != digits[digits.Count - 1]) return null;
        string text = string.Concat(digits);
        string format = ean13 ? Ean13 : Ean8;
        if (ean13 && digits[0] == 0) { text = text.Substring(1); format = UpcA; }
        return new Hit { Text = text, Format = format, End = k + 2, Module = module };
    }

    private static Hit? DecodeEan13(double[] w, int s) => DecodeEan(w, s, 6, true);

    private static Hit? DecodeEan8(double[] w, int s) => DecodeEan(w, s, 4, false);

    #endregion

    #region Code 39

    private const string Code39Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ-. $/+%*";

    /// <summary>Code 39 的 9 元素宽窄模式（首元素为最高位，1=宽），与 <see cref="Code39Alphabet"/> 对应。</summary>
    internal static readonly int[] Code39Patterns =
    {
        0x034, 0x121, 0x061, 0x160, 0x031, 0x130, 0x070, 0x025, 0x124, 0x064,
        0x109, 0x049, 0x148, 0x019, 0x118, 0x058, 0x00D, 0x10C, 0x04C, 0x01C,
        0x103, 0x043, 0x142, 0x013, 0x112, 0x052, 0x007, 0x106, 0x046, 0x016,
        0x181, 0x0C1, 0x1C0, 0x091, 0x190, 0x0D0, 0x085, 0x184, 0x0C4, 0x0A8,
        0x0A2, 0x08A, 0x02A, 0x094,
    };

    /// <summary>把 count 个元素分为宽/窄：宽元素须明显宽于窄元素（比值 ≥1.5）。返回位模式与窄元素平均宽度。</summary>
    private static int WideNarrow(double[] w, int k, int count, int stride, int wide, out double narrow, out double wideMean)
    {
        narrow = 0; wideMean = 0;
        var order = Enumerable.Range(0, count).OrderByDescending(j => w[k + j * stride]).ToArray();
        double minWide = w[k + order[wide - 1] * stride], maxNarrow = w[k + order[wide] * stride];
        if (minWide < 1.5 * maxNarrow) return -1;
        int bits = 0;
        for (int i = 0; i < wide; i++) { bits |= 1 << (count - 1 - order[i]); wideMean += w[k + order[i] * stride]; }
        for (int i = wide; i < count; i++) narrow += w[k + order[i] * stride];
        narrow /= count - wide; wideMean /= wide;
        // 窄元素彼此、宽元素彼此应大致相等；条空混排时印刷增减会让窄条与窄空相差可达 2 倍，故放宽到 2.5 倍。
        if (w[k + order[0] * stride] > 1.8 * w[k + order[wide - 1] * stride]) return -1;
        if (maxNarrow > 2.5 * w[k + order[count - 1] * stride]) return -1;
        return bits;
    }

    private static Hit? DecodeCode39(double[] w, int s)
    {
        var text = new StringBuilder();
        int k = s;
        double reference = 0, narrowSum = 0;
        int chars = 0;
        while (k + 9 <= w.Length)
        {
            int bits = WideNarrow(w, k, 9, 1, 3, out double narrow, out _);
            int index = bits < 0 ? -1 : Array.IndexOf(Code39Patterns, bits);
            if (index < 0) return null;
            double width = 0;
            for (int j = 0; j < 9; j++) width += w[k + j];
            if (chars == 0) { if (Code39Alphabet[index] != '*') return null; reference = width; }
            else if (Math.Abs(width - reference) > .25 * reference) return null;
            narrowSum += narrow; chars++;
            if (chars > 1 && Code39Alphabet[index] == '*')
            {
                if (text.Length == 0) return null;
                return new Hit { Text = text.ToString(), Format = Code39, End = k + 8, Module = narrowSum / chars };
            }
            if (chars > 1) text.Append(Code39Alphabet[index]);
            // 字符间隔：窄空（不超过 5 个窄模块）。
            if (k + 9 >= w.Length || w[k + 9] > 5.5 * narrow) return null;
            k += 10;
            if (chars > 80) return null;
        }
        return null;
    }

    #endregion

    #region Code 93

    private const string Code93Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ-. $/+%abcd*";

    /// <summary>Code 93 字符的 9 模块位图（最高位为首模块，1=条），与 <see cref="Code93Alphabet"/> 对应；a..d 为全 ASCII 移位字符。</summary>
    internal static readonly int[] Code93Patterns =
    {
        0x114, 0x148, 0x144, 0x142, 0x128, 0x124, 0x122, 0x150, 0x112, 0x10A,
        0x1A8, 0x1A4, 0x1A2, 0x194, 0x192, 0x18A, 0x168, 0x164, 0x162, 0x134,
        0x11A, 0x158, 0x14C, 0x146, 0x12C, 0x116, 0x1B4, 0x1B2, 0x1AC, 0x1A6,
        0x196, 0x19A, 0x16C, 0x166, 0x136, 0x13A, 0x12E, 0x1D4, 0x1D2, 0x1CA,
        0x16E, 0x176, 0x1AE, 0x126, 0x1DA, 0x1D6, 0x132, 0x15E,
    };

    /// <summary>判读一个 6 元素、9 模块的字符：元素按字符宽度归一化取整（1..4 模块，合计 9）。</summary>
    private static int Code93Symbol(double[] w, int k, out double width)
    {
        width = 0;
        if (k + 6 > w.Length) return -1;
        for (int j = 0; j < 6; j++) width += w[k + j];
        int bits = 0, total = 0;
        for (int j = 0; j < 6; j++)
        {
            int modules = (int)Math.Round(w[k + j] * 9 / width);
            if (modules < 1 || modules > 4) return -1;
            total += modules;
            for (int m = 0; m < modules; m++) bits = bits << 1 | (j % 2 == 0 ? 1 : 0);
        }
        return total == 9 ? Array.IndexOf(Code93Patterns, bits) : -1;
    }

    private static Hit? DecodeCode93(double[] w, int s)
    {
        int start = Code93Symbol(w, s, out double reference);
        if (start < 0 || Code93Alphabet[start] != '*') return null;
        var values = new List<int>();
        int k = s + 6;
        while (true)
        {
            int v = Code93Symbol(w, k, out double width);
            if (v < 0 || Math.Abs(width - reference) > .25 * reference) return null;
            if (Code93Alphabet[v] == '*')
            {
                // 终止符后还有 1 模块宽的终止条。
                if (k + 6 >= w.Length) return null;
                double bar = w[k + 6] * 9 / width;
                if (bar < .5 || bar > 1.8) return null;
                k += 7;
                break;
            }
            values.Add(v);
            k += 6;
            if (values.Count > 200) return null;
        }
        if (values.Count < 3) return null; // 至少一个数据 + C、K 两个校验符
        if (Code93Check(values, values.Count - 2, 20) != values[values.Count - 2]) return null;
        if (Code93Check(values, values.Count - 1, 15) != values[values.Count - 1]) return null;
        var text = Code93Text(values.Take(values.Count - 2).ToList());
        if (text == null) return null;
        return new Hit { Text = text, Format = Code93, End = k - 1, Module = EdgesWidth(w, s, k) / ((values.Count + 2) * 9 + 1) };
    }

    /// <summary>对前 count 个值按从右往左 1..maxWeight 循环加权，模 47。</summary>
    private static int Code93Check(List<int> values, int count, int maxWeight)
    {
        int sum = 0, weight = 1;
        for (int i = count - 1; i >= 0; i--)
        {
            sum += weight * values[i];
            if (++weight > maxWeight) weight = 1;
        }
        return sum % 47;
    }

    /// <summary>全 ASCII 扩展：a/b/c/d（即 ($)、(%)、(/)、(+)）加后一个字母组成一个 ASCII 字符。</summary>
    private static string? Code93Text(List<int> values)
    {
        var text = new StringBuilder();
        for (int i = 0; i < values.Count; i++)
        {
            char c = Code93Alphabet[values[i]];
            if (c < 'a' || c > 'd') { text.Append(c); continue; }
            if (++i >= values.Count) return null;
            char next = Code93Alphabet[values[i]];
            int decoded;
            switch (c)
            {
                case 'a': // ($) 控制字符
                    if (next < 'A' || next > 'Z') return null;
                    decoded = next - 64; break;
                case 'b': // (%)
                    if (next >= 'A' && next <= 'E') decoded = next - 38;
                    else if (next >= 'F' && next <= 'J') decoded = next - 11;
                    else if (next >= 'K' && next <= 'O') decoded = next + 16;
                    else if (next >= 'P' && next <= 'T') decoded = next + 43;
                    else if (next == 'U') decoded = 0;
                    else if (next == 'V') decoded = '@';
                    else if (next == 'W') decoded = '`';
                    else if (next >= 'X' && next <= 'Z') decoded = 127;
                    else return null;
                    break;
                case 'c': // (/)
                    if (next >= 'A' && next <= 'O') decoded = next - 32;
                    else if (next == 'Z') decoded = ':';
                    else return null;
                    break;
                default: // 'd' (+) 小写
                    if (next < 'A' || next > 'Z') return null;
                    decoded = next + 32; break;
            }
            text.Append((char)decoded);
        }
        return text.ToString();
    }

    #endregion

    #region ITF

    /// <summary>ITF 数字 0..9 的 5 元素宽窄模式（首元素为最高位，1=宽）。</summary>
    internal static readonly int[] ItfPatterns = { 0x06, 0x11, 0x09, 0x18, 0x05, 0x14, 0x0C, 0x03, 0x12, 0x0A };

    private static Hit? DecodeItf(double[] w, int s)
    {
        if (s + 4 + 10 + 3 > w.Length) return null;
        double start = (w[s] + w[s + 1] + w[s + 2] + w[s + 3]) / 4;
        for (int j = 0; j < 4; j++) if (w[s + j] < .5 * start || w[s + j] > 1.6 * start) return null;
        var text = new StringBuilder();
        int k = s + 4;
        double narrowSum = 4 * start;
        int narrowCount = 4;
        while (true)
        {
            // 终止符：宽条、窄空、窄条，之后是静区。
            if (k + 3 < w.Length && text.Length >= MinimumItfDigits)
            {
                double x = narrowSum / narrowCount;
                if (w[k] > 1.8 * x && w[k] < 3.6 * x && w[k + 1] < 1.6 * x && w[k + 2] < 1.6 * x && w[k + 3] >= QuietZoneModules * x)
                    return new Hit { Text = text.ToString(), Format = Itf, End = k + 2, Module = x };
            }
            if (k + 10 > w.Length) return null;
            int bars = WideNarrow(w, k, 5, 2, 2, out double n1, out double w1);
            int spaces = WideNarrow(w, k + 1, 5, 2, 2, out double n2, out double w2);
            int d1 = bars < 0 ? -1 : Array.IndexOf(ItfPatterns, bars), d2 = spaces < 0 ? -1 : Array.IndexOf(ItfPatterns, spaces);
            if (d1 < 0 || d2 < 0) return null;
            double xNow = narrowSum / narrowCount;
            if (n1 < .5 * xNow || n1 > 1.8 * xNow || n2 < .5 * xNow || n2 > 1.8 * xNow) return null;
            text.Append((char)('0' + d1)).Append((char)('0' + d2));
            narrowSum += 3 * (n1 + n2); narrowCount += 6;
            k += 10;
            if (text.Length > 80) return null;
        }
    }

    #endregion
}
