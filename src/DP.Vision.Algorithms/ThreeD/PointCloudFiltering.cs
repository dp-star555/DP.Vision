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
    /// <summary>体素质心下采样：体素 = floor(坐标/边长)；每个体素输出内部点的坐标均值，强度/颜色取均值，法向取均值后单位化。</summary>
    /// <param name="cloud">只含有效点的点云。</param><param name="voxelSize">体素边长。</param><param name="token">取消。</param><returns>无序点云。</returns>
    public static VisionPointCloud VoxelDownsample(VisionPointCloud cloud, double voxelSize, CancellationToken token = default)
    {
        if (cloud == null) throw new ArgumentNullException(nameof(cloud));
        if (!(voxelSize > 0) || double.IsInfinity(voxelSize)) throw new ArgumentOutOfRangeException(nameof(voxelSize));
        var xyz = cloud.ToPositionArray(); var it = cloud.ToIntensityArray(); var nm = cloud.ToNormalArray(); var rgb = cloud.ToColorArray();
        var map = new Dictionary<(long, long, long), int>();
        var sums = new List<double[]>(); int width = 3 + (it != null ? 1 : 0) + (nm != null ? 3 : 0) + (rgb != null ? 3 : 0);
        var counts = new List<int>();
        for (int i = 0; i < cloud.Count; i++)
        {
            if ((i & 0xffff) == 0) token.ThrowIfCancellationRequested();
            double x = xyz[i * 3], y = xyz[i * 3 + 1], z = xyz[i * 3 + 2];
            if (double.IsNaN(x) || double.IsNaN(y) || double.IsNaN(z)) continue;
            var key = ((long)Math.Floor(x / voxelSize), (long)Math.Floor(y / voxelSize), (long)Math.Floor(z / voxelSize));
            if (!map.TryGetValue(key, out int slot)) { slot = sums.Count; map[key] = slot; sums.Add(new double[width]); counts.Add(0); }
            var s = sums[slot]; int o = 3;
            s[0] += x; s[1] += y; s[2] += z;
            if (it != null) s[o++] += it[i];
            if (nm != null) { s[o++] += nm[i * 3]; s[o++] += nm[i * 3 + 1]; s[o++] += nm[i * 3 + 2]; }
            if (rgb != null) { s[o++] += rgb[i * 3]; s[o++] += rgb[i * 3 + 1]; s[o++] += rgb[i * 3 + 2]; }
            counts[slot]++;
        }
        int n = sums.Count;
        var p = new float[n * 3]; var pi = it == null ? null : new float[n]; var pn = nm == null ? null : new float[n * 3]; var pc = rgb == null ? null : new byte[n * 3];
        for (int k = 0; k < n; k++)
        {
            var s = sums[k]; double c = counts[k]; int o = 3;
            p[k * 3] = (float)(s[0] / c); p[k * 3 + 1] = (float)(s[1] / c); p[k * 3 + 2] = (float)(s[2] / c);
            if (pi != null) pi[k] = (float)(s[o++] / c);
            if (pn != null)
            {
                double a = s[o++], b = s[o++], d = s[o++], l = Math.Sqrt(a * a + b * b + d * d); if (l > 0) { a /= l; b /= l; d /= l; }
                pn[k * 3] = (float)a; pn[k * 3 + 1] = (float)b; pn[k * 3 + 2] = (float)d;
            }
            if (pc != null) { pc[k * 3] = (byte)Math.Round(s[o++] / c); pc[k * 3 + 1] = (byte)Math.Round(s[o++] / c); pc[k * 3 + 2] = (byte)Math.Round(s[o++] / c); }
        }
        return VisionPointCloud.Adopt(p, 0, 0, pi, pn, pc, cloud.Unit);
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
        var xyz = cloud.ToPositionArray();
        var grid = new UniformGrid(xyz, neighbors);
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

    /// <summary>k 近邻用的均匀网格：格边长按包围盒与点数估计，使每格平均约 k/2 个点。</summary>
    private sealed class UniformGrid
    {
        private readonly float[] _xyz; private readonly int _k; private readonly double _cell, _minX, _minY, _minZ;
        private readonly Dictionary<long, int> _start = new Dictionary<long, int>(); private readonly int[] _order; private readonly int[] _cellOf;
        private readonly long _nx, _ny;
        private readonly Dictionary<long, int> _end = new Dictionary<long, int>();

        public UniformGrid(float[] xyz, int k)
        {
            _xyz = xyz; _k = k; int n = xyz.Length / 3;
            double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
            for (int i = 0; i < n; i++)
            {
                double x = xyz[i * 3], y = xyz[i * 3 + 1], z = xyz[i * 3 + 2];
                if (x < minX) minX = x; if (x > maxX) maxX = x; if (y < minY) minY = y; if (y > maxY) maxY = y; if (z < minZ) minZ = z; if (z > maxZ) maxZ = z;
            }
            double ex = maxX - minX, ey = maxY - minY, ez = maxZ - minZ;
            // 工业点云多为 2.5D 表面：按最大两个跨度的面积估计点间距；体积型点云会多搜几圈，结果不变。
            var spans = new[] { ex, ey, ez }; Array.Sort(spans);
            double area = Math.Max(spans[1] * spans[2], 1e-12);
            double cell = Math.Sqrt(area / n * Math.Max(1, k / 2.0));
            if (!(cell > 0) || double.IsInfinity(cell)) cell = 1;
            cell = Math.Max(cell, Math.Max(spans[2], 1e-9) / 1_000_000);
            _cell = cell; _minX = minX; _minY = minY; _minZ = minZ;
            _nx = (long)(ex / cell) + 1; _ny = (long)(ey / cell) + 1;
            _cellOf = new int[n]; var keys = new long[n];
            for (int i = 0; i < n; i++) keys[i] = Key(Cx(xyz[i * 3]), Cy(xyz[i * 3 + 1]), Cz(xyz[i * 3 + 2]));
            _order = new int[n]; for (int i = 0; i < n; i++) _order[i] = i;
            var sortedKeys = (long[])keys.Clone();
            Array.Sort(sortedKeys, _order);
            for (int i = 0; i < n; i++)
            {
                if (i == 0 || sortedKeys[i] != sortedKeys[i - 1]) _start[sortedKeys[i]] = i;
                _end[sortedKeys[i]] = i + 1;
            }
        }

        private long Cx(double x) => (long)((x - _minX) / _cell);
        private long Cy(double y) => (long)((y - _minY) / _cell);
        private long Cz(double z) => (long)((z - _minZ) / _cell);
        private long Key(long cx, long cy, long cz) => (cz * _ny + cy) * _nx + cx;

        /// <summary>第 i 点到 k 个最近邻的平均距离；best 为调用线程复用的缓冲。</summary>
        public double MeanNeighborDistance(int i, double[] best)
        {
            double x = _xyz[i * 3], y = _xyz[i * 3 + 1], z = _xyz[i * 3 + 2];
            long cx = Cx(x), cy = Cy(y), cz = Cz(z);
            for (int j = 0; j < _k; j++) best[j] = double.MaxValue;
            int found = 0;
            for (int ring = 0; ; ring++)
            {
                for (long dz = -ring; dz <= ring; dz++)
                    for (long dy = -ring; dy <= ring; dy++)
                        for (long dx = -ring; dx <= ring; dx++)
                        {
                            if (Math.Max(Math.Abs(dx), Math.Max(Math.Abs(dy), Math.Abs(dz))) != ring) continue;
                            long gx = cx + dx, gy = cy + dy, gz = cz + dz;
                            if (gx < 0 || gy < 0 || gz < 0 || gx >= _nx || gy >= _ny) continue;
                            long key = Key(gx, gy, gz);
                            if (!_start.TryGetValue(key, out int s)) continue;
                            int e = _end[key];
                            for (int t = s; t < e; t++)
                            {
                                int j = _order[t]; if (j == i) continue;
                                double ddx = _xyz[j * 3] - x, ddy = _xyz[j * 3 + 1] - y, ddz = _xyz[j * 3 + 2] - z;
                                double d2 = ddx * ddx + ddy * ddy + ddz * ddz;
                                if (d2 >= best[_k - 1]) continue;
                                int p = _k - 1; while (p > 0 && best[p - 1] > d2) { best[p] = best[p - 1]; p--; }
                                best[p] = d2; found++;
                            }
                        }
                // 第 ring 圈搜完后，未搜索的点距离至少 ring×cell；第 k 近已不超过它即可停止。
                double bound = ring * _cell;
                if (found >= _k && best[_k - 1] <= bound * bound) break;
                if (ring > 2_000_000) break;
            }
            double sum = 0; for (int j = 0; j < _k; j++) sum += Math.Sqrt(best[j]);
            return sum / _k;
        }
    }
}
