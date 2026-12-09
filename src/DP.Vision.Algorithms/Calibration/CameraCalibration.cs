using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>平面标定板类型。</summary>
public enum ECalibrationTarget
{
    /// <summary>棋盘格；行列数指内角点（相邻四格交点）数。</summary>
    [Description("棋盘格")]
    Chessboard = 0,
    /// <summary>对称圆点阵：浅色底上的深色实心圆；行列数指圆点数。</summary>
    [Description("圆点阵")]
    CircleGrid = 1
}

/// <summary>标定板规格：点按行优先编号，第 i 个点的板面坐标为 ((i mod Columns)·Pitch, (i div Columns)·Pitch, 0)。</summary>
public sealed class CalibrationTargetSpec
{
    /// <summary>创建规格。</summary>
    /// <param name="kind">类型。</param><param name="columns">每行点数，3..64。</param><param name="rows">行数，3..64。</param>
    /// <param name="pitch">相邻点间距（世界单位，如毫米）。</param>
    public CalibrationTargetSpec(ECalibrationTarget kind, int columns, int rows, double pitch)
    {
        if (!Enum.IsDefined(typeof(ECalibrationTarget), kind)) throw new ArgumentOutOfRangeException(nameof(kind));
        if (columns < 3 || columns > 64) throw new ArgumentOutOfRangeException(nameof(columns), "列数必须为3..64。");
        if (rows < 3 || rows > 64) throw new ArgumentOutOfRangeException(nameof(rows), "行数必须为3..64。");
        if (!(pitch > 0) || double.IsInfinity(pitch)) throw new ArgumentOutOfRangeException(nameof(pitch), "间距必须为正。");
        Kind = kind; Columns = columns; Rows = rows; Pitch = pitch;
    }

    /// <summary>类型。</summary>
    public ECalibrationTarget Kind { get; }
    /// <summary>每行点数。</summary>
    public int Columns { get; }
    /// <summary>行数。</summary>
    public int Rows { get; }
    /// <summary>点间距。</summary>
    public double Pitch { get; }
    /// <summary>点数。</summary>
    public int Count => Columns * Rows;

    /// <summary>第 <paramref name="index"/> 个点的板面坐标（Z = 0）。</summary>
    public PointD ObjectPoint(int index)
    {
        if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
        return new PointD(index % Columns * Pitch, index / Columns * Pitch);
    }
}

/// <summary>一张图中检测到的标定板：图像点（像素边界坐标）与 <see cref="CalibrationTargetSpec"/> 的点一一对应，已按 <see cref="CalibrationGrid.Canonicalize"/> 定向。</summary>
public sealed class CalibrationTargetObservation
{
    /// <summary>创建观测。</summary>
    public CalibrationTargetObservation(CalibrationTargetSpec spec, IReadOnlyList<PointD> imagePoints)
    {
        Spec = spec ?? throw new ArgumentNullException(nameof(spec));
        if (imagePoints == null) throw new ArgumentNullException(nameof(imagePoints));
        if (imagePoints.Count != spec.Count) throw new ArgumentException("图像点数与标定板点数不一致。", nameof(imagePoints));
        ImagePoints = new ReadOnlyCollection<PointD>(imagePoints.ToArray());
    }

    /// <summary>标定板规格。</summary>
    public CalibrationTargetSpec Spec { get; }
    /// <summary>图像点，行优先。</summary>
    public IReadOnlyList<PointD> ImagePoints { get; }
}

