using System;
using System.ComponentModel;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>重采样插值方式。只提供各引擎定义一致的两种；双三次各引擎的核不同，不放进中立契约。</summary>
public enum EImageInterpolation
{
    /// <summary>最近邻：取采样点所在的像素。</summary>
    [Description("最近邻")]
    Nearest,
    /// <summary>双线性：以像素中心为网格点插值。</summary>
    [Description("双线性")]
    Bilinear
}

/// <summary>
/// 输出图到输入图的仿射映射，均为像素边界坐标（像素 (x,y) 覆盖 [x,x+1)×[y,y+1)，中心在 x+0.5）：
/// 输入点 = [M11 M12; M21 M22]·输出点 + (Tx, Ty)。用“输出→输入”表达是因为重采样逐个输出像素回查输入，
/// 两个引擎各自换算到自己的约定（OpenCV 像素中心为整数，HALCON 行列顺序且为输入→输出）。
/// </summary>
public sealed class ImageAffineTransform
{
    /// <summary>创建映射；线性部分必须可逆。</summary>
    public ImageAffineTransform(double m11, double m12, double tx, double m21, double m22, double ty)
    {
        foreach (double v in new[] { m11, m12, tx, m21, m22, ty })
            if (double.IsNaN(v) || double.IsInfinity(v)) throw new ArgumentException("仿射矩阵必须为有限数。");
        double det = m11 * m22 - m12 * m21;
        if (Math.Abs(det) < 1e-12) throw new ArgumentException("仿射矩阵不可逆。");
        M11 = m11; M12 = m12; Tx = tx; M21 = m21; M22 = m22; Ty = ty;
    }

    /// <summary>矩阵元素。</summary>
    public double M11 { get; }
    /// <summary>矩阵元素。</summary>
    public double M12 { get; }
    /// <summary>平移X。</summary>
    public double Tx { get; }
    /// <summary>矩阵元素。</summary>
    public double M21 { get; }
    /// <summary>矩阵元素。</summary>
    public double M22 { get; }
    /// <summary>平移Y。</summary>
    public double Ty { get; }

    /// <summary>输出点对应的输入点。</summary>
    public PointD Map(PointD output) => new PointD(M11 * output.X + M12 * output.Y + Tx, M21 * output.X + M22 * output.Y + Ty);

    /// <summary>逆映射（输入→输出）。</summary>
    public ImageAffineTransform Inverse()
    {
        double det = M11 * M22 - M12 * M21;
        double a = M22 / det, b = -M12 / det, c = -M21 / det, d = M11 / det;
        return new ImageAffineTransform(a, b, -(a * Tx + b * Ty), c, d, -(c * Tx + d * Ty));
    }

    /// <summary>
    /// 把输入图中以 <paramref name="center"/> 为中心、方向为 <paramref name="angleRadians"/>（顺时针为正）的目标摆正：
    /// 输出图中心对应输入的 center，输出 X 轴对应输入中角度为 angle 的方向，缩放 scale 个输入像素对应 1 个输出像素。
    /// 用于按模板位姿把产品旋正，或旋转整图（angle 取负即逆向旋转）。
    /// </summary>
    /// <param name="center">输入图中的中心，像素边界坐标。</param><param name="angleRadians">输入中目标的方向，弧度，顺时针为正。</param>
    /// <param name="outputWidth">输出宽。</param><param name="outputHeight">输出高。</param><param name="scale">输入像素/输出像素。</param>
    public static ImageAffineTransform Upright(PointD center, double angleRadians, int outputWidth, int outputHeight, double scale = 1)
    {
        if (outputWidth < 1 || outputHeight < 1) throw new ArgumentOutOfRangeException(nameof(outputWidth));
        if (double.IsNaN(scale) || scale <= 0) throw new ArgumentOutOfRangeException(nameof(scale));
        double c = Math.Cos(angleRadians) * scale, s = Math.Sin(angleRadians) * scale;
        double ox = outputWidth / 2d, oy = outputHeight / 2d;
        // 输入 = center + R(angle)·scale·(输出 − 输出中心)。
        return new ImageAffineTransform(c, -s, center.X - c * ox + s * oy, s, c, center.Y - s * ox - c * oy);
    }
}

