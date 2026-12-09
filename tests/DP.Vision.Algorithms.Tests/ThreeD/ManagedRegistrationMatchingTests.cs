using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Algorithms.Tests;

/// <summary>ICP 精配准与 PPF 表面匹配。</summary>
[TestClass]
public sealed class ManagedRegistrationMatchingTests
{
    private static VisionPointCloud Surface(Func<double, double, double> z, double size, double step, Random? noise = null, double sigma = 0)
    {
        var pts = new List<Point3D>();
        for (double x = -size; x <= size; x += step) for (double y = -size; y <= size; y += step) pts.Add(new Point3D(x, y, z(x, y) + (noise == null ? 0 : (noise.NextDouble() - .5) * sigma)));
        return VisionPointCloud.FromPoints(pts);
    }

    /// <summary>起伏曲面：已知 5°/3mm 偏差，点到面、点到点都恢复；大坐标偏移下精度不变。</summary>
    [TestMethod]
    public void Icp_RecoversKnownPose()
    {
        foreach (double offset in new[] { 0.0, 5000 })
        {
            Func<double, double, double> f = (x, y) => offset + 3 * Math.Sin(x / 6) * Math.Cos(y / 5) + .02 * x;
            var target = Surface((x, y) => f(x, y), 30, .5);
            // 绕数据中心转（否则 5000 远处的点被 4° 旋转甩出几百毫米，初值根本不在收敛域内）。
            var truth = Pose3D.FromTranslation(0, 0, offset) * Pose3D.FromEuler(1.5, -2, 1, 3, -2, 4) * Pose3D.FromTranslation(0, 0, -offset);
            // 源 = 目标变到“错位”的位置：源经过 truth 才落到目标上。
            var source = truth.Inverse().Apply(Surface((x, y) => f(x, y), 25, .7));
            foreach (var metric in new[] { ERegistrationMetric.PointToPlane, ERegistrationMetric.PointToPoint })
            {
                var r = new PointCloudRegistrar().Register(source, target, new RegistrationOptions { Metric = metric, MaxCorrespondenceDistance = 5, MaxIterations = 200 });
                // 平移误差在数据中心处量（位姿原点远在 5000 外时旋转误差会被力臂放大）。
                var c = new Point3D(0, 0, offset);
                double dt = r.Pose.Apply(c).DistanceTo(truth.Apply(c)), dr = r.Pose.DistanceTo(truth).RotationDegrees;
                // 点到点在采样间隔不同的两片点云上有约半个间隔的偏差，点到面没有。
                double tolT = metric == ERegistrationMetric.PointToPlane ? .02 : .15, tolR = metric == ERegistrationMetric.PointToPlane ? .02 : .3;
                Assert.IsTrue(dt < tolT && dr < tolR, $"{metric} offset {offset}: Δt={dt} Δr={dr} {r.Summary}");
                Assert.IsTrue(r.Fitness > .95);
            }
        }
    }

    /// <summary>纯平面：平面内平移不可观测，保持初值不乱跑；初始偏差超过对应距离：报证据不足。</summary>
    [TestMethod]
    public void Icp_DegenerateAndFar()
    {
        var plane = Surface((x, y) => 0, 20, 1);
        var src = Pose3D.FromTranslation(.3, .2, 1).Apply(Surface((x, y) => 0, 10, 1));
        var r = new PointCloudRegistrar().Register(src, plane, new RegistrationOptions { MaxCorrespondenceDistance = 3 });
        Assert.AreEqual(-1, r.Pose.Z, 1e-6, "法向方向的平移被纠正");
        Assert.IsTrue(Math.Abs(r.Pose.X) < .5 && Math.Abs(r.Pose.Y) < .5, $"平面内不乱跑：{r.Pose}");
        Assert.ThrowsExactly<AlgorithmStatusException>(() => new PointCloudRegistrar().Register(Pose3D.FromTranslation(0, 0, 100).Apply(src), plane, new RegistrationOptions { MaxCorrespondenceDistance = 1 }));
    }

