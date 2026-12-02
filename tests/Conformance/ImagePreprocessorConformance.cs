using System;
using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Conformance;

/// <summary>
/// 预处理一致性：逐像素参考实现给出真值。反相、中值必须完全相同；灰度转换、Gaussian、增益偏置
/// 按契约允许引擎内部定点运算相差 ±1 个灰度级。
/// </summary>
public abstract class ImagePreprocessorConformance
{
    /// <summary>创建被测引擎。</summary>
    protected abstract IImagePreprocessor Create();

    private const int W = 37, H = 23;

    /// <summary>反相：255 − v。</summary>
    [TestMethod]
    public void Invert_IsExact()
    {
        var engine = Create();
        using var input = ConformanceImages.Random(W, H, 1);
        using var output = engine.Process(input, new ImagePreprocessingOptions(EImagePreprocessing.Invert));
        var source = ConformanceImages.Pixels(input);
        var actual = ConformanceImages.Pixels(output);
        for (int i = 0; i < source.Length; i++) Assert.AreEqual(255 - source[i], actual[i], $"i={i}");
        CollectionAssert.AreEqual(source, ConformanceImages.Pixels(input), "输入图像必须保持不变。");
    }

    /// <summary>彩色转灰度：Y = (R·4899 + G·9617 + B·1868 + 8192) >> 14，Alpha 不加权，允许 ±1。</summary>
    [TestMethod]
    public void Grayscale_FollowsFixedPointFormula()
    {
        var engine = Create();
        foreach (var layout in new[] { EPixelLayout.Bgr24, EPixelLayout.Rgb24, EPixelLayout.Bgra32, EPixelLayout.Rgba32 })
        {
            var info = new ImageInfo(W, H, layout);
            var bytes = new byte[info.ByteLength];
            new Random(2).NextBytes(bytes);
            using var input = VisionImage.CopyFrom(info, bytes);
            using var output = engine.Process(input, new ImagePreprocessingOptions(EImagePreprocessing.Grayscale));
            Assert.AreEqual(EPixelLayout.Gray8, output.Info.Layout);
            var actual = ConformanceImages.Pixels(output);
            int n = info.BytesPerPixel;
            bool rgb = layout == EPixelLayout.Rgb24 || layout == EPixelLayout.Rgba32;
            for (int i = 0; i < W * H; i++)
            {
                int c0 = bytes[i * n], c1 = bytes[i * n + 1], c2 = bytes[i * n + 2];
                int r = rgb ? c0 : c2, b = rgb ? c2 : c0;
                Assert.AreEqual((r * 4899 + c1 * 9617 + b * 1868 + 8192) >> 14, actual[i], 1.0, $"{layout} i={i}");
            }
        }
    }

    /// <summary>已是 Gray8 时灰度转换不改变像素；Gray16 必须走显式增益。</summary>
    [TestMethod]
    public void Grayscale_OfGrayKeepsPixels_AndRejectsGray16()
    {
        var engine = Create();
        using var input = ConformanceImages.Random(W, H, 3);
        using var output = engine.Process(input, new ImagePreprocessingOptions(EImagePreprocessing.Grayscale));
        CollectionAssert.AreEqual(ConformanceImages.Pixels(input), ConformanceImages.Pixels(output));
        using var sixteen = VisionImage.CopyFrom(new ImageInfo(4, 4, EPixelLayout.Gray16), new byte[32]);
        Assert.ThrowsExactly<NotSupportedException>(() => engine.Process(sixteen, new ImagePreprocessingOptions(EImagePreprocessing.Grayscale)));
    }

    /// <summary>非灰度输入不做隐式转换。</summary>
    [TestMethod]
    public void GrayOperations_RejectColor()
    {
        var engine = Create();
        using var color = VisionImage.CopyFrom(new ImageInfo(4, 4, EPixelLayout.Bgr24), new byte[48]);
        foreach (var op in new[] { EImagePreprocessing.Invert, EImagePreprocessing.Gaussian, EImagePreprocessing.Median, EImagePreprocessing.GainOffset })
            Assert.ThrowsExactly<NotSupportedException>(() => engine.Process(color, new ImagePreprocessingOptions(op)), op.ToString());
    }

