using System;
using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Algorithms.Tests;

/// <summary>XYθ / UVW 对位计算。</summary>
[TestClass]
public sealed class AlignmentTests
{
    private static readonly Coordinate2D Center = new Coordinate2D(120, -35);

    /// <summary>把位置按“绕中心转 da 再平移 d”的逆运动移回去，得到当前位置。</summary>
    private static Coordinate2D Undo(Coordinate2D p, double dx, double dy, double da)
    {
        double r = -da * Math.PI / 180, x = p.X - dx - Center.X, y = p.Y - dy - Center.Y;
        return new Coordinate2D(Center.X + x * Math.Cos(r) - y * Math.Sin(r), Center.Y + x * Math.Sin(r) + y * Math.Cos(r));
    }

    [TestMethod]
    public void PoseAlignment_RecoversStageMove()
    {
        var target = new AlignmentPose(new Coordinate2D(150, 20), 30);
        var current = new AlignmentPose(Undo(target.Position, 3.5, -2.25, 7), 23);
        var c = AlignmentSolver.Solve(current, target, Center);
        Assert.AreEqual(3.5, c.DeltaX, 1e-9); Assert.AreEqual(-2.25, c.DeltaY, 1e-9); Assert.AreEqual(7, c.DeltaAngleDegrees, 1e-9);
        Assert.AreEqual(0, c.SpanDifference);
    }

    [TestMethod]
    public void TwoPointAlignment_RecoversMoveAndReportsSpan()
    {
        Coordinate2D a = new Coordinate2D(100, 10), b = new Coordinate2D(180, 40);
        var c = AlignmentSolver.Solve(Undo(a, -1, 4, -12), Undo(b, -1, 4, -12), a, b, Center);
        Assert.AreEqual(-1, c.DeltaX, 1e-9); Assert.AreEqual(4, c.DeltaY, 1e-9); Assert.AreEqual(-12, c.DeltaAngleDegrees, 1e-9);
        Assert.AreEqual(0, c.SpanDifference, 1e-9);
        var longer = AlignmentSolver.Solve(a, new Coordinate2D(181, 40), a, b, Center);
        Assert.IsTrue(longer.SpanDifference > .9);
    }

    [TestMethod]
    public void AngleDifference_WrapsToShortestTurn()
    {
        var c = AlignmentSolver.Solve(new AlignmentPose(Center, -179), new AlignmentPose(Center, 179), Center);
        Assert.AreEqual(-2, c.DeltaAngleDegrees, 1e-9);
        Assert.AreEqual(0, c.DeltaX, 1e-9);
    }

    [TestMethod]
    public void MapPose_FollowsMirroredCalibration()
    {
        // 图像 Y 向下、机械 Y 向上：图像中顺时针 30° 在机械坐标中是 −30°；缩放不改变角度。
        var calibration = CalibrationSolver.SolveAffine(new[]
        {
            new CalibrationSample(new Coordinate2D(0, 0), new Coordinate2D(10, 50)),
            new CalibrationSample(new Coordinate2D(100, 0), new Coordinate2D(12, 50)),
            new CalibrationSample(new Coordinate2D(0, 100), new Coordinate2D(10, 48))
        });
        var pose = AlignmentSolver.MapPose(calibration.Transform, new Coordinate2D(50, 50), 30);
        Assert.AreEqual(-30, pose.AngleDegrees, 1e-9);
        Assert.AreEqual(11, pose.Position.X, 1e-9); Assert.AreEqual(49, pose.Position.Y, 1e-9);
    }

    [TestMethod]
    public void AxisMoves_ProjectEachPinMotion()
    {
        double l = 50;
        var axes = new[]
        {
            new AlignmentAxis(new Coordinate2D(Center.X, Center.Y - l), 0),
            new AlignmentAxis(new Coordinate2D(Center.X + l, Center.Y), 90),
            new AlignmentAxis(new Coordinate2D(Center.X - l, Center.Y), 90)
        };
        var shift = AlignmentSolver.AxisMoves(AlignmentSolver.Solve(new AlignmentPose(Center, 0), new AlignmentPose(new Coordinate2D(Center.X + 2, Center.Y + 3), 0), Center), Center, axes);
        CollectionAssert.AreEqual(new[] { 2.0, 3.0, 3.0 }, shift);
        var turn = AlignmentSolver.AxisMoves(AlignmentSolver.Solve(new AlignmentPose(Center, 0), new AlignmentPose(Center, 10), Center), Center, axes);
        double s = Math.Sin(10 * Math.PI / 180) * l;
        Assert.AreEqual(s, turn[0], 1e-9); Assert.AreEqual(s, turn[1], 1e-9); Assert.AreEqual(-s, turn[2], 1e-9);
    }

    [TestMethod]
    public void CoincidentPoints_AreRejected() =>
        Assert.ThrowsExactly<InvalidOperationException>(() => AlignmentSolver.FromPoints(Center, Center));
}
