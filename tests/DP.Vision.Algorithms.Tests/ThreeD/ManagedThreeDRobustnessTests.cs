using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Algorithms.Tests;

/// <summary>托管三维算子在异常与极限输入下的行为：结果正确、报错清楚、不出现性能悬崖。</summary>
[TestClass]
public sealed class ManagedThreeDRobustnessTests
{
    // 暴力 k 近邻统计离群点，作为参照。
    private static List<int> BruteForceInliers(VisionPointCloud cloud, int k, double ratio)
    {
        int n = cloud.Count; var mean = new double[n]; var d = new double[n];
        for (int i = 0; i < n; i++)
        {
            var p = cloud[i];
            for (int j = 0; j < n; j++) { var q = cloud[j]; double dx = (double)q.X - p.X, dy = (double)q.Y - p.Y, dz = (double)q.Z - p.Z; d[j] = j == i ? double.MaxValue : dx * dx + dy * dy + dz * dz; }
            var best = d.OrderBy(v => v).Take(k).ToArray(); double sum = 0; foreach (var v in best) sum += Math.Sqrt(v); mean[i] = sum / k;
        }
        double mu = mean.Average(), sigma = Math.Sqrt(mean.Sum(v => (v - mu) * (v - mu)) / n), limit = mu + ratio * sigma;
        return Enumerable.Range(0, n).Where(i => mean[i] <= limit).ToList();
    }

    /// <summary>远处个别飞点、两团相距很远、全部重合：统计离群点结果与暴力 k 近邻一致（k-d 树兜底，不退化成平方复杂度）。</summary>
    [TestMethod]
    public void StatisticalInliers_MatchBruteForce_OnSkewedDistributions()
    {
        var random = new Random(4);
        var clustered = Enumerable.Range(0, 1500).Select(i => new Point3D(i % 40 * 1e-3, i / 40 * 1e-3, random.NextDouble() * 1e-4)).Append(new Point3D(1e6, 1e6, 0)).ToList();
        var twoClusters = Enumerable.Range(0, 1200).Select(i => new Point3D(i % 2 * 1e5 + i % 30 * .01, i / 60 * .01, random.NextDouble() * .001)).ToList();
        var duplicates = Enumerable.Repeat(new Point3D(1, 2, 3), 300).Concat(Enumerable.Range(0, 30).Select(i => new Point3D(1 + i * .1, 2, 3))).ToList();
        foreach (var points in new[] { clustered, twoClusters, duplicates })
        {
            var cloud = VisionPointCloud.FromPoints(points);
            CollectionAssert.AreEqual(BruteForceInliers(cloud, 6, 1), PointCloudFiltering.StatisticalInliers(cloud, 6, 1));
        }
        CollectionAssert.DoesNotContain(PointCloudFiltering.StatisticalInliers(VisionPointCloud.FromPoints(clustered), 6, 1), clustered.Count - 1, "远处飞点被去掉");
    }

    /// <summary>统计离群点：10 万点聚在毫米范围、外加一个公里外的飞点，仍在秒级以内完成（均匀网格会把所有点放进一个格子）。</summary>
    [TestMethod]
    public void StatisticalInliers_FarOutlier_NoQuadraticBlowUp()
    {
        var points = Enumerable.Range(0, 100_000).Select(i => new Point3D(i % 300 * 1e-3, i / 300 * 1e-3, 0)).Append(new Point3D(1e7, 1e7, 0));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = new PointCloudFilter().Filter(VisionPointCloud.FromPoints(points), new PointCloudFilterOptions { OutlierNeighbors = 10 });
        Assert.AreEqual(1, result.OutlierRemovedCount);
        Assert.IsTrue(watch.Elapsed.TotalSeconds < 5, $"耗时 {watch.Elapsed.TotalSeconds:F1} s");
    }

    /// <summary>体素边长相对坐标过小（体素编号超出 long）时明确报错，不再把所有点并成一个体素。</summary>
    [TestMethod]
    public void Voxel_TooSmallForCoordinates_Throws()
    {
        var cloud = VisionPointCloud.FromPoints(new[] { new Point3D(0, 0, 0), new Point3D(1, 2, 3) });
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => PointCloudFiltering.VoxelDownsample(cloud, 1e-30));
        Assert.AreEqual(2, PointCloudFiltering.VoxelDownsample(cloud, 1e-9).Count);
    }

    /// <summary>九成外点：固定 200 次采样多半找不到平面，自适应采样能找到；置信度 0 时退回固定次数（与旧行为一致）。</summary>
    [TestMethod]
    public void PlaneFit_HighOutlierRatio_FoundByAdaptiveSampling()
    {
        var random = new Random(1);
        var cloud = VisionPointCloud.FromPoints(Enumerable.Range(0, 200_000).Select(i => i % 10 == 0 ? new Point3D(i % 1000, i / 1000, 0) : new Point3D(i % 1000, i / 1000, random.NextDouble() * 100)));
        var fit = new PlaneFitter().Fit(cloud, new PlaneFitOptions { DistanceThreshold = .01 });
        Assert.IsTrue(fit.InlierCount >= 20_000, fit.Summary);
        Assert.AreEqual(1, fit.Plane.NormalZ, 1e-9);
        var fixedCount = new PlaneFitter().Fit(cloud, new PlaneFitOptions { DistanceThreshold = .01, Confidence = 0, Iterations = 30 });
        Assert.IsTrue(fixedCount.InlierCount < 20_000, "30 次固定采样找不到（种子固定，可复现）");
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new PlaneFitOptions { Confidence = 1 }.Validate());
    }

    /// <summary>高度图偏移很大、间距很小：世界坐标单精度丢位，按局部坐标拟合再平移回来仍然准确。</summary>
    [TestMethod]
    public void FitPlaneOnHeightMap_LargeOffset_KeepsPrecision()
    {
        var z = new float[100 * 100];
        for (int r = 0; r < 100; r++) for (int c = 0; c < 100; c++) z[r * 100 + c] = (float)(5 + .002 * c - .001 * r);
        var map = VisionHeightMap.FromHeights(100, 100, z, .001, .001, 1e6, 2e6);
        var fit = HeightMapRegion.FitPlane(new PlaneFitter(), map, null, new PlaneFitOptions { DistanceThreshold = 1e-4 });
        Assert.AreEqual(10_000, fit.InlierCount);
        // dz/dx = 2，dz/dy = -1：法向 ∝ (-2, 1, 1)。
        Assert.AreEqual(-2 / Math.Sqrt(6), fit.Plane.NormalX, 1e-4);
        Assert.AreEqual(1 / Math.Sqrt(6), fit.Plane.NormalY, 1e-4);
        Assert.AreEqual(5 + .002 * 50 - .001 * 30, fit.Plane.ZAt(1e6 + .05, 2e6 + .03), 1e-4);
    }

    /// <summary>单行、单列、少于 3 点的区域：平面度为 NaN（无法确定），其余统计正常。</summary>
    [TestMethod]
    public void Flatness_UndeterminedForLineRegions()
    {
        var map = VisionHeightMap.FromHeights(50, 1, Enumerable.Range(0, 50).Select(i => (float)(i * .1)).ToArray());
        var result = new HeightMeasurer().Measure(map);
        Assert.IsTrue(double.IsNaN(result.Flatness));
        Assert.AreEqual(4.9, result.Max, 1e-6);
        var square = VisionHeightMap.FromHeights(3, 3, new float[] { 0, 0, 0, 0, 1, 0, 0, 0, 0 });
        Assert.IsTrue(new HeightMeasurer().Measure(square).Flatness > .5);
    }
}
