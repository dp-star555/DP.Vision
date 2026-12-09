using System;
using System.Collections.Generic;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>
/// 手眼标定（纯 C#）。统一写成 Pᵢ·X·Cᵢ = Z：眼在手上 Pᵢ = 机器人位姿、X = 相机在工具中、Z = 标定物在基座中；
/// 眼在手外 Pᵢ = 机器人位姿的逆、X = 相机在基座中、Z = 标定物在工具中。Cᵢ = 标定物在相机中。
/// 两两组合得到 A·X = X·B（A = Pⱼ⁻¹Pᵢ，B = CⱼCᵢ⁻¹）：旋转由两边转动向量对齐求（Park–Martin，Horn 闭式解），
/// 平移解 (R_A − I)·t = R_X·t_B − t_A 的最小二乘；再以标定物立方体 8 个角点的闭环位置误差对 X、Z 共 12 个参数做 LM 整体优化。
/// </summary>
public sealed class HandEyeCalibrator : IHandEyeCalibrator
{
    /// <summary>实现标识。</summary>
    public const string ImplementationId = "managed.hand-eye";

    /// <inheritdoc/>
    public HandEyeResult Calibrate(IReadOnlyList<HandEyeSample> samples, HandEyeOptions options, CancellationToken token = default)
    {
        if (samples == null) throw new ArgumentNullException(nameof(samples));
        if (options == null) throw new ArgumentNullException(nameof(options));
        options.Validate();
        int n = samples.Count;
        if (n < 3) throw AlgorithmStatusException.InsufficientEvidence("too-few-samples", $"手眼标定至少需要 3 组数据，现有 {n} 组。");
        var p = new Pose3D[n]; var pInv = new Pose3D[n]; var c = new Pose3D[n]; var cInv = new Pose3D[n];
        for (int i = 0; i < n; i++)
        {
            var sample = samples[i] ?? throw new ArgumentException($"第 {i + 1} 组数据为空。", nameof(samples));
            p[i] = options.Setup == EHandEyeSetup.EyeInHand ? sample.RobotPose : sample.RobotPose.Inverse();
            pInv[i] = p[i].Inverse(); c[i] = sample.ObjectInCamera; cInv[i] = c[i].Inverse();
        }

        // 1) 旋转：α_A = R_X·β_B。转角接近 180° 的组合转动向量方向有二义性，不用。
        const double MaxPairAngle = 170 * Math.PI / 180;
        var s = new double[9]; double mxx = 0, mxy = 0, mxz = 0, myy = 0, myz = 0, mzz = 0, maxAngle = 0;
        var pairs = Pairs(n);
        var mismatch = new List<double>(pairs.Length);
        for (int pk = 0; pk < pairs.Length; pk++)
        {
            if ((pk & 1023) == 0) token.ThrowIfCancellationRequested();
            {
                int i = pairs[pk].I, j = pairs[pk].J;
                var a = (pInv[j] * p[i]).ToRotationVector(); var b = (c[j] * cInv[i]).ToRotationVector();
                double la = Math.Sqrt(a.X * a.X + a.Y * a.Y + a.Z * a.Z), lb = Math.Sqrt(b.X * b.X + b.Y * b.Y + b.Z * b.Z);
                mismatch.Add(Math.Abs(la - lb) * 180 / Math.PI);
                if (la > MaxPairAngle || lb > MaxPairAngle) continue;
                if (la > maxAngle) maxAngle = la;
                s[0] += b.X * a.X; s[1] += b.X * a.Y; s[2] += b.X * a.Z; s[3] += b.Y * a.X; s[4] += b.Y * a.Y; s[5] += b.Y * a.Z; s[6] += b.Z * a.X; s[7] += b.Z * a.Y; s[8] += b.Z * a.Z;
                mxx += a.X * a.X; mxy += a.X * a.Y; mxz += a.X * a.Z; myy += a.Y * a.Y; myz += a.Y * a.Z; mzz += a.Z * a.Z;
            }
        }
        if (maxAngle < .5 * Math.PI / 180) throw AlgorithmStatusException.InsufficientEvidence("no-rotation", "各组之间机器人几乎没有转动（< 0.5°），手眼关系无法确定。");
        double trace = mxx + myy + mzz, frob = mxx * mxx + myy * myy + mzz * mzz + 2 * (mxy * mxy + mxz * mxz + myz * myz);
        // ≈ λ2/λ1；两个转轴夹角 θ 时为 tan²(θ/2)，1e-4 约 1.1°。
        if ((trace * trace - frob) / (2 * trace * trace) < 1e-4)
            throw AlgorithmStatusException.InsufficientEvidence("parallel-axes", "机器人只绕同一个方向的轴转动（例如 4 轴 SCARA），手眼关系不可解；请让机器人绕两个以上不平行的轴转动，平面场景改用 N 点标定。");
        var q = RigidTransform.HornQuaternion(s);
        var rx = Pose3D.FromQuaternion(0, 0, 0, q[0], q[1], q[2], q[3]);

        // 2) 平移：Σ (R_A − I)ᵀ(R_A − I)·t = Σ (R_A − I)ᵀ(R_X·t_B − t_A)。
        var m = new double[3, 4];
        for (int pk = 0; pk < pairs.Length; pk++)
        {
            if ((pk & 1023) == 0) token.ThrowIfCancellationRequested();
            {
                int i = pairs[pk].I, j = pairs[pk].J;
                var a = pInv[j] * p[i]; var b = c[j] * cInv[i];
                var ra = a.ToRotationMatrix(); ra[0] -= 1; ra[4] -= 1; ra[8] -= 1;
                var rb = rx.Apply(b.X, b.Y, b.Z);
                double v0 = rb.X - a.X, v1 = rb.Y - a.Y, v2 = rb.Z - a.Z;
                for (int r = 0; r < 3; r++)
                {
                    for (int k = 0; k < 3; k++) m[r, k] += ra[r] * ra[k] + ra[3 + r] * ra[3 + k] + ra[6 + r] * ra[6 + k];
                    m[r, 3] += ra[r] * v0 + ra[3 + r] * v1 + ra[6 + r] * v2;
                }
            }
        }
        var t = PointCloudRegistrar.Gauss(m, 3) ?? throw AlgorithmStatusException.InsufficientEvidence("singular", "平移方程奇异，机器人转动不足。");
        var x = Pose3D.FromMatrix(rx.ToRotationMatrix(), t[0], t[1], t[2]);
        var z = AverageZ(p, x, c);

        double size = options.ObjectSize;
        if (size == 0)
        {
            var d = new double[n]; for (int i = 0; i < n; i++) d[i] = c[i].Translation.DistanceTo(default);
            Array.Sort(d); size = d[n / 2] / 5;
            if (!(size > 0)) size = 1;
        }
        if (options.Refine) (x, z) = Refine(p, c, x, z, size, options.MaxIterations, token);

        var residuals = new HandEyeResidual[n];
        for (int i = 0; i < n; i++)
        {
            var (dt, dr) = (p[i] * x * c[i]).DistanceTo(z);
            residuals[i] = new HandEyeResidual(i, dt, dr);
        }
        mismatch.Sort();
        return new HandEyeResult(options.Setup, x, z, residuals, mismatch.Count == 0 ? 0 : mismatch[mismatch.Count / 2]);
    }

