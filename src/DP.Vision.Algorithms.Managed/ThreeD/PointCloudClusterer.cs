using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace DP.Vision.Algorithms;

/// <summary>
/// 托管欧氏聚类（<c>managed.3d-cluster</c>）：格子边长 = 容差/√3，同一格内的点两两距离不超过容差，天然连通，
/// 于是并查集只在格子之间做：相邻（±2 格内）的两格只要有一对点距离 ≤ 容差就合并，找到一对立刻停止。
/// 并查集用无锁 CAS（根总是较小的格号），连通分量与执行顺序无关；输出按点数降序、最小下标升序，结果确定。
/// </summary>
public sealed class PointCloudClusterer : IPointCloudClusterer
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "managed.3d-cluster";
    private const long MaxCells = 1L << 21;

    /// <inheritdoc/>
    public PointCloudClusterResult Cluster(VisionPointCloud cloud, PointCloudClusterOptions options, CancellationToken token = default)
    {
        if (cloud == null) throw new ArgumentNullException(nameof(cloud));
        if (options == null) throw new ArgumentNullException(nameof(options));
        options.Validate();
        var all = cloud.ToPositionArray();
        int total = cloud.Count, parts = Math.Max(1, Math.Min(64, total >> 16));
        var partValid = new List<int>[parts]; var partBox = new double[parts][];
        Parallel.For(0, parts, new ParallelOptions { CancellationToken = token }, k =>
        {
            var list = new List<int>(); double ax = double.MaxValue, ay = double.MaxValue, az = double.MaxValue, bx0 = double.MinValue, by0 = double.MinValue, bz0 = double.MinValue;
            for (int i = (int)((long)total * k / parts), e = (int)((long)total * (k + 1) / parts); i < e; i++)
            {
                float x = all[i * 3], y = all[i * 3 + 1], z = all[i * 3 + 2];
                if (x - x != 0 || y - y != 0 || z - z != 0) continue;
                list.Add(i);
                if (x < ax) ax = x; if (x > bx0) bx0 = x; if (y < ay) ay = y; if (y > by0) by0 = y; if (z < az) az = z; if (z > bz0) bz0 = z;
            }
            partValid[k] = list; partBox[k] = new[] { ax, ay, az, bx0, by0, bz0 };
        });
        var valid = new List<int>(total); foreach (var part in partValid) valid.AddRange(part);
        int n = valid.Count;
        if (n == 0) return new PointCloudClusterResult(Array.Empty<PointCloudCluster>(), 0, 0, 0, 0);
        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
        foreach (var box in partBox)
        {
            minX = Math.Min(minX, box[0]); minY = Math.Min(minY, box[1]); minZ = Math.Min(minZ, box[2]);
            maxX = Math.Max(maxX, box[3]); maxY = Math.Max(maxY, box[4]); maxZ = Math.Max(maxZ, box[5]);
        }
        double tol = options.Tolerance, cell = tol / Math.Sqrt(3) * (1 - 1e-12), tol2 = tol * tol;
        if ((maxX - minX) / cell >= MaxCells || (maxY - minY) / cell >= MaxCells || (maxZ - minZ) / cell >= MaxCells)
            throw new ArgumentOutOfRangeException(nameof(options), "连接距离相对点云范围太小（每轴超过 200 万格），请加大容差或先裁剪。");
        // 每轴只用实际需要的位数拼键，LSD 基数排序（稳定：同格内保持原下标升序）。
        int bx = BitsFor((long)((maxX - minX) / cell)), by = BitsFor((long)((maxY - minY) / cell)), bz = BitsFor((long)((maxZ - minZ) / cell));
        int shiftY = bx, shiftZ = bx + by;
        var keys = new long[n]; var order = new int[n];
        Parallel.For(0, n, new ParallelOptions { CancellationToken = token }, t =>
        {
            int i = valid[t];
            long ix = (long)((all[i * 3] - minX) / cell), iy = (long)((all[i * 3 + 1] - minY) / cell), iz = (long)((all[i * 3 + 2] - minZ) / cell);
            keys[t] = (iz << shiftZ) | (iy << shiftY) | ix; order[t] = i;
        });
        RadixSort(keys, order, bx + by + bz);
        var cellStart = new List<int>(); var cellKey = new List<long>();
        for (int t = 0; t < n; t++) if (t == 0 || keys[t] != keys[t - 1]) { cellStart.Add(t); cellKey.Add(keys[t]); }
        int cells = cellStart.Count; cellStart.Add(n);
        var starts = cellStart.ToArray(); var cellKeys = cellKey.ToArray();
        keys = null!;
        var pts = new float[n * 3];
        for (int t = 0; t < n; t++) { int i = order[t]; pts[t * 3] = all[i * 3]; pts[t * 3 + 1] = all[i * 3 + 1]; pts[t * 3 + 2] = all[i * 3 + 2]; }
        long maskX = (1L << bx) - 1, maskY = (1L << by) - 1, maxIx = maskX, maxIy = maskY;
        // 只看“键更大”的一半邻格：(dz, dy) 13 行，每行 dx 连续五格是一段连续键区间。
        var rows = new List<(int Dz, int Dy)>();
        for (int dz = 0; dz <= 2; dz++) for (int dy = dz == 0 ? 0 : -2; dy <= 2; dy++) rows.Add((dz, dy));
        var parent = new int[cells];
        for (int c = 0; c < cells; c++) parent[c] = c;
        int chunks = Math.Max(1, Math.Min(256, cells / 1024));
        Parallel.For(0, chunks, new ParallelOptions { CancellationToken = token }, chunk =>
        {
            int first = (int)((long)cells * chunk / chunks), end = (int)((long)cells * (chunk + 1) / chunks);
            // 每行一个游标：c 递增时目标键单调递增，游标只前进，不用每格二分。
            var cursor = new int[rows.Count];
            for (int r = 0; r < rows.Count; r++) cursor[r] = -1;
            for (int c = first; c < end; c++)
            {
                long key = cellKeys[c];
                long ix = key & maskX, iy = (key >> shiftY) & maskY, iz = key >> shiftZ;
                for (int r = 0; r < rows.Count; r++)
                {
                    var (dz, dy) = rows[r];
                    long jy = iy + dy, jz = iz + dz;
                    if (jy < 0 || jy > maxIy) continue;
                    int dxFrom = dz == 0 && dy == 0 ? 1 : -2;
                    long lowX = Math.Max(0, ix + dxFrom), highX = Math.Min(maxIx, ix + 2);
                    if (lowX > highX) continue;
                    long baseKey = (jz << shiftZ) | (jy << shiftY);
                    long lowKey = baseKey | lowX, highKey = baseKey | highX;
                    int at = cursor[r];
                    if (at < 0) { at = Array.BinarySearch(cellKeys, lowKey); if (at < 0) at = ~at; }
                    else while (at < cells && cellKeys[at] < lowKey) at++;
                    cursor[r] = at;
                    for (int other = at; other < cells && cellKeys[other] <= highKey; other++)
                    {
                        long dx = (cellKeys[other] & maskX) - ix;
                        // 两格最近距离下界：每轴相隔 |d|−1 格。
                        double gx = Math.Max(0, Math.Abs(dx) - 1) * cell, gy = Math.Max(0, Math.Abs(dy) - 1) * cell, gz = Math.Max(0, dz - 1) * cell;
                        if (gx * gx + gy * gy + gz * gz > tol2) continue;
                        if (Find(parent, c) == Find(parent, other)) continue;
                        if (Touch(pts, starts[c], starts[c + 1], starts[other], starts[other + 1], tol2)) Union(parent, c, other);
                    }
                }
            }
        });
        // 各格归到根；根是分量里最小的格号。分量按点数降序、最小原下标升序。
        var rootOf = new int[cells]; var size = new int[cells]; var minIndex = new int[cells];
        for (int c = 0; c < cells; c++) minIndex[c] = int.MaxValue;
        var roots = new List<int>();
        for (int c = 0; c < cells; c++)
        {
            int r = Find(parent, c); rootOf[c] = r;
            if (r == c) roots.Add(c);
            size[r] += starts[c + 1] - starts[c];
            int first = order[starts[c]];
            if (first < minIndex[r]) minIndex[r] = first;
        }
        roots.Sort((a, b) => size[a] != size[b] ? size[b].CompareTo(size[a]) : minIndex[a].CompareTo(minIndex[b]));
        int noise = 0, oversized = 0, dropped = 0;
        var chosen = new List<int>();
        foreach (int r in roots)
        {
            int s = size[r];
            if (s < options.MinPoints) noise += s;
            else if (s > options.MaxPoints) oversized += s;
            else if (chosen.Count >= options.MaxClusters) dropped++;
            else chosen.Add(r);
        }
        var slot = new int[cells]; for (int c = 0; c < cells; c++) slot[c] = -1;
        for (int k = 0; k < chosen.Count; k++) slot[chosen[k]] = k;
        // 每点的类号，再按原下标升序分发，各类下标天然有序，不用再排序。
        var label = new int[total];
        for (int i = 0; i < total; i++) label[i] = -1;
        Parallel.For(0, cells, new ParallelOptions { CancellationToken = token }, c =>
        {
            int k = slot[rootOf[c]]; if (k < 0) return;
            for (int t = starts[c]; t < starts[c + 1]; t++) label[order[t]] = k;
        });
        var members = new int[chosen.Count][]; var fill = new int[chosen.Count];
        for (int k = 0; k < chosen.Count; k++) members[k] = new int[size[chosen[k]]];
        for (int i = 0; i < total; i++) { int k = label[i]; if (k >= 0) members[k][fill[k]++] = i; }
        var clusters = new PointCloudCluster[chosen.Count];
        Parallel.For(0, chosen.Count, new ParallelOptions { CancellationToken = token }, k =>
        {
            clusters[k] = Describe(all, members[k]);
        });
        return new PointCloudClusterResult(clusters, n, noise, oversized, dropped);
    }

    private static int BitsFor(long max) { int b = 1; while (b < 62 && (1L << b) <= max) b++; return b; }

    /// <summary>稳定 LSD 基数排序（每趟 11 位），键只用低 bits 位。分块并行计数与分发，块按顺序占位，仍然稳定。</summary>
    internal static void RadixSort(long[] keys, int[] items, int bits)
    {
        int n = keys.Length; const int Digit = 11, Buckets = 1 << Digit;
        int parts = Math.Max(1, Math.Min(32, n >> 16));
        var k2 = new long[n]; var i2 = new int[n];
        var counts = new int[parts][];
        for (int p = 0; p < parts; p++) counts[p] = new int[Buckets];
        for (int shift = 0; shift < bits; shift += Digit)
        {
            var src = keys; var srcItems = items; int sh = shift;
            Parallel.For(0, parts, p =>
            {
                var count = counts[p]; Array.Clear(count, 0, Buckets);
                for (int t = (int)((long)n * p / parts), e = (int)((long)n * (p + 1) / parts); t < e; t++) count[(int)((src[t] >> sh) & (Buckets - 1))]++;
            });
            int offset = 0;
            for (int b = 0; b < Buckets; b++)
                for (int p = 0; p < parts; p++) { int c = counts[p][b]; counts[p][b] = offset; offset += c; }
            Parallel.For(0, parts, p =>
            {
                var at = counts[p];
                for (int t = (int)((long)n * p / parts), e = (int)((long)n * (p + 1) / parts); t < e; t++) { int d = (int)((src[t] >> sh) & (Buckets - 1)); int to = at[d]++; k2[to] = src[t]; i2[to] = srcItems[t]; }
            });
            Array.Copy(k2, keys, n); Array.Copy(i2, items, n);
        }
    }

    private static bool Touch(float[] p, int a0, int a1, int b0, int b1, double tol2)
    {
        for (int i = a0; i < a1; i++)
        {
            double x = p[i * 3], y = p[i * 3 + 1], z = p[i * 3 + 2];
            for (int j = b0; j < b1; j++)
            {
                double dx = p[j * 3] - x, dy = p[j * 3 + 1] - y, dz = p[j * 3 + 2] - z;
                if (dx * dx + dy * dy + dz * dz <= tol2) return true;
            }
        }
        return false;
    }

    private static int Find(int[] parent, int x)
    {
        while (true)
        {
            int p = Volatile.Read(ref parent[x]);
            if (p == x) return x;
            int g = Volatile.Read(ref parent[p]);
            if (g != p) Interlocked.CompareExchange(ref parent[x], g, p); // 路径减半
            x = p;
        }
    }

    private static void Union(int[] parent, int a, int b)
    {
        while (true)
        {
            int ra = Find(parent, a), rb = Find(parent, b);
            if (ra == rb) return;
            if (ra > rb) (ra, rb) = (rb, ra);
            // 较大的根挂到较小的根下；失败说明 rb 刚被别人挂走，重试。
            if (Interlocked.CompareExchange(ref parent[rb], ra, rb) == rb) return;
        }
    }

    internal static PointCloudCluster Describe(float[] all, int[] idx)
    {
        int m = idx.Length;
        double cx = 0, cy = 0, cz = 0;
        double ax = double.MaxValue, ay = double.MaxValue, az = double.MaxValue, bx = double.MinValue, by = double.MinValue, bz = double.MinValue;
        foreach (int i in idx)
        {
            double x = all[i * 3], y = all[i * 3 + 1], z = all[i * 3 + 2]; cx += x; cy += y; cz += z;
            if (x < ax) ax = x; if (x > bx) bx = x; if (y < ay) ay = y; if (y > by) by = y; if (z < az) az = z; if (z > bz) bz = z;
        }
        cx /= m; cy /= m; cz /= m;
        double xx = 0, xy = 0, xz = 0, yy = 0, yz = 0, zz = 0;
        foreach (int i in idx) { double dx = all[i * 3] - cx, dy = all[i * 3 + 1] - cy, dz = all[i * 3 + 2] - cz; xx += dx * dx; xy += dx * dy; xz += dx * dz; yy += dy * dy; yz += dy * dz; zz += dz * dz; }
        var axes = SymmetricEigen.Vectors(xx, xy, xz, yy, yz, zz);
        double[] lo = { double.MaxValue, double.MaxValue, double.MaxValue }, hi = { double.MinValue, double.MinValue, double.MinValue };
        foreach (int i in idx)
        {
            double dx = all[i * 3] - cx, dy = all[i * 3 + 1] - cy, dz = all[i * 3 + 2] - cz;
            for (int a = 0; a < 3; a++) { double t = dx * axes[a].X + dy * axes[a].Y + dz * axes[a].Z; if (t < lo[a]) lo[a] = t; if (t > hi[a]) hi[a] = t; }
        }
        double ox = cx, oy = cy, oz = cz;
        for (int a = 0; a < 3; a++) { double mid = (lo[a] + hi[a]) / 2; ox += axes[a].X * mid; oy += axes[a].Y * mid; oz += axes[a].Z * mid; }
        var box = new OrientedBox3D(new Point3D(ox, oy, oz), axes[0], axes[1], axes[2], hi[0] - lo[0], hi[1] - lo[1], hi[2] - lo[2]);
        return new PointCloudCluster(idx, new Point3D(cx, cy, cz), new Box3D(new Point3D(ax, ay, az), new Point3D(bx, by, bz)), box);
    }
}

