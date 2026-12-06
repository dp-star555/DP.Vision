using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Algorithms.Tests;

/// <summary>中立相机模型：投影、反投影、去畸变映射。</summary>
[TestClass]
public sealed class CameraModelTests
{
    [TestMethod]
    public void ProjectNormalize_RoundTrip()
    {
        var camera = new CameraIntrinsics(640, 480, 800, 810, 320.5, 240.5, -.3, .12, .001, -.002, -.02);
        foreach (var (x, y) in new[] { (0.0, 0.0), (.2, -.1), (-.3, .25), (.35, .3) })
        {
            var pixel = camera.Project(new PointD(x, y));
            var back = camera.Normalize(pixel);
            Assert.AreEqual(x, back.X, 1e-9); Assert.AreEqual(y, back.Y, 1e-9);
        }
        Assert.AreEqual(320.5, camera.Project(new PointD(0, 0)).X, 1e-12);
    }

    [TestMethod]
    public void UndistortMap_PrincipalPointMapsToItself_AndIdealIsIdentity()
    {
        var ideal = new CameraIntrinsics(4, 3, 10, 10, 2, 1.5);
        var (xs, ys) = ideal.UndistortMap(ideal);
        for (int i = 0; i < 12; i++) { Assert.AreEqual(i % 4 + .5, xs[i], 1e-6); Assert.AreEqual(i / 4 + .5, ys[i], 1e-6); }
        var barrel = new CameraIntrinsics(100, 100, 80, 80, 50, 50, k1: -.2);
        var (bx, by) = barrel.UndistortMap(barrel.Rectified());
        // 桶形畸变：理想图角点在原图上取样点更靠近中心。
        Assert.IsTrue(bx[0] > .5 && by[0] > .5);
        Assert.AreEqual(50.5, bx[50 * 100 + 50], 1e-3);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => barrel.Rectified(0));
    }
}
