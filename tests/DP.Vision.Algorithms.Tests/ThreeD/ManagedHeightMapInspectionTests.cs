using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Algorithms.Tests;

/// <summary>高度图补洞/平滑、共面度、间隙面差。</summary>
[TestClass]
public sealed class ManagedHeightMapInspectionTests
{
    private static VisionHeightMap Map(int w, int h, Func<int, int, float> z, double scale = 1)
    {
        var a = new float[w * h];
        for (int r = 0; r < h; r++) for (int c = 0; c < w; c++) a[r * w + c] = z(c, r);
        return VisionHeightMap.FromHeights(w, h, a, scale, scale);
    }

    /// <summary>平面上的小孔被精确补上（线性插值对平面是精确的）；贴边缺口、超长缺口保持无效。</summary>
    [TestMethod]
    public void FillHoles_PlaneHolesExact_BorderAndLongGapsKept()
    {
        Func<int, int, float> plane = (c, r) => (float)(1 + .1 * c + .2 * r);
        var map = Map(40, 30, (c, r) =>
            (c >= 10 && c < 13 && r >= 5 && r < 8) || (c == 0 && r == 3) || (r == 20 && c >= 5 && c < 25) ? float.NaN : plane(c, r));
        var result = new HeightMapFilter().Filter(map, new HeightMapFilterOptions { MaxHoleSize = 4 });
        var o = result.HeightMap;
        for (int r = 5; r < 8; r++) for (int c = 10; c < 13; c++) Assert.AreEqual(plane(c, r), o[c, r], 1e-4, $"({c},{r})");
        Assert.IsTrue(float.IsNaN(o[0, 3]) == false, "贴左边的单点：列方向上下都有效，可以补");
        Assert.AreEqual(plane(0, 3), o[0, 3], 1e-4);
        // 20 长的行缺口：行方向不补，列方向上下有效（长 1）可以补。
        Assert.AreEqual(plane(15, 20), o[15, 20], 1e-4);
        Assert.AreEqual(9 + 1 + 20, result.FilledCount);
        var edge = Map(10, 1, (c, r) => c < 3 ? float.NaN : 1);
        Assert.AreEqual(0, new HeightMapFilter().Filter(edge, new HeightMapFilterOptions { MaxHoleSize = 5 }).FilledCount, "单行贴边缺口不补");
        var longGap = Map(20, 1, (c, r) => c >= 5 && c < 15 ? float.NaN : 1);
        Assert.AreEqual(0, new HeightMapFilter().Filter(longGap, new HeightMapFilterOptions { MaxHoleSize = 9 }).FilledCount);
        Assert.AreEqual(10, new HeightMapFilter().Filter(longGap, new HeightMapFilterOptions { MaxHoleSize = 10 }).FilledCount);
    }

    /// <summary>均值、高斯与逐点暴力归一化卷积一致；无效点保持无效；中值与暴力一致。</summary>
    [TestMethod]
    public void Smoothing_MatchesBruteForce_AndKeepsInvalid()
    {
        var random = new Random(7);
        var map = Map(37, 23, (c, r) => random.NextDouble() < .15 ? float.NaN : (float)(random.NextDouble() * 10 + 100));
        foreach (var kind in new[] { EHeightSmoothing.Mean, EHeightSmoothing.Gaussian, EHeightSmoothing.Median })
        foreach (int size in new[] { 3, 5, 9, 11 })
        {
            if (size == 11 && kind != EHeightSmoothing.Median) continue;
            var o = new HeightMapFilter().Filter(map, new HeightMapFilterOptions { Smoothing = kind, KernelSize = size }).HeightMap;
            var k = HeightMapFilter.Kernel(kind, size); int rad = size / 2;
            for (int r = 0; r < map.Height; r++)
            for (int c = 0; c < map.Width; c++)
            {
                if (float.IsNaN(map[c, r])) { Assert.IsTrue(float.IsNaN(o[c, r])); continue; }
                double expect;
                if (kind == EHeightSmoothing.Median)
                {
                    var v = new List<double>();
                    for (int y = Math.Max(0, r - rad); y <= Math.Min(map.Height - 1, r + rad); y++)
                    for (int x = Math.Max(0, c - rad); x <= Math.Min(map.Width - 1, c + rad); x++) if (!float.IsNaN(map[x, y])) v.Add(map[x, y]);
                    v.Sort(); expect = v.Count % 2 == 1 ? v[v.Count / 2] : (v[v.Count / 2 - 1] + v[v.Count / 2]) / 2;
                }
                else
                {
                    double s = 0, ws = 0;
                    for (int y = Math.Max(0, r - rad); y <= Math.Min(map.Height - 1, r + rad); y++)
                    for (int x = Math.Max(0, c - rad); x <= Math.Min(map.Width - 1, c + rad); x++)
                        if (!float.IsNaN(map[x, y])) { double kw = k[x - c + rad] * k[y - r + rad]; s += kw * map[x, y]; ws += kw; }
                    expect = s / ws;
                }
                Assert.AreEqual(expect, o[c, r], 2e-4, $"{kind} {size} ({c},{r})");
            }
        }
    }

