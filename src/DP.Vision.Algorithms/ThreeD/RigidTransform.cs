using System;
using System.Collections.Generic;
using System.Globalization;

namespace DP.Vision.Algorithms;

/// <summary>
/// 由对应点对求刚体（可选带统一缩放）变换：使 Σ|s·R·from + t − to|² 最小（Horn 四元数闭式解，与 Umeyama 等价）。
/// 用于三维 N 点标定（例如机器人带标准球走若干点、相机测球心）、两台 3D 相机拼接、特征点粗配准等。
/// 至少 3 个不共线的点；结果与点的顺序无关，坐标偏移很大（几千毫米）时先去质心，精度不受影响。
/// </summary>
public static class RigidTransform
{
    /// <summary>求变换。</summary>
    /// <param name="from">源点。</param><param name="to">对应的目标点，数量相同。</param>
    /// <param name="estimateScale">同时求统一缩放（单位不一致或相机标定尺度有误时用）；否则缩放固定为 1。</param>
    /// <returns>变换与每点残差。</returns>
    public static RigidTransformFit Fit(IReadOnlyList<Point3D> from, IReadOnlyList<Point3D> to, bool estimateScale = false)
    {
        if (from == null) throw new ArgumentNullException(nameof(from));
        if (to == null) throw new ArgumentNullException(nameof(to));
        if (from.Count != to.Count) throw new ArgumentException($"点数不一致：{from.Count} 与 {to.Count}。", nameof(to));
        int n = from.Count;
        if (n < 3) throw AlgorithmStatusException.InsufficientEvidence("too-few-points", $"至少需要 3 对点，现有 {n} 对。");
        double px = 0, py = 0, pz = 0, qx = 0, qy = 0, qz = 0;
        for (int i = 0; i < n; i++)
        {
            if (!from[i].IsValid) throw new ArgumentException($"第 {i + 1} 个源点不是有限值。", nameof(from));
            if (!to[i].IsValid) throw new ArgumentException($"第 {i + 1} 个目标点不是有限值。", nameof(to));
            px += from[i].X; py += from[i].Y; pz += from[i].Z; qx += to[i].X; qy += to[i].Y; qz += to[i].Z;
        }
        px /= n; py /= n; pz /= n; qx /= n; qy /= n; qz /= n;
        var s = new double[9]; double cxx = 0, cxy = 0, cxz = 0, cyy = 0, cyz = 0, czz = 0, qq = 0;
        for (int i = 0; i < n; i++)
        {
            double ax = from[i].X - px, ay = from[i].Y - py, az = from[i].Z - pz, bx = to[i].X - qx, by = to[i].Y - qy, bz = to[i].Z - qz;
            s[0] += ax * bx; s[1] += ax * by; s[2] += ax * bz; s[3] += ay * bx; s[4] += ay * by; s[5] += ay * bz; s[6] += az * bx; s[7] += az * by; s[8] += az * bz;
            cxx += ax * ax; cxy += ax * ay; cxz += ax * az; cyy += ay * ay; cyz += ay * az; czz += az * az; qq += bx * bx + by * by + bz * bz;
        }
        double trace = cxx + cyy + czz;
        if (!(trace > 0)) throw AlgorithmStatusException.InsufficientEvidence("coincident", "源点全部重合，无法确定旋转。");
        // 共线判断：秩 1 时 trace² = ‖C‖F²；(trace² − ‖C‖F²) / 2trace² ≈ λ2/λ1。
        double frob = cxx * cxx + cyy * cyy + czz * czz + 2 * (cxy * cxy + cxz * cxz + cyz * cyz);
        if ((trace * trace - frob) / (2 * trace * trace) < 1e-12) throw AlgorithmStatusException.InsufficientEvidence("collinear", "源点共线，绕该直线的旋转无法确定。");
        var q = HornQuaternion(s);
        var rotation = Pose3D.FromQuaternion(0, 0, 0, q[0], q[1], q[2], q[3]);
        double scale = 1;
        if (estimateScale)
        {
            var r = rotation.ToRotationMatrix(); double dot = 0;
            for (int a = 0; a < 3; a++) for (int b = 0; b < 3; b++) dot += r[b * 3 + a] * s[a * 3 + b]; // Σ q'·(R p') = tr(R·S)，S[a,b] = Σ p'_a q'_b
            scale = dot / trace;
            if (!(scale > 0)) throw AlgorithmStatusException.InsufficientEvidence("bad-scale", "求得的缩放不是正数，点对可能对应错误。");
        }
        var rp = rotation.Apply(px, py, pz);
        var pose = Pose3D.FromMatrix(rotation.ToRotationMatrix(), qx - scale * rp.X, qy - scale * rp.Y, qz - scale * rp.Z);
        var fit = new RigidTransformFit(pose, scale, new double[n]);
        double sum = 0, max = 0;
        for (int i = 0; i < n; i++)
        {
            double e = fit.Apply(from[i]).DistanceTo(to[i]);
            fit.ResidualArray[i] = e; sum += e * e; if (e > max) max = e;
        }
        fit.Rms = Math.Sqrt(sum / n); fit.MaxError = max;
        return fit;
    }

