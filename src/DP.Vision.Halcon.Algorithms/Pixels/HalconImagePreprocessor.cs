using System;
using System.Threading;
using DP.Vision.Algorithms;
#if HALCON_SDK
using System.Runtime.InteropServices;
using HalconDotNet;
#endif

namespace DP.Vision.Halcon;

/// <summary>
/// HALCON 整图预处理（<c>halcon.preprocess</c>）。语义与契约一致：Gaussian 用契约的核大小和 sigma、Reflect101 边界，
/// 中值用 Replicate 边界——边界由本实现先补边再调用 HALCON 算子，不依赖 HALCON 自身的边界处理。
/// </summary>
public sealed class HalconImagePreprocessor : IImagePreprocessor
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "halcon.preprocess";

    /// <inheritdoc/>
    public IImageSource Process(IImageSource image, ImagePreprocessingOptions options, CancellationToken token = default)
    {
        if (image == null) throw new ArgumentNullException(nameof(image));
        if (options == null) throw new ArgumentNullException(nameof(options));
        token.ThrowIfCancellationRequested();
        var info = image.Info;
        if ((long)info.Width * info.Height > HalconPixels.PixelBudget) throw new ArgumentException("Image exceeds preprocessing pixel budget.");
        if (options.Operation == EImagePreprocessing.Grayscale)
        {
            if (info.Layout == EPixelLayout.Gray16) throw new NotSupportedException("Use explicit Gray16ToGray8 gain/offset.");
            if (info.Layout == EPixelLayout.Gray8) return image.Retain();
        }
        else if (info.Layout != (options.Operation == EImagePreprocessing.Gray16ToGray8 ? EPixelLayout.Gray16 : EPixelLayout.Gray8))
        {
            throw new NotSupportedException("Preprocessing requires the explicitly selected grayscale depth.");
        }
#if HALCON_SDK
        HalconMemoryPolicy.Apply();
        switch (options.Operation)
        {
            case EImagePreprocessing.Grayscale: return Grayscale(image, token);
            case EImagePreprocessing.Gray16ToGray8: return Gray16(image, options, token);
        }

        var pixels = HalconPixels.Gray8(image, new PixelBounds(0, 0, info.Width, info.Height), token);
        switch (options.Operation)
        {
            case EImagePreprocessing.Invert:
            {
                using var input = HalconPixels.Image(pixels, info.Width, info.Height);
                using var inverted = input.InvertImage();
                return HalconPixels.Publish(inverted, token);
            }
            case EImagePreprocessing.Gaussian: return Filtered(pixels, info, options.KernelSize, true, image => image.ConvolImage(GaussianMask(options.KernelSize, options.Sigma), new HTuple("continued")), token);
            case EImagePreprocessing.Median: return Filtered(pixels, info, options.KernelSize, false, image => image.MedianRect(options.KernelSize, options.KernelSize), token);
            default:
            {
                using var input = HalconPixels.Image(pixels, info.Width, info.Height);
                return Scaled(input, options, token);
            }
        }
#else
        throw HalconPixels.MissingSdk();
#endif
    }

#if HALCON_SDK
    /// <summary>按契约边界补边、调用 HALCON 滤波、再裁回原尺寸；补边宽度为半个核。</summary>
    private static IImageSource Filtered(byte[] pixels, ImageInfo info, int kernelSize, bool reflect101, Func<HImage, HImage> filter, CancellationToken token)
    {
        int margin = kernelSize / 2;
        var padded = HalconPixels.Pad(pixels, info.Width, info.Height, margin, reflect101);
        int paddedWidth = info.Width + 2 * margin;
        using var input = HalconPixels.Image(padded, paddedWidth, info.Height + 2 * margin);
        token.ThrowIfCancellationRequested();
        using var output = filter(input);
        var bytes = HalconPixels.Bytes(output);
        var cropped = new byte[info.Width * info.Height];
        for (int y = 0; y < info.Height; y++) Buffer.BlockCopy(bytes, (y + margin) * paddedWidth + margin, cropped, y * info.Width, info.Width);
        token.ThrowIfCancellationRequested();
        return VisionImage.CopyFrom(new ImageInfo(info.Width, info.Height, EPixelLayout.Gray8), cropped);
    }

    /// <summary>
    /// 契约定义的高斯核：一维系数 exp(−(i−c)²/2σ²) 归一化，二维为两者外积。HALCON 卷积掩码只接受整数，
    /// 这里按 2^9 定点量化后由 HALCON 除以系数和，结果与浮点定义最多相差 1 个灰度级。
    /// </summary>
    private static HTuple GaussianMask(int size, double sigma)
    {
        var weights = new double[size];
        double center = (size - 1) / 2.0, sum = 0;
        for (int i = 0; i < size; i++) { weights[i] = Math.Exp(-(i - center) * (i - center) / (2 * sigma * sigma)); sum += weights[i]; }
        var mask = new int[size * size + 3];
        mask[0] = size; mask[1] = size;
        long total = 0;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                int value = (int)Math.Round(weights[y] / sum * 512) * (int)Math.Round(weights[x] / sum * 512);
                mask[3 + y * size + x] = value; total += value;
            }

        mask[2] = (int)total;
        return new HTuple(mask);
    }

    /// <summary>
    /// 彩色转灰度：契约规定了定点公式 (R·4899 + G·9617 + B·1868 + 8192) >> 14，HALCON 的 rgb1_to_gray 取整方式不同，
    /// 为保证逐像素一致直接按契约公式计算。
    /// </summary>
    private static IImageSource Grayscale(IImageSource image, CancellationToken token) => VisionImage.ToGray8(image);

    /// <summary>Gray16 按固定增益/偏置映射到 Gray8：先在实数图上缩放，再饱和转换为 byte。</summary>
    private static unsafe IImageSource Gray16(IImageSource image, ImagePreprocessingOptions options, CancellationToken token)
    {
        var info = image.Info;
        using var lease = image.AcquirePixels();
        var raw = new byte[info.Width * info.Height * 2];
        for (int y = 0; y < info.Height; y++)
        {
            token.ThrowIfCancellationRequested();
            Marshal.Copy(lease.Pointer + y * lease.Stride, raw, y * info.Width * 2, info.Width * 2);
        }

        var pin = GCHandle.Alloc(raw, GCHandleType.Pinned);
        using var input = new HImage();
        try { input.GenImage1("uint2", info.Width, info.Height, pin.AddrOfPinnedObject()); }
        finally { pin.Free(); }
        return Scaled(input, options, token);
    }

    /// <summary>固定增益/偏置：在实数图上计算 g·gain + offset，加 0.5 后转 byte（截断并饱和），即四舍五入并饱和到 0..255。</summary>
    private static IImageSource Scaled(HImage input, ImagePreprocessingOptions options, CancellationToken token)
    {
        using var real = input.ConvertImageType("real");
        using var scaled = real.ScaleImage(options.Gain, options.Offset + .5);
        using var clipped = scaled.ConvertImageType("byte");
        return HalconPixels.Publish(clipped, token);
    }
#endif
}