    /// <summary>Gaussian：契约核 exp(−(i−c)²/2σ²) 归一化后可分离卷积，边界 Reflect101，允许 ±1。</summary>
    [TestMethod]
    public void Gaussian_MatchesReflect101Reference()
    {
        var engine = Create();
        using var input = ConformanceImages.Random(W, H, 4);
        var source = ConformanceImages.Pixels(input);
        foreach (var (size, sigma) in new[] { (3, 1.0), (5, 1.5), (7, 2.0) })
        {
            using var output = engine.Process(input, new ImagePreprocessingOptions(EImagePreprocessing.Gaussian, size, sigma));
            var actual = ConformanceImages.Pixels(output);
            var weights = new double[size];
            double sum = 0, center = (size - 1) / 2.0;
            for (int i = 0; i < size; i++) { weights[i] = Math.Exp(-(i - center) * (i - center) / (2 * sigma * sigma)); sum += weights[i]; }
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    double value = 0;
                    for (int j = 0; j < size; j++)
                        for (int i = 0; i < size; i++)
                            value += weights[j] * weights[i] / (sum * sum) * source[Reflect101(y + j - size / 2, H) * W + Reflect101(x + i - size / 2, W)];
                    Assert.AreEqual(Math.Round(value), actual[y * W + x], 1.0, $"size={size} x={x} y={y}");
                }
        }
    }

    /// <summary>中值：方形窗口，边界 Replicate，完全相同。</summary>
    [TestMethod]
    public void Median_MatchesReplicateReference()
    {
        var engine = Create();
        using var input = ConformanceImages.Random(W, H, 5);
        var source = ConformanceImages.Pixels(input);
        foreach (int size in new[] { 3, 5 })
        {
            using var output = engine.Process(input, new ImagePreprocessingOptions(EImagePreprocessing.Median, size));
            var actual = ConformanceImages.Pixels(output);
            var window = new byte[size * size];
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    int k = 0;
                    for (int j = 0; j < size; j++)
                        for (int i = 0; i < size; i++)
                            window[k++] = source[Clamp(y + j - size / 2, H) * W + Clamp(x + i - size / 2, W)];
                    Array.Sort(window);
                    Assert.AreEqual(window[window.Length / 2], actual[y * W + x], $"size={size} x={x} y={y}");
                }
        }
    }

    /// <summary>增益偏置：round(v·gain + offset) 饱和到 0..255，允许 ±1。</summary>
    [TestMethod]
    public void GainOffset_RoundsAndSaturates()
    {
        var engine = Create();
        using var input = ConformanceImages.Random(W, H, 6);
        var source = ConformanceImages.Pixels(input);
        using var output = engine.Process(input, new ImagePreprocessingOptions(EImagePreprocessing.GainOffset, gain: 1.7, offset: -40));
        var actual = ConformanceImages.Pixels(output);
        for (int i = 0; i < source.Length; i++)
            Assert.AreEqual(Math.Max(0, Math.Min(255, Math.Round(source[i] * 1.7 - 40))), actual[i], 1.0, $"i={i}");
    }

    /// <summary>Gray16 → Gray8：固定增益偏置，不自动拉伸，允许 ±1。</summary>
    [TestMethod]
    public void Gray16ToGray8_UsesFixedGainOffset()
    {
        var engine = Create();
        var info = new ImageInfo(W, H, EPixelLayout.Gray16);
        var bytes = new byte[info.ByteLength];
        new Random(7).NextBytes(bytes);
        using var input = VisionImage.CopyFrom(info, bytes);
        using var output = engine.Process(input, new ImagePreprocessingOptions(EImagePreprocessing.Gray16ToGray8, gain: 1 / 200.0, offset: 3));
        Assert.AreEqual(EPixelLayout.Gray8, output.Info.Layout);
        var actual = ConformanceImages.Pixels(output);
        for (int i = 0; i < W * H; i++)
        {
            int value = bytes[2 * i] | bytes[2 * i + 1] << 8;
            Assert.AreEqual(Math.Max(0, Math.Min(255, Math.Round(value / 200.0 + 3))), actual[i], 1.0, $"i={i}");
        }
    }

    private static int Reflect101(int i, int n)
    {
        while (i < 0 || i >= n) i = i < 0 ? -i : 2 * n - 2 - i;
        return i;
    }

    private static int Clamp(int i, int n) => Math.Max(0, Math.Min(n - 1, i));
}
