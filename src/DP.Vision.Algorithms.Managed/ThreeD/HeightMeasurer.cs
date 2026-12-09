using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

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
    public unsafe HeightMeasureResult Measure(VisionHeightMap map, RegionGeometry? region = null, VisionPlane? reference = null, CancellationToken token = default)
    {
        if (map == null) throw new ArgumentNullException(nameof(map));
        if (reference != null && reference.NormalZ < 1e-6) throw new ArgumentException("基准面不能是竖直面。", nameof(reference));
        using var lease = map.AcquireHeights();
        IntPtr heightsPtr = lease.Heights;
        float* all = (float*)heightsPtr;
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
        // 区域拆成游程段（整图即逐行），再按像素数均分成若干组并行统计；各组结果按顺序合并，极值取最先出现者，与串行一致。
        var segments = new List<(int Row, int Start, int End)>();
        if (region == null) for (int r = 0; r < map.Height; r++) segments.Add((r, 0, map.Width));
        else foreach (var run in region.Runs) if (run.EndExclusive > run.Start) segments.Add((run.Row, run.Start, run.EndExclusive));
        int groups = Math.Max(1, Math.Min(64, (int)(regionCount / 65536)));
        var groupStart = new int[groups + 1];
        { long seen = 0; int g = 1; for (int i = 0; i < segments.Count && g < groups; i++) { seen += segments[i].End - segments[i].Start; if (seen >= regionCount * g / groups) groupStart[g++] = i + 1; } while (g <= groups) groupStart[g++] = segments.Count; }
        // 二阶矩的公共原点：区域内第一个有效点的高度。
        float originZ = 0;
        foreach (var seg in segments) { bool hit = false; for (int k = seg.Row * map.Width + seg.Start, e = seg.Row * map.Width + seg.End; k < e; k++) if (!float.IsNaN(all[k]) && !float.IsInfinity(all[k])) { originZ = all[k]; hit = true; break; } if (hit) break; }
        var parts = new Accumulator[groups]; var partHeights = new double[groups][];
        Parallel.For(0, groups, VisionParallel.Options(token), g =>
        {
            float* all = (float*)heightsPtr;
            long size = 0; for (int i = groupStart[g]; i < groupStart[g + 1]; i++) size += segments[i].End - segments[i].Start;
            var local = new double[size];
            var acc = new Accumulator { Min = double.MaxValue, Max = double.MinValue, LowIndex = -1, HighIndex = -1, OriginZ = originZ, HasOrigin = true };
            for (int i = groupStart[g]; i < groupStart[g + 1]; i++) Visit(map, all, reference, local, segments[i].Row, segments[i].Start, segments[i].End, ref acc);
            parts[g] = acc; partHeights[g] = local;
        });
        var total = new Accumulator { Min = double.MaxValue, Max = double.MinValue, LowIndex = -1, HighIndex = -1, OriginZ = originZ };
        foreach (var part in parts)
        {
            total.Count += part.Count; total.Sum += part.Sum; total.Above += part.Above; total.Below += part.Below;
            if (part.Count > 0 && part.Min < total.Min) { total.Min = part.Min; total.LowIndex = part.LowIndex; }
            if (part.Count > 0 && part.Max > total.Max) { total.Max = part.Max; total.HighIndex = part.HighIndex; }
            total.X += part.X; total.Y += part.Y; total.Z += part.Z; total.XX += part.XX; total.XY += part.XY; total.XZ += part.XZ; total.YY += part.YY; total.YZ += part.YZ; total.ZZ += part.ZZ;
        }
        var acc0 = total;
        int n = acc0.Count; double sum = acc0.Sum, min = acc0.Min, max = acc0.Max, above = acc0.Above, below = acc0.Below; int lowIndex = acc0.LowIndex, highIndex = acc0.HighIndex;
        if (n == 0) return new HeightMeasureResult((int)regionCount, 0, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, 0, 0, default, default, reference != null, map.Unit);
        double mean = sum / n;
        // 方差按组并行（两遍法，数值稳定），各组按序合并；中位数直接在各组数组上求，不再拼接整份高度。
        var sqParts = new double[groups];
        Parallel.For(0, groups, VisionParallel.Options(), g => { double q = 0; var h = partHeights[g]; for (int i = 0, c = parts[g].Count; i < c; i++) { double d = h[i] - mean; q += d * d; } sqParts[g] = q; });
        double sq = 0; foreach (var q in sqParts) sq += q;
        var counts = new int[groups]; for (int g = 0; g < groups; g++) counts[g] = parts[g].Count;
        double median = Median(partHeights, counts, min, max);
        // 平面度要求区域在 XY 上张成面：少于 3 点、单行/单列或共线区域的“自身平面”是竖直面，峰谷恒为 0，没有意义，记为 NaN。
        double flatness = double.NaN;
        double cxx = acc0.XX - acc0.X * acc0.X / n, cyy = acc0.YY - acc0.Y * acc0.Y / n, cxy = acc0.XY - acc0.X * acc0.Y / n;
        bool spansArea = n >= 3 && cxx > 0 && cyy > 0 && cxx * cyy - cxy * cxy > 1e-9 * cxx * cyy;
        var own = spansArea ? PlaneMath.FromSums(n, map.OffsetX, map.OffsetY, originZ, acc0.X, acc0.Y, acc0.Z, acc0.XX, acc0.XY, acc0.XZ, acc0.YY, acc0.YZ, acc0.ZZ) : null;
        if (own != null)
        {
            // 第二遍只为求平面度的峰谷：按组并行重扫有效点。
            var fmin = new double[groups]; var fmax = new double[groups];
            Parallel.For(0, groups, VisionParallel.Options(), g =>
            {
                float* all = (float*)heightsPtr;
                double lo = double.MaxValue, hi = double.MinValue;
                for (int i = groupStart[g]; i < groupStart[g + 1]; i++)
                {
                    var (row, start, end) = segments[i];
                    double y = map.OffsetY + row * map.ScaleY, b = own.NormalY * y - own.Distance;
                    for (int c = start, k = row * map.Width + start; c < end; c++, k++)
                    {
                        float z = all[k]; if (float.IsNaN(z) || float.IsInfinity(z)) continue;
                        double d = own.NormalX * (map.OffsetX + c * map.ScaleX) + b + own.NormalZ * z;
                        if (d < lo) lo = d; if (d > hi) hi = d;
                    }
                }
                fmin[g] = lo; fmax[g] = hi;
            });
            double fl = double.MaxValue, fh = double.MinValue;
            for (int g = 0; g < groups; g++) { if (fmin[g] < fl) fl = fmin[g]; if (fmax[g] > fh) fh = fmax[g]; }
            flatness = fh - fl;
        }
        var lowest = new PointD(lowIndex % map.Width + .5, lowIndex / map.Width + .5); var highest = new PointD(highIndex % map.Width + .5, highIndex / map.Width + .5);
        double variance = sq / n;
        double cell = map.CellArea;
        return new HeightMeasureResult((int)regionCount, n, min, max, mean, median, Math.Sqrt(variance), flatness, above * cell, below * cell, lowest, highest, reference != null, map.Unit);
    }

    private struct Accumulator { public int Count, LowIndex, HighIndex; public double Sum, Min, Max, Above, Below, OriginZ, X, Y, Z, XX, XY, XZ, YY, YZ, ZZ; public bool HasOrigin; }

    private static unsafe void Visit(VisionHeightMap map, float* all, VisionPlane? reference, double[] heights, int row, int start, int end, ref Accumulator acc)
    {
        double y = map.OffsetY + row * map.ScaleY, ox = map.OffsetX, sx = map.ScaleX;
        bool relative = reference != null;
        double nx = relative ? reference!.NormalX : 0, ny = relative ? reference!.NormalY * y - reference.Distance : 0, nz = relative ? reference!.NormalZ : 1;
        int n = acc.Count, low = acc.LowIndex, high = acc.HighIndex; double sum = acc.Sum, min = acc.Min, max = acc.Max, above = acc.Above, below = acc.Below;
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

    /// <summary>
    /// 精确中位数（偶数个取中间两个的平均），值分布在若干数组的前 counts[g] 个元素里。先在 [min, max] 上并行做 65536 桶直方图，
    /// 定位中间次序统计量所在的桶，只对这一两个桶里的值做快速选择；数据都挤在一个桶时退化为对该桶整体选择，结果不变。
    /// </summary>
    internal static double Median(double[][] parts, int[] counts, double min, double max)
    {
        long total = 0; foreach (var c in counts) total += c;
        if (total == 0) return double.NaN;
        if (!(max > min)) return min;
        const int Bins = 1 << 16;
        double scale = (Bins - 1) / (max - min);
        int workers = Math.Max(1, Math.Min(Environment.ProcessorCount, parts.Length));
        var hist = new int[workers][];
        Parallel.For(0, workers, VisionParallel.Options(), w =>
        {
            var h = new int[Bins];
            for (int g = w; g < parts.Length; g += workers) { var a = parts[g]; for (int i = 0, c = counts[g]; i < c; i++) h[(int)((a[i] - min) * scale)]++; }
            hist[w] = h;
        });
        var binCounts = new long[Bins];
        foreach (var h in hist) for (int b = 0; b < Bins; b++) binCounts[b] += h[b];
        long k2 = total / 2, k1 = (total & 1) == 1 ? k2 : k2 - 1;
        int bin1 = -1, bin2 = -1; long before1 = 0, before2 = 0, seen = 0;
        for (int b = 0; b < Bins; b++)
        {
            if (bin1 < 0 && seen + binCounts[b] > k1) { bin1 = b; before1 = seen; }
            if (seen + binCounts[b] > k2) { bin2 = b; before2 = seen; break; }
            seen += binCounts[b];
        }
        // 一遍并行扫描同时取出两个目标桶里的值（顺序无关，选择结果确定）。
        var pick1 = new List<double>[workers]; var pick2 = new List<double>[workers];
        Parallel.For(0, workers, VisionParallel.Options(), w =>
        {
            var l1 = new List<double>(); var l2 = new List<double>();
            for (int g = w; g < parts.Length; g += workers)
            {
                var a = parts[g];
                for (int i = 0, c = counts[g]; i < c; i++)
                {
                    int bin = (int)((a[i] - min) * scale);
                    if (bin == bin1) l1.Add(a[i]); else if (bin == bin2) l2.Add(a[i]);
                }
            }
            pick1[w] = l1; pick2[w] = l2;
        });
        double[] Gather(List<double>[] lists) { var list = new List<double>(); foreach (var l in lists) list.AddRange(l); return list.ToArray(); }
        var values1 = Gather(pick1);
        double v1 = Select((double[])values1.Clone(), (int)(k1 - before1));
        double v2 = k2 == k1 ? v1 : bin2 == bin1 ? Select(values1, (int)(k2 - before1)) : Select(Gather(pick2), (int)(k2 - before2));
        return (v1 + v2) / 2;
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
