using System;
using System.Collections.Generic;
using System.Linq;

namespace DP.Vision.Algorithms;

/// <summary>
/// QR Code（ISO/IEC 18004）码字结构：读格式信息、去掩模、按 Z 字形取码字、拆分纠错块并做 Reed-Solomon 纠错，
/// 得到 ISO/IEC 15415 分级所需的 <see cref="MatrixSymbolStructure"/>。不翻译数据内容（内容由读码器给出）。
/// </summary>
public static class QrCodeStructure
{
    /// <summary>中立码制名称。</summary>
    public const string Format = "QR_CODE";

    // 每版本 4 个纠错等级（L、M、Q、H），每级：每块纠错码字数、第一组块数、第一组每块数据码字、第二组块数、第二组每块数据码字。
    private const string BlockTable = "7,1,19,0,0,10,1,16,0,0,13,1,13,0,0,17,1,9,0,0|10,1,34,0,0,16,1,28,0,0,22,1,22,0,0,28,1,16,0,0|15,1,55,0,0,26,1,44,0,0,18,2,17,0,0,22,2,13,0,0|20,1,80,0,0,18,2,32,0,0,26,2,24,0,0,16,4,9,0,0|26,1,108,0,0,24,2,43,0,0,18,2,15,2,16,22,2,11,2,12|18,2,68,0,0,16,4,27,0,0,24,4,19,0,0,28,4,15,0,0|20,2,78,0,0,18,4,31,0,0,18,2,14,4,15,26,4,13,1,14|24,2,97,0,0,22,2,38,2,39,22,4,18,2,19,26,4,14,2,15|30,2,116,0,0,22,3,36,2,37,20,4,16,4,17,24,4,12,4,13|18,2,68,2,69,26,4,43,1,44,24,6,19,2,20,28,6,15,2,16|20,4,81,0,0,30,1,50,4,51,28,4,22,4,23,24,3,12,8,13|24,2,92,2,93,22,6,36,2,37,26,4,20,6,21,28,7,14,4,15|26,4,107,0,0,22,8,37,1,38,24,8,20,4,21,22,12,11,4,12|30,3,115,1,116,24,4,40,5,41,20,11,16,5,17,24,11,12,5,13|22,5,87,1,88,24,5,41,5,42,30,5,24,7,25,24,11,12,7,13|24,5,98,1,99,28,7,45,3,46,24,15,19,2,20,30,3,15,13,16|28,1,107,5,108,28,10,46,1,47,28,1,22,15,23,28,2,14,17,15|30,5,120,1,121,26,9,43,4,44,28,17,22,1,23,28,2,14,19,15|28,3,113,4,114,26,3,44,11,45,26,17,21,4,22,26,9,13,16,14|28,3,107,5,108,26,3,41,13,42,30,15,24,5,25,28,15,15,10,16|28,4,116,4,117,26,17,42,0,0,28,17,22,6,23,30,19,16,6,17|28,2,111,7,112,28,17,46,0,0,30,7,24,16,25,24,34,13,0,0|30,4,121,5,122,28,4,47,14,48,30,11,24,14,25,30,16,15,14,16|30,6,117,4,118,28,6,45,14,46,30,11,24,16,25,30,30,16,2,17|26,8,106,4,107,28,8,47,13,48,30,7,24,22,25,30,22,15,13,16|28,10,114,2,115,28,19,46,4,47,28,28,22,6,23,30,33,16,4,17|30,8,122,4,123,28,22,45,3,46,30,8,23,26,24,30,12,15,28,16|30,3,117,10,118,28,3,45,23,46,30,4,24,31,25,30,11,15,31,16|30,7,116,7,117,28,21,45,7,46,30,1,23,37,24,30,19,15,26,16|30,5,115,10,116,28,19,47,10,48,30,15,24,25,25,30,23,15,25,16|30,13,115,3,116,28,2,46,29,47,30,42,24,1,25,30,23,15,28,16|30,17,115,0,0,28,10,46,23,47,30,10,24,35,25,30,19,15,35,16|30,17,115,1,116,28,14,46,21,47,30,29,24,19,25,30,11,15,46,16|30,13,115,6,116,28,14,46,23,47,30,44,24,7,25,30,59,16,1,17|30,12,121,7,122,28,12,47,26,48,30,39,24,14,25,30,22,15,41,16|30,6,121,14,122,28,6,47,34,48,30,46,24,10,25,30,2,15,64,16|30,17,122,4,123,28,29,46,14,47,30,49,24,10,25,30,24,15,46,16|30,4,122,18,123,28,13,46,32,47,30,48,24,14,25,30,42,15,32,16|30,20,117,4,118,28,40,47,7,48,30,43,24,22,25,30,10,15,67,16|30,19,118,6,119,28,18,47,31,48,30,34,24,34,25,30,20,15,61,16";

