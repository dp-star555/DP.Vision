using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using DP.Vision.Algorithms;

namespace DP.Vision.Tools;

/// <summary>每把卡尺取哪一条边。</summary>
public enum EVisionEdgeChoice
{
    /// <summary>沿扫描方向第一条。</summary>
    [Description("首个")]
    First,
    /// <summary>梯度绝对值最大的一条（边缘对模式为两边梯度绝对值之和最大的一对）。</summary>
    [Description("最强")]
    Strongest,
    /// <summary>沿扫描方向最后一条。</summary>
    [Description("末个")]
    Last
}

/// <summary>
/// 一把卡尺的原图位置：沿 <see cref="Start"/>→<see cref="End"/> 扫描，垂直方向单侧带宽 <see cref="HalfBand"/>。
/// 找圆的卡尺带 <see cref="ArcCenter"/>：采样带是以它为圆心的圆环扇形，<see cref="HalfBand"/> 为期望圆上的单侧弧长。
/// </summary>
/// <param name="Start">扫描起点。</param><param name="End">扫描终点。</param><param name="HalfBand">垂直方向单侧带宽，原图像素。</param>
/// <param name="ArcCenter">圆环扇形卡尺的圆心；直线卡尺为空。</param>
public sealed record VisionCaliperScan(PointD Start, PointD End, double HalfBand, PointD? ArcCenter = null)
{
    /// <summary>采样带外轮廓（原图像素，闭合多边形）；圆环扇形的内外弧按 <paramref name="arcSegments"/> 段折线近似。</summary>
    /// <param name="minimumHalfBand">显示用的最小单侧带宽（太窄时按屏幕最小宽度显示）。</param>
    /// <param name="arcSegments">每条弧的折线段数。</param>
    public IReadOnlyList<PointD> Outline(double minimumHalfBand = 0, int arcSegments = 12)
    {
        double half = Math.Max(HalfBand, minimumHalfBand);
        if (!(ArcCenter is PointD c))
        {
            double dx = End.X - Start.X, dy = End.Y - Start.Y, length = Math.Max(1e-12, Math.Sqrt(dx * dx + dy * dy));
            double nx = -dy / length * half, ny = dx / length * half;
            return new[] { new PointD(Start.X - nx, Start.Y - ny), new PointD(End.X - nx, End.Y - ny), new PointD(End.X + nx, End.Y + ny), new PointD(Start.X + nx, Start.Y + ny) };
        }
        var (angle, halfAngle, startRadius, endRadius) = Sector(half);
        var points = new List<PointD>(2 * arcSegments + 2);
        for (int i = 0; i <= arcSegments; i++) points.Add(Polar(c, startRadius, angle - halfAngle + 2 * halfAngle * i / arcSegments));
        for (int i = arcSegments; i >= 0; i--) points.Add(Polar(c, endRadius, angle - halfAngle + 2 * halfAngle * i / arcSegments));
        return points;
    }

    /// <summary>扇形参数：中心角、单侧张角（按期望圆半径上的弧长 <paramref name="half"/> 换算）、起止半径。</summary>
    internal (double Angle, double HalfAngle, double StartRadius, double EndRadius) Sector(double half)
    {
        var c = ArcCenter ?? throw new InvalidOperationException("不是圆环扇形卡尺。");
        double startRadius = Distance(c, Start), endRadius = Distance(c, End), radius = Math.Max(1e-9, (startRadius + endRadius) / 2);
        var mid = startRadius >= endRadius ? Start : End;
        return (Math.Atan2(mid.Y - c.Y, mid.X - c.X), Math.Min(Math.PI, half / radius), startRadius, endRadius);
    }

    internal static PointD Polar(PointD center, double radius, double angle) => new PointD(center.X + radius * Math.Cos(angle), center.Y + radius * Math.Sin(angle));
    private static double Distance(PointD a, PointD b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}

/// <summary>边缘对模式下一把卡尺选中的边缘对。</summary>
/// <param name="First">第一个边缘。</param><param name="Second">第二个边缘。</param><param name="Width">宽度，原图像素。</param>
public sealed record VisionFoundEdgePair(PointD First, PointD Second, double Width);

/// <summary>找圆时卡尺的径向扫描方向。</summary>
public enum EVisionFindCircleDirection
{
    /// <summary>从圆内向圆外。</summary>
    [Description("由内向外")]
    Outward,
    /// <summary>从圆外向圆内。</summary>
    [Description("由外向内")]
    Inward
}

