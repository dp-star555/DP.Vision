using System;
using System.Collections.Generic;
using System.Threading;
using DP.Vision.Algorithms;
#if HALCON_SDK
using HalconDotNet;
#endif

namespace DP.Vision.Halcon;

/// <summary>
/// HALCON 基准平面拟合（<c>halcon.3d-plane-fit</c>）：fit_primitives_object_model_3d（primitive_type=plane，
/// fitting_algorithm=least_squares_tukey）求初值。
/// 关键差异：HALCON 用 Tukey 权重做鲁棒最小二乘，而契约定义的是"阈值内点 + 内点正交最小二乘"。
/// 因此这里只把 HALCON 结果当初值，按契约阈值选内点后用中立 <see cref="PlaneMath"/> 精修并统计，保证与托管实现同义；
/// 外点比例很高（超过约 50%）时 Tukey 初值可能被拉偏，这类数据请选托管 RANSAC 实现。
/// HALCON 返回的 primitive_parameter 为 [nx, ny, nz, d]，d 的符号约定按点集残差均值自动判别，不依赖版本文档。
/// </summary>
public sealed class HalconPlaneFitter : IPlaneFitter
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "halcon.3d-plane-fit";

    /// <inheritdoc/>
    public PlaneFitResult Fit(VisionPointCloud cloud, PlaneFitOptions? options = null, CancellationToken token = default)
    {
        if (cloud == null) throw new ArgumentNullException(nameof(cloud));
        options ??= new PlaneFitOptions(); options.Validate();
        var valid = cloud.RemoveInvalid();
        if (valid.Count < options.MinimumInliers) throw AlgorithmStatusException.InsufficientEvidence("too-few-points", $"有效点 {valid.Count} 个，少于最少内点数 {options.MinimumInliers}。");
        token.ThrowIfCancellationRequested();
#if HALCON_SDK
        HalconMemoryPolicy.Apply();
        HTuple? model = null, fitted = null;
        double[] p;
        try
        {
            model = HalconObjectModel3D.FromCloud(valid);
            HOperatorSet.FitPrimitivesObjectModel3d(model, new HTuple("primitive_type", "fitting_algorithm"), new HTuple("plane", "least_squares_tukey"), out fitted);
            HOperatorSet.GetObjectModel3dParams(fitted, "primitive_parameter", out HTuple parameters);
            p = parameters.ToDArr();
        }
        finally { HalconObjectModel3D.Clear(fitted); HalconObjectModel3D.Clear(model); }
        if (p.Length < 4) throw AlgorithmStatusException.InsufficientEvidence("degenerate", "HALCON 未能拟合平面。");
        var xyz = valid.ToPositionArray();
        var a = new VisionPlane(p[0], p[1], p[2], p[3]); var b = new VisionPlane(p[0], p[1], p[2], -p[3]);
        var initial = MeanResidual(a, xyz) <= MeanResidual(b, xyz) ? a : b;
        var inliers = new List<int>();
        var stats = PlaneMath.Evaluate(initial, xyz, options.DistanceThreshold, inliers);
        var plane = initial;
        if (inliers.Count >= 3)
        {
            var refined = PlaneMath.FitLeastSquares(xyz, inliers);
            if (refined != null)
            {
                var refinedStats = PlaneMath.Evaluate(refined, xyz, options.DistanceThreshold);
                if (refinedStats.Inliers >= stats.Inliers) { plane = refined; stats = refinedStats; }
            }
        }
        if (stats.Inliers < options.MinimumInliers) throw AlgorithmStatusException.InsufficientEvidence("too-few-inliers", $"内点 {stats.Inliers} 个，少于 {options.MinimumInliers}。");
        return new PlaneFitResult(plane, valid.Count, stats.Inliers, stats.Rms, stats.Flatness, cloud.Unit);
#else
        throw HalconPixels.MissingSdk();
#endif
    }

#if HALCON_SDK
    private static double MeanResidual(VisionPlane plane, float[] xyz)
    {
        double sum = 0; int n = 0;
        for (int i = 0; i < xyz.Length; i += 3) { sum += Math.Abs(plane.SignedDistance(xyz[i], xyz[i + 1], xyz[i + 2])); n++; }
        return n == 0 ? double.MaxValue : sum / n;
    }
#endif
}
