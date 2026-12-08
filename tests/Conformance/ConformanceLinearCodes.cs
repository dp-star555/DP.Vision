using System;
using System.Collections.Generic;
using System.Linq;
using DP.Vision.Algorithms;

namespace DP.Vision.Conformance;

/// <summary>
/// 一维码一致性用的编码器与渲染：按各码制标准给出元素宽度（模块数，首元素为条），并以超采样抗锯齿渲染成任意角度的图像。
/// 编码表独立于被测解码器书写；HALCON 引擎的一致性测试同时验证这些编码本身正确。
/// </summary>
internal static class ConformanceLinearCodes
{
    private static readonly string[] Code128 =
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
        "114131", "311141", "411131", "211412", "211214", "211232", "2331112",
    };

    /// <summary>Code 128：全数字且偶数位时用字符集 C，否则字符集 B。</summary>
    public static double[] Code128Widths(string text)
    {
        var values = new List<int>();
        if (text.Length % 2 == 0 && text.All(char.IsDigit))
        {
            values.Add(105);
            for (int i = 0; i < text.Length; i += 2) values.Add(int.Parse(text.Substring(i, 2)));
        }
        else
        {
            values.Add(104);
            values.AddRange(text.Select(c => c - 32));
        }
        return Code128FromValues(values);
    }

    /// <summary>由符号值（含起始符，不含校验符）生成 Code 128 元素宽度，自动加校验符与终止符。</summary>
    public static double[] Code128FromValues(IReadOnlyList<int> data)
    {
        var values = data.ToList();
        int check = values[0];
        for (int i = 1; i < values.Count; i++) check += i * values[i];
        values.Add(check % 103);
        values.Add(106);
        return values.SelectMany(v => Code128[v].Select(c => (double)(c - '0'))).ToArray();
    }

    private static readonly string[] EanLeftOdd = { "3211", "2221", "2122", "1411", "1132", "1231", "1114", "1312", "1213", "3112" };
    private static readonly string[] EanParity = { "OOOOOO", "OOEOEE", "OOEEOE", "OOEEEO", "OEOOEE", "OEEOOE", "OEEEOO", "OEOEOE", "OEOEEO", "OEEOEO" };

    /// <summary>EAN 校验位。</summary>
    public static int EanCheck(string digits)
    {
        int sum = 0;
        for (int i = 0; i < digits.Length; i++) sum += (digits[digits.Length - 1 - i] - '0') * (i % 2 == 0 ? 3 : 1);
        return (10 - sum % 10) % 10;
    }

    /// <summary>EAN-13（12 位数据 + 自动校验位）或 EAN-8（7 位 + 校验位）。返回元素宽度与完整内容。</summary>
    public static double[] EanWidths(string data, out string full)
    {
        full = data + EanCheck(data);
        bool ean13 = full.Length == 13;
        string parity = ean13 ? EanParity[full[0] - '0'] : "OOOO";
        var body = ean13 ? full.Substring(1) : full;
        int side = body.Length / 2;
        var widths = new List<double> { 1, 1, 1 };
        for (int i = 0; i < side; i++)
        {
            var pattern = EanLeftOdd[body[i] - '0'];
            if (parity[i] == 'E') pattern = new string(pattern.Reverse().ToArray());
            widths.AddRange(pattern.Select(c => (double)(c - '0')));
        }
        widths.AddRange(new double[] { 1, 1, 1, 1, 1 });
        for (int i = side; i < body.Length; i++) widths.AddRange(EanLeftOdd[body[i] - '0'].Select(c => (double)(c - '0')));
        widths.AddRange(new double[] { 1, 1, 1 });
        // 左侧数字以空开始：起始符 (条空条) 后接空，交替不变。
        return widths.ToArray();
    }

    private const string Code39Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ-. $/+%*";
    private static readonly string[] Code39 =
    {
        "nnnwwnwnn", "wnnwnnnnw", "nnwwnnnnw", "wnwwnnnnn", "nnnwwnnnw", "wnnwwnnnn", "nnwwwnnnn", "nnnwnnwnw", "wnnwnnwnn", "nnwwnnwnn",
        "wnnnnwnnw", "nnwnnwnnw", "wnwnnwnnn", "nnnnwwnnw", "wnnnwwnnn", "nnwnwwnnn", "nnnnnwwnw", "wnnnnwwnn", "nnwnnwwnn", "nnnnwwwnn",
        "wnnnnnnww", "nnwnnnnww", "wnwnnnnwn", "nnnnwnnww", "wnnnwnnwn", "nnwnwnnwn", "nnnnnnwww", "wnnnnnwwn", "nnwnnnwwn", "nnnnwnwwn",
        "wwnnnnnnw", "nwwnnnnnw", "wwwnnnnnn", "nwnnwnnnw", "wwnnwnnnn", "nwwnwnnnn", "nwnnnnwnw", "wwnnnnwnn", "nwwnnnwnn", "nwnwnwnnn",
        "nwnwnnnwn", "nwnnnwnwn", "nnnwnwnwn", "nwnnwnwnn",
    };

    /// <summary>Code 39（自动加起止符 *，宽窄比 ratio）。</summary>
    public static double[] Code39Widths(string text, double ratio = 2.5)
    {
        var widths = new List<double>();
        foreach (char c in "*" + text + "*")
        {
            if (widths.Count > 0) widths.Add(1);
            widths.AddRange(Code39[Code39Alphabet.IndexOf(c)].Select(e => e == 'w' ? ratio : 1));
        }
        return widths.ToArray();
    }

    private const string Code93Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ-. $/+%abcd*";

    /// <summary>Code 93 条空模块宽度（AIM USS Code 93 字符表；a..d 为 ($)(%)(/)(+)）。</summary>
    private static readonly string[] Code93 =
    {
        "131112", "111213", "111312", "111411", "121113", "121212", "121311", "111114", "131211", "141111",
        "211113", "211212", "211311", "221112", "221211", "231111", "112113", "112212", "112311", "122112",
        "132111", "111123", "111222", "111321", "121122", "131121", "212112", "212211", "211122", "211221",
        "221121", "222111", "112122", "112221", "122121", "123111", "121131", "311112", "311211", "321111",
        "112131", "113121", "211131", "121221", "312111", "311121", "122211", "111141",
    };

    /// <summary>Code 93：text 按 Code93Alphabet 的字符给出（全 ASCII 用 a..d 加字母），自动加 C、K 校验与起止符、终止条。</summary>
    public static double[] Code93Widths(string text)
    {
        var values = text.Select(c => Code93Alphabet.IndexOf(c)).ToList();
        foreach (int max in new[] { 20, 15 })
        {
            int sum = 0, weight = 1;
            for (int i = values.Count - 1; i >= 0; i--) { sum += weight * values[i]; if (++weight > max) weight = 1; }
            values.Add(sum % 47);
        }
        var widths = new List<double>();
        foreach (int v in new[] { 47 }.Concat(values).Concat(new[] { 47 }))
            widths.AddRange(Code93[v].Select(c => (double)(c - '0')));
        widths.Add(1);
        return widths.ToArray();
    }

    private static readonly string[] Itf = { "nnwwn", "wnnnw", "nwnnw", "wwnnn", "nnwnw", "wnwnn", "nwwnn", "nnnww", "wnnwn", "nwnwn" };

    /// <summary>ITF（偶数位，宽窄比 ratio）。</summary>
    public static double[] ItfWidths(string digits, double ratio = 2.5)
    {
        var widths = new List<double> { 1, 1, 1, 1 };
        for (int i = 0; i < digits.Length; i += 2)
        {
            string bars = Itf[digits[i] - '0'], spaces = Itf[digits[i + 1] - '0'];
            for (int j = 0; j < 5; j++) { widths.Add(bars[j] == 'w' ? ratio : 1); widths.Add(spaces[j] == 'w' ? ratio : 1); }
        }
        widths.AddRange(new[] { ratio, 1, 1 });
        return widths.ToArray();
    }

    /// <summary>一个待渲染的码：元素宽度（模块）、中心、模块像素宽、条高、角度（度，扫描方向从 +X 顺时针，图像 Y 向下）。</summary>
    public sealed class Symbol
    {
        public Symbol(double[] widths, double centerX, double centerY, double module, double barHeight, double angleDegrees = 0)
        {
            Widths = widths; CenterX = centerX; CenterY = centerY; Module = module; BarHeight = barHeight; Angle = angleDegrees;
            Modules = widths.Sum();
            var edges = new List<(double, double)>();
            double s = 0;
            for (int i = 0; i < widths.Length; i++) { if (i % 2 == 0) edges.Add((s, s + widths[i])); s += widths[i]; }
            Bars = edges.ToArray();
        }

        public double[] Widths { get; }
        public double CenterX { get; }
        public double CenterY { get; }
        public double Module { get; }
        public double BarHeight { get; }
        public double Angle { get; }
        public double Modules { get; }
        public (double From, double To)[] Bars { get; }

        public bool Inside(double x, double y)
        {
            double a = Angle * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a);
            double dx = x - CenterX, dy = y - CenterY;
            double along = (dx * c + dy * s) / Module + Modules / 2, across = -dx * s + dy * c;
            if (Math.Abs(across) > BarHeight / 2 || along < 0 || along >= Modules) return false;
            foreach (var bar in Bars) if (along >= bar.From && along < bar.To) return true;
            return false;
        }
    }

    /// <summary>渲染若干码（背景 background、条 foreground）。</summary>
    public static IImageSource Image(int width, int height, IReadOnlyList<Symbol> symbols, int background = 240, int foreground = 20) =>
        ConformanceImages.Shape(width, height, background, foreground, (x, y) => symbols.Any(s => s.Inside(x, y)));
}
