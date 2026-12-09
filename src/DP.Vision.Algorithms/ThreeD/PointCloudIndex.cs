using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace DP.Vision.Algorithms;

/// <summary>
/// 点云近邻索引（k-d 树）：只收有效点，k 近邻与半径查询都是精确结果，返回原点云下标。
/// 每层沿包围盒最长轴按中位数二分（结构只取决于点数，大子树并行构建，结果与线程数无关），叶子不超过 12 点，坐标按叶子顺序连续存放。
/// 每个节点记录紧包围盒，查询时按查询点到盒的距离剪枝：查询点远离点云（例如配准初值偏差大、薄片点云上方）时不会退化成遍历大片子树。
/// 建好后只读，可多线程同时查询。供法向估计、聚类、配准、匹配等算子共用。
/// </summary>
public sealed class PointCloudIndex
{
    private const int Leaf = 12;
    private readonly float[] _pts; private readonly int[] _ids;
    private readonly int[] _lo, _hi; private readonly sbyte[] _axis; private readonly float[] _split;
    private readonly float[] _box; // 每节点 minX minY minZ maxX maxY maxZ；空节点为反向盒（距离恒为无穷）。
    private readonly int _depth;
    // 深度最多 31 层（点数 < 2^31），栈最多 2 × 33 项；每线程一份，查询不分配内存。
    private const int StackSize = 72;
    [ThreadStatic] private static int[]? _stack, _one;
    [ThreadStatic] private static double[]? _oneDistance;

    /// <summary>为点云建立索引。</summary><param name="cloud">点云；无效点不进索引。</param>
    public PointCloudIndex(VisionPointCloud cloud) : this(cloud, default) { }

    /// <summary>为点云建立索引，可取消。</summary><param name="cloud">点云；无效点不进索引。</param><param name="token">取消令牌。</param>
    public PointCloudIndex(VisionPointCloud cloud, CancellationToken token) : this(Positions(cloud, out var ids), ids, owned: true, token) { }

    /// <summary>为交错 xyz 坐标建立索引。</summary><param name="xyz">x0 y0 z0 x1 …（会被复制）。</param><param name="ids">每个点对外报告的下标；null 为 0..n−1。</param>
    public PointCloudIndex(float[] xyz, int[]? ids = null) : this(xyz, ids, owned: false, default) { }

    /// <summary>为交错 xyz 坐标建立索引，可取消。</summary><param name="xyz">坐标（会被复制）。</param><param name="ids">对外下标；null 为 0..n−1。</param><param name="token">取消令牌。</param>
    public PointCloudIndex(float[] xyz, int[]? ids, CancellationToken token) : this(xyz, ids, owned: false, token) { }

    private PointCloudIndex(float[] xyz, int[]? ids, bool owned, CancellationToken token)
    {
        if (xyz == null) throw new ArgumentNullException(nameof(xyz));
        if (xyz.Length % 3 != 0) throw new ArgumentException("坐标个数必须是 3 的倍数。", nameof(xyz));
        int n = xyz.Length / 3;
        if (ids != null && ids.Length != n) throw new ArgumentException("下标数与点数不一致。", nameof(ids));
        for (int i = 0; i < xyz.Length; i++) if (xyz[i] - xyz[i] != 0) throw new ArgumentException("坐标必须是有限值。", nameof(xyz));
        Count = n;
        _pts = owned ? xyz : (float[])xyz.Clone(); _ids = ids != null ? (owned ? ids : (int[])ids.Clone()) : new int[n];
        if (ids == null) for (int i = 0; i < n; i++) _ids[i] = i;
        int depth = 0; while (((long)Leaf << depth) < n) depth++;
        _depth = depth;
        int nodes = (2 << depth) - 1;
        _lo = new int[nodes]; _hi = new int[nodes]; _axis = new sbyte[nodes]; _split = new float[nodes]; _box = new float[nodes * 6];
        float ax = float.MaxValue, ay = float.MaxValue, az = float.MaxValue, bx = float.MinValue, by = float.MinValue, bz = float.MinValue;
        for (int t = 0; t < n; t++)
        {
            float x = _pts[t * 3], y = _pts[t * 3 + 1], z = _pts[t * 3 + 2];
            if (x < ax) ax = x; if (x > bx) bx = x; if (y < ay) ay = y; if (y > by) by = y; if (z < az) az = z; if (z > bz) bz = z;
        }
        for (int node = 0; node < nodes; node++) _axis[node] = -2; // -2 = 未使用
        Build(0, 0, n, 0, new[] { ax, ay, az, bx, by, bz }, token);
        token.ThrowIfCancellationRequested();
        Bound();
    }

