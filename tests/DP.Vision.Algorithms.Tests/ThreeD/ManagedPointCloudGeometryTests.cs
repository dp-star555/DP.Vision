using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Algorithms.Tests;

/// <summary>近邻索引、法向、聚类、形状拟合。</summary>
[TestClass]
public sealed class ManagedPointCloudGeometryTests
{
    /// <summary>k 近邻、半径查询与暴力一致（含大量重合点、跳过无效点）。</summary>
    [TestMethod]
    public void Index_MatchesBruteForce()
    {
        var random = new Random(5);
        var pts = Enumerable.Range(0, 3000).Select(i => i % 7 == 0 ? new Point3D(1, 1, 1) : i % 13 == 0 ? new Point3D(double.NaN, 0, 0) : new Point3D(random.NextDouble() * 10, random.NextDouble() * 3, random.NextDouble() * .1)).ToList();
        var cloud = VisionPointCloud.FromPoints(pts);
        var index = new PointCloudIndex(cloud);
        Assert.AreEqual(pts.Count(p => p.IsValid), index.Count);
        var ids = new int[15]; var d2 = new double[15]; var radius = new List<int>();
        for (int q = 0; q < 200; q++)
        {
            var c = q % 10 == 0 ? new Point3D(1, 1, 1) : new Point3D(random.NextDouble() * 12 - 1, random.NextDouble() * 4, random.NextDouble() * .2);
            var brute = Enumerable.Range(0, pts.Count).Where(i => pts[i].IsValid).Select(i => (i, d: Sq(pts[i], c))).OrderBy(t => t.d).ThenBy(t => t.i).ToList();
            int found = index.KNearest(c.X, c.Y, c.Z, 15, ids, d2);
            Assert.AreEqual(15, found);
            for (int j = 0; j < 15; j++) { Assert.AreEqual(brute[j].d, d2[j], 1e-9); }
            // 距离严格小于第 15 近的点必须全部在结果里（并列的取哪个由遍历顺序决定）。
            var must = brute.Where(t => t.d < brute[14].d).Select(t => t.i).ToList();
            CollectionAssert.IsSubsetOf(must, ids.ToList());
            CollectionAssert.AllItemsAreUnique(ids);
            index.Radius(c.X, c.Y, c.Z, .3, radius);
            CollectionAssert.AreEqual(brute.Where(t => t.d <= .09 + 1e-12).Select(t => t.i).OrderBy(i => i).ToList(), radius);
        }
        Assert.AreEqual(0, new PointCloudIndex(new float[0]).KNearest(0, 0, 0, 3, ids, d2));
    }

    private static double Sq(Point3D a, Point3D b)
    {
        double dx = (float)a.X - b.X, dy = (float)a.Y - b.Y, dz = (float)a.Z - b.Z; return dx * dx + dy * dy + dz * dz;
    }

    /// <summary>斜面法向等于平面法向并朝 +Z；球面法向沿径向并朝视点；共线、孤立点没有法向。</summary>
    [TestMethod]
    public void Normals_PlaneSphereAndDegenerate()
    {
        var random = new Random(3);
        var plane = VisionPointCloud.FromPoints(Enumerable.Range(0, 4000).Select(_ => { double x = random.NextDouble() * 10, y = random.NextDouble() * 10; return new Point3D(x, y, 5 - .3 * x + .2 * y); }));
        var r = new NormalEstimator().Estimate(plane);
        Assert.AreEqual(4000, r.EstimatedCount);
        double l = Math.Sqrt(.09 + .04 + 1);
        for (int i = 0; i < 4000; i += 97) { var n = r.Cloud.GetNormal(i); Assert.AreEqual(.3 / l, n.X, 1e-4); Assert.AreEqual(-.2 / l, n.Y, 1e-4); Assert.AreEqual(1 / l, n.Z, 1e-4); }
        Assert.IsTrue(r.MeanCurvature < 1e-6);
        var sphere = VisionPointCloud.FromPoints(Enumerable.Range(0, 5000).Select(_ => { double u = random.NextDouble() * 2 - 1, t = random.NextDouble() * 2 * Math.PI, s = Math.Sqrt(1 - u * u); return new Point3D(100 + 10 * s * Math.Cos(t), 10 * s * Math.Sin(t), 10 * u); }));
        var rs = new NormalEstimator().Estimate(sphere, new NormalEstimationOptions { Viewpoint = new Point3D(100, 0, 0) });
        for (int i = 0; i < 5000; i += 50)
        {
            var p = sphere[i]; var n = rs.Cloud.GetNormal(i);
            double dot = (n.X * (p.X - 100) + n.Y * p.Y + n.Z * p.Z) / 10;
            Assert.IsTrue(dot < -.98, $"朝球心（视点）：{dot}");
        }
        var line = VisionPointCloud.FromPoints(Enumerable.Range(0, 50).Select(i => new Point3D(i, 2 * i, 0)).Append(new Point3D(double.NaN, 0, 0)));
        var rl = new NormalEstimator().Estimate(line);
        Assert.AreEqual(0, rl.EstimatedCount);
        Assert.IsTrue(double.IsNaN(rl.Cloud.GetNormal(3).X));
        var sparse = new NormalEstimator().Estimate(plane, new NormalEstimationOptions { Radius = 1e-6 });
        Assert.AreEqual(0, sparse.EstimatedCount, "半径内邻点不足");
    }

