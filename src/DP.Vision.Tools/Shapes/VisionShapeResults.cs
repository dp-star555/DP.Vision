using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using DP.Vision.Algorithms;

namespace DP.Vision.Tools;

/// <summary>找线结果：拟合直线、各卡尺边缘点及显示图形。</summary>
public sealed class VisionFindLineResult : IVisionGeometryFact, IVisionDisplayFact
{
    internal VisionFindLineResult(RobustLineResult fit, VisionShapeProbe probe, IReadOnlyList<int> inliers) { Fit = fit; Probe = probe; InlierIndices = inliers; }
    /// <summary>参与拟合的计算点在 <see cref="EdgePoints"/> 中的序号（已排除“忽略点数”剔除的点）。</summary>
    public IReadOnlyList<int> InlierIndices { get; }
    /// <summary>鲁棒拟合原始结果。</summary>
    public RobustLineResult Fit { get; }
    internal VisionShapeProbe Probe { get; }
    /// <inheritdoc/>
    public string FrameId => Fit.FrameId;
    /// <summary>带来源的拟合直线，可直接连接距离节点。</summary>
    public VisionLine MeasuredLine => Fit.MeasuredLine;
    /// <summary>直线方向角（度，从原图X轴起顺时针，(-90, 90]）。</summary>
    public double AngleDegrees
    {
        get
        {
            double angle = Math.Atan2(Fit.B.Y - Fit.A.Y, Fit.B.X - Fit.A.X) * 180 / Math.PI;
            return angle > 90 ? angle - 180 : angle <= -90 ? angle + 180 : angle;
        }
    }
    /// <summary>各卡尺找到的边缘点（边缘对模式为中点；未找到的卡尺不在列表中），带来源。</summary>
    public IReadOnlyList<VisionPoint> EdgePoints => Probe.Points(Fit.CoordinateSystem);
    /// <summary>与 <see cref="EdgePoints"/> 同序：真为参与拟合的计算点，假为被忽略的点。</summary>
    public IReadOnlyList<bool> Inliers => Probe.InlierFlags(InlierIndices);
    /// <summary>参与拟合的计算点。</summary>
    public IReadOnlyList<VisionPoint> InlierPoints => Probe.Select(Fit.CoordinateSystem, InlierIndices, inliers: true);
    /// <summary>被忽略的点。</summary>
    public IReadOnlyList<VisionPoint> OutlierPoints => Probe.Select(Fit.CoordinateSystem, InlierIndices, inliers: false);
    /// <summary>各把卡尺的原图位置。</summary>
    public IReadOnlyList<VisionCaliperScan> CaliperScans => Probe.CaliperScans;
    /// <summary>边缘对模式下与 <see cref="EdgePoints"/> 同序的边缘对；单边缘模式为空。</summary>
    public IReadOnlyList<VisionFoundEdgePair> EdgePairs => Probe.Pairs;
    /// <summary>边缘对模式下计算点的平均宽度，原图像素；单边缘模式为空。</summary>
    public double? MeanWidth => Probe.InlierWidths(InlierIndices) is { Count: > 0 } w ? w.Average() : (double?)null;
    /// <summary>边缘对模式下计算点的最小宽度。</summary>
    public double? MinimumWidth => Probe.InlierWidths(InlierIndices) is { Count: > 0 } w ? w.Min() : (double?)null;
    /// <summary>边缘对模式下计算点的最大宽度。</summary>
    public double? MaximumWidth => Probe.InlierWidths(InlierIndices) is { Count: > 0 } w ? w.Max() : (double?)null;
    /// <summary>卡尺数量。</summary>
    public int CaliperCount => Probe.Scans.Count;
    /// <summary>找到边缘的卡尺数。</summary>
    public int FoundCount => Probe.Edges.Count;
    /// <summary>内点数。</summary>
    public int InlierCount => InlierIndices.Count;
    /// <summary>被忽略的点数。</summary>
    public int OutlierCount => FoundCount - InlierCount;
    /// <summary>内点距离RMS，原图像素。</summary>
    public double RmsError => Fit.RmsError;
    /// <inheritdoc/>
    public IReadOnlyList<Geometry> DisplayGeometry => VisionDisplay.Geometries(DisplayItems);
    /// <inheritdoc/>
    [Browsable(false)]
    public IReadOnlyList<VisionDisplayItem> DisplayItems => Probe.DisplayItems(
        VisionDisplayItem.Segment(Fit.A, Fit.B, EVisionDisplayRole.Result, FormattableString.Invariant($"{AngleDegrees:F2}°")), InlierIndices);
    /// <inheritdoc/>
    public string Summary => FormattableString.Invariant(
        $"找线：{FoundCount}/{CaliperCount} 把卡尺找到边缘，计算点 {InlierCount}，忽略点 {OutlierCount}，RMS {RmsError:F3}px，角度 {AngleDegrees:F2}°{WidthNote}{Probe.OutsideNote}");
    private string WidthNote => MeanWidth is { } mean ? FormattableString.Invariant($"，平均宽度 {mean:F3}px（{MinimumWidth:F3}..{MaximumWidth:F3}）") : "";
}

