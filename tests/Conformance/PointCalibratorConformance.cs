using System;
using System.Collections.Generic;
using System.Linq;
using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Conformance;

/// <summary>
/// N 点标定一致性：无噪声时精确还原真实映射；有噪声时相似、仿射与线性最小二乘参考解相同，
/// 透视的残差不劣于真实映射；镜像、点数不足、共线按契约处理。
/// </summary>
public abstract class PointCalibratorConformance
{
    /// <summary>创建被测引擎。</summary>
    protected abstract IPointCalibrator Create();

    /// <summary>像素（Y 向下）→ 毫米（Y 向上）：缩放 0.02、旋转 7°、镜像、平移。</summary>
    private static Coordinate2D Mirror(Coordinate2D p)
    {
        double s = .02, c = Math.Cos(7 * Math.PI / 180), n = Math.Sin(7 * Math.PI / 180);
        return new Coordinate2D(s * (c * p.X + n * p.Y) + 120.5, s * (n * p.X - c * p.Y) - 35.25);
    }

    private static Coordinate2D Proper(Coordinate2D p)
    {
        double s = 1.7, c = Math.Cos(-.4), n = Math.Sin(-.4);
        return new Coordinate2D(s * (c * p.X - n * p.Y) + 3, s * (n * p.X + c * p.Y) - 8);
    }

    private static Coordinate2D AffineTruth(Coordinate2D p) => new Coordinate2D(.021 * p.X + .003 * p.Y + 10, -.002 * p.X - .019 * p.Y + 40);

    private static Coordinate2D ProjectiveTruth(Coordinate2D p)
    {
        double w = 1 + 2e-4 * p.X - 1e-4 * p.Y;
        return new Coordinate2D((.9 * p.X + .1 * p.Y + 5) / w, (-.05 * p.X + 1.1 * p.Y - 7) / w);
    }

    private static List<CalibrationSample> Grid(Func<Coordinate2D, Coordinate2D> truth, double noise, int seed)
    {
        var random = new Random(seed);
        var samples = new List<CalibrationSample>();
        for (int j = 0; j < 4; j++)
            for (int i = 0; i < 5; i++)
            {
                var source = new Coordinate2D(150 + 400 * i + 13 * j, 120 + 350 * j - 9 * i);
                var target = truth(source);
                samples.Add(new CalibrationSample(source, new Coordinate2D(target.X + noise * (random.NextDouble() - .5), target.Y + noise * (random.NextDouble() - .5))));
            }
        return samples;
    }

    private static void AssertMaps(PlaneCalibration calibration, Func<Coordinate2D, Coordinate2D> truth, double tolerance, string context)
    {
        foreach (var p in new[] { new Coordinate2D(0, 0), new Coordinate2D(2000, 50), new Coordinate2D(900, 1300), new Coordinate2D(1700, 1100) })
        {
            var expected = truth(p); var actual = calibration.Transform(p);
            Assert.AreEqual(expected.X, actual.X, tolerance, $"{context} X at ({p.X},{p.Y})");
            Assert.AreEqual(expected.Y, actual.Y, tolerance, $"{context} Y at ({p.X},{p.Y})");
            var back = calibration.InverseTransform(actual);
            Assert.AreEqual(p.X, back.X, 1e-6 * 2000, $"{context} inverse X"); Assert.AreEqual(p.Y, back.Y, 1e-6 * 2000, $"{context} inverse Y");
        }
    }

    /// <summary>无噪声：三种模型都精确还原，含镜像的相似也必须找对。</summary>
    [TestMethod]
    public void ExactSamples_RecoverTruth()
    {
        var engine = Create();
        foreach (var (model, truth, name) in new (ECalibrationModel, Func<Coordinate2D, Coordinate2D>, string)[]
        {
            (ECalibrationModel.Similarity, Mirror, "similarity-mirror"), (ECalibrationModel.Similarity, Proper, "similarity"),
            (ECalibrationModel.Affine, AffineTruth, "affine"), (ECalibrationModel.Projective, ProjectiveTruth, "projective"),
        })
        {
            var samples = Grid(truth, 0, 1);
            var result = engine.Calibrate(samples, model);
            Assert.AreEqual(model, result.Model, name);
            Assert.AreEqual(samples.Count, result.SampleCount, name);
            double scale = Math.Abs(truth(new Coordinate2D(2000, 0)).X - truth(new Coordinate2D(0, 0)).X) + 1;
            Assert.IsTrue(result.RmsError < 1e-6 * scale, $"{name} rms={result.RmsError}");
            AssertMaps(result, truth, 1e-5 * scale, name);
        }
    }

    /// <summary>有噪声的相似、仿射：与线性最小二乘参考解相同。</summary>
    [TestMethod]
    public void NoisyLinearModels_MatchLeastSquares()
    {
        var engine = Create();
        var similarity = Grid(Mirror, .05, 2);
        var reference = ReferenceSimilarity(similarity);
        var result = engine.Calibrate(similarity, ECalibrationModel.Similarity);
        Assert.AreEqual(Rms(similarity, reference), result.RmsError, 1e-6 * result.RmsError + 1e-9, "similarity rms");
        AssertMaps(result, reference, 1e-5, "similarity");

        var affine = Grid(AffineTruth, .05, 3);
        var affineReference = ReferenceAffine(affine);
        var fitted = engine.Calibrate(affine, ECalibrationModel.Affine);
        Assert.AreEqual(Rms(affine, affineReference), fitted.RmsError, 1e-6 * fitted.RmsError + 1e-9, "affine rms");
        AssertMaps(fitted, affineReference, 1e-5, "affine");
    }