    /// <summary>有序点云（台阶高度图）：图像邻域法向与 k-d 树一致；台阶边缘不把两层混在一起（自动跳变阈值）。</summary>
    [TestMethod]
    public void Normals_OrganizedMatchesKdAndRespectsSteps()
    {
        var random = new Random(4);
        var heights = new float[80 * 60];
        for (int r = 0; r < 60; r++) for (int c = 0; c < 80; c++) heights[r * 80 + c] = r == 30 && c == 30 ? float.NaN : (float)(.05 * c + (c >= 40 ? 5 : 0) + (random.NextDouble() - .5) * 1e-4);
        var cloud = VisionHeightMap.FromHeights(80, 60, heights, .1, .1).ToPointCloud();
        Assert.IsTrue(cloud.IsOrganized);
        var organized = new NormalEstimator().Estimate(cloud).Cloud;
        var kd = new NormalEstimator().Estimate(cloud, new NormalEstimationOptions { UseImageNeighbors = false, Radius = .35 }).Cloud;
        double expectX = -.5 / Math.Sqrt(1.25), expectZ = 1 / Math.Sqrt(1.25);
        for (int r = 2; r < 58; r++)
        for (int c = 2; c < 78; c++)
        {
            int i = r * 80 + c;
            if (!cloud.IsValid(i)) { Assert.IsTrue(double.IsNaN(organized.GetNormal(i).X)); continue; }
            var n = organized.GetNormal(i);
            Assert.AreEqual(expectX, n.X, 2e-3, $"({c},{r}) 台阶两侧也是斜面法向"); Assert.AreEqual(expectZ, n.Z, 2e-3);
            var m = kd.GetNormal(i);
            Assert.AreEqual(n.X, m.X, 3e-3); Assert.AreEqual(n.Z, m.Z, 3e-3);
        }
    }