/// <summary>找圆结果：拟合圆、各卡尺边缘点及显示图形。</summary>
public sealed class VisionFindCircleResult : IVisionGeometryFact, IVisionDisplayFact
{
    internal VisionFindCircleResult(RobustCircleResult fit, VisionShapeProbe probe, IReadOnlyList<int> inliers) { Fit = fit; Probe = probe; InlierIndices = inliers; }
    /// <summary>参与拟合的计算点在 <see cref="EdgePoints"/> 中的序号（已排除“忽略点数”剔除的点）。</summary>
    public IReadOnlyList<int> InlierIndices { get; }
    /// <summary>鲁棒拟合原始结果。</summary>
    public RobustCircleResult Fit { get; }
    internal VisionShapeProbe Probe { get; }
    /// <inheritdoc/>
    public string FrameId => Fit.FrameId;
    /// <summary>带来源的圆心，可直接连接几何节点。</summary>
    public VisionPoint MeasuredCenter => Fit.MeasuredCenter;
    /// <summary>半径，原图像素。</summary>
    public double Radius => Fit.Radius;
    /// <summary>直径，原图像素。</summary>
    public double Diameter => Fit.Diameter;
    /// <summary>业务单位半径；未绑定坐标系时为空。</summary>
    public double? LocalRadius => Fit.LocalRadius;
    /// <summary>各卡尺找到的边缘点（边缘对模式为中点；未找到的卡尺不在列表中），带来源。</summary>
    public IReadOnlyList<VisionPoint> EdgePoints => Probe.Points(Fit.CoordinateSystem);
    /// <summary>与 <see cref="EdgePoints"/> 同序：真为参与拟合的计算点，假为被忽略的点。</summary>
    public IReadOnlyList<bool> Inliers => Probe.InlierFlags(InlierIndices);
    /// <summary>参与拟合的计算点。</summary>
    public IReadOnlyList<VisionPoint> InlierPoints => Probe.Select(Fit.CoordinateSystem, InlierIndices, inliers: true);
    /// <summary>被忽略的点。</summary>
    public IReadOnlyList<VisionPoint> OutlierPoints => Probe.Select(Fit.CoordinateSystem, InlierIndices, inliers: false);
    /// <summary>各把卡尺的原图位置。</summary>
    public IReadOnlyList<VisionCaliperScan> CaliperScans => Probe.CaliperScans;
    /// <summary>边缘对模式下与 <see cref="EdgePoints"/> 同序的边缘对；单边缘模式为空。</summary>
    public IReadOnlyList<VisionFoundEdgePair> EdgePairs => Probe.Pairs;
    /// <summary>边缘对模式下计算点的平均宽度（环宽），原图像素；单边缘模式为空。</summary>
    public double? MeanWidth => Probe.InlierWidths(InlierIndices) is { Count: > 0 } w ? w.Average() : (double?)null;
    /// <summary>边缘对模式下计算点的最小宽度。</summary>
    public double? MinimumWidth => Probe.InlierWidths(InlierIndices) is { Count: > 0 } w ? w.Min() : (double?)null;
    /// <summary>边缘对模式下计算点的最大宽度。</summary>
    public double? MaximumWidth => Probe.InlierWidths(InlierIndices) is { Count: > 0 } w ? w.Max() : (double?)null;
    /// <summary>卡尺数量。</summary>
    public int CaliperCount => Probe.Scans.Count;
    /// <summary>找到边缘的卡尺数。</summary>
    public int FoundCount => Probe.Edges.Count;
    /// <summary>内点数。</summary>
    public int InlierCount => InlierIndices.Count;
    /// <summary>被忽略的点数。</summary>
    public int OutlierCount => FoundCount - InlierCount;
    /// <summary>内点径向距离RMS，原图像素。</summary>
    public double RmsError => Fit.RmsError;
    /// <inheritdoc/>
    public IReadOnlyList<Geometry> DisplayGeometry => VisionDisplay.Geometries(DisplayItems);
    /// <inheritdoc/>
    [Browsable(false)]
    public IReadOnlyList<VisionDisplayItem> DisplayItems => Probe.DisplayItems(
        new VisionDisplayItem(new EllipseGeometry(Fit.Center, Fit.Radius, Fit.Radius), EVisionDisplayRole.Result, FormattableString.Invariant($"R {Radius:F3}")), InlierIndices);
    /// <inheritdoc/>
    public string Summary => FormattableString.Invariant(
        $"找圆：{FoundCount}/{CaliperCount} 把卡尺找到边缘，计算点 {InlierCount}，忽略点 {OutlierCount}，半径 {Radius:F3}px，RMS {RmsError:F3}px{WidthNote}{Probe.OutsideNote}");
    private string WidthNote => MeanWidth is { } mean ? FormattableString.Invariant($"，平均宽度 {mean:F3}px（{MinimumWidth:F3}..{MaximumWidth:F3}）") : "";
}

