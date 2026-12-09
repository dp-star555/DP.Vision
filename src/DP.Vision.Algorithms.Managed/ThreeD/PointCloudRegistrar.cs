using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace DP.Vision.Algorithms;

/// <summary>
/// 托管 ICP（<c>managed.3d-register</c>）：源点等距抽取，目标建 k-d 树；每次迭代最近点对应（距离上限外的丢弃），
/// 点到面用线性化 6×6 正规方程（加极小阻尼，约束不到的自由度保持不动，例如平面上的平移），点到点用四元数闭式解（Horn）。
/// 计算在以目标质心为原点的坐标里进行，避免大坐标下丢精度；分块累加按块序求和，结果与线程数无关。
/// </summary>
public sealed class PointCloudRegistrar : IPointCloudRegistrar
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "managed.3d-register";

    /// <inheritdoc/>
    public RegistrationResult Register(VisionPointCloud source, VisionPointCloud target, RegistrationOptions options, CancellationToken token = default)
    {
        if (source == null) throw new ArgumentNullException(nameof(source));
        if (target == null) throw new ArgumentNullException(nameof(target));
        if (options == null) throw new ArgumentNullException(nameof(options));
        options.Validate();
        var index = new PointCloudIndex(target);
        if (index.Count < 3) throw AlgorithmStatusException.InsufficientEvidence("too-few-points", "目标点云有效点少于 3 个。");
        float[]? normals = null;
        if (options.Metric == ERegistrationMetric.PointToPlane)
            normals = target.HasNormals ? target.ToNormalArray() : NormalEstimator.For(target, new NormalEstimationOptions(), token, out _, out _);
        var src = SamplePoints(source, options.MaxSourcePoints);
        if (src.Length / 3 < 3) throw AlgorithmStatusException.InsufficientEvidence("too-few-points", "源点云有效点少于 3 个。");
        return Run(src, index, normals, options, token);
    }

    /// <summary>有效点等距抽取到不超过 max 个（double 交错 xyz）。</summary>
    internal static double[] SamplePoints(VisionPointCloud cloud, int max)
    {
        var all = cloud.ToPositionArray(); var valid = new List<int>(cloud.Count);
        for (int i = 0; i < cloud.Count; i++) { float x = all[i * 3], y = all[i * 3 + 1], z = all[i * 3 + 2]; if (x - x == 0 && y - y == 0 && z - z == 0) valid.Add(i); }
        int n = Math.Min(valid.Count, max); var p = new double[n * 3];
        for (int k = 0; k < n; k++) { int i = valid[(int)((long)k * valid.Count / n)]; p[k * 3] = all[i * 3]; p[k * 3 + 1] = all[i * 3 + 1]; p[k * 3 + 2] = all[i * 3 + 2]; }
        return p;
    }

    /// <summary>ICP 主循环；normals 为目标法向（按目标原下标），点到点时为 null。</summary>
    internal static RegistrationResult Run(double[] src, PointCloudIndex index, float[]? normals, RegistrationOptions options, CancellationToken token)
    {
        int n = src.Length / 3;
        var tp = index.Points; var tid = index.Ids;
        // 目标质心作原点。
        double cx = 0, cy = 0, cz = 0;
        for (int t = 0; t < index.Count; t++) { cx += tp[t * 3]; cy += tp[t * 3 + 1]; cz += tp[t * 3 + 2]; }
        cx /= index.Count; cy /= index.Count; cz /= index.Count;
        var pose = options.InitialPose;
        double maxD2 = options.MaxCorrespondenceDistance * options.MaxCorrespondenceDistance;
        bool plane = normals != null;
        int chunks = Math.Max(1, Math.Min(64, n / 1024)), iteration = 0, used = 0; double rms = double.NaN; bool converged = false;
        var partial = new double[chunks][];
        for (iteration = 1; iteration <= options.MaxIterations; iteration++)
        {
            token.ThrowIfCancellationRequested();
            var current = pose;
            Parallel.For(0, chunks, new ParallelOptions { CancellationToken = token }, chunk =>
            {
                // 点到面：JᵀJ(21) + Jᵀr(6) + Σr² + 计数；点到点：Σp(3) Σq(3) Σp·qᵀ(9) Σ|p|²+|q|²… 统一用 40 个槽。
                var acc = new double[40]; var rank = new int[1]; var d2 = new double[1];
                for (int k = (int)((long)n * chunk / chunks), end = (int)((long)n * (chunk + 1) / chunks); k < end; k++)
                {
                    var w = current.Apply(src[k * 3], src[k * 3 + 1], src[k * 3 + 2]);
                    if (index.KNearestRanks(w.X, w.Y, w.Z, 1, rank, d2, maxD2) == 0) continue;
                    int t = rank[0];
                    double px = w.X - cx, py = w.Y - cy, pz = w.Z - cz, qx = tp[t * 3] - cx, qy = tp[t * 3 + 1] - cy, qz = tp[t * 3 + 2] - cz;
                    if (plane)
                    {
                        int o = tid[t] * 3; double nx = normals![o], ny = normals[o + 1], nz = normals[o + 2];
                        if (nx - nx != 0 || ny - ny != 0 || nz - nz != 0) continue;
                        double r = (px - qx) * nx + (py - qy) * ny + (pz - qz) * nz;
                        double j0 = py * nz - pz * ny, j1 = pz * nx - px * nz, j2 = px * ny - py * nx;
                        double j3 = nx, j4 = ny, j5 = nz;
                        Span6(acc, j0, j1, j2, j3, j4, j5, r);
                    }
                    else
                    {
                        acc[0] += px; acc[1] += py; acc[2] += pz; acc[3] += qx; acc[4] += qy; acc[5] += qz;
                        acc[6] += px * qx; acc[7] += px * qy; acc[8] += px * qz; acc[9] += py * qx; acc[10] += py * qy; acc[11] += py * qz; acc[12] += pz * qx; acc[13] += pz * qy; acc[14] += pz * qz;
                        acc[38] += d2[0];
                    }
                    acc[39] += 1;
                }
                partial[chunk] = acc;
            });
            var sum = new double[40];
            foreach (var part in partial) for (int i = 0; i < 40; i++) sum[i] += part[i];
            used = (int)sum[39];
            if (used < 6) throw AlgorithmStatusException.InsufficientEvidence("no-correspondence", $"只有 {used} 个对应点（距离上限 {options.MaxCorrespondenceDistance}），初始位姿可能偏差太大。");
            Pose3D delta;
            if (plane)
            {
                rms = Math.Sqrt(sum[27] / used);
                var x = SolvePlane(sum);
                delta = Small(x[0], x[1], x[2], x[3], x[4], x[5]);
            }
            else
            {
                rms = Math.Sqrt(sum[38] / used);
                delta = Horn(sum, used);
            }
            // delta 在原点平移后的坐标系里；换回世界：x ↦ R(x − c) + t + c。
            var r9 = delta.ToRotationMatrix();
            var shift = delta.Apply(-cx, -cy, -cz);
            var world = Pose3D.FromMatrix(r9, shift.X + cx, shift.Y + cy, shift.Z + cz);
            pose = world * pose;
            if (Math.Sqrt(delta.X * delta.X + delta.Y * delta.Y + delta.Z * delta.Z) <= options.TranslationTolerance && delta.RotationAngle <= options.RotationTolerance) { converged = true; break; }
        }
        return new RegistrationResult(pose, rms, used, n, Math.Min(iteration, options.MaxIterations), converged);
    }

    private static void Span6(double[] acc, double j0, double j1, double j2, double j3, double j4, double j5, double r)
    {
        // 上三角 21 个 + Jᵀr 6 个 + r²。
        var j = new[] { j0, j1, j2, j3, j4, j5 }; int at = 0;
        for (int a = 0; a < 6; a++) for (int b = a; b < 6; b++) acc[at++] += j[a] * j[b];
        for (int a = 0; a < 6; a++) acc[21 + a] += j[a] * r;
        acc[27] += r * r;
    }

    private static double[] SolvePlane(double[] sum)
    {
        var m = new double[6, 7]; int at = 0;
        for (int a = 0; a < 6; a++) for (int b = a; b < 6; b++) { m[a, b] = sum[at]; m[b, a] = sum[at]; at++; }
        double trace = 0; for (int a = 0; a < 6; a++) trace += m[a, a];
        for (int a = 0; a < 6; a++) { m[a, a] += 1e-9 * trace / 6 + 1e-300; m[a, 6] = -sum[21 + a]; }
        return Gauss(m, 6) ?? new double[6];
    }

    /// <summary>小旋转向量 ω（弧度）+ 平移。</summary>
    private static Pose3D Small(double wx, double wy, double wz, double tx, double ty, double tz) => Pose3D.FromRotationVector(tx, ty, tz, wx, wy, wz);

    /// <summary>Horn 四元数闭式解：使 Σ|R·p + t − q|² 最小。</summary>
    private static Pose3D Horn(double[] s, int n)
    {
        double px = s[0] / n, py = s[1] / n, pz = s[2] / n, qx = s[3] / n, qy = s[4] / n, qz = s[5] / n;
        double sxx = s[6] - n * px * qx, sxy = s[7] - n * px * qy, sxz = s[8] - n * px * qz, syx = s[9] - n * py * qx, syy = s[10] - n * py * qy, syz = s[11] - n * py * qz, szx = s[12] - n * pz * qx, szy = s[13] - n * pz * qy, szz = s[14] - n * pz * qz;
        var nm = new double[4, 4]
        {
            { sxx + syy + szz, syz - szy, szx - sxz, sxy - syx },
            { syz - szy, sxx - syy - szz, sxy + syx, szx + sxz },
            { szx - sxz, sxy + syx, -sxx + syy - szz, syz + szy },
            { sxy - syx, szx + sxz, syz + szy, -sxx - syy + szz }
        };
        var q = LargestEigenvector4(nm);
        var rot = Pose3D.FromQuaternion(0, 0, 0, q[0], q[1], q[2], q[3]);
        var rp = rot.Apply(px, py, pz);
        return Pose3D.FromMatrix(rot.ToRotationMatrix(), qx - rp.X, qy - rp.Y, qz - rp.Z);
    }

    internal static double[] LargestEigenvector4(double[,] a)
    {
        a = (double[,])a.Clone();
        var v = new double[4, 4]; for (int i = 0; i < 4; i++) v[i, i] = 1;
        for (int sweep = 0; sweep < 60; sweep++)
        {
            double off = 0, scale = 0;
            for (int p = 0; p < 4; p++) { scale += Math.Abs(a[p, p]); for (int q = p + 1; q < 4; q++) off += Math.Abs(a[p, q]); }
            if (off <= 1e-15 * Math.Max(scale, 1e-300)) break;
            for (int p = 0; p < 3; p++)
                for (int q = p + 1; q < 4; q++)
                {
                    if (a[p, q] == 0) continue;
                    double theta = (a[q, q] - a[p, p]) / (2 * a[p, q]);
                    double t = theta == 0 ? 1 : Math.Sign(theta) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1));
                    double c = 1 / Math.Sqrt(t * t + 1), s = t * c;
                    for (int k = 0; k < 4; k++) { double akp = a[k, p], akq = a[k, q]; a[k, p] = c * akp - s * akq; a[k, q] = s * akp + c * akq; }
                    for (int k = 0; k < 4; k++) { double apk = a[p, k], aqk = a[q, k]; a[p, k] = c * apk - s * aqk; a[q, k] = s * apk + c * aqk; }
                    for (int k = 0; k < 4; k++) { double vkp = v[k, p], vkq = v[k, q]; v[k, p] = c * vkp - s * vkq; v[k, q] = s * vkp + c * vkq; }
                }
        }
        int best = 0; for (int i = 1; i < 4; i++) if (a[i, i] > a[best, best]) best = i;
        return new[] { v[0, best], v[1, best], v[2, best], v[3, best] };
    }

    internal static double[]? Gauss(double[,] m, int n)
    {
        for (int c = 0; c < n; c++)
        {
            int pivot = c; for (int r = c + 1; r < n; r++) if (Math.Abs(m[r, c]) > Math.Abs(m[pivot, c])) pivot = r;
            if (!(Math.Abs(m[pivot, c]) > 0)) return null;
            if (pivot != c) for (int j = c; j <= n; j++) (m[c, j], m[pivot, j]) = (m[pivot, j], m[c, j]);
            for (int r = c + 1; r < n; r++) { double f = m[r, c] / m[c, c]; for (int j = c; j <= n; j++) m[r, j] -= f * m[c, j]; }
        }
        var x = new double[n];
        for (int r = n - 1; r >= 0; r--) { double s = m[r, n]; for (int j = r + 1; j < n; j++) s -= m[r, j] * x[j]; x[r] = s / m[r, r]; }
        return x;
    }
}
