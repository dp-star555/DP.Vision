using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Globalization;

namespace DP.Vision;

/// <summary>欧拉角的矩阵乘法顺序：R = R₁(a)·R₂(b)·R₃(c)，角度按名字顺序给出。</summary>
public enum EEulerOrder
{
    /// <summary>R = Rz(c)·Ry(b)·Rx(a)：先绕固定 X 转 a、再绕固定 Y 转 b、再绕固定 Z 转 c（Fanuc W/P/R、Yaskawa Rx/Ry/Rz；KUKA A/B/C 对应 c/b/a）。</summary>
    [Description("固定轴 XYZ (Rz·Ry·Rx)")] FixedXYZ,
    /// <summary>R = Rx(a)·Ry(b)·Rz(c)：绕自身 X、新 Y、新 Z 依次转（Stäubli、部分 HALCON 位姿类型）。</summary>
    [Description("动轴 XYZ (Rx·Ry·Rz)")] MovingXYZ,
    /// <summary>R = Rz(a)·Ry(b)·Rz(c)：ZYZ 欧拉角。</summary>
    [Description("动轴 ZYZ")] MovingZYZ
}

/// <summary>
/// 三维刚体位姿：p' = R·p + t。不可变；<c>a * b</c> 表示先做 b 再做 a（与矩阵乘法一致）。
/// 角度单位一律为度；四元数为 (w, x, y, z)，w ≥ 0。
/// </summary>
public sealed class Pose3D : IEquatable<Pose3D>
{
    private readonly double[] _r; // 行优先 3×3

    private Pose3D(double[] r, double tx, double ty, double tz) { _r = r; X = tx; Y = ty; Z = tz; }

    /// <summary>单位位姿。</summary>
    public static Pose3D Identity { get; } = new Pose3D(new double[] { 1, 0, 0, 0, 1, 0, 0, 0, 1 }, 0, 0, 0);

    /// <summary>平移 X。</summary>
    public double X { get; }
    /// <summary>平移 Y。</summary>
    public double Y { get; }
    /// <summary>平移 Z。</summary>
    public double Z { get; }
    /// <summary>平移。</summary>
    public Point3D Translation => new Point3D(X, Y, Z);
    /// <summary>旋转矩阵元素 (row, column)。</summary>
    public double this[int row, int column] => (uint)row < 3 && (uint)column < 3 ? _r[row * 3 + column] : throw new ArgumentOutOfRangeException(row < 0 || row > 2 ? nameof(row) : nameof(column));

    /// <summary>旋转角（度，0..180）。</summary>
    public double RotationAngle
    {
        get
        {
            // atan2(sin, cos)：小角度时不像 acos 那样丢精度。
            var r = _r; double sx = r[7] - r[5], sy = r[2] - r[6], sz = r[3] - r[1];
            return Math.Atan2(Math.Sqrt(sx * sx + sy * sy + sz * sz) / 2, (r[0] + r[4] + r[8] - 1) / 2) * 180 / Math.PI;
        }
    }

    /// <summary>由旋转矩阵（行优先 9 个）与平移创建；矩阵须正交且行列式为 +1（容差 1e-6），orthonormalize 为 true 时先做极分解正交化。</summary>
    public static Pose3D FromMatrix(IReadOnlyList<double> rotation, double tx, double ty, double tz, bool orthonormalize = false)
    {
        if (rotation == null || rotation.Count != 9) throw new ArgumentException("旋转矩阵必须是 3×3 共 9 个元素。", nameof(rotation));
        var r = new double[9]; for (int i = 0; i < 9; i++) r[i] = rotation[i];
        CheckFinite(r, tx, ty, tz);
        if (orthonormalize) r = Orthonormalize(r);
        if (OrthoError(r) > 1e-6) throw new ArgumentException("旋转矩阵不是正交矩阵（或行列式不为 +1）。", nameof(rotation));
        return new Pose3D(r, tx, ty, tz);
    }

