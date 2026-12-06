using System;
using System.Collections.Generic;
using System.Linq;
using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Conformance;

/// <summary>合成标定场景：理想针孔相机看平面标定板，供检测与标定一致性测试使用。</summary>
public static class CalibrationScenes
{
    /// <summary>绕 X、Y、Z 轴依次旋转（度）得到板到相机的位姿，板中心位于 (ox, oy, z)。</summary>
    public static CameraPose Pose(CalibrationTargetSpec spec, double ax, double ay, double az, double ox, double oy, double z)
    {
        double a = ax * Math.PI / 180, b = ay * Math.PI / 180, c = az * Math.PI / 180;
        var rx = new[] { 1, 0, 0, 0, Math.Cos(a), -Math.Sin(a), 0, Math.Sin(a), Math.Cos(a) };
        var ry = new[] { Math.Cos(b), 0, Math.Sin(b), 0, 1, 0, -Math.Sin(b), 0, Math.Cos(b) };
        var rz = new[] { Math.Cos(c), -Math.Sin(c), 0, Math.Sin(c), Math.Cos(c), 0, 0, 0, 1 };
        var r = Mul(rz, Mul(ry, rx));
        double mx = (spec.Columns - 1) * spec.Pitch / 2, my = (spec.Rows - 1) * spec.Pitch / 2;
        // 板中心 (mx, my, 0) 映射到 (ox, oy, z)。
        return new CameraPose(r, ox - (r[0] * mx + r[1] * my), oy - (r[3] * mx + r[4] * my), z - (r[6] * mx + r[7] * my));
    }

    private static double[] Mul(double[] a, double[] b)
    {
        var m = new double[9];
        for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) for (int k = 0; k < 3; k++) m[i * 3 + j] += a[i * 3 + k] * b[k * 3 + j];
        return m;
    }

    /// <summary>真值图像点（行优先，未定向）。</summary>
    public static PointD[] Project(CameraIntrinsics camera, CameraPose pose, CalibrationTargetSpec spec) =>
        Enumerable.Range(0, spec.Count).Select(i => { var o = spec.ObjectPoint(i); return camera.Project(pose.Normalized(o.X, o.Y)); }).ToArray();

    /// <summary>渲染标定板（理想相机，4×4 超采样）：板面灰度 210，黑格/圆点 35，板外 120。</summary>
    public static IImageSource Render(CameraIntrinsics camera, CameraPose pose, CalibrationTargetSpec spec)
    {
        var r = pose.Rotation;
        double p = spec.Pitch;
        return ConformanceImages.Gray(camera.Width, camera.Height, (px, py) =>
        {
            double sum = 0;
            for (int sy = 0; sy < 4; sy++)
                for (int sx = 0; sx < 4; sx++)
                {
                    double x = (px + (sx + .5) / 4 - camera.Cx) / camera.Fx, y = (py + (sy + .5) / 4 - camera.Cy) / camera.Fy;
                    double den = r[2] * x + r[5] * y + r[8];
                    double lambda = (r[2] * pose.Tx + r[5] * pose.Ty + r[8] * pose.Tz) / den;
                    double cx = lambda * x - pose.Tx, cy = lambda * y - pose.Ty, cz = lambda - pose.Tz;
                    double bx = r[0] * cx + r[3] * cy + r[6] * cz, by = r[1] * cx + r[4] * cy + r[7] * cz;
                    sum += Shade(spec, p, bx, by);
                }
            return (int)Math.Round(sum / 16);
        });
    }

    private static double Shade(CalibrationTargetSpec spec, double p, double bx, double by)
    {
        if (spec.Kind == ECalibrationTarget.Chessboard)
        {
            if (bx < -2 * p || by < -2 * p || bx > (spec.Columns + 1) * p || by > (spec.Rows + 1) * p) return 120;
            if (bx < -p || by < -p || bx > spec.Columns * p || by > spec.Rows * p) return 210;
            int i = (int)Math.Floor(bx / p), j = (int)Math.Floor(by / p);
            return ((i + j) & 1) == 0 ? 35 : 210;
        }
        if (bx < -p || by < -p || bx > spec.Columns * p || by > spec.Rows * p) return 120;
        double gx = Math.Round(bx / p), gy = Math.Round(by / p);
        if (gx < 0 || gy < 0 || gx >= spec.Columns || gy >= spec.Rows) return 210;
        double dx = bx - gx * p, dy = by - gy * p;
        return dx * dx + dy * dy <= .09 * p * p ? 35 : 210;
    }
}

