using System;
using System.Runtime.InteropServices;

namespace DP.Vision;

/// <summary>高度图高度数组的只读借用（行优先 float，Width×Height 个），算子零拷贝读取，用完 Dispose。</summary>
public sealed class HeightMapData : IDisposable
{
    private GCHandle _heights;
    internal HeightMapData(float[] heights) { _heights = GCHandle.Alloc(heights, GCHandleType.Pinned); }
    /// <summary>高度首地址。</summary>
    public IntPtr Heights => _heights.IsAllocated ? _heights.AddrOfPinnedObject() : throw new ObjectDisposedException(nameof(HeightMapData));
    /// <inheritdoc/>
    public void Dispose() { if (_heights.IsAllocated) _heights.Free(); }
}
