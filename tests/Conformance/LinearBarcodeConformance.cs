using System;
using System.Linq;
using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static DP.Vision.Conformance.ConformanceLinearCodes;

namespace DP.Vision.Conformance;

/// <summary>
/// 一维码读取一致性：各码制的内容与统一码制名称、任意角度、原图坐标位置、多码、搜索范围与掩码、读不到时的状态。
/// </summary>
public abstract class LinearBarcodeReaderConformance
{
    /// <summary>创建被测引擎。</summary>
    protected abstract IBarcodeReader Create();

    private const int Width = 640, Height = 360;

    private static IImageSource One(double[] widths, double module = 3, double angle = 0, double cx = 320, double cy = 180) =>
        Image(Width, Height, new[] { new Symbol(widths, cx, cy, module, 70, angle) });

    private static BarcodeObservation Single(BarcodeReadResult result, string text, string format, double cx, double cy, double tolerance, string context)
    {
        Assert.AreEqual(EAlgorithmStatus.Completed, result.Status, $"{context}：{result.ReasonCode} {string.Join(",", result.Observations.Select(o => o.Format + ":" + o.Text))}");
        var symbol = result.Observations.Single();
        Assert.AreEqual(text, symbol.Text, context);
        Assert.AreEqual(format, symbol.Format, context);
        Assert.IsNotNull(symbol.Location, context);
        Assert.AreEqual(cx, symbol.Location!.Value.X, tolerance, $"{context} 中心X");
        Assert.AreEqual(cy, symbol.Location!.Value.Y, tolerance, $"{context} 中心Y");
        return symbol;
    }

    private static PixelBounds All => new(0, 0, Width, Height);

    /// <summary>各码制在 0° 读出，内容不含起止符和校验字符（EAN 含校验位）。</summary>
    [TestMethod]
    public void ReadsEachSymbology()
    {
        var cases = new (double[] Widths, string Text, string Format)[]
        {
            (Code128Widths("DP-Vision 2026"), "DP-Vision 2026", "CODE_128"),
            (Code128Widths("0123456789012345"), "0123456789012345", "CODE_128"),
            (EanWidths("690123456789", out var ean13), ean13, "EAN_13"),
            (EanWidths("9638507", out var ean8), ean8, "EAN_8"),
            (Code39Widths("DP42-X"), "DP42-X", "CODE_39"),
            (ItfWidths("12345678"), "12345678", "ITF"),
        };
        foreach (var c in cases)
        {
            using var image = One(c.Widths);
            Single(Create().Read(image, All), c.Text, c.Format, 320, 180, 6, c.Format);
        }
    }

    /// <summary>任意角度（含倒置）读出同样内容，位置不随角度漂移。</summary>
    [TestMethod]
    public void RotatedCode_IsRead()
    {
        var widths = Code128Widths("ROT-128");
        foreach (double angle in new[] { 17.0, 90, 180, 247 })
        {
            using var image = One(widths, 3, angle);
            Single(Create().Read(image, All), "ROT-128", "CODE_128", 320, 180, 6, $"{angle}°");
        }
    }

    /// <summary>同一范围两个码都读出，位置各自正确。</summary>
    [TestMethod]
    public void TwoCodes_AreBothRead()
    {
        using var image = Image(Width, Height, new[]
        {
            new Symbol(Code128Widths("LEFT-1"), 170, 120, 2.5, 60),
            new Symbol(EanWidths("400638133393", out var ean), 470, 250, 2.5, 60),
        });
        var result = Create().Read(image, All);
        Assert.AreEqual(2, result.Observations.Count, string.Join(",", result.Observations.Select(o => o.Text)));
        var left = result.Observations.Single(o => o.Text == "LEFT-1");
        var right = result.Observations.Single(o => o.Text == ean);
        Assert.AreEqual(170, left.Location!.Value.X, 6); Assert.AreEqual(120, left.Location!.Value.Y, 6);
        Assert.AreEqual(470, right.Location!.Value.X, 6); Assert.AreEqual(250, right.Location!.Value.Y, 6);
    }

    /// <summary>搜索子范围：结果仍为原图坐标；范围不含码时读不到。</summary>
    [TestMethod]
    public void SearchBounds_ResultsStayInImageCoordinates()
    {
        using var image = One(Code128Widths("SUB"), 3, 0, 400, 200);
        Single(Create().Read(image, new PixelBounds(250, 120, 320, 160)), "SUB", "CODE_128", 400, 200, 6, "子范围");
        var none = Create().Read(image, new PixelBounds(0, 0, 200, 100));
        Assert.AreEqual(0, none.Observations.Count);
        Assert.AreEqual("not_decoded", none.ReasonCode);
    }

