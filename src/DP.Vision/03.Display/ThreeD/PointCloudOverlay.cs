using System;
using System.Collections.Generic;
using System.Linq;

namespace DP.Vision;

/// <summary>
/// 点云视图上的三维线框叠加（基准面网格、裁剪盒、截面线等）。与 UI 无关：控件用 <see cref="PointCloudView.Project"/> 把顶点投到屏幕再画线。
/// 实例不可变。
/// </summary>
public sealed class PointCloudOverlay
{
    /// <summary>每个叠加最多的顶点数，防止异常输入拖垮界面。</summary>
    public const int MaxVertices = 200_000;

    /// <summary>创建叠加。</summary>
    /// <param name="name">名称（显示在图例）。</param><param name="color">颜色 0xRRGGBB。</param>
    /// <param name="polylines">折线集合；每条至少两个点，含 NaN 的点把折线断开。</param>
    public PointCloudOverlay(string name, int color, IEnumerable<IEnumerable<Point3D>> polylines)
    {
        if (polylines == null) throw new ArgumentNullException(nameof(polylines));
        Name = name ?? "";
        Color = color & 0xFFFFFF;
        var lines = new List<Point3D[]>();
        int total = 0;
        foreach (var line in polylines)
        {
            if (line == null) continue;
            var current = new List<Point3D>();
            foreach (var p in line)
            {
                if (IsFinite(p)) { current.Add(p); continue; }
                Flush(lines, current, ref total);
            }
            Flush(lines, current, ref total);
        }
        Polylines = lines;
    }

    /// <summary>名称。</summary>
    public string Name { get; }
    /// <summary>颜色 0xRRGGBB。</summary>
    public int Color { get; }
    /// <summary>折线，每条至少两个有限点。</summary>
    public IReadOnlyList<IReadOnlyList<Point3D>> Polylines { get; }

    /// <summary>长方体的 12 条棱。</summary>
    /// <param name="box">包围盒。</param><param name="color">颜色。</param><param name="name">名称。</param>
    public static PointCloudOverlay Box(Box3D box, int color, string name = "裁剪盒")
    {
        Point3D a = box.Min, b = box.Max;
        Point3D P(double x, double y, double z) => new Point3D(x, y, z);
        return new PointCloudOverlay(name, color, new[]
        {
            new[] { P(a.X, a.Y, a.Z), P(b.X, a.Y, a.Z), P(b.X, b.Y, a.Z), P(a.X, b.Y, a.Z), P(a.X, a.Y, a.Z) },
            new[] { P(a.X, a.Y, b.Z), P(b.X, a.Y, b.Z), P(b.X, b.Y, b.Z), P(a.X, b.Y, b.Z), P(a.X, a.Y, b.Z) },
            new[] { P(a.X, a.Y, a.Z), P(a.X, a.Y, b.Z) }, new[] { P(b.X, a.Y, a.Z), P(b.X, a.Y, b.Z) },
            new[] { P(b.X, b.Y, a.Z), P(b.X, b.Y, b.Z) }, new[] { P(a.X, b.Y, a.Z), P(a.X, b.Y, b.Z) },
        });
    }

    /// <summary>平面在 XY 矩形范围上的网格（竖直平面没有网格，返回空叠加）。</summary>
    /// <param name="plane">平面。</param><param name="minX">X 下限。</param><param name="minY">Y 下限。</param><param name="maxX">X 上限。</param><param name="maxY">Y 上限。</param>
    /// <param name="color">颜色。</param><param name="divisions">每个方向的格数，1..100。</param><param name="name">名称。</param>
    public static PointCloudOverlay PlaneGrid(VisionPlane plane, double minX, double minY, double maxX, double maxY, int color, int divisions = 10, string name = "基准面")
    {
        if (plane == null) throw new ArgumentNullException(nameof(plane));
        divisions = Math.Max(1, Math.Min(100, divisions));
        var lines = new List<Point3D[]>();
        if (plane.NormalZ >= 1e-6 && IsFinite(minX) && IsFinite(minY) && IsFinite(maxX) && IsFinite(maxY))
        {
            for (int i = 0; i <= divisions; i++)
            {
                double x = minX + (maxX - minX) * i / divisions, y = minY + (maxY - minY) * i / divisions;
                lines.Add(new[] { new Point3D(x, minY, plane.ZAt(x, minY)), new Point3D(x, maxY, plane.ZAt(x, maxY)) });
                lines.Add(new[] { new Point3D(minX, y, plane.ZAt(minX, y)), new Point3D(maxX, y, plane.ZAt(maxX, y)) });
            }
        }
        return new PointCloudOverlay(name, color, lines);
    }

    /// <summary>一条折线。</summary>
    /// <param name="points">顶点。</param><param name="color">颜色。</param><param name="name">名称。</param>
    public static PointCloudOverlay Polyline(IEnumerable<Point3D> points, int color, string name = "") =>
        new PointCloudOverlay(name, color, new[] { points ?? throw new ArgumentNullException(nameof(points)) });

