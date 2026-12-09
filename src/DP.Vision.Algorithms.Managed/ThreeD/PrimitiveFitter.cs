using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace DP.Vision.Algorithms;

/// <summary>
/// 托管形状拟合（<c>managed.3d-primitive-fit</c>）：固定种子 RANSAC（球 4 点、直线 2 点、圆柱 2 点 + 法向），
/// 点多时候选只在等距抽取的 2 万点上计分，按 99% 置信度提前结束；最好候选在全部点上取内点，
/// 再做几何距离高斯-牛顿/LM 精修（直线为主成分），重取内点再精修一次。
/// 坐标先减去抽样点逐轴中位数（不用均值：个别离谱的点，例如传感器给出的 1e30，会把均值拖走、让其余点在减法里丢光精度），避免大偏移丢精度。
/// </summary>
public sealed class PrimitiveFitter : IPrimitiveFitter
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "managed.3d-primitive-fit";
    private const int ScoreSample = 20_000, RefineSample = 50_000;

    /// <inheritdoc/>
    public PrimitiveFitResult Fit(VisionPointCloud cloud, PrimitiveFitOptions options, CancellationToken token = default)
    {
        if (cloud == null) throw new ArgumentNullException(nameof(cloud));
        if (options == null) throw new ArgumentNullException(nameof(options));
        options.Validate();
        var all = cloud.ToPositionArray();
        float[]? normalsAll = null;
        if (options.Kind == EPrimitiveKind.Cylinder)
            normalsAll = cloud.HasNormals ? cloud.ToNormalArray() : NormalEstimator.For(cloud, new NormalEstimationOptions(), token, out _, out _);
        var ids = new List<int>(cloud.Count);
        for (int i = 0; i < cloud.Count; i++)
        {
            float x = all[i * 3], y = all[i * 3 + 1], z = all[i * 3 + 2];
            if (x - x != 0 || y - y != 0 || z - z != 0) continue;
            if (normalsAll != null) { float a = normalsAll[i * 3], b = normalsAll[i * 3 + 1], c = normalsAll[i * 3 + 2]; if (a - a != 0 || b - b != 0 || c - c != 0) continue; }
            ids.Add(i);
        }
        int validCount = 0; for (int i = 0; i < cloud.Count; i++) if (cloud.IsValid(i)) validCount++;
        int n = ids.Count, minimal = options.Kind == EPrimitiveKind.Sphere ? 4 : 2;
        if (n < Math.Max(minimal, options.MinInliers)) throw AlgorithmStatusException.InsufficientEvidence("too-few-points", $"可用点 {n} 个，少于需要的 {Math.Max(minimal, options.MinInliers)} 个。");
        var sample = Stride(n, ScoreSample);
        double ox = Median(all, ids, sample, 0), oy = Median(all, ids, sample, 1), oz = Median(all, ids, sample, 2);
        var p = new double[n * 3]; var nm = normalsAll == null ? null : new double[n * 3];
        for (int k = 0; k < n; k++)
        {
            int i = ids[k];
            p[k * 3] = all[i * 3] - ox; p[k * 3 + 1] = all[i * 3 + 1] - oy; p[k * 3 + 2] = all[i * 3 + 2] - oz;
            if (nm != null) { nm[k * 3] = normalsAll![i * 3]; nm[k * 3 + 1] = normalsAll[i * 3 + 1]; nm[k * 3 + 2] = normalsAll[i * 3 + 2]; }
        }
        var model = new Model(options, p, nm);
        var random = new Random(12345);
        Shape? best = null; int bestScore = -1, target = options.MaxIterations, iteration = 0;
        var pick = new int[minimal];
        for (; iteration < target; iteration++)
        {
            token.ThrowIfCancellationRequested();
            for (int j = 0; j < minimal; j++)
            {
                int r;
                do r = random.Next(n); while (Array.IndexOf(pick, r, 0, j) >= 0);
                pick[j] = r;
            }
            var shape = model.Hypothesis(pick);
            if (shape == null) continue;
            int score = model.Count(shape, sample, bestScore);
            if (score > bestScore)
            {
                bestScore = score; best = shape;
                double w = (double)score / sample.Length;
                target = Math.Min(options.MaxIterations, Math.Max(iteration + 1, Required(w, minimal)));
            }
        }
        if (best == null) throw AlgorithmStatusException.InsufficientEvidence("degenerate", "点共面、共线或重合，形状不唯一。");
        var inliers = model.Inliers(best);
        for (int round = 0; round < 2 && inliers.Count >= minimal; round++)
        {
            var refined = model.Refine(best, Thin(inliers, RefineSample));
            if (refined == null) break;
            var next = model.Inliers(refined);
            if (next.Count < inliers.Count && round > 0) break;
            best = refined; inliers = next;
        }
        if (inliers.Count < options.MinInliers) throw AlgorithmStatusException.InsufficientEvidence("too-few-inliers", $"内点 {inliers.Count} 个，少于 {options.MinInliers}。");
        double ss = 0; double tMin = double.MaxValue, tMax = double.MinValue;
        foreach (int k in inliers)
        {
            double d = model.Distance(best, k); ss += d * d;
            if (options.Kind != EPrimitiveKind.Sphere)
            {
                double t = (p[k * 3] - best.Cx) * best.Ax + (p[k * 3 + 1] - best.Cy) * best.Ay + (p[k * 3 + 2] - best.Cz) * best.Az;
                if (t < tMin) tMin = t; if (t > tMax) tMax = t;
            }
        }
        var result = new int[inliers.Count]; for (int j = 0; j < result.Length; j++) result[j] = ids[inliers[j]];
        double rms = Math.Sqrt(ss / inliers.Count);
        if (options.Kind == EPrimitiveKind.Sphere)
            return new PrimitiveFitResult(EPrimitiveKind.Sphere, new Point3D(best.Cx + ox, best.Cy + oy, best.Cz + oz), new Point3D(0, 0, 1), best.R, 0, result, validCount, rms);
        double mid = (tMin + tMax) / 2;
        var (ax, ay, az) = Canonical(best.Ax, best.Ay, best.Az);
        var center = new Point3D(best.Cx + best.Ax * mid + ox, best.Cy + best.Ay * mid + oy, best.Cz + best.Az * mid + oz);
        return new PrimitiveFitResult(options.Kind, center, new Point3D(ax, ay, az), options.Kind == EPrimitiveKind.Line ? 0 : best.R, tMax - tMin, result, validCount, rms);
    }

    /// <summary>抽样点某一轴坐标的中位数。</summary>
    private static double Median(float[] all, List<int> ids, int[] sample, int axis)
    {
        var v = new float[sample.Length];
        for (int k = 0; k < v.Length; k++) v[k] = all[ids[sample[k]] * 3 + axis];
        Array.Sort(v);
        return v[v.Length / 2];
    }

    private static (double, double, double) Canonical(double x, double y, double z)
    {
        bool flip = z < 0 || (z == 0 && (y < 0 || (y == 0 && x < 0)));
        return flip ? (-x, -y, -z) : (x, y, z);
    }

    private static int Required(double w, int s)
    {
        double good = Math.Pow(w, s);
        if (good >= 1) return 1;
        if (good <= 1e-12) return int.MaxValue;
        return (int)Math.Min(int.MaxValue, Math.Ceiling(Math.Log(0.01) / Math.Log(1 - good)));
    }

    private static int[] Stride(int n, int max)
    {
        if (n <= max) { var all = new int[n]; for (int i = 0; i < n; i++) all[i] = i; return all; }
        var s = new int[max]; for (int i = 0; i < max; i++) s[i] = (int)((long)i * n / max); return s;
    }

    private static List<int> Thin(List<int> list, int max)
    {
        if (list.Count <= max) return list;
        var s = new List<int>(max); for (int i = 0; i < max; i++) s.Add(list[(int)((long)i * list.Count / max)]); return s;
    }

    /// <summary>形状参数：球心/轴上一点 C、轴方向 A（单位）、半径 R。</summary>
    private sealed class Shape
    {
        public double Cx, Cy, Cz, Ax, Ay, Az, R;
    }

    private sealed class Model
    {
        private readonly PrimitiveFitOptions _o; private readonly double[] _p; private readonly double[]? _n; private readonly double _cos;
        public Model(PrimitiveFitOptions o, double[] p, double[]? n) { _o = o; _p = p; _n = n; _cos = o.MaxNormalAngle > 0 ? Math.Cos(o.MaxNormalAngle * Math.PI / 180) : -1; }

        private bool RadiusOk(double r) => r > 0 && r - r == 0 && (_o.MinRadius <= 0 || r >= _o.MinRadius) && (_o.MaxRadius <= 0 || r <= _o.MaxRadius);

        public Shape? Hypothesis(int[] k)
        {
            var p = _p;
            switch (_o.Kind)
            {
                case EPrimitiveKind.Sphere:
                {
                    var m = new double[4, 5];
                    for (int r = 0; r < 4; r++)
                    {
                        double x = p[k[r] * 3], y = p[k[r] * 3 + 1], z = p[k[r] * 3 + 2];
                        m[r, 0] = x; m[r, 1] = y; m[r, 2] = z; m[r, 3] = 1; m[r, 4] = -(x * x + y * y + z * z);
                    }
                    var s = Solve(m, 4);
                    if (s == null) return null;
                    double cx = -s[0] / 2, cy = -s[1] / 2, cz = -s[2] / 2, r2 = cx * cx + cy * cy + cz * cz - s[3];
                    if (!(r2 > 0)) return null;
                    double rr = Math.Sqrt(r2);
                    return RadiusOk(rr) ? new Shape { Cx = cx, Cy = cy, Cz = cz, R = rr, Az = 1 } : null;
                }
                case EPrimitiveKind.Line:
                {
                    int a = k[0] * 3, b = k[1] * 3;
                    double dx = p[b] - p[a], dy = p[b + 1] - p[a + 1], dz = p[b + 2] - p[a + 2], l = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                    if (!(l > 1e-12)) return null;
                    return new Shape { Cx = p[a], Cy = p[a + 1], Cz = p[a + 2], Ax = dx / l, Ay = dy / l, Az = dz / l };
                }
                default:
                {
                    var nm = _n!; int a = k[0] * 3, b = k[1] * 3;
                    double n1x = nm[a], n1y = nm[a + 1], n1z = nm[a + 2], n2x = nm[b], n2y = nm[b + 1], n2z = nm[b + 2];
                    double ax = n1y * n2z - n1z * n2y, ay = n1z * n2x - n1x * n2z, az = n1x * n2y - n1y * n2x, l = Math.Sqrt(ax * ax + ay * ay + az * az);
                    if (!(l > 1e-3)) return null;
                    ax /= l; ay /= l; az /= l;
                    var (e1, e2) = Basis(ax, ay, az);
                    // 两点沿各自法向的直线投影到垂直于轴的平面，交点即轴心。
                    double p1u = Dot(p, a, e1), p1v = Dot(p, a, e2), p2u = Dot(p, b, e1), p2v = Dot(p, b, e2);
                    double d1u = n1x * e1.X + n1y * e1.Y + n1z * e1.Z, d1v = n1x * e2.X + n1y * e2.Y + n1z * e2.Z;
                    double d2u = n2x * e1.X + n2y * e1.Y + n2z * e1.Z, d2v = n2x * e2.X + n2y * e2.Y + n2z * e2.Z;
                    double det = d1u * -d2v - d1v * -d2u;
                    if (Math.Abs(det) < 1e-9) return null;
                    double ru = p2u - p1u, rv = p2v - p1v, s = (ru * -d2v - rv * -d2u) / det;
                    double cu = p1u + s * d1u, cv = p1v + s * d1v;
                    double r1 = Math.Sqrt((p1u - cu) * (p1u - cu) + (p1v - cv) * (p1v - cv)), r2 = Math.Sqrt((p2u - cu) * (p2u - cu) + (p2v - cv) * (p2v - cv));
                    double rr = (r1 + r2) / 2;
                    if (!RadiusOk(rr)) return null;
                    return new Shape { Cx = cu * e1.X + cv * e2.X, Cy = cu * e1.Y + cv * e2.Y, Cz = cu * e1.Z + cv * e2.Z, Ax = ax, Ay = ay, Az = az, R = rr };
                }
            }
        }

        private static double Dot(double[] p, int a, Point3D e) => p[a] * e.X + p[a + 1] * e.Y + p[a + 2] * e.Z;

        internal static (Point3D, Point3D) Basis(double ax, double ay, double az)
        {
            double hx = Math.Abs(ax) < .9 ? 1 : 0, hy = Math.Abs(ax) < .9 ? 0 : 1, d = hx * ax + hy * ay;
            double ux = hx - d * ax, uy = hy - d * ay, uz = -d * az, l = Math.Sqrt(ux * ux + uy * uy + uz * uz);
            ux /= l; uy /= l; uz /= l;
            return (new Point3D(ux, uy, uz), new Point3D(ay * uz - az * uy, az * ux - ax * uz, ax * uy - ay * ux));
        }

        /// <summary>点到形状的几何距离（无符号）；圆柱另检查法向。法向不符返回 +∞。</summary>
        public double Distance(Shape s, int k)
        {
            var p = _p; double x = p[k * 3] - s.Cx, y = p[k * 3 + 1] - s.Cy, z = p[k * 3 + 2] - s.Cz;
            switch (_o.Kind)
            {
                case EPrimitiveKind.Sphere: return Math.Abs(Math.Sqrt(x * x + y * y + z * z) - s.R);
                case EPrimitiveKind.Line:
                {
                    double cx = y * s.Az - z * s.Ay, cy = z * s.Ax - x * s.Az, cz = x * s.Ay - y * s.Ax;
                    return Math.Sqrt(cx * cx + cy * cy + cz * cz);
                }
                default:
                {
                    double t = x * s.Ax + y * s.Ay + z * s.Az, rx = x - t * s.Ax, ry = y - t * s.Ay, rz = z - t * s.Az, rl = Math.Sqrt(rx * rx + ry * ry + rz * rz);
                    if (_cos > 0 && rl > 0)
                    {
                        var n = _n!; double c = Math.Abs(rx * n[k * 3] + ry * n[k * 3 + 1] + rz * n[k * 3 + 2]) / rl;
                        if (c < _cos) return double.PositiveInfinity;
                    }
                    return Math.Abs(rl - s.R);
                }
            }
        }

        /// <summary>抽样内点数；确定赢不了 <paramref name="beat"/> 时提前返回（返回值只用于和它比较，提前返回不影响结果）。</summary>
        public int Count(Shape s, int[] sample, int beat)
        {
            int c = 0, left = sample.Length; double thr = _o.DistanceThreshold;
            foreach (int k in sample)
            {
                if (Distance(s, k) <= thr) c++;
                if (c + --left <= beat) return c;
            }
            return c;
        }

        public List<int> Inliers(Shape s)
        {
            int n = _p.Length / 3, chunks = Math.Max(1, Math.Min(64, n / 65536));
            var parts = new List<int>[chunks]; double thr = _o.DistanceThreshold;
            Parallel.For(0, chunks, VisionParallel.Options(), c =>
            {
                var part = new List<int>();
                for (int k = (int)((long)n * c / chunks), e = (int)((long)n * (c + 1) / chunks); k < e; k++) if (Distance(s, k) <= thr) part.Add(k);
                parts[c] = part;
            });
            var all = new List<int>(); foreach (var part in parts) all.AddRange(part); return all;
        }

        public Shape? Refine(Shape s, List<int> use)
        {
            var p = _p;
            if (_o.Kind == EPrimitiveKind.Line)
            {
                double cx = 0, cy = 0, cz = 0; foreach (int k in use) { cx += p[k * 3]; cy += p[k * 3 + 1]; cz += p[k * 3 + 2]; }
                cx /= use.Count; cy /= use.Count; cz /= use.Count;
                double xx = 0, xy = 0, xz = 0, yy = 0, yz = 0, zz = 0;
                foreach (int k in use) { double dx = p[k * 3] - cx, dy = p[k * 3 + 1] - cy, dz = p[k * 3 + 2] - cz; xx += dx * dx; xy += dx * dy; xz += dx * dz; yy += dy * dy; yz += dy * dz; zz += dz * dz; }
                var v = SymmetricEigen.Vectors(xx, xy, xz, yy, yz, zz)[0];
                return new Shape { Cx = cx, Cy = cy, Cz = cz, Ax = v.X, Ay = v.Y, Az = v.Z };
            }
            if (_o.Kind == EPrimitiveKind.Sphere)
            {
                double cx = s.Cx, cy = s.Cy, cz = s.Cz, r = s.R;
                for (int it = 0; it < 30; it++)
                {
                    var jtj = new double[4, 5];
                    foreach (int k in use)
                    {
                        double dx = p[k * 3] - cx, dy = p[k * 3 + 1] - cy, dz = p[k * 3 + 2] - cz, l = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                        if (!(l > 1e-15)) continue;
                        var j = new[] { -dx / l, -dy / l, -dz / l, -1.0 }; double res = l - r;
                        for (int a = 0; a < 4; a++) { for (int b = 0; b < 4; b++) jtj[a, b] += j[a] * j[b]; jtj[a, 4] -= j[a] * res; }
                    }
                    var step = Solve(jtj, 4);
                    if (step == null) return null;
                    cx += step[0]; cy += step[1]; cz += step[2]; r += step[3];
                    if (Math.Abs(step[0]) + Math.Abs(step[1]) + Math.Abs(step[2]) + Math.Abs(step[3]) < 1e-12 * (1 + Math.Abs(r))) break;
                }
                return RadiusOk(r) ? new Shape { Cx = cx, Cy = cy, Cz = cz, R = r, Az = 1 } : null;
            }
            return RefineCylinder(s, use);
        }

        /// <summary>圆柱 LM：轴方向 = 单位化(A₀ + α·e₁ + β·e₂)，轴心 = C₀ + γ·e₁ + δ·e₂，半径 R；残差 = 到轴距离 − R。</summary>
        private Shape? RefineCylinder(Shape s, List<int> use)
        {
            var p = _p; double lambda = 1e-3;
            var cur = s; double curCost = CylinderCost(cur, use);
            for (int it = 0; it < 40; it++)
            {
                var (e1, e2) = Basis(cur.Ax, cur.Ay, cur.Az);
                var jtj = new double[5, 6];
                foreach (int k in use)
                {
                    double x = p[k * 3] - cur.Cx, y = p[k * 3 + 1] - cur.Cy, z = p[k * 3 + 2] - cur.Cz;
                    double t = x * cur.Ax + y * cur.Ay + z * cur.Az, rx = x - t * cur.Ax, ry = y - t * cur.Ay, rz = z - t * cur.Az, rl = Math.Sqrt(rx * rx + ry * ry + rz * rz);
                    if (!(rl > 1e-15)) continue;
                    double ux = rx / rl, uy = ry / rl, uz = rz / rl;
                    // 轴心沿 e 平移：径向距离变化 −u·e；轴向绕 e 倾斜 α：r 变化 −t·(u·e)。
                    double ue1 = ux * e1.X + uy * e1.Y + uz * e1.Z, ue2 = ux * e2.X + uy * e2.Y + uz * e2.Z;
                    var j = new[] { -t * ue1, -t * ue2, -ue1, -ue2, -1.0 }; double res = rl - cur.R;
                    for (int a = 0; a < 5; a++) { for (int b = 0; b < 5; b++) jtj[a, b] += j[a] * j[b]; jtj[a, 5] -= j[a] * res; }
                }
                bool improved = false;
                for (int attempt = 0; attempt < 10 && !improved; attempt++)
                {
                    var m = (double[,])jtj.Clone();
                    for (int a = 0; a < 5; a++) m[a, a] *= 1 + lambda;
                    var step = Solve(m, 5);
                    if (step == null) { lambda *= 10; continue; }
                    double ax = cur.Ax + step[0] * e1.X + step[1] * e2.X, ay = cur.Ay + step[0] * e1.Y + step[1] * e2.Y, az = cur.Az + step[0] * e1.Z + step[1] * e2.Z, l = Math.Sqrt(ax * ax + ay * ay + az * az);
                    var next = new Shape { Ax = ax / l, Ay = ay / l, Az = az / l, Cx = cur.Cx + step[2] * e1.X + step[3] * e2.X, Cy = cur.Cy + step[2] * e1.Y + step[3] * e2.Y, Cz = cur.Cz + step[2] * e1.Z + step[3] * e2.Z, R = cur.R + step[4] };
                    double cost = CylinderCost(next, use);
                    if (cost <= curCost) { improved = true; double gain = curCost - cost; cur = next; curCost = cost; lambda = Math.Max(1e-9, lambda / 10); if (gain <= 1e-15 * (1 + cost)) it = 1000; }
                    else lambda *= 10;
                }
                if (!improved) break;
            }
            return RadiusOk(cur.R) ? cur : null;
        }

        private double CylinderCost(Shape s, List<int> use)
        {
            var p = _p; double c = 0;
            foreach (int k in use)
            {
                double x = p[k * 3] - s.Cx, y = p[k * 3 + 1] - s.Cy, z = p[k * 3 + 2] - s.Cz;
                double t = x * s.Ax + y * s.Ay + z * s.Az, rx = x - t * s.Ax, ry = y - t * s.Ay, rz = z - t * s.Az;
                double d = Math.Sqrt(rx * rx + ry * ry + rz * rz) - s.R; c += d * d;
            }
            return c;
        }

        /// <summary>增广矩阵高斯消元（列主元）；奇异返回 null。</summary>
        internal static double[]? Solve(double[,] m, int n)
        {
            double scale = 0; for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) scale = Math.Max(scale, Math.Abs(m[i, j]));
            if (!(scale > 0)) return null;
            for (int c = 0; c < n; c++)
            {
                int pivot = c; for (int r = c + 1; r < n; r++) if (Math.Abs(m[r, c]) > Math.Abs(m[pivot, c])) pivot = r;
                if (Math.Abs(m[pivot, c]) < 1e-13 * scale) return null;
                if (pivot != c) for (int j = c; j <= n; j++) (m[c, j], m[pivot, j]) = (m[pivot, j], m[c, j]);
                for (int r = c + 1; r < n; r++) { double f = m[r, c] / m[c, c]; for (int j = c; j <= n; j++) m[r, j] -= f * m[c, j]; }
            }
            var x = new double[n];
            for (int r = n - 1; r >= 0; r--) { double s = m[r, n]; for (int j = r + 1; j < n; j++) s -= m[r, j] * x[j]; x[r] = s / m[r, r]; }
            return x;
        }
    }
}