/// <summary>
/// 标定板点阵的通用规则，所有引擎共用：只输出无序候选点的引擎用 <see cref="Order"/> 排成点阵，
/// 自带排序的引擎也要再经 <see cref="Canonicalize"/>，保证同一张图在任何引擎下得到同一编号（从而同一外参）。
/// </summary>
public static class CalibrationGrid
{
    /// <summary>
    /// 统一点阵方向：在保持行列形状的翻转（行列数相等时还包括转置）中，选取 0 号点为四个角点中 x+y 最小者（最靠左上）；
    /// 行列数相等时再要求列方向×行方向的叉积为正（图像坐标中列向右、行向下的右手方向）。
    /// 标定板接近 45° 摆放时两个角点的 x+y 很接近，编号可能随噪声跳变，这是对称标定板固有的歧义。
    /// </summary>
    /// <param name="ordered">任一方向的行优先点阵。</param><param name="columns">列数。</param><param name="rows">行数。</param>
    /// <returns>新数组。</returns>
    public static PointD[] Canonicalize(IReadOnlyList<PointD> ordered, int columns, int rows)
    {
        if (ordered == null) throw new ArgumentNullException(nameof(ordered));
        if (columns < 1 || rows < 1 || ordered.Count != columns * rows) throw new ArgumentException("点数与行列数不一致。");
        PointD[]? best = null; double bestKey = double.PositiveInfinity; double bestCross = double.NegativeInfinity;
        for (int variant = 0; variant < (columns == rows ? 8 : 4); variant++)
        {
            bool flipC = (variant & 1) != 0, flipR = (variant & 2) != 0, transpose = (variant & 4) != 0;
            var p = new PointD[ordered.Count];
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < columns; c++)
                {
                    int sc = flipC ? columns - 1 - c : c, sr = flipR ? rows - 1 - r : r;
                    if (transpose) (sc, sr) = (sr, sc);
                    p[r * columns + c] = ordered[sr * columns + sc];
                }
            double key = p[0].X + p[0].Y;
            double cross = (p[1].X - p[0].X) * (p[columns].Y - p[0].Y) - (p[1].Y - p[0].Y) * (p[columns].X - p[0].X);
            if (key < bestKey - 1e-9 || (Math.Abs(key - bestKey) <= 1e-9 && cross > bestCross)) { best = p; bestKey = key; bestCross = cross; }
        }
        return best!;
    }

    /// <summary>
    /// 把无序候选点排成 <paramref name="columns"/>×<paramref name="rows"/> 点阵（行列可互换）并定向；找不到完整点阵时返回 null。
    /// 做法：相距小于 1.5 像素的候选先合并；以最近邻距离中位数为间距，从靠近候选中心的种子取两条基向量，
    /// 按“前一点外推”预测相邻格点并在 0.3 倍步长内取最近候选，逐格生长（可承受透视与镜头畸变）；生长结果须恰好填满点阵。
    /// </summary>
    public static PointD[]? Order(IReadOnlyList<PointD> candidates, int columns, int rows, CancellationToken token = default)
    {
        if (candidates == null) throw new ArgumentNullException(nameof(candidates));
        if (columns < 2 || rows < 2) throw new ArgumentOutOfRangeException(nameof(columns));
        var points = Merge(candidates);
        int need = columns * rows;
        if (points.Length < need) return null;
        var index = new PointIndex(points);
        double spacing = index.MedianNearest();
        if (!(spacing > 0)) return null;
        double cx = points.Average(p => p.X), cy = points.Average(p => p.Y);
        var seeds = Enumerable.Range(0, points.Length).OrderBy(i => Sq(points[i].X - cx, points[i].Y - cy)).Take(12).ToArray();
        foreach (int seed in seeds)
        {
            token.ThrowIfCancellationRequested();
            var grid = Grow(points, index, seed, spacing, Math.Max(columns, rows), token);
            if (grid == null || grid.Count != need) continue;
            int imin = grid.Keys.Min(k => k.I), imax = grid.Keys.Max(k => k.I), jmin = grid.Keys.Min(k => k.J), jmax = grid.Keys.Max(k => k.J);
            int wi = imax - imin + 1, wj = jmax - jmin + 1;
            bool direct = wi == columns && wj == rows, swapped = wi == rows && wj == columns;
            if (!direct && !swapped) continue;
            var ordered = new PointD[need];
            foreach (var pair in grid)
            {
                int i = pair.Key.I - imin, j = pair.Key.J - jmin;
                ordered[direct ? j * columns + i : i * columns + j] = points[pair.Value];
            }
            return Canonicalize(ordered, columns, rows);
        }
        return null;
    }

    private static Dictionary<(int I, int J), int>? Grow(PointD[] points, PointIndex index, int seed, double spacing, int limit, CancellationToken token)
    {
        var near = index.Within(points[seed], 1.6 * spacing).Where(i => i != seed).OrderBy(i => Dist(points[i], points[seed])).ToArray();
        if (near.Length < 2) return null;
        var a = Sub(points[near[0]], points[seed]);
        (double X, double Y)? b = null;
        foreach (int i in near.Skip(1))
        {
            var v = Sub(points[i], points[seed]);
            double sin = Math.Abs(a.X * v.Y - a.Y * v.X) / (Len(a) * Len(v));
            if (sin > .7) { b = v; break; }
        }
        if (b == null) return null;
        var grid = new Dictionary<(int, int), int> { [(0, 0)] = seed };
        var used = new HashSet<int> { seed };
        var queue = new Queue<(int I, int J)>();
        queue.Enqueue((0, 0));
        var steps = new[] { (1, 0), (-1, 0), (0, 1), (0, -1) };
        while (queue.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            var (i, j) = queue.Dequeue();
            var p = points[grid[(i, j)]];
            foreach (var (di, dj) in steps)
            {
                var key = (i + di, j + dj);
                if (grid.ContainsKey(key)) continue;
                (double X, double Y) pred;
                if (grid.TryGetValue((i - di, j - dj), out int back)) pred = (2 * p.X - points[back].X, 2 * p.Y - points[back].Y);
                else if (Side(grid, i, j, di, dj, out int q0, out int q1)) pred = (p.X + points[q1].X - points[q0].X, p.Y + points[q1].Y - points[q0].Y);
                else pred = (p.X + di * a.X + dj * b.Value.X, p.Y + di * a.Y + dj * b.Value.Y);
                double step = Math.Sqrt(Sq(pred.X - p.X, pred.Y - p.Y));
                int found = -1; double bestD = .3 * step;
                foreach (int c in index.Within(new PointD(pred.X, pred.Y), .3 * step))
                {
                    if (used.Contains(c)) continue;
                    double d = Math.Sqrt(Sq(points[c].X - pred.X, points[c].Y - pred.Y));
                    if (d <= bestD) { bestD = d; found = c; }
                }
                if (found < 0) continue;
                grid[key] = found; used.Add(found); queue.Enqueue(key);
                if (grid.Count > (limit + 1) * (limit + 1)) return null;
            }
        }
        return grid;
    }

    // 垂直方向已有邻点 q0 且 q0 沿同一方向的下一点 q1 已知时，用 q1−q0 作为局部步长。
    private static bool Side(Dictionary<(int, int), int> grid, int i, int j, int di, int dj, out int q0, out int q1)
    {
        foreach (int s in new[] { 1, -1 })
        {
            int pi = i + s * dj, pj = j + s * di;
            if (grid.TryGetValue((pi, pj), out q0) && grid.TryGetValue((pi + di, pj + dj), out q1)) return true;
        }
        q0 = q1 = -1;
        return false;
    }

    private static PointD[] Merge(IReadOnlyList<PointD> candidates)
    {
        var points = candidates.ToArray();
        if (points.Length < 2) return points;
        var index = new PointIndex(points, 1.5);
        var taken = new bool[points.Length];
        var result = new List<PointD>(points.Length);
        for (int i = 0; i < points.Length; i++)
        {
            if (taken[i]) continue;
            double sx = 0, sy = 0; int n = 0;
            foreach (int k in index.Within(points[i], 1.5))
            {
                if (taken[k]) continue;
                taken[k] = true; sx += points[k].X; sy += points[k].Y; n++;
            }
            result.Add(new PointD(sx / n, sy / n));
        }
        return result.ToArray();
    }

    private static double Sq(double x, double y) => x * x + y * y;
    private static double Dist(PointD a, PointD b) => Math.Sqrt(Sq(a.X - b.X, a.Y - b.Y));
    private static (double X, double Y) Sub(PointD a, PointD b) => (a.X - b.X, a.Y - b.Y);
    private static double Len((double X, double Y) v) => Math.Sqrt(Sq(v.X, v.Y));

    /// <summary>均匀网格桶，查询半径内的点。</summary>
    private sealed class PointIndex
    {
        private readonly PointD[] _points;
        private readonly Dictionary<long, List<int>> _cells = new Dictionary<long, List<int>>();
        private double _cell;
        private readonly double _extent;

        public PointIndex(PointD[] points, double cell = 0)
        {
            _points = points;
            _extent = points.Length == 0 ? 1 : Math.Max(1, (points.Max(p => p.X) - points.Min(p => p.X)) + (points.Max(p => p.Y) - points.Min(p => p.Y)));
            if (cell <= 0)
            {
                double w = points.Max(p => p.X) - points.Min(p => p.X), h = points.Max(p => p.Y) - points.Min(p => p.Y);
                cell = Math.Max(1, Math.Sqrt(Math.Max(w * h, 1) / Math.Max(points.Length, 1)));
            }
            Build(cell);
        }

        private void Build(double cell)
        {
            _cell = cell;
            for (int i = 0; i < _points.Length; i++)
            {
                long key = Key((long)Math.Floor(_points[i].X / _cell), (long)Math.Floor(_points[i].Y / _cell));
                if (!_cells.TryGetValue(key, out var list)) _cells[key] = list = new List<int>();
                list.Add(i);
            }
        }

        private static long Key(long x, long y) => (x << 32) ^ (y & 0xffffffffL);

        public IEnumerable<int> Within(PointD p, double radius)
        {
            long x0 = (long)Math.Floor((p.X - radius) / _cell), x1 = (long)Math.Floor((p.X + radius) / _cell);
            long y0 = (long)Math.Floor((p.Y - radius) / _cell), y1 = (long)Math.Floor((p.Y + radius) / _cell);
            double r2 = radius * radius;
            for (long y = y0; y <= y1; y++)
                for (long x = x0; x <= x1; x++)
                    if (_cells.TryGetValue(Key(x, y), out var list))
                        foreach (int i in list)
                            if (Sq(_points[i].X - p.X, _points[i].Y - p.Y) <= r2) yield return i;
        }

        public double MedianNearest()
        {
            var d = new double[_points.Length];
            for (int i = 0; i < _points.Length; i++)
            {
                double best = double.PositiveInfinity;
                for (double r = _cell; double.IsInfinity(best) && r < 2 * _extent + 2 * _cell; r *= 2)
                    foreach (int k in Within(_points[i], r))
                        if (k != i) best = Math.Min(best, Sq(_points[k].X - _points[i].X, _points[k].Y - _points[i].Y));
                d[i] = Math.Sqrt(best);
            }
            Array.Sort(d);
            return d[d.Length / 2];
        }
    }
}

