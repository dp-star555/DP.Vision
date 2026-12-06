using System;
using System.Collections.Generic;
using System.Linq;

namespace DP.Vision.Algorithms;

/// <summary>
/// 各模板匹配引擎共用的多匹配选择规则：只保留不低于最小分数的候选，按分数从高到低，
/// 与已选匹配框（旋转矩形）的重叠面积超过较小者的 <see cref="TemplatePoseOptions.MaximumOverlap"/> 时丢弃，最多
/// <see cref="TemplatePoseOptions.MaximumMatches"/> 个。引擎只负责给出候选，选择语义统一在这里。
/// </summary>
public static class TemplatePoseSelection
{
    /// <summary>从候选中选出输出的匹配。</summary>
    /// <param name="candidates">候选位姿和分数，顺序任意。</param><param name="options">搜索选项。</param>
    /// <returns>按分数从高到低的匹配。</returns>
    public static IReadOnlyList<(TemplatePoseTransform Transform, double Score)> Select(
        IEnumerable<(TemplatePoseTransform Transform, double Score)> candidates, TemplatePoseOptions options)
    {
        if (candidates == null) throw new ArgumentNullException(nameof(candidates));
        if (options == null) throw new ArgumentNullException(nameof(options));
        var kept = new List<(TemplatePoseTransform Transform, double Score, PointD[] Corners, double Area)>();
        foreach (var c in candidates.Where(c => c.Transform != null && c.Score >= options.MinimumScore).OrderByDescending(c => c.Score))
        {
            if (kept.Count >= options.MaximumMatches) break;
            var corners = Corners(c.Transform);
            double area = Math.Abs(PolygonArea(corners));
            if (kept.Any(k => Overlap(corners, k.Corners) > options.MaximumOverlap * Math.Min(area, k.Area) + 1e-9)) continue;
            kept.Add((c.Transform, c.Score, corners, area));
        }
        return kept.Select(k => (k.Transform, k.Score)).ToArray();
    }

    /// <summary>两个匹配框的重叠面积占较小者的比例，0..1。</summary>
    public static double OverlapRatio(TemplatePoseTransform a, TemplatePoseTransform b)
    {
        var p = Corners(a); var q = Corners(b);
        double smaller = Math.Min(Math.Abs(PolygonArea(p)), Math.Abs(PolygonArea(q)));
        return smaller <= 0 ? 0 : Overlap(p, q) / smaller;
    }

    private static PointD[] Corners(TemplatePoseTransform t) => new[]
    {
        Map(t, 0, 0), Map(t, t.TemplateWidth, 0), Map(t, t.TemplateWidth, t.TemplateHeight), Map(t, 0, t.TemplateHeight)
    };

    private static PointD Map(TemplatePoseTransform t, double x, double y) { var p = t.ToImage(new Coordinate2D(x, y)); return new PointD(p.X, p.Y); }

    // 两个凸多边形的交集面积（Sutherland–Hodgman 裁剪）。
    private static double Overlap(PointD[] subject, PointD[] clip)
    {
        var output = new List<PointD>(subject);
        double orientation = Math.Sign(PolygonArea(clip));
        for (int i = 0; i < clip.Length && output.Count > 0; i++)
        {
            var a = clip[i]; var b = clip[(i + 1) % clip.Length];
            var input = output; output = new List<PointD>();
            for (int j = 0; j < input.Count; j++)
            {
                var p = input[j]; var q = input[(j + 1) % input.Count];
                bool pIn = Side(a, b, p) * orientation >= 0, qIn = Side(a, b, q) * orientation >= 0;
                if (pIn) output.Add(p);
                if (pIn != qIn) output.Add(Intersect(a, b, p, q));
            }
        }
        return output.Count < 3 ? 0 : Math.Abs(PolygonArea(output.ToArray()));
    }

    private static double Side(PointD a, PointD b, PointD p) => (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);

    private static PointD Intersect(PointD a, PointD b, PointD p, PointD q)
    {
        double d1 = Side(a, b, p), d2 = Side(a, b, q), t = d1 / (d1 - d2);
        return new PointD(p.X + t * (q.X - p.X), p.Y + t * (q.Y - p.Y));
    }

    private static double PolygonArea(PointD[] points)
    {
        double sum = 0;
        for (int i = 0; i < points.Length; i++) { var a = points[i]; var b = points[(i + 1) % points.Length]; sum += a.X * b.Y - b.X * a.Y; }
        return sum / 2;
    }
}
