using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>
/// 托管 N 点标定：相似为闭式最小二乘（分别求不镜像与镜像，取残差小者），仿射为线性最小二乘，
/// 透视为归一化 DLT 初值加 Levenberg-Marquardt 细化目标坐标残差。
/// </summary>
public sealed class PointCalibrator : IPointCalibrator
{
    /// <inheritdoc/>
    public PlaneCalibration Calibrate(IReadOnlyList<CalibrationSample> samples, ECalibrationModel model, CancellationToken token = default)
    {
        PlaneCalibration.Validate(samples, model);
        token.ThrowIfCancellationRequested();
        var copy = samples.ToArray();
        switch (model)
        {
            case ECalibrationModel.Similarity:
            {
                var proper = PlaneCalibration.FromMatrix(model, Similarity(copy, false), copy);
                var mirrored = PlaneCalibration.FromMatrix(model, Similarity(copy, true), copy);
                return mirrored.RmsError < proper.RmsError ? mirrored : proper;
            }
            case ECalibrationModel.Affine:
            {
                var a = CalibrationSolver.SolveAffine(copy, token: token);
                return PlaneCalibration.FromMatrix(model, new[] { a.M11, a.M12, a.Tx, a.M21, a.M22, a.Ty, 0, 0, 1 }, copy);
            }
            default:
                return PlaneCalibration.FromMatrix(model, Projective(copy, token), copy);
        }
    }

    /// <summary>闭式相似最小二乘；mirror 为真时先把源 Y 取反再求解，再把镜像并回矩阵。</summary>
    private static double[] Similarity(CalibrationSample[] samples, bool mirror)
    {
        double sign = mirror ? -1 : 1;
        double sx = samples.Average(s => s.Source.X), sy = samples.Average(s => sign * s.Source.Y);
        double tx = samples.Average(s => s.Target.X), ty = samples.Average(s => s.Target.Y);
        double norm = 0, dot = 0, cross = 0;
        foreach (var s in samples)
        {
            double x = s.Source.X - sx, y = sign * s.Source.Y - sy, u = s.Target.X - tx, v = s.Target.Y - ty;
            norm += x * x + y * y; dot += x * u + y * v; cross += x * v - y * u;
        }

        double a = dot / norm, b = cross / norm;
        double ox = tx - (a * sx - b * sy), oy = ty - (b * sx + a * sy);
        return new[] { a, -b * sign, ox, b, a * sign, oy, 0, 0, 1 };
    }

    private static double[] Projective(CalibrationSample[] samples, CancellationToken token)
    {
        var (source, sourceT) = Normalize(samples.Select(s => s.Source).ToArray());
        var (target, targetT) = Normalize(samples.Select(s => s.Target).ToArray());
        // 归一化 DLT：AᵀA 最小特征值对应的特征向量。
        var m = new double[81];
        var row = new double[9];
        for (int i = 0; i < source.Length; i++)
        {
            double x = source[i].X, y = source[i].Y, u = target[i].X, v = target[i].Y;
            for (int r = 0; r < 2; r++)
            {
                if (r == 0) { row[0] = -x; row[1] = -y; row[2] = -1; row[3] = 0; row[4] = 0; row[5] = 0; row[6] = u * x; row[7] = u * y; row[8] = u; }
                else { row[0] = 0; row[1] = 0; row[2] = 0; row[3] = -x; row[4] = -y; row[5] = -1; row[6] = v * x; row[7] = v * y; row[8] = v; }
                for (int j = 0; j < 9; j++) for (int k = 0; k < 9; k++) m[j * 9 + k] += row[j] * row[k];
            }
        }

        var h = SmallestEigenvector(m, 9);
        if (Math.Abs(h[8]) < 1e-12) throw new InvalidOperationException("Projective calibration is degenerate.");
        for (int i = 0; i < 9; i++) h[i] /= h[8];
        Refine(h, source, target, token);
        // H = T_target⁻¹ · Hn · T_source
        return Multiply(Inverse(targetT), Multiply(h, sourceT));
    }

