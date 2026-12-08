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
