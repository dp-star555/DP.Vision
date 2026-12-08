using System;
using System.Threading;
using DP.Vision.Algorithms;
#if HALCON_SDK
using HalconDotNet;
#endif

namespace DP.Vision.Halcon;

/// <summary>
/// HALCON 图像保存（<c>halcon.image-write</c>）。设计要点（与 OpenCV 实现的差异）：
/// <list type="bullet">
/// <item>用 <c>write_image</c> 直接写同目录临时文件（扩展名与格式一致，HALCON 不会再追加扩展名），再由中立层改名为目标，失败不留半个文件。</item>
/// <item>格式串：'png &lt;0..9&gt;'、'jpeg &lt;1..100&gt;'、'tiff'、'bmp'。</item>
/// <item>Gray8 由 <c>gen_image1</c> 从借用指针生成；Gray16 生成 uint2；三通道彩色经 <c>gen_image_interleaved</c> 变成 R,G,B 三通道，写出的文件通道顺序与 OpenCV 实现一致。</item>
/// <item>4 通道（带 Alpha）不支持：HALCON 交错导入会丢 Alpha，契约不允许静默丢通道，明确拒绝。</item>
/// <item>非 ASCII 路径依赖 HALCON 的 'filename_encoding'（20.11 起默认 utf8）；更老版本须在宿主启动时 set_system('filename_encoding','utf8')。</item>
/// </list>
/// 需在装有 HALCON 的 Windows 上验证。
/// </summary>
public sealed class HalconImageFileWriter : IImageFileWriter
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "halcon.image-write";

    /// <inheritdoc/>
    public long Write(IImageSource image, string path, ImageWriteOptions options, CancellationToken token = default)
    {
        ImageFileWriting.Validate(image, path, options);
        var layout = image.Info.Layout;
        if (layout is EPixelLayout.Bgra32 or EPixelLayout.Rgba32)
            throw new NotSupportedException("HALCON 存图不支持带 Alpha 的布局；请用 OpenCV 实现，或先取颜色通道。");
        token.ThrowIfCancellationRequested();
#if HALCON_SDK
        HalconMemoryPolicy.Apply();
        string format = options.Format switch
        {
            EImageFileFormat.Png => "png " + options.PngCompression,
            EImageFileFormat.Jpeg => "jpeg " + options.JpegQuality,
            EImageFileFormat.Tiff => "tiff",
            _ => "bmp"
        };
        using var halcon = ToImage(image, token);
        return ImageFileWriting.Commit(path, options.Overwrite, temporary => halcon.WriteImage(format, 0, temporary), token);
#else
        throw HalconPixels.MissingSdk();
#endif
    }

#if HALCON_SDK
    private static HImage ToImage(IImageSource image, CancellationToken token)
    {
        var info = image.Info;
        if ((long)info.Width * info.Height > HalconPixels.PixelBudget) throw new ArgumentException("Image exceeds the 16M pixel budget.");
        switch (info.Layout)
        {
            case EPixelLayout.Gray8:
                using (var gray = HalconPixels.Object(image, token)) return new HImage(gray);
            case EPixelLayout.Gray16:
                {
                    using var lease = image.AcquirePixels();
                    if (lease.Stride != info.Width * 2) throw new NotSupportedException("HALCON 存16位图要求连续行。");
                    var result = new HImage();
                    result.GenImage1("uint2", info.Width, info.Height, lease.Pointer);
                    return result;
                }
            default:
                return HalconColor.Image(image, new PixelBounds(0, 0, info.Width, info.Height), token);
        }
    }
#endif
}