    /// <summary>平移到质心并统一缩放到平均距离 √2；返回归一化后的点和 3×3 变换。</summary>
    private static (Coordinate2D[] Points, double[] Transform) Normalize(Coordinate2D[] points)
    {
        double mx = points.Average(p => p.X), my = points.Average(p => p.Y);
        double mean = points.Average(p => Math.Sqrt((p.X - mx) * (p.X - mx) + (p.Y - my) * (p.Y - my)));
        double s = Math.Sqrt(2) / mean;
        return (points.Select(p => new Coordinate2D((p.X - mx) * s, (p.Y - my) * s)).ToArray(), new[] { s, 0, -s * mx, 0, s, -s * my, 0, 0, 1 });
    }

    /// <summary>在归一化坐标中用 LM 最小化目标残差平方和；目标归一化是等比缩放，最优解与原坐标一致。</summary>
    private static void Refine(double[] h, Coordinate2D[] source, Coordinate2D[] target, CancellationToken token)
    {
        double lambda = 1e-3, cost = Cost(h, source, target);
        var jtj = new double[64]; var jtr = new double[8]; var jacobian = new double[16];
        for (int iteration = 0; iteration < 100; iteration++)
        {
            token.ThrowIfCancellationRequested();
            Array.Clear(jtj, 0, 64); Array.Clear(jtr, 0, 8);
            for (int i = 0; i < source.Length; i++)
            {
                double x = source[i].X, y = source[i].Y, w = h[6] * x + h[7] * y + 1;
                double u = (h[0] * x + h[1] * y + h[2]) / w, v = (h[3] * x + h[4] * y + h[5]) / w;
                double ru = u - target[i].X, rv = v - target[i].Y;
                Array.Clear(jacobian, 0, 16);
                jacobian[0] = x / w; jacobian[1] = y / w; jacobian[2] = 1 / w; jacobian[6] = -u * x / w; jacobian[7] = -u * y / w;
                jacobian[11] = x / w; jacobian[12] = y / w; jacobian[13] = 1 / w; jacobian[14] = -v * x / w; jacobian[15] = -v * y / w;
                for (int j = 0; j < 8; j++)
                {
                    jtr[j] += jacobian[j] * ru + jacobian[8 + j] * rv;
                    for (int k = 0; k < 8; k++) jtj[j * 8 + k] += jacobian[j] * jacobian[k] + jacobian[8 + j] * jacobian[8 + k];
                }
            }

            bool improved = false;
            while (lambda < 1e12)
            {
                var a = (double[])jtj.Clone();
                for (int j = 0; j < 8; j++) a[j * 8 + j] *= 1 + lambda;
                var step = Solve(a, jtr.Select(r => -r).ToArray(), 8);
                if (step == null) { lambda *= 10; continue; }
                var candidate = (double[])h.Clone();
                for (int j = 0; j < 8; j++) candidate[j] += step[j];
                double next = Cost(candidate, source, target);
                if (next < cost)
                {
                    bool converged = cost - next <= 1e-15 * (1 + cost);
                    Array.Copy(candidate, h, 9); cost = next; lambda = Math.Max(lambda / 10, 1e-12); improved = true;
                    if (converged) return;
                    break;
                }

                lambda *= 10;
            }

            if (!improved) return;
        }
    }

    private static double Cost(double[] h, Coordinate2D[] source, Coordinate2D[] target)
    {
        double sum = 0;
        for (int i = 0; i < source.Length; i++)
        {
            double x = source[i].X, y = source[i].Y, w = h[6] * x + h[7] * y + h[8];
            double du = (h[0] * x + h[1] * y + h[2]) / w - target[i].X, dv = (h[3] * x + h[4] * y + h[5]) / w - target[i].Y;
            sum += du * du + dv * dv;
        }

        return double.IsNaN(sum) ? double.PositiveInfinity : sum;
    }