    /// <summary>自底向上计算各节点紧包围盒（子节点下标总大于父节点，倒序一遍即可）。</summary>
    private void Bound()
    {
        var b = _box; var p = _pts;
        for (int node = _axis.Length - 1; node >= 0; node--)
        {
            int o = node * 6; int axis = _axis[node];
            if (axis == -2 || (axis == -1 && _lo[node] == _hi[node]))
            {
                b[o] = b[o + 1] = b[o + 2] = float.PositiveInfinity; b[o + 3] = b[o + 4] = b[o + 5] = float.NegativeInfinity; continue;
            }
            if (axis == -1)
            {
                float ax = float.MaxValue, ay = float.MaxValue, az = float.MaxValue, bx = float.MinValue, by = float.MinValue, bz = float.MinValue;
                for (int t = _lo[node], e = _hi[node]; t < e; t++)
                {
                    float x = p[t * 3], y = p[t * 3 + 1], z = p[t * 3 + 2];
                    if (x < ax) ax = x; if (x > bx) bx = x; if (y < ay) ay = y; if (y > by) by = y; if (z < az) az = z; if (z > bz) bz = z;
                }
                b[o] = ax; b[o + 1] = ay; b[o + 2] = az; b[o + 3] = bx; b[o + 4] = by; b[o + 5] = bz; continue;
            }
            int l = (node * 2 + 1) * 6, r = l + 6;
            for (int c = 0; c < 3; c++) { b[o + c] = Math.Min(b[l + c], b[r + c]); b[o + 3 + c] = Math.Max(b[l + 3 + c], b[r + 3 + c]); }
        }
    }

    /// <summary>查询点到节点包围盒的距离平方（在盒内为 0；空节点为无穷）。</summary>
    private double BoxDistance(int node, double x, double y, double z)
    {
        var b = _box; int o = node * 6;
        if (b[o] > b[o + 3]) return double.PositiveInfinity;
        double dx = x < b[o] ? b[o] - x : x > b[o + 3] ? x - b[o + 3] : 0;
        double dy = y < b[o + 1] ? b[o + 1] - y : y > b[o + 4] ? y - b[o + 4] : 0;
        double dz = z < b[o + 2] ? b[o + 2] - z : z > b[o + 5] ? z - b[o + 5] : 0;
        return dx * dx + dy * dy + dz * dz;
    }

    /// <summary>索引中的点数（有效点）。</summary>
    public int Count { get; }

    /// <summary>第 rank 个索引点（按内部顺序）的坐标与原下标。</summary>
    internal (float X, float Y, float Z, int Id) At(int rank) => (_pts[rank * 3], _pts[rank * 3 + 1], _pts[rank * 3 + 2], _ids[rank]);

    private static float[] Positions(VisionPointCloud cloud, out int[] ids)
    {
        if (cloud == null) throw new ArgumentNullException(nameof(cloud));
        var all = cloud.ToPositionArray(); var keep = new List<int>(cloud.Count);
        for (int i = 0; i < cloud.Count; i++) { float x = all[i * 3], y = all[i * 3 + 1], z = all[i * 3 + 2]; if (x - x == 0 && y - y == 0 && z - z == 0) keep.Add(i); }
        if (keep.Count == cloud.Count) { ids = keep.ToArray(); return all; }
        var xyz = new float[keep.Count * 3];
        for (int k = 0; k < keep.Count; k++) Array.Copy(all, keep[k] * 3, xyz, k * 3, 3);
        ids = keep.ToArray(); return xyz;
    }