/// <summary>
/// 标定板检测一致性：亚像素点与真值相差不超过 0.2 像素，编号按契约定向规则；看不到板时返回 null。
/// 圆点阵用正对的位姿（透视下圆的质心不是圆心的投影，这是圆点板固有的偏差，不属于引擎差异）。
/// </summary>
public abstract class CalibrationTargetConformance
{
    /// <summary>创建被测引擎。</summary>
    protected abstract ICalibrationTargetDetector Create();

    private static readonly CameraIntrinsics Camera = new CameraIntrinsics(320, 240, 500, 500, 160, 120);

    [TestMethod]
    public void Chessboard_SubPixelAndCanonicalOrder()
    {
        var engine = Create();
        var spec = new CalibrationTargetSpec(ECalibrationTarget.Chessboard, 8, 5, 10);
        foreach (var pose in new[] { CalibrationScenes.Pose(spec, 12, -15, 8, 3, -2, 260), CalibrationScenes.Pose(spec, -8, 10, 172, -4, 5, 250) })
        {
            using var image = CalibrationScenes.Render(Camera, pose, spec);
            var expected = CalibrationGrid.Canonicalize(CalibrationScenes.Project(Camera, pose, spec), spec.Columns, spec.Rows);
            var found = engine.Detect(image, spec);
            Assert.IsNotNull(found, "未检测到棋盘格");
            AssertPoints(expected, found!.ImagePoints, .2);
        }
    }

    [TestMethod]
    public void LargeImage_Chessboard()
    {
        // 约 1.9MP：覆盖引擎的大图加速路径（例如先在缩小图上找再回原图精化），精度要求不变。
        var engine = Create();
        var camera = new CameraIntrinsics(1600, 1200, 2500, 2500, 800, 600);
        var spec = new CalibrationTargetSpec(ECalibrationTarget.Chessboard, 11, 8, 10);
        var pose = CalibrationScenes.Pose(spec, 15, 10, -20, 10, -5, 600);
        using var image = CalibrationScenes.Render(camera, pose, spec);
        var found = engine.Detect(image, spec);
        Assert.IsNotNull(found, "未检测到棋盘格");
        AssertPoints(CalibrationGrid.Canonicalize(CalibrationScenes.Project(camera, pose, spec), spec.Columns, spec.Rows), found!.ImagePoints, .2);
    }

    [TestMethod]
    public void CircleGrid_SubPixelAndCanonicalOrder()
    {
        var engine = Create();
        var spec = new CalibrationTargetSpec(ECalibrationTarget.CircleGrid, 7, 5, 12);
        var pose = CalibrationScenes.Pose(spec, 0, 0, 23, 2, 1, 240);
        using var image = CalibrationScenes.Render(Camera, pose, spec);
        var expected = CalibrationGrid.Canonicalize(CalibrationScenes.Project(Camera, pose, spec), spec.Columns, spec.Rows);
        var found = engine.Detect(image, spec);
        Assert.IsNotNull(found, "未检测到圆点阵");
        AssertPoints(expected, found!.ImagePoints, .2);
    }

    [TestMethod]
    public void BlankImage_ReturnsNull()
    {
        var engine = Create();
        using var image = ConformanceImages.Gray(320, 240, (x, y) => 128);
        Assert.IsNull(engine.Detect(image, new CalibrationTargetSpec(ECalibrationTarget.Chessboard, 8, 5, 10)));
        Assert.IsNull(engine.Detect(image, new CalibrationTargetSpec(ECalibrationTarget.CircleGrid, 7, 5, 10)));
    }

    private static void AssertPoints(IReadOnlyList<PointD> expected, IReadOnlyList<PointD> actual, double tolerance)
    {
        Assert.AreEqual(expected.Count, actual.Count);
        for (int i = 0; i < expected.Count; i++)
        {
            double d = Math.Sqrt(Math.Pow(expected[i].X - actual[i].X, 2) + Math.Pow(expected[i].Y - actual[i].Y, 2));
            Assert.IsTrue(d <= tolerance, $"点 {i}: 期望 ({expected[i].X:F2},{expected[i].Y:F2}) 实际 ({actual[i].X:F2},{actual[i].Y:F2})");
        }
    }
}