    /// <summary>对称矩阵的循环 Jacobi 特征分解，返回最小特征值对应的单位特征向量。</summary>
    private static double[] SmallestEigenvector(double[] matrix, int n)
    {
        var a = (double[])matrix.Clone();
        var v = new double[n * n];
        for (int i = 0; i < n; i++) v[i * n + i] = 1;
        for (int sweep = 0; sweep < 100; sweep++)
        {
            double off = 0;
            for (int p = 0; p < n; p++) for (int q = p + 1; q < n; q++) off += a[p * n + q] * a[p * n + q];
            if (off < 1e-30) break;
            for (int p = 0; p < n; p++)
                for (int q = p + 1; q < n; q++)
                {
                    double apq = a[p * n + q];
                    if (Math.Abs(apq) < 1e-300) continue;
                    double theta = (a[q * n + q] - a[p * n + p]) / (2 * apq);
                    double t = Math.Sign(theta) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1));
                    if (theta == 0) t = 1;
                    double c = 1 / Math.Sqrt(t * t + 1), s = t * c;
                    for (int k = 0; k < n; k++)
                    {
                        double akp = a[k * n + p], akq = a[k * n + q];
                        a[k * n + p] = c * akp - s * akq; a[k * n + q] = s * akp + c * akq;
                    }
                    for (int k = 0; k < n; k++)
                    {
                        double apk = a[p * n + k], aqk = a[q * n + k];
                        a[p * n + k] = c * apk - s * aqk; a[q * n + k] = s * apk + c * aqk;
                    }
                    for (int k = 0; k < n; k++)
                    {
                        double vkp = v[k * n + p], vkq = v[k * n + q];
                        v[k * n + p] = c * vkp - s * vkq; v[k * n + q] = s * vkp + c * vkq;
                    }
                }
        }

        int best = 0;
        for (int i = 1; i < n; i++) if (a[i * n + i] < a[best * n + best]) best = i;
        var result = new double[n];
        for (int k = 0; k < n; k++) result[k] = v[k * n + best];
        return result;
    }

    private static double[]? Solve(double[] a, double[] b, int n)
    {
        a = (double[])a.Clone(); b = (double[])b.Clone();
        for (int col = 0; col < n; col++)
        {
            int pivot = col;
            for (int r = col + 1; r < n; r++) if (Math.Abs(a[r * n + col]) > Math.Abs(a[pivot * n + col])) pivot = r;
            if (Math.Abs(a[pivot * n + col]) < 1e-300) return null;
            if (pivot != col)
            {
                for (int k = 0; k < n; k++) (a[col * n + k], a[pivot * n + k]) = (a[pivot * n + k], a[col * n + k]);
                (b[col], b[pivot]) = (b[pivot], b[col]);
            }
            for (int r = col + 1; r < n; r++)
            {
                double f = a[r * n + col] / a[col * n + col];
                for (int k = col; k < n; k++) a[r * n + k] -= f * a[col * n + k];
                b[r] -= f * b[col];
            }
        }

        var x = new double[n];
        for (int r = n - 1; r >= 0; r--)
        {
            double sum = b[r];
            for (int k = r + 1; k < n; k++) sum -= a[r * n + k] * x[k];
            x[r] = sum / a[r * n + r];
        }

        return x;
    }

    private static double[] Multiply(double[] a, double[] b)
    {
        var c = new double[9];
        for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) for (int k = 0; k < 3; k++) c[i * 3 + j] += a[i * 3 + k] * b[k * 3 + j];
        return c;
    }

    /// <summary>归一化变换（等比缩放加平移）的逆。</summary>
    private static double[] Inverse(double[] t) => new[] { 1 / t[0], 0, -t[2] / t[0], 0, 1 / t[4], -t[5] / t[4], 0, 0, 1 };
}
