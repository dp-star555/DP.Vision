using System;
using System.Collections.Generic;
using System.Threading;
using DP.Vision.Algorithms;
using OpenCvSharp;

namespace DP.Vision.OpenCv;

/// <summary>OpenCV 颜色能力共用的换算。</summary>
internal static class CvColor
{
    /// <summary>
    /// 8 位 HSV：<c>COLOR_*2HSV_FULL</c> 的色相为每圈 256 级，与中立 <see cref="HsvLevels.HueLevels"/> 相同，无需换算。
    /// OpenCV 用 12 位定点表近似除法，S、H 个别像素可能与精确舍入差 1 级（中立契约允许）。Alpha 通道直接忽略。
    /// </summary>
    internal static ColorConversionCodes ToHsv(EPixelLayout layout) =>
        layout == EPixelLayout.Bgr24 || layout == EPixelLayout.Bgra32 ? ColorConversionCodes.BGR2HSV_FULL : ColorConversionCodes.RGB2HSV_FULL;

    /// <summary>通道在交错像素里的序号。</summary>
    internal static int Index(EPixelLayout layout, EColorChannel channel)
    {
        bool bgr = layout == EPixelLayout.Bgr24 || layout == EPixelLayout.Bgra32;
        return channel switch
        {
            EColorChannel.Red => bgr ? 2 : 0,
            EColorChannel.Green => 1,
            EColorChannel.Blue => bgr ? 0 : 2,
            _ => throw new ArgumentOutOfRangeException(nameof(channel))
        };
    }
}

/// <summary>
/// OpenCV 颜色通道（<c>opencv.color-channel</c>）。R/G/B 直接 <c>extractChannel</c> 写进输出缓冲（零中间图）；
/// H/S/V 按 128 行条带 <c>cvtColor</c> 到 HSV（临时图只有条带大小），再把所需通道直接取进输出缓冲的对应行。
/// </summary>
public sealed class OpenCvColorChannelExtractor : IColorChannelExtractor
{
    /// <inheritdoc/>
    public IImageSource Extract(IImageSource image, EColorChannel channel, CancellationToken token = default)
    {
        ColorChecks.Channel(image, channel);
        token.ThrowIfCancellationRequested();
        var info = image.Info;
        using var source = CvPixels.Borrow(image);
        using var target = CvPixels.Output(new ImageInfo(info.Width, info.Height, EPixelLayout.Gray8), out var writer);
        try
        {
            if (channel <= EColorChannel.Blue) Cv2.ExtractChannel(source, target, CvColor.Index(info.Layout, channel));
            else
            {
                // 按行条带：HSV 临时图只有条带大小（整幅 16MP 的 HSV 是 48 MB），取出的通道直接写进输出缓冲对应行。
                using var hsv = new Mat();
                for (int y0 = 0; y0 < info.Height; y0 += StripRows)
                {
                    token.ThrowIfCancellationRequested();
                    int rows = Math.Min(StripRows, info.Height - y0);
                    using var strip = new Mat(source, new Rect(0, y0, info.Width, rows));
                    using var output = new Mat(target, new Rect(0, y0, info.Width, rows));
                    Cv2.CvtColor(strip, hsv, CvColor.ToHsv(info.Layout));
                    Cv2.ExtractChannel(hsv, output, channel - EColorChannel.Hue);
                }
            }
        }
        catch
        {
            writer.Dispose();
            throw;
        }
        return CvPixels.Publish(writer, target);
    }

    /// <summary>条带行数。</summary>
    private const int StripRows = 128;
}

