using System;
using DP.Vision.Algorithms;

namespace DP.Vision.Tools;

/// <summary>
/// 借用 Gray8 原图像素做双线性采样，不复制整图。采样点用原图像素边界坐标，越出像素中心范围时钳到边缘像素，
/// 与 <see cref="CaliperMeasurer"/> 的规则一致。
/// </summary>
internal sealed unsafe class GraySampler : IDisposable
{
    private readonly PixelLease _lease;
    private readonly byte* _pixels;
    private readonly int _stride;

    public GraySampler(ImageFrame frame)
    {
        if (frame == null) throw new ArgumentNullException(nameof(frame));
        VisionImage.RequireGray8(frame.Image, "卡尺");
        var info = frame.Image.Info;
        if ((long)info.Width * info.Height > 16777216) throw new ArgumentException("Caliper image budget exceeded.");
        Width = info.Width; Height = info.Height;
        _lease = frame.Image.AcquirePixels();
        _pixels = (byte*)_lease.Pointer;
        _stride = _lease.Stride;
    }

    public int Width { get; }
    public int Height { get; }

    /// <summary>点是否落在可采样的像素中心范围 [0.5, 尺寸−0.5] 内。</summary>
    public bool Inside(PointD p) => p.X >= .5 && p.Y >= .5 && p.X <= Width - .5 && p.Y <= Height - .5;

    public double Sample(double x, double y)
    {
        x = Math.Max(0, Math.Min(Width - 1, x - .5)); y = Math.Max(0, Math.Min(Height - 1, y - .5));
        int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y), nx = Math.Min(Width - 1, ix + 1), ny = Math.Min(Height - 1, iy + 1);
        double fx = x - ix, fy = y - iy;
        byte* row = _pixels + (long)iy * _stride, next = _pixels + (long)ny * _stride;
        return (row[ix] * (1 - fx) + row[nx] * fx) * (1 - fy) + (next[ix] * (1 - fx) + next[nx] * fx) * fy;
    }

    public void Dispose() => _lease.Dispose();
}
