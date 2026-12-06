using System;
using System.Collections.Generic;
using System.Threading;
using DP.Vision.Algorithms;
#if HALCON_SDK
using HalconDotNet;
#endif

namespace DP.Vision.Halcon;

/// <summary>
/// HALCON 边缘线圆测量（<c>halcon.edges</c>）：sobel_dir → nonmax_suppression_dir → hysteresis_threshold 提取边缘点，
/// 再交给 <see cref="EdgeMeasurementResult.FromPoints"/> 按契约统一拟合。HALCON 的 Sobel 幅值带有自身的归一化系数，
/// 本实现在首次使用时用一张已知阶跃图量出该系数，把契约的 L1 阈值换算到 HALCON 幅值，不依赖版本文档里的常数。
/// </summary>
public sealed class HalconEdgeMeasurer : IEdgeMeasurer
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "halcon.edges";

    /// <inheritdoc/>
    public EdgeMeasurementResult Measure(ImageFrame frame, PixelBounds bounds, EdgeMeasurementOptions options, CancellationToken token = default, RegionGeometry? regionMask = null)
    {
        if (frame == null) throw new ArgumentNullException(nameof(frame));
        if (options == null) throw new ArgumentNullException(nameof(options));
        if (!bounds.Fits(frame.Image)) throw new ArgumentOutOfRangeException(nameof(bounds));
        VisionImage.RequireGray8(frame.Image, "边缘测量");
        InspectionMask.Validate(regionMask, frame.Image);
        token.ThrowIfCancellationRequested();
#if HALCON_SDK
        HalconMemoryPolicy.Apply();
        var info = frame.Image.Info;
        // 多取 1 像素，使范围边上的 3×3 Sobel 用到真实邻域，与整图计算一致。
        int left = Math.Max(0, bounds.X - 1), top = Math.Max(0, bounds.Y - 1);
        int right = Math.Min(info.Width, bounds.X + bounds.Width + 1), bottom = Math.Min(info.Height, bounds.Y + bounds.Height + 1);
        var crop = new PixelBounds(left, top, right - left, bottom - top);
        var pixels = HalconPixels.Gray8(frame.Image, crop, token);
        using var image = HalconPixels.Image(pixels, crop.Width, crop.Height);
        using var real = image.ConvertImageType("real");
        using var amplitude = real.SobelDir(out HImage direction, "sum_abs", 3);
        using (direction)
        {
            token.ThrowIfCancellationRequested();
            using var thin = amplitude.NonmaxSuppressionDir(direction, "nms");
            double scale = SobelScale.Value;
            using var edges = thin.HysteresisThreshold(new HTuple(options.LowThreshold * scale), new HTuple(options.HighThreshold * scale), (int)Math.Min(1000000L, (long)crop.Width * crop.Height));
            edges.GetRegionPoints(out HTuple rows, out HTuple columns);
            int[] r = rows.Length == 0 ? Array.Empty<int>() : rows.ToIArr(), c = columns.Length == 0 ? Array.Empty<int>() : columns.ToIArr();
            var points = new List<Coordinate2D>();
            for (int i = 0; i < r.Length; i++)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                int x = c[i] + crop.X, y = r[i] + crop.Y;
                if (x < bounds.X || y < bounds.Y || x >= bounds.X + bounds.Width || y >= bounds.Y + bounds.Height) continue;
                var center = new PointD(x + .5, y + .5);
                if (regionMask != null && !regionMask.Contains(center)) continue;
                if (points.Count == 1000000) throw new InvalidOperationException("Edge evidence budget exceeded.");
                points.Add(new Coordinate2D(center.X, center.Y));
            }

            return EdgeMeasurementResult.FromPoints(frame.FrameId, options.Model, points, options.MinimumPoints, token);
        }
#else
        throw HalconPixels.MissingSdk();
#endif
    }

#if HALCON_SDK
    /// <summary>HALCON sum_abs 幅值与契约 L1 幅值之比：对左 0 右 100 的竖直阶跃，契约 L1 在阶跃旁为 400。</summary>
    internal static readonly Lazy<double> SobelScale = new Lazy<double>(() =>
    {
        const int size = 7;
        var pixels = new byte[size * size];
        for (int y = 0; y < size; y++) for (int x = size / 2 + 1; x < size; x++) pixels[y * size + x] = 100;
        using var image = HalconPixels.Image(pixels, size, size);
        using var real = image.ConvertImageType("real");
        using var amplitude = real.SobelDir(out HImage direction, "sum_abs", 3);
        using (direction)
        {
            double measured = amplitude.GetGrayval(size / 2, size / 2).D;
            if (!(measured > 0)) throw new InvalidOperationException("HALCON sobel_dir returned no amplitude for the calibration step.");
            return measured / 400.0;
        }
    }, LazyThreadSafetyMode.ExecutionAndPublication);
#endif
}
