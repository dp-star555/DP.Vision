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
        double x0 = box.Min.X, y0 = box.Min.Y, z0 = box.Min.Z, x1 = box.Max.X, y1 = box.Max.Y, z1 = box.Max.Z;
        const int Chunk = 1 << 16;
        int chunks = (count + Chunk - 1) / Chunk;
        var counts = new int[chunks + 1];
        int[] keep;
        using (var data = cloud.AcquireData())
        {
            IntPtr basePtr = data.Positions;
            // 两遍分块并行：先数每块保留几个点，再写入各块位置；保留顺序与串行相同。NaN 比较恒为假，自动排除。
            bool Inside(float* p) => p[0] >= x0 && p[0] <= x1 && p[1] >= y0 && p[1] <= y1 && p[2] >= z0 && p[2] <= z1;
            Parallel.For(0, chunks, VisionParallel.Options(), k =>
            {
                float* p = (float*)basePtr + k * (long)Chunk * 3; int c = 0;
                for (int i = k * Chunk, end = Math.Min(count, i + Chunk); i < end; i++, p += 3) if (Inside(p)) c++;
                counts[k + 1] = c;
            });
            for (int k = 0; k < chunks; k++) counts[k + 1] += counts[k];
            keep = new int[counts[chunks]];
            Parallel.For(0, chunks, VisionParallel.Options(), k =>
            {
                float* p = (float*)basePtr + k * (long)Chunk * 3; int o = counts[k];
                for (int i = k * Chunk, end = Math.Min(count, i + Chunk); i < end; i++, p += 3) if (Inside(p)) keep[o++] = i;
            });
        }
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
        var gate = new object(); bool overflow = false;
        const int Chunk = 65536;
        int chunks = (count + Chunk - 1) / Chunk;
        Parallel.For(0, chunks, VisionParallel.Options(token), chunk =>
        {
            float* p = (float*)basePtr;
            long ax = long.MaxValue, ay = long.MaxValue, az = long.MaxValue, bx = long.MinValue, by = long.MinValue, bz = long.MinValue;
            for (int i = chunk * Chunk, end = Math.Min(count, i + Chunk); i < end; i++)
            {
                double x = p[i * 3L], y = p[i * 3L + 1], z = p[i * 3L + 2];
                if (!(x - x == 0 && y - y == 0 && z - z == 0)) continue;
                double fx = Math.Floor(x / voxelSize), fy = Math.Floor(y / voxelSize), fz = Math.Floor(z / voxelSize);
                // 体素坐标必须能放进 long：边长相对坐标过小时转换溢出，结果不确定（所有点可能并进同一个体素）。
                if (!(Math.Abs(fx) < 4e18 && Math.Abs(fy) < 4e18 && Math.Abs(fz) < 4e18)) { overflow = true; continue; }
                long ix = (long)fx, iy = (long)fy, iz = (long)fz;
                if (ix < ax) ax = ix; if (ix > bx) bx = ix; if (iy < ay) ay = iy; if (iy > by) by = iy; if (iz < az) az = iz; if (iz > bz) bz = iz;
            }
            lock (gate) { if (ax < minX) minX = ax; if (bx > maxX) maxX = bx; if (ay < minY) minY = ay; if (by > maxY) maxY = by; if (az < minZ) minZ = az; if (bz > maxZ) maxZ = bz; }
        });
        if (overflow) throw new ArgumentOutOfRangeException(nameof(voxelSize), "体素边长相对点坐标过小，体素编号超出范围。");
        if (minX > maxX) return VisionPointCloud.Adopt(Array.Empty<float>(), unit: cloud.Unit);
        // 每轴不超过 21 位时把体素坐标打包成一个 long 键（第二遍并行算出，一个 long/点）；否则退回三元组键。
        bool packed = maxX - minX < (1L << 21) && maxY - minY < (1L << 21) && maxZ - minZ < (1L << 21);
        long[]? keys = null;
        if (packed)
        {
            keys = new long[count];
            Parallel.For(0, chunks, VisionParallel.Options(token), chunk =>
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
        // 点分布均匀时二维均匀网格最快；分布极不均匀（远处飞点把格子撑大、点聚成团）时网格会退化成平方复杂度，改用 k-d 树。
        // 两者求的都是精确 k 近邻，结果完全相同。
        var mean = new double[n];
        UniformGrid? grid = null;
        unsafe
        {
            using var data = cloud.AcquireData();
            grid = new UniformGrid((float*)data.Positions, n, neighbors);
            if (grid.Work > 64L * n * Math.Max(1, neighbors)) grid = null;
        }
        token.ThrowIfCancellationRequested();
        if (grid != null)
        {
            Parallel.For(0, n, VisionParallel.Options(token), () => new double[neighbors], (i, _, best) =>
            {
                mean[i] = grid.MeanNeighborDistance(i, best);
                return best;
            }, _ => { });
        }
        else
        {
            KdTree tree;
            unsafe { using var data = cloud.AcquireData(); tree = new KdTree((float*)data.Positions, n, neighbors); }
            token.ThrowIfCancellationRequested();
            // 按树内顺序（空间相邻）分块并行查询；每点结果写回原索引，与分块方式无关。
            const int Chunk = 4096;
            Parallel.For(0, (n + Chunk - 1) / Chunk, VisionParallel.Options(token), () => (new double[neighbors], new int[tree.StackSize]), (chunk, _, buffers) =>
            {
                for (int r = chunk * Chunk, end = Math.Min(n, r + Chunk); r < end; r++) mean[tree.Original(r)] = tree.MeanNeighborDistance(r, buffers.Item1, buffers.Item2);
                return buffers;
            }, _ => { });
        }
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
            long work = 0;
            for (long c = 0; c < cells; c++) { long m = start[c + 1] - start[c]; work += m * m; }
            Work = work;
        }

        /// <summary>各格点数平方和：邻域扫描的工作量估计。点分布极不均匀（例如远处的个别飞点把格子撑大）时远超点数，应改用 k-d 树。</summary>
        public long Work { get; }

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
                // 行、列范围先夹到网格内：线状点云（一个轴只有一格、另一轴几百万格）时圈数很大，逐行逐格判断越界会变成平方复杂度。
                for (long db = Math.Max(-ring, -cb), dbEnd = Math.Min(ring, _nb - 1 - cb); db <= dbEnd; db++)
                {
                    long gb = cb + db;
                    bool edge = Math.Abs(db) == ring;
                    // 只扫第 ring 圈：中间各行只取两端的格子。
                    long daStart = edge ? Math.Max(-ring, -ca) : -ring, daEnd = edge ? Math.Min(ring, _na - 1 - ca) : ring;
                    for (long da = daStart; da <= daEnd; da += edge || ring == 0 ? 1 : 2 * ring)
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
    /// <summary>
    /// k 近邻用的 k-d 树：每层沿包围盒最长的轴按中位数二分（结构只取决于点数，子树并行构建），叶子不超过 16 点，
    /// 点坐标按叶子顺序重排成连续内存。查询先进近的子树，盒距离不小于当前第 k 近时剪枝，求的是精确 k 近邻。
    /// 不受点分布影响：远处的个别飞点、聚团的点云都不会让搜索退化成平方复杂度（均匀网格在这些情况下退化，见 <see cref="UniformGrid.Work"/>）；
    /// 大量重合点时第 k 近距离为 0，其余子树立即全部剪掉。
    /// </summary>
    private sealed class KdTree
    {
        private const int Leaf = 16;
        private readonly float[] _pts; private readonly int[] _order, _leafOf; private readonly int _k, _nodes;
        private readonly int[] _lo, _hi; private readonly float[] _box; private readonly bool[] _leaf;

        public unsafe KdTree(float* xyz, int n, int k)
        {
            _k = k;
            int depth = 0; while (((long)Leaf << depth) < n) depth++;
            _nodes = (2 << depth) - 1;
            _lo = new int[_nodes]; _hi = new int[_nodes]; _box = new float[_nodes * 6]; _leaf = new bool[_nodes];
            // 构建时直接重排坐标副本（连同原索引），划分和后续查询都是连续内存访问。
            _pts = new float[n * 3]; _order = new int[n]; _leafOf = new int[n];
            for (long i = 0; i < n * 3L; i++) _pts[i] = xyz[i];
            for (int i = 0; i < n; i++) _order[i] = i;
            Build(0, 0, n);
        }

        private void Build(int node, int lo, int hi)
        {
            _lo[node] = lo; _hi[node] = hi;
            var c = _pts;
            float ax = float.MaxValue, ay = float.MaxValue, az = float.MaxValue, bx = float.MinValue, by = float.MinValue, bz = float.MinValue;
            for (int t = lo; t < hi; t++)
            {
                float x = c[t * 3], y = c[t * 3 + 1], z = c[t * 3 + 2];
                if (x < ax) ax = x; if (x > bx) bx = x; if (y < ay) ay = y; if (y > by) by = y; if (z < az) az = z; if (z > bz) bz = z;
            }
            int b = node * 6; _box[b] = ax; _box[b + 1] = ay; _box[b + 2] = az; _box[b + 3] = bx; _box[b + 4] = by; _box[b + 5] = bz;
            int left = node * 2 + 1;
            if (hi - lo <= Leaf || left + 1 >= _nodes)
            {
                _leaf[node] = true;
                for (int t = lo; t < hi; t++) _leafOf[t] = node;
                return;
            }
            double ex = (double)bx - ax, ey = (double)by - ay, ez = (double)bz - az;
            int axis = ex >= ey && ex >= ez ? 0 : ey >= ez ? 1 : 2;
            int mid = lo + (hi - lo) / 2;
            Select(lo, hi - 1, mid, axis);
            // 只在上面几层并行，总线程数不超过 VisionParallel 上限（嵌套 Invoke 各自的上限不累计）。
            if (hi - lo > 200_000 && 2L * (node + 1) <= Math.Max(2, VisionParallel.MaxDegreeOfParallelism)) Parallel.Invoke(VisionParallel.Options(), () => Build(left, lo, mid), () => Build(left + 1, mid, hi));
            else { Build(left, lo, mid); Build(left + 1, mid, hi); }
        }

        // 快速选择（三数取中，确定性）：把 [lo, hi] 内的点按 axis 坐标重排，使第 k 个就位、左侧不大于它、右侧不小于它。
        private void Select(int lo, int hi, int k, int axis)
        {
            var c = _pts; var order = _order;
            while (hi > lo)
            {
                int m = lo + (hi - lo) / 2;
                float a = c[lo * 3 + axis], b = c[m * 3 + axis], d = c[hi * 3 + axis];
                float pivot = a < b ? (b < d ? b : a < d ? d : a) : (a < d ? a : b < d ? d : b);
                int i = lo, j = hi;
                while (i <= j)
                {
                    while (c[i * 3 + axis] < pivot) i++;
                    while (c[j * 3 + axis] > pivot) j--;
                    if (i <= j)
                    {
                        if (i != j)
                        {
                            int oi = i * 3, oj = j * 3;
                            float t0 = c[oi], t1 = c[oi + 1], t2 = c[oi + 2];
                            c[oi] = c[oj]; c[oi + 1] = c[oj + 1]; c[oi + 2] = c[oj + 2];
                            c[oj] = t0; c[oj + 1] = t1; c[oj + 2] = t2;
                            int t = order[i]; order[i] = order[j]; order[j] = t;
                        }
                        i++; j--;
                    }
                }
                if (k <= j) hi = j; else if (k >= i) lo = i; else return;
            }
        }

        /// <summary>树内第 r 个点的原索引。</summary>
        public int Original(int r) => _order[r];

        /// <summary>树内第 self 个点到 k 个最近邻（不含自身）的平均距离；从所在叶子开始，逐级向上搜索兄弟子树并剪枝。</summary>
        public double MeanNeighborDistance(int self, double[] best, int[] stack)
        {
            var p = _pts; int k = _k;
            double x = p[self * 3], y = p[self * 3 + 1], z = p[self * 3 + 2];
            for (int j = 0; j < k; j++) best[j] = double.MaxValue;
            int node = _leafOf[self];
            ScanLeaf(node, self, x, y, z, best);
            while (node > 0)
            {
                int sibling = (node & 1) == 1 ? node + 1 : node - 1;
                node = (node - 1) >> 1;
                int top = 0; stack[top++] = sibling;
                while (top > 0)
                {
                    int current = stack[--top];
                    if (BoxDistance(current, x, y, z) >= best[k - 1]) continue;
                    if (_leaf[current]) { ScanLeaf(current, self, x, y, z, best); continue; }
                    int left = current * 2 + 1, right = left + 1;
                    // 近的子树后入栈、先处理，尽早收紧第 k 近距离。
                    if (BoxDistance(left, x, y, z) <= BoxDistance(right, x, y, z)) { stack[top++] = right; stack[top++] = left; }
                    else { stack[top++] = left; stack[top++] = right; }
                }
            }
            double sum = 0; for (int j = 0; j < k; j++) sum += Math.Sqrt(best[j]);
            return sum / k;
        }

        private void ScanLeaf(int node, int self, double x, double y, double z, double[] best)
        {
            var p = _pts; int k = _k; double worst = best[k - 1];
            for (int t = _lo[node], e = _hi[node]; t < e; t++)
            {
                if (t == self) continue;
                double dx = p[t * 3] - x, dy = p[t * 3 + 1] - y, dz = p[t * 3 + 2] - z;
                double d2 = dx * dx + dy * dy + dz * dz;
                if (d2 >= worst) continue;
                int q = k - 1; while (q > 0 && best[q - 1] > d2) { best[q] = best[q - 1]; q--; }
                best[q] = d2; worst = best[k - 1];
            }
        }

        private double BoxDistance(int node, double x, double y, double z)
        {
            int b = node * 6; var box = _box;
            double dx = x < box[b] ? box[b] - x : x > box[b + 3] ? x - box[b + 3] : 0;
            double dy = y < box[b + 1] ? box[b + 1] - y : y > box[b + 4] ? y - box[b + 4] : 0;
            double dz = z < box[b + 2] ? box[b + 2] - z : z > box[b + 5] ? z - box[b + 5] : 0;
            return dx * dx + dy * dy + dz * dz;
        }

        /// <summary>查询栈的长度上限（树深 × 2 + 余量）。</summary>
        public int StackSize => 2 * 40 + 8;
    }
}
