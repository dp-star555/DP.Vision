using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace DP.Vision.Algorithms;

/// <summary>Data Matrix ECC 200 的一种符号尺寸（ISO/IEC 16022 表 7）。</summary>
public sealed class DataMatrixSymbolSize
{
    internal DataMatrixSymbolSize(int rows, int columns, int regionRows, int regionColumns, int dataCodewords, int eccCodewords, int blocks)
    {
        Rows = rows; Columns = columns; RegionRows = regionRows; RegionColumns = regionColumns;
        DataCodewords = dataCodewords; EccCodewords = eccCodewords; Blocks = blocks;
    }

    /// <summary>符号总行数（含寻边图形）。</summary>
    public int Rows { get; }
    /// <summary>符号总列数（含寻边图形）。</summary>
    public int Columns { get; }
    /// <summary>每个数据区的行数（不含寻边图形）。</summary>
    public int RegionRows { get; }
    /// <summary>每个数据区的列数（不含寻边图形）。</summary>
    public int RegionColumns { get; }
    /// <summary>数据码字数。</summary>
    public int DataCodewords { get; }
    /// <summary>纠错码字总数。</summary>
    public int EccCodewords { get; }
    /// <summary>交织块数。</summary>
    public int Blocks { get; }
    /// <summary>垂直方向的数据区个数。</summary>
    public int VerticalRegions => (Rows - 2 * (Rows / (RegionRows + 2))) / RegionRows;
    /// <summary>水平方向的数据区个数。</summary>
    public int HorizontalRegions => (Columns - 2 * (Columns / (RegionColumns + 2))) / RegionColumns;
}

/// <summary>
/// Data Matrix ECC 200 解码规则（ISO/IEC 16022）：码字布放、Reed-Solomon 纠错与数据编码（ASCII、C40、Text、X12、EDIFACT、Base 256）。
/// 与引擎无关：引擎只负责定位符号并按模块取样，给出含寻边图形的模块矩阵，解码规则在此统一。
/// </summary>
public static class DataMatrixDecoder
{
    /// <summary>中立码制名称。</summary>
    public const string Format = "DATA_MATRIX";

    /// <summary>全部 ECC 200 符号尺寸（24 种正方形 + 6 种长方形）。</summary>
    public static IReadOnlyList<DataMatrixSymbolSize> Sizes { get; } = Array.AsReadOnly(new[]
    {
        new DataMatrixSymbolSize(10, 10, 8, 8, 3, 5, 1),
        new DataMatrixSymbolSize(12, 12, 10, 10, 5, 7, 1),
        new DataMatrixSymbolSize(14, 14, 12, 12, 8, 10, 1),
        new DataMatrixSymbolSize(16, 16, 14, 14, 12, 12, 1),
        new DataMatrixSymbolSize(18, 18, 16, 16, 18, 14, 1),
        new DataMatrixSymbolSize(20, 20, 18, 18, 22, 18, 1),
        new DataMatrixSymbolSize(22, 22, 20, 20, 30, 20, 1),
        new DataMatrixSymbolSize(24, 24, 22, 22, 36, 24, 1),
        new DataMatrixSymbolSize(26, 26, 24, 24, 44, 28, 1),
        new DataMatrixSymbolSize(32, 32, 14, 14, 62, 36, 1),
        new DataMatrixSymbolSize(36, 36, 16, 16, 86, 42, 1),
        new DataMatrixSymbolSize(40, 40, 18, 18, 114, 48, 1),
        new DataMatrixSymbolSize(44, 44, 20, 20, 144, 56, 1),
        new DataMatrixSymbolSize(48, 48, 22, 22, 174, 68, 1),
        new DataMatrixSymbolSize(52, 52, 24, 24, 204, 84, 2),
        new DataMatrixSymbolSize(64, 64, 14, 14, 280, 112, 2),
        new DataMatrixSymbolSize(72, 72, 16, 16, 368, 144, 4),
        new DataMatrixSymbolSize(80, 80, 18, 18, 456, 192, 4),
        new DataMatrixSymbolSize(88, 88, 20, 20, 576, 224, 4),
        new DataMatrixSymbolSize(96, 96, 22, 22, 696, 272, 4),
        new DataMatrixSymbolSize(104, 104, 24, 24, 816, 336, 6),
        new DataMatrixSymbolSize(120, 120, 18, 18, 1050, 408, 6),
        new DataMatrixSymbolSize(132, 132, 20, 20, 1304, 496, 8),
        new DataMatrixSymbolSize(144, 144, 22, 22, 1558, 620, 10),
        new DataMatrixSymbolSize(8, 18, 6, 16, 5, 7, 1),
        new DataMatrixSymbolSize(8, 32, 6, 14, 10, 11, 1),
        new DataMatrixSymbolSize(12, 26, 10, 24, 16, 14, 1),
        new DataMatrixSymbolSize(12, 36, 10, 16, 22, 18, 1),
        new DataMatrixSymbolSize(16, 36, 14, 16, 32, 24, 1),
        new DataMatrixSymbolSize(16, 48, 14, 22, 49, 28, 1),
    });

