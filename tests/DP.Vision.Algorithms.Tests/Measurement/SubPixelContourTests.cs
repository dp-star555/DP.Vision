using System;
using System.Linq;
using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Algorithms.Tests;

/// <summary>亚像素轮廓的通用连接规则（直接给像素级边缘）。</summary>
[TestClass]
public sealed class SubPixelContourTests
{
    private static ContourExtractionResult Build(int w, int h, Func<int, int, bool> edge, int minimum = 2)
    {
        using var image = VisionImage.CopyFrom(new ImageInfo(w, h, EPixelLayout.Gray8), new byte[w * h]);
        using var frame = new ImageFrame("f", image);
        var flags = new byte[w * h];
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) if (edge(x, y)) flags[y * w + x] = 1;
        return SubPixelContours.Build(frame, new PixelBounds(0, 0, w, h), flags, minimum);
    }

    [TestMethod]
    public void Line_IsOneOrderedOpenContour()
    {
        var r = Build(20, 10, (x, y) => y == 4 && x >= 3 && x <= 15);
        Assert.AreEqual(1, r.Count);
        var c = r.Contours[0];
        Assert.IsFalse(c.Closed);
        Assert.AreEqual(13, c.Points.Count);
        // 平坦图像没有梯度，亚像素偏移为 0：点在像素中心，按顺序排列。
        CollectionAssert.AreEqual(Enumerable.Range(3, 13).Select(x => x + .5).ToArray(), c.Points.Select(p => p.X).ToArray());
        Assert.AreEqual(12, r.TotalLength, 1e-9);
    }

    [TestMethod]
    public void Ring_IsClosed_AndJunctionSplits()
    {
        var ring = Build(12, 12, (x, y) => (x == 2 || x == 8) && y >= 2 && y <= 8 || (y == 2 || y == 8) && x >= 2 && x <= 8);
        Assert.AreEqual(1, ring.Count);
        Assert.IsTrue(ring.Contours[0].Closed);
        Assert.AreEqual(24, ring.Contours[0].Points.Count);
        var tee = Build(15, 10, (x, y) => y == 2 && x >= 1 && x <= 13 || x == 7 && y >= 2 && y <= 8);
        Assert.AreEqual(2, tee.Count);
        Assert.AreEqual(13 + 6, tee.Contours.Sum(c => c.Points.Count));
    }

    [TestMethod]
    public void ShortChains_AreDropped()
    {
        var r = Build(20, 10, (x, y) => y == 1 && x <= 2 || y == 6 && x >= 5 && x <= 14, minimum: 5);
        Assert.AreEqual(1, r.Count);
        Assert.AreEqual(10, r.Contours[0].Points.Count);
    }

    [TestMethod]
    public void SubPixel_LocatesStepEdgeBetweenPixels()
    {
        // 左 50、右 150 的竖直阶跃位于 x = 10（像素 9 和 10 之间）：Sobel 幅值在两侧像素相等，插值偏移 ±0.5 落在 10.0。
        using var image = VisionImage.CopyFrom(new ImageInfo(20, 8, EPixelLayout.Gray8), Enumerable.Range(0, 160).Select(i => (byte)(i % 20 < 10 ? 50 : 150)).ToArray());
        using var frame = new ImageFrame("f", image);
        var flags = new byte[160];
        for (int y = 0; y < 8; y++) flags[y * 20 + 9] = 1;
        var r = SubPixelContours.Build(frame, new PixelBounds(0, 0, 20, 8), flags, 2);
        Assert.IsTrue(r.Contours[0].Points.All(p => Math.Abs(p.X - 10) < 1e-9), string.Join(",", r.Contours[0].Points.Select(p => p.X)));
    }
}
