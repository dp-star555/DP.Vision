using System;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>
/// 托管高度测量（<c>managed.3d-height-measure</c>）：一次遍历区域（直接按游程扫描行，不逐点回调）收集高度，统计极值、均值、标准差、体积；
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
        var all = map.ToHeightArray();
        long regionCount = 0;
        if (region != null)
        {
            foreach (var run in region.Runs)
            {
                if (run.Row < 0 || run.Row >= map.Height || run.Start < 0 || run.EndExclusive > map.Width) throw new ArgumentOutOfRangeException(nameof(region), "区域越出高度图。");
                regionCount += run.EndExclusive - run.Start;
            }
        }
        else regionCount = (long)map.Width * map.Height;
        if (regionCount > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(region));
        var heights = new double[regionCount];
        var acc = new Accumulator { Min = double.MaxValue, Max = double.MinValue, LowIndex = -1, HighIndex = -1 };
        if (region == null) { for (int r = 0; r < map.Height; r++) { if ((r & 63) == 0) token.ThrowIfCancellationRequested(); Visit(map, all, reference, heights, r, 0, map.Width, ref acc); } }
        else { int i = 0; foreach (var run in region.Runs) { if ((++i & 1023) == 0) token.ThrowIfCancellationRequested(); Visit(map, all, reference, heights, run.Row, run.Start, run.EndExclusive, ref acc); } }
        int n = acc.Count; double sum = acc.Sum, min = acc.Min, max = acc.Max, above = acc.Above, below = acc.Below; int lowIndex = acc.LowIndex, highIndex = acc.HighIndex;
        if (n == 0) return new HeightMeasureResult((int)regionCount, 0, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, 0, 0, default, default, reference != null, map.Unit);
        double mean = sum / n, sq = 0;
        for (int i = 0; i < n; i++) { double d = heights[i] - mean; sq += d * d; }
        Array.Resize(ref heights, n);
        double median = Median(heights);
        double flatness = 0;
        var own = PlaneMath.FromSums(n, map.OffsetX, map.OffsetY, acc.OriginZ, acc.X, acc.Y, acc.Z, acc.XX, acc.XY, acc.XZ, acc.YY, acc.YZ, acc.ZZ);
        if (own != null)
        {
            // 第二遍只为求平面度的峰谷：按游程重扫有效点。
            double fmin = double.MaxValue, fmax = double.MinValue;
            void Scan(int row, int start, int end)
            {
                double y = map.OffsetY + row * map.ScaleY, b = own.NormalY * y - own.Distance;
                for (int c = start, k = row * map.Width + start; c < end; c++, k++)
                {
                    float z = all[k]; if (float.IsNaN(z) || float.IsInfinity(z)) continue;
                    double d = own.NormalX * (map.OffsetX + c * map.ScaleX) + b + own.NormalZ * z;
                    if (d < fmin) fmin = d; if (d > fmax) fmax = d;
                }
            }
            if (region == null) for (int r = 0; r < map.Height; r++) Scan(r, 0, map.Width);
            else foreach (var run in region.Runs) Scan(run.Row, run.Start, run.EndExclusive);
            flatness = fmax - fmin;
        }
        var lowest = new PointD(lowIndex % map.Width + .5, lowIndex / map.Width + .5); var highest = new PointD(highIndex % map.Width + .5, highIndex / map.Width + .5);
        double variance = sq / n;
        double cell = map.CellArea;
        return new HeightMeasureResult((int)regionCount, n, min, max, mean, median, Math.Sqrt(variance), flatness, above * cell, below * cell, lowest, highest, reference != null, map.Unit);
    }

    private struct Accumulator { public int Count, LowIndex, HighIndex; public double Sum, Min, Max, Above, Below, OriginZ, X, Y, Z, XX, XY, XZ, YY, YZ, ZZ; public bool HasOrigin; }

    private static void Visit(VisionHeightMap map, float[] all, VisionPlane? reference, double[] heights, int row, int start, int end, ref Accumulator acc)
    {
        double y = map.OffsetY + row * map.ScaleY, ox = map.OffsetX, sx = map.ScaleX;
        bool relative = reference != null;
        double nx = relative ? reference!.NormalX : 0, ny = relative ? reference!.NormalY * y - reference.Distance : 0, nz = relative ? reference!.NormalZ : 1;
        int n = acc.Count, low = acc.LowIndex, high = acc.HighIndex; double sum = acc.Sum, min = acc.Min, max = acc.Max, above = acc.Above, below = acc.Below;
        if (!acc.HasOrigin) { for (int k = row * map.Width + start, c = start; c < end; c++, k++) if (!float.IsNaN(all[k]) && !float.IsInfinity(all[k])) { acc.OriginZ = all[k]; acc.HasOrigin = true; break; } }
        double oz = acc.OriginZ, ly = y - map.OffsetY;
        double mX = acc.X, mY = acc.Y, mZ = acc.Z, mXX = acc.XX, mXY = acc.XY, mXZ = acc.XZ, mYY = acc.YY, mYZ = acc.YZ, mZZ = acc.ZZ;
        for (int c = start, k = row * map.Width + start; c < end; c++, k++)
        {
            float z = all[k];
            if (float.IsNaN(z) || float.IsInfinity(z)) continue;
            double x = ox + c * sx;
            double h = relative ? nx * x + ny + nz * z : z;
            heights[n] = h;
            double lx = c * sx, lz = z - oz;
            mX += lx; mY += ly; mZ += lz; mXX += lx * lx; mXY += lx * ly; mXZ += lx * lz; mYY += ly * ly; mYZ += ly * lz; mZZ += lz * lz;
            sum += h;
            if (h < min) { min = h; low = k; }
            if (h > max) { max = h; high = k; }
            if (h > 0) above += h; else below -= h;
            n++;
        }
        acc.X = mX; acc.Y = mY; acc.Z = mZ; acc.XX = mXX; acc.XY = mXY; acc.XZ = mXZ; acc.YY = mYY; acc.YZ = mYZ; acc.ZZ = mZZ;
        acc.Count = n; acc.LowIndex = low; acc.HighIndex = high; acc.Sum = sum; acc.Min = min; acc.Max = max; acc.Above = above; acc.Below = below;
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
