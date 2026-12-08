using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace DP.Vision.Algorithms;

/// <summary>
/// 点云滤波的中立参考实现：体素质心下采样与统计离群点（k 近邻平均距离）判定。
/// 契约语义以这里为准；没有等价原生算子的引擎（如 HALCON 没有统计离群点算子）直接调用这里，保证结果一致。
/// </summary>
public static class PointCloudFiltering
{
    /// <summary>裁剪：保留盒内（含边界）的有效点，结果为无序点云并保留逐点属性。零拷贝读取坐标，只复制保留下来的点。</summary>
    /// <param name="cloud">点云。</param><param name="box">裁剪盒。</param><returns>新点云。</returns>
    public static unsafe VisionPointCloud Crop(VisionPointCloud cloud, Box3D box)
    {
        if (cloud == null) throw new ArgumentNullException(nameof(cloud));
        int count = cloud.Count;
        var keep = new int[count]; int n = 0;
        double x0 = box.Min.X, y0 = box.Min.Y, z0 = box.Min.Z, x1 = box.Max.X, y1 = box.Max.Y, z1 = box.Max.Z;
        using (var data = cloud.AcquireData())
        {
            float* p = (float*)data.Positions;
            for (int i = 0; i < count; i++, p += 3)
                if (p[0] >= x0 && p[0] <= x1 && p[1] >= y0 && p[1] <= y1 && p[2] >= z0 && p[2] <= z1) keep[n++] = i; // NaN 比较恒为假，自动排除
        }
        Array.Resize(ref keep, n);
        return cloud.Select(keep);
    }