    /// <summary>
    /// Horn：交叉协方差 S（S[a,b] = Σ p'_a q'_b，行主序 9 项）→ 使 Σ|R p' − q'|² 最小的单位四元数 (w, x, y, z)。
    /// 只用到 S，因此也可用于不去质心的纯旋转问题（例如手眼标定的旋转轴对齐）。
    /// </summary>
    internal static double[] HornQuaternion(double[] s)
    {
        double sxx = s[0], sxy = s[1], sxz = s[2], syx = s[3], syy = s[4], syz = s[5], szx = s[6], szy = s[7], szz = s[8];
        var nm = new double[4, 4]
        {
            { sxx + syy + szz, syz - szy, szx - sxz, sxy - syx },
            { syz - szy, sxx - syy - szz, sxy + syx, szx + sxz },
            { szx - sxz, sxy + syx, -sxx + syy - szz, syz + szy },
            { sxy - syx, szx + sxz, syz + szy, -sxx - syy + szz }
        };
        return LargestEigenvector4(nm);
    }

    /// <summary>4×4 对称矩阵最大特征值的单位特征向量（Jacobi），w 分量取非负。</summary>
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
                    double c = 1 / Math.Sqrt(t * t + 1), sn = t * c;
                    for (int k = 0; k < 4; k++) { double akp = a[k, p], akq = a[k, q]; a[k, p] = c * akp - sn * akq; a[k, q] = sn * akp + c * akq; }
                    for (int k = 0; k < 4; k++) { double apk = a[p, k], aqk = a[q, k]; a[p, k] = c * apk - sn * aqk; a[q, k] = sn * apk + c * aqk; }
                    for (int k = 0; k < 4; k++) { double vkp = v[k, p], vkq = v[k, q]; v[k, p] = c * vkp - sn * vkq; v[k, q] = sn * vkp + c * vkq; }
                }
        }
        int best = 0; for (int i = 1; i < 4; i++) if (a[i, i] > a[best, best]) best = i;
        double sign = v[0, best] < 0 ? -1 : 1;
        return new[] { sign * v[0, best], sign * v[1, best], sign * v[2, best], sign * v[3, best] };
    }
}

/// <summary>对应点变换结果：to ≈ Scale · R · from + t。</summary>
public sealed class RigidTransformFit
{
    internal RigidTransformFit(Pose3D pose, double scale, double[] residuals) { Pose = pose; Scale = scale; ResidualArray = residuals; }
    internal double[] ResidualArray { get; }
    /// <summary>旋转与平移（不含缩放）。</summary>
    public Pose3D Pose { get; }
    /// <summary>统一缩放；未要求求缩放时为 1。</summary>
    public double Scale { get; }
    /// <summary>每对点的残差距离（目标坐标系单位）。</summary>
    public IReadOnlyList<double> Residuals => ResidualArray;
    /// <summary>残差均方根。</summary>
    public double Rms { get; internal set; }
    /// <summary>最大残差。</summary>
    public double MaxError { get; internal set; }

    /// <summary>变换一个源点。</summary><param name="p">源坐标系中的点。</param><returns>目标坐标系中的点。</returns>
    public Point3D Apply(Point3D p)
    {
        var r = Pose.Rotate(p);
        return new Point3D(Scale * r.X + Pose.X, Scale * r.Y + Pose.Y, Scale * r.Z + Pose.Z);
    }

    /// <summary>一行摘要。</summary>
    public string Summary => string.Format(CultureInfo.InvariantCulture, "RMS {0:G4}，最大 {1:G4}，缩放 {2:G8}；{3}", Rms, MaxError, Scale, Pose);
}
