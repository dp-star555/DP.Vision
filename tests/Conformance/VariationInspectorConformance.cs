using System;
using System.Collections.Generic;
using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Conformance;

/// <summary>差异模型比较一致性：与 <see cref="VariationLimits"/> 的托管参考逐像素完全一致。</summary>
public abstract class VariationInspectorConformance
{
    /// <summary>创建被测引擎。</summary>
    protected abstract IVariationInspector Create();

    private const int W = 48, H = 36;

    private static IImageSource Good(int seed) => ConformanceImages.Gray(W, H, (x, y) =>
    {
        int noise = (int)((uint)((x + 1) * 73856093 ^ (y + 1) * 19349663 ^ seed * 83492791) % 7) - 3;
        return (x >= 12 && x < 30 && y >= 8 && y < 24 ? 180 : 70) + noise;
    });

    [TestMethod]
    public void MatchesReference_InBoundsAndMask()
    {
        var engine = Create();
        var goods = new List<IImageSource>();
        for (int i = 0; i < 5; i++) goods.Add(Good(i));
        var model = VariationModel.Train(goods);
        foreach (var good in goods) good.Dispose();
        var limits = model.Prepare(8, 2.5);
        using var test = ConformanceImages.Gray(W, H, (x, y) =>
        {
            int value = (x >= 12 && x < 30 && y >= 8 && y < 24 ? 180 : 70) + (x * 7 + y * 3) % 9 - 4;
            if (x >= 3 && x < 6 && y >= 3 && y < 6) value += 60;     // 亮点
            if (x >= 20 && x < 23 && y >= 15 && y < 17) value -= 70; // 暗点
            if (x == 0 && y == 0) value = 255; if (x == W - 1 && y == H - 1) value = 0;
            return value;
        });
        using var frame = new ImageFrame("var", test);
        var pixels = ConformanceImages.Pixels(test);
        var maskBits = new bool[W * H];
        for (int i = 0; i < maskBits.Length; i++) maskBits[i] = (i / W + i % W) % 5 != 0;
        var mask = ConformanceImages.Region(maskBits, W, H);
        foreach (var bounds in new[] { new PixelBounds(0, 0, W, H), new PixelBounds(2, 2, 30, 20) })
            foreach (var useMask in new[] { false, true })
            {
                var bright = new HashSet<(int X, int Y)>(); var dark = new HashSet<(int X, int Y)>();
                for (int y = bounds.Y; y < bounds.Y + bounds.Height; y++)
                    for (int x = bounds.X; x < bounds.X + bounds.Width; x++)
                    {
                        int i = y * W + x;
                        if (useMask && !maskBits[i]) continue;
                        if (limits.IsBrighter(i, pixels[i])) bright.Add((x, y));
                        if (limits.IsDarker(i, pixels[i])) dark.Add((x, y));
                    }
                var result = engine.Compare(frame, limits, bounds, useMask ? mask : null);
                Assert.AreEqual("var", result.FrameId);
                ConformanceImages.AssertSameRegion(bright, result.Brighter, $"偏亮 {bounds} 掩码={useMask}");
                ConformanceImages.AssertSameRegion(dark, result.Darker, $"偏暗 {bounds} 掩码={useMask}");
                if (bounds.Width == W && !useMask) { Assert.IsTrue(bright.Count >= 9 && dark.Count >= 6, "应检出亮点和暗点"); }
            }
    }

    [TestMethod]
    public void SaturatedLimits_SelectNothing()
    {
        var engine = Create();
        using var golden = ConformanceImages.Gray(W, H, (x, y) => x < W / 2 ? 0 : 255);
        var limits = VariationModel.FromGolden(golden).Prepare(0, 1);
        using var frame = new ImageFrame("sat", golden);
        var result = engine.Compare(frame, limits, new PixelBounds(0, 0, W, H));
        Assert.AreEqual(0L, result.Brighter.AreaPixels); Assert.AreEqual(0L, result.Darker.AreaPixels);
    }

    [TestMethod]
    public void RejectsSizeMismatch()
    {
        var engine = Create();
        using var golden = ConformanceImages.Gray(W, H, (x, y) => 100);
        var limits = VariationModel.FromGolden(golden).Prepare(10, 1);
        using var other = ConformanceImages.Gray(W + 2, H, (x, y) => 100);
        using var frame = new ImageFrame("other", other);
        Assert.ThrowsExactly<ArgumentException>(() => engine.Compare(frame, limits, new PixelBounds(0, 0, W, H)));
    }
}
