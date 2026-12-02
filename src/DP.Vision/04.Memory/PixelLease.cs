using System;
using System.Threading;

namespace DP.Vision;

/// <summary>
/// 图像像素的只读借用：在借用期间内存地址固定且图像不会被回收，供OpenCV、HALCON或unsafe托管代码直接读取，
/// 不复制像素。必须Dispose；借用期间<b>不得写入</b>，图像在多个节点和显示之间共享。
/// </summary>
public sealed class PixelLease : IDisposable
{
    private Action? _release;

    internal PixelLease(ImageInfo info, IntPtr pointer, bool borrowed, Action release)
    {
        Info = info;
        Pointer = pointer;
        IsBorrowed = borrowed;
        _release = release;
    }

    /// <summary>图像尺寸与布局。</summary>
    public ImageInfo Info { get; }

    /// <summary>首像素地址；Dispose后失效。</summary>
    public IntPtr Pointer { get; }

    /// <summary>行跨度（字节），等于<see cref="ImageInfo.Stride"/>，像素紧密排列无行填充。</summary>
    public int Stride => Info.Stride;

    /// <summary>像素总字节数。</summary>
    public int Length => Info.ByteLength;

    /// <summary>
    /// true表示直接借用了图像自身的内存（零拷贝）；false表示图像源不支持借用，已退回复制一份临时数据。
    /// </summary>
    public bool IsBorrowed { get; }

    /// <summary>结束借用。</summary>
    public void Dispose()
    {
        Interlocked.Exchange(ref _release, null)?.Invoke();
    }
}
