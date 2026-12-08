using System;
using System.Globalization;
using System.IO;

namespace DP.Vision;

/// <summary>文本点云的数值解析：invariant 格式，接受 nan/inf（不区分大小写，net48 与 net8 行为一致）。</summary>
internal static class TextNumber
{
    public static bool TryParse(string text, out double value)
    {
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return true;
        var t = text.Trim().ToLowerInvariant();
        if (t == "nan" || t == "-nan" || t == "+nan") { value = double.NaN; return true; }
        if (t == "inf" || t == "+inf" || t == "infinity") { value = double.PositiveInfinity; return true; }
        if (t == "-inf" || t == "-infinity") { value = double.NegativeInfinity; return true; }
        return false;
    }

    public static double Parse(string text)
        => TryParse(text, out var v) ? v : throw new InvalidDataException("无法解析数值：" + text);
}
