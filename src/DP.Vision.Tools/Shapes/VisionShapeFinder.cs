using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using DP.Vision.Algorithms;

namespace DP.Vision.Tools;

/// <summary>
/// 找线、找圆、找矩形工具：按给定卡尺逐把取边缘点（直线卡尺调用注入的 <see cref="ICaliperMeasurer"/>，圆环扇形卡尺用
/// <see cref="VisionSectorCaliper"/>），部分超出图像的卡尺只测图内部分，再带“忽略点数”鲁棒拟合。
/// 所用算子由调用方注入，任何引擎都可以；结果保留原图坐标，绑定坐标系时附带定位来源。
/// </summary>
public sealed class VisionShapeFinder
{
    private readonly ICaliperMeasurer _caliper;
    private readonly IRobustLineFitter? _lineFitter;
    private readonly IRobustCircleFitter? _circleFitter;

    /// <summary>创建工具。</summary>
    /// <param name="caliper">直线卡尺算子。</param><param name="lineFitter">找线、找矩形所需的直线拟合算子。</param>
    /// <param name="circleFitter">找圆所需的圆拟合算子。</param>
    public VisionShapeFinder(ICaliperMeasurer caliper, IRobustLineFitter? lineFitter = null, IRobustCircleFitter? circleFitter = null)
    {
        _caliper = caliper ?? throw new ArgumentNullException(nameof(caliper));
        _lineFitter = lineFitter; _circleFitter = circleFitter;
    }

    /// <summary>找线。</summary>
    /// <param name="frame">Gray8 输入帧。</param><param name="scans">卡尺（见 <see cref="VisionCaliperLayout.Line"/>）。</param>
    /// <param name="probe">取点参数。</param><param name="fit">拟合参数。</param><param name="coordinates">本帧坐标系；结果附带定位来源。</param>
    /// <param name="token">取消。</param><param name="failure">点数不足时的错误前缀。</param>
    /// <returns>找线结果。</returns>
    public VisionFindLineResult FindLine(ImageFrame frame, IReadOnlyList<VisionCaliperScan> scans, VisionCaliperProbeOptions probe, VisionShapeFitOptions fit,
        VisionCoordinateSystem? coordinates = null, CancellationToken token = default, string failure = "找线失败")
    {
        var fitter = _lineFitter ?? throw new InvalidOperationException("找线需要直线拟合算子。");
        var found = Probe(frame, scans, probe, token);
        if (found.Edges.Count < fit.MinimumInliers)
            throw new InvalidOperationException($"{failure}：只有 {found.Edges.Count} 把卡尺找到边缘，至少需要 {fit.MinimumInliers} 个点。");
        var (line, inliers) = VisionFitIgnoring.FitIgnoring(found.Edges, fit.IgnoreCount, fit.MinimumInliers,
            points => fitter.Fit(frame.FrameId, points, fit.DistanceThreshold, fit.Iterations, fit.MinimumInliers, token),
            result => result.InlierIndices, (result, p) => VisionFitIgnoring.LineDistance(result.A, result.B, p));
        if (coordinates != null) line = line.InCoordinates(coordinates);
        return new VisionFindLineResult(line, found, inliers);
    }

    /// <summary>找圆。</summary>
    /// <param name="frame">Gray8 输入帧。</param><param name="scans">带圆心的卡尺（见 <see cref="VisionCaliperLayout.Circle"/>）。</param>
    /// <param name="probe">取点参数。</param><param name="fit">拟合参数。</param><param name="coordinates">本帧坐标系。</param>
    /// <param name="token">取消。</param><returns>找圆结果。</returns>
    public VisionFindCircleResult FindCircle(ImageFrame frame, IReadOnlyList<VisionCaliperScan> scans, VisionCaliperProbeOptions probe, VisionShapeFitOptions fit,
        VisionCoordinateSystem? coordinates = null, CancellationToken token = default)
    {
        var fitter = _circleFitter ?? throw new InvalidOperationException("找圆需要圆拟合算子。");
        var found = Probe(frame, scans, probe, token);
        if (found.Edges.Count < fit.MinimumInliers)
            throw new InvalidOperationException($"找圆失败：只有 {found.Edges.Count} 把卡尺找到边缘，至少需要 {fit.MinimumInliers} 个点。");
        var (circle, inliers) = VisionFitIgnoring.FitIgnoring(found.Edges, fit.IgnoreCount, fit.MinimumInliers,
            points => fitter.Fit(frame.FrameId, points, fit.DistanceThreshold, fit.Iterations, fit.MinimumInliers, token),
            result => result.InlierIndices,
            (result, p) => Math.Abs(Math.Sqrt((p.X - result.Center.X) * (p.X - result.Center.X) + (p.Y - result.Center.Y) * (p.Y - result.Center.Y)) - result.Radius));
        if (coordinates != null) circle = circle.InCoordinates(coordinates);
        return new VisionFindCircleResult(circle, found, inliers);
    }