/// <summary>
/// 极坐标展开：把圆环（或扇环）展开成矩形。输出列对应角度、行对应半径，取样点在输出像素中心：
/// 第 c 列角度 = 起始角 + (c+0.5)/宽 × 角度范围（顺时针为正，与全库角度约定一致），
/// 第 r 行半径 = 内半径 + (r+0.5)/高 × (外半径 − 内半径)；输入点 = 中心 + 半径·(cos 角, sin 角)，像素边界坐标。
/// </summary>
public sealed class ImagePolarUnwrapOptions
{
    /// <summary>创建参数。</summary>
    /// <param name="centerX">圆心X。</param><param name="centerY">圆心Y。</param>
    /// <param name="innerRadius">内半径，≥0。</param><param name="outerRadius">外半径，大于内半径。</param>
    /// <param name="startAngleRadians">起始角，弧度。</param><param name="angleExtentRadians">角度范围，(0, 2π]，顺时针展开。</param>
    /// <param name="width">输出宽（角度方向取样数），1..16384。</param><param name="height">输出高（半径方向取样数），1..16384。</param>
    /// <param name="interpolation">插值。</param><param name="border">圆环落在图外时的填充灰度。</param>
    public ImagePolarUnwrapOptions(double centerX, double centerY, double innerRadius, double outerRadius, double startAngleRadians, double angleExtentRadians,
        int width, int height, EImageInterpolation interpolation = EImageInterpolation.Bilinear, byte border = 0)
    {
        foreach (double v in new[] { centerX, centerY, innerRadius, outerRadius, startAngleRadians, angleExtentRadians })
            if (double.IsNaN(v) || double.IsInfinity(v)) throw new ArgumentException("极坐标参数必须为有限数。");
        if (innerRadius < 0 || outerRadius <= innerRadius) throw new ArgumentException("外半径必须大于内半径，内半径不能为负。");
        if (angleExtentRadians <= 0 || angleExtentRadians > 2 * Math.PI + 1e-9) throw new ArgumentException("角度范围必须在 (0, 360°]。");
        if (width < 1 || height < 1 || width > 16384 || height > 16384 || (long)width * height > 16777216) throw new ArgumentException("展开图尺寸必须在1..16384且不超过1600万像素。");
        if (!Enum.IsDefined(typeof(EImageInterpolation), interpolation)) throw new ArgumentOutOfRangeException(nameof(interpolation));
        CenterX = centerX; CenterY = centerY; InnerRadius = innerRadius; OuterRadius = outerRadius;
        StartAngleRadians = startAngleRadians; AngleExtentRadians = angleExtentRadians; Width = width; Height = height; Interpolation = interpolation; Border = border;
    }

    /// <summary>圆心X。</summary>
    public double CenterX { get; }
    /// <summary>圆心Y。</summary>
    public double CenterY { get; }
    /// <summary>内半径。</summary>
    public double InnerRadius { get; }
    /// <summary>外半径。</summary>
    public double OuterRadius { get; }
    /// <summary>起始角。</summary>
    public double StartAngleRadians { get; }
    /// <summary>角度范围。</summary>
    public double AngleExtentRadians { get; }
    /// <summary>输出宽。</summary>
    public int Width { get; }
    /// <summary>输出高。</summary>
    public int Height { get; }
    /// <summary>插值。</summary>
    public EImageInterpolation Interpolation { get; }
    /// <summary>图外填充灰度。</summary>
    public byte Border { get; }

    /// <summary>输出像素 (列, 行) 中心对应的输入点。</summary>
    public PointD Map(int column, int row)
    {
        double angle = StartAngleRadians + (column + .5) / Width * AngleExtentRadians;
        double radius = InnerRadius + (row + .5) / Height * (OuterRadius - InnerRadius);
        return new PointD(CenterX + radius * Math.Cos(angle), CenterY + radius * Math.Sin(angle));
    }
}

/// <summary>
/// 改变尺寸或坐标的几何重采样，仅 Gray8。采样点落在图外的输出像素为填充灰度；
/// 双线性在输入图最外一圈像素中心以外（距边界不足半个像素）各引擎的处理不同，契约只保证该边带以内与以外两部分。
/// </summary>
[VisionCapability("image.transform", VisionDomains.Image, "图像几何变换")]
public interface IImageTransformer
{
    /// <summary>仿射重采样。</summary>
    /// <param name="image">借用的 Gray8 输入。</param><param name="outputToInput">输出→输入映射。</param>
    /// <param name="width">输出宽。</param><param name="height">输出高。</param>
    /// <param name="interpolation">插值。</param><param name="border">图外填充灰度。</param><param name="token">取消。</param>
    /// <returns>调用方拥有的新 Gray8 图像。</returns>
    IImageSource Affine(IImageSource image, ImageAffineTransform outputToInput, int width, int height,
        EImageInterpolation interpolation = EImageInterpolation.Bilinear, byte border = 0, CancellationToken token = default);