    private static readonly int[][] Blocks = BlockTable.Split('|').Select(v => v.Split(',').Select(int.Parse).ToArray()).ToArray();

    /// <summary>格式信息里的纠错等级位（01=L、00=M、11=Q、10=H）到表中下标。</summary>
    private static readonly int[] LevelIndex = { 1, 0, 3, 2 };

    /// <summary>
    /// 分析一个模块矩阵（行优先，true 为深，标准方向：位置探测图形在左上、右上、左下）。格式信息不可读或纠错失败时返回 null。
    /// 镜像码须先翻正。
    /// </summary>
    public static MatrixSymbolStructure? Analyze(IReadOnlyList<bool> modules, int dimension)
    {
        if (modules == null) throw new ArgumentNullException(nameof(modules));
        if (dimension < 21 || dimension > 177 || (dimension - 21) % 4 != 0) return null;
        if (modules.Count != dimension * dimension) throw new ArgumentException("模块数与边长不符。", nameof(modules));
        int n = dimension, version = (n - 17) / 4;
        bool At(int row, int column) => modules[row * n + column];

        // 格式信息两份，取与合法码字汉明距离最小者（≤ 3）。
        int copy1 = 0, copy2 = 0;
        foreach (var (r, c) in FormatPositions1(n)) copy1 = copy1 << 1 | (At(r, c) ? 1 : 0);
        foreach (var (r, c) in FormatPositions2(n)) copy2 = copy2 << 1 | (At(r, c) ? 1 : 0);
        int format = -1, best = 4;
        for (int data = 0; data < 32; data++)
        {
            int code = FormatCode(data);
            int distance = Math.Min(BitCount(code ^ copy1), BitCount(code ^ copy2));
            if (distance < best) { best = distance; format = data; }
        }
        if (format < 0) return null;
        int level = LevelIndex[format >> 3], mask = format & 7;

        var function = FunctionMask(n, version);
        var ideal = modules.ToArray();
        var positions = new List<int[]>();
        var raw = new List<int>();
        var current = new List<int>();
        int value = 0;
        bool upward = true;
        for (int right = n - 1; right > 0; right -= 2)
        {
            if (right == 6) right--;
            for (int step = 0; step < n; step++)
            {
                int row = upward ? n - 1 - step : step;
                for (int k = 0; k < 2; k++)
                {
                    int column = right - k;
                    if (function[row * n + column]) continue;
                    value = value << 1 | ((At(row, column) ^ Masked(mask, row, column)) ? 1 : 0);
                    current.Add(row * n + column);
                    if (current.Count == 8) { raw.Add(value); positions.Add(current.ToArray()); current.Clear(); value = 0; }
                }
            }
            upward = !upward;
        }

        var table = Blocks[version - 1];
        int ecc = table[level * 5], count1 = table[level * 5 + 1], data1 = table[level * 5 + 2], count2 = table[level * 5 + 3], data2 = table[level * 5 + 4];
        int total = count1 * (data1 + ecc) + count2 * (data2 + ecc);
        if (raw.Count < total) return null;
        positions = positions.Take(total).ToList();
        int blockCount = count1 + count2;
        var indexes = Enumerable.Range(0, blockCount).Select(_ => new List<int>()).ToArray();
        int next = 0;
        for (int i = 0; i < Math.Max(data1, data2); i++)
            for (int b = 0; b < blockCount; b++)
                if (i < (b < count1 ? data1 : data2)) indexes[b].Add(next++);
        for (int i = 0; i < ecc; i++)
            for (int b = 0; b < blockCount; b++) indexes[b].Add(next++);
        var corrected = raw.Take(total).ToArray();
        var blocks = new List<MatrixCodeBlock>();
        int protection = Protection(version, level);
        foreach (var block in indexes)
        {
            var words = block.Select(i => corrected[i]).ToArray();
            int fixedCount = ReedSolomon.Qr.Correct(words, ecc);
            if (fixedCount < 0) return null;
            for (int i = 0; i < block.Count; i++) corrected[block[i]] = words[i];
            blocks.Add(new MatrixCodeBlock(block, ecc, protection, fixedCount));
        }

        // 标准模块图：数据码字按纠错后的值重新加掩模，功能图形与格式/版本信息按规范。
        for (int k = 0; k < positions.Count; k++)
            for (int bit = 0; bit < 8; bit++)
            {
                int index = positions[k][bit];
                ideal[index] = ((corrected[k] >> (7 - bit) & 1) == 1) ^ Masked(mask, index / n, index % n);
            }
        foreach (var (index, dark) in FunctionPattern(n, version)) ideal[index] = dark;
        int formatCode = FormatCode(format);
        var formatCells1 = FormatPositions1(n).ToArray(); var formatCells2 = FormatPositions2(n).ToArray();
        for (int i = 0; i < 15; i++)
        {
            bool dark = (formatCode >> (14 - i) & 1) == 1;
            ideal[formatCells1[i].Row * n + formatCells1[i].Column] = dark;
            ideal[formatCells2[i].Row * n + formatCells2[i].Column] = dark;
        }
        ideal[(n - 8) * n + 8] = true;
        if (version >= 7)
        {
            int versionCode = version << 12 | Remainder(version, 0x1F25, 12);
            int bit = 17;
            for (int j = 5; j >= 0; j--)
                for (int i = n - 9; i >= n - 11; i--, bit--)
                {
                    bool dark = (versionCode >> bit & 1) == 1;
                    ideal[j * n + i] = dark; ideal[i * n + j] = dark;
                }
        }

        var segments = new List<MatrixPatternSegment>();
        foreach (var (name, top, left) in new[] { ("finder_top_left", 0, 0), ("finder_top_right", 0, n - 7), ("finder_bottom_left", n - 7, 0) })
        {
            // 位置探测图形 7×7 及其在符号内的分隔符。
            var cells = new List<MatrixModule>();
            for (int r = top - 1; r <= top + 7; r++)
                for (int c = left - 1; c <= left + 7; c++)
                    if (r >= 0 && c >= 0 && r < n && c < n) cells.Add(new MatrixModule(r, c, FinderDark(r - top, c - left)));
            segments.Add(new MatrixPatternSegment(name, cells, true));
        }
        segments.Add(new MatrixPatternSegment("timing", Enumerable.Range(8, n - 16).Select(i => new MatrixModule(6, i, i % 2 == 0))
            .Concat(Enumerable.Range(8, n - 16).Select(i => new MatrixModule(i, 6, i % 2 == 0))), false));
        return new MatrixSymbolStructure(Format, n, n, ideal, positions, blocks, segments);
    }

