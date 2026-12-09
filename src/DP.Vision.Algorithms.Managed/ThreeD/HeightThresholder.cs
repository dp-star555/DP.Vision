using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace DP.Vision.Algorithms;

/// <summary>
/// 托管高度阈值分割（<c>managed.3d-height-threshold</c>）：区域按游程段分组并行扫描，每段直接产生游程，按段顺序拼接（结果与线程数无关）。
/// 有基准面时按行增量计算到平面的有向垂直距离，不逐点求世界坐标。
/// </summary>
public sealed class HeightThresholder : IHeightThresholder
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "managed.3d-height-threshold";

    /// <inheritdoc/>
    public unsafe HeightThresholdResult Threshold(VisionHeightMap map, HeightThresholdOptions options, RegionGeometry? region = null, CancellationToken token = default)
    {
        if (map == null) throw new ArgumentNullException(nameof(map));
        if (options == null) throw new ArgumentNullException(nameof(options));
        options.Validate();
        var segments = HeightMapSegments.Build(map, region, nameof(region), out long examined);
        int groups = Math.Max(1, Math.Min(64, (int)(examined / 65536)));
        var groupStart = HeightMapSegments.Split(segments, examined, groups);
        double lo = options.Lower ?? double.NegativeInfinity, hi = options.Upper ?? double.PositiveInfinity;
        var plane = options.Reference; bool invalid = options.SelectInvalid;
        double nx = plane?.NormalX ?? 0, ny = plane?.NormalY ?? 0, nz = plane?.NormalZ ?? 1, d = plane?.Distance ?? 0;
        var runs = new List<RegionRun>[groups]; var valid = new long[groups];
        using var lease = map.AcquireHeights();
        IntPtr heightsPtr = lease.Heights;
        Parallel.For(0, groups, new ParallelOptions { CancellationToken = token }, g =>
        {
            float* all = (float*)heightsPtr;
            var local = new List<RegionRun>(); long count = 0;
            for (int s = groupStart[g]; s < groupStart[g + 1]; s++)
            {
                var (row, start, end) = segments[s];
                float* line = all + (long)row * map.Width;
                // 到平面距离 = nx·x + ny·y + nz·z − d，x 随列线性变化。
                double rowBase = nx * map.OffsetX + ny * (map.OffsetY + row * map.ScaleY) - d, colStep = nx * map.ScaleX;
                int open = -1;
                for (int c = start; c < end; c++)
                {
                    float z = line[c];
                    bool isValid = !float.IsNaN(z) && !float.IsInfinity(z);
                    bool hit;
                    if (invalid) hit = !isValid;
                    else if (!isValid) hit = false;
                    else
                    {
                        double h = plane == null ? z : rowBase + colStep * c + nz * z;
                        hit = h >= lo && h <= hi;
                    }
                    if (isValid) count++;
                    if (hit) { if (open < 0) open = c; }
                    else if (open >= 0) { local.Add(new RegionRun(row, open, c)); open = -1; }
                }
                if (open >= 0) local.Add(new RegionRun(row, open, end));
            }
            runs[g] = local; valid[g] = count;
        });
        int total = 0; long validCount = 0;
        for (int g = 0; g < groups; g++) { total += runs[g].Count; validCount += valid[g]; }
        if (total > 2_000_000) throw new InvalidOperationException("选中区域过碎（游程超过 200 万），请调整阈值或先滤波。");
        var merged = new RegionRun[total]; int k = 0;
        foreach (var part in runs) { part.CopyTo(merged, k); k += part.Count; }
        return new HeightThresholdResult(new RegionGeometry(merged), examined, validCount);
    }
}

/// <summary>高度图区域的游程段（整图即逐行）及按像素数均分的并行分组。</summary>
internal static class HeightMapSegments
{
    public static List<(int Row, int Start, int End)> Build(VisionHeightMap map, RegionGeometry? region, string parameter, out long count)
    {
        var segments = new List<(int Row, int Start, int End)>();
        count = 0;
        if (region == null)
        {
            for (int r = 0; r < map.Height; r++) segments.Add((r, 0, map.Width));
            count = (long)map.Width * map.Height;
            return segments;
        }
        foreach (var run in region.Runs)
        {
            if (run.Row < 0 || run.Row >= map.Height || run.Start < 0 || run.EndExclusive > map.Width) throw new ArgumentOutOfRangeException(parameter, "区域越出高度图。");
            segments.Add((run.Row, run.Start, run.EndExclusive));
            count += run.EndExclusive - run.Start;
        }
        return segments;
    }

    public static int[] Split(List<(int Row, int Start, int End)> segments, long count, int groups)
    {
        var groupStart = new int[groups + 1];
        long seen = 0; int g = 1;
        for (int i = 0; i < segments.Count && g < groups; i++)
        {
            seen += segments[i].End - segments[i].Start;
            if (seen >= count * g / groups) groupStart[g++] = i + 1;
        }
        while (g <= groups) groupStart[g++] = segments.Count;
        return groupStart;
    }
}
