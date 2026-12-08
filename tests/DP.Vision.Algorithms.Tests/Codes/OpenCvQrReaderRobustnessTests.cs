using System;
using System.Linq;
using DP.Vision.Conformance;
using DP.Vision.OpenCv;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Algorithms.Tests;

/// <summary>OpenCV QR 读码的边界坐标、镜像、修复预处理和固定结构恢复。</summary>
[TestClass]
public sealed class OpenCvQrReaderRobustnessTests
{
    private const int Module = 8, Left = 32, Size = (21 + 8) * Module;

    private static byte[] Pixels()
    {
        using var image = ConformanceQrCode.Image(Size, Size, Left, Left, Module);
        var bytes = new byte[Size * Size];
        image.CopyTo(0, bytes, 0, bytes.Length);
        return bytes;
    }

    private static BarcodeObservation? Read(byte[] pixels)
    {
        using var image = VisionImage.CopyFrom(new ImageInfo(Size, Size, EPixelLayout.Gray8), pixels);
        var result = new OpenCvQrCodeReader().Read(image, new PixelBounds(0, 0, Size, Size));
        return result.Observations.SingleOrDefault();
    }

    /// <summary>网格四角是码外缘的像素边界坐标，原图直接读出不标记预处理。</summary>
    [TestMethod]
    public void Clean_CornersAreBoundaryCoordinates()
    {
        var symbol = Read(Pixels())!;
        Assert.AreEqual(ConformanceQrCode.Text, symbol.Text);
        Assert.AreEqual("", symbol.Preprocessing);
        var grid = symbol.ModuleGrid!;
        double[] expected = { Left, Left, Left + 21 * Module, Left, Left + 21 * Module, Left + 21 * Module, Left, Left + 21 * Module };
        for (int i = 0; i < 8; i++) Assert.AreEqual(expected[i], grid.Corners[i], 1e-6, "corner " + i);
    }

    /// <summary>镜像码可以读出内容，但不给模块网格（功能图形规则按标准方向定义）。</summary>
    [TestMethod]
    public void Mirrored_ReadsWithoutGrid()
    {
        var clean = Pixels();
        var mirrored = new byte[clean.Length];
        for (int y = 0; y < Size; y++) for (int x = 0; x < Size; x++) mirrored[y * Size + x] = clean[y * Size + Size - 1 - x];
        var symbol = Read(mirrored)!;
        Assert.AreEqual(ConformanceQrCode.Text, symbol.Text);
        Assert.IsNull(symbol.ModuleGrid);
    }

    /// <summary>10% 椒盐噪声：中值修复后读出，并记下预处理。</summary>
    [TestMethod]
    public void Speckled_ReadAfterRepair()
    {
        var pixels = Pixels();
        var random = new Random(1);
        for (int i = 0; i < pixels.Length; i++) if (random.NextDouble() < .1) pixels[i] = (byte)(255 - pixels[i]);
        var symbol = Read(pixels)!;
        Assert.AreEqual(ConformanceQrCode.Text, symbol.Text);
        Assert.AreNotEqual("", symbol.Preprocessing);
    }

    /// <summary>时序图形两个整模块翻转：恢复固定结构后读出，网格保留原图取样（受损模块照样交给印刷检查）。</summary>
    [TestMethod]
    public void DamagedTiming_ReadAfterRestoringFunctionPatterns()
    {
        var pixels = Pixels();
        foreach (int col in new[] { 10, 11 })
            for (int y = Left + 6 * Module; y < Left + 7 * Module; y++)
                for (int x = Left + col * Module; x < Left + (col + 1) * Module; x++)
                    pixels[y * Size + x] = col == 10 ? (byte)255 : (byte)0;
        var symbol = Read(pixels);
        Assert.IsNotNull(symbol);
        Assert.AreEqual(ConformanceQrCode.Text, symbol!.Text);
        Assert.AreNotEqual("", symbol.Preprocessing);
        var grid = symbol.ModuleGrid!;
        Assert.IsFalse(grid.SampledModules[6 * 21 + 10], "被抹白的时序模块按原图取样");
        Assert.IsTrue(grid.SampledModules[6 * 21 + 11], "被涂黑的时序模块按原图取样");
    }
}