    /// <summary>有噪声的透视：目标残差不劣于真实映射（真实映射是一个可行解，最优解只能更好）。</summary>
    [TestMethod]
    public void NoisyProjective_IsAtLeastAsGoodAsTruth()
    {
        var engine = Create();
        var samples = Grid(ProjectiveTruth, 1, 4);
        var result = engine.Calibrate(samples, ECalibrationModel.Projective);
        double truth = Rms(samples, ProjectiveTruth);
        Assert.IsTrue(result.RmsError <= truth * 1.02, $"rms {result.RmsError:F4} vs truth {truth:F4}");
        AssertMaps(result, ProjectiveTruth, 2, "projective");
        Assert.AreEqual(result.Residuals.Max(), result.MaxError, 1e-12);
    }

    /// <summary>点数不足、共线：证据不足，抛出 InvalidOperationException。</summary>
    [TestMethod]
    public void InsufficientOrDegenerate_Throws()
    {
        var engine = Create();
        var line = Enumerable.Range(0, 6).Select(i => new CalibrationSample(new Coordinate2D(i * 10, i * 5), new Coordinate2D(i, i * .5))).ToList();
        Assert.ThrowsExactly<InvalidOperationException>(() => engine.Calibrate(line.Take(1).ToList(), ECalibrationModel.Similarity));
        Assert.ThrowsExactly<InvalidOperationException>(() => engine.Calibrate(Grid(AffineTruth, 0, 1).Take(2).ToList(), ECalibrationModel.Affine));
        Assert.ThrowsExactly<InvalidOperationException>(() => engine.Calibrate(Grid(ProjectiveTruth, 0, 1).Take(3).ToList(), ECalibrationModel.Projective));
        Assert.ThrowsExactly<InvalidOperationException>(() => engine.Calibrate(line, ECalibrationModel.Affine));
        Assert.ThrowsExactly<InvalidOperationException>(() => engine.Calibrate(line, ECalibrationModel.Projective));
        // 共线点对相似模型足够：两点即可确定。
        Assert.IsTrue(engine.Calibrate(line, ECalibrationModel.Similarity).RmsError < 1e-6);
    }

    private static double Rms(IReadOnlyList<CalibrationSample> samples, Func<Coordinate2D, Coordinate2D> map) =>
        Math.Sqrt(samples.Average(s => { var m = map(s.Source); return (m.X - s.Target.X) * (m.X - s.Target.X) + (m.Y - s.Target.Y) * (m.Y - s.Target.Y); }));

    /// <summary>参考相似：对不镜像、镜像两种情况各求闭式解，取残差小者。</summary>
    private static Func<Coordinate2D, Coordinate2D> ReferenceSimilarity(IReadOnlyList<CalibrationSample> samples)
    {
        Func<Coordinate2D, Coordinate2D>? best = null; double bestRms = double.MaxValue;
        foreach (double sign in new[] { 1.0, -1.0 })
        {
            double sx = samples.Average(s => s.Source.X), sy = samples.Average(s => sign * s.Source.Y), tx = samples.Average(s => s.Target.X), ty = samples.Average(s => s.Target.Y);
            double norm = 0, dot = 0, cross = 0;
            foreach (var s in samples) { double x = s.Source.X - sx, y = sign * s.Source.Y - sy, u = s.Target.X - tx, v = s.Target.Y - ty; norm += x * x + y * y; dot += x * u + y * v; cross += x * v - y * u; }
            double a = dot / norm, b = cross / norm;
            Func<Coordinate2D, Coordinate2D> map = p => { double x = p.X - sx, y = sign * p.Y - sy; return new Coordinate2D(a * x - b * y + tx, b * x + a * y + ty); };
            double rms = Rms(samples, map);
            if (rms < bestRms) { bestRms = rms; best = map; }
        }
        return best!;
    }

    /// <summary>参考仿射：中心化后解 2×2 法方程。</summary>
    private static Func<Coordinate2D, Coordinate2D> ReferenceAffine(IReadOnlyList<CalibrationSample> samples)
    {
        double mx = samples.Average(s => s.Source.X), my = samples.Average(s => s.Source.Y), mu = samples.Average(s => s.Target.X), mv = samples.Average(s => s.Target.Y);
        double xx = 0, xy = 0, yy = 0, xu = 0, yu = 0, xv = 0, yv = 0;
        foreach (var s in samples)
        {
            double x = s.Source.X - mx, y = s.Source.Y - my, u = s.Target.X - mu, v = s.Target.Y - mv;
            xx += x * x; xy += x * y; yy += y * y; xu += x * u; yu += y * u; xv += x * v; yv += y * v;
        }
        double d = xx * yy - xy * xy;
        double a = (xu * yy - yu * xy) / d, b = (yu * xx - xu * xy) / d, c = (xv * yy - yv * xy) / d, e = (yv * xx - xv * xy) / d;
        return p => new Coordinate2D(mu + a * (p.X - mx) + b * (p.Y - my), mv + c * (p.X - mx) + e * (p.Y - my));
    }
}
