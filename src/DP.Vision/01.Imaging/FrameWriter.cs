using System;

namespace DP.Vision;

/// <summary>
/// 独占写租约；Publish移交存储所有权后，当前句柄永久失去写权限。
/// <para>
/// 写入方式二选一：<see cref="Write"/>从托管数组复制；或取<see cref="Pointer"/>让原生代码
/// （相机SDK拷贝、OpenCV目标Mat）直接写入，写完<see cref="Publish"/>，全程不再额外复制。
/// </para>
/// </summary>
public sealed class FrameWriter : IDisposable
{
    private readonly object _gate = new object();
    private PixelStorage? _storage;
    private bool _published;
    private bool _pinned;
    private IntPtr _pointer;

    internal FrameWriter(ImageInfo info, PixelStorage storage)
    {
        Info = info;
        _storage = storage;
    }

    /// <summary>目标图像尺寸与布局。</summary>
    public ImageInfo Info { get; }

    /// <summary>行跨度（字节），像素紧密排列无行填充。</summary>
    public int Stride => Info.Stride;

    /// <summary>
    /// 可写内存首地址，供原生代码直接写入；在<see cref="Publish"/>或<see cref="Dispose"/>之前有效。
    /// 发布后不得再通过该地址写入。
    /// </summary>
    public IntPtr Pointer
    {
        get
        {
            lock (_gate)
            {
                var storage = Writable();
                if (!_pinned)
                {
                    _pointer = storage.Pin();
                    _pinned = true;
                }

                return _pointer;
            }
        }
    }

    /// <summary>将输入字节复制到当前独占槽位。</summary>
    /// <param name = "offset">槽位内的目标起始字节偏移。</param>
    /// <param name = "source">调用方拥有的源像素数组。</param>
    /// <param name = "sourceOffset">源数组起始字节偏移。</param>
    /// <param name = "count">复制字节数；源、目标范围都必须有效，发布后禁止写入。</param>
    public void Write(int offset, byte[] source, int sourceOffset, int count)
    {
        if (source == null)
        {
            throw new ArgumentNullException(nameof(source));
        }

        if (
            offset < 0
            || sourceOffset < 0
            || count < 0
            || (long)offset + count > Info.ByteLength
            || (long)sourceOffset + count > source.Length
        )
        {
            throw new ArgumentOutOfRangeException(nameof(count));
        }

        lock (_gate)
        {
            Writable().CopyFrom(source, sourceOffset, offset, count);
        }
    }

    /// <summary>不复制像素，将当前槽位移交为只读图像；只能成功调用一次。</summary>
    /// <returns>拥有该槽位的统一图像源，由调用方释放；显示和处理可内部Retain，最后一个租约结束后才回收。</returns>
    public IImageSource Publish()
    {
        lock (_gate)
        {
            var storage = Writable();
            // 先完成只读源的创建，再交出写句柄；创建失败时仍能由writer.Dispose归还槽位。
            var source = new MemoryImageSource(Info, storage);
            Unpin(storage);
            _storage = null;
            _published = true;
            return source;
        }
    }

    /// <summary>归还尚未发布的槽位；已发布图像有独立生命周期，不受此调用影响。</summary>
    public void Dispose()
    {
        PixelStorage? old;
        lock (_gate)
        {
            old = _storage;
            _storage = null;
            if (old != null)
            {
                Unpin(old);
            }
        }

        old?.Release();
    }

    private void Unpin(PixelStorage storage)
    {
        if (_pinned)
        {
            storage.Unpin();
            _pinned = false;
            _pointer = IntPtr.Zero;
        }
    }

    /// <summary>在锁内取得仍可写的槽位；已发布与已释放分别报告，避免把"已移交"误报为"已释放"。</summary>
    private PixelStorage Writable()
    {
        if (_published)
        {
            throw new InvalidOperationException("帧已发布为只读图像，不能再写入或重复发布。");
        }

        return _storage ?? throw new ObjectDisposedException(nameof(FrameWriter));
    }
}