/// <summary>在图像中检测平面标定板。</summary>
[VisionCapability("calibration.target-detect", VisionDomains.Calibration, "标定板检测")]
public interface ICalibrationTargetDetector
{
    /// <summary>检测完整标定板；部分可见或找不到时返回 null（不是错误）。</summary>
    /// <param name="image">借用的 Gray8 图像。</param><param name="spec">标定板规格。</param><param name="token">取消。</param>
    /// <returns>亚像素图像点（像素边界坐标），按 <see cref="CalibrationGrid.Canonicalize"/> 定向。</returns>
    CalibrationTargetObservation? Detect(IImageSource image, CalibrationTargetSpec spec, CancellationToken token = default);
}

/// <summary>标定时估计的畸变项。</summary>
public enum ECameraDistortion
{
    /// <summary>无畸变（理想针孔）。</summary>
    [Description("无畸变")]
    None = 0,
    /// <summary>径向 k1、k2。工业定焦镜头的常用选择。</summary>
    [Description("径向")]
    Radial = 1,
    /// <summary>径向 k1、k2 加切向 p1、p2。</summary>
    [Description("径向+切向")]
    RadialTangential = 2,
    /// <summary>径向 k1、k2、k3 加切向 p1、p2；广角镜头，需要覆盖到图像四角的大量视图。</summary>
    [Description("完整")]
    Full = 3
}

