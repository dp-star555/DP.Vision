using System;
using System.IO;

namespace DP.Vision;

/// <summary>读点云文件时逐点累积坐标与可选属性，最后一次性交给 <see cref="VisionPointCloud.Adopt"/>。</summary>
internal sealed class PointBuffer
{
    private float[] _xyz, _intensity, _normal; private byte[] _rgb;
    private readonly bool _hasIntensity, _hasNormal, _hasColor;

    public PointBuffer(long expected, bool intensity, bool normal, bool color)
    {
        if (expected < 0 || expected > VisionPointCloud.MaxPoints) throw new InvalidDataException("点数超出上限：" + expected);
        int capacity = (int)Math.Max(16, expected);
        _hasIntensity = intensity; _hasNormal = normal; _hasColor = color;
        _xyz = new float[capacity * 3];
        _intensity = intensity ? new float[capacity] : Array.Empty<float>();
        _normal = normal ? new float[capacity * 3] : Array.Empty<float>();
        _rgb = color ? new byte[capacity * 3] : Array.Empty<byte>();
    }

    public int Count { get; private set; }

    public void Add(float x, float y, float z, float intensity, float nx, float ny, float nz, byte r, byte g, byte b)
    {
        if (Count * 3 == _xyz.Length) Grow();
        int i = Count * 3;
        _xyz[i] = x; _xyz[i + 1] = y; _xyz[i + 2] = z;
        if (_hasIntensity) _intensity[Count] = intensity;
        if (_hasNormal) { _normal[i] = nx; _normal[i + 1] = ny; _normal[i + 2] = nz; }
        if (_hasColor) { _rgb[i] = r; _rgb[i + 1] = g; _rgb[i + 2] = b; }
        Count++;
    }

    private void Grow()
    {
        long capacity = Math.Min((long)VisionPointCloud.MaxPoints, (long)(_xyz.Length / 3) * 2);
        if (capacity * 3 <= _xyz.Length) throw new InvalidDataException("点数超出上限。");
        Array.Resize(ref _xyz, (int)capacity * 3);
        if (_hasIntensity) Array.Resize(ref _intensity, (int)capacity);
        if (_hasNormal) Array.Resize(ref _normal, (int)capacity * 3);
        if (_hasColor) Array.Resize(ref _rgb, (int)capacity * 3);
    }

    public VisionPointCloud Build(int width, int height, string unit)
    {
        if (width > 0 && (long)width * height != Count) { width = 0; height = 0; }
        int n = Count;
        float[] Trim(float[] a, int len) { if (a.Length != len) Array.Resize(ref a, len); return a; }
        byte[] TrimB(byte[] a, int len) { if (a.Length != len) Array.Resize(ref a, len); return a; }
        return VisionPointCloud.Adopt(Trim(_xyz, n * 3), width, height,
            _hasIntensity ? Trim(_intensity, n) : null, _hasNormal ? Trim(_normal, n * 3) : null, _hasColor ? TrimB(_rgb, n * 3) : null, unit);
    }
}
