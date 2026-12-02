using System;

namespace DP.Vision;

/// <summary>中立图像与原生引擎之间的像素借用和接管辅助。</summary>
public static class ImagePixels
{
    /// <summary>
    /// 只读借用图像像素。DP.Vision自身创建的图像直接借出内存（零拷贝）；
    /// 其它<see cref="IImageSource"/>实现退回复制一份临时数据（<see cref="PixelLease.IsBorrowed"/>为false）。
    /// </summary>
    /// <param name="image">图像。</param>
    /// <returns>必须Dispose的借用；借用期间不得写入。</returns>
    public static PixelLease AcquirePixels(this IImageSource image)
    {
        if (image == null)
        {
            throw new ArgumentNullException(nameof(image));
        }

        if (image is IPixelMemorySource source)
        {
            return source.AcquirePixels();
        }

        var info = image.Info;
        var bytes = new byte[info.ByteLength];
        image.CopyTo(0, bytes, 0, bytes.Length);
        var storage = new ManagedPixelStorage(bytes, null);
        var pointer = storage.Pin();
        return new PixelLease(
            info,
            pointer,
            false,
            () =>
            {
                storage.Unpin();
                storage.Release();
            }
        );
    }
}
