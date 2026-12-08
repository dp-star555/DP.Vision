using System;
using System.Threading;
using System.Threading.Tasks;

namespace DP.Vision.Algorithms;

/// <summary>
/// 托管截面轮廓（<c>managed.3d-profile</c>）：等距采样，双线性插值只用有效邻点（权重重新归一），
/// 带宽内的平行线取有效值平均；采样点多时分块并行，结果与线程数无关。
/// </summary>
public sealed class HeightProfiler : IHeightProfiler
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "managed.3d-profile";

    /// <inheritdoc/>
    public unsafe HeightProfile Extract(VisionHeightMap map, PointD start, PointD end, HeightProfileOptions? options = null, CancellationToken token = default)
    {
        if (map == null) throw new ArgumentNullException(nameof(map));
        options ??= new HeightProfileOptions();
        options.Validate();
                double dx = end.X - start.X, dy = end.Y - start.Y, length = Math.Sqrt(dx * dx + dy * dy);
        double ux = length > 0 ? dx / length : 1, uy = length > 0 ? dy / length : 0;
        long count = (long)Math.Floor(length / options.Step + 1e-9) + 1;
        if (count > options.MaxSamples) throw new ArgumentOutOfRangeException(nameof(options), "采样点超过上限，请加大采样间隔。");
        int n = (int)count, band = options.BandWidth;
        // 世界距离：像素方向按列/行间距缩放。
        double worldStep = options.Step * Math.Sqrt(ux * map.ScaleX * ux * map.ScaleX + uy * map.ScaleY * uy * map.ScaleY);
        var plane = options.Reference;
        var samples = new HeightProfileSample[n];
        using var lease = map.AcquireHeights();
        IntPtr heightsPtr = lease.Heights;
        int chunks = Math.Max(1, Math.Min(64, (int)((long)n * band / 32768)));
        Parallel.For(0, chunks, new ParallelOptions { CancellationToken = token }, chunk =>
        {
            float* all = (float*)heightsPtr;
            int from = (int)((long)n * chunk / chunks), to = (int)((long)n * (chunk + 1) / chunks);
            for (int i = from; i < to; i++)
            {
                double t = i * options.Step;
                double px = start.X + ux * t, py = start.Y + uy * t;
                double sum = 0; int valid = 0;
                for (int b = 0; b < band; b++)
                {
                    double off = b - (band - 1) / 2.0;
                    double h = Sample(map, all, px - uy * off - .5, py + ux * off - .5, plane);
                    if (!double.IsNaN(h)) { sum += h; valid++; }
                }
                samples[i] = new HeightProfileSample(i * worldStep, valid == 0 ? double.NaN : sum / valid, new PointD(px, py));
            }
        });
        return new HeightProfile(start, end, samples, plane != null, map.Unit);
    }

    /// <summary>格点坐标 (gx, gy) 处的高度：四邻点中有效者按双线性权重平均；全无效或越界为 NaN。</summary>
    private static unsafe double Sample(VisionHeightMap map, float* all, double gx, double gy, VisionPlane? plane)
    {
        int x0 = (int)Math.Floor(gx), y0 = (int)Math.Floor(gy);
        double fx = gx - x0, fy = gy - y0, sum = 0, weight = 0;
        for (int j = 0; j < 2; j++)
        {
            int y = y0 + j; if (y < 0 || y >= map.Height) continue;
            double wy = j == 0 ? 1 - fy : fy; if (wy <= 1e-12) continue;
            for (int i = 0; i < 2; i++)
            {
                int x = x0 + i; if (x < 0 || x >= map.Width) continue;
                double w = wy * (i == 0 ? 1 - fx : fx); if (w <= 1e-12) continue;
                float z = all[(long)y * map.Width + x];
                if (float.IsNaN(z) || float.IsInfinity(z)) continue;
                double h = plane == null ? z : plane.SignedDistance(map.OffsetX + x * map.ScaleX, map.OffsetY + y * map.ScaleY, z);
                sum += w * h; weight += w;
            }
        }
        return weight > 1e-9 ? sum / weight : double.NaN;
    }
}
