using System;
using System.Linq;
using DP.Vision.Algorithms;
using DP.Vision.Conformance;
using DP.Vision.OpenCv;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Algorithms.Tests;

/// <summary>OpenCV QR读码特有的模块网格；内容、位置、范围与掩码语义见读码一致性测试。</summary>
[TestClass]
public sealed class OpenCvQrCodeReaderTests
{
    private const int Module = 8, Offset = 40, Size = 21 * Module + 2 * Offset;

    private static IImageSource Image() => ConformanceQrCode.Image(Size, Size, Offset, Offset, Module);

    /// <summary>读出内容，码制名称与其他实现统一，附带与模块图一致的网格。</summary>
    [TestMethod]
    public void ReadsContentFormatAndModuleGrid()
    {
        using var image = Image();
        var result = new OpenCvQrCodeReader().Read(image, new PixelBounds(0, 0, Size, Size));
        Assert.AreEqual(EAlgorithmStatus.Completed, result.Status, result.ReasonCode);
        var symbol = result.Observations.Single();
        Assert.AreEqual(ConformanceQrCode.Text, symbol.Text);
        Assert.AreEqual("QR_CODE", symbol.Format);
        Assert.AreEqual("", symbol.Preprocessing);
        Assert.AreEqual(4, symbol.LocatorPoints.Count);
        Assert.IsNotNull(symbol.Location);
        Assert.AreEqual(Size / 2.0, symbol.Location!.Value.X, Module);
        Assert.AreEqual(Size / 2.0, symbol.Location!.Value.Y, Module);
        Assert.IsNotNull(symbol.ModuleGrid);
        Assert.AreEqual(21, symbol.ModuleGrid!.Dimension);
        int same = Enumerable.Range(0, 21 * 21).Count(i => symbol.ModuleGrid.SampledModules[i] == (ConformanceQrCode.Modules[i / 21][i % 21] == '#'));
        Assert.IsTrue(same >= 21 * 21 - 4, $"模块网格只有 {same} 个模块与原图一致。");
    }
}
