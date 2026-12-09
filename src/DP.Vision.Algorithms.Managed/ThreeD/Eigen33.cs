using System;

namespace DP.Vision.Algorithms;

/// <summary>
/// 3×3 对称半正定矩阵（协方差）的解析特征分解：先按最大元素缩放，三角公式求特征值，
/// 最小特征向量取 (A − λ₀I) 各行两两叉积中最长者。法向估计每点调用一次，不分配内存。
/// </summary>
internal static class Eigen33
{
    /// <summary>返回最小特征值对应的单位向量及三个特征值（升序）。矩阵为零时向量为 NaN。</summary>
    public static (double X, double Y, double Z, double L0, double L1, double L2) Smallest(double xx, double xy, double xz, double yy, double yz, double zz)
    {
        double scale = Math.Max(Math.Max(Math.Max(Math.Abs(xx), Math.Abs(xy)), Math.Max(Math.Abs(xz), Math.Abs(yy))), Math.Max(Math.Abs(yz), Math.Abs(zz)));
        if (!(scale > 0)) return (double.NaN, double.NaN, double.NaN, 0, 0, 0);
        double a = xx / scale, b = xy / scale, c = xz / scale, d = yy / scale, e = yz / scale, f = zz / scale;
        double q = (a + d + f) / 3;
        double p1 = b * b + c * c + e * e;
        double l0, l1, l2;
        double p2 = (a - q) * (a - q) + (d - q) * (d - q) + (f - q) * (f - q) + 2 * p1;
        if (p2 <= 1e-30) { l0 = l1 = l2 = q; }
        else
        {
            double p = Math.Sqrt(p2 / 6), ip = 1 / p;
            double b00 = (a - q) * ip, b01 = b * ip, b02 = c * ip, b11 = (d - q) * ip, b12 = e * ip, b22 = (f - q) * ip;
            double det = b00 * (b11 * b22 - b12 * b12) - b01 * (b01 * b22 - b12 * b02) + b02 * (b01 * b12 - b11 * b02);
            double r = Math.Max(-1, Math.Min(1, det / 2)), phi = Math.Acos(r) / 3;
            l2 = q + 2 * p * Math.Cos(phi);
            l0 = q + 2 * p * Math.Cos(phi + 2 * Math.PI / 3);
            l1 = 3 * q - l0 - l2;
        }
        // (A − λ₀I) 的行张成与特征向量正交的平面，两行叉积即特征向量，取最长的那个最稳。
        double r0x = a - l0, r0y = b, r0z = c, r1x = b, r1y = d - l0, r1z = e, r2x = c, r2y = e, r2z = f - l0;
        double c01x = r0y * r1z - r0z * r1y, c01y = r0z * r1x - r0x * r1z, c01z = r0x * r1y - r0y * r1x;
        double c02x = r0y * r2z - r0z * r2y, c02y = r0z * r2x - r0x * r2z, c02z = r0x * r2y - r0y * r2x;
        double c12x = r1y * r2z - r1z * r2y, c12y = r1z * r2x - r1x * r2z, c12z = r1x * r2y - r1y * r2x;
        double n01 = c01x * c01x + c01y * c01y + c01z * c01z, n02 = c02x * c02x + c02y * c02y + c02z * c02z, n12 = c12x * c12x + c12y * c12y + c12z * c12z;
        double vx, vy, vz, n;
        if (n01 >= n02 && n01 >= n12) { vx = c01x; vy = c01y; vz = c01z; n = n01; }
        else if (n02 >= n12) { vx = c02x; vy = c02y; vz = c02z; n = n02; }
        else { vx = c12x; vy = c12y; vz = c12z; n = n12; }
        if (!(n > 1e-30))
        {
            // 最小特征值二重或三重（共线/各向同性）：向量不唯一，交给调用方按特征值判断。
            return (double.NaN, double.NaN, double.NaN, Math.Max(0, l0) * scale, Math.Max(0, l1) * scale, l2 * scale);
        }
        n = Math.Sqrt(n);
        return (vx / n, vy / n, vz / n, Math.Max(0, l0) * scale, Math.Max(0, l1) * scale, l2 * scale);
    }
}