/// <summary>
/// OpenCV 颜色提取（<c>opencv.color-extract</c>）。只转换矩形范围：子矩阵 <c>cvtColor</c> 到 8 位 HSV，再一次 <c>inRange</c> 同时比较三个通道；
/// 跨 0° 的色相范围拆成两段 <c>inRange</c> 后按位或。区域直接从掩码 Mat 按行读出。
/// </summary>
public sealed class OpenCvColorExtractor : IColorExtractor
{
    /// <inheritdoc/>
    public RegionAnalysisResult Extract(ImageFrame frame, PixelBounds bounds, HsvRange range, RegionGeometry? mask = null, CancellationToken token = default)
    {
        ColorChecks.Extract(frame, bounds, range, mask);
        token.ThrowIfCancellationRequested();
        var info = frame.Image.Info;
        var hues = HsvLevels.Intervals(HsvLevels.HueTable(range, HsvLevels.HueLevels));
        var s = HsvLevels.Unit(range.SaturationMin, range.SaturationMax);
        var v = HsvLevels.Unit(range.ValueMin, range.ValueMax);
        RegionGeometry region;
        if (hues.Count == 0 || s.Low > s.High || v.Low > v.High || bounds.Width == 0 || bounds.Height == 0) region = new RegionGeometry(Array.Empty<RegionRun>());
        else
        {
            using var source = CvPixels.Borrow(frame.Image);
            using var hsv = new Mat(); using var selected = new Mat(); using var part = new Mat();
            var runs = new List<RegionRun>();
            // 按行条带转换+筛选：HSV 中间图只有条带大小、留在缓存里（整幅 5MP 的 HSV 是 15 MB，来回搬运占了大半时间）。逐像素运算，分条结果不变。
            for (int y0 = 0; y0 < bounds.Height; y0 += StripRows)
            {
                token.ThrowIfCancellationRequested();
                int rows = Math.Min(StripRows, bounds.Height - y0);
                using var roi = new Mat(source, new Rect(bounds.X, bounds.Y + y0, bounds.Width, rows));
                Cv2.CvtColor(roi, hsv, CvColor.ToHsv(info.Layout));
                // 跨 0° 时两段各一次 inRange 再按位或。实测（5MP）比三通道 LUT 标记后一次 inRange 快约一倍：LUT 不走 SIMD 的三通道路径。
                for (int i = 0; i < hues.Count; i++)
                {
                    var lower = new Scalar(hues[i].Low, s.Low, v.Low);
                    var upper = new Scalar(hues[i].High, s.High, v.High);
                    if (i == 0) Cv2.InRange(hsv, lower, upper, selected);
                    else
                    {
                        Cv2.InRange(hsv, lower, upper, part);
                        Cv2.BitwiseOr(selected, part, selected);
                    }
                }
                OpenCvRegionProcessor.ReadInto(runs, selected, bounds.X, bounds.Y + y0, token);
            }
            region = new RegionGeometry(runs);
        }
        if (mask != null) region = RegionAnalysisResult.Intersect(region, mask, token);
        return new RegionAnalysisResult(frame.FrameId, info.Width, info.Height, region);
    }

    /// <summary>条带行数：每条 HSV 中间图约 width×128×3B。</summary>
    private const int StripRows = 128;
}

/// <summary>
/// OpenCV 颜色统计（<c>opencv.color</c>）。<c>cv::mean</c> 在矩形子矩阵上按掩码求各通道均值（8 位输入按整数分块累加，结果与逐像素求和一致）；
/// 掩码由 Region 渲染成矩形大小的 Gray8。Gray8 输入按 R=G=B。
/// </summary>
public sealed class OpenCvColorAnalyzer : IColorAnalyzer
{
    /// <inheritdoc/>
    public ColorAnalysisResult Analyze(ImageFrame frame, PixelBounds bounds, CancellationToken token = default, RegionGeometry? regionMask = null)
    {
        if (frame == null) throw new ArgumentNullException(nameof(frame));
        if (!bounds.Fits(frame.Image)) throw new ArgumentOutOfRangeException(nameof(bounds));
        InspectionMask.Validate(regionMask, frame.Image);
        var info = frame.Image.Info;
        if (info.Layout == EPixelLayout.Gray16) throw new NotSupportedException("Gray16 is not an 8-bit RGB encoding.");
        token.ThrowIfCancellationRequested();
        using var source = CvPixels.Borrow(frame.Image);
        using var roi = new Mat(source, CvPixels.Rect(bounds));
        Scalar mean;
        long count;
        if (regionMask == null)
        {
            count = (long)bounds.Width * bounds.Height;
            mean = count == 0 ? default : Cv2.Mean(roi);
        }
        else
        {
            using var maskImage = InspectionMask.ToImage(regionMask, bounds, token);
            using var maskMat = CvPixels.Borrow(maskImage);
            count = Cv2.CountNonZero(maskMat);
            mean = count == 0 ? default : Cv2.Mean(roi, maskMat);
        }
        token.ThrowIfCancellationRequested();
        if (count == 0) throw new InvalidOperationException("Empty inspection mask has no color mean.");
        if (info.Layout == EPixelLayout.Gray8) return new ColorAnalysisResult(frame.FrameId, count, mean.Val0, mean.Val0, mean.Val0);
        int r = CvColor.Index(info.Layout, EColorChannel.Red), b = CvColor.Index(info.Layout, EColorChannel.Blue);
        return new ColorAnalysisResult(frame.FrameId, count, Clamp(mean[r]), Clamp(mean.Val1), Clamp(mean[b]));
    }

    private static double Clamp(double v) => Math.Max(0, Math.Min(255, v));
}