/// <summary>找矩形结果：四条边的找线结果、四个角点、中心、宽高与角度。</summary>
public sealed class VisionFindRectangleResult : IVisionGeometryFact, IVisionDisplayFact
{
    internal VisionFindRectangleResult(IReadOnlyList<VisionFindLineResult> sides, IReadOnlyList<PointD> corners, VisionCoordinateSystem? coordinates)
    {
        Sides = sides; _corners = corners; _coordinates = coordinates;
    }
    private readonly IReadOnlyList<PointD> _corners;
    private readonly VisionCoordinateSystem? _coordinates;
    /// <summary>上、右、下、左四条边的找线结果（各自的拟合直线、边缘点、计算点/忽略点）。</summary>
    public IReadOnlyList<VisionFindLineResult> Sides { get; }
    /// <inheritdoc/>
    public string FrameId => Sides[0].FrameId;
    /// <summary>四条边的拟合直线（上、右、下、左），可直接连接距离、交点等几何节点。</summary>
    public IReadOnlyList<VisionLine> SideLines => Sides.Select(s => s.MeasuredLine).ToArray();
    /// <summary>四个角点：左上、右上、右下、左下（按期望矩形的方向），带来源。</summary>
    public IReadOnlyList<VisionPoint> Corners => _corners.Select(p => new VisionPoint(FrameId, p, _coordinates)).ToArray();
    /// <summary>中心（四个角点的平均），带来源。</summary>
    public VisionPoint RectangleCenter => new VisionPoint(FrameId, Center, _coordinates);
    /// <summary>中心X，原图像素。</summary>
    public double CenterX => Center.X;
    /// <summary>中心Y，原图像素。</summary>
    public double CenterY => Center.Y;
    /// <summary>宽度（上下两边长度的平均），原图像素。</summary>
    public double Width => (Distance(_corners[0], _corners[1]) + Distance(_corners[3], _corners[2])) / 2;
    /// <summary>高度（左右两边长度的平均），原图像素。</summary>
    public double Height => (Distance(_corners[0], _corners[3]) + Distance(_corners[1], _corners[2])) / 2;
    /// <summary>业务单位宽度；未绑定坐标系时为空。</summary>
    public double? LocalWidth => _coordinates is { } c ? Width / c.SimilarityScale : (double?)null;
    /// <summary>业务单位高度；未绑定坐标系时为空。</summary>
    public double? LocalHeight => _coordinates is { } c ? Height / c.SimilarityScale : (double?)null;
    /// <summary>宽度方向角（度，从原图X轴起顺时针，(-180, 180]），取上下两边方向的平均。</summary>
    public double AngleDegrees
    {
        get
        {
            double x = _corners[1].X - _corners[0].X + _corners[2].X - _corners[3].X, y = _corners[1].Y - _corners[0].Y + _corners[2].Y - _corners[3].Y;
            return Math.Atan2(y, x) * 180 / Math.PI;
        }
    }
    /// <summary>四个内角与 90° 的最大偏差（度），反映矩形的垂直度。</summary>
    public double MaximumCornerError => Enumerable.Range(0, 4).Max(i =>
    {
        var (prev, at, next) = (_corners[(i + 3) % 4], _corners[i], _corners[(i + 1) % 4]);
        double ax = prev.X - at.X, ay = prev.Y - at.Y, bx = next.X - at.X, by = next.Y - at.Y;
        double cos = (ax * bx + ay * by) / Math.Max(1e-12, Math.Sqrt(ax * ax + ay * ay) * Math.Sqrt(bx * bx + by * by));
        return Math.Abs(Math.Acos(Math.Max(-1, Math.Min(1, cos))) * 180 / Math.PI - 90);
    });
    /// <summary>卡尺总数（四边合计）。</summary>
    public int CaliperCount => Sides.Sum(s => s.CaliperCount);
    /// <summary>找到边缘的卡尺数。</summary>
    public int FoundCount => Sides.Sum(s => s.FoundCount);
    /// <summary>内点数。</summary>
    public int InlierCount => Sides.Sum(s => s.InlierCount);
    /// <summary>被忽略的点数。</summary>
    public int OutlierCount => Sides.Sum(s => s.OutlierCount);
    /// <summary>四边内点距离RMS的最大值，原图像素。</summary>
    public double RmsError => Sides.Max(s => s.RmsError);
    /// <inheritdoc/>
    public IReadOnlyList<Geometry> DisplayGeometry => VisionDisplay.Geometries(DisplayItems);
    /// <inheritdoc/>
    [Browsable(false)]
    public IReadOnlyList<VisionDisplayItem> DisplayItems
    {
        get
        {
            var items = new List<VisionDisplayItem>
            {
                new VisionDisplayItem(new ContourGeometry(_corners, closed: true), EVisionDisplayRole.Result, FormattableString.Invariant($"{Width:F2}×{Height:F2}")),
                VisionDisplayItem.Point(Center, detail: FormattableString.Invariant($"中心 ({CenterX:F4},{CenterY:F4})；角度 {AngleDegrees:F3}°"))
            };
            // 各边的扫描线、计算点/忽略点与边缘对宽度线；各边的拟合直线已由矩形轮廓表示，不重复画。
            foreach (var side in Sides) items.AddRange(side.DisplayItems.Skip(1));
            for (int i = 0; i < 4; i++)
                items.Add(VisionDisplayItem.Point(_corners[i], detail: FormattableString.Invariant($"{CornerNames[i]}角点 ({_corners[i].X:F4},{_corners[i].Y:F4})")));
            return items;
        }
    }
    /// <inheritdoc/>
    public string Summary => FormattableString.Invariant(
        $"找矩形：{FoundCount}/{CaliperCount} 把卡尺找到边缘，计算点 {InlierCount}，忽略点 {OutlierCount}，宽 {Width:F3}px，高 {Height:F3}px，角度 {AngleDegrees:F3}°，中心 ({CenterX:F3},{CenterY:F3})，最大直角偏差 {MaximumCornerError:F3}°，最大RMS {RmsError:F3}px")
        + string.Concat(Sides.Select(s => s.Probe.OutsideNote).Distinct());
    private static readonly string[] CornerNames = { "左上", "右上", "右下", "左下" };
    /// <summary>四条边的名称，与卡尺、结果中各边的顺序一致（顺时针，图像Y向下）。</summary>
    public static IReadOnlyList<string> SideNames { get; } = Array.AsReadOnly(new[] { "上边", "右边", "下边", "左边" });
    private PointD Center => new PointD(_corners.Average(p => p.X), _corners.Average(p => p.Y));
    private static double Distance(PointD a, PointD b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}

/// <summary>一次卡尺排布的扫描线和各卡尺选中的边缘点。</summary>
internal sealed class VisionShapeProbe(string frameId, IReadOnlyList<(PointD Start, PointD End)> scans, IReadOnlyList<PointD> edges, int outside,
    double halfBand = 0, IReadOnlyList<VisionFoundEdgePair>? pairs = null, PointD? arcCenter = null, int clipped = 0)
{
    public IReadOnlyList<(PointD Start, PointD End)> Scans { get; } = scans;
    public IReadOnlyList<PointD> Edges { get; } = edges;
    public IReadOnlyList<VisionFoundEdgePair> Pairs { get; } = pairs ?? Array.Empty<VisionFoundEdgePair>();
    public IReadOnlyList<VisionCaliperScan> CaliperScans => Scans.Select(s => new VisionCaliperScan(s.Start, s.End, halfBand, arcCenter)).ToArray();
    public IReadOnlyList<bool> InlierFlags(IReadOnlyList<int> inliers)
    {
        var flags = new bool[Edges.Count];
        foreach (var index in inliers) if (index >= 0 && index < flags.Length) flags[index] = true;
        return flags;
    }
    public IReadOnlyList<VisionPoint> Select(VisionCoordinateSystem? coordinates, IReadOnlyList<int> inlierIndices, bool inliers)
    {
        var flags = InlierFlags(inlierIndices);
        return Edges.Where((_, i) => flags[i] == inliers).Select(p => new VisionPoint(frameId, p, coordinates)).ToArray();
    }
    public IReadOnlyList<double> InlierWidths(IReadOnlyList<int> inliers)
    {
        if (Pairs.Count != Edges.Count) return Array.Empty<double>();
        var flags = InlierFlags(inliers);
        return Pairs.Where((_, i) => flags[i]).Select(p => p.Width).ToArray();
    }
    public string OutsideNote => (outside == 0 ? "" : $"；{outside} 把卡尺超出图像未测量")
        + (clipped == 0 ? "" : $"；{clipped} 把卡尺部分超出图像，只在图内部分取点");
    public IReadOnlyList<VisionPoint> Points(VisionCoordinateSystem? coordinates) => Edges.Select(p => new VisionPoint(frameId, p, coordinates)).ToArray();
    // 拟合线/圆为结果，各卡尺扫描线为输入，计算点/忽略点为标记，边缘对模式另画宽度测量线；点击点和宽度线给出坐标与宽度。
    public IReadOnlyList<VisionDisplayItem> DisplayItems(VisionDisplayItem fitted, IReadOnlyList<int> inliers)
    {
        var flags = InlierFlags(inliers);
        var items = new List<VisionDisplayItem> { fitted };
        items.AddRange(Scans.Select(s => VisionDisplayItem.Segment(s.Start, s.End, EVisionDisplayRole.Input)));
        for (int i = 0; i < Pairs.Count; i++)
            items.Add(VisionDisplayItem.Segment(Pairs[i].First, Pairs[i].Second, EVisionDisplayRole.Measurement,
                detail: FormattableString.Invariant($"边缘对宽度 {Pairs[i].Width:F4}px")));
        for (int i = 0; i < Edges.Count; i++)
            items.Add(VisionDisplayItem.Point(Edges[i], flags[i] ? EVisionDisplayRole.Accepted : EVisionDisplayRole.Rejected,
                detail: FormattableString.Invariant($"{(flags[i] ? "计算点" : "忽略点")} ({Edges[i].X:F4},{Edges[i].Y:F4})")
                    + (i < Pairs.Count ? FormattableString.Invariant($"；宽度 {Pairs[i].Width:F4}px") : "")));
        return items;
    }
}

/// <summary>拟合时按残差剔除指定数量的点（对应 VisionPro 找线/找圆的“忽略点数”）。</summary>
public static class VisionFitIgnoring
{
    /// <summary>
    /// 带“忽略点数”的拟合：先用全部点拟合，剔除到拟合结果残差最大的一个点后重新拟合，重复 <paramref name="ignore"/> 次；
    /// 最后一次拟合的内点（换算回原始序号）为计算点，其余（被剔除的与拟合判为外点的）为忽略点。
    /// </summary>
    /// <param name="points">全部拟合点。</param><param name="ignore">剔除点数。</param><param name="minimumInliers">剔除后至少保留的点数。</param>
    /// <param name="fit">拟合函数。</param><param name="inliers">取拟合结果的内点序号（相对传入点）。</param><param name="residual">点到拟合结果的残差。</param>
    public static (TFit Fit, IReadOnlyList<int> Inliers) FitIgnoring<TFit>(IReadOnlyList<PointD> points, int ignore, int minimumInliers,
        Func<IReadOnlyList<PointD>, TFit> fit, Func<TFit, IReadOnlyList<int>> inliers, Func<TFit, PointD, double> residual)
    {
        var kept = Enumerable.Range(0, points.Count).ToList();
        for (int k = 0; k < ignore && kept.Count - 1 >= minimumInliers; k++)
        {
            var current = fit(kept.Select(i => points[i]).ToArray());
            int worst = kept[0];
            foreach (int i in kept) if (residual(current, points[i]) > residual(current, points[worst])) worst = i;
            kept.Remove(worst);
        }
        var final = fit(kept.Select(i => points[i]).ToArray());
        return (final, inliers(final).Select(i => kept[i]).OrderBy(i => i).ToArray());
    }