    /// <summary>极坐标展开。</summary>
    /// <param name="image">借用的 Gray8 输入。</param><param name="options">参数。</param><param name="token">取消。</param>
    /// <returns>调用方拥有的新 Gray8 图像，宽为角度方向、高为半径方向。</returns>
    IImageSource PolarUnwrap(IImageSource image, ImagePolarUnwrapOptions options, CancellationToken token = default);
}

/// <summary>两幅同尺寸 Gray8 图像的逐像素运算。</summary>
public enum EImageArithmetic
{
    /// <summary>(a + b)·比例 + 偏置。</summary>
    [Description("相加")]
    Add,
    /// <summary>(a − b)·比例 + 偏置。</summary>
    [Description("相减")]
    Subtract,
    /// <summary>|a − b|·比例 + 偏置。</summary>
    [Description("差的绝对值")]
    AbsoluteDifference,
    /// <summary>a·b·比例 + 偏置（比例常取 1/255）。</summary>
    [Description("相乘")]
    Multiply,
    /// <summary>min(a, b)·比例 + 偏置。</summary>
    [Description("取小")]
    Minimum,
    /// <summary>max(a, b)·比例 + 偏置。</summary>
    [Description("取大")]
    Maximum
}

/// <summary>
/// 图像运算：结果 = 饱和到 0..255 的 round(f(a,b)·比例 + 偏置)。引擎的舍入方式不同（就近/截断/银行家舍入），契约允许 ±1 个灰度级。
/// </summary>
[VisionCapability("image.arithmetic", VisionDomains.Image, "图像运算")]
public interface IImageArithmetic
{
    /// <summary>逐像素运算。</summary>
    /// <param name="a">借用的 Gray8 图像 A。</param><param name="b">借用的同尺寸 Gray8 图像 B。</param>
    /// <param name="operation">运算。</param><param name="scale">比例，有限数。</param><param name="offset">偏置，有限数。</param><param name="token">取消。</param>
    /// <returns>调用方拥有的新 Gray8 图像。</returns>
    IImageSource Combine(IImageSource a, IImageSource b, EImageArithmetic operation, double scale = 1, double offset = 0, CancellationToken token = default);
}

/// <summary>两个引擎共用的参数检查。</summary>
public static class ImageTransformChecks
{
    /// <summary>检查仿射重采样参数。</summary>
    public static void Affine(IImageSource image, ImageAffineTransform transform, int width, int height, EImageInterpolation interpolation)
    {
        if (image == null) throw new ArgumentNullException(nameof(image));
        if (transform == null) throw new ArgumentNullException(nameof(transform));
        VisionImage.RequireGray8(image, "图像几何变换");
        if (width < 1 || height < 1 || width > 16384 || height > 16384 || (long)width * height > 16777216) throw new ArgumentException("输出尺寸必须在1..16384且不超过1600万像素。");
        if ((long)image.Info.Width * image.Info.Height > 16777216) throw new ArgumentException("输入超过1600万像素预算。");
        if (!Enum.IsDefined(typeof(EImageInterpolation), interpolation)) throw new ArgumentOutOfRangeException(nameof(interpolation));
    }

    /// <summary>检查图像运算参数。</summary>
    public static void Arithmetic(IImageSource a, IImageSource b, EImageArithmetic operation, double scale, double offset)
    {
        if (a == null) throw new ArgumentNullException(nameof(a));
        if (b == null) throw new ArgumentNullException(nameof(b));
        VisionImage.RequireGray8(a, "图像运算"); VisionImage.RequireGray8(b, "图像运算");
        if (a.Info.Width != b.Info.Width || a.Info.Height != b.Info.Height) throw new ArgumentException("两幅图像尺寸必须相同。");
        if ((long)a.Info.Width * a.Info.Height > 16777216) throw new ArgumentException("图像超过1600万像素预算。");
        if (!Enum.IsDefined(typeof(EImageArithmetic), operation)) throw new ArgumentOutOfRangeException(nameof(operation));
        if (double.IsNaN(scale) || double.IsInfinity(scale) || double.IsNaN(offset) || double.IsInfinity(offset)) throw new ArgumentException("比例和偏置必须为有限数。");
    }
}
