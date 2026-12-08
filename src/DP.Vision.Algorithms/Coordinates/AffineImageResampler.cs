using System;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>通用仿射图像采样；几何映射与像素插值分离，读码等算子不被迫使用重采样结果。</summary>
public static class AffineImageResampler
{
    /// <summary>用输出像素边界坐标到输入原图边界坐标的矩阵生成独立副本；最近邻、不静默填充越界像素。</summary>
    /// <param name="source">借用的原图租约。</param>
    /// <param name="outputToSource">输出坐标到输入坐标的可逆矩阵。</param>
    /// <param name="width">输出宽度。</param>
    /// <param name="height">输出高度。</param>
    /// <param name="token">协作式取消令牌。</param>
    /// <returns>调用方负责释放的独立图像租约。</returns>
    public static unsafe IImageSource Nearest(IImageSource source, CoordinateMatrix2D outputToSource,
        int width, int height, CancellationToken token = default)
    {
        if (source == null) throw new ArgumentNullException(nameof(source));
        if (outputToSource == null) throw new ArgumentNullException(nameof(outputToSource));
        if (width < 1 || height < 1 || (long)width * height > 16000000)
            throw new ArgumentOutOfRangeException(nameof(width), "Affine output exceeds 16M pixels.");
        var info = source.Info;
        if (info.Layout != EPixelLayout.Gray8 && info.Layout != EPixelLayout.Bgr24)
            throw new NotSupportedException("Affine nearest-neighbor sampling supports Gray8 and Bgr24.");
        token.ThrowIfCancellationRequested();
        int channels = info.BytesPerPixel;
        // 借用原图内存、结果直接写进缓冲池里的新图，不复制整图。
        using var lease = source.AcquirePixels();
        using var writer = VisionImage.CreateWriter(new ImageInfo(width, height, info.Layout), clear: false);
        byte* pixels = (byte*)lease.Pointer, output = (byte*)writer.Pointer;
        for (int y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            for (int x = 0; x < width; x++)
            {
                // 输入矩阵映射连续像素边界；采样点是输出像素中心。
                var point = outputToSource.Map(new Coordinate2D(x + .5, y + .5));
                if (point.X < 0 || point.Y < 0 || point.X >= info.Width || point.Y >= info.Height)
                    throw new ArgumentException("Affine output extends beyond the source image.", nameof(outputToSource));
                int sx = (int)Math.Floor(point.X), sy = (int)Math.Floor(point.Y);
                byte* from = pixels + ((long)sy * info.Width + sx) * channels, to = output + ((long)y * width + x) * channels;
                for (int c = 0; c < channels; c++) to[c] = from[c];
            }
        }
        token.ThrowIfCancellationRequested();
        return writer.Publish();
    }

    /// <summary>
    /// 双线性采样版本：以像素中心为网格点插值，靠边一圈按边缘像素取值；采样点（输出像素中心）落到原图外时拒绝，不静默填充。
    /// </summary>
    /// <param name="source">借用的原图租约。</param>
    /// <param name="outputToSource">输出坐标到输入坐标的可逆矩阵。</param>
    /// <param name="width">输出宽度。</param><param name="height">输出高度。</param>
    /// <param name="token">协作式取消令牌。</param>
    /// <returns>调用方负责释放的独立图像租约。</returns>
    public static unsafe IImageSource Bilinear(IImageSource source, CoordinateMatrix2D outputToSource,
        int width, int height, CancellationToken token = default)
    {
        if (source == null) throw new ArgumentNullException(nameof(source));
        if (outputToSource == null) throw new ArgumentNullException(nameof(outputToSource));
        if (width < 1 || height < 1 || (long)width * height > 16000000)
            throw new ArgumentOutOfRangeException(nameof(width), "Affine output exceeds 16M pixels.");
        var info = source.Info;
        if (info.Layout != EPixelLayout.Gray8 && info.Layout != EPixelLayout.Bgr24)
            throw new NotSupportedException("Affine bilinear sampling supports Gray8 and Bgr24.");
        token.ThrowIfCancellationRequested();
        int channels = info.BytesPerPixel, w = info.Width, h = info.Height;
        using var lease = source.AcquirePixels();
        using var writer = VisionImage.CreateWriter(new ImageInfo(width, height, info.Layout), clear: false);
        byte* pixels = (byte*)lease.Pointer, output = (byte*)writer.Pointer;
        for (int y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            for (int x = 0; x < width; x++)
            {
                var point = outputToSource.Map(new Coordinate2D(x + .5, y + .5));
                if (point.X < 0 || point.Y < 0 || point.X >= w || point.Y >= h)
                    throw new ArgumentException("Affine output extends beyond the source image.", nameof(outputToSource));
                // 像素中心网格：u = X − 0.5；边缘外半个像素按边缘取值。
                double u = Math.Min(Math.Max(point.X - .5, 0), w - 1), v = Math.Min(Math.Max(point.Y - .5, 0), h - 1);
                int x0 = Math.Min((int)u, w - 1), y0 = Math.Min((int)v, h - 1), x1 = Math.Min(x0 + 1, w - 1), y1 = Math.Min(y0 + 1, h - 1);
                double fx = u - x0, fy = v - y0;
                byte* p00 = pixels + ((long)y0 * w + x0) * channels, p01 = pixels + ((long)y0 * w + x1) * channels;
                byte* p10 = pixels + ((long)y1 * w + x0) * channels, p11 = pixels + ((long)y1 * w + x1) * channels;
                byte* to = output + ((long)y * width + x) * channels;
                for (int c = 0; c < channels; c++)
                {
                    double top = p00[c] + (p01[c] - p00[c]) * fx, bottom = p10[c] + (p11[c] - p10[c]) * fx;
                    to[c] = (byte)(top + (bottom - top) * fy + .5);
                }
            }
        }
        token.ThrowIfCancellationRequested();
        return writer.Publish();
    }
}
