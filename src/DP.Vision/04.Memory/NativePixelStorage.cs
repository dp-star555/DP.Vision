using System;
using System.Runtime.InteropServices;

namespace DP.Vision;

/// <summary>
/// 非托管内存存储：要么是共享缓冲池租来的块，要么是接管的外部原生内存（HALCON/OpenCV）。
/// 地址固定，借用时无需pin。
/// </summary>
internal sealed class NativePixelStorage : PixelStorage
{
    private readonly IntPtr _pointer;
    private readonly Action? _release;

    private NativePixelStorage(IntPtr pointer, int length, EPixelStorageKind kind, Action? release)
        : base(length, kind)
    {
        _pointer = pointer;
        _release = release;
    }

    /// <summary>从共享缓冲池租一块内存；内容未定义。</summary>
    /// <param name="length">字节数。</param>
    /// <returns>计数为1的新存储。</returns>
    internal static NativePixelStorage RentPooled(int length)
    {
        var pointer = PixelMemoryPool.Shared.Rent(length);
        try
        {
            return new NativePixelStorage(pointer, length, EPixelStorageKind.Pooled, null);
        }
        catch
        {
            PixelMemoryPool.Shared.Return(pointer, length);
            throw;
        }
    }

    /// <summary>接管外部原生内存；计数归零时调用<paramref name="release"/>。</summary>
    /// <param name="pointer">首字节地址，存储存续期间必须有效且不被改写。</param>
    /// <param name="length">字节数。</param>
    /// <param name="release">释放外部对象的方法，例如HImage.Dispose。</param>
    /// <returns>计数为1的新存储。</returns>
    internal static NativePixelStorage Adopt(IntPtr pointer, int length, Action release)
    {
        // 外部内存GC看不见：登记压力，否则托管侧很小而原生侧堆积时GC不会及时回收泄漏的句柄。
        GC.AddMemoryPressure(length);
        return new NativePixelStorage(pointer, length, EPixelStorageKind.Foreign, release);
    }

    /// <inheritdoc/>
    internal override IntPtr Pin()
    {
        return _pointer;
    }

    /// <inheritdoc/>
    internal override void Unpin() { }

    /// <inheritdoc/>
    internal override void CopyTo(int offset, byte[] destination, int destinationOffset, int count)
    {
        Marshal.Copy(_pointer + offset, destination, destinationOffset, count);
    }

    /// <inheritdoc/>
    internal override void CopyFrom(byte[] source, int sourceOffset, int offset, int count)
    {
        Marshal.Copy(source, sourceOffset, _pointer + offset, count);
    }

    /// <inheritdoc/>
    protected override void ReleaseCore()
    {
        if (Kind == EPixelStorageKind.Pooled)
        {
            PixelMemoryPool.Shared.Return(_pointer, Length);
            return;
        }

        GC.RemoveMemoryPressure(Length);
        _release!.Invoke();
    }

    /// <inheritdoc/>
    protected override void ReleaseLeaked()
    {
        if (Kind == EPixelStorageKind.Pooled)
        {
            // 终结器线程不回池，直接释放原始内存。
            PixelMemoryPool.Shared.FreeLeaked(_pointer, Length);
            return;
        }

        // 外部对象（HImage、Mat）有自己的终结器，这里不调用其释放方法，避免访问已终结的对象。
        GC.RemoveMemoryPressure(Length);
    }
}
