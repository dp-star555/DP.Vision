using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Tests;

/// <summary>三维位姿：欧拉角/四元数/旋转向量互转、复合与求逆、矩阵检查。</summary>
[TestClass]
public sealed class Pose3DTests
{
    private static void Near(Pose3D a, Pose3D b, double tol = 1e-9)
    {
        var (t, r) = a.DistanceTo(b);
        Assert.IsTrue(t < tol && r < tol * 1e3, $"{a} vs {b}: Δt={t} Δr={r}");
    }

    /// <summary>三种欧拉顺序往返（含万向锁位置），四元数、旋转向量、轴角往返。</summary>
    [TestMethod]
    public void Conversions_RoundTrip()
    {
        var random = new Random(1);
        foreach (EEulerOrder order in Enum.GetValues(typeof(EEulerOrder)))
        {
            for (int i = 0; i < 200; i++)
            {
                double a = random.NextDouble() * 360 - 180, b = random.NextDouble() * 170 - 85, c = random.NextDouble() * 360 - 180;
                if (order == EEulerOrder.MovingZYZ) b = random.NextDouble() * 170 + 5;
                if (i == 0) b = order == EEulerOrder.MovingZYZ ? 0 : 90;
                if (i == 1) b = order == EEulerOrder.MovingZYZ ? 180 : -90;
                var pose = Pose3D.FromEuler(1, -2, 3, a, b, c, order);
                var (a2, b2, c2) = pose.ToEuler(order);
                Near(pose, Pose3D.FromEuler(1, -2, 3, a2, b2, c2, order));
            }
        }
        for (int i = 0; i < 200; i++)
        {
            var pose = Pose3D.FromEuler(random.NextDouble(), random.NextDouble(), random.NextDouble(), random.NextDouble() * 360, random.NextDouble() * 180 - 90, random.NextDouble() * 360);
            var (w, x, y, z) = pose.ToQuaternion();
            Assert.IsTrue(w >= 0);
            Near(pose, Pose3D.FromQuaternion(pose.X, pose.Y, pose.Z, w, x, y, z));
            var (rx, ry, rz) = pose.ToRotationVector();
            Near(pose, Pose3D.FromRotationVector(pose.X, pose.Y, pose.Z, rx, ry, rz));
            Near(pose, Pose3D.FromMatrix(pose.ToMatrix()));
        }
        // 180° 旋转（四元数 w = 0 的分支）。
        var flip = Pose3D.FromAxisAngle(0, 0, 0, 1, 1, 0, 180);
        var q = flip.ToQuaternion();
        Near(flip, Pose3D.FromQuaternion(0, 0, 0, q.W, q.X, q.Y, q.Z));
        Assert.AreEqual(180, flip.RotationAngle, 1e-9);
    }

    /// <summary>已知约定：FixedXYZ 绕 Z 转 90° 把 X 轴转到 Y 轴；复合是先右后左；逆位姿复合为单位。</summary>
    [TestMethod]
    public void Compose_Inverse_KnownConvention()
    {
        var rz = Pose3D.FromEuler(0, 0, 0, 0, 0, 90);
        var p = rz.Apply(new Point3D(1, 0, 0));
        Assert.AreEqual(0, p.X, 1e-12); Assert.AreEqual(1, p.Y, 1e-12);
        var t = Pose3D.FromTranslation(10, 0, 0);
        var tr = t * rz; // 先转再移
        var q = tr.Apply(new Point3D(1, 0, 0));
        Assert.AreEqual(10, q.X, 1e-12); Assert.AreEqual(1, q.Y, 1e-12);
        // KUKA A/B/C（Rz·Ry·Rx）与 FixedXYZ 取 (C, B, A) 相同。
        var kuka = Pose3D.FromEuler(0, 0, 0, 30, 20, 10, EEulerOrder.FixedXYZ);
        var moving = Pose3D.FromEuler(0, 0, 0, 10, 20, 30, EEulerOrder.MovingXYZ);
        Assert.IsTrue(kuka.DistanceTo(moving).RotationDegrees > 1, "两种顺序确实不同");
        var random = new Random(2);
        for (int i = 0; i < 50; i++)
        {
            var a = Pose3D.FromEuler(random.NextDouble() * 100, random.NextDouble(), -random.NextDouble() * 50, random.NextDouble() * 360, random.NextDouble() * 180 - 90, random.NextDouble() * 360);
            Near(a * a.Inverse(), Pose3D.Identity, 1e-9);
            Near(a.Inverse() * a, Pose3D.Identity, 1e-9);
            var b = Pose3D.FromEuler(1, 2, 3, random.NextDouble() * 90, 0, 10);
            var x = new Point3D(random.NextDouble(), random.NextDouble(), random.NextDouble());
            var ab = (a * b).Apply(x); var seq = a.Apply(b.Apply(x));
            Assert.AreEqual(seq.X, ab.X, 1e-9); Assert.AreEqual(seq.Y, ab.Y, 1e-9); Assert.AreEqual(seq.Z, ab.Z, 1e-9);
        }
        var cloud = VisionPointCloud.FromPoints(new[] { new Point3D(1, 0, 0) });
        Assert.AreEqual(1, rz.Apply(cloud)[0].Y, 1e-6);
    }

    /// <summary>非正交、镜像、非有限值拒绝；轻微不正交可正交化。</summary>
    [TestMethod]
    public void Matrix_Validation()
    {
        Assert.ThrowsExactly<ArgumentException>(() => Pose3D.FromMatrix(new double[] { 1, 0, 0, 0, 1, 0, 0, 0, -1 }, 0, 0, 0));
        Assert.ThrowsExactly<ArgumentException>(() => Pose3D.FromMatrix(new double[] { 1, 0, 0, 0, 1, 0, 0, 0, -1 }, 0, 0, 0, orthonormalize: true));
        Assert.ThrowsExactly<ArgumentException>(() => Pose3D.FromMatrix(new double[] { 2, 0, 0, 0, 1, 0, 0, 0, 1 }, 0, 0, 0));
        Assert.ThrowsExactly<ArgumentException>(() => Pose3D.FromEuler(double.NaN, 0, 0, 0, 0, 0));
        Assert.ThrowsExactly<ArgumentException>(() => Pose3D.FromQuaternion(0, 0, 0, 0, 0, 0, 0));
        var noisy = Pose3D.FromEuler(0, 0, 0, 10, 20, 30).ToRotationMatrix();
        noisy[0] += 1e-4; noisy[4] -= 2e-4;
        var fixedPose = Pose3D.FromMatrix(noisy, 1, 2, 3, orthonormalize: true);
        Assert.IsTrue(fixedPose.DistanceTo(Pose3D.FromEuler(1, 2, 3, 10, 20, 30)).RotationDegrees < .05);
        Assert.ThrowsExactly<ArgumentException>(() => Pose3D.FromMatrix(new double[16] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 1, 1 }));
    }
}