    /// <summary>体素质心下采样：体素 = floor(坐标/边长)；每个体素输出内部点的坐标均值，强度/颜色取均值，法向取均值后单位化。无效点跳过。</summary>
    /// <param name="cloud">点云。</param><param name="voxelSize">体素边长。</param><param name="token">取消。</param><returns>无序点云，输出顺序为体素首次出现的顺序。</returns>
    public static unsafe VisionPointCloud VoxelDownsample(VisionPointCloud cloud, double voxelSize, CancellationToken token = default)
    {
        if (cloud == null) throw new ArgumentNullException(nameof(cloud));
        if (!(voxelSize > 0) || double.IsInfinity(voxelSize)) throw new ArgumentOutOfRangeException(nameof(voxelSize));
        using var data = cloud.AcquireData();
        IntPtr basePtr = data.Positions;
        float* xyz = (float*)basePtr; float* it = (float*)data.Intensities; float* nm = (float*)data.Normals; byte* rgb = (byte*)data.Colors;
        int width = 3 + (it != null ? 1 : 0) + (nm != null ? 3 : 0) + (rgb != null ? 3 : 0);
        int count = cloud.Count;
        // 第一遍并行求体素坐标范围（不存中间数组）。
        long minX = long.MaxValue, minY = long.MaxValue, minZ = long.MaxValue, maxX = long.MinValue, maxY = long.MinValue, maxZ = long.MinValue;
        var gate = new object();
        const int Chunk = 65536;
        int chunks = (count + Chunk - 1) / Chunk;
        Parallel.For(0, chunks, new ParallelOptions { CancellationToken = token }, chunk =>
        {
            float* p = (float*)basePtr;
            long ax = long.MaxValue, ay = long.MaxValue, az = long.MaxValue, bx = long.MinValue, by = long.MinValue, bz = long.MinValue;
            for (int i = chunk * Chunk, end = Math.Min(count, i + Chunk); i < end; i++)
            {
                double x = p[i * 3L], y = p[i * 3L + 1], z = p[i * 3L + 2];
                if (!(x - x == 0 && y - y == 0 && z - z == 0)) continue;
                long ix = (long)Math.Floor(x / voxelSize), iy = (long)Math.Floor(y / voxelSize), iz = (long)Math.Floor(z / voxelSize);
                if (ix < ax) ax = ix; if (ix > bx) bx = ix; if (iy < ay) ay = iy; if (iy > by) by = iy; if (iz < az) az = iz; if (iz > bz) bz = iz;
            }
            lock (gate) { if (ax < minX) minX = ax; if (bx > maxX) maxX = bx; if (ay < minY) minY = ay; if (by > maxY) maxY = by; if (az < minZ) minZ = az; if (bz > maxZ) maxZ = bz; }
        });
        if (minX > maxX) return VisionPointCloud.Adopt(Array.Empty<float>(), unit: cloud.Unit);
        // 每轴不超过 21 位时把体素坐标打包成一个 long 键（第二遍并行算出，一个 long/点）；否则退回三元组键。
        bool packed = maxX - minX < (1L << 21) && maxY - minY < (1L << 21) && maxZ - minZ < (1L << 21);
        long[]? keys = null;
        if (packed)
        {
            keys = new long[count];
            Parallel.For(0, chunks, new ParallelOptions { CancellationToken = token }, chunk =>
            {
                float* p = (float*)basePtr;
                for (int i = chunk * Chunk, end = Math.Min(count, i + Chunk); i < end; i++)
                {
                    double x = p[i * 3L], y = p[i * 3L + 1], z = p[i * 3L + 2];
                    if (!(x - x == 0 && y - y == 0 && z - z == 0)) { keys[i] = -1; continue; }
                    keys[i] = ((long)Math.Floor(x / voxelSize) - minX) | ((long)Math.Floor(y / voxelSize) - minY) << 21 | ((long)Math.Floor(z / voxelSize) - minZ) << 42;
                }
            });
        }
        var packedMap = new Dictionary<long, int>(Math.Max(16, count / 8));
        var tupleMap = packed ? null : new Dictionary<(long, long, long), int>();
        var sums = new double[Math.Max(16, count / 8) * width]; var counts = new int[sums.Length / width];
        int slots = 0;
        long lastKey = long.MinValue; int lastSlot = -1;
        for (int i = 0; i < count; i++)
        {
            if ((i & 0xffff) == 0) token.ThrowIfCancellationRequested();
            double x = xyz[i * 3L], y = xyz[i * 3L + 1], z = xyz[i * 3L + 2];
            int slot;
            if (packed)
            {
                long key = keys![i]; if (key < 0) continue;
                // 相邻点多落在同一体素：先比上一次的键，省掉大部分字典查找。
                if (key == lastKey) slot = lastSlot;
                else { if (!packedMap.TryGetValue(key, out slot)) { slot = slots++; packedMap[key] = slot; } lastKey = key; lastSlot = slot; }
            }
            else
            {
                if (!(x - x == 0 && y - y == 0 && z - z == 0)) continue;
                var key = ((long)Math.Floor(x / voxelSize), (long)Math.Floor(y / voxelSize), (long)Math.Floor(z / voxelSize));
                if (!tupleMap!.TryGetValue(key, out slot)) { slot = slots++; tupleMap[key] = slot; }
            }
            if (slot == counts.Length) { Array.Resize(ref counts, counts.Length * 2); Array.Resize(ref sums, counts.Length * width); }
            int o = slot * width;
            sums[o] += x; sums[o + 1] += y; sums[o + 2] += z; o += 3;
            if (it != null) sums[o++] += it[i];
            if (nm != null) { sums[o++] += nm[i * 3L]; sums[o++] += nm[i * 3L + 1]; sums[o++] += nm[i * 3L + 2]; }
            if (rgb != null) { sums[o++] += rgb[i * 3L]; sums[o++] += rgb[i * 3L + 1]; sums[o++] += rgb[i * 3L + 2]; }
            counts[slot]++;
        }
        int n = slots;
        var pos = new float[n * 3]; var pi = it == null ? null : new float[n]; var pn = nm == null ? null : new float[n * 3]; var pc = rgb == null ? null : new byte[n * 3];
        for (int k = 0; k < n; k++)
        {
            double c = counts[k]; int b0 = k * width, o = b0 + 3;
            pos[k * 3] = (float)(sums[b0] / c); pos[k * 3 + 1] = (float)(sums[b0 + 1] / c); pos[k * 3 + 2] = (float)(sums[b0 + 2] / c);
            if (pi != null) pi[k] = (float)(sums[o++] / c);
            if (pn != null)
            {
                double a = sums[o++], b = sums[o++], d = sums[o++], l = Math.Sqrt(a * a + b * b + d * d); if (l > 0) { a /= l; b /= l; d /= l; }
                pn[k * 3] = (float)a; pn[k * 3 + 1] = (float)b; pn[k * 3 + 2] = (float)d;
            }
            if (pc != null) { pc[k * 3] = (byte)Math.Round(sums[o++] / c); pc[k * 3 + 1] = (byte)Math.Round(sums[o++] / c); pc[k * 3 + 2] = (byte)Math.Round(sums[o++] / c); }
        }
        return VisionPointCloud.Adopt(pos, 0, 0, pi, pn, pc, cloud.Unit);
    }

