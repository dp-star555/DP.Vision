using System;
using System.Threading;
using System.Threading.Tasks;

namespace DP.Vision.Algorithms;

/// <summary>
/// 托管法向估计（<c>managed.3d-normals</c>）：k-d 树 k 近邻，邻域协方差最小特征向量；分块并行，每点独立，结果与线程数无关。
/// </summary>
public sealed class NormalEstimator : INormalEstimator
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "managed.3d-normals";

    /// <inheritdoc/>
    public NormalEstimationResult Estimate(VisionPointCloud cloud, NormalEstimationOptions? options = null, CancellationToken token = default)
    {
        if (cloud == null) throw new ArgumentNullException(nameof(cloud));
        options ??= new NormalEstimationOptions();
        options.Validate();
        var normals = For(cloud, options, token, out int estimated, out double curvature);
        var result = VisionPointCloud.Adopt(cloud.ToPositionArray(), cloud.Width, cloud.Height, cloud.ToIntensityArray(), normals, cloud.ToColorArray(), cloud.Unit);
        return new NormalEstimationResult(result, estimated, curvature);
    }

    /// <summary>按选项选邻域方式计算法向数组（无效为 NaN）。</summary>
    internal static float[] For(VisionPointCloud cloud, NormalEstimationOptions options, CancellationToken token, out int estimated, out double meanCurvature)
        => cloud.IsOrganized && options.UseImageNeighbors
            ? ComputeOrganized(cloud, options, token, out estimated, out meanCurvature)
            : Compute(cloud, new PointCloudIndex(cloud), options, token, out estimated, out meanCurvature);

    /// <summary>协方差 → 法向与曲率；邻域共线或退化返回 false。</summary>
    private static bool Normal(double xx, double xy, double xz, double yy, double yz, double zz, out double nx, out double ny, out double nz, out double curvature)
    {
        var (x, y, z, l0, l1, l2) = Eigen33.Smallest(xx, xy, xz, yy, yz, zz);
        nx = x; ny = y; nz = z;
        double trace = l0 + l1 + l2;
        curvature = trace > 0 ? l0 / trace : double.NaN;
        // 第二小特征值也接近 0 说明邻域共线，法向不确定。
        return !double.IsNaN(x) && trace > 0 && l1 > 1e-9 * trace;
    }

    /// <summary>有序点云：图像窗口邻域。</summary>
    internal static float[] ComputeOrganized(VisionPointCloud cloud, NormalEstimationOptions options, CancellationToken token, out int estimated, out double meanCurvature)
    {
        int w = cloud.Width, h = cloud.Height, n = cloud.Count;
        int radius = (int)Math.Ceiling((Math.Sqrt(options.Neighbors) - 1) / 2);
        var xyz = cloud.ToPositionArray();
        var normals = new float[n * 3];
        double maxD2 = options.Radius > 0 ? options.Radius * options.Radius : double.PositiveInfinity;
        var vp = options.Viewpoint;
        int chunks = Math.Max(1, Math.Min(256, h));
        var counts = new int[chunks]; var curv = new double[chunks];
        Parallel.For(0, chunks, new ParallelOptions { CancellationToken = token }, chunk =>
        {
            int count = 0; double sumCurv = 0;
            for (int r = (int)((long)h * chunk / chunks), end = (int)((long)h * (chunk + 1) / chunks); r < end; r++)
            for (int c = 0; c < w; c++)
            {
                int i = r * w + c;
                normals[i * 3] = normals[i * 3 + 1] = normals[i * 3 + 2] = float.NaN;
                double x = xyz[i * 3], y = xyz[i * 3 + 1], z = xyz[i * 3 + 2];
                if (x - x != 0 || y - y != 0 || z - z != 0) continue;
                double limit = maxD2, step2 = 0;
                if (double.IsPositiveInfinity(maxD2))
                {
                    // 自动跳变阈值：到最近有效 4 邻点的距离。
                    double s2 = double.PositiveInfinity;
                    if (c > 0) s2 = Math.Min(s2, D2(xyz, i - 1, x, y, z));
                    if (c + 1 < w) s2 = Math.Min(s2, D2(xyz, i + 1, x, y, z));
                    if (r > 0) s2 = Math.Min(s2, D2(xyz, i - w, x, y, z));
                    if (r + 1 < h) s2 = Math.Min(s2, D2(xyz, i + w, x, y, z));
                    if (double.IsPositiveInfinity(s2)) continue;
                    step2 = 9 * s2;
                }
                int m = 0; double sx = 0, sy = 0, sz = 0, xx = 0, xy = 0, xz = 0, yy = 0, yz = 0, zz = 0;
                for (int v = Math.Max(0, r - radius); v <= Math.Min(h - 1, r + radius); v++)
                for (int u = Math.Max(0, c - radius); u <= Math.Min(w - 1, c + radius); u++)
                {
                    int j = (v * w + u) * 3;
                    double dx = xyz[j] - x, dy = xyz[j + 1] - y, dz = xyz[j + 2] - z, d2 = dx * dx + dy * dy + dz * dz;
                    if (d2 - d2 != 0) continue;
                    if (step2 > 0) { int ring = Math.Max(Math.Abs(u - c), Math.Abs(v - r)); limit = step2 * ring * ring; }
                    if (d2 > limit) continue;
                    m++; sx += dx; sy += dy; sz += dz; xx += dx * dx; xy += dx * dy; xz += dx * dz; yy += dy * dy; yz += dy * dz; zz += dz * dz;
                }
                if (m < 3) continue;
                double mx = sx / m, my = sy / m, mz = sz / m;
                xx -= m * mx * mx; xy -= m * mx * my; xz -= m * mx * mz; yy -= m * my * my; yz -= m * my * mz; zz -= m * mz * mz;
                if (!Normal(xx, xy, xz, yy, yz, zz, out double nx, out double ny, out double nz, out double curvature)) continue;
                double toward = vp is Point3D vv ? (vv.X - x) * nx + (vv.Y - y) * ny + (vv.Z - z) * nz : nz;
                if (toward < 0) { nx = -nx; ny = -ny; nz = -nz; }
                normals[i * 3] = (float)nx; normals[i * 3 + 1] = (float)ny; normals[i * 3 + 2] = (float)nz;
                count++; sumCurv += curvature;
            }
            counts[chunk] = count; curv[chunk] = sumCurv;
        });
        estimated = 0; double total = 0;
        for (int c = 0; c < chunks; c++) { estimated += counts[c]; total += curv[c]; }
        meanCurvature = estimated == 0 ? double.NaN : total / estimated;
        return normals;
    }

    private static double D2(float[] xyz, int j, double x, double y, double z)
    {
        double dx = xyz[j * 3] - x, dy = xyz[j * 3 + 1] - y, dz = xyz[j * 3 + 2] - z, d = dx * dx + dy * dy + dz * dz;
        return d - d == 0 ? d : double.PositiveInfinity;
    }

    /// <summary>计算法向数组（无效为 NaN）；供需要法向的其他算子复用索引。</summary>
    internal static float[] Compute(VisionPointCloud cloud, PointCloudIndex index, NormalEstimationOptions options, CancellationToken token, out int estimated, out double meanCurvature)
    {
        int n = cloud.Count, m = index.Count, k = Math.Min(options.Neighbors, Math.Max(1, m));
        var normals = new float[n * 3];
        for (int i = 0; i < normals.Length; i++) normals[i] = float.NaN;
        double maxD2 = options.Radius > 0 ? options.Radius * options.Radius : double.PositiveInfinity;
        var vp = options.Viewpoint;
        var pts = index.Points; var ids = index.Ids;
        // 按索引内部顺序（空间相邻）分块查询，邻点坐标在索引里连续，缓存友好。
        int chunks = Math.Max(1, Math.Min(256, m / 4096));
        var counts = new int[chunks]; var curv = new double[chunks];
        Parallel.For(0, chunks, new ParallelOptions { CancellationToken = token }, chunk =>
        {
            var ranks = new int[k]; var d2 = new double[k]; int count = 0; double sumCurv = 0;
            for (int t = (int)((long)m * chunk / chunks), end = (int)((long)m * (chunk + 1) / chunks); t < end; t++)
            {
                double x = pts[t * 3], y = pts[t * 3 + 1], z = pts[t * 3 + 2];
                int found = index.KNearestRanks(x, y, z, k, ranks, d2, maxD2);
                if (found < 3) continue;
                double mx = 0, my = 0, mz = 0;
                for (int j = 0; j < found; j++) { int q = ranks[j] * 3; mx += pts[q] - x; my += pts[q + 1] - y; mz += pts[q + 2] - z; }
                mx /= found; my /= found; mz /= found;
                double xx = 0, xy = 0, xz = 0, yy = 0, yz = 0, zz = 0;
                for (int j = 0; j < found; j++)
                {
                    int q = ranks[j] * 3; double dx = pts[q] - x - mx, dy = pts[q + 1] - y - my, dz = pts[q + 2] - z - mz;
                    xx += dx * dx; xy += dx * dy; xz += dx * dz; yy += dy * dy; yz += dy * dz; zz += dz * dz;
                }
                if (!Normal(xx, xy, xz, yy, yz, zz, out double nx, out double ny, out double nz, out double curvature)) continue;
                double toward = vp is Point3D v ? (v.X - x) * nx + (v.Y - y) * ny + (v.Z - z) * nz : nz;
                if (toward < 0) { nx = -nx; ny = -ny; nz = -nz; }
                int i = ids[t];
                normals[i * 3] = (float)nx; normals[i * 3 + 1] = (float)ny; normals[i * 3 + 2] = (float)nz;
                count++; sumCurv += curvature;
            }
            counts[chunk] = count; curv[chunk] = sumCurv;
        });
        estimated = 0; double total = 0;
        for (int c = 0; c < chunks; c++) { estimated += counts[c]; total += curv[c]; }
        meanCurvature = estimated == 0 ? double.NaN : total / estimated;
        return normals;
    }
}