    private static bool FinderDark(int r, int c) =>
        r >= 0 && r <= 6 && c >= 0 && c <= 6 && (r == 0 || r == 6 || c == 0 || c == 6 || (r >= 2 && r <= 4 && c >= 2 && c <= 4));

    /// <summary>ISO/IEC 18004 误码保护码字数 p：1-L 为 3，1-M 与 2-L 为 2，1-Q、1-H、3-L 为 1，其余 0。</summary>
    private static int Protection(int version, int level) => (version, level) switch
    {
        (1, 0) => 3,
        (1, 1) or (2, 0) => 2,
        (1, 2) or (1, 3) or (3, 0) => 1,
        _ => 0,
    };

    private static int BitCount(int v) { int c = 0; while (v != 0) { v &= v - 1; c++; } return c; }

    private static int Remainder(int data, int generator, int degree)
    {
        int v = data << degree;
        int top = 31; while (top >= 0 && (generator >> top & 1) == 0) top--;
        for (int bit = 31; bit >= top; bit--) if ((v >> bit & 1) == 1) v ^= generator << (bit - top);
        return v;
    }

    /// <summary>5 位格式数据（纠错等级 2 位 + 掩模 3 位）的 15 位格式码（BCH(15,5) 后异或 0x5412）。</summary>
    private static int FormatCode(int data) => (data << 10 | Remainder(data, 0x537, 10)) ^ 0x5412;

