using System;
using System.Collections.Generic;
using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Conformance;

/// <summary>点云滤波一致性：裁剪精确、体素下采样覆盖且减少点数、统计离群点去掉飞点而保留表面、各步计数自洽。</summary>
public abstract class PointCloudFilterConformance
{
    /// <summary>创建被测引擎。</summary>
    protected abstract IPointCloudFilter Create();

    private static VisionPointCloud Surface(int outliers, out int surfaceCount)
    {
        var random = new Random(3); var xyz = new List<float>();
        for (int r = 0; r < 50; r++) for (int c = 0; c < 60; c++) { xyz.Add(c * .1f); xyz.Add(r * .1f); xyz.Add((float)(Math.Sin(c * .1) * .2 + (random.NextDouble() - .5) * .005)); }
        surfaceCount = xyz.Count / 3;
        for (int i = 0; i < outliers; i++) { xyz.Add((float)(random.NextDouble() * 6)); xyz.Add((float)(random.NextDouble() * 5)); xyz.Add((float)(2 + random.NextDouble() * 3)); }
        xyz.Add(float.NaN); xyz.Add(float.NaN); xyz.Add(float.NaN);
        return VisionPointCloud.Adopt(xyz.ToArray());
    }

    /// <summary>裁剪：输出恰为盒内的有效点。</summary>
    [TestMethod]
    public void Crop_KeepsExactlyInsidePoints()
    {
        var cloud = Surface(0, out int n);
        var box = new Box3D(new Point3D(1.05, 2.05, -1), new Point3D(3.05, 4.05, 1));
        int expected = 0; for (int i = 0; i < cloud.Count; i++) { var p = cloud[i]; if (p.IsValid && box.Contains(p.X, p.Y, p.Z)) expected++; }
        var result = Create().Filter(cloud, new PointCloudFilterOptions { CropBox = box });
        Assert.AreEqual(expected, result.Cloud.Count);
        Assert.AreEqual(cloud.Count, result.InputCount); Assert.AreEqual(n, result.ValidCount); Assert.AreEqual(expected, result.CroppedCount);
        for (int i = 0; i < result.Cloud.Count; i++) { var p = result.Cloud[i]; Assert.IsTrue(box.Contains(p.X, p.Y, p.Z)); }
    }

    /// <summary>体素下采样：点数明显减少；每个输入点到最近输出点不超过体素对角线。</summary>
    [TestMethod]
    public void Voxel_ReducesAndCovers()
    {
        var cloud = Surface(0, out int n);
        const double voxel = .35;
        var result = Create().Filter(cloud, new PointCloudFilterOptions { VoxelSize = voxel });
        Assert.IsTrue(result.Cloud.Count < n / 6 && result.Cloud.Count > n / 30, $"下采样后 {result.Cloud.Count} 点");
        Assert.AreEqual(result.Cloud.Count, result.VoxelCount);
        var output = new List<Point3D>(); for (int i = 0; i < result.Cloud.Count; i++) output.Add(result.Cloud[i]);
        double limit = voxel * Math.Sqrt(3);
        for (int i = 0; i < cloud.Count; i += 7)
        {
            var p = cloud[i]; if (!p.IsValid) continue;
            double best = double.MaxValue; foreach (var q in output) best = Math.Min(best, p.DistanceTo(q));
            Assert.IsTrue(best <= limit, $"点 {i} 离输出 {best}");
        }
    }

    /// <summary>统计离群点：表面上方 30 个飞点全部去掉，表面点保留 97% 以上。</summary>
    [TestMethod]
    public void Outliers_RemovesFlyingPoints()
    {
        var cloud = Surface(30, out int n);
        var result = Create().Filter(cloud, new PointCloudFilterOptions { OutlierNeighbors = 10, OutlierStdRatio = 2 });
        int flying = 0, surface = 0;
        for (int i = 0; i < result.Cloud.Count; i++) { if (result.Cloud[i].Z > 1) flying++; else surface++; }
        Assert.AreEqual(0, flying);
        Assert.IsTrue(surface >= n * .97, $"表面保留 {surface}/{n}");
        Assert.AreEqual(n + 30 - result.Cloud.Count, result.OutlierRemovedCount);
    }

    /// <summary>参数越界拒绝。</summary>
    [TestMethod]
    public void InvalidOptions_Rejected()
    {
        var cloud = Surface(0, out _);
        var filter = Create();
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => filter.Filter(cloud, new PointCloudFilterOptions { VoxelSize = -1 }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => filter.Filter(cloud, new PointCloudFilterOptions { OutlierNeighbors = 500 }));
    }
}