    /// <summary>点到过 A、B 的直线的距离。</summary>
    /// <param name="a">直线上一点。</param><param name="b">直线上另一点。</param><param name="p">待测点。</param>
    public static double LineDistance(PointD a, PointD b, PointD p)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, length = Math.Sqrt(dx * dx + dy * dy);
        return length < 1e-12 ? Math.Sqrt((p.X - a.X) * (p.X - a.X) + (p.Y - a.Y) * (p.Y - a.Y)) : Math.Abs((p.X - a.X) * dy - (p.Y - a.Y) * dx) / length;
    }

}

/// <summary>直线卡尺采样带与图像可采样区域（像素中心范围）的交集。</summary>
public static class VisionLineScanClip
{
    /// <summary>
    /// 沿起点→终点的距离区间 [from, to]：区间内每个位置的整条垂直采样带（±<paramref name="halfBand"/>）都落在
    /// [0.5, 宽-0.5]×[0.5, 高-0.5] 内；没有这样的位置时返回 null。
    /// </summary>
    /// <param name="info">图像尺寸。</param><param name="start">扫描起点。</param><param name="end">扫描终点。</param>
    /// <param name="halfBand">垂直单侧带宽，原图像素。</param><returns>图内距离区间；完全在图外时为 null。</returns>
    public static (double From, double To)? Inside(ImageInfo info, PointD start, PointD end, double halfBand)
    {
        double dx = end.X - start.X, dy = end.Y - start.Y, length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 1e-12) return null;
        double ux = dx / length, uy = dy / length, nx = -uy * halfBand, ny = ux * halfBand;
        double from = 0, to = length;
        // 采样带两条边线 q(t) = q0 + u·t，每个坐标约束给出一个 t 区间，取交集。
        foreach (var (ox, oy) in new[] { (nx, ny), (-nx, -ny) })
        {
            Limit(start.X + ox, ux, .5, info.Width - .5);
            Limit(start.Y + oy, uy, .5, info.Height - .5);
        }
        return to >= from ? (from, to) : null;