    /// <summary>位姿坐标轴：X 红、Y 绿、Z 蓝三个叠加（便于图例区分）。</summary>
    /// <param name="pose">位姿（轴的原点与方向）。</param><param name="length">轴长（世界单位，&gt; 0）。</param><param name="name">名称前缀。</param>
    public static IReadOnlyList<PointCloudOverlay> PoseAxes(Pose3D pose, double length, string name = "")
    {
        if (pose == null) throw new ArgumentNullException(nameof(pose));
        if (!(length > 0) || !IsFinite(length)) throw new ArgumentOutOfRangeException(nameof(length));
        var o = pose.Translation;
        PointCloudOverlay Axis(double x, double y, double z, int color, string axis) =>
            new PointCloudOverlay(name + axis, color, new[] { new[] { o, pose.Apply(x * length, y * length, z * length) } });
        return new[] { Axis(1, 0, 0, 0xFF3030, "X"), Axis(0, 1, 0, 0x30E030, "Y"), Axis(0, 0, 1, 0x3080FF, "Z") };
    }

    /// <summary>有向长方体：以位姿原点为中心、沿位姿三轴的尺寸。</summary>
    /// <param name="pose">中心与方向。</param><param name="sizeX">位姿 X 轴方向尺寸。</param><param name="sizeY">Y 方向尺寸。</param><param name="sizeZ">Z 方向尺寸。</param>
    /// <param name="color">颜色。</param><param name="name">名称。</param>
    public static PointCloudOverlay OrientedBox(Pose3D pose, double sizeX, double sizeY, double sizeZ, int color, string name = "")
    {
        if (pose == null) throw new ArgumentNullException(nameof(pose));
        double hx = sizeX / 2, hy = sizeY / 2, hz = sizeZ / 2;
        Point3D P(int sx, int sy, int sz) => pose.Apply(sx * hx, sy * hy, sz * hz);
        return new PointCloudOverlay(name, color, new[]
        {
            new[] { P(-1, -1, -1), P(1, -1, -1), P(1, 1, -1), P(-1, 1, -1), P(-1, -1, -1) },
            new[] { P(-1, -1, 1), P(1, -1, 1), P(1, 1, 1), P(-1, 1, 1), P(-1, -1, 1) },
            new[] { P(-1, -1, -1), P(-1, -1, 1) }, new[] { P(1, -1, -1), P(1, -1, 1) },
            new[] { P(1, 1, -1), P(1, 1, 1) }, new[] { P(-1, 1, -1), P(-1, 1, 1) },
        });
    }

    /// <summary>球：三个互相垂直的大圆。</summary>
    /// <param name="center">球心。</param><param name="radius">半径。</param><param name="color">颜色。</param><param name="name">名称。</param>
    public static PointCloudOverlay Sphere(Point3D center, double radius, int color, string name = "")
    {
        var pose = Pose3D.FromTranslation(center.X, center.Y, center.Z);
        return new PointCloudOverlay(name, color, new[] { Circle(pose, radius, 0, 1, 2, 0), Circle(pose, radius, 0, 2, 1, 0), Circle(pose, radius, 1, 2, 0, 0) });
    }

    /// <summary>圆柱：位姿 Z 为轴、原点为中心，两端圆 + 四条母线。</summary>
    /// <param name="pose">中心与轴向。</param><param name="radius">半径。</param><param name="length">长度。</param><param name="color">颜色。</param><param name="name">名称。</param>
    public static PointCloudOverlay Cylinder(Pose3D pose, double radius, double length, int color, string name = "")
    {
        if (pose == null) throw new ArgumentNullException(nameof(pose));
        double h = IsFinite(length) ? length / 2 : 0;
        var lines = new List<Point3D[]> { Circle(pose, radius, 0, 1, 2, -h), Circle(pose, radius, 0, 1, 2, h) };
        for (int k = 0; k < 4; k++)
        {
            double a = k * Math.PI / 2, x = radius * Math.Cos(a), y = radius * Math.Sin(a);
            lines.Add(new[] { pose.Apply(x, y, -h), pose.Apply(x, y, h) });
        }
        return new PointCloudOverlay(name, color, lines);
    }

    /// <summary>位姿局部坐标轴 u、v 张成的平面上、沿 w 轴偏移 offset 的圆（48 段）。</summary>
    private static Point3D[] Circle(Pose3D pose, double radius, int u, int v, int w, double offset)
    {
        var points = new Point3D[49];
        var local = new double[3];
        for (int i = 0; i <= 48; i++)
        {
            double a = i * 2 * Math.PI / 48;
            local[u] = radius * Math.Cos(a); local[v] = radius * Math.Sin(a); local[w] = offset;
            points[i] = pose.Apply(local[0], local[1], local[2]);
        }
        return points;
    }

    private static bool IsFinite(Point3D p) => IsFinite(p.X) && IsFinite(p.Y) && IsFinite(p.Z);
    private static bool IsFinite(double v) => v - v == 0;

    private static void Flush(List<Point3D[]> lines, List<Point3D> current, ref int total)
    {
        if (current.Count >= 2)
        {
            if (total + current.Count > MaxVertices) throw new ArgumentException($"叠加顶点超过 {MaxVertices} 个。", "polylines");
            total += current.Count;
            lines.Add(current.ToArray());
        }
        current.Clear();
    }
}
