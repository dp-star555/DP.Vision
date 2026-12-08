using System;
using System.Linq;
using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Conformance;

/// <summary>高度阈值分割一致性：上下限含边界、单侧阈值、相对倾斜基准面、区域限定、选无效点、参数与越界拒绝。</summary>
public abstract class HeightThresholderConformance
{
    /// <summary>创建被测引擎。</summary>
    protected abstract IHeightThresholder Create();

    /// <summary>30×20、间距 0.5×0.5：平面高 1，(10..14, 5..9) 凸起 2，(20..22, 12..13) 凹坑 0.5，(0,0)、(1,0) 无效。</summary>
    private static VisionHeightMap Part()
    {
        int w = 30, h = 20; var z = new float[w * h];
        for (int r = 0; r < h; r++)
            for (int c = 0; c < w; c++)
                z[r * w + c] = c >= 10 && c < 15 && r >= 5 && r < 10 ? 2f : c >= 20 && c < 23 && r >= 12 && r < 14 ? .5f : 1f;
        z[0] = float.NaN; z[1] = float.NaN;
        return VisionHeightMap.FromHeights(w, h, z, .5, .5);
    }

    /// <summary>凸起：下限 1.5 → 25 点，5 行，每行一条游程 [10,15)。</summary>
    [TestMethod]
    public void Lower_SelectsBumpAsRuns()
    {
        var result = Create().Threshold(Part(), new HeightThresholdOptions { Lower = 1.5 });
        Assert.AreEqual(25, result.SelectedCount);
        Assert.AreEqual(600, result.ExaminedCount); Assert.AreEqual(598, result.ValidCount);
        CollectionAssert.AreEqual(Enumerable.Range(5, 5).Select(r => new RegionRun(r, 10, 15)).ToArray(), result.Region.Runs.ToArray());
    }

    /// <summary>上下限包含边界：[1, 1] 选出全部平面点；上限 0.5 选出凹坑。</summary>
    [TestMethod]
    public void Bounds_AreInclusive()
    {
        var engine = Create();
        Assert.AreEqual(598 - 25 - 6, engine.Threshold(Part(), new HeightThresholdOptions { Lower = 1, Upper = 1 }).SelectedCount);
        var pit = engine.Threshold(Part(), new HeightThresholdOptions { Upper = .5 });
        Assert.AreEqual(6, pit.SelectedCount);
        Assert.AreEqual(new RegionRun(12, 20, 23), pit.Region.Runs[0]);
    }

    /// <summary>相对倾斜基准面：高度图本身沿 X 倾斜，阈值按到平面的垂直距离判断，凸起仍完整选出。</summary>
    [TestMethod]
    public void Reference_RemovesTilt()
    {
        int w = 30, h = 20; var z = new float[w * h];
        double slope = .05; // 每单位 X 上升 0.05
        for (int r = 0; r < h; r++) for (int c = 0; c < w; c++) z[r * w + c] = (float)(1 + slope * c * .5 + (c >= 10 && c < 15 && r >= 5 && r < 10 ? 1 : 0));
        var map = VisionHeightMap.FromHeights(w, h, z, .5, .5);
        var plane = VisionPlane.FromPointNormal(new Point3D(0, 0, 1), -slope, 0, 1);
        var plain = Create().Threshold(map, new HeightThresholdOptions { Lower = .5 });
        Assert.AreNotEqual(25, plain.SelectedCount);
        var relative = Create().Threshold(map, new HeightThresholdOptions { Lower = .5, Reference = plane });
        Assert.AreEqual(25, relative.SelectedCount);
    }

    /// <summary>区域限定：只在左半幅找凸起 → 只选到 [10,15) 中落在区域内的部分；选无效点。</summary>
    [TestMethod]
    public void Region_AndInvalid()
    {
        var region = new RegionGeometry(Enumerable.Range(0, 20).Select(r => new RegionRun(r, 0, 12)));
        var result = Create().Threshold(Part(), new HeightThresholdOptions { Lower = 1.5 }, region);
        Assert.AreEqual(10, result.SelectedCount); Assert.AreEqual(240, result.ExaminedCount);
        var holes = Create().Threshold(Part(), new HeightThresholdOptions { SelectInvalid = true });
        Assert.AreEqual(new RegionRun(0, 0, 2), holes.Region.Runs.Single());
    }

    /// <summary>没有阈值、上下限颠倒、区域越界拒绝。</summary>
    [TestMethod]
    public void Rejects_InvalidInput()
    {
        var engine = Create();
        Assert.ThrowsExactly<ArgumentException>(() => engine.Threshold(Part(), new HeightThresholdOptions()));
        Assert.ThrowsExactly<ArgumentException>(() => engine.Threshold(Part(), new HeightThresholdOptions { Lower = 2, Upper = 1 }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => engine.Threshold(Part(), new HeightThresholdOptions { Lower = 1 }, new RegionGeometry(new[] { new RegionRun(0, 25, 31) })));
    }
}
