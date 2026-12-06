using System;
using System.Collections.Generic;
using System.Threading;
using DP.Vision.Algorithms;
using OpenCvSharp;

namespace DP.Vision.OpenCv;

/// <summary>
/// OpenCV 几何重采样（<c>opencv.transform</c>）。
/// 设计要点：契约用像素边界坐标、输出→输入映射；OpenCV 像素中心为整数，所以平移换算为 t + A·(½,½) − (½,½)，
/// 再用 <c>WARP_INVERSE_MAP</c> 直接按输出→输入采样，不求逆。OpenCV 双线性内部按 1/32 像素定点插值，与浮点定义最多差 1 个灰度级。
/// 极坐标展开用 <c>remap</c> 和预先算好的映射表（不用 <c>warpPolar</c>：它只能整圆展开、行列含义固定），
/// 映射表按参数缓存，同一检测位重复运行时每帧只剩一次 remap。
/// </summary>
public sealed class OpenCvImageTransformer : IImageTransformer
{
    private readonly object _gate = new object();
    private readonly LinkedList<(string Key, Mat X, Mat Y)> _maps = new LinkedList<(string, Mat, Mat)>();
    private const int CachedMaps = 4;

    /// <inheritdoc/>
    public IImageSource Affine(IImageSource image, ImageAffineTransform outputToInput, int width, int height,
        EImageInterpolation interpolation = EImageInterpolation.Bilinear, byte border = 0, CancellationToken token = default)
    {
        ImageTransformChecks.Affine(image, outputToInput, width, height, interpolation);
        token.ThrowIfCancellationRequested();
        var t = outputToInput;
        using var matrix = new Mat(2, 3, MatType.CV_64FC1);
        matrix.Set(0, 0, t.M11); matrix.Set(0, 1, t.M12); matrix.Set(0, 2, t.Tx + (t.M11 + t.M12) * .5 - .5);
        matrix.Set(1, 0, t.M21); matrix.Set(1, 1, t.M22); matrix.Set(1, 2, t.Ty + (t.M21 + t.M22) * .5 - .5);
        using var input = CvPixels.Borrow(image);
        using var output = CvPixels.Output(new ImageInfo(width, height, EPixelLayout.Gray8), out var writer);
        Cv2.WarpAffine(input, output, matrix, new Size(width, height), Flags(interpolation) | InterpolationFlags.WarpInverseMap, BorderTypes.Constant, Scalar.All(border));
        token.ThrowIfCancellationRequested();
        return CvPixels.Publish(writer, output);
    }

    /// <inheritdoc/>
    public IImageSource PolarUnwrap(IImageSource image, ImagePolarUnwrapOptions options, CancellationToken token = default)
    {
        if (image == null) throw new ArgumentNullException(nameof(image));
        if (options == null) throw new ArgumentNullException(nameof(options));
        VisionImage.RequireGray8(image, "极坐标展开");
        if ((long)image.Info.Width * image.Info.Height > 16777216) throw new ArgumentException("输入超过1600万像素预算。");
        token.ThrowIfCancellationRequested();
        using var input = CvPixels.Borrow(image);
        using var output = CvPixels.Output(new ImageInfo(options.Width, options.Height, EPixelLayout.Gray8), out var writer);
        lock (_gate)
        {
            var (mapX, mapY) = Maps(options, token);
            Cv2.Remap(input, output, mapX, mapY, Flags(options.Interpolation), BorderTypes.Constant, Scalar.All(options.Border));
        }
        token.ThrowIfCancellationRequested();
        return CvPixels.Publish(writer, output);
    }

