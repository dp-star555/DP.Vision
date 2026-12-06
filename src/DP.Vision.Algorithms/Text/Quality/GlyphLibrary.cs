using System;
using System.Globalization;
using System.IO;

namespace DP.Vision.Algorithms;

/// <summary>
/// 字符参考图库的文件命名规则（OCV 字符验证用），与引擎和存储无关：
/// 文件名（不含扩展名）是单个字符即为该字符的参考，如 <c>A.png</c>、<c>7.bmp</c>；
/// 也可写成 Unicode 码位 <c>U+0061</c>（可带后缀说明，如 <c>U+0061 小写a.png</c>），用于文件名不允许的字符（<c>/ \ : * ? " &lt; &gt; |</c>）
/// 和需要区分大小写的字母（Windows 文件名不区分大小写，<c>a.png</c> 与 <c>A.png</c> 不能并存）。
/// 同一字符出现多个文件时报错，不静默取其一。
/// </summary>
public static class GlyphLibrary
{
    /// <summary>由文件名得到字符；不符合命名规则时返回空。</summary>
    /// <param name="fileName">文件名或路径。</param>
    public static string? KeyOf(string fileName)
    {
        if (fileName == null) throw new ArgumentNullException(nameof(fileName));
        var stem = Path.GetFileNameWithoutExtension(fileName);
        if (stem.StartsWith("U+", StringComparison.OrdinalIgnoreCase))
        {
            int end = 2;
            while (end < stem.Length && Uri.IsHexDigit(stem[end])) end++;
            if (end - 2 < 4 || end - 2 > 6 || (end < stem.Length && !char.IsWhiteSpace(stem[end]) && stem[end] != '_' && stem[end] != '-')) return null;
            int code = int.Parse(stem.Substring(2, end - 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            if (code > 0x10FFFF || (code >= 0xD800 && code <= 0xDFFF) || code < 0x20) return null;
            return char.ConvertFromUtf32(code);
        }
        var info = new StringInfo(stem);
        return info.LengthInTextElements == 1 && !char.IsWhiteSpace(stem, 0) ? stem : null;
    }

    /// <summary>字符对应的推荐文件名（不含扩展名）：ASCII 数字和大写字母直接用字符本身，其余用 U+码位。</summary>
    public static string FileStemOf(string character)
    {
        if (string.IsNullOrEmpty(character)) throw new ArgumentException("需要字符。", nameof(character));
        if (character.Length == 1 && (character[0] >= '0' && character[0] <= '9' || character[0] >= 'A' && character[0] <= 'Z')) return character;
        return "U+" + char.ConvertToUtf32(character, 0).ToString("X4", CultureInfo.InvariantCulture);
    }
}