/// <summary>
/// 相机标定一致性：由已知相机（含径向畸变）合成的精确观测，恢复的焦距误差 &lt; 0.5%、主点 &lt; 1 像素、k1 &lt; 0.02，重投影均方根 &lt; 0.05 像素。
/// 容差覆盖不同引擎的畸变模型换算（如 HALCON 多项式反向模型拟合到契约模型）。
/// </summary>
public abstract class CameraCalibrationConformance
{
    /// <summary>创建被测引擎。</summary>
    protected abstract ICameraCalibrator Create();

    private static readonly CameraIntrinsics Truth = new CameraIntrinsics(640, 480, 820, 815, 322.4, 236.8, k1: -.18, k2: .09);
    private static readonly CalibrationTargetSpec Spec = new CalibrationTargetSpec(ECalibrationTarget.Chessboard, 9, 6, 15);

    private static readonly CameraPose[] Poses =
        {
            CalibrationScenes.Pose(Spec, 20, 0, 3, 0, 0, 420), CalibrationScenes.Pose(Spec, -18, 12, -5, 30, 20, 450),
            CalibrationScenes.Pose(Spec, 5, -25, 10, -40, -10, 400), CalibrationScenes.Pose(Spec, -10, -10, 90, 50, -40, 480),
            CalibrationScenes.Pose(Spec, 25, 15, -12, -60, 50, 430), CalibrationScenes.Pose(Spec, 0, 22, 30, 70, 60, 460),
            CalibrationScenes.Pose(Spec, -22, -18, 0, -70, -60, 440)
        };

    private static List<CalibrationTargetObservation> Views(CameraIntrinsics camera) =>
        Poses.Select(p => new CalibrationTargetObservation(Spec, CalibrationScenes.Project(camera, p, Spec))).ToList();

    [TestMethod]
    public void RecoversKnownCamera()
    {
        var engine = Create();
        var result = engine.Calibrate(Views(Truth), Truth.Width, Truth.Height, ECameraDistortion.Radial);
        var c = result.Camera;
        Assert.AreEqual(Truth.Fx, c.Fx, Truth.Fx * .005, "fx");
        Assert.AreEqual(Truth.Fy, c.Fy, Truth.Fy * .005, "fy");
        Assert.AreEqual(Truth.Cx, c.Cx, 1, "cx");
        Assert.AreEqual(Truth.Cy, c.Cy, 1, "cy");
        Assert.AreEqual(Truth.K1, c.K1, .02, "k1");
        Assert.AreEqual(0, c.P1); Assert.AreEqual(0, c.P2); Assert.AreEqual(0, c.K3);
        Assert.IsTrue(result.RmsError < .05, $"RMS {result.RmsError}");
        Assert.AreEqual(7, result.Poses.Count);
        for (int v = 0; v < Poses.Length; v++)
        {
            Assert.AreEqual(Poses[v].Tz, result.Poses[v].Tz, Poses[v].Tz * .01, $"视图 {v} 的距离");
            Assert.AreEqual(Poses[v].Tx, result.Poses[v].Tx, 2, $"视图 {v} 的 X");
        }
    }

    [TestMethod]
    public void IdealModel_HasNoDistortion()
    {
        var engine = Create();
        var ideal = Truth.WithoutDistortion();
        var result = engine.Calibrate(Views(ideal), ideal.Width, ideal.Height, ECameraDistortion.None);
        Assert.IsTrue(result.Camera.IsIdeal);
        Assert.AreEqual(ideal.Fx, result.Camera.Fx, ideal.Fx * .005);
        Assert.IsTrue(result.RmsError < .05, $"RMS {result.RmsError}");
    }

    [TestMethod]
    public void RejectsTooFewViews()
    {
        var engine = Create();
        var views = Views(Truth).Take(2).ToList();
        Assert.ThrowsExactly<InvalidOperationException>(() => engine.Calibrate(views, 640, 480));
    }
}
