using System;
using System.Threading;

namespace DP.Vision;

/// <summary>
/// 多个图像租约共享的底层像素存储：一块内存加上"最后一个租约释放时如何回收它"。
/// <para>
/// 计数从1开始；<see cref="Add"/>/<see cref="Release"/>成对出现，归零时调用<see cref="ReleaseCore"/>
/// （归还缓冲池、解除固定、调用外部对象的Dispose）。存储对象被GC回收时计数仍大于0，
/// 说明有句柄或借用未释放：终结器向<see cref="VisionMemory"/>报告泄漏，并尽量回收自有内存。
/// </para>
/// </summary>
internal abstract class PixelStorage
{
    private int _references = 1;

    /// <summary>登记存储并开始统计。</summary>
    /// <param name="length">像素字节数。</param>
    /// <param name="kind">内存来源。</param>
    protected PixelStorage(int length, EPixelStorageKind kind)
    {
        Length = length;
        Kind = kind;
        CreatedUtc = DateTime.UtcNow;
        Id = VisionMemory.Register(this);
    }

    /// <summary>像素字节数。</summary>
    internal int Length { get; }

    /// <summary>内存来源。</summary>
    internal EPixelStorageKind Kind { get; }

    /// <summary>创建时间（UTC）。</summary>
    internal DateTime CreatedUtc { get; }

    /// <summary>诊断用的进程内唯一编号。</summary>
    internal long Id { get; }

    /// <summary>增加一个租约。</summary>
    internal void Add()
    {
        // 多个独立句柄可能同时保留同一存储，普通自增不能保证计数正确。
        Interlocked.Increment(ref _references);
    }

    /// <summary>释放一个租约；最后一个租约释放时回收内存。</summary>
    internal void Release()
    {
        // 必须等所有使用者都放弃租约后才能回收，否则下一帧可能覆盖仍在读取的图像。
        if (Interlocked.Decrement(ref _references) != 0)
        {
            return;
        }

        GC.SuppressFinalize(this);
        VisionMemory.Unregister(this);
        ReleaseCore();
    }

    /// <summary>固定内存并返回首字节地址；必须与<see cref="Unpin"/>成对调用。</summary>
    /// <returns>首字节地址，在<see cref="Unpin"/>之前有效。</returns>
    internal abstract IntPtr Pin();

    /// <summary>解除一次<see cref="Pin"/>。</summary>
    internal abstract void Unpin();

    /// <summary>复制一段像素到托管数组。</summary>
    /// <param name="offset">源字节偏移。</param>
    /// <param name="destination">目标数组。</param>
    /// <param name="destinationOffset">目标偏移。</param>
    /// <param name="count">字节数。</param>
    internal abstract void CopyTo(int offset, byte[] destination, int destinationOffset, int count);

    /// <summary>从托管数组写入一段像素；只用于尚未发布的写入方。</summary>
    /// <param name="source">源数组。</param>
    /// <param name="sourceOffset">源偏移。</param>
    /// <param name="offset">目标字节偏移。</param>
    /// <param name="count">字节数。</param>
    internal abstract void CopyFrom(byte[] source, int sourceOffset, int offset, int count);

    /// <summary>计数归零后的正常回收。</summary>
    protected abstract void ReleaseCore();

    /// <summary>
    /// 泄漏时由终结器调用：只回收本存储自己拥有、可在终结器线程安全释放的资源。
    /// 不调用外部对象的释放回调，它们有各自的终结器。
    /// </summary>
    protected abstract void ReleaseLeaked();

    /// <summary>泄漏兜底：报告并回收。</summary>
    ~PixelStorage()
    {
        if (Volatile.Read(ref _references) <= 0)
        {
            return;
        }

        try
        {
            VisionMemory.ReportLeak(this);
            ReleaseLeaked();
        }
        catch
        {
            // 终结器线程不能抛出异常，否则进程直接终止。
        }
    }
}
