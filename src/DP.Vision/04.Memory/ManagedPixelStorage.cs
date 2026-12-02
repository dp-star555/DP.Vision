using System;
using System.Runtime.InteropServices;

namespace DP.Vision;

/// <summary>
/// 托管数组存储。平时不固定，避免小数组钉住GC堆；借给原生引擎期间按引用计数固定。
/// </summary>
internal sealed class ManagedPixelStorage : PixelStorage
{
    private readonly object _pinGate = new object();
    private readonly Action<byte[]>? _release;
    private GCHandle _handle;
    private int _pins;

    /// <summary>接管已准备好的数组，不复制。</summary>
    /// <param name="bytes">发布后不得再通过其他可写引用修改的数组。</param>
    /// <param name="release">可选回收回调（例如归还<see cref="FrameBufferPool"/>）。</param>
    internal ManagedPixelStorage(byte[] bytes, Action<byte[]>? release)
        : base(bytes.Length, EPixelStorageKind.Managed)
    {
        Bytes = bytes;
        _release = release;
    }

    /// <summary>实际像素数组。</summary>
    internal byte[] Bytes { get; }

    /// <inheritdoc/>
    internal override IntPtr Pin()
    {
        lock (_pinGate)
        {
            if (_pins++ == 0)
            {
                _handle = GCHandle.Alloc(Bytes, GCHandleType.Pinned);
            }

            return _handle.AddrOfPinnedObject();
        }
    }

    /// <inheritdoc/>
    internal override void Unpin()
    {
        lock (_pinGate)
        {
            if (_pins == 0)
            {
                throw new InvalidOperationException("Unpin与Pin不成对。");
            }

            if (--_pins == 0)
            {
                _handle.Free();
            }
        }
    }

    /// <inheritdoc/>
    internal override void CopyTo(int offset, byte[] destination, int destinationOffset, int count)
    {
        Buffer.BlockCopy(Bytes, offset, destination, destinationOffset, count);
    }

    /// <inheritdoc/>
    internal override void CopyFrom(byte[] source, int sourceOffset, int offset, int count)
    {
        Buffer.BlockCopy(source, sourceOffset, Bytes, offset, count);
    }

    /// <inheritdoc/>
    protected override void ReleaseCore()
    {
        FreeHandle();
        _release?.Invoke(Bytes);
    }

    /// <inheritdoc/>
    protected override void ReleaseLeaked()
    {
        // 未释放的固定句柄会让数组永远无法回收，这里必须解除。
        FreeHandle();
    }

    private void FreeHandle()
    {
        lock (_pinGate)
        {
            if (_pins > 0)
            {
                _pins = 0;
                _handle.Free();
            }
        }
    }
}