    /// <summary>聚类与暴力连通分量一致；排序、噪声、过大、上限计数正确；有向包围盒尺寸正确。</summary>
    [TestMethod]
    public void Cluster_MatchesBruteForce()
    {
        for (int seed = 0; seed < 6; seed++)
        {
            var random = new Random(seed);
            var pts = new List<Point3D>();
            int blobs = 3 + seed;
            for (int b = 0; b < blobs; b++)
            {
                double cx = b * 7, cy = (b % 2) * 5, cz = random.NextDouble();
                int m = 20 + random.Next(200);
                for (int i = 0; i < m; i++) pts.Add(new Point3D(cx + random.NextDouble() * 2, cy + random.NextDouble() * 2, cz + random.NextDouble() * .5));
            }
            for (int i = 0; i < 30; i++) pts.Add(new Point3D(random.NextDouble() * 60, random.NextDouble() * 20 + 30, random.NextDouble() * 10));
            pts = pts.OrderBy(_ => random.Next()).ToList();
            double tol = .4 + seed * .1;
            var cloud = VisionPointCloud.FromPoints(pts);
            var result = new PointCloudClusterer().Cluster(cloud, new PointCloudClusterOptions { Tolerance = tol, MinPoints = 5 });
            var expect = BruteComponents(pts, tol).Where(c => c.Count >= 5).OrderByDescending(c => c.Count).ThenBy(c => c[0]).ToList();
            Assert.AreEqual(expect.Count, result.Clusters.Count, $"seed {seed}");
            for (int k = 0; k < expect.Count; k++) CollectionAssert.AreEqual(expect[k], result.Clusters[k].Indices.ToList());
            Assert.AreEqual(pts.Count - expect.Sum(c => c.Count), result.NoiseCount);
        }
        var bar = VisionPointCloud.FromPoints(Enumerable.Range(0, 400).Select(i => new Point3D(i % 100 * .1, i / 100 * .1, 0)));
        var bars = new PointCloudClusterer().Cluster(bar, new PointCloudClusterOptions { Tolerance = .15, MaxClusters = 1 });
        Assert.AreEqual(1, bars.Clusters.Count);
        var box = bars.Clusters[0].Box;
        Assert.AreEqual(9.9, box.Size1, 1e-4); Assert.AreEqual(.3, box.Size2, 1e-4); Assert.AreEqual(0, box.Size3, 1e-6);
        Assert.AreEqual(1, Math.Abs(box.Axis1.X), 1e-9);
        var limited = new PointCloudClusterer().Cluster(VisionPointCloud.FromPoints(Enumerable.Range(0, 30).Select(i => new Point3D(i * 10, 0, 0))), new PointCloudClusterOptions { Tolerance = 1, MinPoints = 1, MaxClusters = 4 });
        Assert.AreEqual(4, limited.Clusters.Count); Assert.AreEqual(26, limited.DroppedClusters);
        Assert.AreEqual(0, limited.Clusters[0].Indices[0]);
        var big = new PointCloudClusterer().Cluster(bar, new PointCloudClusterOptions { Tolerance = .15, MaxPoints = 100 });
        Assert.AreEqual(400, big.OversizedCount);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new PointCloudClusterer().Cluster(VisionPointCloud.FromPoints(new[] { new Point3D(0, 0, 0), new Point3D(1e6, 0, 0) }), new PointCloudClusterOptions { Tolerance = 1e-3 }));
        Assert.AreEqual(0, new PointCloudClusterer().Cluster(VisionPointCloud.FromPoints(new[] { new Point3D(double.NaN, 0, 0) }), new PointCloudClusterOptions()).Clusters.Count);
    }

    private static List<List<int>> BruteComponents(List<Point3D> pts, double tol)
    {
        int n = pts.Count; var label = Enumerable.Repeat(-1, n).ToArray(); var comps = new List<List<int>>();
        for (int s = 0; s < n; s++)
        {
            if (label[s] >= 0) continue;
            var comp = new List<int> { s }; label[s] = comps.Count;
            for (int h = 0; h < comp.Count; h++)
                for (int j = 0; j < n; j++)
                    if (label[j] < 0 && Sq(pts[comp[h]], new Point3D((float)pts[j].X, (float)pts[j].Y, (float)pts[j].Z)) <= tol * tol) { label[j] = comps.Count; comp.Add(j); }
            comp.Sort(); comps.Add(comp);
        }
        return comps;
    }

    private static IEnumerable<Point3D> Outliers(Random random, int count, double span) => Enumerable.Range(0, count).Select(_ => new Point3D(random.NextDouble() * span - span / 2, random.NextDouble() * span - span / 2, random.NextDouble() * span - span / 2));

    /// <summary>带噪声和 40% 离群点的球、任意方向圆柱、直线：参数准确；半径范围起作用。</summary>
    [TestMethod]
    public void Primitives_RecoverShapes()
    {
        var random = new Random(9);
        var center = new Point3D(500, -300, 40);
        var sphere = Enumerable.Range(0, 3000).Select(_ => { double u = random.NextDouble(), t = random.NextDouble() * 2 * Math.PI, s = Math.Sqrt(1 - u * u), r = 12.5 + (random.NextDouble() - .5) * .02; return new Point3D(center.X + r * s * Math.Cos(t), center.Y + r * s * Math.Sin(t), center.Z + r * u); })
            .Concat(Outliers(random, 2000, 60).Select(p => new Point3D(p.X + center.X, p.Y + center.Y, p.Z + center.Z))).ToList();
        var fit = new PrimitiveFitter().Fit(VisionPointCloud.FromPoints(sphere), new PrimitiveFitOptions { Kind = EPrimitiveKind.Sphere, DistanceThreshold = .05 });
        Assert.AreEqual(12.5, fit.Radius, .005); Assert.AreEqual(0, fit.Center.DistanceTo(center), .01);
        Assert.IsTrue(fit.InlierCount >= 3000 && fit.InlierCount < 3100, $"{fit.InlierCount}");

        // 圆柱：轴 (1, 2, 2)/3 过 (10, 20, 30)，半径 4，长 30。
        double ax = 1 / 3.0, ay = 2 / 3.0, az = 2 / 3.0;
        var (e1, e2) = (new Point3D(2 / 3.0, -2 / 3.0, 1 / 3.0), new Point3D(2 / 3.0, 1 / 3.0, -2 / 3.0));
        var cyl = Enumerable.Range(0, 4000).Select(_ => { double t = random.NextDouble() * 30 - 15, a = random.NextDouble() * 2 * Math.PI, r = 4 + (random.NextDouble() - .5) * .01; return new Point3D(10 + ax * t + r * (Math.Cos(a) * e1.X + Math.Sin(a) * e2.X), 20 + ay * t + r * (Math.Cos(a) * e1.Y + Math.Sin(a) * e2.Y), 30 + az * t + r * (Math.Cos(a) * e1.Z + Math.Sin(a) * e2.Z)); })
            .Concat(Outliers(random, 1500, 40).Select(p => new Point3D(p.X + 10, p.Y + 20, p.Z + 30))).ToList();
        var fc = new PrimitiveFitter().Fit(VisionPointCloud.FromPoints(cyl), new PrimitiveFitOptions { Kind = EPrimitiveKind.Cylinder, DistanceThreshold = .05 });
        Assert.AreEqual(4, fc.Radius, .005);
        Assert.AreEqual(1, fc.Direction.X * ax + fc.Direction.Y * ay + fc.Direction.Z * az, 1e-4);
        Assert.AreEqual(30, fc.Length, .5);
        var axisDist = new Point3D(fc.Center.X - 10, fc.Center.Y - 20, fc.Center.Z - 30);
        double along = axisDist.X * ax + axisDist.Y * ay + axisDist.Z * az;
        Assert.AreEqual(0, Math.Sqrt(axisDist.X * axisDist.X + axisDist.Y * axisDist.Y + axisDist.Z * axisDist.Z - along * along), .01, "中心在轴上");
        var pose = fc.Pose;
        Assert.AreEqual(1, pose[0, 2] * ax + pose[1, 2] * ay + pose[2, 2] * az, 1e-4);

        var line = Enumerable.Range(0, 500).Select(i => new Point3D(1 + i * .1 * .6, 2 + i * .1 * .8, 3 + (random.NextDouble() - .5) * .01)).Concat(Outliers(random, 500, 50)).ToList();
        var fl = new PrimitiveFitter().Fit(VisionPointCloud.FromPoints(line), new PrimitiveFitOptions { Kind = EPrimitiveKind.Line, DistanceThreshold = .02 });
        Assert.AreEqual(.6, Math.Abs(fl.Direction.X), 1e-3); Assert.AreEqual(.8, Math.Abs(fl.Direction.Y), 1e-3);
        Assert.AreEqual(49.9, fl.Length, .05);

        // 半径范围：两个球，只要小的。
        var two = Enumerable.Range(0, 2000).Select(i => { double u = random.NextDouble() * 2 - 1, t = random.NextDouble() * 2 * Math.PI, s = Math.Sqrt(1 - u * u), r = i % 3 == 0 ? 2 : 6; double ox = i % 3 == 0 ? 20 : 0; return new Point3D(ox + r * s * Math.Cos(t), r * s * Math.Sin(t), r * u); }).ToList();
        var small = new PrimitiveFitter().Fit(VisionPointCloud.FromPoints(two), new PrimitiveFitOptions { Kind = EPrimitiveKind.Sphere, DistanceThreshold = .01, MaxRadius = 3 });
        Assert.AreEqual(2, small.Radius, 1e-3);
    }

    /// <summary>点太少、全共面（球无解）、直线上求圆柱：报证据不足，不返回假结果。</summary>
    [TestMethod]
    public void Primitives_Degenerate()
    {
        var f = new PrimitiveFitter();
        Assert.ThrowsExactly<AlgorithmStatusException>(() => f.Fit(VisionPointCloud.FromPoints(new[] { new Point3D(0, 0, 0), new Point3D(1, 0, 0) }), new PrimitiveFitOptions { Kind = EPrimitiveKind.Sphere }));
        var flat = VisionPointCloud.FromPoints(Enumerable.Range(0, 400).Select(i => new Point3D(i % 20, i / 20, 0)));
        Assert.ThrowsExactly<AlgorithmStatusException>(() => f.Fit(flat, new PrimitiveFitOptions { Kind = EPrimitiveKind.Sphere, DistanceThreshold = .01, MaxRadius = 50, MaxIterations = 300 }));
        var line = VisionPointCloud.FromPoints(Enumerable.Range(0, 100).Select(i => new Point3D(i, 0, 0)));
        Assert.ThrowsExactly<AlgorithmStatusException>(() => f.Fit(line, new PrimitiveFitOptions { Kind = EPrimitiveKind.Cylinder }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => f.Fit(line, new PrimitiveFitOptions { Kind = EPrimitiveKind.Sphere, MinRadius = 5, MaxRadius = 2 }));
    }
}