    /// <summary>box = 本节点包围盒上界估计（父盒按分割值截断，不逐点重算），只用来选最长轴。</summary>
    private void Build(int node, int lo, int hi, int level, float[] box, CancellationToken token)
    {
        _lo[node] = lo; _hi[node] = hi;
        if (hi - lo <= Leaf || level >= _depth) { _axis[node] = -1; return; }
        float sx = box[3] - box[0], sy = box[4] - box[1], sz = box[5] - box[2];
        int axis = sx >= sy && sx >= sz ? 0 : sy >= sz ? 1 : 2;
        int mid = lo + (hi - lo) / 2;
        Select(lo, hi - 1, mid, axis);
        float split = _pts[mid * 3 + axis];
        _axis[node] = (sbyte)axis; _split[node] = split;
        var leftBox = (float[])box.Clone(); leftBox[3 + axis] = split;
        var rightBox = (float[])box.Clone(); rightBox[axis] = split;
        int left = node * 2 + 1;
        // 只在上面几层并行，总线程数不超过 VisionParallel 上限（嵌套 Invoke 各自的上限不累计）。
        if (hi - lo > 50_000 && (2L << level) <= Math.Max(2, VisionParallel.MaxDegreeOfParallelism))
        {
            token.ThrowIfCancellationRequested();
            Parallel.Invoke(VisionParallel.Options(token), () => Build(left, lo, mid, level + 1, leftBox, token), () => Build(left + 1, mid, hi, level + 1, rightBox, token));
        }
        else
        {
            if (hi - lo > 50_000) token.ThrowIfCancellationRequested();
            Build(left, lo, mid, level + 1, leftBox, token); Build(left + 1, mid, hi, level + 1, rightBox, token);
        }
    }

    private void Select(int lo, int hi, int k, int axis)
    {
        var p = _pts;
        while (lo < hi)
        {
            float pivot = p[((lo + hi) >> 1) * 3 + axis]; int i = lo, j = hi;
            while (i <= j)
            {
                while (p[i * 3 + axis] < pivot) i++;
                while (p[j * 3 + axis] > pivot) j--;
                if (i <= j) { Swap(i, j); i++; j--; }
            }
            if (k <= j) hi = j; else if (k >= i) lo = i; else return;
        }
    }

    private void Swap(int a, int b)
    {
        var p = _pts;
        for (int c = 0; c < 3; c++) { float t = p[a * 3 + c]; p[a * 3 + c] = p[b * 3 + c]; p[b * 3 + c] = t; }
        int s = _ids[a]; _ids[a] = _ids[b]; _ids[b] = s;
    }

    /// <summary>k 近邻（含与查询点重合的点）。</summary>
    /// <param name="x">查询 X。</param><param name="y">查询 Y。</param><param name="z">查询 Z。</param><param name="k">个数。</param>
    /// <param name="ids">输出原下标，按距离升序，长度 ≥ k。距离并列时取哪个由树的遍历顺序决定（同一点云、同一查询结果总是相同）。</param><param name="squaredDistances">输出距离平方，长度 ≥ k。</param>
    /// <param name="maxSquaredDistance">只找这个距离平方以内的；默认不限。</param><returns>找到的个数（≤ k）。</returns>
    public int KNearest(double x, double y, double z, int k, int[] ids, double[] squaredDistances, double maxSquaredDistance = double.PositiveInfinity)
    {
        if (k < 1) throw new ArgumentOutOfRangeException(nameof(k));
        if (ids == null || ids.Length < k) throw new ArgumentException("输出数组太短。", nameof(ids));
        if (squaredDistances == null || squaredDistances.Length < k) throw new ArgumentException("输出数组太短。", nameof(squaredDistances));
        int found = KNearestRanks(x, y, z, k, ids, squaredDistances, maxSquaredDistance);
        for (int j = 0; j < found; j++) ids[j] = _ids[ids[j]];
        return found;
    }

    /// <summary>内部点坐标（按索引内部顺序，xyz 交错）。只读。</summary>
    internal float[] Points => _pts;
    /// <summary>内部顺序 → 原下标。只读。</summary>
    internal int[] Ids => _ids;

