using System;
using System.Collections.Generic;
using System.Linq;

namespace DP.Vision.Algorithms;

/// <summary>矩阵码里的一个模块位置（行、列可以落在符号外一圈，表示静区）及其标准颜色。</summary>
public readonly struct MatrixModule
{
    /// <summary>创建模块。</summary>
    public MatrixModule(int row, int column, bool dark) { Row = row; Column = column; Dark = dark; }
    /// <summary>行（-1 或 Rows 表示静区）。</summary>
    public int Row { get; }
    /// <summary>列（-1 或 Columns 表示静区）。</summary>
    public int Column { get; }
    /// <summary>标准颜色：true 为深。</summary>
    public bool Dark { get; }
}

/// <summary>固定图形的一段（寻边/位置探测图形、时序、静区），用于固定图形损伤分级。</summary>
public sealed class MatrixPatternSegment
{
    /// <summary>创建一段。</summary>
    /// <param name="name">段名。</param><param name="modules">模块与标准颜色。</param>
    /// <param name="countBased">true：按损伤模块个数分级（0/1/2/3/≥4）；false：按损伤比例分级。</param>
    public MatrixPatternSegment(string name, IEnumerable<MatrixModule> modules, bool countBased)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        Modules = (modules ?? throw new ArgumentNullException(nameof(modules))).ToArray();
        CountBased = countBased;
    }

    /// <summary>段名。</summary>
    public string Name { get; }
    /// <summary>模块。</summary>
    public IReadOnlyList<MatrixModule> Modules { get; }
    /// <summary>按个数分级（否则按比例）。</summary>
    public bool CountBased { get; }
}

/// <summary>一个纠错块：所含码字（在 <see cref="MatrixSymbolStructure.Codewords"/> 中的序号）、纠错码字数、误码保护码字数、实际纠正数。</summary>
public sealed class MatrixCodeBlock
{
    /// <summary>创建块。</summary>
    public MatrixCodeBlock(IEnumerable<int> codewords, int eccCodewords, int misdecodeProtection, int correctedErrors)
    {
        Codewords = codewords.ToArray(); EccCodewords = eccCodewords; MisdecodeProtection = misdecodeProtection; CorrectedErrors = correctedErrors;
    }

    /// <summary>码字序号。</summary>
    public IReadOnlyList<int> Codewords { get; }
    /// <summary>纠错码字数 d。</summary>
    public int EccCodewords { get; }
    /// <summary>误码保护码字数 p（不用于纠错）。</summary>
    public int MisdecodeProtection { get; }
    /// <summary>解码时纠正的码字数 t。</summary>
    public int CorrectedErrors { get; }
}

/// <summary>
/// 矩阵码（QR、Data Matrix）解码后的结构：纠错后重新布放得到的标准模块图、每个码字占用的模块、纠错块与固定图形分段。
/// 与引擎无关，供 ISO/IEC 15415 分级使用。
/// </summary>
public sealed class MatrixSymbolStructure
{
    /// <summary>创建结构。</summary>
    public MatrixSymbolStructure(string format, int rows, int columns, IEnumerable<bool> idealModules, IEnumerable<int[]> codewords,
        IEnumerable<MatrixCodeBlock> blocks, IEnumerable<MatrixPatternSegment> segments)
    {
        Format = format; Rows = rows; Columns = columns;
        IdealModules = idealModules.ToArray();
        if (IdealModules.Count != rows * columns) throw new ArgumentException("模块数与行列数不符。", nameof(idealModules));
        Codewords = codewords.ToArray(); Blocks = blocks.ToArray(); Segments = segments.ToArray();
    }

    /// <summary>中立码制名称。</summary>
    public string Format { get; }
    /// <summary>行数。</summary>
    public int Rows { get; }
    /// <summary>列数。</summary>
    public int Columns { get; }
    /// <summary>标准模块图（行优先，true 为深）：数据区为纠错后的码字，固定图形为规范图形。</summary>
    public IReadOnlyList<bool> IdealModules { get; }
    /// <summary>每个码字的 8 个模块序号（行优先序号，高位在前）。</summary>
    public IReadOnlyList<int[]> Codewords { get; }
    /// <summary>纠错块。</summary>
    public IReadOnlyList<MatrixCodeBlock> Blocks { get; }
    /// <summary>固定图形分段。</summary>
    public IReadOnlyList<MatrixPatternSegment> Segments { get; }
}