/// <summary>标定板到相机的位姿：相机坐标 = R·板面坐标 + T，R 为 3×3 行优先旋转矩阵。</summary>
public sealed class CameraPose
{
    private readonly double[] _r;

    /// <summary>创建位姿。</summary>
    public CameraPose(IReadOnlyList<double> rotation, double tx, double ty, double tz)
    {
        if (rotation == null || rotation.Count != 9 || rotation.Any(v => double.IsNaN(v) || double.IsInfinity(v))) throw new ArgumentException("旋转矩阵必须为9个有限数。");
        if (double.IsNaN(tx + ty + tz) || double.IsInfinity(tx + ty + tz)) throw new ArgumentException("平移必须为有限数。");
        _r = rotation.ToArray(); Tx = tx; Ty = ty; Tz = tz;
    }

    /// <summary>旋转矩阵副本。</summary>
    public double[] Rotation => (double[])_r.Clone();
    /// <summary>平移 X。</summary>
    public double Tx { get; }
    /// <summary>平移 Y。</summary>
    public double Ty { get; }
    /// <summary>平移 Z。</summary>
    public double Tz { get; }

    /// <summary>转成通用三维位姿（标定板在相机坐标系中），用于手眼标定等三维计算。</summary>
    public Pose3D ToPose3D() => Pose3D.FromMatrix(_r, Tx, Ty, Tz, orthonormalize: true);

