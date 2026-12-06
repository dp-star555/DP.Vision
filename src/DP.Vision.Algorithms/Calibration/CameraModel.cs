using System;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>
/// 面阵相机内参与畸变（通用的 Brown–Conrady 针孔模型）。坐标用原图像素边界坐标（像素中心为 +0.5）。
/// <para>归一化坐标 (x, y) = 相机坐标 (X/Z, Y/Z)；畸变：r² = x² + y²，
/// x_d = x(1 + k1 r² + k2 r⁴ + k3 r⁶) + 2 p1 x y + p2 (r² + 2x²)，y_d = y(1 + k1 r² + k2 r⁴ + k3 r⁶) + p1 (r² + 2y²) + 2 p2 x y；
/// 像素 u = fx·x_d + cx，v = fy·y_d + cy。方向是“理想点 → 畸变点”，与 OpenCV 相同；HALCON 的多项式模型方向相反，由其实现换算。</para>
/// </summary>
public sealed class CameraIntrinsics
{
    /// <summary>创建内参。</summary>
    public CameraIntrinsics(int width, int height, double fx, double fy, double cx, double cy,
        double k1 = 0, double k2 = 0, double p1 = 0, double p2 = 0, double k3 = 0)
    {
        if (width < 1 || height < 1) throw new ArgumentOutOfRangeException(nameof(width));
        foreach (var v in new[] { fx, fy, cx, cy, k1, k2, p1, p2, k3 })
            if (double.IsNaN(v) || double.IsInfinity(v)) throw new ArgumentException("内参必须为有限数。");
        if (fx <= 0 || fy <= 0) throw new ArgumentOutOfRangeException(nameof(fx), "焦距必须为正。");
        Width = width; Height = height; Fx = fx; Fy = fy; Cx = cx; Cy = cy; K1 = k1; K2 = k2; P1 = p1; P2 = p2; K3 = k3;
    }

    /// <summary>标定时的图像宽。</summary>
    public int Width { get; }
    /// <summary>标定时的图像高。</summary>
    public int Height { get; }
    /// <summary>x 方向焦距（像素）。</summary>
    public double Fx { get; }
    /// <summary>y 方向焦距（像素）。</summary>
    public double Fy { get; }
    /// <summary>主点 x（像素边界坐标）。</summary>
    public double Cx { get; }
    /// <summary>主点 y（像素边界坐标）。</summary>
    public double Cy { get; }
    /// <summary>径向畸变 k1。</summary>
    public double K1 { get; }
    /// <summary>径向畸变 k2。</summary>
    public double K2 { get; }
    /// <summary>切向畸变 p1。</summary>
    public double P1 { get; }
    /// <summary>切向畸变 p2。</summary>
    public double P2 { get; }
    /// <summary>径向畸变 k3。</summary>
    public double K3 { get; }
    /// <summary>是否无畸变。</summary>
    public bool IsIdeal => K1 == 0 && K2 == 0 && P1 == 0 && P2 == 0 && K3 == 0;

    /// <summary>去掉畸变的同一相机。</summary>
    public CameraIntrinsics WithoutDistortion() => new CameraIntrinsics(Width, Height, Fx, Fy, Cx, Cy);

    /// <summary>归一化理想坐标加畸变。</summary>
    public PointD Distort(PointD normalized)
    {
        double x = normalized.X, y = normalized.Y, r2 = x * x + y * y;
        double radial = 1 + r2 * (K1 + r2 * (K2 + r2 * K3));
        return new PointD(x * radial + 2 * P1 * x * y + P2 * (r2 + 2 * x * x), y * radial + P1 * (r2 + 2 * y * y) + 2 * P2 * x * y);
    }

    /// <summary>归一化理想坐标 → 图像像素（含畸变）。</summary>
    public PointD Project(PointD normalized)
    {
        var d = Distort(normalized);
        return new PointD(Fx * d.X + Cx, Fy * d.Y + Cy);
    }

    /// <summary>图像像素（含畸变）→ 归一化理想坐标；迭代求逆，畸变很大时最多 30 次。</summary>
    public PointD Normalize(PointD pixel)
    {
        double xd = (pixel.X - Cx) / Fx, yd = (pixel.Y - Cy) / Fy, x = xd, y = yd;
        if (IsIdeal) return new PointD(x, y);
        for (int i = 0; i < 30; i++)
        {
            var d = Distort(new PointD(x, y));
            double ex = d.X - xd, ey = d.Y - yd;
            x -= ex; y -= ey;
            if (ex * ex + ey * ey < 1e-24) break;
        }
        return new PointD(x, y);
    }

