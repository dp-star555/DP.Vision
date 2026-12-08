using System;
using System.Collections.Generic;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>
/// 托管基准平面拟合（<c>managed.3d-plane-fit</c>）：确定性三点 RANSAC（固定种子，结果可复现）选出内点最多的候选，
/// 再对内点做正交最小二乘并按新平面重选内点，迭代至内点集合稳定（变化不足 0.1%，最多 5 轮）。点数多时用等间隔子集给候选打分。
/// </summary>
public sealed class PlaneFitter : IPlaneFitter
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "managed.3d-plane-fit";

    /// <inheritdoc/>
    public PlaneFitResult Fit(VisionPointCloud cloud, PlaneFitOptions? options = null, CancellationToken token = default)
    {
        if (cloud == null) throw new ArgumentNullException(nameof(cloud));
        options ??= new PlaneFitOptions(); options.Validate();
        // 只复制一次坐标；无效点不复制成新点云，只记下有效点索引（采样与打分用），统计时由 PlaneMath 跳过 NaN。
        var xyz = cloud.ToPositionArray();
        var valid = new int[cloud.Count]; int n = 0;
        for (int i = 0; i < cloud.Count; i++)
        {
            float x = xyz[i * 3], y = xyz[i * 3 + 1], z = xyz[i * 3 + 2];
            if (!float.IsNaN(x) && !float.IsNaN(y) && !float.IsNaN(z) && !float.IsInfinity(x) && !float.IsInfinity(y) && !float.IsInfinity(z)) valid[n++] = i;
        }
        if (n < options.MinimumInliers) throw AlgorithmStatusException.InsufficientEvidence("too-few-points", $"有效点 {n} 个，少于最少内点数 {options.MinimumInliers}。");
        int step = options.MaxScoringPoints > 0 && n > options.MaxScoringPoints ? (n + options.MaxScoringPoints - 1) / options.MaxScoringPoints : 1;
        double threshold = options.DistanceThreshold;
        var random = new Random(12345);
        VisionPlane? best = null; int bestScore = -1;
        for (int it = 0; it < options.Iterations; it++)
        {
            token.ThrowIfCancellationRequested();
            int a = valid[random.Next(n)], b = valid[random.Next(n)], c = valid[random.Next(n)];
            if (a == b || b == c || a == c) continue;
            var plane = Through(xyz, a, b, c);
            if (plane == null) continue;
            int score = 0;
            for (int v = 0; v < n; v += step)
            {
                int o = valid[v] * 3;
                if (Math.Abs(plane.SignedDistance(xyz[o], xyz[o + 1], xyz[o + 2])) <= threshold) score++;
            }
            if (score > bestScore) { bestScore = score; best = plane; }
        }
        // 样本点太少或全部退化时，直接用全部点最小二乘作为初值。
        best ??= PlaneMath.FitLeastSquares(xyz);
        if (best == null) throw AlgorithmStatusException.InsufficientEvidence("degenerate", "点共线或重合，平面不唯一。");
        var inliers = new List<int>();
        var stats = PlaneMath.Evaluate(best, xyz, threshold, inliers);
        for (int round = 0; round < 5 && inliers.Count >= 3; round++)
        {
            token.ThrowIfCancellationRequested();
            var refined = PlaneMath.FitLeastSquares(xyz, inliers);
            if (refined == null) break;
            var previous = inliers.Count;
            var refinedStats = PlaneMath.Evaluate(refined, xyz, threshold, inliers);
            if (refinedStats.Inliers < stats.Inliers) { PlaneMath.Evaluate(best, xyz, threshold, inliers); break; }
            best = refined; stats = refinedStats;
            // 内点集合基本稳定（变化不足 0.1%）即停止，避免大点云上反复整遍扫描。
            if (Math.Abs(refinedStats.Inliers - previous) <= previous / 1000) break;
        }
        if (stats.Inliers < options.MinimumInliers) throw AlgorithmStatusException.InsufficientEvidence("too-few-inliers", $"内点 {stats.Inliers} 个，少于 {options.MinimumInliers}。");
        return new PlaneFitResult(best, n, stats.Inliers, stats.Rms, stats.Flatness, cloud.Unit);
    }

    private static VisionPlane? Through(float[] p, int a, int b, int c)
    {
        double ux = p[b * 3] - p[a * 3], uy = p[b * 3 + 1] - p[a * 3 + 1], uz = p[b * 3 + 2] - p[a * 3 + 2];
        double vx = p[c * 3] - p[a * 3], vy = p[c * 3 + 1] - p[a * 3 + 1], vz = p[c * 3 + 2] - p[a * 3 + 2];
        double nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
        double len = Math.Sqrt(nx * nx + ny * ny + nz * nz), scale = Math.Sqrt((ux * ux + uy * uy + uz * uz) * (vx * vx + vy * vy + vz * vz));
        if (!(len > 1e-9 * scale) || scale == 0) return null;
        return VisionPlane.FromPointNormal(new Point3D(p[a * 3], p[a * 3 + 1], p[a * 3 + 2]), nx, ny, nz);
    }
}