    /// <summary>板面点 (x, y, 0) 在相机中的归一化坐标 (X/Z, Y/Z)。</summary>
    public PointD Normalized(double x, double y)
    {
        double X = _r[0] * x + _r[1] * y + Tx, Y = _r[3] * x + _r[4] * y + Ty, Z = _r[6] * x + _r[7] * y + Tz;
        if (!(Z > 0)) throw new InvalidOperationException("标定板点位于相机后方。");
        return new PointD(X / Z, Y / Z);
    }
}

/// <summary>相机标定结果。残差由契约统一计算：用返回的内参与位姿重投影标定点，与观测的像素距离。</summary>
public sealed class CameraCalibration
{
    private CameraCalibration(CameraIntrinsics camera, CameraPose[] poses, double[] viewRms, double rms, double max)
    {
        Camera = camera; Poses = Array.AsReadOnly(poses); ViewErrors = Array.AsReadOnly(viewRms); RmsError = rms; MaxError = max;
    }

    /// <summary>由引擎求得的内参与位姿生成结果。</summary>
    public static CameraCalibration Create(CameraIntrinsics camera, IReadOnlyList<CameraPose> poses, IReadOnlyList<CalibrationTargetObservation> views)
    {
        if (camera == null) throw new ArgumentNullException(nameof(camera));
        if (poses == null || views == null || poses.Count != views.Count) throw new ArgumentException("位姿数与视图数不一致。");
        var viewRms = new double[views.Count];
        double sum = 0, max = 0; int n = 0;
        for (int v = 0; v < views.Count; v++)
        {
            double s = 0;
            for (int i = 0; i < views[v].Spec.Count; i++)
            {
                var o = views[v].Spec.ObjectPoint(i);
                var p = camera.Project(poses[v].Normalized(o.X, o.Y));
                double dx = p.X - views[v].ImagePoints[i].X, dy = p.Y - views[v].ImagePoints[i].Y, d2 = dx * dx + dy * dy;
                s += d2; max = Math.Max(max, Math.Sqrt(d2));
            }
            viewRms[v] = Math.Sqrt(s / views[v].Spec.Count);
            sum += s; n += views[v].Spec.Count;
        }
        return new CameraCalibration(camera, poses.ToArray(), viewRms, Math.Sqrt(sum / n), max);
    }

