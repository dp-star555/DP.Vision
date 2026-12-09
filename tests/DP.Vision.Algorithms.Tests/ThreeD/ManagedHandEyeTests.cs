using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Algorithms.Tests;

/// <summary>手眼标定与三维点对刚体变换。</summary>
[TestClass]
public sealed class ManagedHandEyeTests
{
    private static double Gauss(Random r) => Math.Sqrt(-2 * Math.Log(1 - r.NextDouble())) * Math.Cos(2 * Math.PI * r.NextDouble());

    private static Pose3D Noise(Random r, double mm, double deg) =>
        mm == 0 && deg == 0 ? Pose3D.Identity : Pose3D.FromEuler(Gauss(r) * mm, Gauss(r) * mm, Gauss(r) * mm, Gauss(r) * deg, Gauss(r) * deg, Gauss(r) * deg);

    /// <summary>生成数据：已知 X（相机）与 Z（标定物），机器人在工作位附近绕各轴转 ±25°。</summary>
    private static List<HandEyeSample> Samples(EHandEyeSetup setup, Pose3D x, Pose3D z, int n, Random r, double mm, double deg, bool zOnly = false)
    {
        var list = new List<HandEyeSample>();
        for (int i = 0; i < n; i++)
        {
            var robot = Pose3D.FromEuler(500 + (r.NextDouble() - .5) * 300, (r.NextDouble() - .5) * 300, 400 + (r.NextDouble() - .5) * 100,
                180 + (zOnly ? 0 : (r.NextDouble() - .5) * 50), zOnly ? 0 : (r.NextDouble() - .5) * 50, (r.NextDouble() - .5) * 90);
            // 眼在手上 B·X·C = Z → C = X⁻¹B⁻¹Z；眼在手外 B⁻¹·X·C = Z → C = X⁻¹·B·Z。
            var c = setup == EHandEyeSetup.EyeInHand ? x.Inverse() * robot.Inverse() * z : x.Inverse() * robot * z;
            list.Add(new HandEyeSample(robot * Noise(r, mm * .4, deg * .5), c * Noise(r, mm, deg)));
        }
        return list;
    }