/// <summary>3×3 对称矩阵特征分解（Jacobi），特征向量按特征值从大到小，组成右手系。</summary>
internal static class SymmetricEigen
{
    public static Point3D[] Vectors(double xx, double xy, double xz, double yy, double yz, double zz) => Decompose(xx, xy, xz, yy, yz, zz).Vectors;

    public static (double[] Values, Point3D[] Vectors) Decompose(double xx, double xy, double xz, double yy, double yz, double zz)
    {
        double a00 = xx, a01 = xy, a02 = xz, a11 = yy, a12 = yz, a22 = zz;
        var a = new[,] { { a00, a01, a02 }, { a01, a11, a12 }, { a02, a12, a22 } };
        var v = new double[,] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };
        for (int sweep = 0; sweep < 50; sweep++)
        {
            double off = Math.Abs(a[0, 1]) + Math.Abs(a[0, 2]) + Math.Abs(a[1, 2]);
            double scale = Math.Abs(a[0, 0]) + Math.Abs(a[1, 1]) + Math.Abs(a[2, 2]);
            if (off <= 1e-15 * Math.Max(scale, 1e-300)) break;
            for (int p = 0; p < 2; p++)
                for (int q = p + 1; q < 3; q++)
                {
                    if (a[p, q] == 0) continue;
                    double theta = (a[q, q] - a[p, p]) / (2 * a[p, q]);
                    double t = theta == 0 ? 1 : Math.Sign(theta) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1));
                    double c = 1 / Math.Sqrt(t * t + 1), s = t * c;
                    for (int k = 0; k < 3; k++) { double akp = a[k, p], akq = a[k, q]; a[k, p] = c * akp - s * akq; a[k, q] = s * akp + c * akq; }
                    for (int k = 0; k < 3; k++) { double apk = a[p, k], aqk = a[q, k]; a[p, k] = c * apk - s * aqk; a[q, k] = s * apk + c * aqk; }
                    for (int k = 0; k < 3; k++) { double vkp = v[k, p], vkq = v[k, q]; v[k, p] = c * vkp - s * vkq; v[k, q] = s * vkp + c * vkq; }
                }
        }
        var order = new[] { 0, 1, 2 };
        Array.Sort(order, (i, j) => a[j, j].CompareTo(a[i, i]));
        var vectors = new Point3D[3]; var values = new double[3];
        for (int k = 0; k < 3; k++)
        {
            int c = order[k]; values[k] = a[c, c];
            // 符号规范：最大分量为正，结果确定。
            double x = v[0, c], y = v[1, c], z = v[2, c];
            double big = Math.Abs(x) >= Math.Abs(y) && Math.Abs(x) >= Math.Abs(z) ? x : Math.Abs(y) >= Math.Abs(z) ? y : z;
            if (big < 0) { x = -x; y = -y; z = -z; }
            vectors[k] = new Point3D(x, y, z);
        }
        // 第三轴取前两轴叉积，保证右手系。
        var e1 = vectors[0]; var e2 = vectors[1];
        vectors[2] = new Point3D(e1.Y * e2.Z - e1.Z * e2.Y, e1.Z * e2.X - e1.X * e2.Z, e1.X * e2.Y - e1.Y * e2.X);
        return (values, vectors);
    }
}
