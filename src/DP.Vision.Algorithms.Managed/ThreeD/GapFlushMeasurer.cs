using System;
using System.Collections.Generic;

namespace DP.Vision.Algorithms;

/// <summary>
/// 托管间隙面差（<c>managed.3d-gap-flush</c>）：两端表面段最小二乘直线（去掉 2.5 倍均方根外的点再拟合一次），
/// 从表面段内端向中间扫描，第一个无效或低于“直线 − 深度阈值”的采样即进入间隙；边缘在阈值线交点处线性插值（缺数据时取最后一个表面点）。
/// </summary>
public sealed class GapFlushMeasurer : IGapFlushMeasurer
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "managed.3d-gap-flush";

    /// <inheritdoc/>
    public GapFlushResult Measure(HeightProfile profile, GapFlushOptions options)
    {
        if (profile == null) throw new ArgumentNullException(nameof(profile));
        if (options == null) throw new ArgumentNullException(nameof(options));
        options.Validate();
        var s = profile.Samples; int n = s.Count;
        if (n < 2) throw new InvalidOperationException("截面采样太少。");
        double length = profile.Length;
        if (2 * options.SurfaceLength >= length) throw new InvalidOperationException("两侧表面长度之和超过截面长度，请缩短表面长度或加长截面。");
        int leftEnd = 0; while (leftEnd + 1 < n && s[leftEnd + 1].Distance <= options.SurfaceLength) leftEnd++;
        int rightStart = n - 1; while (rightStart - 1 >= 0 && s[rightStart - 1].Distance >= length - options.SurfaceLength) rightStart--;
        var left = Fit(s, 0, leftEnd, options.MinSurfaceSamples, "左");
        var right = Fit(s, rightStart, n - 1, options.MinSurfaceSamples, "右");
        double depth = options.GapDepth;
        int gapLeft = -1;
        for (int i = leftEnd + 1; i < rightStart; i++) if (InGap(s[i], left, depth)) { gapLeft = i; break; }
        if (gapLeft < 0) throw new InvalidOperationException("两表面之间没有找到间隙（没有缺数据或低于表面超过深度阈值的位置）。");
        int gapRight = -1;
        for (int i = rightStart - 1; i >= gapLeft; i--) if (InGap(s[i], right, depth)) { gapRight = i; break; }
        if (gapRight < 0) throw new InvalidOperationException("右侧没有找到间隙边缘。");
        var (le, lp) = Edge(s, LastSurface(s, gapLeft - 1, -1, left, depth), gapLeft, left, depth);
        var (re, rp) = Edge(s, LastSurface(s, gapRight + 1, +1, right, depth), gapRight, right, depth);
        return new GapFlushResult(left, right, le, re, lp, rp, left.At(le), right.At(re), profile.Unit);
    }

    private static bool InGap(HeightProfileSample sample, ProfileLine line, double depth) => !sample.IsValid || sample.Height < line.At(sample.Distance) - depth;

    /// <summary>从 start 朝 step 方向找最近的表面点（间隙前一个点可能是孤立缺失之后的表面点）。</summary>
    private static int LastSurface(IReadOnlyList<HeightProfileSample> s, int start, int step, ProfileLine line, double depth)
    {
        for (int i = start; i >= 0 && i < s.Count; i += step) if (!InGap(s[i], line, depth)) return i;
        throw new InvalidOperationException("间隙边缘外侧没有表面点。");
    }

    private static (double Distance, PointD Position) Edge(IReadOnlyList<HeightProfileSample> s, int surface, int gap, ProfileLine line, double depth)
    {
        var a = s[surface]; var b = s[gap];
        if (!b.IsValid || Math.Abs(gap - surface) != 1) return (a.Distance, a.Position);
        double fa = a.Height - (line.At(a.Distance) - depth), fb = b.Height - (line.At(b.Distance) - depth);
        double t = fa - fb > 0 ? Math.Max(0, Math.Min(1, fa / (fa - fb))) : 0;
        return (a.Distance + (b.Distance - a.Distance) * t, new PointD(a.Position.X + (b.Position.X - a.Position.X) * t, a.Position.Y + (b.Position.Y - a.Position.Y) * t));
    }

    internal static ProfileLine Fit(IReadOnlyList<HeightProfileSample> s, int from, int to, int minSamples, string side)
    {
        var use = new List<int>();
        for (int i = from; i <= to; i++) if (s[i].IsValid) use.Add(i);
        if (use.Count < minSamples) throw new InvalidOperationException($"{side}表面段有效采样只有 {use.Count} 个，至少需要 {minSamples} 个。");
        var line = Solve(s, use);
        double limit = 2.5 * line.Rms;
        if (limit > 0)
        {
            var kept = use.FindAll(i => Math.Abs(s[i].Height - line.At(s[i].Distance)) <= limit);
            if (kept.Count >= minSamples && kept.Count < use.Count) line = Solve(s, kept);
        }
        return line;
    }

    private static ProfileLine Solve(IReadOnlyList<HeightProfileSample> s, List<int> use)
    {
        double d0 = s[use[0]].Distance, h0 = s[use[0]].Height, sd = 0, sh = 0, sdd = 0, sdh = 0; int n = use.Count;
        foreach (int i in use) { double d = s[i].Distance - d0, h = s[i].Height - h0; sd += d; sh += h; sdd += d * d; sdh += d * h; }
        double den = n * sdd - sd * sd;
        double slope = Math.Abs(den) > 1e-30 ? (n * sdh - sd * sh) / den : 0, icpt = (sh - slope * sd) / n;
        double ss = 0;
        foreach (int i in use) { double r = s[i].Height - h0 - (icpt + slope * (s[i].Distance - d0)); ss += r * r; }
        return new ProfileLine(h0 + icpt - slope * d0, slope, Math.Sqrt(ss / n), n);
    }
}