    /// <summary>第一份格式信息的位置（高位在前）：第 8 行左侧、第 8 列上侧。</summary>
    private static IEnumerable<(int Row, int Column)> FormatPositions1(int n)
    {
        for (int i = 0; i <= 5; i++) yield return (8, i);
        yield return (8, 7); yield return (8, 8); yield return (7, 8);
        for (int j = 5; j >= 0; j--) yield return (j, 8);
    }

    /// <summary>第二份格式信息的位置（高位在前）：第 8 列下侧、第 8 行右侧。</summary>
    private static IEnumerable<(int Row, int Column)> FormatPositions2(int n)
    {
        for (int j = n - 1; j >= n - 7; j--) yield return (j, 8);
        for (int i = n - 8; i < n; i++) yield return (8, i);
    }

    private static bool Masked(int mask, int i, int j) => mask switch
    {
        0 => (i + j) % 2 == 0,
        1 => i % 2 == 0,
        2 => j % 3 == 0,
        3 => (i + j) % 3 == 0,
        4 => (i / 2 + j / 3) % 2 == 0,
        5 => i * j % 2 + i * j % 3 == 0,
        6 => (i * j % 2 + i * j % 3) % 2 == 0,
        _ => ((i + j) % 2 + i * j % 3) % 2 == 0,
    };

    private static int[] AlignmentCenters(int version)
    {
        if (version < 2) return Array.Empty<int>();
        int n = version * 4 + 17, count = version / 7 + 2;
        int step = version == 32 ? 26 : (version * 4 + count * 2 + 1) / (count * 2 - 2) * 2;
        var centers = new int[count];
        centers[0] = 6;
        for (int i = count - 1, position = n - 7; i > 0; i--, position -= step) centers[i] = position;
        return centers;
    }

    /// <summary>位置探测图形、分隔符、时序、校正图形的标准值（不含格式与版本信息）。</summary>
    private static IEnumerable<(int Index, bool Dark)> FunctionPattern(int n, int version)
    {
        var cells = new Dictionary<int, bool>();
        foreach (var (top, left) in new[] { (0, 0), (0, n - 7), (n - 7, 0) })
            for (int r = top - 1; r <= top + 7; r++)
                for (int c = left - 1; c <= left + 7; c++)
                    if (r >= 0 && c >= 0 && r < n && c < n) cells[r * n + c] = FinderDark(r - top, c - left);
        for (int i = 8; i < n - 8; i++) { cells[6 * n + i] = i % 2 == 0; cells[i * n + 6] = i % 2 == 0; }
        var centers = AlignmentCenters(version);
        foreach (int cy in centers)
            foreach (int cx in centers)
            {
                if ((cx == 6 && cy == 6) || (cx == 6 && cy == n - 7) || (cx == n - 7 && cy == 6)) continue;
                for (int dy = -2; dy <= 2; dy++)
                    for (int dx = -2; dx <= 2; dx++)
                        cells[(cy + dy) * n + cx + dx] = Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1;
            }
        return cells.Select(kv => (kv.Key, kv.Value));
    }

    /// <summary>功能模块（不承载码字）：功能图形、格式信息区、暗模块、版本信息区。</summary>
    private static bool[] FunctionMask(int n, int version)
    {
        var mask = new bool[n * n];
        foreach (var (index, _) in FunctionPattern(n, version)) mask[index] = true;
        for (int i = 0; i < 9; i++) { mask[8 * n + i] = true; mask[i * n + 8] = true; }
        for (int i = n - 8; i < n; i++) { mask[8 * n + i] = true; mask[i * n + 8] = true; }
        if (version >= 7)
            for (int i = n - 11; i <= n - 9; i++)
                for (int j = 0; j < 6; j++) { mask[j * n + i] = true; mask[i * n + j] = true; }
        return mask;
    }
}
