using System;
using System.Collections.Generic;
using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Conformance;

/// <summary>契约参考实现：Reflect101 取样、精确窗口均值和精确高斯卷积。</summary>
internal static class CorrectionReference
{
    public static int Reflect(int i, int length)
    {
        if (length == 1) return 0;
        while (i < 0 || i >= length) i = i < 0 ? -i : 2 * length - 2 - i;
        return i;
    }

    /// <summary>round(窗口均值)，整数算术：floor((2S + n) / 2n)。</summary>
    public static int[] LocalMean(byte[] p, int w, int h, int r)
    {
        var result = new int[w * h]; long n = (2L * r + 1) * (2L * r + 1);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                long s = 0;
                for (int dy = -r; dy <= r; dy++)
                {
                    int row = Reflect(y + dy, h) * w;
                    for (int dx = -r; dx <= r; dx++) s += p[row + Reflect(x + dx, w)];
                }
                result[y * w + x] = (int)((2 * s + n) / (2 * n));
            }
        return result;
    }

    /// <summary>可分离高斯（核 ±ceil(4σ)，归一化），Reflect101。</summary>
    public static double[] Gaussian(double[] p, int w, int h, double sigma)
    {
        int half = (int)Math.Ceiling(4 * sigma);
        var k = new double[2 * half + 1]; double sum = 0;
        for (int i = -half; i <= half; i++) sum += k[i + half] = Math.Exp(-i * i / (2 * sigma * sigma));
        for (int i = 0; i < k.Length; i++) k[i] /= sum;
        var tmp = new double[w * h]; var result = new double[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double v = 0; for (int i = -half; i <= half; i++) v += k[i + half] * p[y * w + Reflect(x + i, w)];
                tmp[y * w + x] = v;
            }
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double v = 0; for (int i = -half; i <= half; i++) v += k[i + half] * tmp[Reflect(y + i, h) * w + x];
                result[y * w + x] = v;
            }
        return result;
    }
}

/// <summary>灰度直方图一致性：计数必须与逐像素统计完全一致。</summary>
public abstract class ImageHistogramConformance
{
    /// <summary>创建被测引擎。</summary>
    protected abstract IImageHistogramProvider Create();

    [TestMethod]
    public void Counts_MatchReference_InBoundsAndMask()
    {
        var engine = Create();
        const int w = 53, h = 41;
        using var image = ConformanceImages.Random(w, h, 11);
        var pixels = ConformanceImages.Pixels(image);
        var bounds = new PixelBounds(5, 3, 40, 30);
        var mask = new bool[w * h];
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) mask[y * w + x] = (x - 20) * (x - 20) + (y - 18) * (y - 18) < 200 && (x + y) % 7 != 0;
        var region = ConformanceImages.Region(mask, w, h);
        foreach (var useMask in new[] { false, true })
        {
            var expected = new long[256];
            for (int y = bounds.Y; y < bounds.Y + bounds.Height; y++)
                for (int x = bounds.X; x < bounds.X + bounds.Width; x++)
                    if (!useMask || mask[y * w + x]) expected[pixels[y * w + x]]++;
            var histogram = engine.Compute(image, bounds, useMask ? region : null);
            CollectionAssert.AreEqual(expected, new List<long>(histogram.Counts), useMask ? "掩码" : "矩形");
        }
    }

    [TestMethod]
    public void EmptyMask_GivesEmptyHistogram()
    {
        var engine = Create();
        using var image = ConformanceImages.Random(16, 16, 2);
        var histogram = engine.Compute(image, new PixelBounds(0, 0, 8, 8), new RegionGeometry(new[] { new RegionRun(12, 10, 14) }));
        Assert.AreEqual(0L, histogram.Total);
        Assert.AreEqual(-1, histogram.OtsuThreshold());
    }

    [TestMethod]
    public void RejectsColor()
    {
        var engine = Create();
        using var color = VisionImage.CopyFrom(new ImageInfo(4, 4, EPixelLayout.Bgr24), new byte[48]);
        Assert.ThrowsExactly<NotSupportedException>(() => engine.Compute(color, new PixelBounds(0, 0, 4, 4)));
    }
}

/// <summary>动态阈值一致性：与整数参考逐像素完全一致，包括原图边界的镜像。</summary>
public abstract class DynamicThresholdConformance
{
    /// <summary>创建被测引擎。</summary>
    protected abstract IRegionDynamicThreshold Create();

    private static IImageSource Scene(int w, int h) => ConformanceImages.Gray(w, h, (x, y) =>
    {
        // 光照斜坡 + 噪声 + 亮点、暗点
        int noise = (int)((uint)(x * 73856093 ^ y * 19349663) % 9) - 4;
        int value = 60 + x + y / 2 + noise;
        if ((x - 12) * (x - 12) + (y - 10) * (y - 10) <= 6) value += 40;
        if ((x - 40) * (x - 40) + (y - 25) * (y - 25) <= 8) value -= 35;
        if (x <= 1 && y >= 20 && y < 24) value += 30; // 贴着图像左边界的亮缺陷，检验镜像
        return value;
    });

