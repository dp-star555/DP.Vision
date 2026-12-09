using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace DP.Vision.Algorithms;

/// <summary>
/// 托管共面度（<c>managed.3d-coplanarity</c>）：各特征并行取代表点；贴合面用线性规划求
/// “各特征中心重心正上方的上凸包面”：max Σλᵢzᵢ，s.t. Σλᵢ(xᵢ, yᵢ) = 重心，Σλᵢ = 1，λ ≥ 0。
/// 最优基的三个特征就是支撑三角形，其对偶就是一个所有特征都不高于它的平面。三个变量行的单纯形，Bland 规则防循环。
/// </summary>
public sealed class CoplanarityMeasurer : ICoplanarityMeasurer
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "managed.3d-coplanarity";
    /// <summary>特征数上限。</summary>
    public const int MaxFeatures = 100_000;

    /// <inheritdoc/>
    public CoplanarityResult Measure(VisionHeightMap map, IReadOnlyList<RegionGeometry> features, CoplanarityOptions? options = null, CancellationToken token = default)
    {
        if (map == null) throw new ArgumentNullException(nameof(map));
        if (features == null) throw new ArgumentNullException(nameof(features));
        options ??= new CoplanarityOptions();
        options.Validate();
        if (features.Count > MaxFeatures) throw new ArgumentOutOfRangeException(nameof(features), "特征太多。");
        int n = features.Count;
        for (int i = 0; i < n; i++)
        {
            if (features[i] == null) throw new ArgumentException($"第 {i} 个特征为空。", nameof(features));
            foreach (var run in features[i].Runs)
                if (run.Row < 0 || run.Row >= map.Height || run.Start < 0 || run.EndExclusive > map.Width) throw new ArgumentOutOfRangeException(nameof(features), $"第 {i} 个特征越出高度图。");
        }
        var points = new Point3D[n]; var centers = new PointD[n]; var valid = new int[n]; var pixels = new int[n];
        using var lease = map.AcquireHeights();
        IntPtr heightsPtr = lease.Heights;
        int w = map.Width, h = map.Height;
        Parallel.For(0, n, new ParallelOptions { CancellationToken = token }, () => new List<float>(), (i, _, heights) =>
        {
            heights.Clear(); double sc = 0, sr = 0; long total = 0;
            unsafe
            {
                float* all = (float*)heightsPtr;
                foreach (var run in features[i].Runs)
                {
                    float* line = all + (long)run.Row * w;
                    for (int c = run.Start; c < run.EndExclusive; c++)
                    {
                        float z = line[c];
                        if (float.IsNaN(z) || float.IsInfinity(z)) continue;
                        heights.Add(z); sc += c; sr += run.Row;
                    }
                    total += run.EndExclusive - run.Start;
                }
            }
            int m = heights.Count; valid[i] = m; pixels[i] = (int)Math.Min(int.MaxValue, total);
            if (m == 0 || m < options.MinValidPoints) { points[i] = new Point3D(double.NaN, double.NaN, double.NaN); centers[i] = Center(features[i]); return heights; }
            double col = sc / m, row = sr / m;
            centers[i] = new PointD(col + .5, row + .5);
            points[i] = new Point3D(map.OffsetX + col * map.ScaleX, map.OffsetY + row * map.ScaleY, Representative(heights, options));
            return heights;
        }, _ => { });
        var used = new List<int>();
        for (int i = 0; i < n; i++) if (points[i].IsValid) used.Add(i);
        if (used.Count < 3 && options.Reference != ECoplanarityReference.Given) throw new InvalidOperationException($"有效特征只有 {used.Count} 个，至少需要 3 个。");
        VisionPlane plane; int[] seating = Array.Empty<int>();
        switch (options.Reference)
        {
            case ECoplanarityReference.Given: plane = options.Plane!; break;
            case ECoplanarityReference.LeastSquares: plane = LeastSquares(points, used); break;
            default: plane = Seating(points, used, options.SeatingSide == ESeatingSide.Bottom, out seating); break;
        }
        var result = new CoplanarityFeature[n];
        for (int i = 0; i < n; i++)
            result[i] = new CoplanarityFeature(i, centers[i], points[i], points[i].IsValid ? plane.SignedDistance(points[i]) : double.NaN, valid[i], pixels[i], Array.IndexOf(seating, i) >= 0);
        return new CoplanarityResult(result, plane, options.Reference, map.Unit);
    }

    private static PointD Center(RegionGeometry region)
    {
        double sc = 0, sr = 0; long n = 0;
        foreach (var run in region.Runs) { long len = run.EndExclusive - run.Start; sc += (run.Start + run.EndExclusive) * .5 * len; sr += (run.Row + .5) * len; n += len; }
        return n == 0 ? new PointD(0, 0) : new PointD(sc / n, sr / n);
    }

    internal static double Representative(List<float> heights, CoplanarityOptions options)
    {
        switch (options.FeatureHeight)
        {
            case EFeatureHeight.Mean: { double s = 0; foreach (var z in heights) s += z; return s / heights.Count; }
            case EFeatureHeight.Max: { float m = float.NegativeInfinity; foreach (var z in heights) if (z > m) m = z; return m; }
            case EFeatureHeight.Min: { float m = float.PositiveInfinity; foreach (var z in heights) if (z < m) m = z; return m; }
        }
        heights.Sort();
        double p = options.FeatureHeight == EFeatureHeight.Median ? 50 : options.Percentile;
        double pos = p / 100 * (heights.Count - 1); int lo = (int)Math.Floor(pos), hi = Math.Min(heights.Count - 1, lo + 1);
        return heights[lo] + (heights[hi] - (double)heights[lo]) * (pos - lo);
    }

    private static VisionPlane LeastSquares(Point3D[] points, List<int> used)
    {
        var xyz = new float[used.Count * 3];
        // 局部坐标拟合后再平移回去，避免大偏移下 float 丢精度。
        var o = points[used[0]];
        for (int k = 0; k < used.Count; k++) { var p = points[used[k]]; xyz[3 * k] = (float)(p.X - o.X); xyz[3 * k + 1] = (float)(p.Y - o.Y); xyz[3 * k + 2] = (float)(p.Z - o.Z); }
        var local = PlaneMath.FitLeastSquares(xyz) ?? throw new InvalidOperationException("特征中心共线，无法确定基准面。");
        if (local.NormalZ < 1e-6) throw new InvalidOperationException("特征中心共线，无法确定基准面。");
        return new VisionPlane(local.NormalX, local.NormalY, local.NormalZ, local.Distance + local.NormalX * o.X + local.NormalY * o.Y + local.NormalZ * o.Z);
    }

    /// <summary>贴合面：重心正上方的上凸包面（bottom 时取下凸包面）。</summary>
    internal static VisionPlane Seating(Point3D[] points, List<int> used, bool bottom, out int[] support)
    {
        int m = used.Count;
        double cx = 0, cy = 0;
        foreach (int i in used) { cx += points[i].X; cy += points[i].Y; }
        cx /= m; cy /= m;
        double scale = 0;
        foreach (int i in used) scale = Math.Max(scale, Math.Max(Math.Abs(points[i].X - cx), Math.Abs(points[i].Y - cy)));
        if (!(scale > 0)) throw new InvalidOperationException("特征中心重合，无法确定基准面。");
        var x = new double[m]; var y = new double[m]; var z = new double[m];
        for (int k = 0; k < m; k++) { var p = points[used[k]]; x[k] = (p.X - cx) / scale; y[k] = (p.Y - cy) / scale; z[k] = bottom ? -p.Z : p.Z; }
        var basis = SeatingSimplex(x, y, z);
        support = new[] { used[basis[0]], used[basis[1]], used[basis[2]] };
        var a = points[support[0]]; var b = points[support[1]]; var c = points[support[2]];
        double ux = b.X - a.X, uy = b.Y - a.Y, uz = b.Z - a.Z, vx = c.X - a.X, vy = c.Y - a.Y, vz = c.Z - a.Z;
        double nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
        if (nz < 0) { nx = -nx; ny = -ny; nz = -nz; }
        double len = Math.Sqrt(nx * nx + ny * ny + nz * nz);
        if (!(nz > 1e-12 * len)) throw new InvalidOperationException("支撑点共线，无法确定贴合面。");
        nx /= len; ny /= len; nz /= len;
        return new VisionPlane(nx, ny, nz, nx * a.X + ny * a.Y + nz * a.Z);
    }

    /// <summary>
    /// max zᵀλ，s.t. [x; y; 1]λ = [0; 0; 1]，λ ≥ 0。两阶段单纯形（3 行），返回最优基里的三个列下标。
    /// 重心落在某条边或某个点上时最优解退化，人工变量以 0 值留在基里，再用退化旋转换成真实列。
    /// </summary>
    internal static int[] SeatingSimplex(double[] x, double[] y, double[] z)
    {
        int m = x.Length, cols = m + 3;
        const double eps = 1e-10;
        // 表：3 行约束 + 列 m 个 λ + 3 个人工变量 + 右端。行 1 右端为 1，其他为 0（已非负）。
        var t = new double[3, cols + 1];
        for (int j = 0; j < m; j++) { t[0, j] = x[j]; t[1, j] = y[j]; t[2, j] = 1; }
        for (int r = 0; r < 3; r++) t[r, m + r] = 1;
        t[2, cols] = 1;
        var basis = new[] { m, m + 1, m + 2 };
        // 阶段一：最小化人工变量之和。
        var cost1 = new double[cols]; for (int r = 0; r < 3; r++) cost1[m + r] = 1;
        Run(t, basis, cost1, cols, maximize: false, allowed: cols);
        double infeasible = t[0, cols] * (basis[0] >= m ? 1 : 0) + t[1, cols] * (basis[1] >= m ? 1 : 0) + t[2, cols] * (basis[2] >= m ? 1 : 0);
        if (infeasible > 1e-8) throw new InvalidOperationException("无法求贴合面（重心不在特征凸包内）。");
        // 把留在基里的人工变量换出。
        for (int r = 0; r < 3; r++)
        {
            if (basis[r] < m) continue;
            int best = -1; double bestAbs = eps;
            for (int j = 0; j < m; j++) if (Array.IndexOf(basis, j) < 0 && Math.Abs(t[r, j]) > bestAbs) { bestAbs = Math.Abs(t[r, j]); best = j; }
            if (best < 0) throw new InvalidOperationException("特征中心共线，无法确定贴合面。");
            Pivot(t, basis, r, best, cols);
        }
        // 阶段二：只在 λ 列中选进基列。
        var cost2 = new double[cols]; Array.Copy(z, cost2, m);
        Run(t, basis, cost2, cols, maximize: true, allowed: m);
        return basis;
    }

    private static void Run(double[,] t, int[] basis, double[] cost, int cols, bool maximize, int allowed)
    {
        const double eps = 1e-10;
        double sign = maximize ? 1 : -1;
        for (int iteration = 0; iteration < 50 * (cols + 10); iteration++)
        {
            // 对偶 π = c_B B⁻¹ 已体现在表中：检验数 = c_j − Σ c_B[r] t[r, j]。Bland：取下标最小的可改进列。
            int enter = -1;
            for (int j = 0; j < allowed; j++)
            {
                if (Array.IndexOf(basis, j) >= 0) continue;
                double reduced = cost[j] - (cost[basis[0]] * t[0, j] + cost[basis[1]] * t[1, j] + cost[basis[2]] * t[2, j]);
                if (sign * reduced > eps) { enter = j; break; }
            }
            if (enter < 0) return;
            int leave = -1; double ratio = double.PositiveInfinity;
            for (int r = 0; r < 3; r++)
            {
                if (t[r, enter] <= eps) continue;
                double q = t[r, cols] / t[r, enter];
                if (q < ratio - 1e-12 || (Math.Abs(q - ratio) <= 1e-12 && leave >= 0 && basis[r] < basis[leave])) { ratio = q; leave = r; }
            }
            if (leave < 0) throw new InvalidOperationException("贴合面求解无界。");
            Pivot(t, basis, leave, enter, cols);
        }
        throw new InvalidOperationException("贴合面求解未收敛。");
    }

    private static void Pivot(double[,] t, int[] basis, int row, int col, int cols)
    {
        double p = t[row, col];
        for (int j = 0; j <= cols; j++) t[row, j] /= p;
        for (int r = 0; r < 3; r++)
        {
            if (r == row) continue;
            double f = t[r, col]; if (f == 0) continue;
            for (int j = 0; j <= cols; j++) t[r, j] -= f * t[row, j];
        }
        basis[row] = col;
    }
}
