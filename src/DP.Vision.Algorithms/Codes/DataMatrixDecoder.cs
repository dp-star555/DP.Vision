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
        var codewords = ReadCodewords(modules, size);
        if (codewords == null) return null;
        var data = Correct(codewords, size, out correctedErrors);
        return data == null ? null : DecodeData(data);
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
    internal static byte[]? ReadCodewords(IReadOnlyList<bool> modules, DataMatrixSymbolSize size)
    {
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
        return result;
    }

    private sealed class PlacementReader
    {
        private readonly bool[,] _mapping;
        private readonly bool[,] _read;
        private readonly int _rows, _columns;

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

        private static bool Put(byte[] result, ref int offset, int value)
        {
            if (offset >= result.Length) return false;
            result[offset++] = (byte)value;
            return true;
        }

        private bool Module(int row, int column)
        {
            if (row < 0) { row += _rows; column += 4 - ((_rows + 4) & 7); }
            if (column < 0) { column += _columns; row += 4 - ((_columns + 4) & 7); }
            if (row >= _rows) row -= _rows;
            _read[row, column] = true;
            return _mapping[row, column];
        }

        private int Bits(params (int Row, int Column)[] cells)
        {
            int value = 0;
            foreach (var (r, c) in cells) value = value << 1 | (Module(r, c) ? 1 : 0);
            return value;
        }

        private int Utah(int r, int c) => Bits((r - 2, c - 2), (r - 2, c - 1), (r - 1, c - 2), (r - 1, c - 1), (r - 1, c), (r, c - 2), (r, c - 1), (r, c));

        private int Corner1() => Bits((_rows - 1, 0), (_rows - 1, 1), (_rows - 1, 2), (0, _columns - 2), (0, _columns - 1), (1, _columns - 1), (2, _columns - 1), (3, _columns - 1));

        private int Corner2() => Bits((_rows - 3, 0), (_rows - 2, 0), (_rows - 1, 0), (0, _columns - 4), (0, _columns - 3), (0, _columns - 2), (0, _columns - 1), (1, _columns - 1));

        private int Corner3() => Bits((_rows - 1, 0), (_rows - 1, _columns - 1), (0, _columns - 3), (0, _columns - 2), (0, _columns - 1), (1, _columns - 3), (1, _columns - 2), (1, _columns - 1));

        private int Corner4() => Bits((_rows - 3, 0), (_rows - 2, 0), (_rows - 1, 0), (0, _columns - 2), (0, _columns - 1), (1, _columns - 1), (2, _columns - 1), (3, _columns - 1));
    }

    #endregion

    #region Reed-Solomon（GF(256)，本原多项式 0x12D，生成多项式根 α¹..αⁿ）

    private static readonly int[] Exp = new int[512];
    private static readonly int[] Log = new int[256];

    static DataMatrixDecoder()
    {
        int x = 1;
        for (int i = 0; i < 255; i++)
        {
            Exp[i] = x; Log[x] = i;
            x <<= 1;
            if (x >= 256) x ^= 0x12D;
        }
        for (int i = 255; i < 512; i++) Exp[i] = Exp[i - 255];
    }

    private static int Mul(int a, int b) => a == 0 || b == 0 ? 0 : Exp[Log[a] + Log[b]];

    private static int Div(int a, int b) => a == 0 ? 0 : Exp[(Log[a] - Log[b] + 255) % 255];

    /// <summary>按块拆分交织的码字，逐块纠错，再拼回数据码字。</summary>
    private static byte[]? Correct(byte[] codewords, DataMatrixSymbolSize size, out int corrected)
    {
        corrected = 0;
        // 144×144 的纠错码字交织存在两种实现（标准表格与常见编码器相差两块的轮转），两种都试，靠伴随式区分。
        foreach (int rotation in size.Rows == 144 ? new[] { 0, 2 } : new[] { 0 })
        {
            var data = CorrectInterleaved(codewords, size, rotation, out corrected);
            if (data != null) return data;
        }
        return null;
    }

    private static byte[]? CorrectInterleaved(byte[] codewords, DataMatrixSymbolSize size, int rotation, out int corrected)
    {
        corrected = 0;
        int blocks = size.Blocks, eccPerBlock = size.EccCodewords / blocks;
        var data = new byte[size.DataCodewords];
        // 144×144：前 8 块 156 个数据码字，后 2 块 155 个。
        for (int b = 0; b < blocks; b++)
        {
            var dataIndexes = new List<int>();
            for (int i = b; i < size.DataCodewords; i += blocks) dataIndexes.Add(i);
            var block = new int[dataIndexes.Count + eccPerBlock];
            for (int i = 0; i < dataIndexes.Count; i++) block[i] = codewords[dataIndexes[i]];
            for (int i = 0; i < eccPerBlock; i++) block[dataIndexes.Count + i] = codewords[size.DataCodewords + (b + rotation) % blocks + i * blocks];
            int fixedCount = CorrectBlock(block, eccPerBlock);
            if (fixedCount < 0) return null;
            corrected += fixedCount;
            for (int i = 0; i < dataIndexes.Count; i++) data[dataIndexes[i]] = (byte)block[i];
        }
        return data;
    }

    /// <summary>Berlekamp-Massey + Chien + Forney；返回纠正的码字数，无法纠正时返回 -1。码字顺序为最高次在前。</summary>
    private static int CorrectBlock(int[] block, int ecc)
    {
        int n = block.Length;
        var syndromes = new int[ecc];
        bool clean = true;
        for (int j = 0; j < ecc; j++)
        {
            int s = 0, root = Exp[j + 1];
            foreach (int c in block) s = Mul(s, root) ^ c;
            syndromes[j] = s;
            if (s != 0) clean = false;
        }
        if (clean) return 0;

        // Berlekamp-Massey：求错误位置多项式 Λ（低次在前）。
        var lambda = new int[ecc + 1]; lambda[0] = 1;
        var previous = new int[ecc + 1]; previous[0] = 1;
        int length = 0, shift = 1, lastDiscrepancy = 1;
        for (int k = 0; k < ecc; k++)
        {
            int d = syndromes[k];
            for (int i = 1; i <= length; i++) d ^= Mul(lambda[i], syndromes[k - i]);
            if (d == 0) { shift++; continue; }
            var copy = (int[])lambda.Clone();
            int factor = Div(d, lastDiscrepancy);
            for (int i = 0; i + shift <= ecc; i++) lambda[i + shift] ^= Mul(factor, previous[i]);
            if (2 * length <= k)
            {
                length = k + 1 - length; previous = copy; lastDiscrepancy = d; shift = 1;
            }
            else shift++;
        }
        if (length == 0 || 2 * length > ecc) return -1;

        // Chien 搜索：码字位置 p（自末尾起第 e 个，e = n-1-p）对应 X = α^e。
        var positions = new List<int>();
        for (int e = 0; e < n; e++)
        {
            int inverse = Exp[(255 - e) % 255], value = 0;
            for (int i = length; i >= 0; i--) value = Mul(value, inverse) ^ lambda[i];
            if (value == 0) positions.Add(e);
        }
        if (positions.Count != length) return -1;

        // Forney：Ω = S·Λ mod x^ecc，误差值 = X·Ω(X⁻¹)/Λ'(X⁻¹)（根从 α¹ 开始，b=1）。
        var omega = new int[ecc];
        for (int i = 0; i < ecc; i++)
            for (int j = 0; j <= Math.Min(i, length); j++) omega[i] ^= Mul(syndromes[i - j], lambda[j]);
        foreach (int e in positions)
        {
            int inverse = Exp[(255 - e) % 255];
            int numerator = 0;
            for (int i = ecc - 1; i >= 0; i--) numerator = Mul(numerator, inverse) ^ omega[i];
            int derivative = 0;
            for (int i = 1; i <= length; i += 2) derivative ^= Mul(lambda[i], Exp[(Log[inverse] * (i - 1)) % 255]);
            if (derivative == 0) return -1;
            // b=1 时误差值 = Ω(X⁻¹)/Λ'(X⁻¹)，与 X 无关。
            block[n - 1 - e] ^= Div(numerator, derivative);
        }
        // 复查伴随式，防止误纠。
        for (int j = 0; j < ecc; j++)
        {
            int s = 0, root = Exp[j + 1];
            foreach (int c in block) s = Mul(s, root) ^ c;
            if (s != 0) return -1;
        }
        return positions.Count;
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