    /// <summary>
    /// 统计离群点判定：每点到 k 个最近邻（不含自身）的平均距离 dᵢ；μ、σ 为所有 dᵢ 的均值和标准差；dᵢ ≤ μ + ratio×σ 的点保留。
    /// </summary>
    /// <param name="cloud">只含有效点的点云。</param><param name="neighbors">k。</param><param name="ratio">标准差倍数。</param><param name="token">取消。</param>
    /// <returns>保留点的索引（升序）。</returns>
    public static List<int> StatisticalInliers(VisionPointCloud cloud, int neighbors, double ratio, CancellationToken token = default)
    {
        if (cloud == null) throw new ArgumentNullException(nameof(cloud));
        if (neighbors < 1) throw new ArgumentOutOfRangeException(nameof(neighbors));
        int n = cloud.Count;
        var keep = new List<int>(n);
        if (n <= neighbors) { for (int i = 0; i < n; i++) keep.Add(i); return keep; }
        UniformGrid grid;
        unsafe { using var data = cloud.AcquireData(); grid = new UniformGrid((float*)data.Positions, n, neighbors); }
        var mean = new double[n];
        Parallel.For(0, n, new ParallelOptions { CancellationToken = token }, () => new double[neighbors], (i, _, best) =>
        {
            mean[i] = grid.MeanNeighborDistance(i, best);
            return best;
        }, _ => { });
        double mu = 0; foreach (var d in mean) mu += d; mu /= n;
        double var = 0; foreach (var d in mean) var += (d - mu) * (d - mu); double sigma = Math.Sqrt(var / n);
        double limit = mu + ratio * sigma;
        for (int i = 0; i < n; i++) if (mean[i] <= limit) keep.Add(i);
        return keep;
    }

    /// <summary>
    /// k 近邻用的二维均匀网格：建在跨度最大的两个轴上（工业点云多为 2.5D 表面，第三轴不分格），格边长使每格平均约 k/2 个点，
    /// 格子数与点数同量级，计数排序建稠密索引（O(n)）。点坐标按格子顺序重排一份，邻域扫描是连续内存。
    /// 体积型点云每格点数更多、搜索变慢，但结果不变（剪枝只用平面距离下界）。
    /// </summary>
    private sealed class UniformGrid
    {
        private readonly float[] _sorted; private readonly int[] _rankOf; private readonly int _k;
        private readonly double _cell, _minA, _minB; private readonly int _axisA, _axisB;
        private readonly long _na, _nb;
        private readonly int[] _start;

