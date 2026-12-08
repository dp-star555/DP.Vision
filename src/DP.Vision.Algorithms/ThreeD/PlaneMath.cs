using System;
using System.Collections.Generic;

namespace DP.Vision.Algorithms;

/// <summary>
/// 与引擎无关的平面数学：正交最小二乘平面（协方差最小特征向量）和按阈值统计内点。
/// 各引擎的平面拟合都用这里统一计算内点数、RMS、平面度，保证同一平面在不同引擎下给出相同的统计量。
/// </summary>
public static class PlaneMath
{
    /// <summary>对 xyz（交错）中指定点做正交最小二乘平面。</summary>
    /// <param name="xyz">x,y,z 交错坐标。</param><param name="indices">参与的点索引；null 为全部有效点。</param><returns>平面；点数不足或共线时返回 null。</returns>
    public static VisionPlane? FitLeastSquares(float[] xyz, IReadOnlyList<int>? indices = null)
    {
        if (xyz == null) throw new ArgumentNullException(nameof(xyz));
        int n = indices?.Count ?? xyz.Length / 3;
        var list = indices as List<int>; var array = indices as int[];
        // 先求均值再求中心化二阶矩（两遍），大坐标偏移下数值稳定。
        double sx = 0, sy = 0, sz = 0; int m = 0;
        for (int k = 0; k < n; k++)
        {
            int i = (indices == null ? k : array != null ? array[k] : list != null ? list[k] : indices[k]) * 3; float x = xyz[i], y = xyz[i + 1], z = xyz[i + 2];
            if (float.IsNaN(x) || float.IsNaN(y) || float.IsNaN(z) || float.IsInfinity(x) || float.IsInfinity(y) || float.IsInfinity(z)) continue;
            sx += x; sy += y; sz += z; m++;
        }
        if (m < 3) return null;
        double cx = sx / m, cy = sy / m, cz = sz / m;
        double xx = 0, xy = 0, xz = 0, yy = 0, yz = 0, zz = 0;
        for (int k = 0; k < n; k++)
        {
            int i = (indices == null ? k : array != null ? array[k] : list != null ? list[k] : indices[k]) * 3; float fx = xyz[i], fy = xyz[i + 1], fz = xyz[i + 2];
            if (float.IsNaN(fx) || float.IsNaN(fy) || float.IsNaN(fz) || float.IsInfinity(fx) || float.IsInfinity(fy) || float.IsInfinity(fz)) continue;
            double x = fx - cx, y = fy - cy, z = fz - cz;
            xx += x * x; xy += x * y; xz += x * z; yy += y * y; yz += y * z; zz += z * z;
        }
        var (nx, ny, nz, ratio) = SmallestEigenvector(xx, xy, xz, yy, yz, zz);
        if (ratio > .5) return null; // 第二小特征值也接近 0：点共线或重合，平面不唯一。
        return VisionPlane.FromPointNormal(new Point3D(cx, cy, cz), nx, ny, nz);
    }

    /// <summary>
    /// 由累加量求正交最小二乘平面：各量为以 (ox, oy, oz) 为原点的坐标和与二阶和（Σx、Σxx…），一遍扫描即可累加，
    /// 原点取在数据附近（如区域首点）以保持数值稳定。点数不足或退化时返回 null。
    /// </summary>
    /// <param name="count">点数。</param><param name="ox">原点X。</param><param name="oy">原点Y。</param><param name="oz">原点Z。</param>
    /// <param name="sx">Σx。</param><param name="sy">Σy。</param><param name="sz">Σz。</param>
    /// <param name="sxx">Σxx。</param><param name="sxy">Σxy。</param><param name="sxz">Σxz。</param><param name="syy">Σyy。</param><param name="syz">Σyz。</param><param name="szz">Σzz。</param>
    /// <returns>平面。</returns>
    public static VisionPlane? FromSums(long count, double ox, double oy, double oz, double sx, double sy, double sz, double sxx, double sxy, double sxz, double syy, double syz, double szz)
    {
        if (count < 3) return null;
        double n = count, mx = sx / n, my = sy / n, mz = sz / n;
        var (nx, ny, nz, ratio) = SmallestEigenvector(sxx - n * mx * mx, sxy - n * mx * my, sxz - n * mx * mz, syy - n * my * my, syz - n * my * mz, szz - n * mz * mz);
        if (ratio > .5 || double.IsNaN(nx)) return null;
        return VisionPlane.FromPointNormal(new Point3D(ox + mx, oy + my, oz + mz), nx, ny, nz);
    }