    /// <summary>按行列数找符号尺寸；不存在时返回 null。</summary>
    public static DataMatrixSymbolSize? Size(int rows, int columns) =>
        Sizes.FirstOrDefault(s => s.Rows == rows && s.Columns == columns);

    /// <summary>
    /// 解码一个模块矩阵（行优先，true 为深色，按标准方向：寻边 L 在左边和下边）。
    /// 寻边图形不参与判定（取样时已用来定向）；纠错失败或数据非法时返回 null。
    /// </summary>
    /// <param name="modules">rows×columns 模块。</param>
    /// <param name="rows">行数。</param>
    /// <param name="columns">列数。</param>
    /// <param name="correctedErrors">纠正的码字数。</param>
    /// <returns>解码内容；失败为 null。</returns>
    public static string? Decode(IReadOnlyList<bool> modules, int rows, int columns, out int correctedErrors)
    {
        correctedErrors = 0;
        if (modules == null) throw new ArgumentNullException(nameof(modules));
        if (modules.Count != rows * columns) throw new ArgumentException("模块数与行列数不符。", nameof(modules));
        var size = Size(rows, columns);
        if (size == null) return null;
        var codewords = ReadCodewords(modules, size, out _);
        if (codewords == null) return null;
        var corrected = Correct(codewords, size, out var blocks);
        if (corrected == null) return null;
        correctedErrors = blocks.Sum(b => b.Corrected);
        return DecodeData(corrected.Take(size.DataCodewords).ToArray());
    }

