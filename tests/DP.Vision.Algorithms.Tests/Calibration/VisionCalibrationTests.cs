using System;
using System.Linq;
using DP.Vision.OpenCv;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Algorithms.Tests;

/// <summary>相机到世界坐标的统一标定：模型、点级去畸变、旋转中心、相机身份，以及由标定建立坐标系。</summary>
[TestClass]
public sealed class VisionCalibrationTests
{
    // 真值：图像 Y 向下、机械 Y 向上（镜像），每像素 0.05 mm，带一点旋转。
    private static Coordinate2D Truth(Coordinate2D p)
    {
        double a = .1, s = .05, c = Math.Cos(a), n = Math.Sin(a);
        return new Coordinate2D(100 + s * (c * p.X - n * p.Y), 50 - s * (n * p.X + c * p.Y));
    }

    private static CalibrationSample[] Grid(Func<Coordinate2D, Coordinate2D> imageOf)
    {
        var samples = new System.Collections.Generic.List<CalibrationSample>();
        for (int r = 0; r < 3; r++) for (int c = 0; c < 3; c++)
        {
            var pixel = new Coordinate2D(100 + c * 200, 80 + r * 150);
            samples.Add(new CalibrationSample(imageOf(pixel), Truth(pixel)));
        }
        return samples.ToArray();
    }

    [TestMethod]
    [DataRow(ECalibrationModel.Similarity)]
    [DataRow(ECalibrationModel.Affine)]
    [DataRow(ECalibrationModel.Projective)]
    public void Solve_RecoversMirroredWorldWithEveryModel(ECalibrationModel model)
    {
        foreach (IPointCalibrator engine in new IPointCalibrator[] { new PointCalibrator(), new OpenCvPointCalibrator() })
        {
            var calibration = VisionCalibration.Solve(engine, Grid(p => p), model, "机械坐标", "mm", "cam1", 640, 480);
            // 引擎精度不同（OpenCV 内部有单精度环节），在目标单位 1e-4 mm 内一致即可。
            Assert.IsTrue(calibration.RmsError < 1e-4, $"{engine.GetType().Name} {model}: {calibration.RmsError}");
            var p = calibration.Transform(new Coordinate2D(321.5, 222.25));
            var t = Truth(new Coordinate2D(321.5, 222.25));
            Assert.AreEqual(t.X, p.X, 1e-4); Assert.AreEqual(t.Y, p.Y, 1e-4);
            var back = calibration.ToImage(t);
            Assert.AreEqual(321.5, back.X, 2e-3); Assert.AreEqual(222.25, back.Y, 2e-3);
            Assert.AreEqual(model != ECalibrationModel.Projective, calibration.IsAffine);
        }
    }

    [TestMethod]
    public void Solve_UndistortsPointsWithoutResamplingImages()
    {
        var lens = new CameraIntrinsics(640, 480, 800, 800, 320, 240, k1: -.25, k2: .08);
        var ideal = lens.WithoutDistortion();
        // 观测到的是带畸变的像素：理想像素 → 归一化 → 加畸变投影。
        Coordinate2D Distorted(Coordinate2D p)
        {
            var q = lens.Project(ideal.Normalize(new PointD(p.X, p.Y)));
            return new Coordinate2D(q.X, q.Y);
        }
        var calibration = VisionCalibration.Solve(new PointCalibrator(), Grid(Distorted), ECalibrationModel.Affine, "机械坐标", "mm", "", 640, 480, lens);
        Assert.IsTrue(calibration.RmsError < 1e-6, calibration.RmsError.ToString());
        Assert.IsFalse(calibration.IsAffine);
        var pixel = new Coordinate2D(600, 450); // 角落畸变最大
        var world = calibration.Transform(Distorted(pixel));
        var truth = Truth(pixel);
        Assert.AreEqual(truth.X, world.X, 1e-6); Assert.AreEqual(truth.Y, world.Y, 1e-6);
        var back = calibration.ToImage(truth);
        var observed = Distorted(pixel);
        Assert.AreEqual(observed.X, back.X, 1e-6); Assert.AreEqual(observed.Y, back.Y, 1e-6);

        // 不考虑畸变时角落误差明显。
        var naive = VisionCalibration.Solve(new PointCalibrator(), Grid(Distorted), ECalibrationModel.Affine, "机械坐标", "mm", "", 640, 480);
        Assert.IsTrue(naive.RmsError > 1e-3);
    }

