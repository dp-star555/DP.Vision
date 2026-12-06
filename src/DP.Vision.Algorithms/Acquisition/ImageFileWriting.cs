using System;
using System.IO;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>图像文件格式。</summary>
public enum EImageFileFormat
{
    /// <summary>PNG，无损；支持 Gray8、Gray16 和 8 位彩色。</summary>
    Png,
    /// <summary>BMP，无损不压缩；最快，文件最大；只支持 8 位。</summary>
    Bmp,
    /// <summary>JPEG，有损；只支持 Gray8 和 8 位三通道彩色，不保存 Alpha。</summary>
    Jpeg,
    /// <summary>TIFF，无损；支持 Gray8、Gray16 和 8 位彩色。</summary>
    Tiff
}

/// <summary>图像写文件选项。</summary>
public sealed class ImageWriteOptions
{
    /// <summary>创建选项。</summary>
    /// <param name="format">格式。</param>
    /// <param name="jpegQuality">JPEG 质量 1..100。</param>
    /// <param name="pngCompression">PNG 压缩级别 0..9：0 不压缩最快，9 最小最慢；在线存图建议 1。</param>
    /// <param name="overwrite">目标已存在时是否覆盖；为 false 时已存在即失败。</param>
    public ImageWriteOptions(EImageFileFormat format = EImageFileFormat.Png, int jpegQuality = 95, int pngCompression = 1, bool overwrite = false)
    {
        if (!Enum.IsDefined(typeof(EImageFileFormat), format)) throw new ArgumentOutOfRangeException(nameof(format));
        if (jpegQuality < 1 || jpegQuality > 100) throw new ArgumentOutOfRangeException(nameof(jpegQuality), "JPEG质量必须在1..100。");
        if (pngCompression < 0 || pngCompression > 9) throw new ArgumentOutOfRangeException(nameof(pngCompression), "PNG压缩级别必须在0..9。");
        Format = format; JpegQuality = jpegQuality; PngCompression = pngCompression; Overwrite = overwrite;
    }

    /// <summary>格式。</summary>
    public EImageFileFormat Format { get; }
    /// <summary>JPEG 质量 1..100。</summary>
    public int JpegQuality { get; }
    /// <summary>PNG 压缩级别 0..9。</summary>
    public int PngCompression { get; }
    /// <summary>目标已存在时是否覆盖。</summary>
    public bool Overwrite { get; }
}

/// <summary>
/// 图像文件保存能力。实现必须：按 <see cref="ImageWriteOptions.Format"/> 编码，不按扩展名猜格式；
/// 不静默降位深或丢通道（格式不支持时抛 <see cref="NotSupportedException"/>）；
/// 先写同目录临时文件再改名，失败或取消时不留下半个文件；支持非 ASCII 路径。
/// </summary>
[VisionCapability("image.write", VisionDomains.Image, "图像文件保存")]
public interface IImageFileWriter
{
    /// <summary>把整张图像写成文件，必要时创建目录。</summary>
    /// <param name="image">借用的图像。</param>
    /// <param name="path">目标完整路径，扩展名须与格式一致（见 <see cref="ImageFileWriting.Extension"/>）。</param>
    /// <param name="options">格式与覆盖规则。</param>
    /// <param name="token">编码前、写入前检查取消；原生编码本身不可抢占。</param>
    /// <returns>写入的字节数。</returns>
    long Write(IImageSource image, string path, ImageWriteOptions options, CancellationToken token = default);
}

/// <summary>两个引擎共用的参数检查和原子落盘。</summary>
public static class ImageFileWriting
{
    /// <summary>格式的标准扩展名（含点）。</summary>
    /// <param name="format">格式。</param>
    public static string Extension(EImageFileFormat format) => format switch
    {
        EImageFileFormat.Png => ".png",
        EImageFileFormat.Bmp => ".bmp",
        EImageFileFormat.Jpeg => ".jpg",
        EImageFileFormat.Tiff => ".tif",
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };

    /// <summary>检查图像布局、格式和路径；不访问文件系统。</summary>
    /// <param name="image">图像。</param><param name="path">目标路径。</param><param name="options">选项。</param>
    public static void Validate(IImageSource image, string path, ImageWriteOptions options)
    {
        if (image == null) throw new ArgumentNullException(nameof(image));
        if (options == null) throw new ArgumentNullException(nameof(options));
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("必须指定保存路径。", nameof(path));
        if (!Path.IsPathRooted(path)) throw new ArgumentException("保存路径必须是完整路径。", nameof(path));
        string extension = Path.GetExtension(path);
        bool matches = options.Format switch
        {
            EImageFileFormat.Jpeg => extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) || extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase),
            EImageFileFormat.Tiff => extension.Equals(".tif", StringComparison.OrdinalIgnoreCase) || extension.Equals(".tiff", StringComparison.OrdinalIgnoreCase),
            _ => extension.Equals(Extension(options.Format), StringComparison.OrdinalIgnoreCase)
        };
        if (!matches) throw new ArgumentException($"扩展名 {extension} 与格式 {options.Format} 不一致。", nameof(path));
        var layout = image.Info.Layout;
        if (layout == EPixelLayout.Gray16 && options.Format is EImageFileFormat.Jpeg or EImageFileFormat.Bmp)
            throw new NotSupportedException("JPEG/BMP 不能保存16位灰度；请用 PNG 或 TIFF。");
        if (options.Format == EImageFileFormat.Jpeg && layout is EPixelLayout.Bgra32 or EPixelLayout.Rgba32)
            throw new NotSupportedException("JPEG 不能保存 Alpha 通道；请用 PNG/TIFF，或先取颜色通道。");
    }

    /// <summary>
    /// 原子落盘：在目标目录写临时文件，完成后改名为目标；失败或取消时删除临时文件。
    /// </summary>
    /// <param name="path">目标路径。</param><param name="overwrite">是否覆盖已有文件。</param>
    /// <param name="write">向临时文件路径写入内容。</param><param name="token">取消。</param>
    /// <returns>写入的字节数。</returns>
    public static long Commit(string path, bool overwrite, Action<string> write, CancellationToken token)
    {
        if (write == null) throw new ArgumentNullException(nameof(write));
        string full = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(full) ?? throw new ArgumentException("保存路径没有目录。", nameof(path));
        Directory.CreateDirectory(directory);
        if (!overwrite && File.Exists(full)) throw new IOException($"文件已存在：{full}");
        string temporary = Path.Combine(directory, "." + Path.GetFileName(full) + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp" + Path.GetExtension(full));
        try
        {
            token.ThrowIfCancellationRequested();
            write(temporary);
            token.ThrowIfCancellationRequested();
            long length = new FileInfo(temporary).Length;
            if (File.Exists(full))
            {
                if (!overwrite) throw new IOException($"文件已存在：{full}");
                File.Delete(full);
            }
            File.Move(temporary, full);
            return length;
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
