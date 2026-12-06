using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Algorithms.Tests;

/// <summary>差异模型训练、上下限准备与区域连通分量（与引擎无关的规则）。</summary>
[TestClass]
public sealed class VariationModelTests
{
    private static IImageSource Image(int w, int h, Func<int, int, int> value) =>
        VisionImage.CopyFrom(new ImageInfo(w, h, EPixelLayout.Gray8), Enumerable.Range(0, w * h).Select(i => (byte)value(i % w, i / w)).ToArray());

    [TestMethod]
    public void Train_MeanAndPopulationDeviation()
    {
        using var a = Image(3, 2, (x, y) => 10); using var b = Image(3, 2, (x, y) => x == 0 ? 20 : 10); using var c = Image(3, 2, (x, y) => x == 0 ? 30 : 10);
        var model = VariationModel.Train(new[] { a, b, c });
        Assert.AreEqual((3, 2, 3, EVariationModelKind.Statistical), (model.Width, model.Height, model.TrainingCount, model.Kind));
        Assert.AreEqual(20f, model.CopyMean()[0], 1e-5); Assert.AreEqual((float)Math.Sqrt(200.0 / 3), model.CopyDeviation()[0], 1e-4);
        Assert.AreEqual(0f, model.CopyDeviation()[1]);
        Assert.ThrowsExactly<ArgumentException>(() => VariationModel.Train(new[] { a }));
    }

    [TestMethod]
    public void Golden_DeviationIsLargestNeighbourDifference()
    {
        using var golden = Image(4, 3, (x, y) => x >= 2 ? 200 : 50);
        var model = VariationModel.FromGolden(golden);
        var deviation = model.CopyDeviation();
        Assert.AreEqual(0f, deviation[0]); Assert.AreEqual(150f, deviation[1]); Assert.AreEqual(150f, deviation[2]); Assert.AreEqual(0f, deviation[3]);
    }

    [TestMethod]
    public void Prepare_UsesLargerToleranceAndIntegerLimits()
    {
        using var a = Image(2, 1, (x, y) => x == 0 ? 100 : 250); using var b = Image(2, 1, (x, y) => x == 0 ? 104 : 254);
        var model = VariationModel.Train(new[] { a, b }); // 均值 102/252，偏差 2
        var limits = model.Prepare(3.5, 3); // 容差 max(3.5, 6) = 6
        Assert.IsTrue(limits.IsBrighter(0, 109)); Assert.IsFalse(limits.IsBrighter(0, 108));
        Assert.IsTrue(limits.IsDarker(0, 95)); Assert.IsFalse(limits.IsDarker(0, 96));
        Assert.IsFalse(limits.IsBrighter(1, 255), "上限钳位到 255 后不可能偏亮");
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => model.Prepare(-1, 1));
    }

    [TestMethod]
    public void Connectivity_FourVersusEight_AndMinimumArea()
    {
        // 两个对角相接的方块 + 一个孤立像素
        var runs = new[] { new RegionRun(0, 0, 2), new RegionRun(1, 0, 2), new RegionRun(2, 2, 4), new RegionRun(3, 2, 4), new RegionRun(3, 8, 9) };
        var region = new RegionGeometry(runs);
        Assert.AreEqual(2, RegionConnectivity.Split(region, eightConnected: true).Count);
        var four = RegionConnectivity.Split(region, eightConnected: false);
        Assert.AreEqual(3, four.Count);
        Assert.AreEqual(new long[] { 4, 4, 1 }.Sum(), four.Sum(r => r.AreaPixels));
        Assert.AreEqual(0, four[0].Runs[0].Row); Assert.AreEqual(8, four[2].Runs[0].Start);
        Assert.AreEqual(2, RegionConnectivity.Split(region, false, minimumArea: 2).Count);
        // U 形：两个分支在下方相连
        var u = new RegionGeometry(new[] { new RegionRun(0, 0, 1), new RegionRun(0, 4, 5), new RegionRun(1, 0, 1), new RegionRun(1, 4, 5), new RegionRun(2, 0, 5) });
        Assert.AreEqual(1, RegionConnectivity.Split(u, false).Count);
    }

    [TestMethod]
    public void Comparison_ToDefects_SplitsAndCodes()
    {
        var bright = new RegionGeometry(new[] { new RegionRun(0, 0, 3), new RegionRun(0, 10, 11) });
        var dark = new RegionGeometry(new[] { new RegionRun(5, 5, 9), new RegionRun(6, 5, 9) });
        var defects = new VariationComparison("f", 20, 10, bright, dark).ToDefects(minimumArea: 2);
        CollectionAssert.AreEqual(new[] { "偏亮", "偏暗" }, defects.Defects.Select(d => d.Code).ToArray());
        Assert.AreEqual(EAlgorithmStatus.Completed, defects.Status);
    }
}