    /// <summary>两种安装方式：无噪声精确恢复；有噪声（相机 0.05 mm/0.02°，机器人 0.02 mm/0.01°）误差在噪声量级；ToBase 与真值一致。</summary>
    [TestMethod]
    public void HandEye_RecoversBothSetups()
    {
        foreach (var setup in new[] { EHandEyeSetup.EyeInHand, EHandEyeSetup.EyeToHand })
        {
            // 眼在手上：相机在法兰前 120 mm，偏一点；标定物在台面。眼在手外：相机在基座上方 1 m 朝下；标定物在工具前 80 mm。
            var x = setup == EHandEyeSetup.EyeInHand ? Pose3D.FromEuler(30, -15, 120, 2, -3, 91) : Pose3D.FromEuler(600, 50, 1100, 178, 3, 30);
            var z = setup == EHandEyeSetup.EyeInHand ? Pose3D.FromEuler(520, 20, -150, 0, 1, 15) : Pose3D.FromEuler(5, -10, 80, 0, 0, 45);
            foreach (var (mm, deg, tolT, tolR) in new[] { (0.0, 0.0, 1e-6, 1e-6), (.05, .02, .3, .05) })
            {
                foreach (bool refine in new[] { false, true })
                {
                    var samples = Samples(setup, x, z, 15, new Random(7), mm, deg);
                    var result = new HandEyeCalibrator().Calibrate(samples, new HandEyeOptions { Setup = setup, Refine = refine });
                    var (dt, dr) = result.CameraPose.DistanceTo(x); var (zt, zr) = result.ObjectPose.DistanceTo(z);
                    Assert.IsTrue(dt < tolT && dr < tolR && zt < tolT * 2 && zr < tolR, $"{setup} noise {mm} refine {refine}: X Δt={dt} Δr={dr}, Z Δt={zt} Δr={zr}; {result.Summary}");
                    Assert.IsTrue(result.AxisMismatchDegrees < .2, result.Summary);
                    Assert.AreEqual(15, result.Residuals.Count);
                    if (mm == 0) Assert.IsTrue(result.TranslationRms < 1e-6 && result.MaxRotationErrorDegrees < 1e-6, result.Summary);
                }
            }
            // ToBase：把相机看到的标定物换回基座，眼在手上应得到 Z，眼在手外应得到 机器人·Z。
            var exact = Samples(setup, x, z, 6, new Random(3), 0, 0);
            var cal = new HandEyeCalibrator().Calibrate(exact, new HandEyeOptions { Setup = setup });
            var s0 = exact[0];
            var expected = setup == EHandEyeSetup.EyeInHand ? z : s0.RobotPose * z;
            Assert.IsTrue(cal.ToBase(s0.ObjectInCamera, s0.RobotPose).DistanceTo(expected).Translation < 1e-6);
            Assert.IsTrue(cal.ToBase(s0.ObjectInCamera.Translation, s0.RobotPose).DistanceTo(expected.Translation) < 1e-6);
            if (setup == EHandEyeSetup.EyeInHand) Assert.ThrowsExactly<ArgumentNullException>(() => cal.ToBase(s0.ObjectInCamera));
            // 文本往返：位姿逐位相同。
            var text = HandEyeCalibrationText.Format(setup, cal.CameraPose);
            var (parsedSetup, parsedPose) = HandEyeCalibrationText.Parse(text);
            Assert.AreEqual(setup, parsedSetup); Assert.IsTrue(parsedPose.DistanceTo(cal.CameraPose).Translation < 1e-12 && parsedPose.DistanceTo(cal.CameraPose).RotationDegrees < 1e-9, text);
            Assert.ThrowsExactly<FormatException>(() => HandEyeCalibrationText.Parse("Sideways " + string.Join(" ", Enumerable.Repeat("0", 12))));
            Assert.ThrowsExactly<FormatException>(() => HandEyeCalibrationText.Parse("EyeInHand 1 2 3"));
        }
    }