    [TestMethod]
    public void Solve_FitsRotationCenterFromImageTrack()
    {
        var calibration = VisionCalibration.Solve(new PointCalibrator(), Grid(p => p), ECalibrationModel.Affine, "机械坐标", "mm", "", 640, 480);
        // 世界中心 (110, 40)，半径 5 mm 的旋转轨迹，换回图像像素作为观测。
        var track = Enumerable.Range(0, 5).Select(i => i * .3)
            .Select(a => calibration.ToImage(new Coordinate2D(110 + 5 * Math.Cos(a), 40 + 5 * Math.Sin(a)))).ToArray();
        var withCenter = VisionCalibration.Solve(new PointCalibrator(), Grid(p => p), ECalibrationModel.Affine, "机械坐标", "mm", "", 640, 480, rotationSamples: track);
        Assert.AreEqual(110, withCenter.RotationCenter!.Value.X, 1e-6);
        Assert.AreEqual(40, withCenter.RotationCenter!.Value.Y, 1e-6);
        Assert.ThrowsExactly<InvalidOperationException>(() => VisionCalibration.Solve(new PointCalibrator(), Grid(p => p), ECalibrationModel.Affine,
            "机械坐标", "mm", "", 640, 480, rotationSamples: track.Take(2).ToArray()));
    }

    [TestMethod]
    public void ValidateFrame_ChecksCameraAndSize()
    {
        var calibration = VisionCalibration.Solve(new PointCalibrator(), Grid(p => p), ECalibrationModel.Similarity, "机械坐标", "mm", "cam1", 64, 48);
        using var image = VisionImage.CopyFrom(new ImageInfo(64, 48, EPixelLayout.Gray8), new byte[64 * 48]);
        using (var same = new ImageFrame("a", image, "cam1")) calibration.ValidateFrame(same);
        using (var unknown = new ImageFrame("b", image)) calibration.ValidateFrame(unknown);
        using (var other = new ImageFrame("c", image, "cam2"))
            Assert.ThrowsExactly<InvalidOperationException>(() => calibration.ValidateFrame(other));
        using var small = VisionImage.CopyFrom(new ImageInfo(32, 48, EPixelLayout.Gray8), new byte[32 * 48]);
        using (var resized = new ImageFrame("d", small, "cam1"))
            Assert.ThrowsExactly<InvalidOperationException>(() => calibration.ValidateFrame(resized));
        using var retained = new ImageFrame("e", image, "cam1").Retain();
        Assert.AreEqual("cam1", retained.SourceId);
    }

    [TestMethod]
    public void CoordinateSystemFromCalibration_GivesMillimetres()
    {
        var calibration = VisionCalibration.Solve(new PointCalibrator(), Grid(p => p), ECalibrationModel.Affine, "机械坐标", "mm", "cam1", 640, 480);
        using var image = VisionImage.CopyFrom(new ImageInfo(640, 480, EPixelLayout.Gray8), new byte[640 * 480]);
        using var frame = new ImageFrame("f", image, "cam1");
        var definition = new VisionCoordinateDefinition("world", "机械坐标", unit: EVisionCoordinateUnit.Millimeter);
        var system = VisionCoordinateBuilder.FromCalibration(definition, frame, calibration);
        var point = new VisionPoint(frame.FrameId, new PointD(321.5, 222.25), system);
        var truth = Truth(new Coordinate2D(321.5, 222.25));
        Assert.AreEqual(truth.X, point.LocalPosition!.Value.X, 1e-6);
        Assert.AreEqual(truth.Y, point.LocalPosition!.Value.Y, 1e-6);

        Assert.ThrowsExactly<InvalidOperationException>(() => VisionCoordinateBuilder.FromCalibration(
            new VisionCoordinateDefinition("world", "机械坐标"), frame, calibration));
        var projective = VisionCalibration.Solve(new PointCalibrator(), Grid(p => p), ECalibrationModel.Projective, "机械坐标", "mm", "cam1", 640, 480);
        Assert.ThrowsExactly<NotSupportedException>(() => VisionCoordinateBuilder.FromCalibration(definition, frame, projective));
    }

    [TestMethod]
    public void MapPose_FollowsMirroredWorldAngle()
    {
        var calibration = VisionCalibration.Solve(new PointCalibrator(), Grid(p => p), ECalibrationModel.Similarity, "机械坐标", "mm", "", 640, 480);
        // 图像中沿 +X 的方向：世界里转了 −0.1 rad（Y 镜像），即 −5.73°。
        var pose = calibration.MapPose(new Coordinate2D(300, 200), 0);
        Assert.AreEqual(-.1 * 180 / Math.PI, pose.AngleDegrees, 1e-6);
    }
}