    /// <summary>由 3×4 行优先矩阵（r00 r01 r02 tx r10 … tz，与 <see cref="VisionPointCloud.Transform"/> 相同）或 4×4 齐次矩阵创建。</summary>
    public static Pose3D FromMatrix(IReadOnlyList<double> matrix, bool orthonormalize = false)
    {
        if (matrix == null || (matrix.Count != 12 && matrix.Count != 16)) throw new ArgumentException("矩阵必须是 3×4 或 4×4。", nameof(matrix));
        if (matrix.Count == 16 && (matrix[12] != 0 || matrix[13] != 0 || matrix[14] != 0 || matrix[15] != 1)) throw new ArgumentException("4×4 矩阵最后一行必须是 0 0 0 1。", nameof(matrix));
        var r = new[] { matrix[0], matrix[1], matrix[2], matrix[4], matrix[5], matrix[6], matrix[8], matrix[9], matrix[10] };
        return FromMatrix(r, matrix[3], matrix[7], matrix[11], orthonormalize);
    }

    /// <summary>纯平移。</summary>
    public static Pose3D FromTranslation(double tx, double ty, double tz) { CheckFinite(Array.Empty<double>(), tx, ty, tz); return new Pose3D((double[])Identity._r.Clone(), tx, ty, tz); }

    /// <summary>由欧拉角（度）与平移创建。</summary>
    public static Pose3D FromEuler(double tx, double ty, double tz, double a, double b, double c, EEulerOrder order = EEulerOrder.FixedXYZ)
    {
        CheckFinite(new[] { a, b, c }, tx, ty, tz);
        double[] m = order switch
        {
            EEulerOrder.FixedXYZ => Mul(Mul(Rot(2, c), Rot(1, b)), Rot(0, a)),
            EEulerOrder.MovingXYZ => Mul(Mul(Rot(0, a), Rot(1, b)), Rot(2, c)),
            EEulerOrder.MovingZYZ => Mul(Mul(Rot(2, a), Rot(1, b)), Rot(2, c)),
            _ => throw new ArgumentOutOfRangeException(nameof(order))
        };
        return new Pose3D(m, tx, ty, tz);
    }

    /// <summary>欧拉角（度），与 <see cref="FromEuler"/> 互逆；万向锁时第三个角取 0。</summary>
    public (double A, double B, double C) ToEuler(EEulerOrder order = EEulerOrder.FixedXYZ)
    {
        var r = _r; const double deg = 180 / Math.PI;
        switch (order)
        {
            case EEulerOrder.FixedXYZ:
            {
                // R = Rz(c)Ry(b)Rx(a)：r20 = −sin b。
                double sb = -r[6];
                if (Math.Abs(sb) > 1 - 1e-12) return (Math.Atan2(-r[5], r[4]) * deg, Math.Asin(Math.Max(-1, Math.Min(1, sb))) * deg, 0);
                return (Math.Atan2(r[7], r[8]) * deg, Math.Asin(sb) * deg, Math.Atan2(r[3], r[0]) * deg);
            }
            case EEulerOrder.MovingXYZ:
            {
                // R = Rx(a)Ry(b)Rz(c)：r02 = sin b。
                double sb = r[2];
                if (Math.Abs(sb) > 1 - 1e-12) return (Math.Atan2(r[7], r[4]) * deg, Math.Asin(Math.Max(-1, Math.Min(1, sb))) * deg, 0);
                return (Math.Atan2(-r[5], r[8]) * deg, Math.Asin(sb) * deg, Math.Atan2(-r[1], r[0]) * deg);
            }
            case EEulerOrder.MovingZYZ:
            {
                double cb = Math.Max(-1, Math.Min(1, r[8]));
                if (Math.Abs(cb) > 1 - 1e-12) return (Math.Atan2(-r[1], r[4]) * deg, cb > 0 ? 0 : 180, 0);
                return (Math.Atan2(r[5], r[2]) * deg, Math.Acos(cb) * deg, Math.Atan2(r[7], -r[6]) * deg);
            }
            default: throw new ArgumentOutOfRangeException(nameof(order));
        }
    }