        void Limit(double origin, double direction, double minimum, double maximum)
        {
            if (Math.Abs(direction) < 1e-12)
            {
                if (origin < minimum || origin > maximum) to = -1;
                return;
            }
            double a = (minimum - origin) / direction, b = (maximum - origin) / direction;
            from = Math.Max(from, Math.Min(a, b));
            to = Math.Min(to, Math.Max(a, b));
        }
    }
}

/// <summary>
/// 找圆用的圆环扇形卡尺：沿半径从起点到终点按 1px 取剖面，每点沿圆弧方向取 2×半宽+1 个双线性采样求平均
/// （采样间隔按期望圆上的弧长换算成固定张角，扇形外侧采样更疏），再按与直线卡尺相同的梯度峰值规则找边缘。
/// </summary>
public static class VisionSectorCaliper
{
    /// <summary>测量一把圆环扇形卡尺。</summary>
    /// <param name="frame">Gray8 输入帧。</param><param name="scan">带圆心的卡尺位置。</param>
    /// <param name="halfWidth">圆弧方向单侧采样点数。</param><param name="bandSampleStep">期望圆上的圆弧方向采样间隔，原图像素。</param>
    /// <param name="minimumGradient">最小绝对梯度。</param><param name="polarity">沿扫描方向的极性。</param>
    /// <param name="minimumSeparation">边缘最小间距。</param><param name="token">取消。</param>
    /// <returns>按距扫描起点距离排序的边缘。</returns>
    public static IReadOnlyList<VisionCaliperEdge> Measure(ImageFrame frame, VisionCaliperScan scan, int halfWidth, double bandSampleStep,
        double minimumGradient, ECaliperPolarity polarity, double minimumSeparation, CancellationToken token = default) =>
        Measure(frame, scan, halfWidth, bandSampleStep, minimumGradient, polarity, minimumSeparation, out _, token);

