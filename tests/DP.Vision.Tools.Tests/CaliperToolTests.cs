using System;
using System.Collections.Generic;
using System.Linq;
using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Tools.Tests;

/// <summary>弧形卡尺、直线卡尺、边缘配对、扇形卡尺、图外裁剪与忽略点拟合。</summary>
[TestClass]
public sealed class CaliperToolTests
{
    internal static ImageFrame Frame(string id, int width, int height, Func<int, int, byte> value)
    {
        var pixels = new byte[width * height];
        for (int y = 0; y < height; y++) for (int x = 0; x < width; x++) pixels[y * width + x] = value(x, y);
        using var image = VisionImage.CopyFrom(new ImageInfo(width, height, EPixelLayout.Gray8), pixels);
        return new ImageFrame(id, image);
    }

    // 左半暗(0)右半亮(200)。
    private static ImageFrame HalfBright() => Frame("arc-frame", 100, 100, (x, y) => (byte)(x >= 50 ? 200 : 0));
    // 暗背景(20)上半径 20 的亮圆盘(220)，圆心 (50,50)。
    private static ImageFrame BrightDisc() => Frame("disc-frame", 100, 100, (x, y) => (byte)((x + .5 - 50) * (x + .5 - 50) + (y + .5 - 50) * (y + .5 - 50) <= 400 ? 220 : 20));
    // 暗背景(20)上一条亮竖条(220)：x∈[40, 52)，宽 12px。
    private static ImageFrame BrightStripe() => Frame("stripe-frame", 100, 100, (x, y) => (byte)(x >= 40 && x < 52 ? 220 : 20));

    /// <summary>沿圆弧找到边缘，给出角度与弧长。</summary>
    [TestMethod]
    public void ArcCaliper_FindsEdgeAlongArc_WithAngleAndArcLength()
    {
        using var frame = HalfBright();
        var result = VisionArcCaliper.Measure(frame, new VisionArcCaliperOptions(new PointD(50, 50), 30, 180, 180, halfWidth: 3, polarity: ECaliperPolarity.Rising));
        Assert.AreEqual(EVisionCaliperShape.Arc, result.Shape);
        Assert.AreEqual("arc-frame", result.FrameId);
        Assert.AreEqual(1, result.Edges.Count);
        var edge = result.Edges[0];
        Assert.IsTrue(edge.Gradient > 0);
        Assert.AreEqual(50, edge.Position.X, .6); Assert.AreEqual(20, edge.Position.Y, 1);
        Assert.AreEqual(270, edge.AngleDegrees!.Value, 1.5);
        Assert.AreEqual(Math.PI * 30 / 2, edge.Distance, 1);
        Assert.AreEqual(30d, result.Radius);
        Assert.AreEqual(20, result.Start.X, .01); Assert.AreEqual(80, result.End.X, .01);
        var reverse = VisionArcCaliper.Measure(frame, new VisionArcCaliperOptions(new PointD(50, 50), 30, 0, 180, polarity: ECaliperPolarity.Falling));
        Assert.AreEqual(1, reverse.Edges.Count); Assert.AreEqual(80, reverse.Edges[0].Position.Y, 1);
    }

    /// <summary>配对相邻、极性相反、宽度在范围内的边缘。</summary>
    [TestMethod]
    public void EdgePairing_PairsAdjacentOppositeEdgesWithinWidthRange()
    {
        double[] distances = { 10, 20, 30, 31, 45, 60 }, gradients = { 5, -5, 5, 6, -6, -5 };
        CollectionAssert.AreEqual(new[] { (0, 1), (2, 4) }, VisionEdgePairing.Pair(distances, gradients, ECaliperPolarity.Rising, 0, 100).ToArray());
        CollectionAssert.AreEqual(new[] { (0, 4) }, VisionEdgePairing.Pair(distances, gradients, ECaliperPolarity.Rising, 12, 100).ToArray());
        Assert.AreEqual((1, 2), VisionEdgePairing.Pair(distances, gradients, ECaliperPolarity.Falling, 0, 100)[0]);
        Assert.AreEqual(0, VisionEdgePairing.Pair(distances, gradients, ECaliperPolarity.Rising, 0, 5).Count);
    }

