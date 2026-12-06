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
/// HALCON 清晰度（<c>halcon.sharpness</c>）。只取统计矩形外扩 1 像素的子图并转 int2（byte 上做相关会把负值钳到 0），
/// 用 <c>convol_image</c> 的 3×3 自定义核算拉普拉斯和 Sobel Gx/Gy（HALCON 的 <c>laplace</c>/<c>sobel_amp</c> 输出类型和尺度与契约不同，不直接用）；
/// ΣL、ΣL² 由区域上的 <c>intensity</c> 均值与总体标准差还原；Gx²+Gy² 在实数图上求（float 精确到 2²⁴，最大值约 2.1×10⁶）。
/// 统计区域 = 内部矩形 ∩ 掩码，平移到子图坐标。
/// </summary>
public sealed class HalconSharpnessMeter : IImageSharpnessMeter
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "halcon.sharpness";

    /// <inheritdoc/>
    public SharpnessResult Measure(ImageFrame frame, PixelBounds bounds, RegionGeometry? mask = null, CancellationToken token = default)
    {
        ImageQualityChecks.Sharpness(frame, bounds, mask);
        token.ThrowIfCancellationRequested();
#if HALCON_SDK
        HalconMemoryPolicy.Apply();
        var info = frame.Image.Info;
        if (ImageQualityChecks.Interior(bounds, info.Width, info.Height) is not PixelBounds interior) return SharpnessResult.FromSums(frame.FrameId, 0, 0, 0, 0);
        var support = new PixelBounds(interior.X - 1, interior.Y - 1, interior.Width + 2, interior.Height + 2);
        using var region = Area(interior, support, mask);
        long count = region.Area.Length == 0 ? 0 : region.Area.L;
        if (count == 0) return SharpnessResult.FromSums(frame.FrameId, 0, 0, 0, 0);
        using var bytes = HalconPixels.Image(HalconPixels.Gray8(frame.Image, support, token), support.Width, support.Height);
        using var signed = bytes.ConvertImageType("int2");
        using var laplaceKernel = new HTuple(new[] { 3, 3, 1, 0, 1, 0, 1, -4, 1, 0, 1, 0 });
        using var sobelX = new HTuple(new[] { 3, 3, 1, -1, 0, 1, -2, 0, 2, -1, 0, 1 });
        using var sobelY = new HTuple(new[] { 3, 3, 1, -1, -2, -1, 0, 0, 0, 1, 2, 1 });
        using var margin = new HTuple("mirrored");
        using var lap = signed.ConvolImage(laplaceKernel, margin);
        using var gx = signed.ConvolImage(sobelX, margin);
        using var gy = signed.ConvolImage(sobelY, margin);
        token.ThrowIfCancellationRequested();
        double mean = region.Intensity(lap, out double deviation);
        double sum = mean * count, squares = (deviation * deviation + mean * mean) * count;
        using var gxr = gx.ConvertImageType("real");
        using var gyr = gy.ConvertImageType("real");
        using var gx2 = gxr.MultImage(gxr, 1.0, 0.0);
        using var gy2 = gyr.MultImage(gyr, 1.0, 0.0);
        using var g2 = gx2.AddImage(gy2, 1.0, 0.0);
        double gradient = region.Intensity(g2, out double _) * count;
        return SharpnessResult.FromSums(frame.FrameId, count, sum, squares, gradient);
#else
        throw HalconPixels.MissingSdk();
#endif
    }

#if HALCON_SDK
    /// <summary>内部矩形 ∩ 掩码，子图坐标。</summary>
    private static HRegion Area(PixelBounds interior, PixelBounds support, RegionGeometry? mask)
    {
        IEnumerable<RegionRun> runs = mask == null
            ? Enumerable.Range(interior.Y, interior.Height).Select(y => new RegionRun(y, interior.X, interior.X + interior.Width))
            : mask.Runs
                .Where(r => r.Row >= interior.Y && r.Row < interior.Y + interior.Height)
                .Select(r => (r.Row, Start: Math.Max(r.Start, interior.X), End: Math.Min(r.EndExclusive, interior.X + interior.Width)))
                .Where(r => r.End > r.Start)
                .Select(r => new RegionRun(r.Row, r.Start, r.End));
        return HalconPixels.Region(runs.Select(r => new RegionRun(r.Row - support.Y, r.Start - support.X, r.EndExclusive - support.X)));
    }
#endif
}

/// <summary>
/// HALCON 多帧平均（<c>halcon.average</c>）：各帧转实数后 <c>add_image</c> 累加（和 ≤ 255×64，float 精确），
/// 一次 <c>scale_image</c>(1/N, (⌊N/2⌋+0.5)/N)，再转 byte（HALCON 实数转 byte 截断）。真实商离下一个整数至少 1/N，0.5/N 余量远大于 float 误差，
/// 所以截断结果恰好是 floor((Σ+⌊N/2⌋)/N)。
/// </summary>
public sealed class HalconImageAverager : IImageAverager
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "halcon.average";

    /// <inheritdoc/>
    public IImageSource Average(IReadOnlyList<IImageSource> images, CancellationToken token = default)
    {
        ImageQualityChecks.Average(images);
        token.ThrowIfCancellationRequested();
#if HALCON_SDK
        HalconMemoryPolicy.Apply();
        int n = images.Count;
        HImage? sum = null;
        try
        {
            foreach (var image in images)
            {
                token.ThrowIfCancellationRequested();
                using var obj = HalconPixels.Object(image, token);
                using var bytes = new HImage(obj);
                var real = bytes.ConvertImageType("real");
                if (sum == null) { sum = real; continue; }
                using (real)
                {
                    var next = sum.AddImage(real, 1.0, 0.0);
                    sum.Dispose();
                    sum = next;
                }
            }
            using var scaled = sum!.ScaleImage(1.0 / n, (n / 2 + 0.5) / n);
            using var result = scaled.ConvertImageType("byte");
            return HalconPixels.Publish(result, token);
        }
        finally
        {
            sum?.Dispose();
        }
#else
        throw HalconPixels.MissingSdk();
#endif
    }
}
