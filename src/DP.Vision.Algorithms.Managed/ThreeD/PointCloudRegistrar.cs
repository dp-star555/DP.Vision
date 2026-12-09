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
        bool gate = options.MaxNormalAngle > 0 && source.HasNormals;
        float[]? normals = null;
        if (options.Metric == ERegistrationMetric.PointToPlane || gate)
            normals = target.HasNormals ? target.ToNormalArray() : NormalEstimator.For(target, new NormalEstimationOptions(), token, out _, out _);
        var src = SamplePoints(source, options.MaxSourcePoints, out var srcNormals);
        if (src.Length / 3 < 3) throw AlgorithmStatusException.InsufficientEvidence("too-few-points", "源点云有效点少于 3 个。");
        return Run(src, index, normals, options, token, gate ? srcNormals : null, Math.Cos(options.MaxNormalAngle * Math.PI / 180));
    }

    /// <summary>有效点等距抽取到不超过 max 个（double 交错 xyz）。</summary>
    internal static double[] SamplePoints(VisionPointCloud cloud, int max) => SamplePoints(cloud, max, out _);

    /// <summary>同上，并给出对应的法向（点云没有法向时为 null）。</summary>
    internal static double[] SamplePoints(VisionPointCloud cloud, int max, out float[]? normals)
    {
        var all = cloud.ToPositionArray(); var valid = new List<int>(cloud.Count);
        for (int i = 0; i < cloud.Count; i++) { float x = all[i * 3], y = all[i * 3 + 1], z = all[i * 3 + 2]; if (x - x == 0 && y - y == 0 && z - z == 0) valid.Add(i); }
        int n = Math.Min(valid.Count, max); var p = new double[n * 3];
        var source = cloud.HasNormals ? cloud.ToNormalArray() : null; normals = source == null ? null : new float[n * 3];
        for (int k = 0; k < n; k++)
        {
            int i = valid[(int)((long)k * valid.Count / n)]; p[k * 3] = all[i * 3]; p[k * 3 + 1] = all[i * 3 + 1]; p[k * 3 + 2] = all[i * 3 + 2];
            if (source != null) { normals![k * 3] = source[i * 3]; normals[k * 3 + 1] = source[i * 3 + 1]; normals[k * 3 + 2] = source[i * 3 + 2]; }
        }
        return p;
    }

    /// <summary>
    /// ICP 主循环；normals 为目标法向（按目标原下标），点到面必须有，点到点可为 null。
    /// 给出源法向（与 src 对应）时只接受法向夹角余弦 ≥ minNormalCos 的对应（目标法向也必须有）：
    /// 单视角场景里模型的背面、侧面没有真实对应，不剔除会把位姿往错误方向拉。
    /// </summary>
    internal static RegistrationResult Run(double[] src, PointCloudIndex index, float[]? normals, RegistrationOptions options, CancellationToken token,
        float[]? sourceNormals = null, double minNormalCos = -2, double pointWeight = DefaultPointWeight)
    {
        double PointWeight = pointWeight;
        bool gate = sourceNormals != null && normals != null && minNormalCos > -1;
        int n = src.Length / 3;
        var tp = index.Points; var tid = index.Ids;
        // 目标质心作原点。
        double cx = 0, cy = 0, cz = 0;
        for (int t = 0; t < index.Count; t++) { cx += tp[t * 3]; cy += tp[t * 3 + 1]; cz += tp[t * 3 + 2]; }
        cx /= index.Count; cy /= index.Count; cz /= index.Count;
        var pose = options.InitialPose;
        double maxD2 = options.MaxCorrespondenceDistance * options.MaxCorrespondenceDistance;
        bool plane = normals != null && options.Metric == ERegistrationMetric.PointToPlane;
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
                    if (gate)
                    {
                        var m = current.Rotate(new Point3D(sourceNormals![k * 3], sourceNormals[k * 3 + 1], sourceNormals[k * 3 + 2]));
                        int g = tid[t] * 3;
                        if (!(m.X * normals![g] + m.Y * normals[g + 1] + m.Z * normals[g + 2] >= minNormalCos)) continue;
                    }
                    double px = w.X - cx, py = w.Y - cy, pz = w.Z - cz, qx = tp[t * 3] - cx, qy = tp[t * 3 + 1] - cy, qz = tp[t * 3 + 2] - cz;
                    if (plane)
                    {
                        int o = tid[t] * 3; double nx = normals![o], ny = normals[o + 1], nz = normals[o + 2];
                        if (nx - nx != 0 || ny - ny != 0 || nz - nz != 0) continue;
                        double r = (px - qx) * nx + (py - qy) * ny + (pz - qz) * nz;
                        double j0 = py * nz - pz * ny, j1 = pz * nx - px * nz, j2 = px * ny - py * nx;
                        double j3 = nx, j4 = ny, j5 = nz;
                        Span6(acc, j0, j1, j2, j3, j4, j5, r);
                        // 弱点到点项：平面方向（大平面上的平移、绕法向的转动）只受点到面约束时会被噪声推着漂移，
                        // 加一点点到点把它锚在最近点上；内部点四周都有邻点，拉力相互抵消，边缘点把位姿拉回。
                        double ex = (px - qx) * PointWeight, ey = (py - qy) * PointWeight, ez = (pz - qz) * PointWeight;
                        double wx = px * PointWeight, wy = py * PointWeight, wz = pz * PointWeight;
                        Accumulate(acc, 0, wz, -wy, PointWeight, 0, 0, ex);
                        Accumulate(acc, -wz, 0, wx, 0, PointWeight, 0, ey);
                        Accumulate(acc, wy, -wx, 0, 0, 0, PointWeight, ez);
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

    /// <summary>点到面里附带的点到点权重（残差乘以它，平方后为 4%；RMS 只报点到面距离）。单视角随机场景 90 组上 0.05/0.2/0.5 分别失败 1/0/1 组。</summary>
    internal const double DefaultPointWeight = .2;

    private static void Span6(double[] acc, double j0, double j1, double j2, double j3, double j4, double j5, double r)
    {
        Accumulate(acc, j0, j1, j2, j3, j4, j5, r);
        acc[27] += r * r;
    }

    /// <summary>JᵀJ 上三角 21 项 + Jᵀr 6 项（不分配内存）。</summary>
    private static void Accumulate(double[] acc, double j0, double j1, double j2, double j3, double j4, double j5, double r)
    {
        acc[0] += j0 * j0; acc[1] += j0 * j1; acc[2] += j0 * j2; acc[3] += j0 * j3; acc[4] += j0 * j4; acc[5] += j0 * j5;
        acc[6] += j1 * j1; acc[7] += j1 * j2; acc[8] += j1 * j3; acc[9] += j1 * j4; acc[10] += j1 * j5;
        acc[11] += j2 * j2; acc[12] += j2 * j3; acc[13] += j2 * j4; acc[14] += j2 * j5;
        acc[15] += j3 * j3; acc[16] += j3 * j4; acc[17] += j3 * j5;
        acc[18] += j4 * j4; acc[19] += j4 * j5;
        acc[20] += j5 * j5;
        acc[21] += j0 * r; acc[22] += j1 * r; acc[23] += j2 * r; acc[24] += j3 * r; acc[25] += j4 * r; acc[26] += j5 * r;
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