    /// <summary>边缘对模式测量条宽。</summary>
    [TestMethod]
    public void LineCaliper_PairModeMeasuresStripeWidth()
    {
        using var frame = BrightStripe();
        var raw = VisionLineCaliper.Measure(frame, new CaliperOptions(new PointD(20, 50.5), new PointD(80, 50.5), 3), 1, options => new CaliperMeasurer().Measure(frame, options));
        var result = raw.WithEdgeMode(EVisionCaliperEdgeMode.Pair, ECaliperPolarity.Rising, 5, 30);
        Assert.AreEqual(1, result.Pairs.Count);
        var pair = result.Pairs[0];
        Assert.AreEqual(12, pair.Width, .5); Assert.AreEqual(46, pair.Midpoint.X, .5); Assert.AreEqual(50.5, pair.Midpoint.Y, 1e-6);
        Assert.IsTrue(pair.First.Gradient > 0 && pair.Second.Gradient < 0);
        Assert.AreEqual(pair.Width, result.Width);
        StringAssert.Contains(result.Summary, "边缘对 1，宽度");
        Assert.AreEqual(0, raw.WithEdgeMode(EVisionCaliperEdgeMode.Pair, ECaliperPolarity.Rising, 0, 10).Pairs.Count);
        Assert.AreEqual(0, raw.WithEdgeMode(EVisionCaliperEdgeMode.Single, ECaliperPolarity.Rising, 0, 100).Pairs.Count);
        Assert.AreEqual("stripe-frame", ((IVisionGeometryFact)result).FrameId);
        Assert.IsTrue(result.DisplayGeometry.Count > 0);
    }

    /// <summary>非 1px 采样间隔走托管采样。</summary>
    [TestMethod]
    public void LineCaliper_ScanStepChangesProfileSampling()
    {
        using var frame = BrightStripe();
        var result = VisionLineCaliper.Measure(frame, new CaliperOptions(new PointD(20, 50.5), new PointD(80, 50.5), 2, polarity: ECaliperPolarity.Rising), 2,
            options => new CaliperMeasurer().Measure(frame, options));
        Assert.AreEqual(31, result.Profile.Count);
        Assert.AreEqual(2, result.SampleStep, 1e-9);
        Assert.IsNull(result.Line);
        Assert.AreEqual(1, result.Edges.Count); Assert.AreEqual(40, result.Edges[0].Position.X, 1);
    }

    /// <summary>托管采样与直线卡尺算子在 1px 间隔下结果一致。</summary>
    [TestMethod]
    public void LineCaliper_ManagedSamplingMatchesOperator()
    {
        using var frame = BrightStripe();
        var options = new CaliperOptions(new PointD(20.3, 50.5), new PointD(80.3, 48.5), 2);
        var viaOperator = VisionLineCaliper.Measure(frame, options, 1, o => new CaliperMeasurer().Measure(frame, o));
        var managed = VisionLineCaliper.Measure(frame, options, 1, null);
        Assert.AreEqual(viaOperator.Edges.Count, managed.Edges.Count);
        for (int i = 0; i < managed.Edges.Count; i++) Assert.AreEqual(viaOperator.Edges[i].Distance, managed.Edges[i].Distance, 1e-9);
        CollectionAssert.AreEqual(viaOperator.Profile.ToArray(), managed.Profile.ToArray());
    }

    /// <summary>圆弧上的边缘对。</summary>
    [TestMethod]
    public void ArcCaliper_PairModeMeasuresRingWidthAlongArc()
    {
        using var frame = BrightStripe();
        var raw = VisionArcCaliper.Measure(frame, new VisionArcCaliperOptions(new PointD(46, 90), 40, 225, 90, halfWidth: 2));
        var result = raw.WithEdgeMode(EVisionCaliperEdgeMode.Pair, ECaliperPolarity.Rising, 0, 100);
        Assert.AreEqual(1, result.Pairs.Count);
        var pair = result.Pairs[0];
        Assert.IsTrue(pair.Width >= 11 && pair.Width <= 13.5);
        Assert.AreEqual(46, pair.Midpoint.X, 1);
        Assert.AreEqual(40, Math.Sqrt(Math.Pow(pair.Midpoint.X - 46, 2) + Math.Pow(pair.Midpoint.Y - 90, 2)), .01);
    }

    /// <summary>扇形卡尺部分在图外时只在图内部分取边缘，完全在图外时不测量。</summary>
    [TestMethod]
    public void SectorCaliper_PartlyOutsideImage_StillFindsEdgeInside()
    {
        using var frame = BrightDisc();
        var scan = new VisionCaliperScan(new PointD(60, 50), new PointD(110, 50), 2, new PointD(50, 50));
        var edges = VisionSectorCaliper.Measure(frame, scan, 2, 1, 20, ECaliperPolarity.Falling, 2, out bool measured);
        Assert.IsTrue(measured); Assert.AreEqual(1, edges.Count);
        Assert.AreEqual(70, edges[0].Position.X, .7); Assert.AreEqual(10, edges[0].Distance, .7);
        var outside = new VisionCaliperScan(new PointD(160, 50), new PointD(210, 50), 2, new PointD(50, 50));
        Assert.AreEqual(0, VisionSectorCaliper.Measure(frame, outside, 2, 1, 20, ECaliperPolarity.Any, 2, out bool outsideMeasured).Count);
        Assert.IsFalse(outsideMeasured);
    }