    [TestMethod]
    public void MatchesReference_AllPolarities_AtImageBorderAndInside()
    {
        var engine = Create();
        const int w = 57, h = 43;
        using var image = Scene(w, h);
        using var frame = new ImageFrame("dyn", image);
        var pixels = ConformanceImages.Pixels(image);
        foreach (int radius in new[] { 1, 3, 7 })
        {
            var mean = CorrectionReference.LocalMean(pixels, w, h, radius);
            foreach (var bounds in new[] { new PixelBounds(0, 0, w, h), new PixelBounds(9, 6, 30, 25) })
                foreach (EDynamicThresholdPolarity polarity in Enum.GetValues(typeof(EDynamicThresholdPolarity)))
                {
                    const int offset = 12;
                    var expected = new HashSet<(int X, int Y)>();
                    for (int y = bounds.Y; y < bounds.Y + bounds.Height; y++)
                        for (int x = bounds.X; x < bounds.X + bounds.Width; x++)
                        {
                            int d = pixels[y * w + x] - mean[y * w + x];
                            bool hit = polarity == EDynamicThresholdPolarity.Light ? d >= offset : polarity == EDynamicThresholdPolarity.Dark ? -d >= offset : Math.Abs(d) >= offset;
                            if (hit) expected.Add((x, y));
                        }
                    var result = engine.Threshold(frame, bounds, radius, offset, polarity);
                    Assert.AreEqual("dyn", result.FrameId);
                    ConformanceImages.AssertSameRegion(expected, result.Region, $"r={radius} {bounds} {polarity}");
                }
        }
    }

    [TestMethod]
    public void Mask_IsIntersected()
    {
        var engine = Create();
        using var image = Scene(57, 43);
        using var frame = new ImageFrame("dyn", image);
        var mask = new RegionGeometry(new[] { new RegionRun(10, 8, 16), new RegionRun(11, 8, 16) });
        var all = ConformanceImages.Set(engine.Threshold(frame, new PixelBounds(0, 0, 57, 43), 3, 12, EDynamicThresholdPolarity.Light).Region);
        var masked = engine.Threshold(frame, new PixelBounds(0, 0, 57, 43), 3, 12, EDynamicThresholdPolarity.Light, mask);
        all.IntersectWith(ConformanceImages.Set(mask));
        Assert.IsTrue(all.Count > 0, "亮点应在掩码内");
        ConformanceImages.AssertSameRegion(all, masked.Region, "掩码");
    }

    [TestMethod]
    public void RejectsBadParameters()
    {
        var engine = Create();
        using var image = Scene(20, 20);
        using var frame = new ImageFrame("dyn", image);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => engine.Threshold(frame, new PixelBounds(0, 0, 20, 20), 0, 5, EDynamicThresholdPolarity.Light));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => engine.Threshold(frame, new PixelBounds(0, 0, 20, 20), 20, 5, EDynamicThresholdPolarity.Light));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => engine.Threshold(frame, new PixelBounds(0, 0, 20, 20), 2, 0, EDynamicThresholdPolarity.Light));
    }
}

/// <summary>平场校正一致性：与模型的托管参考相差不超过 1 个灰度级，暗角下的均匀物体被校平。</summary>
public abstract class FlatFieldConformance
{
    /// <summary>创建被测引擎。</summary>
    protected abstract IFlatFieldCorrector Create();

    private const int W = 64, H = 48;

    private static double Vignette(int x, int y) { double dx = (x - 31.5) / 32, dy = (y - 23.5) / 24; return 1 - .45 * (dx * dx + dy * dy) / 2; }

    [TestMethod]
    public void Correct_MatchesModel_AndFlattensVignetting()
    {
        var engine = Create();
        using var white = ConformanceImages.Gray(W, H, (x, y) => (int)Math.Round(10 + 200 * Vignette(x, y)));
        using var dark = ConformanceImages.Gray(W, H, (x, y) => 10 + (x + y) % 3);
        foreach (var useDark in new[] { false, true })
        {
            var model = FlatFieldModel.Create(white, useDark ? dark : null, target: useDark ? 180 : 0, maximumGain: 4);
            // 均匀反射率 0.5 的物体 + 小纹理
            using var scene = ConformanceImages.Gray(W, H, (x, y) => (int)Math.Round(10 + 100 * Vignette(x, y) + ((x / 4 + y / 4) % 2 == 0 ? 20 : 0) * Vignette(x, y)));
            using var corrected = engine.Correct(scene, model);
            var input = ConformanceImages.Pixels(scene); var output = ConformanceImages.Pixels(corrected);
            for (int i = 0; i < input.Length; i++)
                Assert.IsTrue(Math.Abs(output[i] - model.Correct(i, input[i])) <= 1, $"像素 {i}: {output[i]} vs {model.Correct(i, input[i])}");
            // 反射率恒为 0.5 的物体：白参考按同一暗角和暗电流成像，校正后应处处接近 目标/2。
            using var uniform = ConformanceImages.Gray(W, H, (x, y) => (useDark ? 10 + (x + y) % 3 : 0) + (int)Math.Round((10 + 200 * Vignette(x, y) - (useDark ? 10 + (x + y) % 3 : 0)) * .5));
            var flat = ConformanceImages.Pixels(engine.Correct(uniform, model));
            foreach (var v in flat) Assert.AreEqual(model.Target / 2, v, 2.5, "暗角应被校平");
        }
    }

