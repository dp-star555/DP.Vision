using System.Linq;
using DP.Vision.Conformance;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Algorithms.Tests;

/// <summary>中立 Data Matrix 解码规则：用独立编码器生成的样本覆盖尺寸、数据编码方式、交织与纠错。</summary>
[TestClass]
public sealed class DataMatrixDecoderTests
{
    /// <summary>每个样本（ASCII、C40、Text、X12、EDIFACT、Base 256、长方形、多数据区、144×144）按原文解出，无需纠错。</summary>
    [TestMethod]
    public void Samples_DecodeToOriginalText()
    {
        foreach (var symbol in ConformanceDataMatrix.All)
        {
            var text = DataMatrixDecoder.Decode(symbol.Modules, symbol.Rows, symbol.Columns, out int corrected);
            Assert.AreEqual(symbol.Text, text, symbol.Name);
            Assert.AreEqual(0, corrected, symbol.Name);
        }
    }

    /// <summary>纠错能力内的码字错误被纠正并报告个数；超出能力时返回空而不是错误内容。</summary>
    [TestMethod]
    public void CodewordErrors_AreCorrectedWithinCapacity()
    {
        var symbol = ConformanceDataMatrix.MultiRegion36;
        // 36×36：86 个数据码字 + 42 个纠错码字，单块，最多纠正 21 个码字。翻转第 2、6、10…… 行第 3 列附近的模块，每个落在不同码字里。
        var damaged = (bool[])symbol.Modules.Clone();
        int flipped = 0;
        for (int r = 2; r < 34 && flipped < 6; r += 6) { damaged[r * symbol.Columns + 3] ^= true; flipped++; }
        var text = DataMatrixDecoder.Decode(damaged, symbol.Rows, symbol.Columns, out int corrected);
        Assert.AreEqual(symbol.Text, text);
        Assert.IsTrue(corrected >= 1 && corrected <= flipped, $"corrected={corrected}");

        // 大面积污损（右半部数据区全部翻转）超出纠错能力：不给内容。
        var ruined = (bool[])symbol.Modules.Clone();
        for (int r = 1; r < symbol.Rows - 1; r++) for (int c = symbol.Columns / 2; c < symbol.Columns - 1; c++) ruined[r * symbol.Columns + c] ^= true;
        Assert.IsNull(DataMatrixDecoder.Decode(ruined, symbol.Rows, symbol.Columns, out _));
    }

    /// <summary>10 个交织块的 144×144：分散在各块的错误同样纠正。</summary>
    [TestMethod]
    public void Largest_InterleavedBlocksAreCorrected()
    {
        var symbol = ConformanceDataMatrix.Largest144;
        var damaged = (bool[])symbol.Modules.Clone();
        for (int k = 0; k < 40; k++) { int r = 3 + k * 3 % 138, c = 5 + k * 7 % 130; damaged[r * symbol.Columns + c] ^= true; }
        Assert.AreEqual(symbol.Text, DataMatrixDecoder.Decode(damaged, symbol.Rows, symbol.Columns, out int corrected));
        Assert.IsTrue(corrected > 0);
    }

    /// <summary>不在 ECC 200 尺寸表里的行列数不解码。</summary>
    [TestMethod]
    public void UnknownSize_ReturnsNull()
    {
        Assert.IsNull(DataMatrixDecoder.Size(11, 11));
        Assert.IsNull(DataMatrixDecoder.Decode(new bool[11 * 11], 11, 11, out _));
        Assert.AreEqual(30, DataMatrixDecoder.Sizes.Count);
    }

    /// <summary>固定图形：每个数据区左列与下行实线，上行从左起、右列从下起深浅交替；右上角为浅；样本与规则一致。</summary>
    [TestMethod]
    public void FixedPattern_MatchesSamples()
    {
        foreach (var symbol in ConformanceDataMatrix.All)
        {
            var size = DataMatrixDecoder.Size(symbol.Rows, symbol.Columns)!;
            Assert.AreEqual(false, DataMatrixDecoder.FixedPattern(size, 0, symbol.Columns - 1), symbol.Name);
            Assert.AreEqual(true, DataMatrixDecoder.FixedPattern(size, symbol.Rows - 1, 0), symbol.Name);
            for (int r = 0; r < symbol.Rows; r++)
                for (int c = 0; c < symbol.Columns; c++)
                    if (DataMatrixDecoder.FixedPattern(size, r, c) is { } expected)
                        Assert.AreEqual(expected, symbol.Modules[r * symbol.Columns + c], $"{symbol.Name} ({r},{c})");
        }
        var multi = DataMatrixDecoder.Size(36, 36)!;
        Assert.AreEqual(2, multi.VerticalRegions);
        Assert.AreEqual(2, multi.HorizontalRegions);
        Assert.IsNull(DataMatrixDecoder.FixedPattern(multi, 5, 5));
    }
}
