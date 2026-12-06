using System;
using System.Collections.Generic;
using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Conformance;

/// <summary>彩色合成图与中立 HSV 参考。</summary>
internal static class ColorImages
{
    /// <summary>调色板：色相、饱和度、明度都离测试阈值足够远（不受 8 位量化影响）。</summary>
    public static readonly (int R, int G, int B)[] Palette =
    {
        (220, 30, 40), (230, 140, 20), (210, 200, 30), (40, 180, 60),
        (30, 170, 200), (40, 50, 210), (200, 40, 190), (240, 60, 90),
        (90, 10, 15), (128, 128, 128), (240, 235, 230), (200, 170, 170)
    };

    /// <summary>4×3 色块（每块 7×6）加每像素 ±3 的确定性扰动；返回 RGB 三元组数组与图像。</summary>
    public static IImageSource Patches(EPixelLayout layout, out (int R, int G, int B)[] rgb)
    {
        const int w = 28, h = 18;
        rgb = new (int, int, int)[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var c = Palette[y / 6 * 4 + x / 7];
                int J(int k) => (x * 7 + y * 13 + k * 5) % 7 - 3;
                rgb[y * w + x] = (Clamp(c.R + J(0)), Clamp(c.G + J(1)), Clamp(c.B + J(2)));
            }
        return Image(layout, w, h, rgb);
    }

    /// <summary>伪随机彩色图。</summary>
    public static IImageSource Random(EPixelLayout layout, int w, int h, int seed, out (int R, int G, int B)[] rgb)
    {
        var random = new System.Random(seed);
        rgb = new (int, int, int)[w * h];
        for (int i = 0; i < rgb.Length; i++) rgb[i] = (random.Next(256), random.Next(256), random.Next(256));
        return Image(layout, w, h, rgb);
    }

    public static IImageSource Image(EPixelLayout layout, int w, int h, (int R, int G, int B)[] rgb)
    {
        var info = new ImageInfo(w, h, layout);
        int bpp = info.BytesPerPixel;
        var bytes = new byte[info.ByteLength];
        bool bgr = layout == EPixelLayout.Bgr24 || layout == EPixelLayout.Bgra32;
        for (int i = 0; i < rgb.Length; i++)
        {
            var (r, g, b) = rgb[i];
            bytes[i * bpp] = (byte)(bgr ? b : r); bytes[i * bpp + 1] = (byte)g; bytes[i * bpp + 2] = (byte)(bgr ? r : b);
            if (bpp == 4) bytes[i * bpp + 3] = (byte)(i * 37 % 256); // Alpha 不参与
        }
        return VisionImage.CopyFrom(info, bytes);
    }

    private static int Clamp(int v) => Math.Max(0, Math.Min(255, v));

    /// <summary>中立 8 位 HSV：H8 = round(H·256/360) mod 256，S8 = round(255·(max−min)/max)，V8 = max。</summary>
    public static (int H, int S, int V) Hsv8((int R, int G, int B) c)
    {
        var hsv = ColorMath.ToHsv(c.R, c.G, c.B);
        int max = Math.Max(c.R, Math.Max(c.G, c.B)), min = Math.Min(c.R, Math.Min(c.G, c.B));
        int s = max == 0 ? 0 : (int)Math.Round(255.0 * (max - min) / max, MidpointRounding.AwayFromZero);
        return ((int)Math.Round(hsv.Hue * 256 / 360, MidpointRounding.AwayFromZero) % 256, s, max);
    }
}

/// <summary>颜色通道一致性：R/G/B/明度逐像素相同，色相与饱和度最多差 1 级（色相按圈计）。</summary>
public abstract class ColorChannelConformance
{
    /// <summary>创建被测引擎。</summary>
    protected abstract IColorChannelExtractor Create();

