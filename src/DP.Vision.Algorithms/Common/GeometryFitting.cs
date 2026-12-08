using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>
/// 与领域无关的几何最小二乘基础件：测量（边缘圆）和标定（旋转中心、仿射）都在这里拟合，
/// 两个域互不引用。中心化和尺度归一降低大坐标偏移的影响。
/// </summary>
public static class GeometryFitting
{
    /// <summary>代数（Kåsa）最小二乘圆心；短弧或噪声下的精度由调用方按实测验收。</summary>
    /// <param name="points">至少三个非共线点。</param>
    /// <param name="token">协作取消令牌。</param>
    /// <returns>同一坐标系中的圆心。</returns>
    /// <exception cref="ArgumentException">少于三个点。</exception>
    /// <exception cref="InvalidOperationException">点退化、共线或数值范围过大。</exception>
    public static Coordinate2D FitCircleCenter(IReadOnlyList<Coordinate2D> points, CancellationToken token = default)
    {
        if (points == null) throw new ArgumentNullException(nameof(points));
        token.ThrowIfCancellationRequested();
        var copy = points.ToArray();
        if (copy.Length < 3) throw new ArgumentException("圆拟合至少需要三个点。", nameof(points));
        double mx = copy.Average(p => p.X), my = copy.Average(p => p.Y);
        double scale = copy.Max(p => Math.Max(Math.Abs(p.X - mx), Math.Abs(p.Y - my)));
        if (scale == 0 || double.IsInfinity(scale)) throw new InvalidOperationException("圆拟合的点退化或数值范围过大。");
        var local = copy.Select(p => new Coordinate2D((p.X - mx) / scale, (p.Y - my) / scale)).ToArray();
        var rhs = local.Select(p => p.X * p.X + p.Y * p.Y).ToArray();
        var coefficients = FitPlane(local, rhs, token);
        return new Coordinate2D(mx + coefficients[0] * scale / 2, my + coefficients[1] * scale / 2);
    }

    /// <summary>最小二乘平面 <c>v = a·x + b·y + c</c>。</summary>
    /// <param name="points">至少三个非共线点。</param>
    /// <param name="values">与点一一对应的值。</param>
    /// <param name="token">协作取消令牌。</param>
    /// <returns><c>{ a, b, c }</c>。</returns>
    /// <exception cref="InvalidOperationException">点共线、退化或数值范围过大。</exception>
    public static double[] FitPlane(IReadOnlyList<Coordinate2D> points, IReadOnlyList<double> values, CancellationToken token = default)
    {
        if (points == null) throw new ArgumentNullException(nameof(points));
        if (values == null) throw new ArgumentNullException(nameof(values));
        if (points.Count != values.Count) throw new ArgumentException("点数与值数必须相同。", nameof(values));
        if (points.Count < 3) throw new ArgumentException("平面拟合至少需要三个点。", nameof(points));
        double mx = points.Average(p => p.X), my = points.Average(p => p.Y), mv = values.Average();
        double sx = points.Max(p => Math.Abs(p.X - mx)), sy = points.Max(p => Math.Abs(p.Y - my));
        if (sx == 0 || sy == 0 || double.IsInfinity(sx) || double.IsInfinity(sy))
            throw new InvalidOperationException("拟合点退化或数值范围过大。");
        double xx = 0, xy = 0, yy = 0, xv = 0, yv = 0;
        for (int i = 0; i < points.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            double x = (points[i].X - mx) / sx, y = (points[i].Y - my) / sy, v = values[i] - mv;
            xx += x * x; xy += x * y; yy += y * y; xv += x * v; yv += y * v;
        }
        double determinant = xx * yy - xy * xy;
        if (double.IsNaN(determinant) || determinant <= 1e-12 * xx * yy)
            throw new InvalidOperationException("拟合点共线或接近共线，无法稳定求解。");
        double a = (xv * yy - yv * xy) / determinant / sx;
        double b = (yv * xx - xv * xy) / determinant / sy;
        return new[] { a, b, mv - a * mx - b * my };
    }
}
