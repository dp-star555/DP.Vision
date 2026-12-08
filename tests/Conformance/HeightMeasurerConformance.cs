using System;
using System.Collections.Generic;
using System.Linq;
using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Conformance;

/// <summary>高度测量一致性：极值/均值/中位数/体积、区域选择、相对倾斜基准面、平面度、空洞与空区域、越界拒绝。</summary>
public abstract class HeightMeasurerConformance
{
    /// <summary>创建被测引擎。</summary>
    protected abstract IHeightMeasurer Create();

    /// <summary>40×30、间距 0.1×0.2 的平台（高 2），中间 10×8 凸台高 3.5，(0,0) 为空洞。</summary>
    private static VisionHeightMap Boss()
    {
        int w = 40, h = 30; var z = new float[w * h];
        for (int r = 0; r < h; r++) for (int c = 0; c < w; c++) z[r * w + c] = c >= 15 && c < 25 && r >= 11 && r < 19 ? 3.5f : 2f;
        z[0] = float.NaN;
        return VisionHeightMap.FromHeights(w, h, z, .1, .2);
    }

    private static RegionGeometry Rect(int x, int y, int w, int h) => new RegionGeometry(Enumerable.Range(y, h).Select(r => new RegionRun(r, x, x + w)));

    /// <summary>整图相对水平基准 z=2：最高 1.5、最低 0、中位 0、体积 = 80 格 × 1.5 × 0.02；最高点在凸台内。</summary>
    [TestMethod]
    public void WholeMap_RelativeToReference()
    {
        var result = Create().Measure(Boss(), null, VisionPlane.Horizontal(2));
        Assert.AreEqual(1200, result.RegionCount); Assert.AreEqual(1199, result.ValidCount);
        Assert.AreEqual(1.5, result.Max, 1e-6); Assert.AreEqual(0, result.Min, 1e-6); Assert.AreEqual(0, result.Median, 1e-6);
        Assert.AreEqual(80 * 1.5 / 1199, result.Mean, 1e-6);
        Assert.AreEqual(80 * 1.5 * .02, result.VolumeAbove, 1e-6); Assert.AreEqual(0, result.VolumeBelow, 1e-9);
        Assert.IsTrue(result.Highest.X > 15 && result.Highest.X < 25 && result.Highest.Y > 11 && result.Highest.Y < 19);
        Assert.IsTrue(result.RelativeToReference);
        Assert.AreEqual(2, result.DisplayItems.Count);
    }

    /// <summary>区域只覆盖凸台：无基准时均值/中位数 3.5、平面度 0；两区域中位数之差即段差 1.5。</summary>
    [TestMethod]
    public void Regions_GiveStepHeight()
    {
        var measurer = Create(); var map = Boss();
        var top = measurer.Measure(map, Rect(16, 12, 8, 6));
        var floor = measurer.Measure(map, Rect(2, 2, 8, 6));
        Assert.AreEqual(3.5, top.Mean, 1e-6); Assert.AreEqual(3.5, top.Median, 1e-6); Assert.AreEqual(0, top.Flatness, 1e-5); Assert.AreEqual(0, top.StandardDeviation, 1e-6);
        Assert.AreEqual(1.5, top.Median - floor.Median, 1e-6);
        Assert.IsFalse(top.RelativeToReference);
    }

    /// <summary>倾斜表面 + 同一倾斜基准：高度≈0、峰谷≈0；平面度不随基准变化。</summary>
    [TestMethod]
    public void TiltedReference_RemovesTilt()
    {
        var plane = new VisionPlane(.05, .02, 1, 1);
        int w = 30, h = 20; var z = new float[w * h];
        for (int r = 0; r < h; r++) for (int c = 0; c < w; c++) z[r * w + c] = (float)plane.ZAt(c * .5, r * .5) + (c == 10 && r == 10 ? .3f : 0);
        var map = VisionHeightMap.FromHeights(w, h, z, .5, .5);
        var relative = Create().Measure(map, null, plane);
        var raw = Create().Measure(map);
        Assert.AreEqual(.3 * plane.NormalZ, relative.Max, 1e-4); Assert.AreEqual(0, relative.Median, 1e-4); Assert.AreEqual(0, relative.Min, 1e-4);
        Assert.AreEqual(new PointD(10.5, 10.5), relative.Highest);
        Assert.AreEqual(raw.Flatness, relative.Flatness, 1e-9);
        Assert.IsTrue(raw.Flatness > .25 && raw.Flatness < .31, $"平面度 {raw.Flatness}");
    }

    /// <summary>中位数：偶数个时取中间两个的平均，与排序结果一致。</summary>
    [TestMethod]
    public void Median_MatchesSorted()
    {
        var random = new Random(11); int w = 16, h = 9; var z = new float[w * h];
        for (int i = 0; i < z.Length; i++) z[i] = (float)(random.NextDouble() * 10);
        var sorted = z.Select(v => (double)v).OrderBy(v => v).ToArray();
        var result = Create().Measure(VisionHeightMap.FromHeights(w, h, z));
        Assert.AreEqual((sorted[71] + sorted[72]) / 2, result.Median, 1e-9);
        var odd = Create().Measure(VisionHeightMap.FromHeights(w, h, z), Rect(0, 0, 3, 1));
        Assert.AreEqual(z.Take(3).Select(v => (double)v).OrderBy(v => v).ElementAt(1), odd.Median, 1e-9);
    }

    /// <summary>区域内全是空洞：ValidCount 0、统计为 NaN；越界区域拒绝。</summary>
    [TestMethod]
    public void EmptyAndOutOfRange()
    {
        var map = VisionHeightMap.FromHeights(4, 4, Enumerable.Repeat(float.NaN, 16).ToArray());
        var measurer = Create();
        var result = measurer.Measure(map, Rect(1, 1, 2, 2));
        Assert.AreEqual(4, result.RegionCount); Assert.AreEqual(0, result.ValidCount); Assert.AreEqual(0, result.ValidRatio);
        Assert.IsTrue(double.IsNaN(result.Mean)); Assert.AreEqual(0, result.DisplayItems.Count);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => measurer.Measure(map, Rect(3, 0, 2, 1)));
    }
}