    /// <summary>找矩形：四条边各自找线，相邻边求交得到角点。</summary>
    /// <param name="frame">Gray8 输入帧。</param><param name="sides">上、右、下、左四条边的卡尺（见 <see cref="VisionCaliperLayout.Rectangle"/>）。</param>
    /// <param name="probe">取点参数。</param><param name="fit">拟合参数。</param><param name="coordinates">本帧坐标系。</param>
    /// <param name="token">取消。</param><returns>找矩形结果。</returns>
    public VisionFindRectangleResult FindRectangle(ImageFrame frame, IReadOnlyList<IReadOnlyList<VisionCaliperScan>> sides, VisionCaliperProbeOptions probe,
        VisionShapeFitOptions fit, VisionCoordinateSystem? coordinates = null, CancellationToken token = default)
    {
        if (sides == null || sides.Count != 4) throw new ArgumentException("找矩形需要上、右、下、左四条边的卡尺。", nameof(sides));
        var lines = new VisionFindLineResult[4];
        for (int side = 0; side < 4; side++)
            lines[side] = FindLine(frame, sides[side], probe, fit, coordinates, token, $"找矩形失败：{VisionFindRectangleResult.SideNames[side]}");
        // 角点：左上 = 左∩上，右上 = 上∩右，右下 = 右∩下，左下 = 下∩左。
        var corners = new[] { Corner(lines[3], lines[0], "左上"), Corner(lines[0], lines[1], "右上"), Corner(lines[1], lines[2], "右下"), Corner(lines[2], lines[3], "左下") };
        return new VisionFindRectangleResult(lines, corners, coordinates);
    }

    /// <summary>逐把卡尺取边缘点；部分超出图像的卡尺只测图内部分，图内部分不足时跳过并计数。</summary>
    internal VisionShapeProbe Probe(ImageFrame frame, IReadOnlyList<VisionCaliperScan> scans, VisionCaliperProbeOptions options, CancellationToken token)
    {
        if (frame == null) throw new ArgumentNullException(nameof(frame));
        if (scans == null) throw new ArgumentNullException(nameof(scans));
        if (options == null) throw new ArgumentNullException(nameof(options));
        var info = frame.Image.Info;
        var edges = new List<PointD>(); var pairs = new List<VisionFoundEdgePair>(); int outside = 0, clipped = 0;
        bool pairMode = options.EdgeMode == EVisionCaliperEdgeMode.Pair;
        // 边缘对模式需要两种极性的边缘，配对时再按“边缘极性”判断第一个边缘。
        var polarity = pairMode ? ECaliperPolarity.Any : options.Polarity;
        foreach (var scan in scans)
        {
            token.ThrowIfCancellationRequested();
            var (start, end) = (scan.Start, scan.End);
            double length = Math.Sqrt((end.X - start.X) * (end.X - start.X) + (end.Y - start.Y) * (end.Y - start.Y));
            if (length < 4) throw new InvalidOperationException("卡尺扫描长度换算到原图不足4像素，请加大搜索范围。");
            bool inside = scan.Outline().All(p => p.X >= .5 && p.Y >= .5 && p.X <= info.Width - .5 && p.Y <= info.Height - .5);
            IReadOnlyList<VisionCaliperEdge> found;
            if (scan.ArcCenter != null)
            {
                // 找圆：圆环扇形采样带，沿半径扫描、沿圆弧方向求平均；部分超出图像时只在整段弧都在图内的半径范围内取边缘。
                found = VisionSectorCaliper.Measure(frame, scan, options.HalfWidth, options.BandSampleStep, options.MinimumGradient, polarity,
                    options.MinimumSeparation, out bool measured, token);
                if (!measured) { outside++; continue; }
            }
            else
            {
                // 部分超出图像时截取采样带完全在图内的一段（带宽不变），距离仍从原起点计。
                (double From, double To)? span = inside ? (0d, length) : VisionLineScanClip.Inside(info, start, end, scan.HalfBand);
                if (!(span is { } clip) || clip.To - clip.From < 4) { outside++; continue; }
                // 端点向内收一点，避免浮点舍入让采样带角点恰好落在可采样范围之外。
                double from = inside ? 0 : clip.From + 1e-6, to = inside ? length : clip.To - 1e-6;
                double ux = (end.X - start.X) / length, uy = (end.Y - start.Y) / length;
                var caliper = new CaliperOptions(new PointD(start.X + ux * from, start.Y + uy * from), new PointD(start.X + ux * to, start.Y + uy * to),
                    options.HalfWidth, options.MinimumGradient, polarity, options.MinimumSeparation, options.BandSampleStep);
                found = VisionCaliperMeasurement.FromLine(_caliper.Measure(frame, caliper, token)).Edges;
                if (from > 0) found = found.Select(e => new VisionCaliperEdge(e.Position, e.Distance + from, e.Gradient, e.AngleDegrees)).ToArray();
            }

            if (!inside) clipped++;
            if (!pairMode)
            {
                if (Pick(found, options.EdgeChoice) is { } edge) edges.Add(edge.Position);
                continue;
            }

            if (PickPair(found, options.Polarity, options.MinimumPairWidth, options.MaximumPairWidth, options.EdgeChoice) is { } pair)
            {
                edges.Add(new PointD((pair.First.Position.X + pair.Second.Position.X) / 2, (pair.First.Position.Y + pair.Second.Position.Y) / 2));
                pairs.Add(new VisionFoundEdgePair(pair.First.Position, pair.Second.Position, pair.Second.Distance - pair.First.Distance));
            }
        }

        return new VisionShapeProbe(frame.FrameId, scans.Select(s => (s.Start, s.End)).ToArray(), edges, outside, options.HalfBand,
            pairMode ? pairs : null, scans.Count > 0 ? scans[0].ArcCenter : null, clipped);
    }

