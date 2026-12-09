using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace DP.Vision.Algorithms;

/// <summary>用二维区域（行列下标）从高度图取点，供平面拟合、滤波等点云算子使用。</summary>
public static class HeightMapRegion
{
    /// <summary>取区域内的有效点为无序点云（世界坐标）。</summary>
    /// <param name="map">高度图。</param><param name="region">区域；null 为整幅。越界游程拒绝，不静默裁剪。</param><returns>点云。</returns>
    public static VisionPointCloud Extract(VisionHeightMap map, RegionGeometry? region)
    {
        if (map == null) throw new ArgumentNullException(nameof(map));
        return Extract(map, region, 0, 0);
    }

    /// <summary>
    /// 在高度图区域上拟合平面：取点时以高度图原点为局部原点（X = 列×列间距，Y = 行×行间距），拟合后把平面平移回世界坐标。
    /// 点云坐标是单精度：偏移很大（例如机床坐标上千毫米、间距微米级）时世界坐标的末位就超过了间距，局部坐标不受影响。
    /// </summary>
    /// <param name="fitter">平面拟合实现。</param><param name="map">高度图。</param><param name="region">区域；null 为整幅。</param>
    /// <param name="options">拟合参数。</param><param name="token">取消。</param><returns>世界坐标下的拟合结果。</returns>
    public static PlaneFitResult FitPlane(IPlaneFitter fitter, VisionHeightMap map, RegionGeometry? region, PlaneFitOptions? options = null, CancellationToken token = default)
    {
        if (fitter == null) throw new ArgumentNullException(nameof(fitter));
        if (map == null) throw new ArgumentNullException(nameof(map));
        var local = Extract(map, region, map.OffsetX, map.OffsetY);
        var fit = fitter.Fit(local, options, token) ?? throw new InvalidOperationException("平面拟合返回空结果。");
        var p = fit.Plane;
        var world = new VisionPlane(p.NormalX, p.NormalY, p.NormalZ, p.Distance + p.NormalX * map.OffsetX + p.NormalY * map.OffsetY);
        return new PlaneFitResult(world, fit.PointCount, fit.InlierCount, fit.RmsError, fit.Flatness, fit.Unit);
    }

    // 两遍：先按游程段数有效点，再按组并行直接写入结果数组（顺序与逐游程串行相同）。坐标减去 origin（世界坐标时为 0）。
    private static unsafe VisionPointCloud Extract(VisionHeightMap map, RegionGeometry? region, double originX, double originY)
    {
        int w = map.Width;
        var segments = new List<(int Row, int Start, int End)>();
        if (region == null) for (int r = 0; r < map.Height; r++) segments.Add((r, 0, w));
        else
            foreach (var run in region.Runs)
            {
                if (run.Row < 0 || run.Row >= map.Height || run.Start < 0 || run.EndExclusive > w) throw new ArgumentOutOfRangeException(nameof(region), "区域越出高度图。");
                if (run.EndExclusive > run.Start) segments.Add((run.Row, run.Start, run.EndExclusive));
            }
        using var lease = map.AcquireHeights();
        IntPtr basePtr = lease.Heights;
        int groups = Math.Max(1, Math.Min(256, segments.Count / 64));
        var counts = new int[groups + 1];
        Parallel.For(0, groups, VisionParallel.Options(), g =>
        {
            float* all = (float*)basePtr; int n = 0;
            for (int i = (int)((long)segments.Count * g / groups), e = (int)((long)segments.Count * (g + 1) / groups); i < e; i++)
            {
                var (row, start, end) = segments[i];
                for (long k = (long)row * w + start, stop = (long)row * w + end; k < stop; k++) { float z = all[k]; if (z - z == 0) n++; }
            }
            counts[g + 1] = n;
        });
        for (int g = 0; g < groups; g++) counts[g + 1] += counts[g];
        var xyz = new float[counts[groups] * 3L];
        double sx = map.ScaleX, sy = map.ScaleY, ox = map.OffsetX - originX, oy = map.OffsetY - originY;
        Parallel.For(0, groups, VisionParallel.Options(), g =>
        {
            float* all = (float*)basePtr; long o = counts[g] * 3L;
            for (int i = (int)((long)segments.Count * g / groups), e = (int)((long)segments.Count * (g + 1) / groups); i < e; i++)
            {
                var (row, start, end) = segments[i];
                float y = (float)(oy + row * sy);
                for (int c = start; c < end; c++)
                {
                    float z = all[(long)row * w + c];
                    if (z - z != 0) continue;
                    xyz[o] = (float)(ox + c * sx); xyz[o + 1] = y; xyz[o + 2] = z; o += 3;
                }
            }
        });
        return VisionPointCloud.Adopt(xyz, unit: map.Unit);
    }

    /// <summary>遍历区域内的每个像素（含无效），回调列、行、高度（NaN 为无效）；返回区域像素数。</summary>
    /// <param name="map">高度图。</param><param name="region">区域；null 为整幅。</param><param name="visit">回调。</param><returns>区域像素数。</returns>
    public static long ForEach(VisionHeightMap map, RegionGeometry? region, Action<int, int, float> visit)
    {
        if (map == null) throw new ArgumentNullException(nameof(map));
        if (visit == null) throw new ArgumentNullException(nameof(visit));
        var row = new float[map.Width]; long count = 0;
        if (region == null)
        {
            for (int r = 0; r < map.Height; r++)
            {
                map.CopyHeights(r * map.Width, row, 0, map.Width);
                for (int c = 0; c < map.Width; c++) visit(c, r, row[c]);
                count += map.Width;
            }
            return count;
        }
        int loaded = -1;
        foreach (var run in region.Runs)
        {
            if (run.Row < 0 || run.Row >= map.Height || run.Start < 0 || run.EndExclusive > map.Width) throw new ArgumentOutOfRangeException(nameof(region), "区域越出高度图。");
            if (run.Row != loaded) { map.CopyHeights(run.Row * map.Width, row, 0, map.Width); loaded = run.Row; }
            for (int c = run.Start; c < run.EndExclusive; c++) visit(c, run.Row, row[c]);
            count += run.EndExclusive - run.Start;
        }
        return count;
    }

    /// <summary>只遍历有效点。</summary><param name="map">高度图。</param><param name="region">区域。</param><param name="visit">回调。</param><returns>区域像素数（含无效）。</returns>
    public static long ForEachValid(VisionHeightMap map, RegionGeometry? region, Action<int, int, float> visit)
        => ForEach(map, region, (c, r, z) => { if (!float.IsNaN(z) && !float.IsInfinity(z)) visit(c, r, z); });
}