    /// <summary>统计平面的内点。</summary>
    /// <param name="plane">平面。</param><param name="xyz">坐标。</param><param name="threshold">内点距离阈值。</param><param name="inliers">输出内点索引；null 不输出。</param>
    /// <returns>(有效点数, 内点数, 内点 RMS, 内点平面度)。</returns>
    public static (int Valid, int Inliers, double Rms, double Flatness) Evaluate(VisionPlane plane, float[] xyz, double threshold, List<int>? inliers = null)
    {
        if (plane == null) throw new ArgumentNullException(nameof(plane));
        if (xyz == null) throw new ArgumentNullException(nameof(xyz));
        int valid = 0, count = 0; double sum = 0, min = double.MaxValue, max = double.MinValue;
        inliers?.Clear();
        for (int i = 0, p = 0; i < xyz.Length; i += 3, p++)
        {
            double x = xyz[i], y = xyz[i + 1], z = xyz[i + 2];
            if (!Finite(x, y, z)) continue;
            valid++;
            double d = plane.SignedDistance(x, y, z);
            if (Math.Abs(d) > threshold) continue;
            count++; sum += d * d; if (d < min) min = d; if (d > max) max = d;
            inliers?.Add(p);
        }
        return (valid, count, count == 0 ? double.NaN : Math.Sqrt(sum / count), count == 0 ? double.NaN : max - min);
    }

    /// <summary>
    /// 3×3 对称矩阵最小特征值对应的单位特征向量（Jacobi 旋转），并返回 最小/第二小 特征值之比用于退化判断。
    /// </summary>
    public static (double X, double Y, double Z, double Ratio) SmallestEigenvector(double xx, double xy, double xz, double yy, double yz, double zz)
    {
        var a = new double[3, 3] { { xx, xy, xz }, { xy, yy, yz }, { xz, yz, zz } };
        var v = new double[3, 3] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };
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
                    double t = Math.Sign(theta) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1)); if (theta == 0) t = 1;
                    double c = 1 / Math.Sqrt(t * t + 1), s = t * c;
                    for (int k = 0; k < 3; k++) { double akp = a[k, p], akq = a[k, q]; a[k, p] = c * akp - s * akq; a[k, q] = s * akp + c * akq; }
                    for (int k = 0; k < 3; k++) { double apk = a[p, k], aqk = a[q, k]; a[p, k] = c * apk - s * aqk; a[q, k] = s * apk + c * aqk; }
                    for (int k = 0; k < 3; k++) { double vkp = v[k, p], vkq = v[k, q]; v[k, p] = c * vkp - s * vkq; v[k, q] = s * vkp + c * vkq; }
                }
        }
        int min = 0; for (int i = 1; i < 3; i++) if (a[i, i] < a[min, min]) min = i;
        int second = -1; for (int i = 0; i < 3; i++) if (i != min && (second < 0 || a[i, i] < a[second, second])) second = i;
        double ratio = a[second, second] <= 0 ? 1 : Math.Max(0, a[min, min]) / a[second, second];
        return (v[0, min], v[1, min], v[2, min], ratio);
    }

    private static bool Finite(double x, double y, double z) => !double.IsNaN(x) && !double.IsInfinity(x) && !double.IsNaN(y) && !double.IsInfinity(y) && !double.IsNaN(z) && !double.IsInfinity(z);
}