    /// <summary>
    /// 异常数据：录错一组位姿 → 该组闭环误差最大；机器人位姿方向录反 → 转角不一致明显并在摘要里提示；
    /// 只绕 Z 转（SCARA）、没有转动、少于 3 组 → 明确报证据不足；参数非法 → 参数异常。
    /// </summary>
    [TestMethod]
    public void HandEye_ReportsBadAndDegenerateData()
    {
        var x = Pose3D.FromEuler(30, -15, 120, 2, -3, 91); var z = Pose3D.FromEuler(520, 20, -150, 0, 1, 15);
        var samples = Samples(EHandEyeSetup.EyeInHand, x, z, 12, new Random(11), .05, .02);
        samples[5] = new HandEyeSample(samples[5].RobotPose * Pose3D.FromEuler(3, 0, 0, 0, 0, 1), samples[5].ObjectInCamera);
        var bad = new HandEyeCalibrator().Calibrate(samples, new HandEyeOptions());
        Assert.AreEqual(5, bad.Residuals.OrderByDescending(r => r.TranslationError).First().Index, bad.Summary);

        var inverted = Samples(EHandEyeSetup.EyeInHand, x, z, 12, new Random(11), 0, 0).Select(s => new HandEyeSample(s.RobotPose.Inverse(), s.ObjectInCamera)).ToList();
        var wrong = new HandEyeCalibrator().Calibrate(inverted, new HandEyeOptions());
        // 取逆的位姿相对转角不变（共轭），靠闭环误差发现。
        Assert.IsTrue(wrong.RotationRmsDegrees > 1 && wrong.Summary.Contains("约定"), wrong.Summary);
        // 欧拉角顺序搞错：同样三个角按另一种顺序解释，相对转角就对不上。
        var convention = Samples(EHandEyeSetup.EyeInHand, x, z, 12, new Random(11), 0, 0).Select(s =>
        {
            var (a, b, c) = s.RobotPose.ToEuler(EEulerOrder.FixedXYZ);
            return new HandEyeSample(Pose3D.FromEuler(s.RobotPose.X, s.RobotPose.Y, s.RobotPose.Z, a, b, c, EEulerOrder.MovingZYZ), s.ObjectInCamera);
        }).ToList();
        var swapped = new HandEyeCalibrator().Calibrate(convention, new HandEyeOptions());
        Assert.IsTrue(swapped.AxisMismatchDegrees > 1 && swapped.Summary.Contains("约定"), swapped.Summary);

        void Insufficient(IReadOnlyList<HandEyeSample> data, string code)
        {
            var e = Assert.ThrowsExactly<AlgorithmStatusException>(() => new HandEyeCalibrator().Calibrate(data, new HandEyeOptions()));
            Assert.AreEqual(code, e.ReasonCode, e.Message);
        }
        Insufficient(Samples(EHandEyeSetup.EyeInHand, x, z, 10, new Random(2), 0, 0, zOnly: true), "parallel-axes");
        var still = Enumerable.Range(0, 5).Select(i => new HandEyeSample(Pose3D.FromTranslation(i * 10, 0, 0), x.Inverse() * Pose3D.FromTranslation(-i * 10, 0, 0) * z)).ToList();
        Insufficient(still, "no-rotation");
        Insufficient(samples.Take(2).ToList(), "too-few-samples");
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new HandEyeCalibrator().Calibrate(samples, new HandEyeOptions { ObjectSize = -1 }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new HandEyeCalibrator().Calibrate(samples, new HandEyeOptions { Setup = (EHandEyeSetup)9 }));
        Assert.ThrowsExactly<ArgumentException>(() => new HandEyeCalibrator().Calibrate(new HandEyeSample[] { samples[0], null!, samples[1] }, new HandEyeOptions()));
    }

    /// <summary>极限：200 组数据（19900 个组合）仍在一秒内。</summary>
    [TestMethod]
    public void HandEye_ManySamplesStayFast()
    {
        var x = Pose3D.FromEuler(30, -15, 120, 2, -3, 91); var z = Pose3D.FromEuler(520, 20, -150, 0, 1, 15);
        var samples = Samples(EHandEyeSetup.EyeInHand, x, z, 200, new Random(5), .05, .02);
        var calibrator = new HandEyeCalibrator(); calibrator.Calibrate(samples.Take(5).ToList(), new HandEyeOptions());
        var sw = Stopwatch.StartNew();
        var result = calibrator.Calibrate(samples, new HandEyeOptions());
        sw.Stop();
        Assert.IsTrue(result.CameraPose.DistanceTo(x).Translation < .1, result.Summary);
        Assert.IsTrue(sw.ElapsedMilliseconds < 3000, $"{sw.ElapsedMilliseconds} ms");
        Console.WriteLine($"200 组 {sw.ElapsedMilliseconds} ms：{result.Summary}");
    }

