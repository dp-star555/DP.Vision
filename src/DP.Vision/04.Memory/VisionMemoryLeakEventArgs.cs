using System;

namespace DP.Vision;

/// <summary>泄漏事件参数。</summary>
public sealed class VisionMemoryLeakEventArgs : EventArgs
{
    internal VisionMemoryLeakEventArgs(VisionMemoryAllocation allocation)
    {
        Allocation = allocation;
    }

    /// <summary>泄漏的存储；开启跟踪时带创建调用栈。</summary>
    public VisionMemoryAllocation Allocation { get; }
}
