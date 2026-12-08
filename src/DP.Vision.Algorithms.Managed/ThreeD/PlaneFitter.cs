using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace DP.Vision.Algorithms;

/// <summary>
/// 托管基准平面拟合（<c>managed.3d-plane-fit</c>）：确定性三点 RANSAC（固定种子，结果可复现，候选并行打分）选出内点最多的候选，
/// 再对内点做正交最小二乘（每轮一遍扫描同时统计内点与二阶矩）并按新平面重选内点，迭代至内点集合稳定（变化不足 0.1%，最多 5 轮）。
/// 点数多时用等间隔子集给候选打分。坐标通过 <see cref="VisionPointCloud.AcquireData"/> 零拷贝读取；全部点有效时不建有效索引表。
/// </summary>
public sealed class PlaneFitter : IPlaneFitter
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "managed.3d-plane-fit";

    /// <inheritdoc/>
    public unsafe PlaneFitResult Fit(VisionPointCloud cloud, PlaneFitOptions? options = null, CancellationToken token = default)
    {
        if (cloud == null) throw new ArgumentNullException(nameof(cloud));
        options ??= new PlaneFitOptions(); options.Validate();
        using var data = cloud.AcquireData();
        IntPtr basePtr = data.Positions;
        float* xyz = (float*)basePtr;
        int count = cloud.Count, n = 0;
        int[]? valid = null;
        for (int i = 0; i < count; i++)
        {
            float x = xyz[i * 3], y = xyz[i * 3 + 1], z = xyz[i * 3 + 2];
            if (x - x == 0 && y - y == 0 && z - z == 0) { if (valid != null) valid[n] = i; n++; }
            else if (valid == null) { valid = new int[count]; for (int j = 0; j < n; j++) valid[j] = j; }
        }
        if (n < options.MinimumInliers) throw AlgorithmStatusException.InsufficientEvidence("too-few-points", $"有效点 {n} 个，少于最少内点数 {options.MinimumInliers}。");
        int step = options.MaxScoringPoints > 0 && n > options.MaxScoringPoints ? (n + options.MaxScoringPoints - 1) / options.MaxScoringPoints : 1;
        double threshold = options.DistanceThreshold;
        // 候选三点按固定种子顺序生成，分批并行打分；同分取序号最小者，结果与线程数无关。
        // 自适应：每批后按最好候选的内点比例估计还需要的次数（置信度 Confidence），批次顺序固定，结果仍可复现。
        var random = new Random(12345);
        int scored = (n + step - 1) / step;
        VisionPlane? best = null; int bestScore = -1, drawn = 0, target = options.Iterations;
        while (drawn < target)
        {
            int batch = Math.Min(target - drawn, Math.Max(options.Iterations, 256));
            var candidates = new List<VisionPlane>(batch);
            for (int it = 0; it < batch; it++)
            {
                int ra = random.Next(n), rb = random.Next(n), rc = random.Next(n);
                int a = valid?[ra] ?? ra, b = valid?[rb] ?? rb, c = valid?[rc] ?? rc;
                if (a == b || b == c || a == c) continue;
                var plane = Through(xyz, a, b, c);
                if (plane != null) candidates.Add(plane);
            }
            drawn += batch;
            var scores = new int[candidates.Count];
            // 追加批次先在十分之一的打分点上预筛：估计内点数明显不如已有最好候选（不到 70%）的直接淘汰，省去大部分整轮打分。
            // 预筛门槛只用上一批结束时的最好分数，批内并行顺序不影响结果。
            int screen = bestScore > 0 ? bestScore * 7 / 10 : -1;
            Parallel.For(0, candidates.Count, new ParallelOptions { CancellationToken = token }, k =>
            {
                float* p = (float*)basePtr;
                var plane = candidates[k];
                double px = plane.NormalX, py = plane.NormalY, pz = plane.NormalZ, pd = plane.Distance;
                if (screen > 0)
                {
                    int partial = 0;
                    for (long v = 0; v < n; v += step * 10L)
                    {
                        long o = (long)(valid == null ? (int)v : valid[v]) * 3;
                        if (Math.Abs(px * p[o] + py * p[o + 1] + pz * p[o + 2] - pd) <= threshold) partial++;
                    }
                    if (partial * 10L < screen) { scores[k] = -1; return; }
                }
                int score = 0;
                for (int v = 0; v < n; v += step)
                {
                    long o = (long)(valid == null ? v : valid[v]) * 3;
                    if (Math.Abs(px * p[o] + py * p[o + 1] + pz * p[o + 2] - pd) <= threshold) score++;
                }
                scores[k] = score;
            });
            for (int k = 0; k < scores.Length; k++) if (scores[k] > bestScore) { bestScore = scores[k]; best = candidates[k]; }
            if (options.Confidence > 0) target = Math.Max(options.Iterations, Math.Min(PlaneFitOptions.MaxAdaptiveIterations, Required(bestScore / (double)scored, options.Confidence)));
        }
        // 样本点太少或全部退化时，直接用全部点最小二乘作为初值。
        best ??= PlaneMath.FitLeastSquares(cloud.ToPositionArray());
        if (best == null) throw AlgorithmStatusException.InsufficientEvidence("degenerate", "点共线或重合，平面不唯一。");
        // 每轮只扫一遍：统计内点的同时累加内点二阶矩，下一轮的正交最小二乘直接由累加量求出。
        long first = (long)(valid?[0] ?? 0) * 3;
        double ox = xyz[first], oy = xyz[first + 1], oz = xyz[first + 2];
        var stats = Pass(best, basePtr, valid, n, threshold, ox, oy, oz, token);
        for (int round = 0; round < 5 && stats.Count >= 3; round++)
        {
            token.ThrowIfCancellationRequested();
            var refined = PlaneMath.FromSums(stats.Count, ox, oy, oz, stats.X, stats.Y, stats.Z, stats.XX, stats.XY, stats.XZ, stats.YY, stats.YZ, stats.ZZ);
            if (refined == null) break;
            int previous = stats.Count;
            var refinedStats = Pass(refined, basePtr, valid, n, threshold, ox, oy, oz, token);
            if (refinedStats.Count < stats.Count) break;
            best = refined; stats = refinedStats;
            // 内点集合基本稳定（变化不足 0.1%）即停止，避免大点云上反复整遍扫描。
            if (Math.Abs(refinedStats.Count - previous) <= previous / 1000) break;
        }
        if (stats.Count < options.MinimumInliers) throw AlgorithmStatusException.InsufficientEvidence("too-few-inliers", $"内点 {stats.Count} 个，少于 {options.MinimumInliers}。");
        return new PlaneFitResult(best, n, stats.Count, Math.Sqrt(stats.SumSq / stats.Count), stats.Max - stats.Min, cloud.Unit);
    }

    // 以概率 confidence 至少抽到一次三点全是内点所需的次数。
    private static int Required(double inlierRatio, double confidence)
    {
        double w3 = Math.Pow(Math.Max(0, Math.Min(1, inlierRatio)), 3);
        if (w3 >= 1) return 1;
        if (w3 <= 1e-12) return int.MaxValue;
        double need = Math.Log(1 - confidence) / Math.Log(1 - w3);
        return need >= int.MaxValue ? int.MaxValue : (int)Math.Ceiling(need);
    }

    private struct InlierStats
    {
        public int Count; public double SumSq, Min, Max, X, Y, Z, XX, XY, XZ, YY, YZ, ZZ;
        public static InlierStats Empty => new InlierStats { Min = double.MaxValue, Max = double.MinValue };
        public void Add(in InlierStats o)
        {
            Count += o.Count; SumSq += o.SumSq; if (o.Min < Min) Min = o.Min; if (o.Max > Max) Max = o.Max;
            X += o.X; Y += o.Y; Z += o.Z; XX += o.XX; XY += o.XY; XZ += o.XZ; YY += o.YY; YZ += o.YZ; ZZ += o.ZZ;
        }
    }

    /// <summary>按固定分块并行统计内点（距离平方和、有向距离极值、以 origin 为原点的一二阶矩），分块结果按序合并，结果确定。</summary>
    private static unsafe InlierStats Pass(VisionPlane plane, IntPtr basePtr, int[]? valid, int n, double threshold, double ox, double oy, double oz, CancellationToken token)
    {
        const int Chunk = 1 << 16;
        int chunks = (n + Chunk - 1) / Chunk;
        var parts = new InlierStats[chunks];
        double px = plane.NormalX, py = plane.NormalY, pz = plane.NormalZ, pd = plane.Distance;
        Parallel.For(0, chunks, new ParallelOptions { CancellationToken = token }, k =>
        {
            float* p = (float*)basePtr;
            var s = InlierStats.Empty;
            int end = Math.Min(n, (k + 1) * Chunk);
            for (int v = k * Chunk; v < end; v++)
            {
                long o = (long)(valid == null ? v : valid[v]) * 3;
                double x = p[o], y = p[o + 1], z = p[o + 2];
                double d = px * x + py * y + pz * z - pd;
                if (Math.Abs(d) > threshold) continue;
                s.Count++; s.SumSq += d * d; if (d < s.Min) s.Min = d; if (d > s.Max) s.Max = d;
                x -= ox; y -= oy; z -= oz;
                s.X += x; s.Y += y; s.Z += z; s.XX += x * x; s.XY += x * y; s.XZ += x * z; s.YY += y * y; s.YZ += y * z; s.ZZ += z * z;
            }
            parts[k] = s;
        });
        var total = InlierStats.Empty;
        foreach (var part in parts) total.Add(part);
        return total;
    }

    private static unsafe VisionPlane? Through(float* p, int a, int b, int c)
    {
        long ia = (long)a * 3, ib = (long)b * 3, ic = (long)c * 3;
        double ux = p[ib] - p[ia], uy = p[ib + 1] - p[ia + 1], uz = p[ib + 2] - p[ia + 2];
        double vx = p[ic] - p[ia], vy = p[ic + 1] - p[ia + 1], vz = p[ic + 2] - p[ia + 2];
        double nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
        double len = Math.Sqrt(nx * nx + ny * ny + nz * nz), scale = Math.Sqrt((ux * ux + uy * uy + uz * uz) * (vx * vx + vy * vy + vz * vz));
        if (!(len > 1e-9 * scale) || scale == 0) return null;
        return VisionPlane.FromPointNormal(new Point3D(p[ia], p[ia + 1], p[ia + 2]), nx, ny, nz);
    }
}
