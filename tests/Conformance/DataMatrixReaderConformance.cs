using System.Linq;
using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Conformance;

/// <summary>
/// Data Matrix 读码一致性：正方形、长方形、多数据区符号的内容与统一码制名称 <c>DATA_MATRIX</c>、原图坐标位置、
/// 90° 旋转、搜索范围，读不到时为 <see cref="EAlgorithmStatus.InsufficientEvidence"/> 加 "not_decoded"。
/// </summary>
public abstract class DataMatrixReaderConformance
{
    /// <summary>创建被测引擎。</summary>
    protected abstract IBarcodeReader Create();

    private const int Module = 6, Margin = 60;

    private static void AssertSymbol(BarcodeReadResult result, ConformanceDataMatrix.Symbol expected, double centerX, double centerY, string context)
    {
        Assert.AreEqual(EAlgorithmStatus.Completed, result.Status, $"{context}：{result.ReasonCode}");
        var symbol = result.Observations.Single();
        Assert.AreEqual(expected.Text, symbol.Text, context);
        Assert.AreEqual("DATA_MATRIX", symbol.Format, context);
        Assert.IsNotNull(symbol.Location, context);
        Assert.AreEqual(centerX, symbol.Location!.Value.X, Module, $"{context} 中心X");
        Assert.AreEqual(centerY, symbol.Location!.Value.Y, Module, $"{context} 中心Y");
    }

    /// <summary>10×10、8×32、36×36（多数据区）在整图中读出内容、码制名称与位置。</summary>
    [TestMethod]
    public void ReadsSquareRectangularAndMultiRegionSymbols()
    {
        foreach (var symbol in new[] { ConformanceDataMatrix.Square10, ConformanceDataMatrix.Rectangle8x32, ConformanceDataMatrix.MultiRegion36 })
        {
            int width = symbol.Columns * Module + 2 * Margin, height = symbol.Rows * Module + 2 * Margin;
            using var image = ConformanceDataMatrix.Image(symbol, width, height, Margin, Margin, Module);
            AssertSymbol(Create().Read(image, new PixelBounds(0, 0, width, height)), symbol, width / 2.0, height / 2.0, symbol.Name);
        }
    }

    /// <summary>顺时针旋转 90°/180°/270° 的正方形和长方形码读出同样内容。</summary>
    [TestMethod]
    public void RotatedSymbols_AreRead()
    {
        foreach (var symbol in new[] { ConformanceDataMatrix.Square10, ConformanceDataMatrix.Rectangle8x32 })
            for (int turns = 1; turns < 4; turns++)
            {
                bool swapped = turns % 2 == 1;
                int width = (swapped ? symbol.Rows : symbol.Columns) * Module + 2 * Margin, height = (swapped ? symbol.Columns : symbol.Rows) * Module + 2 * Margin;
                using var image = ConformanceDataMatrix.Image(symbol, width, height, Margin, Margin, Module, turns);
                AssertSymbol(Create().Read(image, new PixelBounds(0, 0, width, height)), symbol, width / 2.0, height / 2.0, $"{symbol.Name} 旋转{turns * 90}°");
            }
    }

    /// <summary>搜索范围是原图子矩形时结果仍为原图坐标；范围内没有码时读不到，不回退到整图。</summary>
    [TestMethod]
    public void SearchBounds_AreRespected()
    {
        var symbol = ConformanceDataMatrix.Square10;
        const int size = 400, left = 230, top = 210;
        using var image = ConformanceDataMatrix.Image(symbol, size, size, left, top, Module);
        double center = symbol.Columns * Module / 2.0;
        AssertSymbol(Create().Read(image, new PixelBounds(left - 30, top - 30, 120, 120)), symbol, left + center, top + center, "子范围");
        var outside = Create().Read(image, new PixelBounds(0, 0, 150, 150));
        Assert.AreEqual(0, outside.Observations.Count);
        Assert.AreEqual(EAlgorithmStatus.InsufficientEvidence, outside.Status);
        Assert.AreEqual("not_decoded", outside.ReasonCode);
    }
}