    /// <summary>由四元数 (w, x, y, z)（自动单位化）与平移创建。</summary>
    public static Pose3D FromQuaternion(double tx, double ty, double tz, double w, double x, double y, double z)
    {
        CheckFinite(new[] { w, x, y, z }, tx, ty, tz);
        double n = Math.Sqrt(w * w + x * x + y * y + z * z);
        if (!(n > 1e-12)) throw new ArgumentException("四元数长度为 0。");
        w /= n; x /= n; y /= n; z /= n;
        var r = new[]
        {
            1 - 2 * (y * y + z * z), 2 * (x * y - w * z), 2 * (x * z + w * y),
            2 * (x * y + w * z), 1 - 2 * (x * x + z * z), 2 * (y * z - w * x),
            2 * (x * z - w * y), 2 * (y * z + w * x), 1 - 2 * (x * x + y * y)
        };
        return new Pose3D(r, tx, ty, tz);
    }

    /// <summary>单位四元数 (w, x, y, z)，w ≥ 0。</summary>
    public (double W, double X, double Y, double Z) ToQuaternion()
    {
        var r = _r; double tr = r[0] + r[4] + r[8], w, x, y, z;
        if (tr > 0) { double s = Math.Sqrt(tr + 1) * 2; w = s / 4; x = (r[7] - r[5]) / s; y = (r[2] - r[6]) / s; z = (r[3] - r[1]) / s; }
        else if (r[0] > r[4] && r[0] > r[8]) { double s = Math.Sqrt(1 + r[0] - r[4] - r[8]) * 2; w = (r[7] - r[5]) / s; x = s / 4; y = (r[1] + r[3]) / s; z = (r[2] + r[6]) / s; }
        else if (r[4] > r[8]) { double s = Math.Sqrt(1 + r[4] - r[0] - r[8]) * 2; w = (r[2] - r[6]) / s; x = (r[1] + r[3]) / s; y = s / 4; z = (r[5] + r[7]) / s; }
        else { double s = Math.Sqrt(1 + r[8] - r[0] - r[4]) * 2; w = (r[3] - r[1]) / s; x = (r[2] + r[6]) / s; y = (r[5] + r[7]) / s; z = s / 4; }
        if (w < 0) { w = -w; x = -x; y = -y; z = -z; }
        double n = Math.Sqrt(w * w + x * x + y * y + z * z);
        return (w / n, x / n, y / n, z / n);
    }

    /// <summary>由旋转轴（不必单位化）、角度（度）与平移创建。</summary>
    public static Pose3D FromAxisAngle(double tx, double ty, double tz, double axisX, double axisY, double axisZ, double angle)
    {
        CheckFinite(new[] { axisX, axisY, axisZ, angle }, tx, ty, tz);
        double n = Math.Sqrt(axisX * axisX + axisY * axisY + axisZ * axisZ);
        if (!(n > 1e-12)) { if (angle == 0) return FromTranslation(tx, ty, tz); throw new ArgumentException("旋转轴长度为 0。"); }
        double h = angle * Math.PI / 360, s = Math.Sin(h) / n;
        return FromQuaternion(tx, ty, tz, Math.Cos(h), axisX * s, axisY * s, axisZ * s);
    }

    /// <summary>旋转向量（单位轴 × 角度，弧度）。</summary>
    public (double X, double Y, double Z) ToRotationVector()
    {
        var (w, x, y, z) = ToQuaternion();
        double s = Math.Sqrt(x * x + y * y + z * z);
        if (s < 1e-15) return (0, 0, 0);
        double angle = 2 * Math.Atan2(s, w);
        return (x / s * angle, y / s * angle, z / s * angle);
    }

