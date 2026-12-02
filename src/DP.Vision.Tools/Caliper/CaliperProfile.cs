using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using DP.Vision.Algorithms;

namespace DP.Vision.Tools;

/// <summary>卡尺剖面找边：中心差分梯度 → 梯度极大值抛物线插值 → 按梯度强度的间距抑制，与 <see cref="CaliperMeasurer"/> 规则一致。</summary>
internal static class CaliperProfile
{
    /// <summary>返回按距离排序的 (距离, 梯度)。</summary>
    internal static IReadOnlyList<(double Distance, double Gradient)> FindEdges(double[] profile, double step, double minimumGradient,
        ECaliperPolarity polarity, double minimumSeparation, CancellationToken token)
    {
        int count = profile.Length;
        var gradient = new double[count];
        for (int i = 1; i < count - 1; i++) gradient[i] = (profile[i + 1] - profile[i - 1]) / (2 * step);
        var candidates = new List<(double Distance, double Gradient)>();
        for (int i = 2; i < count - 2; i++)
        {
            token.ThrowIfCancellationRequested();
            double g = gradient[i], strength = Math.Abs(g), left = Math.Abs(gradient[i - 1]), right = Math.Abs(gradient[i + 1]);
            if (strength < minimumGradient || strength < left || strength <= right
                || polarity == ECaliperPolarity.Rising && g <= 0 || polarity == ECaliperPolarity.Falling && g >= 0) continue;
            double denominator = left - 2 * strength + right;
            double delta = Math.Abs(denominator) < 1e-12 ? 0 : Math.Max(-.5, Math.Min(.5, .5 * (left - right) / denominator));
            candidates.Add(((i + delta) * step, g));
        }

        var selected = new SortedSet<double>(); var edges = new List<(double Distance, double Gradient)>();
        foreach (var edge in candidates.OrderByDescending(e => Math.Abs(e.Gradient)).ThenBy(e => e.Distance))
        {
            token.ThrowIfCancellationRequested();
            if (selected.GetViewBetween(edge.Distance - minimumSeparation, edge.Distance + minimumSeparation)
                .Any(distance => Math.Abs(distance - edge.Distance) < minimumSeparation)) continue;
            if (edges.Count >= 4096) throw new InvalidOperationException("Caliper evidence budget exceeded.");
            selected.Add(edge.Distance); edges.Add(edge);
        }

        return edges.OrderBy(e => e.Distance).ToArray();
    }

    internal static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
}
