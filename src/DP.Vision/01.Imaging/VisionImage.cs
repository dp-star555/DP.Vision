using System;
using System.Threading;

namespace DP.Vision;

/// <summary>客户创建不可变图像的统一入口；隐藏内部像素缓冲区及临时租约。</summary>
public static class VisionImage
{
    /// <summary>复制紧密排列的原图像素到共享非托管缓冲池；调用方随后修改输入数组不会改变图像。</summary>
    /// <param name="info">原图尺寸及像素布局。</param>
    /// <param name="pixels">调用方拥有的数组，长度必须等于info.ByteLength。</param>
    /// <returns>由调用方释放的图像源；检测、显示可以各自在内部保留独立租约。</returns>
    public static IImageSource CopyFrom(ImageInfo info, byte[] pixels)
    {
        return MemoryImageSource.CopyFrom(info, pixels);
    }

    /// <summary>只支持8位灰度的功能在入口调用：彩色或16位图像明确报错，不隐式转换。</summary>
    /// <param name="image">输入图像。</param>
    /// <param name="feature">功能名称，用于提示，例如“模板匹配”。</param>
    /// <exception cref="NotSupportedException">图像不是8位灰度。</exception>
    public static void RequireGray8(IImageSource image, string feature)
    {
        if (image == null) throw new ArgumentNullException(nameof(image));
        if (image.Info.Layout != EPixelLayout.Gray8)
            throw new NotSupportedException($"{feature}只支持8位灰度图像，当前图像为{Describe(image.Info.Layout)}，请先转换为8位灰度。");
    }

    /// <summary>转换为8位灰度：8位彩色按亮度公式（R 0.299、G 0.587、B 0.114，与OpenCV一致，Alpha不参与）转换；8位灰度直接返回新租约（Retain，零拷贝）。</summary>
    /// <param name="image">输入图像。</param>
    /// <param name="token">取消。</param>
    /// <returns>由调用方释放的8位灰度图像。</returns>
    /// <exception cref="NotSupportedException">16位灰度需要指定增益，不能直接转换。</exception>
    public static unsafe IImageSource ToGray8(IImageSource image, CancellationToken token = default)
    {
        if (image == null) throw new ArgumentNullException(nameof(image));
        var info = image.Info;
        if (info.Layout == EPixelLayout.Gray16) throw new NotSupportedException("16位灰度图像转换为8位需要指定增益，请使用图像预处理的16位转8位。");
        // 图像不可变，已是灰度时共享同一份像素即可。
        if (info.Layout == EPixelLayout.Gray8) return image.Retain();
        int channels = info.BytesPerPixel;
        bool bgr = info.Layout is EPixelLayout.Bgr24 or EPixelLayout.Bgra32;
        int ri = bgr ? 2 : 0, bi = bgr ? 0 : 2;
        var grayInfo = new ImageInfo(info.Width, info.Height, EPixelLayout.Gray8);
        using var lease = image.AcquirePixels();
        using var writer = CreateWriter(grayInfo, clear: false);
        byte* src = (byte*)lease.Pointer, dst = (byte*)writer.Pointer;
        int count = info.Width * info.Height;
        for (int i = 0; i < count; i++)
        {
            if ((i & 0xFFFF) == 0) token.ThrowIfCancellationRequested();
            byte* p = src + (long)i * channels;
            dst[i] = (byte)((p[ri] * 4899 + p[1] * 9617 + p[bi] * 1868 + 8192) >> 14);
        }
        return writer.Publish();
    }

    /// <summary>
    /// 创建一个写入方，像素位于共享非托管缓冲池（复用内存，不产生托管大数组）。
    /// 可用<see cref="FrameWriter.Write"/>复制，或把<see cref="FrameWriter.Pointer"/>交给原生代码直接写入，
    /// 写完<see cref="FrameWriter.Publish"/>得到只读图像。未发布就Dispose会把内存还回缓冲池。
    /// </summary>
    /// <param name="info">图像尺寸与布局。</param>
    /// <param name="clear">true时清零；false时内容未定义（复用的块可能残留旧图像），调用方必须写满全部像素。</param>
    /// <returns>由调用方发布或释放的写入方。</returns>
    public static unsafe FrameWriter CreateWriter(ImageInfo info, bool clear)
    {
        if (info == null) throw new ArgumentNullException(nameof(info));
        var storage = NativePixelStorage.RentPooled(info.ByteLength);
        var writer = new FrameWriter(info, storage);
        if (clear)
        {
            byte* p = (byte*)writer.Pointer;
            long n = info.ByteLength, i = 0;
            for (; i + 8 <= n; i += 8) *(ulong*)(p + i) = 0;
            for (; i < n; i++) p[i] = 0;
        }
        return writer;
    }

    /// <summary>
    /// 接管一块外部原生内存（例如HALCON单通道HImage的像素、连续的OpenCV Mat），不复制。
    /// 图像最后一个租约释放时调用<paramref name="release"/>（例如<c>himage.Dispose</c>），由原主人回收内存。
    /// </summary>
    /// <param name="info">图像尺寸与布局；内存必须按此布局紧密排列（行跨度等于<see cref="ImageInfo.Stride"/>）。</param>
    /// <param name="pointer">首像素地址。在release被调用之前必须一直有效，且<b>任何人都不得再写入</b>：调用方交出所有权后不能继续使用原对象。</param>
    /// <param name="release">释放原对象的方法，只会被调用一次。若句柄泄漏而被GC回收，不会调用它（原对象有自己的终结器），但会报告泄漏。</param>
    /// <returns>由调用方释放的只读图像。</returns>
    public static IImageSource Adopt(ImageInfo info, IntPtr pointer, Action release)
    {
        if (info == null) throw new ArgumentNullException(nameof(info));
        if (pointer == IntPtr.Zero) throw new ArgumentException("像素地址不能为空。", nameof(pointer));
        if (release == null) throw new ArgumentNullException(nameof(release));
        return new MemoryImageSource(info, NativePixelStorage.Adopt(pointer, info.ByteLength, release));
    }

    private static string Describe(EPixelLayout layout) => layout switch
    {
        EPixelLayout.Gray16 => "16位灰度",
        EPixelLayout.Bgr24 => "BGR彩色",
        EPixelLayout.Rgb24 => "RGB彩色",
        EPixelLayout.Bgra32 => "BGRA彩色",
        EPixelLayout.Rgba32 => "RGBA彩色",
        _ => layout.ToString()
    };
}