    /// <summary>由旋转向量（弧度）与平移创建。</summary>
    public static Pose3D FromRotationVector(double tx, double ty, double tz, double rx, double ry, double rz)
    {
        CheckFinite(new[] { rx, ry, rz }, tx, ty, tz);
        double angle = Math.Sqrt(rx * rx + ry * ry + rz * rz);
        // q = (cos(θ/2), sin(θ/2)·r/θ)；θ 很小时 sin(θ/2)/θ → 1/2，避免除以接近 0 的轴长。
        double s = angle > 1e-8 ? Math.Sin(angle / 2) / angle : 0.5;
        return FromQuaternion(tx, ty, tz, Math.Cos(angle / 2), rx * s, ry * s, rz * s);
    }

    /// <summary>复合：先 b 后 a。</summary>
    public static Pose3D operator *(Pose3D a, Pose3D b)
    {
        if (a is null) throw new ArgumentNullException(nameof(a));
        if (b is null) throw new ArgumentNullException(nameof(b));
        var r = Mul(a._r, b._r);
        var t = a.Apply(b.X, b.Y, b.Z);
        return new Pose3D(r, t.X, t.Y, t.Z);
    }

    /// <summary>逆位姿。</summary>
    public Pose3D Inverse()
    {
        var r = _r; var rt = new[] { r[0], r[3], r[6], r[1], r[4], r[7], r[2], r[5], r[8] };
        return new Pose3D(rt, -(rt[0] * X + rt[1] * Y + rt[2] * Z), -(rt[3] * X + rt[4] * Y + rt[5] * Z), -(rt[6] * X + rt[7] * Y + rt[8] * Z));
    }

    /// <summary>变换点。</summary>
    public Point3D Apply(Point3D p) => Apply(p.X, p.Y, p.Z);
    /// <summary>变换点。</summary>
    public Point3D Apply(double x, double y, double z) { var r = _r; return new Point3D(r[0] * x + r[1] * y + r[2] * z + X, r[3] * x + r[4] * y + r[5] * z + Y, r[6] * x + r[7] * y + r[8] * z + Z); }
    /// <summary>只旋转（方向、法向）。</summary>
    public Point3D Rotate(Point3D v) { var r = _r; return new Point3D(r[0] * v.X + r[1] * v.Y + r[2] * v.Z, r[3] * v.X + r[4] * v.Y + r[5] * v.Z, r[6] * v.X + r[7] * v.Y + r[8] * v.Z); }

    /// <summary>3×4 行优先矩阵，可直接交给 <see cref="VisionPointCloud.Transform"/>。</summary>
    public double[] ToMatrix() { var r = _r; return new[] { r[0], r[1], r[2], X, r[3], r[4], r[5], Y, r[6], r[7], r[8], Z }; }
    /// <summary>旋转矩阵（行优先 9 个）。</summary>
    public double[] ToRotationMatrix() => (double[])_r.Clone();

    /// <summary>变换点云。</summary>
    public VisionPointCloud Apply(VisionPointCloud cloud) => (cloud ?? throw new ArgumentNullException(nameof(cloud))).Transform(ToMatrix());

    /// <summary>两位姿的差：平移距离与相对旋转角（度）。</summary>
    public (double Translation, double RotationDegrees) DistanceTo(Pose3D other)
    {
        if (other is null) throw new ArgumentNullException(nameof(other));
        var d = Inverse() * other;
        return (Math.Sqrt((X - other.X) * (X - other.X) + (Y - other.Y) * (Y - other.Y) + (Z - other.Z) * (Z - other.Z)), d.RotationAngle);
    }