    [TestMethod]
    public void Channels_MatchNeutralDefinition_AllColorLayouts()
    {
        var engine = Create();
        const int w = 37, h = 29;
        foreach (var layout in new[] { EPixelLayout.Bgr24, EPixelLayout.Rgb24, EPixelLayout.Bgra32, EPixelLayout.Rgba32 })
        {
            using var image = ColorImages.Random(layout, w, h, 5 + (int)layout, out var rgb);
            foreach (EColorChannel channel in Enum.GetValues(typeof(EColorChannel)))
            {
                using var result = engine.Extract(image, channel);
                Assert.AreEqual(EPixelLayout.Gray8, result.Info.Layout);
                Assert.AreEqual(w, result.Info.Width); Assert.AreEqual(h, result.Info.Height);
                var pixels = ConformanceImages.Pixels(result);
                for (int i = 0; i < rgb.Length; i++)
                {
                    var hsv = ColorImages.Hsv8(rgb[i]);
                    int expected = channel switch
                    {
                        EColorChannel.Red => rgb[i].R, EColorChannel.Green => rgb[i].G, EColorChannel.Blue => rgb[i].B,
                        EColorChannel.Hue => hsv.H, EColorChannel.Saturation => hsv.S, _ => hsv.V
                    };
                    int d = Math.Abs(pixels[i] - expected);
                    if (channel == EColorChannel.Hue) d = Math.Min(d, 256 - d);
                    int allowed = channel == EColorChannel.Hue || channel == EColorChannel.Saturation ? 1 : 0;
                    if (d > allowed) Assert.Fail($"{layout} {channel} 像素 {i} RGB{rgb[i]}: 期望 {expected}，实际 {pixels[i]}。");
                }
            }
        }
    }

    [TestMethod]
    public void RejectsGrayImages()
    {
        var engine = Create();
        using var gray = ConformanceImages.Random(8, 8, 1);
        Assert.ThrowsExactly<NotSupportedException>(() => engine.Extract(gray, EColorChannel.Red));
    }
}

/// <summary>颜色提取一致性：调色板颜色离阈值足够远，选中像素集合必须与连续 HSV 参考完全相同。</summary>
public abstract class ColorExtractorConformance
{
    /// <summary>创建被测引擎。</summary>
    protected abstract IColorExtractor Create();

    private static readonly HsvRange[] Ranges =
    {
        new HsvRange(340, 20, .5, 1, .5, 1),   // 红色（跨 0°）
        new HsvRange(90, 150, .3, 1, .2, 1),   // 绿色
        new HsvRange(0, 360, 0, .1, .4, 1),    // 灰白（不限色相）
        new HsvRange(180, 200, 0, 1, 0, 1),    // 青色
        new HsvRange(0, 360, 0, 1, 0, 1)       // 全部
    };

    [TestMethod]
    public void Selection_MatchesContinuousReference_WithBoundsAndMask()
    {
        var engine = Create();
        const int w = 28, h = 18;
        var mask = new bool[w * h];
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) mask[y * w + x] = (x + 2 * y) % 5 != 0;
        var maskRegion = ConformanceImages.Region(mask, w, h);
        foreach (var layout in new[] { EPixelLayout.Bgr24, EPixelLayout.Rgb24, EPixelLayout.Bgra32 })
        {
            using var image = ColorImages.Patches(layout, out var rgb);
            using var frame = new ImageFrame("color", image);
            foreach (var bounds in new[] { new PixelBounds(0, 0, w, h), new PixelBounds(3, 2, 20, 13) })
                foreach (bool useMask in new[] { false, true })
                    for (int k = 0; k < Ranges.Length; k++)
                    {
                        var expected = new HashSet<(int X, int Y)>();
                        for (int y = bounds.Y; y < bounds.Y + bounds.Height; y++)
                            for (int x = bounds.X; x < bounds.X + bounds.Width; x++)
                            {
                                if (useMask && !mask[y * w + x]) continue;
                                var c = rgb[y * w + x];
                                if (Ranges[k].Contains(ColorMath.ToHsv(c.R, c.G, c.B))) expected.Add((x, y));
                            }
                        var result = engine.Extract(frame, bounds, Ranges[k], useMask ? maskRegion : null);
                        Assert.AreEqual("color", result.FrameId);
                        Assert.AreEqual(w, result.Width);
                        if (k < 4) Assert.IsTrue(expected.Count > 0 && expected.Count < bounds.Width * bounds.Height, "测试数据应部分选中。");
                        ConformanceImages.AssertSameRegion(expected, result.Region, $"{layout} 范围{k} {bounds} 掩码={useMask}");
                    }
        }
    }

    [TestMethod]
    public void EmptyHueRange_SelectsNothing_AndGrayIsRejected()
    {
        var engine = Create();
        using var image = ColorImages.Patches(EPixelLayout.Bgr24, out _);
        using var frame = new ImageFrame("color", image);
        var result = engine.Extract(frame, new PixelBounds(0, 0, 28, 18), new HsvRange(100.1, 100.2));
        Assert.AreEqual(0, result.Region.Runs.Count);
        using var gray = ConformanceImages.Random(8, 8, 1);
        using var grayFrame = new ImageFrame("gray", gray);
        Assert.ThrowsExactly<NotSupportedException>(() => engine.Extract(grayFrame, new PixelBounds(0, 0, 8, 8), new HsvRange(0, 360)));
    }
}