    /// <summary>组合上限：全部两两组合超过它时，每组只和均匀分布的若干组配对（确定性），耗时与内存随组数线性增长。</summary>
    internal const int MaxPairs = 20_000;

    /// <summary>参与闭式解的组合：组数少时全部两两组合；多时每组 i 与 i + 1 + k·(n−1)/m（k = 0..m−1，取模）配对。</summary>
    internal static (int I, int J)[] Pairs(int n)
    {
        long all = (long)n * (n - 1) / 2;
        if (all <= MaxPairs)
        {
            var list = new (int, int)[all]; int at = 0;
            for (int i = 0; i < n; i++) for (int j = i + 1; j < n; j++) list[at++] = (i, j);
            return list;
        }
        int m = Math.Max(1, MaxPairs / n);
        var result = new (int, int)[(long)n * m];
        for (int i = 0, at = 0; i < n; i++)
            for (int k = 0; k < m; k++) result[at++] = (i, (int)((i + 1 + (long)k * (n - 1) / m) % n));
        return result;
    }

    /// <summary>Zᵢ = Pᵢ·X·Cᵢ 的平均：四元数取 Σqqᵀ 最大特征向量，平移取均值。</summary>
    private static Pose3D AverageZ(Pose3D[] p, Pose3D x, Pose3D[] c)
    {
        var acc = new double[4, 4]; double tx = 0, ty = 0, tz = 0;
        for (int i = 0; i < p.Length; i++)
        {
            var zi = p[i] * x * c[i];
            var (w, qx, qy, qz) = zi.ToQuaternion(); var v = new[] { w, qx, qy, qz };
            for (int a = 0; a < 4; a++) for (int b = 0; b < 4; b++) acc[a, b] += v[a] * v[b];
            tx += zi.X; ty += zi.Y; tz += zi.Z;
        }
        var q = RigidTransform.LargestEigenvector4(acc);
        return Pose3D.FromQuaternion(tx / p.Length, ty / p.Length, tz / p.Length, q[0], q[1], q[2], q[3]);
    }