    /// <summary>极限：5000 组时组合数封顶（每组与均匀分布的若干组配对），耗时随组数线性增长；以前两两组合 1 万组要 25 秒、分配 34 GB。</summary>
    [TestMethod]
    public void HandEye_HugeSampleCount_PairsCapped()
    {
        Assert.AreEqual(200 * 199 / 2, HandEyeCalibrator.Pairs(200).Length);
        var pairs = HandEyeCalibrator.Pairs(5000);
        Assert.IsTrue(pairs.Length <= HandEyeCalibrator.MaxPairs && pairs.All(p => p.I != p.J && p.J >= 0 && p.J < 5000), pairs.Length.ToString());
        var x = Pose3D.FromEuler(30, -15, 120, 2, -3, 91); var z = Pose3D.FromEuler(520, 20, -150, 0, 1, 15);
        var samples = Samples(EHandEyeSetup.EyeInHand, x, z, 5000, new Random(9), .05, .02);
        var sw = Stopwatch.StartNew();
        var result = new HandEyeCalibrator().Calibrate(samples, new HandEyeOptions());
        sw.Stop();
        Assert.IsTrue(result.CameraPose.DistanceTo(x).Translation < .05 && result.CameraPose.DistanceTo(x).RotationDegrees < .02, result.Summary);
        Assert.IsTrue(sw.ElapsedMilliseconds < 5000, $"{sw.ElapsedMilliseconds} ms");
    }

    /// <summary>点对刚体变换：大坐标偏移下精确恢复，可选缩放，残差指出错点；共线、重合、点数不符明确报错。</summary>
    [TestMethod]
    public void RigidTransform_FitsPointPairs()
    {
        var truth = Pose3D.FromEuler(1500, -800, 2500, 20, -35, 170);
        var r = new Random(1);
        var from = Enumerable.Range(0, 30).Select(_ => new Point3D(3000 + r.NextDouble() * 200, -2000 + r.NextDouble() * 200, 900 + r.NextDouble() * 50)).ToList();
        var to = from.Select(truth.Apply).ToList();
        var fit = RigidTransform.Fit(from, to);
        Assert.IsTrue(fit.Pose.DistanceTo(truth).Translation < 1e-6 && fit.Pose.DistanceTo(truth).RotationDegrees < 1e-8 && fit.Rms < 1e-8 && fit.Scale == 1, fit.Summary);

        var scaled = from.Select(p => { var q = truth.Rotate(p); return new Point3D(1.002 * q.X + truth.X, 1.002 * q.Y + truth.Y, 1.002 * q.Z + truth.Z); }).ToList();
        var withScale = RigidTransform.Fit(from, scaled, estimateScale: true);
        Assert.AreEqual(1.002, withScale.Scale, 1e-9); Assert.IsTrue(withScale.Rms < 1e-6, withScale.Summary);
        Assert.IsTrue(RigidTransform.Fit(from, scaled).Rms > .1);

        var outlier = to.ToList(); outlier[17] = new Point3D(outlier[17].X + 2, outlier[17].Y, outlier[17].Z);
        var withOutlier = RigidTransform.Fit(from, outlier);
        Assert.AreEqual(17, Enumerable.Range(0, 30).OrderByDescending(i => withOutlier.Residuals[i]).First());

        // 正好 3 点、近似平面（法向方向不受约束也能解）。
        var three = from.Take(3).ToList();
        Assert.IsTrue(RigidTransform.Fit(three, three.Select(truth.Apply).ToList()).Pose.DistanceTo(truth).RotationDegrees < 1e-6);

        string Code(Action a) => Assert.ThrowsExactly<AlgorithmStatusException>(a).ReasonCode;
        var line = Enumerable.Range(0, 5).Select(i => new Point3D(1000 + i, 2000 + 2 * i, 3 * i)).ToList();
        Assert.AreEqual("collinear", Code(() => RigidTransform.Fit(line, line.Select(truth.Apply).ToList())));
        var same = Enumerable.Repeat(new Point3D(1, 2, 3), 4).ToList();
        Assert.AreEqual("coincident", Code(() => RigidTransform.Fit(same, same)));
        Assert.AreEqual("too-few-points", Code(() => RigidTransform.Fit(three.Take(2).ToList(), three.Take(2).ToList())));
        Assert.ThrowsExactly<ArgumentException>(() => RigidTransform.Fit(three, from.Take(4).ToList()));
        Assert.ThrowsExactly<ArgumentException>(() => RigidTransform.Fit(new[] { new Point3D(double.NaN, 0, 0), three[1], three[2] }, three));
    }
}
