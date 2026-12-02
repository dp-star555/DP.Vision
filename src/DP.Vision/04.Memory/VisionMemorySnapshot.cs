using System.Collections.Generic;

namespace DP.Vision;

/// <summary>某一时刻的图像内存统计。</summary>
public sealed class VisionMemorySnapshot
{
    internal VisionMemorySnapshot(
        long liveCount,
        long managedBytes,
        long pooledBytes,
        long foreignBytes,
        long poolIdleBytes,
        long poolAllocatedBytes,
        long leakCount,
        IReadOnlyList<VisionMemoryAllocation> tracked
    )
    {
        LiveCount = liveCount;
        ManagedBytes = managedBytes;
        PooledBytes = pooledBytes;
        ForeignBytes = foreignBytes;
        PoolIdleBytes = poolIdleBytes;
        PoolAllocatedBytes = poolAllocatedBytes;
        LeakCount = leakCount;
        TrackedAllocations = tracked;
    }

    /// <summary>仍有租约的像素存储数量。一张图被多处Retain只算一个。</summary>
    public long LiveCount { get; }

    /// <summary>仍被使用的托管数组字节数。</summary>
    public long ManagedBytes { get; }

    /// <summary>从缓冲池租出、仍被使用的字节数。</summary>
    public long PooledBytes { get; }

    /// <summary>接管的外部原生内存（HALCON/OpenCV）字节数。</summary>
    public long ForeignBytes { get; }

    /// <summary>三类合计的在用字节数。</summary>
    public long LiveBytes => ManagedBytes + PooledBytes + ForeignBytes;

    /// <summary>缓冲池里空闲、等待复用的字节数。</summary>
    public long PoolIdleBytes { get; }

    /// <summary>缓冲池向系统申请且尚未释放的总字节数（租出 + 空闲）。</summary>
    public long PoolAllocatedBytes { get; }

    /// <summary>进程启动以来被GC发现未释放（泄漏）的存储数量。正常程序应始终为0。</summary>
    public long LeakCount { get; }

    /// <summary>
    /// 开启<see cref="VisionMemory.TrackAllocations"/>时，当前仍在用的存储明细（含创建调用栈），按创建先后排序；
    /// 未开启时为空。
    /// </summary>
    public IReadOnlyList<VisionMemoryAllocation> TrackedAllocations { get; }

    /// <inheritdoc/>
    public override string ToString()
    {
        return $"live {LiveCount} ({LiveBytes / 1048576.0:F1} MB: managed {ManagedBytes / 1048576.0:F1}, pooled {PooledBytes / 1048576.0:F1}, foreign {ForeignBytes / 1048576.0:F1}), pool idle {PoolIdleBytes / 1048576.0:F1} MB, leaks {LeakCount}";
    }
}
