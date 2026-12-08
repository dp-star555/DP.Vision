using System;
using System.Collections.Generic;
using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Conformance;

/// <summary>
/// 基准平面拟合一致性：带噪声和外点的倾斜平面被准确还原、法向朝上、NaN 忽略、竖直面可拟合、证据不足按契约报告。
/// </summary>
public abstract class PlaneFitterConformance
{
    /// <summary>创建被测引擎。</summary>
    protected abstract IPlaneFitter Create();

    private static readonly VisionPlane Truth = new VisionPlane(.03, -.02, 1, 5.5);

    private static VisionPointCloud Tilted(double outlierFraction, int seed, out int cleanCount)
    {
        var random = new Random(seed); var xyz = new List<float>(); cleanCount = 0;
        for (int r = 0; r < 40; r++)
            for (int c = 0; c < 60; c++)
            {
                double x = c * .5 - 10, y = r * .5 + 3;
                if (random.NextDouble() < outlierFraction) { xyz.Add((float)x); xyz.Add((float)y); xyz.Add((float)(Truth.ZAt(x, y) + (random.NextDouble() < .5 ? 1 : -1) * (1 + random.NextDouble() * 4))); continue; }
                xyz.Add((float)x); xyz.Add((float)y); xyz.Add((float)(Truth.ZAt(x, y) + (random.NextDouble() - .5) * .02)); cleanCount++;
            }
        return VisionPointCloud.Adopt(xyz.ToArray());
    }

    private static void AssertPlane(VisionPlane expected, VisionPlane actual, double angleDegrees, double offset)
    {
        double dot = expected.NormalX * actual.NormalX + expected.NormalY * actual.NormalY + expected.NormalZ * actual.NormalZ;
        Assert.IsTrue(Math.Acos(Math.Min(1, dot)) * 180 / Math.PI < angleDegrees, $"法向偏差过大：{actual}");
        Assert.AreEqual(expected.ZAt(0, 10), actual.ZAt(0, 10), offset, "平面位置偏差过大");
    }

    /// <summary>20% 外点（偏离 1..5）+ ±0.01 噪声：平面角度误差 &lt;0.05°，内点恰为干净点，RMS 与噪声同量级。</summary>
    [TestMethod]
    public void RecoversTiltedPlane_WithOutliers()
    {
        var cloud = Tilted(.2, 7, out int clean);
        var result = Create().Fit(cloud, new PlaneFitOptions { DistanceThreshold = .05, Iterations = 300 });
        AssertPlane(Truth, result.Plane, .05, .005);
        Assert.AreEqual(clean, result.InlierCount);
        Assert.AreEqual(cloud.Count, result.PointCount);
        Assert.IsTrue(result.RmsError < .01 && result.Flatness < .025, result.Summary);
        Assert.IsTrue(result.Plane.NormalZ > 0);
        Assert.AreEqual(Truth.TiltRadians * 180 / Math.PI, result.TiltDegrees, .05);
    }

    /// <summary>有序点云中的 NaN 空洞被忽略，不计入点数。</summary>
    [TestMethod]
    public void IgnoresInvalidPoints()
    {
        int w = 30, h = 20; var xyz = new float[w * h * 3];
        for (int i = 0; i < w * h; i++)
        {
            double x = i % w, y = i / w;
            xyz[i * 3] = (float)x; xyz[i * 3 + 1] = (float)y; xyz[i * 3 + 2] = i % 7 == 0 ? float.NaN : (float)Truth.ZAt(x, y);
        }
        var cloud = VisionPointCloud.Adopt(xyz, w, h);
        var result = Create().Fit(cloud);
        Assert.AreEqual(cloud.CountValid(), result.PointCount);
        Assert.AreEqual(result.PointCount, result.InlierCount);
        AssertPlane(Truth, result.Plane, .01, .001);
    }

    /// <summary>竖直面（墙面）也能拟合，法向按约定 X 分量非负。</summary>
    [TestMethod]
    public void FitsVerticalPlane()
    {
        var points = new List<Point3D>();
        for (int i = 0; i < 20; i++) for (int j = 0; j < 15; j++) points.Add(new Point3D(-4, i * .3, j * .2));
        var result = Create().Fit(VisionPointCloud.FromPoints(points), new PlaneFitOptions { DistanceThreshold = .01 });
        Assert.AreEqual(1, result.Plane.NormalX, 1e-6); Assert.AreEqual(-4, result.Plane.Distance, 1e-4);
        Assert.AreEqual(300, result.InlierCount);
    }

    /// <summary>点数不足、全部共线时抛出 InsufficientEvidence；参数越界抛 ArgumentOutOfRangeException。</summary>
    [TestMethod]
    public void InsufficientEvidence_IsReported()
    {
        var fitter = Create();
        var two = VisionPointCloud.FromPoints(new[] { new Point3D(0, 0, 0), new Point3D(1, 0, 0) });
        Assert.AreEqual(EAlgorithmStatus.InsufficientEvidence, Assert.ThrowsExactly<AlgorithmStatusException>(() => fitter.Fit(two)).Status);
        var line = new List<Point3D>(); for (int i = 0; i < 50; i++) line.Add(new Point3D(i, 2 * i, 3));
        Assert.AreEqual(EAlgorithmStatus.InsufficientEvidence, Assert.ThrowsExactly<AlgorithmStatusException>(() => fitter.Fit(VisionPointCloud.FromPoints(line))).Status);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => fitter.Fit(two, new PlaneFitOptions { DistanceThreshold = 0 }));
    }
}