    /// <summary>单行、单列、全无效、窗口比图大：不越界，结果合理。</summary>
    [TestMethod]
    public void Filter_TinyAndEmptyMaps()
    {
        var f = new HeightMapFilter();
        foreach (var (w, h) in new[] { (1, 1), (1, 40), (40, 1), (3, 2) })
        foreach (var kind in new[] { EHeightSmoothing.Mean, EHeightSmoothing.Gaussian, EHeightSmoothing.Median })
        {
            var map = Map(w, h, (c, r) => 5);
            var o = f.Filter(map, new HeightMapFilterOptions { Smoothing = kind, KernelSize = 11, MaxHoleSize = 3 }).HeightMap;
            for (int r = 0; r < h; r++) for (int c = 0; c < w; c++) Assert.AreEqual(5f, o[c, r], 1e-6f);
        }
        var empty = Map(30, 20, (c, r) => float.NaN);
        var e = f.Filter(empty, new HeightMapFilterOptions { Smoothing = EHeightSmoothing.Median, KernelSize = 5, MaxHoleSize = 10 });
        Assert.AreEqual(0, e.ValidCount); Assert.AreEqual(0, e.FilledCount);
    }

    /// <summary>参数非法时报清楚的错。</summary>
    [TestMethod]
    public void FilterOptions_Rejected()
    {
        var map = Map(4, 4, (c, r) => 1);
        var f = new HeightMapFilter();
        Assert.ThrowsExactly<ArgumentException>(() => f.Filter(map, new HeightMapFilterOptions()));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => f.Filter(map, new HeightMapFilterOptions { Smoothing = EHeightSmoothing.Median, KernelSize = 13 }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => f.Filter(map, new HeightMapFilterOptions { Smoothing = EHeightSmoothing.Mean, KernelSize = 4 }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => f.Filter(map, new HeightMapFilterOptions { MaxHoleSize = -1 }));
    }

    private static RegionGeometry Square(int c, int r, int size) => new RegionGeometry(Enumerable.Range(r, size).Select(y => new RegionRun(y, c, c + size)));

    /// <summary>5×5 焊球在倾斜平面上，一个抬高、一个压低：最小二乘、贴合面结果正确，贴合面支撑点含抬高的那个。</summary>
    [TestMethod]
    public void Coplanarity_BallGrid_LeastSquaresAndSeating()
    {
        var bump = new Dictionary<(int, int), double> { [(1, 1)] = .05, [(3, 2)] = -.03 };
        var features = new List<RegionGeometry>();
        var heights = new float[100 * 100];
        for (int i = 0; i < 100 * 100; i++) heights[i] = float.NaN;
        for (int gy = 0; gy < 5; gy++)
        for (int gx = 0; gx < 5; gx++)
        {
            int c0 = 5 + gx * 20, r0 = 5 + gy * 20;
            features.Add(Square(c0, r0, 6));
            bump.TryGetValue((gx, gy), out double extra);
            for (int r = r0; r < r0 + 6; r++) for (int c = c0; c < c0 + 6; c++) heights[r * 100 + c] = (float)(10 + .002 * (c0 + 3) + .001 * (r0 + 3) + extra);
        }
        var map = VisionHeightMap.FromHeights(100, 100, heights, .1, .1);
        var m = new CoplanarityMeasurer();
        var seat = m.Measure(map, features, new CoplanarityOptions { FeatureHeight = EFeatureHeight.Mean });
        Assert.AreEqual(25, seat.ValidCount);
        Assert.AreEqual(3, seat.Features.Count(f => f.IsSeating));
        Assert.IsTrue(seat.Features[1 * 5 + 1].IsSeating, "抬高的焊球是支撑点");
        Assert.IsTrue(seat.MaxDeviation <= 1e-6, "所有特征都不高于贴合面");
        Assert.IsTrue(seat.Coplanarity > .05 && seat.Coplanarity < .12, $"{seat.Coplanarity}");
        var ls = m.Measure(map, features, new CoplanarityOptions { FeatureHeight = EFeatureHeight.Mean, Reference = ECoplanarityReference.LeastSquares });
        Assert.AreEqual(.08, ls.Coplanarity, .01);
        Assert.AreEqual(6, ls.HighestIndex); Assert.AreEqual(2 * 5 + 3, ls.LowestIndex);
        var given = m.Measure(map, features, new CoplanarityOptions { Reference = ECoplanarityReference.Given, Plane = ls.Plane, FeatureHeight = EFeatureHeight.Mean });
        Assert.AreEqual(ls.Coplanarity, given.Coplanarity, 1e-9);
    }

    /// <summary>贴合面与暴力枚举三点一致：三角形含重心且其他点都不高于该平面（Top、Bottom 都测）。</summary>
    [TestMethod]
    public void Seating_MatchesBruteForce()
    {
        var sets = new List<Point3D[]>();
        for (int seed = 0; seed < 25; seed++)
        {
            var random = new Random(seed);
            int n = 4 + seed % 20;
            sets.Add(Enumerable.Range(0, n).Select(_ => new Point3D(random.NextDouble() * 50 + 1000, random.NextDouble() * 30 - 500, random.NextDouble() * .2 + 5)).ToArray());
        }
        // 退化：完全共面的方格（重心落在很多条边上）、方格一角抬高、2×2 正方形一对角抬高（重心在对角线上）。
        sets.Add(Enumerable.Range(0, 25).Select(i => new Point3D(i % 5, i / 5, 1 + .1 * (i % 5))).ToArray());
        sets.Add(Enumerable.Range(0, 25).Select(i => new Point3D(i % 5, i / 5, i == 0 ? 1.5 : 1)).ToArray());
        sets.Add(new[] { new Point3D(0, 0, 2), new Point3D(1, 0, 1), new Point3D(0, 1, 1), new Point3D(1, 1, 2) });
        sets.Add(new[] { new Point3D(0, 0, 1), new Point3D(1, 0, 1), new Point3D(0, 1, 1), new Point3D(1, 1, 1), new Point3D(0, 0, 1) });
        for (int seed = 0; seed < sets.Count; seed++)
        {
            var pts = sets[seed]; int n = pts.Length;
            foreach (bool bottom in new[] { false, true })
            {
                var plane = CoplanarityMeasurer.Seating(pts, Enumerable.Range(0, n).ToList(), bottom, out var support);
                double cx = pts.Average(p => p.X), cy = pts.Average(p => p.Y);
                double best = bottom ? double.NegativeInfinity : double.PositiveInfinity;
                for (int a = 0; a < n; a++) for (int b = a + 1; b < n; b++) for (int c = b + 1; c < n; c++)
                {
                    var (pa, pb, pc) = (pts[a], pts[b], pts[c]);
                    double ux = pb.X - pa.X, uy = pb.Y - pa.Y, uz = pb.Z - pa.Z, vx = pc.X - pa.X, vy = pc.Y - pa.Y, vz = pc.Z - pa.Z;
                    double nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
                    if (Math.Abs(nz) < 1e-9) continue;
                    double zc = pa.Z - (nx * (cx - pa.X) + ny * (cy - pa.Y)) / nz;
                    bool ok = pts.All(p => { double zp = pa.Z - (nx * (p.X - pa.X) + ny * (p.Y - pa.Y)) / nz; return bottom ? p.Z >= zp - 1e-9 : p.Z <= zp + 1e-9; });
                    if (ok) best = bottom ? Math.Max(best, zc) : Math.Min(best, zc);
                }
                Assert.AreEqual(best, plane.ZAt(cx, cy), 1e-7, $"seed {seed} bottom {bottom}");
                foreach (var p in pts) Assert.IsTrue(bottom ? plane.SignedDistance(p) >= -1e-9 : plane.SignedDistance(p) <= 1e-9);
                Assert.AreEqual(3, support.Distinct().Count());
                Assert.IsTrue(support.All(i => Math.Abs(plane.SignedDistance(pts[i])) < 1e-9), "支撑点在平面上");
            }
        }
    }

    /// <summary>无效特征不参与；有效特征不足、共线时报错；越界区域报错。</summary>
    [TestMethod]
    public void Coplanarity_DegenerateInputs()
    {
        var map = Map(50, 50, (c, r) => c >= 40 ? float.NaN : (float)(1 + c * .01));
        var m = new CoplanarityMeasurer();
        var features = new List<RegionGeometry> { Square(2, 2, 3), Square(20, 2, 3), Square(10, 20, 3), Square(42, 42, 3) };
        var result = m.Measure(map, features);
        Assert.AreEqual(3, result.ValidCount);
        Assert.IsTrue(double.IsNaN(result.Features[3].Deviation));
        Assert.IsFalse(result.Features[3].IsValid);
        Assert.ThrowsExactly<InvalidOperationException>(() => m.Measure(map, features.Take(2).Append(features[3]).ToList()));
        var collinear = new List<RegionGeometry> { Square(2, 2, 3), Square(10, 2, 3), Square(20, 2, 3) };
        Assert.ThrowsExactly<InvalidOperationException>(() => m.Measure(map, collinear));
        Assert.ThrowsExactly<InvalidOperationException>(() => m.Measure(map, collinear, new CoplanarityOptions { Reference = ECoplanarityReference.LeastSquares }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => m.Measure(map, new List<RegionGeometry> { Square(48, 48, 5), Square(1, 1, 2), Square(5, 9, 2) }));
    }

    private static HeightProfile Profile(Func<double, double> height, double length, double step)
    {
        int n = (int)Math.Round(length / step) + 1;
        return new HeightProfile(new PointD(0, 0), new PointD(length, 0), Enumerable.Range(0, n).Select(i => new HeightProfileSample(i * step, height(i * step), new PointD(i * step, 0))), false, "mm");
    }

    /// <summary>缝宽 2、右侧高 0.3：缺数据缝与带斜壁的缝都测准；斜壁时边缘落在阈值线交点。</summary>
    [TestMethod]
    public void GapFlush_MeasuresGapAndFlush()
    {
        var m = new GapFlushMeasurer();
        var holes = Profile(d => d < 10 ? 1 : d < 12 ? double.NaN : 1.3, 22, .05);
        var r = m.Measure(holes, new GapFlushOptions { SurfaceLength = 4, GapDepth = .1 });
        Assert.AreEqual(2, r.Gap, .06); Assert.AreEqual(.3, r.Flush, 1e-9); Assert.AreEqual(0, r.AngleDegrees, 1e-6);
        // 斜壁：10..10.5 从 1 降到 0，11.5..12 从 0 升到 1.3。阈值线 0.9 → 左边缘 10.05；右侧阈值 1.2 → 11.5 + 0.5·1.2/1.3。
        var slope = Profile(d => d < 10 ? 1 : d < 10.5 ? 1 - (d - 10) * 2 : d < 11.5 ? 0 : d < 12 ? (d - 11.5) * 2.6 : 1.3, 22, .01);
        var s = m.Measure(slope, new GapFlushOptions { SurfaceLength = 4, GapDepth = .1 });
        Assert.AreEqual(10.05, s.LeftEdge, 1e-6); Assert.AreEqual(11.5 + .5 * 1.2 / 1.3, s.RightEdge, 1e-6);
        Assert.AreEqual(.3, s.Flush, 1e-9);
        // 表面有个别缺点、有噪声也不影响。
        var random = new Random(3);
        var noisy = Profile(d => d < 10 ? (random.NextDouble() < .05 ? double.NaN : 1 + random.NextDouble() * .01) : d < 12 ? -1 : 1.3 + random.NextDouble() * .01, 22, .05);
        var n = m.Measure(noisy, new GapFlushOptions { SurfaceLength = 4, GapDepth = .2 });
        Assert.AreEqual(.3, n.Flush, .01);
    }

    /// <summary>没有缝、表面段太长、表面点不够：报错。</summary>
    [TestMethod]
    public void GapFlush_Rejected()
    {
        var m = new GapFlushMeasurer();
        var flat = Profile(_ => 1, 20, .1);
        Assert.ThrowsExactly<InvalidOperationException>(() => m.Measure(flat, new GapFlushOptions { SurfaceLength = 4 }));
        Assert.ThrowsExactly<InvalidOperationException>(() => m.Measure(flat, new GapFlushOptions { SurfaceLength = 10 }));
        var sparse = Profile(d => d < 3 ? double.NaN : d < 10 ? 1 : d < 12 ? double.NaN : 1, 20, .5);
        Assert.ThrowsExactly<InvalidOperationException>(() => m.Measure(sparse, new GapFlushOptions { SurfaceLength = 4 }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => m.Measure(flat, new GapFlushOptions { GapDepth = 0 }));
    }
}
