using System;
using System.Collections.Generic;
using System.Linq;
using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Conformance;

/// <summary>
/// Blob 一致性：阈值闭区间、范围与掩码求交、4/8 连通、最小面积筛选、按首个游程的行列排序，逐像素与参考实现相同。
/// </summary>
public abstract class BlobAnalyzerConformance
{
    /// <summary>创建被测引擎。</summary>
    protected abstract IBlobAnalyzer Create();

    private const int W = 48, H = 32;

    /// <summary>4 连通与 8 连通、面积筛选、排序，有无掩码各一遍。</summary>
    [TestMethod]
    public void Components_MatchReference()
    {
        var engine = Create();
        var dark = Scene();
        using var image = ConformanceImages.Gray(W, H, (x, y) => dark[y * W + x] ? 40 + (x * 7 + y * 3) % 60 : 200);
        using var frame = new ImageFrame("blob", image);
        var bounds = new PixelBounds(1, 1, 44, 30);
        var maskBits = new bool[W * H];
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) maskBits[y * W + x] = x != 30;
        var mask = ConformanceImages.Region(maskBits, W, H);
        foreach (bool eight in new[] { false, true })
            foreach (int minimumArea in new[] { 1, 3 })
                foreach (bool useMask in new[] { false, true })
                {
                    var result = engine.Analyze(frame, bounds, new BlobOptions(0, 127, minimumArea, eight), regionMask: useMask ? mask : null);
                    var allowed = new bool[W * H];
                    for (int y = bounds.Y; y < bounds.Y + bounds.Height; y++)
                        for (int x = bounds.X; x < bounds.X + bounds.Width; x++)
                            allowed[y * W + x] = dark[y * W + x] && (!useMask || maskBits[y * W + x]);
                    var expected = Components(allowed, eight).Where(c => c.Count >= minimumArea).ToList();
                    string context = $"eight={eight} min={minimumArea} mask={useMask}";
                    Assert.AreEqual(expected.Count, result.Blobs.Count, context);
                    for (int i = 0; i < expected.Count; i++)
                    {
                        ConformanceImages.AssertSameRegion(expected[i], result.Blobs[i].Region, $"{context} #{i}");
                        Assert.AreEqual(expected[i].Count, result.Blobs[i].Area, $"{context} #{i}");
                    }
                }
    }

    /// <summary>没有前景时返回空结果，不是错误。</summary>
    [TestMethod]
    public void NoForeground_IsEmptyResult()
    {
        var engine = Create();
        using var image = ConformanceImages.Gray(W, H, (x, y) => 200);
        using var frame = new ImageFrame("blob-empty", image);
        Assert.AreEqual(0, engine.Analyze(frame, new PixelBounds(0, 0, W, H), new BlobOptions()).Blobs.Count);
    }

    /// <summary>范围越界抛出参数异常，不自动裁剪。</summary>
    [TestMethod]
    public void BoundsOutsideImage_Throws()
    {
        var engine = Create();
        using var image = ConformanceImages.Gray(W, H, (x, y) => 0);
        using var frame = new ImageFrame("blob-bounds", image);
        Assert.Throws<ArgumentException>(() => engine.Analyze(frame, new PixelBounds(1, 0, W, H), new BlobOptions()));
    }

    /// <summary>
    /// 场景：两块只对角相接的方块（4 连通分开、8 连通合并）、2 像素小块、被范围截断的块、被掩码列 x=30 切开的横条、带孔的环。
    /// </summary>
    private static bool[] Scene()
    {
        var bits = new bool[W * H];
        void Box(int x0, int y0, int x1, int y1) { for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++) bits[y * W + x] = true; }
        Box(3, 3, 6, 6); Box(7, 7, 10, 9);
        Box(14, 3, 15, 3);
        Box(0, 14, 4, 18);
        Box(24, 4, 36, 6);
        for (int y = 12; y <= 20; y++) for (int x = 14; x <= 22; x++) if (x == 14 || x == 22 || y == 12 || y == 20) bits[y * W + x] = true;
        Box(40, 22, 47, 31);
        bits[26 * W + 30] = true; bits[27 * W + 31] = true; bits[28 * W + 32] = true;
        return bits;
    }

    private static List<HashSet<(int X, int Y)>> Components(bool[] allowed, bool eight)
    {
        var seen = new bool[W * H];
        var components = new List<HashSet<(int X, int Y)>>();
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                if (!allowed[y * W + x] || seen[y * W + x]) continue;
                var set = new HashSet<(int X, int Y)>();
                var stack = new Stack<(int X, int Y)>();
                seen[y * W + x] = true; stack.Push((x, y));
                while (stack.Count > 0)
                {
                    var (cx, cy) = stack.Pop(); set.Add((cx, cy));
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if (dx == 0 && dy == 0 || !eight && dx != 0 && dy != 0) continue;
                            int nx = cx + dx, ny = cy + dy;
                            if (nx < 0 || ny < 0 || nx >= W || ny >= H || !allowed[ny * W + nx] || seen[ny * W + nx]) continue;
                            seen[ny * W + nx] = true; stack.Push((nx, ny));
                        }
                }
                components.Add(set);
            }

        // 扫描顺序发现的首个像素就是首个游程的起点，因此列表已按首游程的行、列排序。
        return components;
    }
}
