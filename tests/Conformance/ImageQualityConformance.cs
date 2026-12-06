using System;
using System.Collections.Generic;
using System.Linq;
using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Conformance;

/// <summary>清晰度一致性：与逐像素整数参考（4 邻域拉普拉斯、3×3 Sobel，图像最外一圈不参与）一致。</summary>
public abstract class SharpnessConformance
{
    /// <summary>创建被测引擎。</summary>
    protected abstract IImageSharpnessMeter Create();

    private static SharpnessResult Reference(string id, byte[] p, int w, int h, PixelBounds bounds, bool[]? mask)
    {
        long n = 0; double sum = 0, squares = 0, gradient = 0;
        int G(int x, int y) => p[y * w + x];
        for (int y = Math.Max(bounds.Y, 1); y < Math.Min(bounds.Y + bounds.Height, h - 1); y++)
            for (int x = Math.Max(bounds.X, 1); x < Math.Min(bounds.X + bounds.Width, w - 1); x++)
            {
                if (mask != null && !mask[y * w + x]) continue;
                long l = G(x, y - 1) + G(x, y + 1) + G(x - 1, y) + G(x + 1, y) - 4 * G(x, y);
                long gx = G(x + 1, y - 1) + 2 * G(x + 1, y) + G(x + 1, y + 1) - G(x - 1, y - 1) - 2 * G(x - 1, y) - G(x - 1, y + 1);
                long gy = G(x - 1, y + 1) + 2 * G(x, y + 1) + G(x + 1, y + 1) - G(x - 1, y - 1) - 2 * G(x, y - 1) - G(x + 1, y - 1);
                n++; sum += l; squares += l * l; gradient += gx * gx + gy * gy;
            }
        return SharpnessResult.FromSums(id, n, sum, squares, gradient);
    }

    private static void Same(SharpnessResult expected, SharpnessResult actual, string context)
    {
        Assert.AreEqual(expected.PixelCount, actual.PixelCount, context + " 像素数");
        Assert.AreEqual(expected.LaplacianVariance, actual.LaplacianVariance, 1e-6 * Math.Max(1, expected.LaplacianVariance), context + " 拉普拉斯方差");
        Assert.AreEqual(expected.Tenengrad, actual.Tenengrad, 1e-6 * Math.Max(1, expected.Tenengrad), context + " Tenengrad");
    }

    [TestMethod]
    public void MatchesReference_AtBorderInsideAndWithMask()
    {
        var engine = Create();
        const int w = 61, h = 47;
        using var image = ConformanceImages.Gray(w, h, (x, y) =>
            (int)(128 + 90 * Math.Sin(x * .45) * Math.Cos(y * .3)) + (int)((uint)(x * 73856093 ^ y * 19349663) % 21) - 10);
        using var frame = new ImageFrame("sharp", image);
        var pixels = ConformanceImages.Pixels(image);
        var mask = new bool[w * h];
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) mask[y * w + x] = (x - 30) * (x - 30) + (y - 22) * (y - 22) < 300 && (x + y) % 4 != 0;
        var region = ConformanceImages.Region(mask, w, h);
        foreach (var bounds in new[] { new PixelBounds(0, 0, w, h), new PixelBounds(7, 5, 40, 30), new PixelBounds(0, 10, 20, 37) })
            foreach (bool useMask in new[] { false, true })
            {
                var expected = Reference("sharp", pixels, w, h, bounds, useMask ? mask : null);
                Assert.IsTrue(expected.PixelCount > 0);
                Same(expected, engine.Measure(frame, bounds, useMask ? region : null), $"{bounds} 掩码={useMask}");
            }
    }

    [TestMethod]
    public void BlurLowersBothMeasures_AndBorderOnlyRangeIsEmpty()
    {
        var engine = Create();
        const int w = 64, h = 48;
        using var sharp = ConformanceImages.Gray(w, h, (x, y) => (x / 4 + y / 4) % 2 == 0 ? 40 : 210);
        var blurPixels = ConformanceImages.Pixels(sharp);
        using var blurred = ConformanceImages.Gray(w, h, (x, y) =>
        {
            int s = 0, c = 0;
            for (int dy = -2; dy <= 2; dy++) for (int dx = -2; dx <= 2; dx++)
            {
                int xx = Math.Max(0, Math.Min(w - 1, x + dx)), yy = Math.Max(0, Math.Min(h - 1, y + dy));
                s += blurPixels[yy * w + xx]; c++;
            }
            return s / c;
        });
        using var a = new ImageFrame("a", sharp);
        using var b = new ImageFrame("b", blurred);
        var all = new PixelBounds(0, 0, w, h);
        var ra = engine.Measure(a, all); var rb = engine.Measure(b, all);
        Assert.IsTrue(ra.LaplacianVariance > 2 * rb.LaplacianVariance, $"{ra} vs {rb}");
        Assert.IsTrue(ra.Tenengrad > 2 * rb.Tenengrad, $"{ra} vs {rb}");
        var empty = engine.Measure(a, new PixelBounds(0, 0, w, 1));
        Assert.AreEqual(0, empty.PixelCount); Assert.AreEqual(0, empty.Tenengrad);
    }
}

/// <summary>多帧平均一致性：逐像素等于 floor((Σ + ⌊N/2⌋) / N)。</summary>
public abstract class ImageAveragerConformance
{
    /// <summary>创建被测引擎。</summary>
    protected abstract IImageAverager Create();

    [TestMethod]
    public void MatchesRoundHalfUpMean_ForSeveralFrameCounts()
    {
        var engine = Create();
        const int w = 37, h = 23;
        foreach (int n in new[] { 2, 3, 4, 7, 64 })
        {
            var images = Enumerable.Range(0, n).Select(i => ConformanceImages.Random(w, h, 100 + i)).ToList();
            try
            {
                var pixels = images.Select(ConformanceImages.Pixels).ToArray();
                using var result = engine.Average(images);
                Assert.AreEqual(EPixelLayout.Gray8, result.Info.Layout);
                var actual = ConformanceImages.Pixels(result);
                for (int p = 0; p < w * h; p++)
                {
                    int sum = 0; foreach (var px in pixels) sum += px[p];
                    int expected = (sum + n / 2) / n;
                    if (actual[p] != expected) Assert.Fail($"N={n} 像素 {p}: Σ={sum} 期望 {expected}，实际 {actual[p]}。");
                }
            }
            finally { foreach (var image in images) image.Dispose(); }
        }
    }

    [TestMethod]
    public void HalfwayValuesRoundUp()
    {
        var engine = Create();
        using var a = ConformanceImages.Gray(4, 1, (x, y) => new[] { 0, 1, 254, 100 }[x]);
        using var b = ConformanceImages.Gray(4, 1, (x, y) => new[] { 1, 2, 255, 101 }[x]);
        using var result = engine.Average(new[] { a, b });
        CollectionAssert.AreEqual(new byte[] { 1, 2, 255, 101 }, ConformanceImages.Pixels(result));
    }

    [TestMethod]
    public void RejectsBadInput()
    {
        var engine = Create();
        using var a = ConformanceImages.Random(8, 8, 1);
        using var b = ConformanceImages.Random(9, 8, 2);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => engine.Average(new[] { a }));
        Assert.ThrowsExactly<ArgumentException>(() => engine.Average(new[] { a, b }));
    }
}
