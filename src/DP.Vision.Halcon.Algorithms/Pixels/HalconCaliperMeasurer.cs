using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using DP.Vision.Algorithms;
#if HALCON_SDK
using HalconDotNet;
#endif

namespace DP.Vision.Halcon;

/// <summary>
/// HALCON 卡尺（<c>halcon.caliper</c>）：gen_measure_rectangle2 + measure_projection + measure_pos。
/// 测量矩形沿 Start→End，长半轴为长度一半、短半轴为 HalfWidth×BandSampleStep；边缘位置由 HALCON 亚像素给出，
/// 再按契约换回像素边界坐标、按 Start→End 投影求距离、按最小间距保留梯度最强者并按距离排序。
/// 只复制卡尺带外接矩形附近的像素，不复制整图。
/// </summary>
public sealed class HalconCaliperMeasurer : ICaliperMeasurer
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "halcon.caliper";

    /// <summary>measure_pos 的高斯平滑 sigma，取 HALCON 允许的最小值，尽量接近契约的无平滑剖面。</summary>
    private const double Sigma = .4;

    /// <inheritdoc/>
    public CaliperResult Measure(ImageFrame frame, CaliperOptions options, CancellationToken token = default)
    {
        if (frame == null) throw new ArgumentNullException(nameof(frame));
        if (options == null) throw new ArgumentNullException(nameof(options));
        token.ThrowIfCancellationRequested();
        var info = frame.Image.Info;
        VisionImage.RequireGray8(frame.Image, "亚像素卡尺");
        if ((long)info.Width * info.Height > HalconPixels.PixelBudget) throw new ArgumentException("Caliper image budget exceeded.");
        double dx = options.End.X - options.Start.X, dy = options.End.Y - options.Start.Y, length = Math.Sqrt(dx * dx + dy * dy);
        dx /= length; dy /= length;
        double half = options.HalfWidth * options.BandSampleStep;
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var p in new[] { options.Start, options.End })
            foreach (int sign in new[] { -1, 1 })
            {
                double x = p.X - dy * half * sign, y = p.Y + dx * half * sign;
                if (x < .5 || y < .5 || x > info.Width - .5 || y > info.Height - .5) throw new ArgumentException("Caliper band extends outside sampleable pixel centers.");
                minX = Math.Min(minX, x); minY = Math.Min(minY, y); maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y);
            }
#if HALCON_SDK
        HalconMemoryPolicy.Apply();
        // 外接矩形再留 3 像素，覆盖双线性插值与 sigma 平滑用到的邻域。
        int left = Math.Max(0, (int)Math.Floor(minX) - 3), top = Math.Max(0, (int)Math.Floor(minY) - 3);
        int right = Math.Min(info.Width, (int)Math.Ceiling(maxX) + 3), bottom = Math.Min(info.Height, (int)Math.Ceiling(maxY) + 3);
        var crop = new PixelBounds(left, top, right - left, bottom - top);
        var pixels = HalconPixels.Gray8(frame.Image, crop, token);
        using var image = HalconPixels.Image(pixels, crop.Width, crop.Height);
        double centerX = (options.Start.X + options.End.X) / 2 - .5 - crop.X, centerY = (options.Start.Y + options.End.Y) / 2 - .5 - crop.Y;
        // HALCON 角度逆时针为正（行向下），契约顺时针为正，所以取 −dy。
        double phi = Math.Atan2(-dy, dx);
        using var measure = new HMeasure();
        measure.GenMeasureRectangle2(centerY, centerX, phi, length / 2, half, crop.Width, crop.Height, "bilinear");
        token.ThrowIfCancellationRequested();
        var profile = measure.MeasureProjection(image).ToDArr();
        if (profile.Length < 2) throw new InvalidOperationException("HALCON returned a degenerate caliper profile.");
        double step = length / (profile.Length - 1);
        string transition = options.Polarity switch { ECaliperPolarity.Rising => "positive", ECaliperPolarity.Falling => "negative", _ => "all" };
        measure.MeasurePos(image, Sigma, options.MinimumGradient, transition, "all", out HTuple rows, out HTuple columns, out HTuple amplitudes, out _);
        double[] r = rows.Length == 0 ? Array.Empty<double>() : rows.ToDArr(), c = columns.Length == 0 ? Array.Empty<double>() : columns.ToDArr(), a = amplitudes.Length == 0 ? Array.Empty<double>() : amplitudes.ToDArr();
        var candidates = new List<CaliperEdge>(r.Length);
        for (int i = 0; i < r.Length; i++)
        {
            var position = new PointD(c[i] + .5 + crop.X, r[i] + .5 + crop.Y);
            double distance = (position.X - options.Start.X) * dx + (position.Y - options.Start.Y) * dy;
            candidates.Add(new CaliperEdge(position, distance, a[i]));
        }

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
#else
        throw HalconPixels.MissingSdk();
#endif
    }
}