    private (Mat X, Mat Y) Maps(ImagePolarUnwrapOptions o, CancellationToken token)
    {
        string key = FormattableString.Invariant($"{o.CenterX:R}|{o.CenterY:R}|{o.InnerRadius:R}|{o.OuterRadius:R}|{o.StartAngleRadians:R}|{o.AngleExtentRadians:R}|{o.Width}|{o.Height}");
        for (var node = _maps.First; node != null; node = node.Next)
            if (node.Value.Key == key) { _maps.Remove(node); _maps.AddFirst(node); return (node.Value.X, node.Value.Y); }
        var xs = new float[o.Width * o.Height]; var ys = new float[xs.Length];
        var cos = new double[o.Width]; var sin = new double[o.Width];
        for (int c = 0; c < o.Width; c++)
        {
            double angle = o.StartAngleRadians + (c + .5) / o.Width * o.AngleExtentRadians;
            cos[c] = Math.Cos(angle); sin[c] = Math.Sin(angle);
        }
        for (int r = 0; r < o.Height; r++)
        {
            token.ThrowIfCancellationRequested();
            double radius = o.InnerRadius + (r + .5) / o.Height * (o.OuterRadius - o.InnerRadius);
            for (int c = 0; c < o.Width; c++)
            {
                // 契约是像素边界坐标，remap 按像素中心为整数取样。
                xs[r * o.Width + c] = (float)(o.CenterX + radius * cos[c] - .5);
                ys[r * o.Width + c] = (float)(o.CenterY + radius * sin[c] - .5);
            }
        }
        var mapX = new Mat(o.Height, o.Width, MatType.CV_32FC1); var mapY = new Mat(o.Height, o.Width, MatType.CV_32FC1);
        mapX.SetArray(xs); mapY.SetArray(ys);
        _maps.AddFirst((key, mapX, mapY));
        while (_maps.Count > CachedMaps) { var last = _maps.Last!.Value; last.X.Dispose(); last.Y.Dispose(); _maps.RemoveLast(); }
        return (mapX, mapY);
    }

    private static InterpolationFlags Flags(EImageInterpolation interpolation) =>
        interpolation == EImageInterpolation.Nearest ? InterpolationFlags.Nearest : InterpolationFlags.Linear;
}

/// <summary>
/// OpenCV 图像运算（<c>opencv.arithmetic</c>）。相加/相减用一次 <c>addWeighted</c>（两路系数 ±比例、偏置为 γ），
/// 其余先做整型运算再一次 <c>convertTo</c> 缩放；比例 1、偏置 0 时跳过缩放。全部 SIMD、单次遍历或两次遍历，结果直接写进缓冲池。
/// 舍入为 OpenCV 的就近舍入（saturate_cast）。
/// </summary>
public sealed class OpenCvImageArithmetic : IImageArithmetic
{
    /// <inheritdoc/>
    public IImageSource Combine(IImageSource a, IImageSource b, EImageArithmetic operation, double scale = 1, double offset = 0, CancellationToken token = default)
    {
        ImageTransformChecks.Arithmetic(a, b, operation, scale, offset);
        token.ThrowIfCancellationRequested();
        using var left = CvPixels.Borrow(a);
        using var right = CvPixels.Borrow(b);
        using var output = CvPixels.Output(new ImageInfo(a.Info.Width, a.Info.Height, EPixelLayout.Gray8), out var writer);
        bool identity = scale == 1 && offset == 0;
        switch (operation)
        {
            case EImageArithmetic.Add: Cv2.AddWeighted(left, scale, right, scale, offset, output); break;
            case EImageArithmetic.Subtract: Cv2.AddWeighted(left, scale, right, -scale, offset, output); break;
            case EImageArithmetic.Multiply:
            {
                using var product = new Mat();
                Cv2.Multiply(left, right, product, scale, MatType.CV_32F);
                product.ConvertTo(output, MatType.CV_8U, 1, offset);
                break;
            }
            default:
            {
                if (operation == EImageArithmetic.AbsoluteDifference) Cv2.Absdiff(left, right, output);
                else if (operation == EImageArithmetic.Minimum) Cv2.Min(left, right, output);
                else Cv2.Max(left, right, output);
                if (!identity) output.ConvertTo(output, MatType.CV_8U, scale, offset);
                break;
            }
        }
        token.ThrowIfCancellationRequested();
        return CvPixels.Publish(writer, output);
    }
}
