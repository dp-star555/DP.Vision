using System;
using System.Linq;
using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Tools.Tests;

/// <summary>卡尺排布与找线、找圆、找矩形的端到端结果。</summary>
[TestClass]
public sealed class ShapeFinderTests
{
    private static readonly VisionShapeFinder Finder = new VisionShapeFinder(new CaliperMeasurer(), new RobustLineFitter(), new RobustCircleFitter());

    /// <summary>找线卡尺沿框宽度排布、沿高度扫描；反向时从下到上。</summary>
    [TestMethod]
    public void LineLayout_FollowsSearchBox()
    {
        var scans = VisionCaliperLayout.Line(new PointD(50, 50), 80, 20, 0, 4, false, 2);
        CollectionAssert.AreEqual(new[] { 20d, 40, 60, 80 }, scans.Select(s => Math.Round(s.Start.X, 6)).ToArray());
        foreach (var s in scans) { Assert.AreEqual(40, s.Start.Y, 1e-6); Assert.AreEqual(60, s.End.Y, 1e-6); Assert.AreEqual(2, s.HalfBand); }
        foreach (var s in VisionCaliperLayout.Line(new PointD(50, 50), 80, 20, 0, 4, true, 2)) Assert.AreEqual(60, s.Start.Y, 1e-6);
        Assert.Throws<ArgumentException>(() => VisionCaliperLayout.Line(new PointD(50, 50), 80, 20, 0, 2, false, 2));
    }

    /// <summary>斜直线：暗上亮下，边界 y = 60 + 0.1·(x − 100)。</summary>
    [TestMethod]
    public void FindLine_FitsTiltedEdge()
    {
        using var frame = CaliperToolTests.Frame("line", 200, 120, (x, y) => (byte)(y + .5 > 60 + .1 * (x + .5 - 100) ? 200 : 30));
        var scans = VisionCaliperLayout.Line(new PointD(100, 60), 160, 40, 0, 12, false, 2);
        var result = Finder.FindLine(frame, scans, new VisionCaliperProbeOptions(polarity: ECaliperPolarity.Rising), new VisionShapeFitOptions());
        Assert.AreEqual(12, result.CaliperCount); Assert.AreEqual(12, result.FoundCount);
        Assert.AreEqual(Math.Atan(.1) * 180 / Math.PI, result.AngleDegrees, .3);
        foreach (var p in new[] { result.Fit.A, result.Fit.B }) Assert.AreEqual(60 + .1 * (p.X - 100), p.Y, .3);
        Assert.IsTrue(result.DisplayItems.Count > 12);
        StringAssert.Contains(result.Summary, "找线：12/12");
    }

    /// <summary>暗圆盘亮背景：由内向外扫描找到半径 40 的圆，忽略点数生效。</summary>
    [TestMethod]
    public void FindCircle_FindsDisk()
    {
        using var frame = CaliperToolTests.Frame("disk", 200, 200, (x, y) => (byte)((x + .5 - 101) * (x + .5 - 101) + (y + .5 - 99) * (y + .5 - 99) <= 1600 ? 20 : 220));
        var scans = VisionCaliperLayout.Circle(new PointD(100, 100), 40, 20, EVisionFindCircleDirection.Outward, 0, 360, 0, 16, 4);
        foreach (var s in scans) Assert.AreEqual(new PointD(100, 100), s.ArcCenter);
        var result = Finder.FindCircle(frame, scans, new VisionCaliperProbeOptions(halfWidth: 4, minimumGradient: 20, polarity: ECaliperPolarity.Rising),
            new VisionShapeFitOptions(ignoreCount: 2));
        Assert.AreEqual(16, result.FoundCount); Assert.AreEqual(14, result.InlierCount);
        Assert.AreEqual(101, result.Fit.Center.X, .3); Assert.AreEqual(99, result.Fit.Center.Y, .3);
        Assert.AreEqual(40, result.Radius, .5);
    }

