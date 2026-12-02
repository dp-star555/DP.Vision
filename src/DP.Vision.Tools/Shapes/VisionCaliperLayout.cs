using System;
using System.Collections.Generic;
using System.Linq;

namespace DP.Vision.Tools;

/// <summary>
/// 按搜索区域在原图上排布卡尺。所有参数都是原图像素和弧度（顺时针为正，图像 Y 向下）；
/// 绑定坐标系时由调用方先把搜索区域换算到原图。
/// </summary>
public static class VisionCaliperLayout
{
    /// <summary>找线：卡尺沿矩形宽度方向均匀排布，沿高度方向扫描。</summary>
    /// <param name="center">矩形中心。</param><param name="width">宽度。</param><param name="height">高度（扫描长度）。</param>
    /// <param name="angle">宽度方向角，弧度。</param><param name="count">卡尺数量。</param>
    /// <param name="reverse">反向扫描（沿高度方向从下到上）。</param><param name="halfBand">单侧带宽。</param>
    /// <returns>卡尺。</returns>
    public static IReadOnlyList<VisionCaliperScan> Line(PointD center, double width, double height, double angle, int count, bool reverse, double halfBand)
    {
        Check(count);
        double half = height / 2, sign = reverse ? -1 : 1;
        double ux = Math.Cos(angle), uy = Math.Sin(angle), vx = -uy * sign, vy = ux * sign;
        return Enumerable.Range(0, count).Select(i =>
        {
            double t = -width / 2 + width * (i + .5) / count;
            double px = center.X + t * ux, py = center.Y + t * uy;
            return new VisionCaliperScan(new PointD(px - half * vx, py - half * vy), new PointD(px + half * vx, py + half * vy), halfBand);
        }).ToArray();
    }

    /// <summary>找圆：卡尺沿期望圆周排布，沿半径方向扫描；整圆时均匀分布不重复端点，圆弧时落在各等分段中点。</summary>
    /// <param name="center">期望圆心。</param><param name="radius">期望半径。</param><param name="searchLength">径向扫描长度，内外各一半。</param>
    /// <param name="direction">由内向外或由外向内。</param><param name="startAngleDegrees">起始角，度。</param>
    /// <param name="sweepDegrees">扫描角度，绝对值 (0, 360]。</param><param name="rotation">额外旋转（坐标系转角），弧度。</param>
    /// <param name="count">卡尺数量。</param><param name="halfBand">期望圆上的单侧弧长。</param>
    /// <returns>带圆心的圆环扇形卡尺。</returns>
    public static IReadOnlyList<VisionCaliperScan> Circle(PointD center, double radius, double searchLength, EVisionFindCircleDirection direction,
        double startAngleDegrees, double sweepDegrees, double rotation, int count, double halfBand)
    {
        Check(count);
        if (!(radius > 0) || !(searchLength > 0) || radius - searchLength / 2 < 0) throw new ArgumentException("搜索长度的一半不能超过期望圆半径。");
        if (Math.Abs(sweepDegrees) < 1e-9 || Math.Abs(sweepDegrees) > 360) throw new ArgumentException("扫描角度绝对值必须在 (0, 360] 内。");
        double half = searchLength / 2;
        double inner = direction == EVisionFindCircleDirection.Outward ? radius - half : radius + half;
        double outer = direction == EVisionFindCircleDirection.Outward ? radius + half : radius - half;
        bool full = Math.Abs(Math.Abs(sweepDegrees) - 360) < 1e-9;
        return Enumerable.Range(0, count).Select(i =>
        {
            double fraction = full ? (double)i / count : (i + .5) / count;
            double angle = (startAngleDegrees + sweepDegrees * fraction) * Math.PI / 180 + rotation, dx = Math.Cos(angle), dy = Math.Sin(angle);
            return new VisionCaliperScan(new PointD(center.X + inner * dx, center.Y + inner * dy), new PointD(center.X + outer * dx, center.Y + outer * dy), halfBand, center);
        }).ToArray();
    }

    /// <summary>找矩形：上、右、下、左四条边各排布 <paramref name="count"/> 把垂直于边的卡尺，落在各等分段中点，不压角。</summary>
    /// <param name="center">期望矩形中心。</param><param name="width">宽度。</param><param name="height">高度。</param>
    /// <param name="angle">宽度方向角，弧度。</param><param name="searchLength">垂直于边的扫描长度，内外各一半。</param>
    /// <param name="direction">由内向外或由外向内。</param><param name="count">每条边的卡尺数量。</param><param name="halfBand">单侧带宽。</param>
    /// <returns>四条边各自的卡尺。</returns>
    public static IReadOnlyList<IReadOnlyList<VisionCaliperScan>> Rectangle(PointD center, double width, double height, double angle, double searchLength,
        EVisionFindCircleDirection direction, int count, double halfBand)
    {
        Check(count);
        if (!(searchLength > 0) || searchLength >= Math.Min(width, height)) throw new ArgumentException("搜索长度必须小于期望矩形的短边，否则对边的卡尺会互相越过。");
        double halfWidth = width / 2, halfHeight = height / 2, half = searchLength / 2;
        double sign = direction == EVisionFindCircleDirection.Outward ? 1 : -1;
        var u = (X: Math.Cos(angle), Y: Math.Sin(angle)); var v = (X: -u.Y, Y: u.X);
        var sides = new[]
        {
            (Middle: Offset(center, v, -halfHeight), Along: u, Out: (X: -v.X, Y: -v.Y), Length: 2 * halfWidth),
            (Middle: Offset(center, u, halfWidth), Along: v, Out: u, Length: 2 * halfHeight),
            (Middle: Offset(center, v, halfHeight), Along: (X: -u.X, Y: -u.Y), Out: v, Length: 2 * halfWidth),
            (Middle: Offset(center, u, -halfWidth), Along: (X: -v.X, Y: -v.Y), Out: (X: -u.X, Y: -u.Y), Length: 2 * halfHeight)
        };
        return sides.Select(side => (IReadOnlyList<VisionCaliperScan>)Enumerable.Range(0, count).Select(i =>
        {
            var at = Offset(side.Middle, side.Along, -side.Length / 2 + side.Length * (i + .5) / count);
            return new VisionCaliperScan(Offset(at, side.Out, -sign * half), Offset(at, side.Out, sign * half), halfBand);
        }).ToArray()).ToArray();

        static PointD Offset(PointD point, (double X, double Y) direction, double distance) => new PointD(point.X + direction.X * distance, point.Y + direction.Y * distance);
    }

    private static void Check(int count)
    {
        if (count < 3 || count > 256) throw new ArgumentException("卡尺数量必须为3..256。", nameof(count));
    }
}
