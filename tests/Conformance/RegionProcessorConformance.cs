using System;
using System.Collections.Generic;
using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Conformance;

/// <summary>
/// 区域一致性：阈值、形态学、填孔都是精确的像素集合运算，任何引擎都必须与参考实现逐像素相同。
/// 参考实现直接写出 docs/CONVENTIONS.md 的定义：画布外恒为背景，闭运算 = 膨胀→裁回画布→腐蚀。
/// </summary>
public abstract class RegionProcessorConformance
{
    /// <summary>创建被测引擎。</summary>
    protected abstract IRegionProcessor Create();

    private const int W = 41, H = 29;

    /// <summary>阈值为闭区间，只在范围与掩码的交集内取像素。</summary>
    [TestMethod]
    public void Threshold_IsClosedInterval_WithinBoundsAndMask()
    {
        var engine = Create();
        using var image = ConformanceImages.Random(W, H, 11);
        using var frame = new ImageFrame("region-threshold", image);
        var pixels = ConformanceImages.Pixels(image);
        var bounds = new PixelBounds(3, 2, 30, 20);
        var maskBits = new bool[W * H];
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) maskBits[y * W + x] = (x + 2 * y) % 7 != 0;
        var mask = ConformanceImages.Region(maskBits, W, H);
        foreach (var (low, high) in new[] { (100, 180), (0, 0), (255, 255), (0, 255) })
        {
            foreach (var useMask in new[] { false, true })
            {
                var result = engine.Threshold(frame, bounds, low, high, useMask ? mask : null);
                var expected = new HashSet<(int X, int Y)>();
                for (int y = bounds.Y; y < bounds.Y + bounds.Height; y++)
                    for (int x = bounds.X; x < bounds.X + bounds.Width; x++)
                    {
                        int v = pixels[y * W + x];
                        if (v >= low && v <= high && (!useMask || maskBits[y * W + x])) expected.Add((x, y));
                    }
                Assert.AreEqual(W, result.Width); Assert.AreEqual(H, result.Height);
                ConformanceImages.AssertSameRegion(expected, result.Region, $"[{low},{high}] mask={useMask}");
            }
        }
    }

    /// <summary>膨胀、腐蚀、开、闭：三种结构元素、半径 1..3，含贴边形状，逐像素相同。</summary>
    [TestMethod]
    public void Morphology_MatchesNeutralDefinition()
    {
        var engine = Create();
        var bits = Sample();
        var input = new RegionAnalysisResult("morph", W, H, ConformanceImages.Region(bits, W, H));
        foreach (ERegionKernel kernel in Enum.GetValues(typeof(ERegionKernel)))
            for (int r = 1; r <= 3; r++)
            {
                var k = Kernel(kernel, r);
                var dilated = Dilate(bits, k);
                var eroded = Erode(bits, k);
                var expected = new Dictionary<ERegionMorphology, bool[]>
                {
                    [ERegionMorphology.Dilate] = dilated,
                    [ERegionMorphology.Erode] = eroded,
                    [ERegionMorphology.Open] = Dilate(eroded, k),
                    [ERegionMorphology.Close] = Erode(dilated, k),
                };
                foreach (var pair in expected)
                {
                    var actual = engine.Morphology(input, pair.Key, r, kernel);
                    ConformanceImages.AssertSameRegion(ConformanceImages.Set(ConformanceImages.Region(pair.Value, W, H)), actual.Region, $"{pair.Key} {kernel} r={r}");
                }
            }
    }

    /// <summary>半径 0 为恒等。</summary>
    [TestMethod]
    public void Morphology_RadiusZero_IsIdentity()
    {
        var engine = Create();
        var region = ConformanceImages.Region(Sample(), W, H);
        var input = new RegionAnalysisResult("identity", W, H, region);
        foreach (var op in new[] { ERegionMorphology.Dilate, ERegionMorphology.Erode, ERegionMorphology.Open, ERegionMorphology.Close })
            ConformanceImages.AssertSameRegion(ConformanceImages.Set(region), engine.Morphology(input, op, 0).Region, op.ToString());
    }

    /// <summary>离散圆盘：单点膨胀后的形状就是核本身。</summary>
    [TestMethod]
    public void EllipseKernel_IsNeutralDisk()
    {
        var engine = Create();
        const int size = 21, center = 10;
        var bits = new bool[size * size];
        bits[center * size + center] = true;
        var seed = new RegionAnalysisResult("disk", size, size, ConformanceImages.Region(bits, size, size));
        for (int r = 1; r <= 8; r++)
        {
            var expected = new HashSet<(int X, int Y)>();
            for (int dy = -r; dy <= r; dy++)
            {
                int half = (int)Math.Round(r * Math.Sqrt(1 - (double)dy * dy / ((double)r * r)));
                for (int dx = -half; dx <= half; dx++) expected.Add((center + dx, center + dy));
            }
            ConformanceImages.AssertSameRegion(expected, engine.Morphology(seed, ERegionMorphology.Dilate, r, ERegionKernel.Ellipse).Region, $"r={r}");
        }
    }

    /// <summary>填孔：不与画布外部 4 连通的背景像素被填充；只对角相接的缺口不算连通。</summary>
    [TestMethod]
    public void FillHoles_FillsBackgroundNotFourConnectedToOutside()
    {
        var engine = Create();
        var bits = Sample();
        var result = engine.Morphology(new RegionAnalysisResult("fill", W, H, ConformanceImages.Region(bits, W, H)), ERegionMorphology.FillHoles);
        var outside = new bool[W * H];
        var stack = new Stack<(int X, int Y)>();
        void Seed(int x, int y) { if (x >= 0 && y >= 0 && x < W && y < H && !bits[y * W + x] && !outside[y * W + x]) { outside[y * W + x] = true; stack.Push((x, y)); } }
        for (int x = 0; x < W; x++) { Seed(x, 0); Seed(x, H - 1); }
        for (int y = 0; y < H; y++) { Seed(0, y); Seed(W - 1, y); }
        while (stack.Count > 0) { var (x, y) = stack.Pop(); Seed(x - 1, y); Seed(x + 1, y); Seed(x, y - 1); Seed(x, y + 1); }
        var expected = new HashSet<(int X, int Y)>();
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) if (!outside[y * W + x]) expected.Add((x, y));
        ConformanceImages.AssertSameRegion(expected, result.Region, "FillHoles");
        Assert.IsTrue(expected.Contains((10, 10)), "样本必须含有被填的孔。");
        Assert.IsTrue(expected.Contains((30, 10)), "只经对角缺口接触外部的背景按 4 连通仍是孔。");
        Assert.IsFalse(expected.Contains((19, 5)), "与外部 4 连通的背景不能被填。");
    }

    /// <summary>空区域合法，形态学结果仍为空。</summary>
    [TestMethod]
    public void EmptyRegion_StaysEmpty()
    {
        var engine = Create();
        var empty = new RegionAnalysisResult("empty", W, H, new RegionGeometry(Array.Empty<RegionRun>()));
        foreach (var op in new[] { ERegionMorphology.Dilate, ERegionMorphology.Erode, ERegionMorphology.Open, ERegionMorphology.Close, ERegionMorphology.FillHoles })
            Assert.AreEqual(0L, engine.Morphology(empty, op, 2).Area, op.ToString());
    }

    /// <summary>
    /// 样本：带孔的方环、缺一角的方环、开口 U 形、贴左上角的块、单像素、斜线和贴底边的线段。
    /// </summary>
    private static bool[] Sample()
    {
        var bits = new bool[W * H];
        void Set(int x, int y) { if (x >= 0 && y >= 0 && x < W && y < H) bits[y * W + x] = true; }
        for (int y = 6; y <= 14; y++) for (int x = 6; x <= 14; x++) if (x < 8 || x > 12 || y < 8 || y > 12) Set(x, y);
        for (int y = 0; y < 4; y++) for (int x = 0; x < 5; x++) Set(x, y);
        Set(20, 20);
        for (int i = 0; i < 8; i++) Set(2 + i, 18 + i);
        // 去掉一个角的方环：角上的缺口只与环内部对角相接，按 4 连通内部仍是孔。
        for (int y = 6; y <= 14; y++) for (int x = 26; x <= 34; x++) if ((x == 26 || x == 34 || y == 6 || y == 14) && !(x == 34 && y == 14)) Set(x, y);
        // 开口朝上的 U 形：内部与外部 4 连通，不是孔。
        for (int y = 2; y <= 8; y++) { Set(16, y); Set(22, y); }
        for (int x = 16; x <= 22; x++) Set(x, 8);
        for (int x = 36; x < W; x++) Set(x, H - 1);
        return bits;
    }

    private static List<(int Dx, int Dy)> Kernel(ERegionKernel kernel, int r)
    {
        var offsets = new List<(int, int)>();
        for (int dy = -r; dy <= r; dy++)
        {
            int half = kernel == ERegionKernel.Rectangle ? r : kernel == ERegionKernel.Cross ? (dy == 0 ? r : 0)
                : (int)Math.Round(r * Math.Sqrt(1 - (double)dy * dy / ((double)r * r)));
            for (int dx = -half; dx <= half; dx++) offsets.Add((dx, dy));
        }
        return offsets;
    }

    private static bool[] Dilate(bool[] bits, List<(int Dx, int Dy)> kernel)
    {
        var result = new bool[W * H];
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
                foreach (var (dx, dy) in kernel)
                {
                    int sx = x - dx, sy = y - dy;
                    if (sx >= 0 && sy >= 0 && sx < W && sy < H && bits[sy * W + sx]) { result[y * W + x] = true; break; }
                }
        return result;
    }

    private static bool[] Erode(bool[] bits, List<(int Dx, int Dy)> kernel)
    {
        var result = new bool[W * H];
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                bool all = true;
                foreach (var (dx, dy) in kernel)
                {
                    int sx = x + dx, sy = y + dy;
                    if (sx < 0 || sy < 0 || sx >= W || sy >= H || !bits[sy * W + sx]) { all = false; break; }
                }
                result[y * W + x] = all;
            }
        return result;
    }
}