    /// <summary>同 <see cref="KNearest"/>，但输出内部顺序号（坐标在 <see cref="Points"/> 中连续）。</summary>
    internal int KNearestRanks(double x, double y, double z, int k, int[] ranks, double[] squaredDistances, double maxSquaredDistance = double.PositiveInfinity)
    {
        if (Count == 0) return 0;
        var q = new Query { X = x, Y = y, Z = z, K = k, Ranks = ranks, D2 = squaredDistances, Worst = maxSquaredDistance };
        Search(ref q, 0);
        return q.Found;
    }

    private struct Query
    {
        public double X, Y, Z, Worst; public int K, Found; public int[] Ranks; public double[] D2;
    }

    /// <summary>按查询点到子树紧包围盒的距离剪枝；近侧先查。</summary>
    private void Search(ref Query q, int node)
    {
        while (true)
        {
            double box = BoxDistance(node, q.X, q.Y, q.Z);
            if (box > q.Worst || (q.Found == q.K && box >= q.D2[q.K - 1])) return;
            int axis = _axis[node];
            if (axis < 0)
            {
                var p = _pts;
                for (int t = _lo[node], e = _hi[node]; t < e; t++)
                {
                    double dx = p[t * 3] - q.X, dy = p[t * 3 + 1] - q.Y, dz = p[t * 3 + 2] - q.Z, d2 = dx * dx + dy * dy + dz * dz;
                    if (d2 > q.Worst) continue;
                    int k = q.K;
                    if (q.Found == k && d2 >= q.D2[k - 1]) continue;
                    int at = q.Found < k ? q.Found++ : k - 1;
                    while (at > 0 && q.D2[at - 1] > d2) { q.D2[at] = q.D2[at - 1]; q.Ranks[at] = q.Ranks[at - 1]; at--; }
                    q.D2[at] = d2; q.Ranks[at] = t;
                    if (q.Found == k && q.D2[k - 1] < q.Worst) q.Worst = q.D2[k - 1];
                }
                return;
            }
            double diff = (axis == 0 ? q.X : axis == 1 ? q.Y : q.Z) - _split[node];
            int near = node * 2 + 1 + (diff >= 0 ? 1 : 0), far = node * 2 + 2 - (diff >= 0 ? 1 : 0);
            Search(ref q, near);
            node = far;
        }
    }

    /// <summary>最近点；空索引返回 -1。</summary>
    /// <param name="x">X。</param><param name="y">Y。</param><param name="z">Z。</param><param name="squaredDistance">距离平方。</param><returns>原下标。</returns>
    public int Nearest(double x, double y, double z, out double squaredDistance)
    {
        var ids = _one ??= new int[1]; var ds = _oneDistance ??= new double[1];
        if (KNearest(x, y, z, 1, ids, ds) == 0) { squaredDistance = double.PositiveInfinity; return -1; }
        squaredDistance = ds[0]; return ids[0];
    }

    /// <summary>半径内的全部点（含距离正好等于半径的），按原下标升序加入 result（先清空）。</summary>
    /// <param name="x">X。</param><param name="y">Y。</param><param name="z">Z。</param><param name="radius">半径。</param><param name="result">输出。</param><returns>个数。</returns>
    public int Radius(double x, double y, double z, double radius, List<int> result)
    {
        if (result == null) throw new ArgumentNullException(nameof(result));
        if (!(radius >= 0) || double.IsInfinity(radius)) throw new ArgumentOutOfRangeException(nameof(radius));
        result.Clear();
        double r2 = radius * radius;
        var stack = _stack ??= new int[StackSize];
        int top = 0; stack[top++] = 0;
        var p = _pts;
        while (top > 0)
        {
            int node = stack[--top];
            if (BoxDistance(node, x, y, z) > r2) continue;
            int axis = _axis[node];
            if (axis < 0)
            {
                for (int t = _lo[node], e = _hi[node]; t < e; t++)
                {
                    double dx = p[t * 3] - x, dy = p[t * 3 + 1] - y, dz = p[t * 3 + 2] - z;
                    if (dx * dx + dy * dy + dz * dz <= r2) result.Add(_ids[t]);
                }
                continue;
            }
            double diff = (axis == 0 ? x : axis == 1 ? y : z) - _split[node];
            if (diff <= radius) stack[top++] = node * 2 + 1;
            if (diff >= -radius) stack[top++] = node * 2 + 2;
        }
        result.Sort();
        return result.Count;
    }
}