    private static VisionCaliperEdge? Pick(IReadOnlyList<VisionCaliperEdge> edges, EVisionEdgeChoice choice)
    {
        if (edges.Count == 0) return null;
        var best = edges[0];
        foreach (var edge in edges)
        {
            bool better = choice switch
            {
                EVisionEdgeChoice.First => edge.Distance < best.Distance,
                EVisionEdgeChoice.Last => edge.Distance > best.Distance,
                _ => Math.Abs(edge.Gradient) > Math.Abs(best.Gradient),
            };
            if (better) best = edge;
        }

        return best;
    }

    // 边缘对：同一套配对规则，再按边缘选择取首个/末个/两边梯度之和最强的一对。
    private static (VisionCaliperEdge First, VisionCaliperEdge Second)? PickPair(IReadOnlyList<VisionCaliperEdge> edges, ECaliperPolarity polarity, double minimum, double maximum,
        EVisionEdgeChoice choice)
    {
        var sorted = edges.OrderBy(e => e.Distance).ToArray();
        var pairs = VisionEdgePairing.Pair(sorted.Select(e => e.Distance).ToArray(), sorted.Select(e => e.Gradient).ToArray(), polarity, minimum, maximum)
            .Select(p => (First: sorted[p.First], Second: sorted[p.Second])).ToArray();
        if (pairs.Length == 0) return null;
        if (choice == EVisionEdgeChoice.First) return pairs[0];
        if (choice == EVisionEdgeChoice.Last) return pairs[pairs.Length - 1];
        var best = pairs[0];
        foreach (var p in pairs)
            if (Math.Abs(p.First.Gradient) + Math.Abs(p.Second.Gradient) > Math.Abs(best.First.Gradient) + Math.Abs(best.Second.Gradient)) best = p;
        return best;
    }

    private static PointD Corner(VisionFindLineResult a, VisionFindLineResult b, string name)
    {
        var (p, q, r, t) = (a.Fit.A, a.Fit.B, b.Fit.A, b.Fit.B);
        double ux = q.X - p.X, uy = q.Y - p.Y, vx = t.X - r.X, vy = t.Y - r.Y;
        double cross = ux * vy - uy * vx, norms = Math.Sqrt(ux * ux + uy * uy) * Math.Sqrt(vx * vx + vy * vy);
        // 相邻两边夹角小于约 6° 时交点极不稳定，按失败处理而不输出远处的角点。
        if (norms < 1e-12 || Math.Abs(cross) / norms < .1)
            throw new InvalidOperationException($"找矩形失败：{name}角处的两条边接近平行，无法求角点；请检查搜索范围是否压在同一条边上。");
        double s = ((r.X - p.X) * vy - (r.Y - p.Y) * vx) / cross;
        return new PointD(p.X + s * ux, p.Y + s * uy);
    }
}