    /// <summary>
    /// 测量一把圆环扇形卡尺；扇形部分超出图像时，只保留其梯度计算所用剖面点的整段弧都在图内的边缘。
    /// </summary>
    /// <param name="frame">Gray8 输入帧。</param><param name="scan">带圆心的卡尺位置。</param>
    /// <param name="halfWidth">圆弧方向单侧采样点数。</param><param name="bandSampleStep">期望圆上的圆弧方向采样间隔，原图像素。</param>
    /// <param name="minimumGradient">最小绝对梯度。</param><param name="polarity">沿扫描方向的极性。</param>
    /// <param name="minimumSeparation">边缘最小间距。</param>
    /// <param name="measured">图内可用的剖面长度足以找边缘（至少 5 个连续剖面点）时为 true。</param><param name="token">取消。</param>
    /// <returns>按距扫描起点距离排序的边缘。</returns>
    public static IReadOnlyList<VisionCaliperEdge> Measure(ImageFrame frame, VisionCaliperScan scan, int halfWidth, double bandSampleStep,
        double minimumGradient, ECaliperPolarity polarity, double minimumSeparation, out bool measured, CancellationToken token = default)
    {
        var center = scan.ArcCenter ?? throw new ArgumentException("不是圆环扇形卡尺。", nameof(scan));
        using var sampler = new GraySampler(frame);
        var (angle, halfAngle, startRadius, endRadius) = scan.Sector(halfWidth * bandSampleStep);
        double length = Math.Abs(endRadius - startRadius), sign = Math.Sign(endRadius - startRadius);
        double angleStep = halfWidth == 0 ? 0 : halfAngle / halfWidth;
        int count = (int)Math.Ceiling(length) + 1; double step = length / (count - 1);
        var profile = new double[count];
        var valid = new bool[count];
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            double radius = startRadius + sign * i * step;
            valid[i] = true;
            for (int b = -halfWidth; b <= halfWidth; b++)
            {
                var p = VisionCaliperScan.Polar(center, radius, angle + b * angleStep);
                valid[i] &= sampler.Inside(p);
                profile[i] += sampler.Sample(p.X, p.Y);
            }
            profile[i] /= halfWidth * 2 + 1;
        }
        // 边缘在剖面点 i 处由 i-2..i+2 的剖面值求得；这几个点的整段弧都在图内时才可信（图外采样被钳到边缘像素）。
        int run = 0, longest = 0;
        foreach (bool inside in valid) longest = Math.Max(longest, run = inside ? run + 1 : 0);
        measured = longest >= 5;
        if (!measured) return Array.Empty<VisionCaliperEdge>();
        bool Usable(double distance)
        {
            int i = (int)Math.Round(distance / step);
            for (int k = Math.Max(0, i - 2); k <= Math.Min(count - 1, i + 2); k++) if (!valid[k]) return false;
            return true;
        }
        return CaliperProfile.FindEdges(profile, step, minimumGradient, polarity, minimumSeparation, token)
            .Where(e => Usable(e.Distance))
            .Select(e => new VisionCaliperEdge(VisionCaliperScan.Polar(center, startRadius + sign * e.Distance, angle), e.Distance, e.Gradient, null))
            .ToArray();
    }
}

