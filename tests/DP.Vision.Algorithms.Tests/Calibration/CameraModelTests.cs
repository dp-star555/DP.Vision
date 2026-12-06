using System;
using System.Linq;
using DP.Vision.Algorithms;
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

/// <summary>标定板点阵规则与相机参数文本。</summary>
[TestClass]
public sealed class CalibrationGridTests
{
    private static PointD[] Lattice(int columns, int rows, Func<double, double, PointD> map) =>
        Enumerable.Range(0, columns * rows).Select(i => map(i % columns, i / columns)).ToArray();

    [TestMethod]
    public void Canonicalize_StartsTopLeftWithFixedShape()
    {
        // 旋转 180° 的 5×3 点阵：0 号点应回到左上角，列方向仍是 5 个点。
        var rotated = Lattice(5, 3, (c, r) => new PointD(100 - 10 * c, 80 - 10 * r));
        var canonical = CalibrationGrid.Canonicalize(rotated, 5, 3);
        Assert.AreEqual(new PointD(60, 60), canonical[0]);
        Assert.AreEqual(new PointD(70, 60), canonical[1]);
        Assert.AreEqual(new PointD(60, 70), canonical[5]);
    }

    [TestMethod]
    public void Canonicalize_SquareGridIsRightHanded()
    {
        var transposed = Lattice(4, 4, (c, r) => new PointD(10 + 10 * r, 10 + 10 * c));
        var canonical = CalibrationGrid.Canonicalize(transposed, 4, 4);
        Assert.AreEqual(new PointD(20, 10), canonical[1]);
        Assert.AreEqual(new PointD(10, 20), canonical[4]);
    }

    [TestMethod]
    public void Order_RecoversShuffledPerspectiveLatticeWithClutter()
    {
        var random = new Random(3);
        // 透视与轻微畸变下的 9×6 点阵，打乱顺序，加噪声、重复点和远处杂点。
        Func<double, double, PointD> map = (c, r) =>
        {
            double w = 1 + .02 * c - .015 * r, x = (40 + 22 * c + 3 * r) / w, y = (30 + 2 * c + 21 * r) / w;
            double dx = x - 150, dy = y - 100, k = 1 - 2e-6 * (dx * dx + dy * dy);
            return new PointD(150 + dx * k, 100 + dy * k);
        };
        var truth = Lattice(9, 6, map);
        var candidates = truth.Select(p => new PointD(p.X + (random.NextDouble() - .5) * .1, p.Y + (random.NextDouble() - .5) * .1)).ToList();
        candidates.Add(new PointD(truth[10].X + .4, truth[10].Y - .3));
        candidates.Add(new PointD(400, 300)); candidates.Add(new PointD(5, 280)); candidates.Add(new PointD(310, 8));
        var shuffled = candidates.OrderBy(_ => random.Next()).ToList();
        var ordered = CalibrationGrid.Order(shuffled, 9, 6);
        Assert.IsNotNull(ordered);
        var expected = CalibrationGrid.Canonicalize(truth, 9, 6);
        for (int i = 0; i < expected.Length; i++)
            Assert.IsTrue(Math.Abs(expected[i].X - ordered![i].X) < .5 && Math.Abs(expected[i].Y - ordered[i].Y) < .5, $"点 {i}");
    }

    [TestMethod]
    public void Order_TransposedShapeAndIncompleteGrid()
    {
        var tall = Lattice(4, 7, (c, r) => new PointD(20 + 15 * c, 20 + 15 * r));
        var ordered = CalibrationGrid.Order(tall, 7, 4);
        Assert.IsNotNull(ordered, "行列互换的点阵应能识别");
        Assert.IsNull(CalibrationGrid.Order(tall.Skip(1).ToArray(), 7, 4), "缺点时返回 null");
        Assert.IsNull(CalibrationGrid.Order(tall, 6, 4), "形状不符时返回 null");
    }

    [TestMethod]
    public void CameraText_RoundTrips()
    {
        var camera = new CameraIntrinsics(640, 480, 820.25, 815.5, 322.4, 236.8, -.18, .09, .001, -.002, .01);
        var parsed = CameraIntrinsicsText.Parse(CameraIntrinsicsText.Format(camera));
        Assert.AreEqual(camera.Key, parsed.Key);
        Assert.ThrowsExactly<FormatException>(() => CameraIntrinsicsText.Parse("1 2 3"));
    }

    [TestMethod]
    public void Spec_ObjectPointsAreRowMajor()
    {
        var spec = new CalibrationTargetSpec(ECalibrationTarget.Chessboard, 9, 6, 2.5);
        Assert.AreEqual(new PointD(2.5, 0), spec.ObjectPoint(1));
        Assert.AreEqual(new PointD(0, 2.5), spec.ObjectPoint(9));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new CalibrationTargetSpec(ECalibrationTarget.Chessboard, 2, 6, 1));
    }
}