/// <summary>颜色统计一致性：均值与逐像素求和一致。</summary>
public abstract class ColorAnalyzerConformance
{
    /// <summary>创建被测引擎。</summary>
    protected abstract IColorAnalyzer Create();

    [TestMethod]
    public void Means_MatchReference_ForColorAndGray_WithMask()
    {
        var engine = Create();
        const int w = 41, h = 33;
        var bounds = new PixelBounds(4, 3, 30, 25);
        var mask = new bool[w * h];
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) mask[y * w + x] = (x - 18) * (x - 18) + (y - 15) * (y - 15) < 120;
        var region = ConformanceImages.Region(mask, w, h);
        foreach (var layout in new[] { EPixelLayout.Bgr24, EPixelLayout.Rgb24, EPixelLayout.Bgra32, EPixelLayout.Rgba32, EPixelLayout.Gray8 })
        {
            (int R, int G, int B)[] rgb;
            IImageSource image;
            if (layout == EPixelLayout.Gray8)
            {
                image = ConformanceImages.Random(w, h, 9);
                var gray = ConformanceImages.Pixels(image);
                rgb = new (int, int, int)[w * h];
                for (int i = 0; i < gray.Length; i++) rgb[i] = (gray[i], gray[i], gray[i]);
            }
            else image = ColorImages.Random(layout, w, h, 3, out rgb);
            using (image)
            using (var frame = new ImageFrame("mean", image))
                foreach (bool useMask in new[] { false, true })
                {
                    long n = 0, r = 0, g = 0, b = 0;
                    for (int y = bounds.Y; y < bounds.Y + bounds.Height; y++)
                        for (int x = bounds.X; x < bounds.X + bounds.Width; x++)
                        {
                            if (useMask && !mask[y * w + x]) continue;
                            var c = rgb[y * w + x]; n++; r += c.R; g += c.G; b += c.B;
                        }
                    var result = engine.Analyze(frame, bounds, default, useMask ? region : null);
                    Assert.AreEqual(n, result.PixelCount, $"{layout} 像素数");
                    Assert.AreEqual((double)r / n, result.Red, 1e-6, $"{layout} 红");
                    Assert.AreEqual((double)g / n, result.Green, 1e-6, $"{layout} 绿");
                    Assert.AreEqual((double)b / n, result.Blue, 1e-6, $"{layout} 蓝");
                }
        }
    }

    [TestMethod]
    public void EmptyMask_Throws()
    {
        var engine = Create();
        using var image = ColorImages.Random(EPixelLayout.Bgr24, 10, 10, 1, out _);
        using var frame = new ImageFrame("mean", image);
        var outside = new RegionGeometry(new[] { new RegionRun(0, 0, 2) });
        Assert.ThrowsExactly<InvalidOperationException>(() => engine.Analyze(frame, new PixelBounds(5, 5, 4, 4), default, outside));
    }
}