    /// <summary>模型：40×20×10 的块，顶上偏心立一根 r=5、高 15 的圆柱（无旋转对称）；按面积均匀采样，法向朝外。</summary>
    internal static (List<Point3D> P, List<Point3D> N) Part(Random random, int count)
    {
        var p = new List<Point3D>(); var n = new List<Point3D>();
        double boxArea = 2 * (40 * 20 + 40 * 10 + 20 * 10), cylArea = 2 * Math.PI * 5 * 15 + Math.PI * 25, total = boxArea + cylArea;
        for (int i = 0; i < count; i++)
        {
            double u = random.NextDouble() * total;
            if (u < boxArea)
            {
                double a = random.NextDouble(), b = random.NextDouble(); int face = random.Next(6);
                double x = -20 + 40 * a, y = -10 + 20 * b, z = 10 * a;
                switch (face)
                {
                    case 0: p.Add(new Point3D(x, y, 10)); n.Add(new Point3D(0, 0, 1)); break;
                    case 1: p.Add(new Point3D(x, y, 0)); n.Add(new Point3D(0, 0, -1)); break;
                    case 2: p.Add(new Point3D(x, -10, 10 * b)); n.Add(new Point3D(0, -1, 0)); break;
                    case 3: p.Add(new Point3D(x, 10, 10 * b)); n.Add(new Point3D(0, 1, 0)); break;
                    case 4: p.Add(new Point3D(-20, y, z)); n.Add(new Point3D(-1, 0, 0)); break;
                    default: p.Add(new Point3D(20, y, z)); n.Add(new Point3D(1, 0, 0)); break;
                }
                // 被圆柱压住的顶面不算。
                if (face == 0 && (p[p.Count - 1].X - 10) * (p[p.Count - 1].X - 10) + p[p.Count - 1].Y * p[p.Count - 1].Y < 25) { p.RemoveAt(p.Count - 1); n.RemoveAt(n.Count - 1); }
            }
            else
            {
                double t = random.NextDouble() * 2 * Math.PI;
                if (random.NextDouble() < 2 * Math.PI * 5 * 15 / cylArea) { p.Add(new Point3D(10 + 5 * Math.Cos(t), 5 * Math.Sin(t), 10 + 15 * random.NextDouble())); n.Add(new Point3D(Math.Cos(t), Math.Sin(t), 0)); }
                else { double r = 5 * Math.Sqrt(random.NextDouble()); p.Add(new Point3D(10 + r * Math.Cos(t), r * Math.Sin(t), 25)); n.Add(new Point3D(0, 0, 1)); }
            }
        }
        return (p, n);
    }

    internal static VisionPointCloud Cloud(List<Point3D> p, List<Point3D> n)
    {
        var xyz = new float[p.Count * 3]; var nm = new float[p.Count * 3];
        for (int i = 0; i < p.Count; i++) { xyz[i * 3] = (float)p[i].X; xyz[i * 3 + 1] = (float)p[i].Y; xyz[i * 3 + 2] = (float)p[i].Z; nm[i * 3] = (float)n[i].X; nm[i * 3 + 1] = (float)n[i].Y; nm[i * 3 + 2] = (float)n[i].Z; }
        return VisionPointCloud.Adopt(xyz, normals: nm);
    }

    /// <summary>场景里 3 个任意姿态的零件 + 地面 + 噪声：全部找到，位姿误差 &lt; 0.5 mm / 1°。</summary>
    [TestMethod]
    public void SurfaceMatch_FindsAllInstances()
    {
        var random = new Random(11);
        var (mp, mn) = Part(random, 20000);
        var matcher = new SurfaceMatcher();
        var model = matcher.CreateModel(Cloud(mp, mn));
        Assert.IsTrue(model.Sampled.Count > 200 && model.Sampled.Count < 4000, model.Summary);
        var truths = new[]
        {
            Pose3D.FromEuler(-60, 10, 30, 10, 20, 30),
            Pose3D.FromEuler(20, 50, 35, 170, -40, 80),
            Pose3D.FromEuler(70, -20, 25, -90, 5, -150)
        };
        var sp = new List<Point3D>(); var sn = new List<Point3D>();
        foreach (var t in truths)
        {
            var (p, n) = Part(random, 15000);
            for (int i = 0; i < p.Count; i++) { var q = t.Apply(p[i]); sp.Add(new Point3D(q.X + (random.NextDouble() - .5) * .1, q.Y + (random.NextDouble() - .5) * .1, q.Z + (random.NextDouble() - .5) * .1)); sn.Add(t.Rotate(n[i])); }
        }
        for (int i = 0; i < 20000; i++) { sp.Add(new Point3D(random.NextDouble() * 200 - 100, random.NextDouble() * 140 - 70, 0)); sn.Add(new Point3D(0, 0, 1)); }
        var result = matcher.Find(model, Cloud(sp, sn), new SurfaceMatchOptions { MaxMatches = 5, MinScore = .3 });
        Assert.AreEqual(3, result.Matches.Count, result.Summary);
        foreach (var t in truths)
        {
            var best = result.Matches.Select(m => m.Pose.DistanceTo(t)).OrderBy(d => d.Translation).First();
            Assert.IsTrue(best.Translation < .5 && best.RotationDegrees < 1, $"{t}: Δt={best.Translation} Δr={best.RotationDegrees}");
        }
        Assert.IsTrue(result.Matches.All(m => m.Score > .6));
    }

