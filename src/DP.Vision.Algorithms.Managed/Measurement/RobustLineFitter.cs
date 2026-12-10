using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>不依赖SDK的稳健直线拟合，固定随机种子，不宣称圆/圆弧拟合。</summary>
public sealed class RobustLineFitter : IRobustLineFitter
{
    /// <inheritdoc/>
    public RobustLineResult Fit(string frameId, IReadOnlyList<PointD> points, double distanceThreshold = .5, int iterations = 256, int minimumInliers = 3, CancellationToken token = default)
    {
        if (points == null) throw new ArgumentNullException(nameof(points));
        if (string.IsNullOrWhiteSpace(frameId) || points.Count < 3 || points.Count > 8192 || iterations < 1 || iterations > 1024
            || (long)points.Count * iterations > 4000000 || minimumInliers < 3 || minimumInliers > points.Count
            || double.IsNaN(distanceThreshold) || double.IsInfinity(distanceThreshold) || distanceThreshold <= 0 || distanceThreshold > 1000000)
            throw new ArgumentException("鲁棒拟合参数无效：需要 3..8192 个点，迭代 1..1024 次，最少内点 ≥3 且不超过点数，距离阈值为正。");
        token.ThrowIfCancellationRequested();
        var copy = points.ToArray();
        if (copy.Any(p => double.IsNaN(p.X) || double.IsNaN(p.Y) || Math.Abs(p.X) > 1e9 || Math.Abs(p.Y) > 1e9)) throw new ArgumentException("Non-finite or excessive coordinates.");
        uint seed = 1; int[] best = Array.Empty<int>(); double bestError = double.PositiveInfinity;
        for (int pass = 0; pass < iterations; pass++)
        {
            token.ThrowIfCancellationRequested();
            int i = Next(ref seed, copy.Length), j = Next(ref seed, copy.Length);
            if (i == j) continue;
            double dx = copy[j].X - copy[i].X, dy = copy[j].Y - copy[i].Y, length = Math.Sqrt(dx * dx + dy * dy);
            if (length < 1e-9) continue;
            var indices = Classify(copy, copy[i], dx / length, dy / length, distanceThreshold, token, out var error);
            if (indices.Length > best.Length || indices.Length == best.Length && error < bestError) { best = indices; bestError = error; }
            if (best.Length == copy.Length) break;
        }
        if (best.Length < minimumInliers) throw AlgorithmStatusException.InsufficientEvidence("insufficient_inliers", "Insufficient line inliers.");
        for (int refinement = 0; refinement < 16; refinement++)
        {
            token.ThrowIfCancellationRequested();
            double x = 0, y = 0;
            foreach (int i in best) { x += copy[i].X; y += copy[i].Y; }
            var center = new PointD(x / best.Length, y / best.Length);
            double xx = 0, xy = 0, yy = 0;
            foreach (int i in best) { x = copy[i].X - center.X; y = copy[i].Y - center.Y; xx += x * x; xy += x * y; yy += y * y; }
            if (xx + yy < 1e-12) throw AlgorithmStatusException.InsufficientEvidence("degenerate_points", "Coincident line observations.");
            if (Math.Sqrt((xx - yy) * (xx - yy) + 4 * xy * xy) <= 1e-12 * (xx + yy))
                throw AlgorithmStatusException.InsufficientEvidence("ambiguous_line_direction", "Line direction is not identifiable from isotropic observations.");
            double angle = .5 * Math.Atan2(2 * xy, xx - yy), dx = Math.Cos(angle), dy = Math.Sin(angle);
            var next = Classify(copy, center, dx, dy, distanceThreshold, token, out var error);
            if (next.Length < minimumInliers) throw AlgorithmStatusException.InsufficientEvidence("insufficient_inliers", "Insufficient refined line inliers.");
            if (next.SequenceEqual(best))
            {
                var projections = best.Select(i => (copy[i].X - center.X) * dx + (copy[i].Y - center.Y) * dy).ToArray();
                double min = projections.Min(), max = projections.Max();
                return new RobustLineResult(frameId, new PointD(center.X + dx * min, center.Y + dy * min),
                    new PointD(center.X + dx * max, center.Y + dy * max), best, Math.Sqrt(error / best.Length));
            }
            best = next;
        }
        throw new InvalidOperationException("Line consensus did not stabilize within refinement budget.");
    }

    private static int Next(ref uint seed, int count) { seed = unchecked(seed * 1664525u + 1013904223u); return (int)((seed >> 8) % (uint)count); }
    private static int[] Classify(PointD[] points, PointD origin, double dx, double dy, double threshold, CancellationToken token, out double error)
    {
        var indices = new List<int>(); error = 0;
        for (int i = 0; i < points.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            double d = (points[i].X - origin.X) * dy - (points[i].Y - origin.Y) * dx;
            if (Math.Abs(d) <= threshold) { indices.Add(i); error += d * d; }
        }
        return indices.ToArray();
    }
}