    /// <summary>内参与畸变。</summary>
    public CameraIntrinsics Camera { get; }
    /// <summary>每个视图的标定板位姿，与输入同序。</summary>
    public IReadOnlyList<CameraPose> Poses { get; }
    /// <summary>每个视图的重投影误差均方根（像素）。</summary>
    public IReadOnlyList<double> ViewErrors { get; }
    /// <summary>全部点的重投影误差均方根（像素）。</summary>
    public double RmsError { get; }
    /// <summary>最大单点重投影误差（像素）。</summary>
    public double MaxError { get; }
}

/// <summary>
/// 相机标定：由多个不同姿态的平面标定板视图求内参、畸变与每个视图的位姿，最小化重投影误差。
/// 视图需要有倾斜（全部正对相机时焦距不可观测），并尽量覆盖整个视野。
/// </summary>
[VisionCapability("calibration.camera", VisionDomains.Calibration, "相机标定")]
public interface ICameraCalibrator
{
    /// <summary>标定。</summary>
    /// <param name="views">至少 3 个视图。</param><param name="width">图像宽。</param><param name="height">图像高。</param>
    /// <param name="distortion">估计的畸变项，未估计的项为 0。</param><param name="token">取消。</param>
    CameraCalibration Calibrate(IReadOnlyList<CalibrationTargetObservation> views, int width, int height,
        ECameraDistortion distortion = ECameraDistortion.Radial, CancellationToken token = default);
}

/// <summary>两个引擎共用的参数检查与换算。</summary>
public static class CameraCalibrationChecks
{
    /// <summary>检查标定输入。</summary>
    public static void Calibrate(IReadOnlyList<CalibrationTargetObservation> views, int width, int height, ECameraDistortion distortion)
    {
        if (views == null) throw new ArgumentNullException(nameof(views));
        if (views.Any(v => v == null)) throw new ArgumentException("视图不能为空。", nameof(views));
        if (views.Count < 3) throw new InvalidOperationException("相机标定至少需要3个视图。");
        if (width < 8 || height < 8) throw new ArgumentOutOfRangeException(nameof(width));
        if (!Enum.IsDefined(typeof(ECameraDistortion), distortion)) throw new ArgumentOutOfRangeException(nameof(distortion));
    }

    /// <summary>检查检测输入。</summary>
    public static void Detect(IImageSource image, CalibrationTargetSpec spec)
    {
        if (image == null) throw new ArgumentNullException(nameof(image));
        if (spec == null) throw new ArgumentNullException(nameof(spec));
        VisionImage.RequireGray8(image, "标定板检测");
    }
}

/// <summary>相机内参的文本存取（产线配置保存）。格式：w h fx fy cx cy k1 k2 p1 p2 k3，空格分隔，不变区域格式。</summary>
public static class CameraIntrinsicsText
{
    /// <summary>格式化。</summary>
    public static string Format(CameraIntrinsics camera)
    {
        if (camera == null) throw new ArgumentNullException(nameof(camera));
        return string.Join(" ", new[] { camera.Width, camera.Height }.Select(v => v.ToString(CultureInfo.InvariantCulture))
            .Concat(new[] { camera.Fx, camera.Fy, camera.Cx, camera.Cy, camera.K1, camera.K2, camera.P1, camera.P2, camera.K3 }.Select(v => v.ToString("R", CultureInfo.InvariantCulture))));
    }

    /// <summary>解析。</summary>
    public static CameraIntrinsics Parse(string text)
    {
        if (text == null) throw new ArgumentNullException(nameof(text));
        var parts = text.Split(new[] { ' ', '\t', ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 11) throw new FormatException("相机参数需要11个数：w h fx fy cx cy k1 k2 p1 p2 k3。");
        var v = parts.Select(p => double.Parse(p, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray();
        if (v[0] != Math.Floor(v[0]) || v[1] != Math.Floor(v[1])) throw new FormatException("图像宽高必须为整数。");
        return new CameraIntrinsics((int)v[0], (int)v[1], v[2], v[3], v[4], v[5], v[6], v[7], v[8], v[9], v[10]);
    }
}