    /// <summary>
    /// 解码并给出 ISO/IEC 15415 分级所需的结构：纠错后重新布放的标准模块图、码字位置、纠错块（误码保护 p = 0）、
    /// 固定图形分段（左实线 L1、下实线 L2、两侧一模块宽的静区、上/右时序及多数据区内的定位图形）。无法解码时返回 null。
    /// </summary>
    public static MatrixSymbolStructure? Analyze(IReadOnlyList<bool> modules, int rows, int columns)
    {
        if (modules == null) throw new ArgumentNullException(nameof(modules));
        if (modules.Count != rows * columns) throw new ArgumentException("模块数与行列数不符。", nameof(modules));
        var size = Size(rows, columns);
        if (size == null) return null;
        var codewords = ReadCodewords(modules, size, out var positions);
        if (codewords == null) return null;
        var corrected = Correct(codewords, size, out var blocks);
        if (corrected == null || DecodeData(corrected.Take(size.DataCodewords).ToArray()) == null) return null;
        var ideal = modules.ToArray();
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < columns; c++)
                if (FixedPattern(size, r, c) is { } dark) ideal[r * columns + c] = dark;
        for (int k = 0; k < positions.Count; k++)
            for (int bit = 0; bit < 8; bit++) ideal[positions[k][bit]] = (corrected[k] >> (7 - bit) & 1) == 1;
        int ecc = size.EccCodewords / size.Blocks;
        var segments = new List<MatrixPatternSegment>
        {
            new("L1", Enumerable.Range(0, rows).Select(r => new MatrixModule(r, 0, true)), false),
            new("L2", Enumerable.Range(0, columns).Select(c => new MatrixModule(rows - 1, c, true)), false),
            new("QZL1", Enumerable.Range(-1, rows + 1).Select(r => new MatrixModule(r, -1, false)), false),
            new("QZL2", Enumerable.Range(-1, columns + 2).Select(c => new MatrixModule(rows, c, false)), false),
            new("clock", Enumerable.Range(0, columns).Select(c => new MatrixModule(0, c, (c & 1) == 0))
                .Concat(Enumerable.Range(1, rows - 2).Select(r => new MatrixModule(r, columns - 1, (r & 1) == 1))), false),
        };
        // 多数据区：内部的实线与时序（定位图形）。
        var alignment = new List<MatrixModule>();
        for (int r = 1; r < rows - 1; r++)
            for (int c = 1; c < columns - 1; c++)
                if (FixedPattern(size, r, c) is { } dark) alignment.Add(new MatrixModule(r, c, dark));
        if (alignment.Count > 0) segments.Add(new MatrixPatternSegment("alignment", alignment, false));
        return new MatrixSymbolStructure(Format, rows, columns, ideal, positions,
            blocks.Select(b => new MatrixCodeBlock(b.Codewords, ecc, 0, b.Corrected)), segments);
    }

    /// <summary>
    /// 固定图形（寻边 L 与定位时序，按数据区逐块）在某模块的标准值：true 深、false 浅；数据模块返回 null。
    /// 每个数据区左列与下行实线为深，上行从左起深浅交替，右列从下起深浅交替。
    /// </summary>
    public static bool? FixedPattern(DataMatrixSymbolSize size, int row, int column)
    {
        if (size == null) throw new ArgumentNullException(nameof(size));
        if (row < 0 || row >= size.Rows || column < 0 || column >= size.Columns) throw new ArgumentOutOfRangeException(row < 0 || row >= size.Rows ? nameof(row) : nameof(column));
        int localRow = row % (size.RegionRows + 2), localColumn = column % (size.RegionColumns + 2);
        if (localRow == size.RegionRows + 1 || localColumn == 0) return true;
        if (localRow == 0) return (column & 1) == 0;
        if (localColumn == size.RegionColumns + 1) return (row & 1) == 1;
        return null;
    }

    #region 码字布放（ISO/IEC 16022 附录 F）

    /// <summary>去掉寻边图形得到映射矩阵，再按"犹他"形状取出全部码字。</summary>
    internal static byte[]? ReadCodewords(IReadOnlyList<bool> modules, DataMatrixSymbolSize size, out List<int[]> positions)
    {
        positions = new List<int[]>();
        int vertical = size.VerticalRegions, horizontal = size.HorizontalRegions;
        int mappingRows = vertical * size.RegionRows, mappingColumns = horizontal * size.RegionColumns;
        var mapping = new bool[mappingRows, mappingColumns];
        for (int r = 0; r < mappingRows; r++)
        {
            int symbolRow = r / size.RegionRows * (size.RegionRows + 2) + r % size.RegionRows + 1;
            for (int c = 0; c < mappingColumns; c++)
            {
                int symbolColumn = c / size.RegionColumns * (size.RegionColumns + 2) + c % size.RegionColumns + 1;
                mapping[r, c] = modules[symbolRow * size.Columns + symbolColumn];
            }
        }
        var reader = new PlacementReader(mapping, mappingRows, mappingColumns);
        var result = reader.ReadAll(size.DataCodewords + size.EccCodewords);
        // 映射矩阵位置换回符号模块序号。
        foreach (var cells in reader.Positions)
            positions.Add(cells.Select(p =>
                (p.Row / size.RegionRows * (size.RegionRows + 2) + p.Row % size.RegionRows + 1) * size.Columns
                + p.Column / size.RegionColumns * (size.RegionColumns + 2) + p.Column % size.RegionColumns + 1).ToArray());
        return result;
    }

    private sealed class PlacementReader
    {
        private readonly bool[,] _mapping;
        private readonly bool[,] _read;
        private readonly int _rows, _columns;

        private (int Row, int Column)[] _last = Array.Empty<(int, int)>();

        /// <summary>每个码字的 8 个映射矩阵位置（高位在前）。</summary>
        public List<(int Row, int Column)[]> Positions { get; } = new();

        public PlacementReader(bool[,] mapping, int rows, int columns)
        {
            _mapping = mapping; _rows = rows; _columns = columns; _read = new bool[rows, columns];
        }

        public byte[]? ReadAll(int total)
        {
            var result = new byte[total];
            int offset = 0, row = 4, column = 0;
            bool c1 = false, c2 = false, c3 = false, c4 = false;
            do
            {
                if (row == _rows && column == 0 && !c1)
                {
                    if (!Put(result, ref offset, Corner1())) return null;
                    row -= 2; column += 2; c1 = true;
                }
                else if (row == _rows - 2 && column == 0 && (_columns & 3) != 0 && !c2)
                {
                    if (!Put(result, ref offset, Corner2())) return null;
                    row -= 2; column += 2; c2 = true;
                }
                else if (row == _rows + 4 && column == 2 && (_columns & 7) == 0 && !c3)
                {
                    if (!Put(result, ref offset, Corner3())) return null;
                    row -= 2; column += 2; c3 = true;
                }
                else if (row == _rows - 2 && column == 0 && (_columns & 7) == 4 && !c4)
                {
                    if (!Put(result, ref offset, Corner4())) return null;
                    row -= 2; column += 2; c4 = true;
                }
                else
                {
                    do
                    {
                        if (row < _rows && column >= 0 && !_read[row, column] && !Put(result, ref offset, Utah(row, column))) return null;
                        row -= 2; column += 2;
                    } while (row >= 0 && column < _columns);
                    row += 1; column += 3;
                    do
                    {
                        if (row >= 0 && column < _columns && !_read[row, column] && !Put(result, ref offset, Utah(row, column))) return null;
                        row += 2; column -= 2;
                    } while (row < _rows && column >= 0);
                    row += 3; column += 1;
                }
            } while (row < _rows || column < _columns);
            return offset == total ? result : null;
        }

        private bool Put(byte[] result, ref int offset, int value)
        {
            if (offset >= result.Length) return false;
            result[offset++] = (byte)value;
            Positions.Add(_last);
            return true;
        }

        private (int Row, int Column) Module(int row, int column)
        {
            if (row < 0) { row += _rows; column += 4 - ((_rows + 4) & 7); }
            if (column < 0) { column += _columns; row += 4 - ((_columns + 4) & 7); }
            if (row >= _rows) row -= _rows;
            _read[row, column] = true;
            return (row, column);
        }

        private int Bits(params (int Row, int Column)[] cells)
        {
            int value = 0;
            _last = new (int, int)[cells.Length];
            for (int i = 0; i < cells.Length; i++)
            {
                var cell = Module(cells[i].Row, cells[i].Column);
                _last[i] = cell;
                value = value << 1 | (_mapping[cell.Row, cell.Column] ? 1 : 0);
            }
            return value;
        }

        private int Utah(int r, int c) => Bits((r - 2, c - 2), (r - 2, c - 1), (r - 1, c - 2), (r - 1, c - 1), (r - 1, c), (r, c - 2), (r, c - 1), (r, c));

        private int Corner1() => Bits((_rows - 1, 0), (_rows - 1, 1), (_rows - 1, 2), (0, _columns - 2), (0, _columns - 1), (1, _columns - 1), (2, _columns - 1), (3, _columns - 1));

        private int Corner2() => Bits((_rows - 3, 0), (_rows - 2, 0), (_rows - 1, 0), (0, _columns - 4), (0, _columns - 3), (0, _columns - 2), (0, _columns - 1), (1, _columns - 1));

        private int Corner3() => Bits((_rows - 1, 0), (_rows - 1, _columns - 1), (0, _columns - 3), (0, _columns - 2), (0, _columns - 1), (1, _columns - 3), (1, _columns - 2), (1, _columns - 1));

        private int Corner4() => Bits((_rows - 3, 0), (_rows - 2, 0), (_rows - 1, 0), (0, _columns - 2), (0, _columns - 1), (1, _columns - 1), (2, _columns - 1), (3, _columns - 1));
    }

    #endregion

    #region 纠错（Reed-Solomon，GF(256) 本原多项式 0x12D，根 α¹..αⁿ）

    /// <summary>按块拆分交织的码字逐块纠错；返回纠错后的全部码字（数据 + 纠错）与各块的码字序号和纠正数，无法纠正时返回 null。</summary>
    private static byte[]? Correct(byte[] codewords, DataMatrixSymbolSize size, out List<(int[] Codewords, int Corrected)> blocks)
    {
        // 144×144 的纠错码字交织存在两种实现（标准表格与常见编码器相差两块的轮转），两种都试，靠伴随式区分。
        foreach (int rotation in size.Rows == 144 ? new[] { 0, 2 } : new[] { 0 })
        {
            var fixedCodewords = CorrectInterleaved(codewords, size, rotation, out blocks);
            if (fixedCodewords != null) return fixedCodewords;
        }
        blocks = new List<(int[], int)>();
        return null;
    }

    private static byte[]? CorrectInterleaved(byte[] codewords, DataMatrixSymbolSize size, int rotation, out List<(int[] Codewords, int Corrected)> blocks)
    {
        blocks = new List<(int[], int)>();
        int count = size.Blocks, eccPerBlock = size.EccCodewords / count;
        var result = (byte[])codewords.Clone();
        // 144×144：前 8 块 156 个数据码字，后 2 块 155 个。
        for (int b = 0; b < count; b++)
        {
            var indexes = new List<int>();
            for (int i = b; i < size.DataCodewords; i += count) indexes.Add(i);
            for (int i = 0; i < eccPerBlock; i++) indexes.Add(size.DataCodewords + (b + rotation) % count + i * count);
            var block = indexes.Select(i => (int)codewords[i]).ToArray();
            int fixedCount = ReedSolomon.DataMatrix.Correct(block, eccPerBlock);
            if (fixedCount < 0) return null;
            for (int i = 0; i < indexes.Count; i++) result[indexes[i]] = (byte)block[i];
            blocks.Add((indexes.ToArray(), fixedCount));
        }
        return result;
    }

    #endregion

    #region 数据编码

    private enum Mode { Ascii, C40, Text, X12, Edifact, Base256, Done }

    private const string C40Shift2 = "!\"#$%&'()*+,-./:;<=>?@[\\]^_";

    /// <summary>按 ISO/IEC 16022 5.2 把数据码字翻译成文本；FNC1 输出 GS（0x1D），结构追加与 ECI 不支持时返回 null。</summary>
    internal static string? DecodeData(byte[] data)
    {
        var text = new StringBuilder();
        var mode = Mode.Ascii;
        int i = 0;
        bool upperShift = false;
        string trailer = "";
        while (i < data.Length && mode != Mode.Done)
        {
            switch (mode)
            {
                case Mode.Ascii:
                {
                    int c = data[i++];
                    if (c == 0) return null;
                    if (c <= 128) { text.Append((char)(c - 1 + (upperShift ? 128 : 0))); upperShift = false; }
                    else if (c == 129) mode = Mode.Done; // 填充
                    else if (c <= 229) { int v = c - 130; text.Append((char)('0' + v / 10)).Append((char)('0' + v % 10)); }
                    else if (c == 230) mode = Mode.C40;
                    else if (c == 231) mode = Mode.Base256;
                    else if (c == 232) text.Append('\u001d');
                    else if (c == 233) return null; // 结构追加
                    else if (c == 234) { } // 读码器编程，忽略
                    else if (c == 235) upperShift = true;
                    else if (c == 236) { text.Append("[)>\u001e05\u001d"); trailer = "\u001e\u0004" + trailer; }
                    else if (c == 237) { text.Append("[)>\u001e06\u001d"); trailer = "\u001e\u0004" + trailer; }
                    else if (c == 238) mode = Mode.X12;
                    else if (c == 239) mode = Mode.Text;
                    else if (c == 240) mode = Mode.Edifact;
                    else if (c == 241)
                    {
                        // ECI：跳过 1~3 个码字的指派号，内容仍按字节输出。
                        if (i >= data.Length) return null;
                        int first = data[i++];
                        int extra = first <= 127 ? 0 : first <= 191 ? 1 : 2;
                        if (i + extra > data.Length) return null;
                        i += extra;
                    }
                    else return null; // 非法值
                    break;
                }
                case Mode.C40:
                case Mode.Text:
                {
                    if (!DecodeC40Text(data, ref i, mode == Mode.Text, text, ref upperShift)) return null;
                    mode = Mode.Ascii;
                    break;
                }
                case Mode.X12:
                {
                    if (!DecodeX12(data, ref i, text)) return null;
                    mode = Mode.Ascii;
                    break;
                }
                case Mode.Edifact:
                {
                    if (!DecodeEdifact(data, ref i, text)) return null;
                    mode = Mode.Ascii;
                    break;
                }
                case Mode.Base256:
                {
                    if (!DecodeBase256(data, ref i, text)) return null;
                    mode = Mode.Ascii;
                    break;
                }
            }
        }
        return text.Append(trailer).ToString();
    }

    private static bool DecodeC40Text(byte[] data, ref int i, bool textMode, StringBuilder text, ref bool upperShift)
    {
        int shift = 0;
        while (i < data.Length)
        {
            if (data[i] == 254) { i++; return true; } // 回到 ASCII
            if (i + 1 >= data.Length) return true; // 剩一个码字：按 ASCII 处理
            int value = data[i] * 256 + data[i + 1] - 1;
            i += 2;
            int[] cs = { value / 1600, value / 40 % 40, value % 40 };
            foreach (int c in cs)
            {
                char? output = null;
                switch (shift)
                {
                    case 0:
                        if (c < 3) { shift = c + 1; continue; }
                        if (c == 3) output = ' ';
                        else if (c < 14) output = (char)('0' + c - 4);
                        else output = textMode ? (char)('a' + c - 14) : (char)('A' + c - 14);
                        break;
                    case 1:
                        output = (char)c;
                        break;
                    case 2:
                        if (c < 27) output = C40Shift2[c];
                        else if (c == 27) output = '\u001d';
                        else if (c == 30) { upperShift = true; shift = 0; continue; }
                        else return false;
                        break;
                    default:
                        if (textMode)
                        {
                            if (c == 0) output = '`';
                            else if (c < 27) output = (char)('A' + c - 1);
                            else if (c < 32) output = (char)('{' + c - 27);
                            else return false;
                        }
                        else
                        {
                            if (c < 32) output = (char)('`' + c);
                            else return false;
                        }
                        break;
                }
                shift = 0;
                char ch = output!.Value;
                if (upperShift) { ch = (char)(ch + 128); upperShift = false; }
                text.Append(ch);
            }
        }
        return true;
    }

    private static bool DecodeX12(byte[] data, ref int i, StringBuilder text)
    {
        while (i < data.Length)
        {
            if (data[i] == 254) { i++; return true; }
            if (i + 1 >= data.Length) return true;
            int value = data[i] * 256 + data[i + 1] - 1;
            i += 2;
            foreach (int c in new[] { value / 1600, value / 40 % 40, value % 40 })
            {
                if (c == 0) text.Append('\r');
                else if (c == 1) text.Append('*');
                else if (c == 2) text.Append('>');
                else if (c == 3) text.Append(' ');
                else if (c < 14) text.Append((char)('0' + c - 4));
                else if (c < 40) text.Append((char)('A' + c - 14));
                else return false;
            }
        }
        return true;
    }

    private static bool DecodeEdifact(byte[] data, ref int i, StringBuilder text)
    {
        while (i + 2 < data.Length)
        {
            int packed = data[i] << 16 | data[i + 1] << 8 | data[i + 2];
            int start = i;
            i += 3;
            for (int k = 0; k < 4; k++)
            {
                int v = packed >> (18 - 6 * k) & 0x3F;
                if (v == 0x1F)
                {
                    // 回到 ASCII：从下一个字节边界继续，当前字节剩余的位丢弃。
                    i = start + (6 * (k + 1) + 7) / 8;
                    return true;
                }
                text.Append((char)((v & 0x20) == 0 ? v | 0x40 : v));
            }
        }
        // 不足 3 个码字时剩余按 ASCII。
        return true;
    }

    private static bool DecodeBase256(byte[] data, ref int i, StringBuilder text)
    {
        int Unrandomize(int index) { int r = (149 * (index + 1)) % 255 + 1; int v = data[index] - r; return v >= 0 ? v : v + 256; }
        if (i >= data.Length) return false;
        int length = Unrandomize(i++);
        if (length == 0) length = data.Length - i;
        else if (length >= 250)
        {
            if (i >= data.Length) return false;
            length = 250 * (length - 249) + Unrandomize(i++);
        }
        if (length < 0 || i + length > data.Length) return false;
        var bytes = new byte[length];
        for (int k = 0; k < length; k++) bytes[k] = (byte)Unrandomize(i++);
        // 字节按 ISO-8859-1 输出，与其他读码实现一致。
        foreach (byte b in bytes) text.Append((char)b);
        return true;
    }

    #endregion
}