    /// <summary>俯视高度图场景：两个零件（只看得到朝上的面），地面已去掉，加 ±0.025 噪声。</summary>
    internal static (SurfaceModel Model, VisionPointCloud Scene, Pose3D[] Truths, List<Point3D> ModelPoints, List<Point3D> ModelNormals) SingleView(int seed)
    {
        var random = new Random(seed);
        var (mp, mn) = Part(random, 20000);
        var model = new SurfaceMatcher().CreateModel(Cloud(mp, mn));
        var truths = new[] { Pose3D.FromEuler(-35, 0, 0, 0, 0, 25), Pose3D.FromEuler(35, 5, 0, 0, 0, -70) };
        const int w = 320, h = 160; const double cell = .5;
        var z = new float[w * h];
        foreach (var t in truths)
        {
            var (p, _) = Part(random, 400000);
            foreach (var q0 in p)
            {
                var q = t.Apply(q0);
                int c = (int)((q.X + 80) / cell), r = (int)((q.Y + 40) / cell);
                if (c >= 0 && c < w && r >= 0 && r < h && q.Z > z[r * w + c]) z[r * w + c] = (float)q.Z;
            }
        }
        // 按常规流程先去掉支撑平面（这里地面高度为 0，直接按高度去掉）。
        for (int i = 0; i < z.Length; i++) z[i] = z[i] < .5f ? float.NaN : z[i] + (float)((random.NextDouble() - .5) * .05);
        return (model, VisionHeightMap.FromHeights(w, h, z, cell, cell, -80, -40).ToPointCloud(), truths, mp, mn);
    }

    /// <summary>
    /// 单视角扫描（俯视高度图，只看得到朝上的面，法向由场景自行估计）：多组随机场景下两个零件都找到，误差 &lt; 1 mm / 2°。
    /// 这个零件朝上的面只占全部表面约四分之一，满分就在 0.25 左右，最低得分要按可见比例设。
    /// 以前只有一组种子能过（换平台浮点末位就失败）：点到面在大平面上沿面漂移、模型背面拉偏、高票候选集中在对称的大平面上。
    /// </summary>
    [TestMethod]
    public void SurfaceMatch_SingleViewHeightMap()
    {
        foreach (int seed in new[] { 13, 1, 2, 3, 14, 15 })
        {
            var (model, scene, truths, _, _) = SingleView(seed);
            var result = new SurfaceMatcher().Find(model, scene, new SurfaceMatchOptions { MaxMatches = 4, MinScore = .15 });
            Assert.AreEqual(2, result.Matches.Count, $"seed {seed}: {result.Summary}");
            foreach (var t in truths)
            {
                var best = result.Matches.Select(m => m.Pose.DistanceTo(t)).OrderBy(d => d.Translation).First();
                Assert.IsTrue(best.Translation < 1 && best.RotationDegrees < 2, $"seed {seed} {t}: Δt={best.Translation} Δr={best.RotationDegrees}");
            }
        }
    }

    /// <summary>
    /// 完整模型对单视角场景做 ICP（从真值出发）：模型带法向时剔除法向不符的对应（背面、遮挡面），位姿不再被拉偏；
    /// 点到面带弱点到点项，平面方向不再漂移。关掉法向检查时点到面会被拉偏好几度（旧行为，作对照）。
    /// </summary>
    [TestMethod]
    public void Icp_CompleteModelOnSingleView()
    {
        var (_, scene, truths, mp, mn) = SingleView(1);
        var source = Cloud(mp, mn);
        foreach (var metric in new[] { ERegistrationMetric.PointToPlane, ERegistrationMetric.PointToPoint })
        {
            var r = new PointCloudRegistrar().Register(source, scene, new RegistrationOptions { InitialPose = truths[0], MaxCorrespondenceDistance = 1, MaxIterations = 200, Metric = metric });
            var d = r.Pose.DistanceTo(truths[0]);
            Assert.IsTrue(d.Translation < .5 && d.RotationDegrees < (metric == ERegistrationMetric.PointToPlane ? 1.5 : .3), $"{metric}: {d} {r.Summary}");
        }
        var ungated = new PointCloudRegistrar().Register(source, scene, new RegistrationOptions { InitialPose = truths[0], MaxCorrespondenceDistance = 1, MaxIterations = 200, MaxNormalAngle = 0 });
        Assert.IsTrue(ungated.Pose.DistanceTo(truths[0]).RotationDegrees > 2, ungated.Summary);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RegistrationOptions { MaxNormalAngle = 181 }.Validate());
    }

    /// <summary>场景里没有零件：不报假匹配；模型法向缺失时自动估计并朝外。</summary>
    [TestMethod]
    public void SurfaceMatch_NoFalsePositives()
    {
        var random = new Random(12);
        var (mp, _) = Part(random, 20000);
        var model = new SurfaceMatcher().CreateModel(VisionPointCloud.FromPoints(mp));
        var scene = VisionPointCloud.FromPoints(Enumerable.Range(0, 30000).Select(_ => new Point3D(random.NextDouble() * 200, random.NextDouble() * 200, 3 * Math.Sin(random.NextDouble()))));
        var result = new SurfaceMatcher().Find(model, scene, new SurfaceMatchOptions { MaxMatches = 3, MinScore = .3 });
        Assert.AreEqual(0, result.Matches.Count, result.Summary);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new SurfaceMatcher().CreateModel(VisionPointCloud.FromPoints(mp), new SurfaceModelOptions { SamplingRatio = .001 }));
    }
}