    /// <summary>
    /// 去畸变映射：输出图（相机 <paramref name="output"/>，无畸变）每个像素中心在原图上的采样位置（像素边界坐标），行优先 x、y 两张表。
    /// 与引擎无关；各引擎可以用它，也可以用自身函数生成同一映射。
    /// </summary>
    public (float[] X, float[] Y) UndistortMap(CameraIntrinsics output, CancellationToken token = default)
    {
        if (output == null) throw new ArgumentNullException(nameof(output));
        int w = output.Width, h = output.Height;
        var xs = new float[w * h]; var ys = new float[w * h];
        for (int r = 0; r < h; r++)
        {
            token.ThrowIfCancellationRequested();
            double y = (r + .5 - output.Cy) / output.Fy;
            for (int c = 0; c < w; c++)
            {
                var p = Project(new PointD((c + .5 - output.Cx) / output.Fx, y));
                xs[r * w + c] = (float)p.X; ys[r * w + c] = (float)p.Y;
            }
        }
        return (xs, ys);
    }

    /// <summary>去畸变后的输出相机：同尺寸、同主点，焦距乘以 <paramref name="scale"/>（&lt;1 时视野更大、四角黑边更少）。</summary>
    public CameraIntrinsics Rectified(double scale = 1)
    {
        if (double.IsNaN(scale) || scale < .1 || scale > 10) throw new ArgumentOutOfRangeException(nameof(scale), "缩放必须为0.1..10。");
        return new CameraIntrinsics(Width, Height, Fx * scale, Fy * scale, Cx, Cy);
    }

    /// <summary>参数的稳定文本（缓存键）。</summary>
    public string Key => FormattableString.Invariant($"{Width}x{Height}|{Fx:R}|{Fy:R}|{Cx:R}|{Cy:R}|{K1:R}|{K2:R}|{P1:R}|{P2:R}|{K3:R}");
}

/// <summary>图像去畸变：把带镜头畸变的图像重采样成理想针孔相机的图像，之后的测量才能用线性标定换算。</summary>
[VisionCapability("image.undistort", VisionDomains.Calibration, "图像去畸变")]
public interface IImageUndistorter
{
    /// <summary>去畸变。</summary>
    /// <param name="image">借用的 Gray8 图像，尺寸与内参一致。</param><param name="camera">相机内参与畸变。</param>
    /// <param name="scale">输出焦距缩放，见 <see cref="CameraIntrinsics.Rectified"/>。</param>
    /// <param name="interpolation">插值。</param><param name="border">取样点在图外时的灰度。</param><param name="token">取消。</param>
    /// <returns>调用方拥有的新 Gray8 图像（同尺寸），相机为 <c>camera.Rectified(scale)</c>。</returns>
    IImageSource Undistort(IImageSource image, CameraIntrinsics camera, double scale = 1, EImageInterpolation interpolation = EImageInterpolation.Bilinear,
        byte border = 0, CancellationToken token = default);
}

/// <summary>两个引擎共用的参数检查。</summary>
public static class CameraModelChecks
{
    /// <summary>检查去畸变参数。</summary>
    public static void Undistort(IImageSource image, CameraIntrinsics camera, double scale, EImageInterpolation interpolation)
    {
        if (image == null) throw new ArgumentNullException(nameof(image));
        if (camera == null) throw new ArgumentNullException(nameof(camera));
        VisionImage.RequireGray8(image, "图像去畸变");
        if (image.Info.Width != camera.Width || image.Info.Height != camera.Height) throw new ArgumentException("图像尺寸与相机标定时的尺寸不一致。");
        if ((long)image.Info.Width * image.Info.Height > 16777216) throw new ArgumentException("输入超过1600万像素预算。");
        if (double.IsNaN(scale) || scale < .1 || scale > 10) throw new ArgumentOutOfRangeException(nameof(scale), "缩放必须为0.1..10。");
        if (!Enum.IsDefined(typeof(EImageInterpolation), interpolation)) throw new ArgumentOutOfRangeException(nameof(interpolation));
    }
}
