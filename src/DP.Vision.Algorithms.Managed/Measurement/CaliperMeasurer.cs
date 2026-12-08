using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>双线性带采样、中心差分、梯度极大值抛物线插值及确定性间距抑制。</summary>
public sealed class CaliperMeasurer : ICaliperMeasurer
{
    /// <inheritdoc/>
    public unsafe CaliperResult Measure(ImageFrame frame, CaliperOptions options, CancellationToken token = default)
    {
        if (frame == null) throw new ArgumentNullException(nameof(frame));
        if (options == null) throw new ArgumentNullException(nameof(options));
        token.ThrowIfCancellationRequested();
        var info = frame.Image.Info;
        VisionImage.RequireGray8(frame.Image, "亚像素卡尺");
        if ((long)info.Width * info.Height > 16777216) throw new ArgumentException("Caliper image budget exceeded.");
        double dx = options.End.X - options.Start.X, dy = options.End.Y - options.Start.Y, length = Math.Sqrt(dx * dx + dy * dy);
        dx /= length; dy /= length;
        foreach (var p in new[] { options.Start, options.End })
            foreach (int sign in new[] { -1, 1 })
            {
                double x = p.X - dy * options.HalfWidth * options.BandSampleStep * sign, y = p.Y + dx * options.HalfWidth * options.BandSampleStep * sign;
                if (x < .5 || y < .5 || x > info.Width - .5 || y > info.Height - .5) throw new ArgumentException("Caliper band extends outside sampleable pixel centers.");
            }
        // 借用原图内存直接采样，只读取卡尺带经过的像素，不复制整图。
        using var lease = frame.Image.AcquirePixels();
        byte* pixels = (byte*)lease.Pointer;
        int count = (int)Math.Ceiling(length) + 1; double step = length / (count - 1);
        var profile = new double[count]; var gradient = new double[count];
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            for (int b = -options.HalfWidth; b <= options.HalfWidth; b++)
                profile[i] += Sample(pixels, info.Width, info.Height, options.Start.X + dx * i * step - dy * b * options.BandSampleStep, options.Start.Y + dy * i * step + dx * b * options.BandSampleStep);
            profile[i] /= options.HalfWidth * 2 + 1;
        }
        for (int i = 1; i < count - 1; i++) gradient[i] = (profile[i + 1] - profile[i - 1]) / (2 * step);
        var candidates = new List<CaliperEdge>();
        for (int i = 2; i < count - 2; i++)
        {
            token.ThrowIfCancellationRequested();
            double g = gradient[i], strength = Math.Abs(g), left = Math.Abs(gradient[i - 1]), right = Math.Abs(gradient[i + 1]);
            if (strength < options.MinimumGradient || strength < left || strength <= right
                || options.Polarity == ECaliperPolarity.Rising && g <= 0 || options.Polarity == ECaliperPolarity.Falling && g >= 0) continue;
            double denominator = left - 2 * strength + right;
            double delta = Math.Abs(denominator) < 1e-12 ? 0 : Math.Max(-.5, Math.Min(.5, .5 * (left - right) / denominator));
            double distance = (i + delta) * step;
            candidates.Add(new CaliperEdge(new PointD(options.Start.X + dx * distance, options.Start.Y + dy * distance), distance, g));
        }
        // 距离索引限制抑制查询，避免对所有已选边缘逐个扫描。
        var selected = new SortedSet<double>(); var edges = new List<CaliperEdge>();
        foreach (var edge in candidates.OrderByDescending(e => Math.Abs(e.Gradient)).ThenBy(e => e.Distance))
        {
            token.ThrowIfCancellationRequested();
            if (selected.GetViewBetween(edge.Distance - options.MinimumSeparation, edge.Distance + options.MinimumSeparation)
                .Any(distance => Math.Abs(distance - edge.Distance) < options.MinimumSeparation)) continue;
            if (edges.Count >= 4096) throw new InvalidOperationException("Caliper evidence budget exceeded.");
            selected.Add(edge.Distance); edges.Add(edge);
        }
        return new CaliperResult(frame.FrameId, options, step, profile, edges.OrderBy(e => e.Distance));
    }

    private static unsafe double Sample(byte* pixels, int width, int height, double x, double y)
    {
        x = Math.Max(0, Math.Min(width - 1, x - .5)); y = Math.Max(0, Math.Min(height - 1, y - .5));
        int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y), nx = Math.Min(width - 1, ix + 1), ny = Math.Min(height - 1, iy + 1);
        double fx = x - ix, fy = y - iy;
        return (pixels[iy * width + ix] * (1 - fx) + pixels[iy * width + nx] * fx) * (1 - fy)
            + (pixels[ny * width + ix] * (1 - fx) + pixels[ny * width + nx] * fx) * fy;
    }
}
