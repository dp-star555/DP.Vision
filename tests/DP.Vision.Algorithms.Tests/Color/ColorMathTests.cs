using System;
using System.Linq;
using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Algorithms.Tests.Color;

[TestClass]
public sealed class ColorMathTests
{
    [TestMethod]
    public void Lab_KnownSrgbColors()
    {
        var white = ColorMath.ToLab(255, 255, 255);
        Assert.AreEqual(100, white.L, 1e-6); Assert.AreEqual(0, white.A, 1e-6); Assert.AreEqual(0, white.B, 1e-6);
        var black = ColorMath.ToLab(0, 0, 0);
        Assert.AreEqual(0, black.L, 1e-9);
        var red = ColorMath.ToLab(255, 0, 0);
        Assert.AreEqual(53.24, red.L, .01); Assert.AreEqual(80.09, red.A, .01); Assert.AreEqual(67.20, red.B, .01);
        var green = ColorMath.ToLab(0, 255, 0);
        Assert.AreEqual(87.73, green.L, .01); Assert.AreEqual(-86.18, green.A, .01); Assert.AreEqual(83.18, green.B, .01);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => ColorMath.ToLab(256, 0, 0));
    }

    [TestMethod]
    public void DeltaE2000_SharmaReferencePairs()
    {
        // Sharma, Wu, Dalal (2005) 测试数据中的若干对。
        var pairs = new (double L1, double A1, double B1, double L2, double A2, double B2, double E)[]
        {
            (50, 2.6772, -79.7751, 50, 0, -82.7485, 2.0425),
            (50, 3.1571, -77.2803, 50, 0, -82.7485, 2.8615),
            (50, 2.8361, -74.0200, 50, 0, -82.7485, 3.4412),
            (50, -1.3802, -84.2814, 50, 0, -82.7485, 1.0000),
            (50, 0, 0, 50, -1, 2, 2.3669),
            (50, 2.49, -0.001, 50, -2.49, 0.0009, 7.1792),
            (50, 2.49, -0.001, 50, -2.49, 0.0010, 7.1792),
            (50, 2.49, -0.001, 50, -2.49, 0.0011, 7.2195),
            (50, -0.001, 2.49, 50, 0.0009, -2.49, 4.8045),
            (60.2574, -34.0099, 36.2677, 60.4626, -34.1751, 39.4387, 1.2644),
            (63.0109, -31.0961, -5.8663, 62.8187, -29.7946, -4.0864, 1.2630),
            (22.7233, 20.0904, -46.6940, 23.0331, 14.9730, -42.5619, 2.0373),
            (2.0776, 0.0795, -1.1350, 0.9033, -0.0636, -0.5514, 0.9082)
        };
        foreach (var p in pairs)
        {
            var a = new LabColor(p.L1, p.A1, p.B1); var b = new LabColor(p.L2, p.A2, p.B2);
            Assert.AreEqual(p.E, ColorMath.DeltaE2000(a, b), 1e-4, $"{a} vs {b}");
            Assert.AreEqual(p.E, ColorMath.DeltaE2000(b, a), 1e-4, "对称");
        }
        Assert.AreEqual(0, ColorMath.DeltaE2000(new LabColor(40, 10, -5), new LabColor(40, 10, -5)), 1e-12);
        Assert.AreEqual(5, ColorMath.DeltaE76(new LabColor(50, 0, 0), new LabColor(50, 3, 4)), 1e-12);
    }

    [TestMethod]
    public void Hsv_PrimaryAndGray()
    {
        var red = ColorMath.ToHsv(255, 0, 0);
        Assert.AreEqual(0, red.Hue, 1e-12); Assert.AreEqual(1, red.Saturation, 1e-12); Assert.AreEqual(1, red.Value, 1e-12);
        Assert.AreEqual(120, ColorMath.ToHsv(0, 255, 0).Hue, 1e-12);
        Assert.AreEqual(240, ColorMath.ToHsv(0, 0, 255).Hue, 1e-12);
        Assert.AreEqual(300, ColorMath.ToHsv(255, 0, 255).Hue, 1e-12);
        var gray = ColorMath.ToHsv(128, 128, 128);
        Assert.AreEqual(0, gray.Hue); Assert.AreEqual(0, gray.Saturation); Assert.AreEqual(128 / 255.0, gray.Value, 1e-12);
        Assert.AreEqual(0, ColorMath.ToHsv(0, 0, 0).Saturation);
    }

    [TestMethod]
    public void HsvRange_WrapsThroughZero()
    {
        var red = new HsvRange(340, 20);
        Assert.IsTrue(red.ContainsHue(350)); Assert.IsTrue(red.ContainsHue(0)); Assert.IsTrue(red.ContainsHue(10)); Assert.IsTrue(red.ContainsHue(360));
        Assert.IsFalse(red.ContainsHue(30)); Assert.IsFalse(red.ContainsHue(300));
        var all = new HsvRange(0, 360);
        Assert.IsTrue(Enumerable.Range(0, 360).All(h => all.ContainsHue(h)));
        var upper = new HsvRange(300, 360);
        Assert.IsTrue(upper.ContainsHue(0)); Assert.IsFalse(upper.ContainsHue(1));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new HsvRange(0, 361));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new HsvRange(0, 10, .6, .5));
    }

    [TestMethod]
    public void HsvLevels_TablesAndUnitBounds()
    {
        var table = HsvLevels.HueTable(new HsvRange(340, 20), 256);
        var intervals = HsvLevels.Intervals(table);
        Assert.AreEqual(2, intervals.Count);
        Assert.AreEqual((0, 14), intervals[0]);           // 14·1.40625 = 19.7° ≤ 20 < 15·1.40625
        Assert.AreEqual((242, 255), intervals[1]);        // 242·1.40625 = 340.3° ≥ 340 > 241·1.40625
        Assert.AreEqual(1, HsvLevels.Intervals(HsvLevels.HueTable(new HsvRange(0, 360), 256)).Count);
        Assert.AreEqual(0, HsvLevels.Intervals(HsvLevels.HueTable(new HsvRange(100.1, 100.2), 256)).Count);
        Assert.AreEqual((128, 255), HsvLevels.Unit(.5, 1));     // .5·255 = 127.5 → 128
        Assert.AreEqual((0, 25), HsvLevels.Unit(0, .1));        // 25.5 → 25
        Assert.AreEqual((51, 51), HsvLevels.Unit(.2, .2));      // 恰好 51
    }

    [TestMethod]
    public void Judge_PicksNearestWithinLimit()
    {
        var measured = new ColorAnalysisResult("f", 100, 200, 40, 45);
        var references = new[]
        {
            ColorReference.FromRgb("红", 202, 42, 44),
            ColorReference.FromRgb("橙", 230, 140, 20),
            ColorReference.FromRgb("深红", 150, 20, 30)
        };
        var ok = ColorJudge.Judge(measured, references, 3, area: new RectangleGeometry(new PointD(0, 0), 10, 10));
        Assert.AreEqual(EAlgorithmStatus.Completed, ok.Status);
        Assert.AreEqual("红", ok.Label);
        Assert.IsTrue(ok.DeltaE < 3);
        Assert.AreEqual(3, ok.Candidates.Count);
        Assert.IsTrue(ok.Candidates[0].DeltaE <= ok.Candidates[1].DeltaE && ok.Candidates[1].DeltaE <= ok.Candidates[2].DeltaE);
        Assert.AreEqual(EVisionDisplayTone.Ok, ok.DisplayItems.Single().Tone);
        StringAssert.Contains(ok.Summary, "红");

        var ng = ColorJudge.Judge(measured, references.Skip(1), 3, EColorDifference.Cie76, new RectangleGeometry(new PointD(0, 0), 10, 10));
        Assert.AreEqual(EAlgorithmStatus.InsufficientEvidence, ng.Status);
        Assert.AreEqual("no_match", ng.ReasonCode);
        Assert.AreEqual("", ng.Label);
        Assert.AreEqual(EVisionDisplayTone.Ng, ng.DisplayItems.Single().Tone);

        var none = ColorJudge.Judge(measured, Array.Empty<ColorReference>(), 3);
        Assert.AreEqual("no_match", none.ReasonCode);
        Assert.IsTrue(double.IsPositiveInfinity(none.DeltaE));
        Assert.AreEqual(0, none.DisplayItems.Count);

        Assert.ThrowsExactly<ArgumentException>(() => ColorJudge.Judge(measured, new[] { references[0], references[0] }, 3));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => ColorJudge.Judge(measured, references, 0));
    }
}
