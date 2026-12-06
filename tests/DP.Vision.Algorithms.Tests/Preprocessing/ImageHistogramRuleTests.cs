using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Algorithms.Tests;

/// <summary>直方图统计量与自动阈值规则（与引擎无关）。</summary>
[TestClass]
public sealed class ImageHistogramRuleTests
{
    private static ImageHistogram Histogram(Func<int, long> count) => new(Enumerable.Range(0, 256).Select(count).ToArray());

    [TestMethod]
    public void Statistics()
    {
        var h = Histogram(g => g == 10 ? 3 : g == 20 ? 1 : 0);
        Assert.AreEqual(4L, h.Total);
        Assert.AreEqual(12.5, h.Mean, 1e-12);
        Assert.AreEqual(Math.Sqrt((3 * 6.25 + 56.25) / 4), h.StandardDeviation, 1e-12);
        Assert.AreEqual((10, 20), (h.Minimum, h.Maximum));
        Assert.AreEqual(10, h.Percentile(0)); Assert.AreEqual(10, h.Percentile(.75)); Assert.AreEqual(20, h.Percentile(.76)); Assert.AreEqual(20, h.Percentile(1));
        var empty = Histogram(_ => 0);
        Assert.IsTrue(double.IsNaN(empty.Mean));
        Assert.AreEqual((-1, -1, -1), (empty.OtsuThreshold(), empty.TriangleThreshold(), empty.Percentile(.5)));
    }

    [TestMethod]
    public void Otsu_MatchesBruteForce_AndBreaksTiesLow()
    {
        var random = new Random(3);
        for (int trial = 0; trial < 20; trial++)
        {
            var counts = new long[256];
            for (int i = 0; i < 2000; i++) counts[Math.Max(0, Math.Min(255, (int)(random.NextDouble() < .4 ? 60 + 15 * Gauss(random) : 170 + 25 * Gauss(random))))]++;
            var h = new ImageHistogram(counts);
            double best = -1; int expected = -1;
            for (int t = 0; t < 255; t++)
            {
                double w0 = counts.Take(t + 1).Sum(), w1 = counts.Skip(t + 1).Sum();
                if (w0 == 0 || w1 == 0) continue;
                double m0 = Enumerable.Range(0, t + 1).Sum(g => (double)g * counts[g]) / w0, m1 = Enumerable.Range(t + 1, 255 - t).Sum(g => (double)g * counts[g]) / w1;
                double between = w0 * w1 * (m0 - m1) * (m0 - m1);
                if (between > best * (1 + 1e-12)) { best = between; expected = t; }
            }
            Assert.AreEqual(expected, h.OtsuThreshold(), $"trial {trial}");
            Assert.IsTrue(expected > 80 && expected < 160, $"双峰之间：{expected}");
        }
        Assert.AreEqual(50, Histogram(g => g == 50 || g == 200 ? 100 : 0).OtsuThreshold());
        Assert.AreEqual(77, Histogram(g => g == 77 ? 9 : 0).OtsuThreshold());
    }

    [TestMethod]
    public void Triangle_FindsKneeOfTail_AndIsMirrorSymmetric()
    {
        // 背景峰在 40，亮侧长尾线性下降到 200，150 以后有一小簇目标。
        long Count(int g) => g < 30 ? 0 : g <= 40 ? 100 * (g - 29) : g <= 200 ? Math.Max(1, 1100 - 25 * (g - 40)) : 0;
        var bright = Histogram(Count);
        int t = bright.TriangleThreshold();
        Assert.IsTrue(t > 40 && t < 200, $"阈值 {t}");
        var dark = Histogram(g => Count(255 - g));
        Assert.AreEqual(254, t + dark.TriangleThreshold(), "镜像直方图的阈值应镜像（亮类含拐点）");
        Assert.AreEqual(t, bright.Threshold(EAutoThresholdMethod.Triangle));
        Assert.AreEqual(12, Histogram(g => g == 12 ? 5 : 0).TriangleThreshold());
    }

    [TestMethod]
    public void RejectsBadInput()
    {
        Assert.ThrowsExactly<ArgumentException>(() => new ImageHistogram(new long[255]));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Histogram(_ => 1).Percentile(1.5));
    }

    private static double Gauss(Random random) => Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
}