    /// <summary>只保留采样带完全在图内的一段。</summary>
    [TestMethod]
    public void LineScanClip_KeepsOnlyTheSegmentWhoseBandIsInside()
    {
        var info = new ImageInfo(100, 100, EPixelLayout.Gray8);
        var clip = VisionLineScanClip.Inside(info, new PointD(-20, 50), new PointD(80, 50), 2);
        Assert.IsNotNull(clip);
        Assert.AreEqual(20.5, clip!.Value.From, 1e-6); Assert.AreEqual(100, clip.Value.To, 1e-6);
        Assert.IsNull(VisionLineScanClip.Inside(info, new PointD(10, 1), new PointD(90, 1), 2));
        Assert.IsNull(VisionLineScanClip.Inside(info, new PointD(150, 50), new PointD(250, 50), 2));
    }

    /// <summary>忽略点数：逐个剔除残差最大的点再拟合。</summary>
    [TestMethod]
    public void FitIgnoring_RemovesWorstResidualPoints()
    {
        var points = Enumerable.Range(0, 8).Select(i => new PointD(i * 10, i == 3 ? 10.8 : 10)).ToArray();
        var fitter = new RobustLineFitter();
        RobustLineResult Fit(IReadOnlyList<PointD> p) => fitter.Fit("f", p, 1, 256, 3);
        double Residual(RobustLineResult f, PointD p) => VisionFitIgnoring.LineDistance(f.A, f.B, p);
        Assert.AreEqual(8, VisionFitIgnoring.FitIgnoring(points, 0, 3, Fit, f => f.InlierIndices, Residual).Inliers.Count);
        var (fit, kept) = VisionFitIgnoring.FitIgnoring(points, 1, 3, Fit, f => f.InlierIndices, Residual);
        CollectionAssert.AreEqual(new[] { 0, 1, 2, 4, 5, 6, 7 }, kept.ToArray());
        Assert.IsTrue(fit.RmsError < 1e-9);
        Assert.AreEqual(3, VisionFitIgnoring.FitIgnoring(points, 10, 3, Fit, f => f.InlierIndices, Residual).Inliers.Count);
    }

    /// <summary>非法圆弧采样带明确抛出参数异常。</summary>
    [TestMethod]
    public void ArcCaliperOptions_RejectInvalidBands()
    {
        Assert.Throws<ArgumentException>(() => new VisionArcCaliperOptions(new PointD(50, 50), 0, 0, 90));
        Assert.Throws<ArgumentException>(() => new VisionArcCaliperOptions(new PointD(50, 50), 30, 0, 0));
        Assert.Throws<ArgumentException>(() => new VisionArcCaliperOptions(new PointD(50, 50), 30, 0, 400));
        Assert.Throws<ArgumentException>(() => new VisionArcCaliperOptions(new PointD(50, 50), 5, 0, 90, halfWidth: 10));
        Assert.Throws<ArgumentException>(() => new VisionArcCaliperOptions(new PointD(50, 50), 30, 0, 90, scanStep: 0));
        using var frame = HalfBright();
        Assert.Throws<ArgumentException>(() => VisionArcCaliper.Measure(frame, new VisionArcCaliperOptions(new PointD(50, 50), 60, 0, 90)));
    }

    /// <summary>直线卡尺结果保留原成员名。</summary>
    [TestMethod]
    public void LineMeasurement_KeepsCaliperMemberNames()
    {
        using var frame = HalfBright();
        var line = new CaliperMeasurer().Measure(frame, new CaliperOptions(new PointD(30, 50.5), new PointD(70, 50.5), polarity: ECaliperPolarity.Rising));
        var measurement = VisionCaliperMeasurement.FromLine(line);
        Assert.AreEqual(EVisionCaliperShape.Line, measurement.Shape);
        Assert.AreEqual(line.Count, measurement.Count);
        Assert.AreEqual(line.Edges[0].Position, measurement.Edges[0].Position);
        CollectionAssert.AreEqual(line.Profile.ToArray(), measurement.Profile.ToArray());
        Assert.IsNull(measurement.Radius);
        foreach (var member in new[] { "Start", "End", "Profile", "Edges", "Count", "MeasuredEdges", "LocatedEdges", "SampleStep", "FrameId" })
            Assert.IsNotNull(typeof(VisionCaliperMeasurement).GetProperty(member), member);
    }

    /// <summary>彩色输入不隐式转换。</summary>
    [TestMethod]
    public void ColorInput_IsNotSupported()
    {
        using var image = VisionImage.CopyFrom(new ImageInfo(100, 100, EPixelLayout.Bgr24), new byte[30000]);
        using var frame = new ImageFrame("color", image);
        Assert.ThrowsExactly<NotSupportedException>(() => VisionArcCaliper.Measure(frame, new VisionArcCaliperOptions(new PointD(50, 50), 30, 0, 90)));
    }
}