    /// <summary>旋转 10° 的亮矩形：四个角点、宽高、角度。</summary>
    [TestMethod]
    public void FindRectangle_FindsRotatedBox()
    {
        double angle = 10 * Math.PI / 180, cx = 120, cy = 100, w = 120, h = 70;
        using var frame = CaliperToolTests.Frame("box", 240, 200, (x, y) =>
        {
            double dx = x + .5 - cx, dy = y + .5 - cy, u = dx * Math.Cos(angle) + dy * Math.Sin(angle), v = -dx * Math.Sin(angle) + dy * Math.Cos(angle);
            return (byte)(Math.Abs(u) <= w / 2 && Math.Abs(v) <= h / 2 ? 210 : 30);
        });
        var sides = VisionCaliperLayout.Rectangle(new PointD(cx, cy), w, h, angle, 20, EVisionFindCircleDirection.Outward, 6, 2);
        var result = Finder.FindRectangle(frame, sides, new VisionCaliperProbeOptions(polarity: ECaliperPolarity.Falling), new VisionShapeFitOptions());
        Assert.AreEqual(w, result.Width, .6); Assert.AreEqual(h, result.Height, .6);
        Assert.AreEqual(10, result.AngleDegrees, .3);
        Assert.AreEqual(cx, result.CenterX, .3); Assert.AreEqual(cy, result.CenterY, .3);
        Assert.IsTrue(result.MaximumCornerError < .5);
        Assert.AreEqual(4, result.Corners.Count);
    }

    /// <summary>边缘对模式：竖条中心线与宽度。</summary>
    [TestMethod]
    public void FindLine_PairModeFitsCenterLineAndWidth()
    {
        using var frame = CaliperToolTests.Frame("stripe", 200, 120, (x, y) => (byte)(x >= 90 && x < 104 ? 220 : 20));
        var scans = VisionCaliperLayout.Line(new PointD(97, 60), 80, 60, Math.PI / 2, 8, false, 2);
        var probe = new VisionCaliperProbeOptions(polarity: ECaliperPolarity.Rising, edgeMode: EVisionCaliperEdgeMode.Pair, minimumPairWidth: 5, maximumPairWidth: 30);
        var result = Finder.FindLine(frame, scans, probe, new VisionShapeFitOptions());
        Assert.AreEqual(8, result.EdgePairs.Count);
        Assert.AreEqual(14, result.MeanWidth!.Value, .3);
        Assert.AreEqual(97, (result.Fit.A.X + result.Fit.B.X) / 2, .3);
    }

    /// <summary>部分卡尺在图外：只测图内部分并计数；点数不足明确失败。</summary>
    [TestMethod]
    public void Probe_CountsCalipersOutsideImage_AndFailsWhenTooFew()
    {
        using var frame = CaliperToolTests.Frame("edge", 100, 100, (x, y) => (byte)(y >= 50 ? 200 : 30));
        var scans = VisionCaliperLayout.Line(new PointD(90, 50), 80, 30, 0, 8, false, 2);
        var result = Finder.FindLine(frame, scans, new VisionCaliperProbeOptions(polarity: ECaliperPolarity.Rising), new VisionShapeFitOptions());
        Assert.IsTrue(result.FoundCount < 8);
        StringAssert.Contains(result.Summary, "超出图像");
        using var flat = CaliperToolTests.Frame("flat", 100, 100, (x, y) => 90);
        Assert.ThrowsExactly<InvalidOperationException>(() => Finder.FindLine(flat, VisionCaliperLayout.Line(new PointD(50, 50), 60, 30, 0, 6, false, 2),
            new VisionCaliperProbeOptions(), new VisionShapeFitOptions()));
    }

    /// <summary>非法取点参数。</summary>
    [TestMethod]
    public void Options_RejectInvalidValues()
    {
        Assert.Throws<ArgumentException>(() => new VisionCaliperProbeOptions(halfWidth: 64));
        Assert.Throws<ArgumentException>(() => new VisionCaliperProbeOptions(bandSampleStep: 20));
        Assert.Throws<ArgumentException>(() => new VisionCaliperProbeOptions(minimumPairWidth: 5, maximumPairWidth: 2));
        Assert.Throws<ArgumentException>(() => new VisionShapeFitOptions(minimumInliers: 2));
    }
}