    [TestMethod]
    public void Saturates_AndRespectsMaximumGain()
    {
        var engine = Create();
        using var white = ConformanceImages.Gray(W, H, (x, y) => x < 8 ? 5 : 100);
        var model = FlatFieldModel.Create(white, target: 200, maximumGain: 3);
        using var scene = ConformanceImages.Gray(W, H, (x, y) => x < 8 ? 50 : 150);
        var output = ConformanceImages.Pixels(engine.Correct(scene, model));
        Assert.AreEqual(150, output[0], 1);       // 增益上限 3：50·3
        Assert.AreEqual(255, output[20]);         // 150·2 饱和
    }

    [TestMethod]
    public void RejectsSizeMismatch()
    {
        var engine = Create();
        using var white = ConformanceImages.Gray(W, H, (x, y) => 100);
        var model = FlatFieldModel.Create(white);
        using var other = ConformanceImages.Gray(W + 1, H, (x, y) => 100);
        Assert.ThrowsExactly<ArgumentException>(() => engine.Correct(other, model));
    }
}

/// <summary>频带滤波一致性：与精确高斯卷积（Reflect101）的差不超过契约的 2 个灰度级。</summary>
public abstract class BandPassConformance
{
    /// <summary>创建被测引擎。</summary>
    protected abstract IImageBandPassFilter Create();

    private static IImageSource Scene(int w, int h) => ConformanceImages.Gray(w, h, (x, y) =>
    {
        int noise = (int)((uint)(x * 2654435761u ^ y * 40503u) % 17) - 8;
        double illumination = 80 + 90.0 * x / w + 30.0 * Math.Sin(y / 13.0);
        int step = x > w / 2 && y > h / 3 ? 50 : 0;
        return (int)Math.Round(illumination + step + noise);
    });

    private void Check(int w, int h, double low, double high, double gain, double offset, double tolerance)
    {
        var engine = Create();
        using var image = Scene(w, h);
        var pixels = ConformanceImages.Pixels(image);
        var real = Array.ConvertAll(pixels, v => (double)v);
        var l = low > 0 ? CorrectionReference.Gaussian(real, w, h, low) : real;
        var hp = high > 0 ? CorrectionReference.Gaussian(real, w, h, high) : new double[real.Length];
        using var output = engine.Filter(image, low, high, gain, offset);
        Assert.AreEqual(w, output.Info.Width); Assert.AreEqual(h, output.Info.Height);
        var actual = ConformanceImages.Pixels(output);
        double worst = 0; int at = -1;
        for (int i = 0; i < actual.Length; i++)
        {
            double expected = Math.Max(0, Math.Min(255, gain * (l[i] - hp[i]) + offset));
            double error = Math.Abs(actual[i] - expected);
            if (error > worst) { worst = error; at = i; }
        }
        Assert.IsTrue(worst <= tolerance, $"低通σ={low} 高通σ={high}: 最大误差 {worst:F2} 在 ({at % w},{at / w})");
    }

    [TestMethod] public void LowPass_Small() => Check(64, 48, 1.5, 0, 1, 0, 1.5);
    [TestMethod] public void LowPass_WithGainOffset() => Check(64, 48, 2, 0, 1, -20, 2.5);
    [TestMethod] public void HighPass_Small() => Check(64, 48, 0, 4, 1, 128, 2.5);
    [TestMethod] public void BandPass_Small() => Check(64, 48, 1, 6, 2, 128, 4.5);
    [TestMethod] public void HighPass_LargeSigma() => Check(240, 180, 0, 24, 1, 128, 2.5);
    [TestMethod] public void LowPass_LargeSigma() => Check(240, 180, 30, 0, 1, 0, 2.5);
    [TestMethod] public void HighPass_SigmaLargerThanImage() => Check(37, 29, 0, 50, 1, 128, 2.5);

    [TestMethod]
    public void RejectsBadSigmas()
    {
        var engine = Create();
        using var image = Scene(16, 16);
        Assert.ThrowsExactly<ArgumentException>(() => engine.Filter(image, 0, 0));
        Assert.ThrowsExactly<ArgumentException>(() => engine.Filter(image, 5, 3));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => engine.Filter(image, .1, 0));
    }
}
