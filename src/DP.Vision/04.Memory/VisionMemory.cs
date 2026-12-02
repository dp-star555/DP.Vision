using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace DP.Vision;

/// <summary>
/// 图像内存的统计、缓冲池设置与泄漏诊断入口。
/// <para>
/// 规则只有一条：谁<see cref="IImageSource.Retain"/>谁<see cref="IDisposable.Dispose"/>。
/// 最后一个租约释放时像素内存立即回收（归还缓冲池或调用外部对象的释放方法）。
/// </para>
/// <para>判断是否泄漏的三种手段：</para>
/// <list type="number">
/// <item>周期性读取<see cref="GetSnapshot"/>：流程稳定运行时<see cref="VisionMemorySnapshot.LiveCount"/>和
/// <see cref="VisionMemorySnapshot.LiveBytes"/>应在固定范围内波动，只涨不跌就是有句柄未释放。</item>
/// <item>订阅<see cref="LeakDetected"/>或查看<see cref="VisionMemorySnapshot.LeakCount"/>：
/// 句柄未释放就被GC回收时会触发，正常程序应始终为0。</item>
/// <item>排查时开启<see cref="TrackAllocations"/>，用<see cref="GetLiveAllocations"/>列出存活过久的存储及其创建调用栈。</item>
/// </list>
/// </summary>
public static class VisionMemory
{
    private static readonly ConcurrentDictionary<long, VisionMemoryAllocation> Tracked =
        new ConcurrentDictionary<long, VisionMemoryAllocation>();

    private static readonly long[] LiveBytesByKind = new long[3];
    private static long _nextId;
    private static long _liveCount;
    private static long _leakCount;
    private static volatile bool _track;

    /// <summary>
    /// 句柄或像素借用未释放就被GC回收时触发（在GC终结器线程上，处理程序应尽快返回，异常会被忽略）。
    /// 泄漏的自有内存已被兜底回收，但这说明代码里少了一次Dispose。
    /// </summary>
    public static event EventHandler<VisionMemoryLeakEventArgs>? LeakDetected;

    /// <summary>
    /// 是否为之后新建的存储记录创建时间和调用栈。会增加每张图约数微秒的开销，建议只在排查泄漏时开启。
    /// 关闭时清空已有记录。
    /// </summary>
    public static bool TrackAllocations
    {
        get => _track;
        set
        {
            _track = value;
            if (!value)
            {
                Tracked.Clear();
            }
        }
    }

    /// <summary>共享非托管缓冲池最多保留的空闲字节数，默认512 MB；设小会立即释放多余的空闲块。</summary>
    public static long PoolIdleLimitBytes
    {
        get => PixelMemoryPool.Shared.IdleLimitBytes;
        set => PixelMemoryPool.Shared.IdleLimitBytes = value;
    }

    /// <summary>立即释放缓冲池中全部空闲块（不影响仍在使用的图像）。</summary>
    public static void TrimPool()
    {
        PixelMemoryPool.Shared.TrimTo(0);
    }

    /// <summary>取得当前统计。</summary>
    /// <returns>快照。</returns>
    public static VisionMemorySnapshot GetSnapshot()
    {
        var tracked = Tracked.Values.OrderBy(a => a.Id).ToArray();
        return new VisionMemorySnapshot(
            Interlocked.Read(ref _liveCount),
            Interlocked.Read(ref LiveBytesByKind[(int)EPixelStorageKind.Managed]),
            Interlocked.Read(ref LiveBytesByKind[(int)EPixelStorageKind.Pooled]),
            Interlocked.Read(ref LiveBytesByKind[(int)EPixelStorageKind.Foreign]),
            PixelMemoryPool.Shared.IdleBytes,
            PixelMemoryPool.Shared.AllocatedBytes,
            Interlocked.Read(ref _leakCount),
            tracked
        );
    }

    /// <summary>
    /// 列出存活时间不少于<paramref name="minimumAge"/>的存储（需先开启<see cref="TrackAllocations"/>）。
    /// 在节拍稳定的流程中，存活远超一个节拍的图像通常就是没有释放的那一份。
    /// </summary>
    /// <param name="minimumAge">最短存活时间。</param>
    /// <returns>按创建先后排列的记录。</returns>
    public static VisionMemoryAllocation[] GetLiveAllocations(TimeSpan minimumAge)
    {
        var now = DateTime.UtcNow;
        return Tracked.Values.Where(a => now - a.CreatedUtc >= minimumAge).OrderBy(a => a.Id).ToArray();
    }

    internal static long Register(PixelStorage storage)
    {
        long id = Interlocked.Increment(ref _nextId);
        Interlocked.Increment(ref _liveCount);
        Interlocked.Add(ref LiveBytesByKind[(int)storage.Kind], storage.Length);
        if (_track)
        {
            Tracked[id] = new VisionMemoryAllocation(
                id,
                storage.Kind,
                storage.Length,
                DateTime.UtcNow,
                new StackTrace(2, false).ToString()
            );
        }

        return id;
    }

    internal static void Unregister(PixelStorage storage)
    {
        Interlocked.Decrement(ref _liveCount);
        Interlocked.Add(ref LiveBytesByKind[(int)storage.Kind], -storage.Length);
        Tracked.TryRemove(storage.Id, out _);
    }

    internal static void ReportLeak(PixelStorage storage)
    {
        Interlocked.Increment(ref _leakCount);
        Interlocked.Decrement(ref _liveCount);
        Interlocked.Add(ref LiveBytesByKind[(int)storage.Kind], -storage.Length);
        if (!Tracked.TryRemove(storage.Id, out var allocation))
        {
            allocation = new VisionMemoryAllocation(storage.Id, storage.Kind, storage.Length, storage.CreatedUtc, null);
        }

        var handler = LeakDetected;
        if (handler == null)
        {
            return;
        }

        try
        {
            handler(null, new VisionMemoryLeakEventArgs(allocation));
        }
        catch
        {
            // 处理程序运行在终结器线程上，异常不能传播。
        }
    }
}