    /// <inheritdoc/>
    public bool Equals(Pose3D? other)
    {
        if (other is null) return false;
        for (int i = 0; i < 9; i++) if (!_r[i].Equals(other._r[i])) return false;
        return X.Equals(other.X) && Y.Equals(other.Y) && Z.Equals(other.Z);
    }
    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is Pose3D p && Equals(p);
    /// <inheritdoc/>
    public override int GetHashCode() { unchecked { int h = X.GetHashCode() * 397 ^ Y.GetHashCode() * 31 ^ Z.GetHashCode(); foreach (var v in _r) h = h * 31 ^ v.GetHashCode(); return h; } }
    /// <inheritdoc/>
    public override string ToString()
    {
        var (a, b, c) = ToEuler();
        return string.Format(CultureInfo.InvariantCulture, "t=({0:G6}, {1:G6}, {2:G6}) r=({3:F4}°, {4:F4}°, {5:F4}°)", X, Y, Z, a, b, c);
    }

    private static void CheckFinite(double[] values, double tx, double ty, double tz)
    {
        foreach (var v in values) if (v - v != 0) throw new ArgumentException("位姿参数必须是有限值。");
        if (tx - tx != 0 || ty - ty != 0 || tz - tz != 0) throw new ArgumentException("位姿参数必须是有限值。");
    }

    private static double[] Rot(int axis, double degrees)
    {
        double a = degrees * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a);
        return axis switch
        {
            0 => new[] { 1, 0, 0, 0, c, -s, 0, s, c },
            1 => new[] { c, 0, s, 0, 1, 0, -s, 0, c },
            _ => new[] { c, -s, 0, s, c, 0, 0, 0, 1 }
        };
    }

    private static double[] Mul(double[] a, double[] b)
    {
        var m = new double[9];
        for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) m[i * 3 + j] = a[i * 3] * b[j] + a[i * 3 + 1] * b[3 + j] + a[i * 3 + 2] * b[6 + j];
        return m;
    }

    private static double OrthoError(double[] r)
    {
        double e = 0;
        for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++)
        {
            double dot = r[i * 3] * r[j * 3] + r[i * 3 + 1] * r[j * 3 + 1] + r[i * 3 + 2] * r[j * 3 + 2];
            e = Math.Max(e, Math.Abs(dot - (i == j ? 1 : 0)));
        }
        double det = r[0] * (r[4] * r[8] - r[5] * r[7]) - r[1] * (r[3] * r[8] - r[5] * r[6]) + r[2] * (r[3] * r[7] - r[4] * r[6]);
        return Math.Max(e, Math.Abs(det - 1));
    }

    /// <summary>极分解正交化：R ← (R + R⁻ᵀ)/2 迭代到收敛；行列式为负时拒绝（那是镜像，不是旋转）。</summary>
    internal static double[] Orthonormalize(double[] m)
    {
        var r = (double[])m.Clone();
        for (int iteration = 0; iteration < 50; iteration++)
        {
            double det = r[0] * (r[4] * r[8] - r[5] * r[7]) - r[1] * (r[3] * r[8] - r[5] * r[6]) + r[2] * (r[3] * r[7] - r[4] * r[6]);
            if (!(det > 1e-12)) throw new ArgumentException("矩阵奇异或含镜像，无法正交化为旋转。");
            // R⁻ᵀ = 伴随矩阵 / det（余子式矩阵）。
            var cof = new[]
            {
                r[4] * r[8] - r[5] * r[7], r[5] * r[6] - r[3] * r[8], r[3] * r[7] - r[4] * r[6],
                r[2] * r[7] - r[1] * r[8], r[0] * r[8] - r[2] * r[6], r[1] * r[6] - r[0] * r[7],
                r[1] * r[5] - r[2] * r[4], r[2] * r[3] - r[0] * r[5], r[0] * r[4] - r[1] * r[3]
            };
            double change = 0;
            for (int i = 0; i < 9; i++) { double v = (r[i] + cof[i] / det) / 2; change = Math.Max(change, Math.Abs(v - r[i])); r[i] = v; }
            if (change < 1e-15) break;
        }
        return r;
    }
}
