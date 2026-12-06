using System;
using System.Threading;
using DP.Vision.Algorithms;
#if HALCON_SDK
using HalconDotNet;
#endif

namespace DP.Vision.Halcon;

/// <summary>
/// HALCON 亚像素轮廓（<c>halcon.contours</c>）。与 OpenCV 实现的差异与处理：
/// <list type="bullet">
/// <item>HALCON 自带 <c>edges_sub_pix</c>（Canny/Deriche 等递归滤波 + 亚像素 XLD），但它的滤波器、幅值尺度和连接规则都与契约不同，
/// 结果在两引擎间不可比。这里与 <c>halcon.edges</c> 相同：sobel_dir(sum_abs) → nonmax_suppression_dir → hysteresis_threshold 得到契约定义的像素级边缘，
/// 阈值按实测的 Sobel 幅值系数换算；亚像素与连接交给 <see cref="SubPixelContours.Build"/>，两引擎得到同一种轮廓。</item>
/// <item>只在范围外扩 2 像素的子图上计算；HALCON 像素坐标为整数行列，换回范围内的标记数组。</item>
/// </list>
/// </summary>
public sealed class HalconContourExtractor : IContourExtractor
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "halcon.contours";

    /// <inheritdoc/>
    public ContourExtractionResult Extract(ImageFrame frame, PixelBounds bounds, ContourOptions options, RegionGeometry? mask = null, CancellationToken token = default)
    {
        SubPixelContours.Check(frame, bounds, options, mask);
        token.ThrowIfCancellationRequested();
#if HALCON_SDK
        HalconMemoryPolicy.Apply();
        var crop = SubPixelContours.Margin(bounds, frame.Image.Info);
        var pixels = HalconPixels.Gray8(frame.Image, crop, token);
        using var image = HalconPixels.Image(pixels, crop.Width, crop.Height);
        using var real = image.ConvertImageType("real");
        using var amplitude = real.SobelDir(out HImage direction, "sum_abs", 3);
        using (direction)
        {
            using var thin = amplitude.NonmaxSuppressionDir(direction, "nms");
            double scale = HalconEdgeMeasurer.SobelScale.Value;
            using var edges = thin.HysteresisThreshold(new HTuple(options.LowThreshold * scale), new HTuple(options.HighThreshold * scale),
                (int)Math.Min(1000000L, (long)crop.Width * crop.Height));
            edges.GetRegionPoints(out HTuple rows, out HTuple columns);
            int[] r = rows.Length == 0 ? Array.Empty<int>() : rows.ToIArr(), c = columns.Length == 0 ? Array.Empty<int>() : columns.ToIArr();
            var flags = new byte[bounds.Width * bounds.Height];
            for (int i = 0; i < r.Length; i++)
            {
                int x = c[i] + crop.X - bounds.X, y = r[i] + crop.Y - bounds.Y;
                if ((uint)x < (uint)bounds.Width && (uint)y < (uint)bounds.Height) flags[y * bounds.Width + x] = 1;
            }
            token.ThrowIfCancellationRequested();
            return SubPixelContours.Build(frame, bounds, flags, options.MinimumPoints, mask, token);
        }
#else
        throw HalconPixels.MissingSdk();
#endif
    }
}
