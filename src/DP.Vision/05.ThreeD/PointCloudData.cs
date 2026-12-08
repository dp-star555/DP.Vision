using System;
using System.Runtime.InteropServices;

namespace DP.Vision;

/// <summary>
/// 点云数据的只读借用（与图像的 <see cref="PixelLease"/> 同一思路）：固定内部数组并给出指针，算子零拷贝读取，用完 Dispose。
/// 借出的内存只读；写入会破坏点云的不可变约定。引擎实现大点云时用它代替 <see cref="VisionPointCloud.ToPositionArray"/>，
/// 省掉每次整份复制（500 万点约 60 MB）。
/// </summary>
public sealed class PointCloudData : IDisposable
{
    private GCHandle _positions, _intensities, _normals, _colors;

    internal PointCloudData(float[] positions, float[]? intensities, float[]? normals, byte[]? colors, int count)
    {
        Count = count;
        _positions = GCHandle.Alloc(positions, GCHandleType.Pinned);
        if (intensities != null) _intensities = GCHandle.Alloc(intensities, GCHandleType.Pinned);
        if (normals != null) _normals = GCHandle.Alloc(normals, GCHandleType.Pinned);
        if (colors != null) _colors = GCHandle.Alloc(colors, GCHandleType.Pinned);
    }

    /// <summary>点数。</summary>
    public int Count { get; }
    /// <summary>x,y,z 交错 float，3×Count 个。</summary>
    public IntPtr Positions => Address(_positions);
    /// <summary>强度 float，Count 个；没有时为 Zero。</summary>
    public IntPtr Intensities => Address(_intensities);
    /// <summary>法向 float 交错，3×Count 个；没有时为 Zero。</summary>
    public IntPtr Normals => Address(_normals);
    /// <summary>颜色 R,G,B 字节，3×Count 个；没有时为 Zero。</summary>
    public IntPtr Colors => Address(_colors);

    private IntPtr Address(GCHandle handle)
    {
        if (!_positions.IsAllocated) throw new ObjectDisposedException(nameof(PointCloudData));
        return handle.IsAllocated ? handle.AddrOfPinnedObject() : IntPtr.Zero;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_positions.IsAllocated) _positions.Free();
        if (_intensities.IsAllocated) _intensities.Free();
        if (_normals.IsAllocated) _normals.Free();
        if (_colors.IsAllocated) _colors.Free();
    }
}
