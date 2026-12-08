using System;
using System.Collections.Generic;

namespace DP.Vision.Algorithms;

/// <summary>用二维区域（行列下标）从高度图取点，供平面拟合、滤波等点云算子使用。</summary>
public static class HeightMapRegion
{
    /// <summary>取区域内的有效点为无序点云（世界坐标）。</summary>
    /// <param name="map">高度图。</param><param name="region">区域；null 为整幅。越界游程拒绝，不静默裁剪。</param><returns>点云。</returns>
    public static VisionPointCloud Extract(VisionHeightMap map, RegionGeometry? region)
    {
        if (map == null) throw new ArgumentNullException(nameof(map));
        var xyz = new List<float>();
        ForEachValid(map, region, (c, r, z) => { xyz.Add((float)(map.OffsetX + c * map.ScaleX)); xyz.Add((float)(map.OffsetY + r * map.ScaleY)); xyz.Add(z); });
        return VisionPointCloud.Adopt(xyz.ToArray(), unit: map.Unit);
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
