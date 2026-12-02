using System.Linq;
using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Conformance;

/// <summary>
/// 读码一致性（以各引擎都支持的 QR 码为准）：内容与统一码制名称、原图坐标的位置、
/// 搜索范围和精确掩码的限制、旋转、读不到时的状态。
/// 读不到不是异常，而是 <see cref="EAlgorithmStatus.InsufficientEvidence"/> 加原因 "not_decoded"。
/// </summary>
public abstract class BarcodeReaderConformance
{
    /// <summary>创建被测引擎。</summary>
    protected abstract IBarcodeReader Create();

    private const int Module = 6, Size = 320, Left = 140, Top = 110, Span = ConformanceQrCode.Dimension * Module;

    private static IImageSource Code(int quarterTurns = 0) => ConformanceQrCode.Image(Size, Size, Left, Top, Module, quarterTurns);

    private static PixelBounds All => new PixelBounds(0, 0, Size, Size);

    private static void AssertCode(BarcodeReadResult result, string context)
    {
        Assert.AreEqual(EAlgorithmStatus.Completed, result.Status, $"{context}：{result.ReasonCode}");
        var symbol = result.Observations.Single();
        Assert.AreEqual(ConformanceQrCode.Text, symbol.Text, context);
        Assert.AreEqual("QR_CODE", symbol.Format, context);
        // 位置是原图坐标：码中心，与搜索范围的起点无关。
        Assert.IsNotNull(symbol.Location, context);
        Assert.AreEqual(Left + Span / 2.0, symbol.Location!.Value.X, Module, $"{context} 中心X");
        Assert.AreEqual(Top + Span / 2.0, symbol.Location!.Value.Y, Module, $"{context} 中心Y");
        Assert.IsTrue(symbol.Bounds.X <= Left + Module && symbol.Bounds.Y <= Top + Module
            && symbol.Bounds.X + symbol.Bounds.Width >= Left + Span - Module && symbol.Bounds.Y + symbol.Bounds.Height >= Top + Span - Module,
            $"{context}：外接框 ({symbol.Bounds.X},{symbol.Bounds.Y},{symbol.Bounds.Width},{symbol.Bounds.Height}) 未覆盖码。");
    }

    private static void AssertNotDecoded(BarcodeReadResult result, string context)
    {
        Assert.AreEqual(0, result.Observations.Count, context);
        Assert.AreEqual(EAlgorithmStatus.InsufficientEvidence, result.Status, context);
        Assert.AreEqual("not_decoded", result.ReasonCode, context);
    }

    /// <summary>全图读取：内容、统一码制名称、原图位置。</summary>
    [TestMethod]
    public void ReadsTextFormatAndLocation()
    {
        using var image = Code();
        AssertCode(Create().Read(image, All), "全图");
    }

    /// <summary>搜索范围是原图中的子矩形，结果仍为原图坐标。</summary>
    [TestMethod]
    public void SearchBounds_ResultsStayInImageCoordinates()
    {
        using var image = Code();
        AssertCode(Create().Read(image, new PixelBounds(Left - 30, Top - 30, Span + 60, Span + 60)), "子范围");
    }

    /// <summary>搜索范围不含码：读不到，不回退到整图。</summary>
    [TestMethod]
    public void SearchBoundsWithoutTheCode_IsNotDecoded()
    {
        using var image = Code();
        AssertNotDecoded(Create().Read(image, new PixelBounds(0, 0, 100, 100)), "范围外");
    }

    /// <summary>旋转 90°/180°/270° 的码都能读出同样内容。</summary>
    [TestMethod]
    public void RotatedCode_IsRead()
    {
        for (int turns = 1; turns < 4; turns++)
        {
            using var image = Code(turns);
            AssertCode(Create().Read(image, All), $"旋转{turns * 90}°");
        }
    }

    /// <summary>空白图：读不到。</summary>
    [TestMethod]
    public void BlankImage_IsNotDecoded()
    {
        using var image = ConformanceImages.Gray(Size, Size, (x, y) => 255);
        AssertNotDecoded(Create().Read(image, All), "空白图");
    }

    /// <summary>支持掩码的引擎：掩码覆盖码时读出，只覆盖角落时读不到且不回退到整图。</summary>
    [TestMethod]
    public void Mask_LimitsDecoding()
    {
        if (!(Create() is IMaskedBarcodeReader reader)) { Assert.Inconclusive("引擎不支持掩码读码。"); return; }
        using var image = Code();
        var covering = new RegionGeometry(Enumerable.Range(Top - 20, Span + 40).Select(row => new RegionRun(row, Left - 20, Left + Span + 20)).ToArray());
        AssertCode(reader.Read(image, All, covering), "覆盖掩码");
        var corner = new RegionGeometry(Enumerable.Range(0, 60).Select(row => new RegionRun(row, 0, 60)).ToArray());
        AssertNotDecoded(reader.Read(image, All, corner), "角落掩码");
    }
}
