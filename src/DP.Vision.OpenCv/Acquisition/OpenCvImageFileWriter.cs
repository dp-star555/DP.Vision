using System;
using System.IO;
using System.Threading;
using DP.Vision.Algorithms;
using OpenCvSharp;

namespace DP.Vision.OpenCv;

/// <summary>
/// OpenCV 图像保存（<c>opencv.image-write</c>）。设计要点：
/// <list type="bullet">
/// <item>不用 <c>imwrite</c>：它在 Windows 上不支持非 ASCII 路径（中文目录会静默失败）。改为 <c>imencode</c> 到内存，再由 .NET 写临时文件后改名。</item>
/// <item>Gray8/Bgr24/Bgra32/Gray16 零拷贝借用原图直接编码；Rgb24/Rgba32 先转 BGR(A)，因为 OpenCV 编码器按 BGR 理解三通道。</item>
/// <item>PNG 默认压缩级别 1：5MP 灰度图编码比默认级别 3 快约一倍、文件只大几个百分点，适合在线存图。</item>
/// </list>
/// </summary>
public sealed class OpenCvImageFileWriter : IImageFileWriter
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "opencv.image-write";

    /// <inheritdoc/>
    public long Write(IImageSource image, string path, ImageWriteOptions options, CancellationToken token = default)
    {
        ImageFileWriting.Validate(image, path, options);
        token.ThrowIfCancellationRequested();
        byte[] encoded = Encode(image, options);
        return ImageFileWriting.Commit(path, options.Overwrite, temporary =>
        {
            using var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16);
            file.Write(encoded, 0, encoded.Length);
        }, token);
    }

    /// <summary>按选项编码到内存。</summary>
    internal static byte[] Encode(IImageSource image, ImageWriteOptions options)
    {
        var layout = image.Info.Layout;
        using var borrowed = CvPixels.Borrow(image);
        Mat? converted = layout switch
        {
            EPixelLayout.Rgb24 => borrowed.CvtColor(ColorConversionCodes.RGB2BGR),
            EPixelLayout.Rgba32 => borrowed.CvtColor(ColorConversionCodes.RGBA2BGRA),
            _ => null
        };
        try
        {
            var source = converted ?? borrowed;
            var (extension, parameters) = options.Format switch
            {
                EImageFileFormat.Png => (".png", new[] { new ImageEncodingParam(ImwriteFlags.PngCompression, options.PngCompression) }),
                EImageFileFormat.Jpeg => (".jpg", new[] { new ImageEncodingParam(ImwriteFlags.JpegQuality, options.JpegQuality) }),
                EImageFileFormat.Tiff => (".tif", Array.Empty<ImageEncodingParam>()),
                _ => (".bmp", Array.Empty<ImageEncodingParam>())
            };
            Cv2.ImEncode(extension, source, out byte[] encoded, parameters);
            if (encoded == null || encoded.Length == 0)
                throw new InvalidOperationException("OpenCV 编码失败：" + options.Format);
            return encoded;
        }
        finally
        {
            converted?.Dispose();
        }
    }
}
