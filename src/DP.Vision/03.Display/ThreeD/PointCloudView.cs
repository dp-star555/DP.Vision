using System;

namespace DP.Vision;

/// <summary>
/// 点云显示的环绕相机：围绕 <see cref="Target"/>，以方位角 <see cref="Yaw"/>、俯仰角 <see cref="Pitch"/>、距离 <see cref="Distance"/> 观察。
/// 俯仰 90° 为正上方俯视，此时屏幕右为 +X、屏幕下为 +Y，与高度图/二维图像的行列方向一致；俯仰 0° 为水平侧视，屏幕上为 +Z。
/// </summary>
public sealed class PointCloudView
{
    private double _pitch = Math.PI / 2, _distance = 100, _fov = 30;

    /// <summary>观察中心。</summary>
    public Point3D Target { get; set; }
    /// <summary>方位角，弧度。</summary>
    public double Yaw { get; set; }
    /// <summary>俯仰角，弧度，范围 [-89.9°, 90°]。</summary>
    public double Pitch { get => _pitch; set => _pitch = Math.Max(-89.9 * Math.PI / 180, Math.Min(Math.PI / 2, value)); }
    /// <summary>相机到中心的距离，正值。</summary>
    public double Distance { get => _distance; set { if (!(value > 0) || double.IsInfinity(value)) throw new ArgumentOutOfRangeException(nameof(value)); _distance = value; } }
    /// <summary>垂直视场角（度）；0 表示正交投影（尺寸不随远近变化，便于对照测量）。</summary>
    public double FieldOfView { get => _fov; set { if (value < 0 || value > 120) throw new ArgumentOutOfRangeException(nameof(value)); _fov = value; } }

    /// <summary>让包围盒完整落在视野内，保持当前角度。</summary><param name="bounds">包围盒。</param>
    public void Fit(Box3D bounds)
    {
        Target = bounds.Center;
        double radius = Math.Max(bounds.Diagonal / 2, 1e-6);
        double half = (FieldOfView > 0 ? FieldOfView : 30) * Math.PI / 360;
        Distance = radius / Math.Sin(half) * 1.05;
    }

    /// <summary>按屏幕拖动量旋转（像素，每像素 0.5°）。</summary><param name="dx">水平拖动。</param><param name="dy">垂直拖动。</param>
    public void Orbit(double dx, double dy) { Yaw -= dx * Math.PI / 360; Pitch += dy * Math.PI / 360; }

    /// <summary>按屏幕拖动量平移观察中心。</summary><param name="dx">水平像素。</param><param name="dy">垂直像素。</param><param name="viewportHeight">视口高度像素。</param>
    public void Pan(double dx, double dy, double viewportHeight)
    {
        var (r, u, _) = Basis();
        double perPixel = 2 * Distance * Math.Tan((FieldOfView > 0 ? FieldOfView : 30) * Math.PI / 360) / Math.Max(1, viewportHeight);
        Target = new Point3D(Target.X - (r.X * dx - u.X * dy) * perPixel, Target.Y - (r.Y * dx - u.Y * dy) * perPixel, Target.Z - (r.Z * dx - u.Z * dy) * perPixel);
    }

    /// <summary>缩放；factor&gt;1 拉近。</summary><param name="factor">倍数。</param>
    public void Zoom(double factor) { if (factor > 0 && !double.IsInfinity(factor)) Distance = Math.Max(1e-6, Distance / factor); }

    /// <summary>相机右、上、前三个单位向量。</summary><returns>(右, 上, 前)。</returns>
    public (Point3D Right, Point3D Up, Point3D Forward) Basis()
    {
        double cy = Math.Cos(Yaw), sy = Math.Sin(Yaw), cp = Math.Cos(Pitch), sp = Math.Sin(Pitch);
        var right = new Point3D(cy, sy, 0);
        var forward = new Point3D(cp * sy, -cp * cy, -sp);
        // 上 = 前 × 右
        var up = new Point3D(forward.Y * right.Z - forward.Z * right.Y, forward.Z * right.X - forward.X * right.Z, forward.X * right.Y - forward.Y * right.X);
        return (right, up, forward);
    }

    /// <summary>相机位置。</summary>
    public Point3D Eye { get { var f = Basis().Forward; return new Point3D(Target.X - f.X * Distance, Target.Y - f.Y * Distance, Target.Z - f.Z * Distance); } }

    /// <summary>
    /// 把三维点投到 <paramref name="width"/>×<paramref name="height"/> 视口（与 <see cref="PointCloudRenderer.Render"/> 同一投影，用于画叠加线框）。
    /// 点在相机后方或非有限时返回 null。
    /// </summary>
    /// <param name="point">世界坐标点。</param><param name="width">视口宽。</param><param name="height">视口高。</param><returns>视口坐标（左上为原点）。</returns>
    public PointD? Project(Point3D point, double width, double height)
    {
        if (!(width > 0) || !(height > 0)) return null;
        var (r, u, f) = Basis(); var eye = Eye;
        double dx = point.X - eye.X, dy = point.Y - eye.Y, dz = point.Z - eye.Z;
        double zc = dx * f.X + dy * f.Y + dz * f.Z;
        if (!(zc > Distance * 1e-3)) return null;
        bool ortho = FieldOfView <= 0;
        double focal = height / 2.0 / Math.Tan((ortho ? 30 : FieldOfView) * Math.PI / 360);
        double s = ortho ? focal / Distance : focal / zc;
        double x = width / 2.0 + (dx * r.X + dy * r.Y + dz * r.Z) * s, y = height / 2.0 - (dx * u.X + dy * u.Y + dz * u.Z) * s;
        return x - x == 0 && y - y == 0 && Math.Abs(x) < 1e7 && Math.Abs(y) < 1e7 ? new PointD(x, y) : (PointD?)null;
    }

    /// <summary>复制。</summary><returns>独立副本。</returns>
    public PointCloudView Clone() => (PointCloudView)MemberwiseClone();
}