    /// <summary>LM：参数为 X、Z 的右乘小扰动（各 3 旋转 + 3 平移），残差为标定物立方体 8 个角点的闭环位置差。</summary>
    private static (Pose3D X, Pose3D Z) Refine(Pose3D[] p, Pose3D[] c, Pose3D x, Pose3D z, double size, int maxIterations, CancellationToken token)
    {
        double h = size / 2;
        var corners = new Point3D[8];
        for (int k = 0; k < 8; k++) corners[k] = new Point3D((k & 1) == 0 ? -h : h, (k & 2) == 0 ? -h : h, (k & 4) == 0 ? -h : h);
        int rows = p.Length * 24;
        double[] Residual(Pose3D xx, Pose3D zz)
        {
            var r = new double[rows]; int at = 0;
            for (int i = 0; i < p.Length; i++)
            {
                var loop = p[i] * xx * c[i];
                foreach (var o in corners)
                {
                    var u = loop.Apply(o); var v = zz.Apply(o);
                    r[at++] = u.X - v.X; r[at++] = u.Y - v.Y; r[at++] = u.Z - v.Z;
                }
            }
            return r;
        }
        static Pose3D Perturb(Pose3D pose, double[] d, int o) => pose * Pose3D.FromRotationVector(d[o + 3], d[o + 4], d[o + 5], d[o], d[o + 1], d[o + 2]);
        static double Cost(double[] r) { double s = 0; foreach (var v in r) s += v * v; return s; }

        var res = Residual(x, z); double cost = Cost(res), lambda = 1e-3;
        // 旋转按弧度、平移按世界单位求导；步长让两者在角点上的位移相当。
        double hr = 1e-6, ht = 1e-6 * h;
        for (int iteration = 0; iteration < maxIterations && cost > 0; iteration++)
        {
            token.ThrowIfCancellationRequested();
            var jac = new double[12][];
            for (int k = 0; k < 12; k++)
            {
                double step = (k % 6) < 3 ? hr : ht;
                var d = new double[12]; d[k] = step; var plus = Residual(Perturb(x, d, 0), Perturb(z, d, 6));
                d[k] = -step; var minus = Residual(Perturb(x, d, 0), Perturb(z, d, 6));
                var col = new double[rows]; for (int r = 0; r < rows; r++) col[r] = (plus[r] - minus[r]) / (2 * step);
                jac[k] = col;
            }
            var hess = new double[12, 12]; var g = new double[12];
            for (int a = 0; a < 12; a++)
            {
                for (int b = a; b < 12; b++) { double s = 0; var ja = jac[a]; var jb = jac[b]; for (int r = 0; r < rows; r++) s += ja[r] * jb[r]; hess[a, b] = s; hess[b, a] = s; }
                double gs = 0; for (int r = 0; r < rows; r++) gs += jac[a][r] * res[r]; g[a] = gs;
            }
            bool improved = false;
            while (lambda < 1e12)
            {
                var sys = new double[12, 13];
                for (int a = 0; a < 12; a++) { for (int b = 0; b < 12; b++) sys[a, b] = hess[a, b]; sys[a, a] += lambda * Math.Max(hess[a, a], 1e-300); sys[a, 12] = -g[a]; }
                var delta = PointCloudRegistrar.Gauss(sys, 12);
                if (delta == null) { lambda *= 10; continue; }
                var nx = Perturb(x, delta, 0); var nz = Perturb(z, delta, 6);
                var nr = Residual(nx, nz); double nc = Cost(nr);
                if (nc < cost)
                {
                    bool done = cost - nc <= 1e-14 * cost;
                    x = nx; z = nz; res = nr; cost = nc; lambda = Math.Max(lambda / 3, 1e-12); improved = true;
                    if (done) return (x, z);
                    break;
                }
                lambda *= 4;
            }
            if (!improved) break;
        }
        return (x, z);
    }
}
