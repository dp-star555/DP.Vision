using System;
using System.Linq;
using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Algorithms.Tests.Preprocessing;

[TestClass]
public sealed class ImageQualityTests
{
    private static ImageHistogram Histogram(params (int Gray, long Count)[] bins)
    {
        var counts = new long[256];
        foreach (var (g, c) in bins) counts[g] += c;
        return new ImageHistogram(counts);
    }

    [TestMethod]
    public void Judge_ExposureAndSharpnessLimits()
    {
        var histogram = Histogram((0, 10), (100, 80), (255, 10));
        var sharp = new SharpnessResult("f", 50, 400, 900);
        var ok = ImageQuality.Judge("f", histogram, sharp, new ImageQualityLimits { MinimumMean = 80, MaximumMean = 120, MaximumBrightFraction = .2, MaximumDarkFraction = .2, MinimumTenengrad = 500 },
            new RectangleGeometry(new PointD(5, 5), 10, 10));
        Assert.IsTrue(ok.Passed, ok.Summary);
        Assert.AreEqual(105.5, ok.Mean, 1e-12);
        Assert.AreEqual(.1, ok.BrightFraction, 1e-12); Assert.AreEqual(.1, ok.DarkFraction, 1e-12);
        Assert.AreEqual((0, 255), (ok.Minimum, ok.Maximum));
        Assert.AreEqual(EVisionDisplayTone.Ok, ok.DisplayItems.Single().Tone);

        var ng = ImageQuality.Judge("f", histogram, sharp, new ImageQualityLimits { MaximumBrightFraction = .05, MinimumLaplacianVariance = 500, MaximumMean = 100 });
        Assert.IsFalse(ng.Passed);
        Assert.AreEqual(3, ng.Reasons.Count, string.Join("|", ng.Reasons));
        StringAssert.Contains(ng.Summary, "过曝");
        Assert.AreEqual(0, ng.DisplayItems.Count);

        var missing = ImageQuality.Judge("f", histogram, null, new ImageQualityLimits { MinimumTenengrad = 1 });
        Assert.IsFalse(missing.Passed);
        Assert.IsFalse(ImageQuality.Judge("f", Histogram(), null, new ImageQualityLimits()).Passed);
        Assert.ThrowsExactly<ArgumentException>(() => ImageQuality.Judge("f", histogram, new SharpnessResult("g", 1, 1, 1), new ImageQualityLimits()));
    }

    [TestMethod]
    public void Sharpness_FromSums_UsesPopulationVariance()
    {
        var r = SharpnessResult.FromSums("f", 4, 0, 16, 40);
        Assert.AreEqual(4, r.LaplacianVariance, 1e-12);
        Assert.AreEqual(10, r.Tenengrad, 1e-12);
        Assert.AreEqual(0, SharpnessResult.FromSums("f", 0, 0, 0, 0).Tenengrad);
        Assert.AreEqual(new PixelBounds(1, 1, 8, 8), ImageQualityChecks.Interior(new PixelBounds(0, 0, 10, 10), 10, 10));
        Assert.IsNull(ImageQualityChecks.Interior(new PixelBounds(0, 0, 10, 1), 10, 10));
    }
}
