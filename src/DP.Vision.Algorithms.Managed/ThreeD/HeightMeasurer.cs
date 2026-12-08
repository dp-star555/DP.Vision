using System;
using System.Collections.Generic;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>
/// 托管高度测量（<c>managed.3d-height-measure</c>）：一次遍历区域收集高度，统计极值、均值、标准差、体积；
/// 中位数用快速选择（O(n)）；平面度为区域点对其自身正交最小二乘平面的有向距离峰谷值。
/// </summary>
public sealed class HeightMeasurer : IHeightMeasurer
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "managed.3d-height-measure";

    /// <inheritdoc/>
    public HeightMeasureResult Measure(VisionHeightMap map, RegionGeometry? region = null, VisionPlane? reference = null, CancellationToken token = default)
    {
        if (map == null) throw new ArgumentNullException(nameof(map));
        if (reference != null && reference.NormalZ < 1e-6) throw new ArgumentException("基准面不能是竖直面。", nameof(reference));
        var heights = new List<double>(); var xyz = new List<float>();
        double sum = 0, sumSq = 0, min = double.MaxValue, max = double.MinValue, above = 0, below = 0;
        PointD lowest = default, highest = default; int rows = 0, lastRow = -1;
        long regionCount = HeightMapRegion.ForEachValid(map, region, (c, r, z) =>
        {
            if (r != lastRow) { lastRow = r; if ((++rows & 63) == 0) token.ThrowIfCancellationRequested(); }
            double x = map.OffsetX + c * map.ScaleX, y = map.OffsetY + r * map.ScaleY;
            double h = reference == null ? z : reference.SignedDistance(x, y, z);
            heights.Add(h); xyz.Add((float)x); xyz.Add((float)y); xyz.Add(z);
            sum += h; sumSq += h * h;
            if (h < min) { min = h; lowest = new PointD(c + .5, r + .5); }
            if (h > max) { max = h; highest = new PointD(c + .5, r + .5); }
            if (h > 0) above += h; else below -= h;
        });
        if (regionCount > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(region));
        int n = heights.Count;
        if (n == 0) return new HeightMeasureResult((int)regionCount, 0, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, 0, 0, default, default, reference != null, map.Unit);
        double mean = sum / n, variance = Math.Max(0, sumSq / n - mean * mean);
        double median = Median(heights.ToArray());
        double flatness = 0;
        var points = xyz.ToArray();
        var own = n >= 3 ? PlaneMath.FitLeastSquares(points) : null;
        if (own != null)
        {
            double fmin = double.MaxValue, fmax = double.MinValue;
            for (int i = 0; i < points.Length; i += 3) { double d = own.SignedDistance(points[i], points[i + 1], points[i + 2]); if (d < fmin) fmin = d; if (d > fmax) fmax = d; }
            flatness = fmax - fmin;
        }
        double cell = map.CellArea;
        return new HeightMeasureResult((int)regionCount, n, min, max, mean, median, Math.Sqrt(variance), flatness, above * cell, below * cell, lowest, highest, reference != null, map.Unit);
    }

    /// <summary>中位数（偶数个取中间两个的平均），原地快速选择。</summary>
    internal static double Median(double[] a)
    {
        int n = a.Length;
        double hi = Select(a, n / 2);
        if ((n & 1) == 1) return hi;
        double lo = double.MinValue; for (int i = 0; i < n / 2; i++) if (a[i] > lo) lo = a[i];
        return (lo + hi) / 2;
    }

    private static double Select(double[] a, int k)
    {
        int left = 0, right = a.Length - 1;
        while (left < right)
        {
            double pivot = a[(left + right) >> 1]; int i = left, j = right;
            while (i <= j)
            {
                while (a[i] < pivot) i++;
                while (a[j] > pivot) j--;
                if (i <= j) { (a[i], a[j]) = (a[j], a[i]); i++; j--; }
            }
            if (k <= j) right = j; else if (k >= i) left = i; else break;
        }
        return a[k];
    }
}