    /// <summary>空白图读不到。</summary>
    [TestMethod]
    public void BlankImage_IsNotDecoded()
    {
        using var image = ConformanceImages.Gray(Width, Height, (x, y) => 230);
        var result = Create().Read(image, All);
        Assert.AreEqual(EAlgorithmStatus.InsufficientEvidence, result.Status);
        Assert.AreEqual("not_decoded", result.ReasonCode);
    }

    /// <summary>掩码覆盖码时读出；只覆盖角落时读不到。</summary>
    [TestMethod]
    public void Mask_LimitsDecoding()
    {
        if (!(Create() is IMaskedBarcodeReader reader)) { Assert.Inconclusive("引擎不支持掩码读码。"); return; }
        using var image = One(Code128Widths("MASK"));
        var covering = new RegionGeometry(Enumerable.Range(120, 120).Select(row => new RegionRun(row, 150, 490)).ToArray());
        Single(reader.Read(image, All, covering), "MASK", "CODE_128", 320, 180, 6, "覆盖掩码");
        var corner = new RegionGeometry(Enumerable.Range(0, 60).Select(row => new RegionRun(row, 0, 60)).ToArray());
        Assert.AreEqual(0, reader.Read(image, All, corner).Observations.Count, "角落掩码");
    }
}

/// <summary>
/// 一维码等级一致性（ISO 15416 相对等级）：清晰高反差码为 A；低反差码的符号反差为 D 且总等级不高于 D；
/// 多码或读不到时不分级。
/// </summary>
public abstract class LinearBarcodeGraderConformance
{
    /// <summary>创建被测引擎。</summary>
    protected abstract ILinearBarcodeGrader Create();

    private const int Width = 640, Height = 300;
    private static PixelBounds All => new(0, 0, Width, Height);

    private static IImageSource Code(int background, int foreground, double angle = 0) =>
        Image(Width, Height, new[] { new Symbol(Code128Widths("GRADE-42"), 320, 150, 4, 120, angle) }, background, foreground);

    /// <summary>清晰、高反差的码：总等级 A，各参数齐全。</summary>
    [TestMethod]
    public void CleanCode_IsGradeA()
    {
        using var image = Code(240, 15);
        var result = Create().Grade(image, All);
        Assert.AreEqual(EAlgorithmStatus.Completed, result.Status, result.ReasonCode);
        Assert.AreEqual("GRADE-42", result.Symbol!.Text);
        Assert.AreEqual("A", result.OverallLetter, string.Join("; ", result.Parameters));
        foreach (var id in new[] { LinearBarcodeGrading.Decode, LinearBarcodeGrading.SymbolContrast, LinearBarcodeGrading.Modulation, LinearBarcodeGrading.Decodability })
            Assert.AreEqual("A", result.Parameter(id)!.Letter, id);
    }

    /// <summary>倾斜的清晰码同样为 A。</summary>
    [TestMethod]
    public void RotatedCleanCode_IsGradeA()
    {
        using var image = Code(240, 15, 12);
        var result = Create().Grade(image, All);
        Assert.AreEqual(EAlgorithmStatus.Completed, result.Status, result.ReasonCode);
        Assert.AreEqual("A", result.OverallLetter, string.Join("; ", result.Parameters));
    }

    /// <summary>低反差（约 27%）：符号反差为 D，总等级不高于 D。</summary>
    [TestMethod]
    public void LowContrast_LimitsGrade()
    {
        using var image = Code(175, 105);
        var result = Create().Grade(image, All);
        Assert.AreEqual(EAlgorithmStatus.Completed, result.Status, result.ReasonCode);
        Assert.AreEqual("D", result.Parameter(LinearBarcodeGrading.SymbolContrast)!.Letter, string.Join("; ", result.Parameters));
        Assert.IsTrue(result.OverallGrade < 1.5, $"总等级 {result.OverallGrade}");
    }

    /// <summary>读不到时不分级。</summary>
    [TestMethod]
    public void Blank_IsNotDecoded()
    {
        using var image = ConformanceImages.Gray(Width, Height, (x, y) => 230);
        var result = Create().Grade(image, All);
        Assert.AreEqual(EAlgorithmStatus.InsufficientEvidence, result.Status);
        Assert.AreEqual("not_decoded", result.ReasonCode);
    }

    /// <summary>范围内两个码：不分级（须框选一个码）。</summary>
    [TestMethod]
    public void TwoCodes_AreAmbiguous()
    {
        using var image = Image(Width, Height, new[]
        {
            new Symbol(Code128Widths("ONE"), 170, 150, 3, 80),
            new Symbol(Code128Widths("TWO"), 470, 150, 3, 80),
        });
        var result = Create().Grade(image, All);
        Assert.AreEqual(EAlgorithmStatus.InsufficientEvidence, result.Status);
        Assert.AreEqual("ambiguous", result.ReasonCode);
    }
}
