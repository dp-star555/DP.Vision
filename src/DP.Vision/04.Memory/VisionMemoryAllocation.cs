using System;

namespace DP.Vision;

/// <summary>一块仍未释放（或已判定泄漏）的像素存储的诊断记录。</summary>
public sealed class VisionMemoryAllocation
{
    internal VisionMemoryAllocation(long id, EPixelStorageKind kind, int bytes, DateTime createdUtc, string? allocationStack)
    {
        Id = id;
        Kind = kind;
        Bytes = bytes;
        CreatedUtc = createdUtc;
        AllocationStack = allocationStack;
    }

    /// <summary>进程内唯一编号。</summary>
    public long Id { get; }

    /// <summary>内存来源。</summary>
    public EPixelStorageKind Kind { get; }

    /// <summary>字节数。</summary>
    public int Bytes { get; }

    /// <summary>创建时间（UTC）。</summary>
    public DateTime CreatedUtc { get; }

    /// <summary>距创建的时长。</summary>
    public TimeSpan Age => DateTime.UtcNow - CreatedUtc;

    /// <summary>
    /// 创建时的调用栈；只有开启<see cref="VisionMemory.TrackAllocations"/>后创建的存储才有，
    /// 用于定位是哪个节点或控件没有释放。
    /// </summary>
    public string? AllocationStack { get; }

    /// <inheritdoc/>
    public override string ToString()
    {
        return $"#{Id} {Kind} {Bytes / 1048576.0:F1} MB, age {Age.TotalSeconds:F1} s";
    }
}
