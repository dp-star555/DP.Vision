using System.Linq;
using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Conformance;

/// <summary>二维码等级（ISO/IEC 15415）一致性：清晰的 QR 与 Data Matrix 为 A；低反差限制等级；读不到、多个码不分级。</summary>
public abstract class MatrixCodeGraderConformance
{
    /// <summary>创建被测引擎。</summary>
    protected abstract IMatrixCodeGrader Create();

    private const int Module = 8, Margin = 48;

    /// <summary>把黑白样图换成给定的背景/前景灰度。</summary>
    private static IImageSource Recolor(IImageSource source, byte background, byte foreground)
    {
        var pixels = new byte[source.Info.Width * source.Info.Height];
        source.CopyTo(0, pixels, 0, pixels.Length);
        for (int i = 0; i < pixels.Length; i++) pixels[i] = pixels[i] < 128 ? foreground : background;
        return VisionImage.CopyFrom(source.Info, pixels);
    }

    private static IImageSource DataMatrix(byte background = 240, byte foreground = 15)
    {
        var symbol = ConformanceDataMatrix.MultiRegion36;
        int size = symbol.Columns * Module + 2 * Margin;
        using var plain = ConformanceDataMatrix.Image(symbol, size, size, Margin, Margin, Module);
        return Recolor(plain, background, foreground);
    }

    private static IImageSource Qr(byte background = 240, byte foreground = 15)
    {
        int size = ConformanceQrCode.Dimension * Module + 2 * Margin;
        using var plain = ConformanceQrCode.Image(size, size, Margin, Margin, Module);
        return Recolor(plain, background, foreground);
    }

    private static MatrixCodeGradeResult GradeAll(IMatrixCodeGrader grader, IImageSource image) =>
        grader.Grade(image, new PixelBounds(0, 0, image.Info.Width, image.Info.Height));

    /// <summary>清晰、高反差的 Data Matrix 与 QR：总等级 A，译码、反差、调制比、未用纠错量都为 A。</summary>
    [TestMethod]
    public void CleanSymbols_AreGradeA()
    {
        foreach (var (name, image, text, format) in new[]
        {
            ("DataMatrix", DataMatrix(), ConformanceDataMatrix.MultiRegion36.Text, "DATA_MATRIX"),
            ("QR", Qr(), ConformanceQrCode.Text, "QR_CODE"),
        })
            using (image)
            {
                var result = GradeAll(Create(), image);
                Assert.AreEqual(EAlgorithmStatus.Completed, result.Status, $"{name}: {result.ReasonCode}");
                Assert.AreEqual(text, result.Symbol!.Text, name);
                Assert.AreEqual(format, result.Symbol.Format, name);
                Assert.AreEqual("A", result.OverallLetter, $"{name}: {string.Join("; ", result.Parameters)}");
                foreach (var id in new[] { MatrixCodeGrading.Decode, MatrixCodeGrading.SymbolContrast, MatrixCodeGrading.Modulation, MatrixCodeGrading.UnusedErrorCorrection })
                    Assert.AreEqual("A", result.Parameter(id)!.Letter, $"{name} {id}");
            }
    }

    /// <summary>低反差（约 27%）：符号反差为 D，总等级不高于 D。</summary>
    [TestMethod]
    public void LowContrast_LimitsGrade()
    {
        using var image = DataMatrix(175, 105);
        var result = GradeAll(Create(), image);
        Assert.AreEqual(EAlgorithmStatus.Completed, result.Status, result.ReasonCode);
        Assert.AreEqual("D", result.Parameter(MatrixCodeGrading.SymbolContrast)!.Letter, string.Join("; ", result.Parameters));
        Assert.IsTrue(result.OverallGrade < 1.5, $"总等级 {result.OverallGrade}");
    }

    /// <summary>读不到时不分级；范围内两个码时不分级。</summary>
    [TestMethod]
    public void BlankAndTwoCodes_AreNotGraded()
    {
        using (var blank = ConformanceImages.Gray(300, 300, (x, y) => 230))
        {
            var result = GradeAll(Create(), blank);
            Assert.AreEqual(EAlgorithmStatus.InsufficientEvidence, result.Status);
            Assert.AreEqual("not_decoded", result.ReasonCode);
        }
        const int width = 600, height = 360;
        using var first = ConformanceDataMatrix.Image(ConformanceDataMatrix.Square10, width, height, 60, 100, 8);
        using var second = ConformanceQrCode.Image(width, height, 360, 80, 8);
        var a = new byte[width * height]; var b = new byte[width * height];
        first.CopyTo(0, a, 0, a.Length); second.CopyTo(0, b, 0, b.Length);
        using var both = VisionImage.CopyFrom(new ImageInfo(width, height, EPixelLayout.Gray8), a.Zip(b, (x, y) => System.Math.Min(x, y)).ToArray());
        var two = GradeAll(Create(), both);
        Assert.AreEqual(EAlgorithmStatus.InsufficientEvidence, two.Status);
        Assert.AreEqual("ambiguous", two.ReasonCode);
    }
}