        public unsafe UniformGrid(float* xyz, int n, int k)
        {
            _k = k;
            var min = new[] { double.MaxValue, double.MaxValue, double.MaxValue }; var max = new[] { double.MinValue, double.MinValue, double.MinValue };
            for (int i = 0; i < n; i++)
                for (int a = 0; a < 3; a++) { double v = xyz[i * 3 + a]; if (v < min[a]) min[a] = v; if (v > max[a]) max[a] = v; }
            var span = new[] { max[0] - min[0], max[1] - min[1], max[2] - min[2] };
            int small = span[0] <= span[1] && span[0] <= span[2] ? 0 : span[1] <= span[2] ? 1 : 2;
            _axisA = small == 0 ? 1 : 0; _axisB = small == 2 ? 1 : 2;
            double area = Math.Max(span[_axisA] * span[_axisB], 1e-12);
            double cell = Math.Sqrt(area / n * Math.Max(1, k / 2.0));
            if (!(cell > 0) || double.IsInfinity(cell)) cell = 1;
            cell = Math.Max(cell, Math.Max(Math.Max(span[_axisA], span[_axisB]), 1e-9) / 4_000_000);
            _cell = cell; _minA = min[_axisA]; _minB = min[_axisB];
            _na = (long)(span[_axisA] / cell) + 1; _nb = (long)(span[_axisB] / cell) + 1;
            long cells = _na * _nb;
            if (cells > int.MaxValue - 1) throw new InvalidOperationException("点云跨度过大，无法建立近邻网格。");
            var keys = new int[n];
            for (int i = 0; i < n; i++) keys[i] = (int)(CellB(xyz[i * 3 + _axisB]) * _na + CellA(xyz[i * 3 + _axisA]));
            // 计数排序：稳定，格内保持原索引顺序。
            var start = new int[cells + 1];
            foreach (var key in keys) start[key + 1]++;
            for (long c = 0; c < cells; c++) start[c + 1] += start[c];
            var fill = (int[])start.Clone();
            _sorted = new float[n * 3]; _rankOf = new int[n];
            for (int i = 0; i < n; i++)
            {
                int r = fill[keys[i]]++; _rankOf[i] = r;
                _sorted[r * 3] = xyz[i * 3]; _sorted[r * 3 + 1] = xyz[i * 3 + 1]; _sorted[r * 3 + 2] = xyz[i * 3 + 2];
            }
            _start = start;
        }

        private long CellA(double v) => (long)((v - _minA) / _cell);
        private long CellB(double v) => (long)((v - _minB) / _cell);

        /// <summary>第 i 点到 k 个最近邻的平均距离；best 为调用线程复用的缓冲。</summary>
        public double MeanNeighborDistance(int i, double[] best)
        {
            int self = _rankOf[i]; var p = _sorted;
            double x = p[self * 3], y = p[self * 3 + 1], z = p[self * 3 + 2];
            long ca = CellA(p[self * 3 + _axisA]), cb = CellB(p[self * 3 + _axisB]);
            for (int j = 0; j < _k; j++) best[j] = double.MaxValue;
            int found = 0;
            for (int ring = 0; ; ring++)
            {
                for (long db = -ring; db <= ring; db++)
                {
                    long gb = cb + db; if (gb < 0 || gb >= _nb) continue;
                    bool edge = Math.Abs(db) == ring;
                    // 只扫第 ring 圈：中间各行只取两端的格子。
                    for (long da = -ring; da <= ring; da += edge || ring == 0 ? 1 : 2 * ring)
                    {
                        long ga = ca + da; if (ga < 0 || ga >= _na) continue;
                        long key = gb * _na + ga;
                        for (int t = _start[key], e = _start[key + 1]; t < e; t++)
                        {
                            if (t == self) continue;
                            double ddx = p[t * 3] - x, ddy = p[t * 3 + 1] - y, ddz = p[t * 3 + 2] - z;
                            double d2 = ddx * ddx + ddy * ddy + ddz * ddz;
                            if (d2 >= best[_k - 1]) continue;
                            int q = _k - 1; while (q > 0 && best[q - 1] > d2) { best[q] = best[q - 1]; q--; }
                            best[q] = d2; found++;
                        }
                    }
                }
                // 第 ring 圈搜完后，未搜索的点在平面上的距离至少 ring×cell；第 k 近已不超过它即可停止。
                double bound = ring * _cell;
                if (found >= _k && best[_k - 1] <= bound * bound) break;
                if (ring > Math.Max(_na, _nb)) break;
            }
            double sum = 0; for (int j = 0; j < _k; j++) sum += Math.Sqrt(best[j]);
            return sum / _k;
        }
    }
}
