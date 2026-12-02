using System;
using System.Linq;
using DP.Vision.Algorithms;
using DP.Vision.OpenCv;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Algorithms.Tests;

/// <summary>OpenCV QR读码：内容、码制名称、模块网格和掩码语义。</summary>
[TestClass]
public sealed class OpenCvQrCodeReaderTests
{
    /// <summary>版本1、纠错等级M、内容"DP-VISION-01"的21×21模块图，不含静区。</summary>
    private static readonly string[] Modules =
    {
        "#######.#..#..#######",
        "#.....#..#....#.....#",
        "#.###.#.#.#...#.###.#",
        "#.###.#...##..#.###.#",
        "#.###.#..#.##.#.###.#",
        "#.....#.##.##.#.....#",
        "#######.#.#.#.#######",
        ".........##.#........",
        "#.#...##.#.....#..#.#",
        "..##...###.#.....##.#",
        ".##.#.##.#.#######.##",
        ".###...#...#......#.#",
        "##..#.#....###..##..#",
        "........#.#....##.#.#",
        "#######.#....########",
        "#.....#..#..#....##.#",
        "#.###.#..##..##.#.#.#",
        "#.###.#..###.###.....",
        "#.###.#.##.###.##.###",
        "#.....#..#.#.##.#.#.#",
        "#######.#.######..###",
    };

    private const int Module = 8, Offset = 40, Size = 21 * Module + 2 * Offset;

    private static IImageSource Image()
    {
        var pixels = Enumerable.Repeat((byte)255, Size * Size).ToArray();
        for (int y = 0; y < 21; y++)
            for (int x = 0; x < 21; x++)
                if (Modules[y][x] == '#')
                    for (int dy = 0; dy < Module; dy++)
                        for (int dx = 0; dx < Module; dx++)
                            pixels[(Offset + y * Module + dy) * Size + Offset + x * Module + dx] = 0;
        return VisionImage.CopyFrom(new ImageInfo(Size, Size, EPixelLayout.Gray8), pixels);
    }

    /// <summary>读出内容，码制名称与其他实现统一，附带与模块图一致的网格。</summary>
    [TestMethod]
    public void ReadsContentFormatAndModuleGrid()
    {
        using var image = Image();
        var result = new OpenCvQrCodeReader().Read(image, new PixelBounds(0, 0, Size, Size));
        Assert.AreEqual(EAlgorithmStatus.Completed, result.Status, result.ReasonCode);
        var symbol = result.Observations.Single();
        Assert.AreEqual("DP-VISION-01", symbol.Text);
        Assert.AreEqual("QR_CODE", symbol.Format);
        Assert.AreEqual("", symbol.Preprocessing);
        Assert.AreEqual(4, symbol.LocatorPoints.Count);
        Assert.IsNotNull(symbol.Location);
        Assert.AreEqual(Size / 2.0, symbol.Location!.Value.X, Module);
        Assert.AreEqual(Size / 2.0, symbol.Location!.Value.Y, Module);
        Assert.IsNotNull(symbol.ModuleGrid);
        Assert.AreEqual(21, symbol.ModuleGrid!.Dimension);
        int same = Enumerable.Range(0, 21 * 21).Count(i => symbol.ModuleGrid.SampledModules[i] == (Modules[i / 21][i % 21] == '#'));
        Assert.IsTrue(same >= 21 * 21 - 4, $"模块网格只有 {same} 个模块与原图一致。");
    }

    /// <summary>掩码排除整个码时不读出，也不回退到整图。</summary>
    [TestMethod]
    public void MaskExcludingTheCodeIsNotDecoded()
    {
        using var image = Image();
        var corner = new RegionGeometry(Enumerable.Range(0, Offset / 2).Select(y => new RegionRun(y, 0, Offset / 2)).ToArray());
        var result = new OpenCvQrCodeReader().Read(image, new PixelBounds(0, 0, Size, Size), corner);
        Assert.AreEqual("not_decoded", result.ReasonCode);
    }

    /// <summary>掩码覆盖整个码时照常读出。</summary>
    [TestMethod]
    public void MaskCoveringTheCodeIsDecoded()
    {
        using var image = Image();
        var all = new RegionGeometry(Enumerable.Range(0, Size).Select(y => new RegionRun(y, 0, Size)).ToArray());
        var result = new OpenCvQrCodeReader().Read(image, new PixelBounds(0, 0, Size, Size), all);
        Assert.AreEqual("DP-VISION-01", result.Observations.Single().Text);
    }
}
