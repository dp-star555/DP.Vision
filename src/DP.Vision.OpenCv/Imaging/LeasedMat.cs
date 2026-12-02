using System;
using System.Threading;
using OpenCvSharp;

namespace DP.Vision.OpenCv;

/// <summary>
/// 指向中立图像内存的只读Mat：持有像素借用，Dispose（或被终结）时结束借用。
/// 中立图像在节点与显示之间共享且不可变，<b>不得写入本Mat或其子区域</b>。
/// Debug构建在Dispose时校验内容未被改写，用测试兜底发现违规写入。
/// </summary>
internal sealed class LeasedMat : Mat
{
    private PixelLease? _lease;
#if DEBUG
    private readonly ulong _hash;
#endif

    internal LeasedMat(PixelLease lease, MatType type)
        : this(lease, Mat.FromPixelData(lease.Info.Height, lease.Info.Width, type, lease.Pointer, lease.Stride)) { }

    /// <summary>复制原生头（共享外部像素，不拥有内存），随即释放临时头。</summary>
    private LeasedMat(PixelLease lease, Mat header)
        : base(header)
    {
        header.Dispose();
        _lease = lease;
#if DEBUG
        _hash = Hash(lease);
#endif
    }

    /// <inheritdoc/>
    protected override void DisposeManaged()
    {
#if DEBUG
        var lease = _lease;
        if (lease != null && Hash(lease) != _hash)
        {
            throw new InvalidOperationException("借用的中立图像像素被改写：OpenCV实现不得写入CvPixels.Gray/Mat/Borrow返回的Mat。");
        }
#endif
        base.DisposeManaged();
    }

    /// <inheritdoc/>
    protected override void DisposeUnmanaged()
    {
        base.DisposeUnmanaged();
        Interlocked.Exchange(ref _lease, null)?.Dispose();
    }

#if DEBUG
    private static unsafe ulong Hash(PixelLease lease)
    {
        byte* p = (byte*)lease.Pointer;
        long n = lease.Length, i = 0;
        ulong h = 1469598103934665603UL;
        for (; i + 8 <= n; i += 8) h = (h ^ *(ulong*)(p + i)) * 1099511628211UL;
        for (; i < n; i++) h = (h ^ p[i]) * 1099511628211UL;
        return h;
    }
#endif
}
