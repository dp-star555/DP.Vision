using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using DP.Vision.Algorithms;
#if HALCON_SDK
using HalconDotNet;
#endif

namespace DP.Vision.Halcon;

/// <summary>
/// HALCON 颜色能力共用的取图与 HSV 量化说明。
/// <para>取图：<c>gen_image_interleaved</c> 直接从借用的交错像素指针生成三通道图（HALCON 内部复制一次），并用 StartRow/StartColumn 与输出宽高
/// 只取矩形范围，不先复制整幅图。像素行有填充时才先压紧复制。输出通道固定为 R、G、B，与输入是 BGR 还是 RGB 无关，Alpha 忽略。</para>
/// <para>HSV：<c>trans_from_rgb</c>(…, 'hsv') 对 byte 图输出 byte：色相把 [0, 2π) 映射到 0..255（<see cref="HueLevelsPerTurn"/> = 255 级每圈，
/// 中立规定是 256 级），饱和度 0..255，明度 = max(R,G,B)。所以：颜色提取直接按 HALCON 的级数换算色相上下限（<see cref="HsvLevels.HueTable"/>）；
/// 颜色通道输出前用一次 <c>lut_trans</c> 把色相换成中立的 256 级。两处换算最多差 1 级，在中立契约允许范围内。</para>
/// </summary>
internal static class HalconColor
{
    /// <summary>HALCON byte 色相每圈级数（0 与 255 都接近红色）。</summary>
    internal const int HueLevelsPerTurn = 255;

#if HALCON_SDK
    internal static string Format(EPixelLayout layout) => layout switch
    {
        EPixelLayout.Bgr24 => "bgr",
        EPixelLayout.Rgb24 => "rgb",
        EPixelLayout.Bgra32 => "bgrx",
        EPixelLayout.Rgba32 => "rgbx",
        _ => throw new NotSupportedException("HALCON彩色取图只接受8位彩色布局。")
    };

    /// <summary>借用彩色图的矩形范围生成三通道（R,G,B）byte 图像。</summary>
    internal static unsafe HImage Image(IImageSource source, PixelBounds crop, CancellationToken token)
    {
        var info = source.Info;
        string format = Format(info.Layout);
        int bpp = info.BytesPerPixel;
        token.ThrowIfCancellationRequested();
        using var lease = source.AcquirePixels();
        var image = new HImage();
        try
        {
            if (lease.Stride == info.Width * bpp)
            {
                image.GenImageInterleaved(lease.Pointer, format, info.Width, info.Height, -1, "byte", crop.Width, crop.Height, crop.Y, crop.X, -1, 0);
                return image;
            }
            int row = crop.Width * bpp;
            var compact = new byte[row * crop.Height];
            byte* pixels = (byte*)lease.Pointer;
            fixed (byte* target = compact)
            {
                for (int y = 0; y < crop.Height; y++)
                {
                    token.ThrowIfCancellationRequested();
                    Buffer.MemoryCopy(pixels + (long)(crop.Y + y) * lease.Stride + (long)crop.X * bpp, target + (long)y * row, row, row);
                }
                image.GenImageInterleaved((IntPtr)target, format, crop.Width, crop.Height, -1, "byte", crop.Width, crop.Height, 0, 0, -1, 0);
            }
            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    /// <summary>三通道 RGB 图转 byte HSV，返回色相，另两个通道经 out 返回。</summary>
    internal static HImage Hsv(HImage rgb, out HImage saturation, out HImage value)
    {
        using var red = rgb.Decompose3(out HImage green, out HImage blue);
        using (green)
        using (blue)
            return red.TransFromRgb(green, blue, out saturation, out value, "hsv");
    }

    /// <summary>HALCON 色相级换到中立 256 级的查找表：round(h·256/255) mod 256。</summary>
    internal static HTuple HueLut()
    {
        var lut = new int[256];
        for (int h = 0; h < 256; h++) lut[h] = (int)Math.Round(h * (double)HsvLevels.HueLevels / HueLevelsPerTurn, MidpointRounding.AwayFromZero) % HsvLevels.HueLevels;
        return new HTuple(lut);
    }
#endif
}

/// <summary>
/// HALCON 颜色通道（<c>halcon.color-channel</c>）。R/G/B：<c>decompose3</c> 后直接发布；明度：两次 <c>max_image</c>（与 max(R,G,B) 逐像素相同）；
/// 色相、饱和度：<c>trans_from_rgb</c> 'hsv'，色相再经 <c>lut_trans</c> 换成中立 256 级（见 <see cref="HalconColor"/>）。
/// </summary>
public sealed class HalconColorChannelExtractor : IColorChannelExtractor
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "halcon.color-channel";

    /// <inheritdoc/>
    public IImageSource Extract(IImageSource image, EColorChannel channel, CancellationToken token = default)
    {
        ColorChecks.Channel(image, channel);
        token.ThrowIfCancellationRequested();
#if HALCON_SDK
        HalconMemoryPolicy.Apply();
        var info = image.Info;
        using var rgb = HalconColor.Image(image, new PixelBounds(0, 0, info.Width, info.Height), token);
        using var red = rgb.Decompose3(out HImage green, out HImage blue);
        using (green)
        using (blue)
        {
            token.ThrowIfCancellationRequested();
            switch (channel)
            {
                case EColorChannel.Red: return HalconPixels.Publish(red, token);
                case EColorChannel.Green: return HalconPixels.Publish(green, token);
                case EColorChannel.Blue: return HalconPixels.Publish(blue, token);
                case EColorChannel.Value:
                {
                    using var rg = red.MaxImage(green);
                    using var max = rg.MaxImage(blue);
                    return HalconPixels.Publish(max, token);
                }
            }
            using var hue = red.TransFromRgb(green, blue, out HImage saturation, out HImage value, "hsv");
            using (saturation)
            using (value)
            {
                if (channel == EColorChannel.Saturation) return HalconPixels.Publish(saturation, token);
                using var lut = HalconColor.HueLut();
                using var neutral = hue.LutTrans(lut);
                return HalconPixels.Publish(neutral, token);
            }
        }
#else
        throw HalconPixels.MissingSdk();
#endif
    }
}

/// <summary>
/// HALCON 颜色提取（<c>halcon.color-extract</c>）。只取矩形范围转 HSV；先 <c>threshold</c> 明度，再在其结果上 <c>reduce_domain</c> 依次阈值饱和度与色相，
/// 后两步只处理已选中的像素。跨 0° 的色相范围用 <c>threshold</c> 的多区间参数一次完成。色相上下限按 HALCON 的 255 级换算（见 <see cref="HalconColor"/>）。
/// </summary>
public sealed class HalconColorExtractor : IColorExtractor
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "halcon.color-extract";

    /// <inheritdoc/>
    public RegionAnalysisResult Extract(ImageFrame frame, PixelBounds bounds, HsvRange range, RegionGeometry? mask = null, CancellationToken token = default)
    {
        ColorChecks.Extract(frame, bounds, range, mask);
        token.ThrowIfCancellationRequested();
#if HALCON_SDK
        HalconMemoryPolicy.Apply();
        var info = frame.Image.Info;
        var hues = HsvLevels.Intervals(HsvLevels.HueTable(range, HalconColor.HueLevelsPerTurn));
        var s = HsvLevels.Unit(range.SaturationMin, range.SaturationMax);
        var v = HsvLevels.Unit(range.ValueMin, range.ValueMax);
        RegionGeometry region;
        if (hues.Count == 0 || s.Low > s.High || v.Low > v.High || bounds.Width == 0 || bounds.Height == 0) region = new RegionGeometry(Array.Empty<RegionRun>());
        else
        {
            using var rgb = HalconColor.Image(frame.Image, bounds, token);
            using var hue = HalconColor.Hsv(rgb, out HImage saturation, out HImage value);
            using (saturation)
            using (value)
            {
                token.ThrowIfCancellationRequested();
                using var byValue = value.Threshold((double)v.Low, v.High);
                using var saturationIn = saturation.ReduceDomain(byValue);
                using var bySaturation = saturationIn.Threshold((double)s.Low, s.High);
                using var hueIn = hue.ReduceDomain(bySaturation);
                using var lows = new HTuple(hues.Select(h => (double)h.Low).ToArray());
                using var highs = new HTuple(hues.Select(h => (double)h.High).ToArray());
                using var selected = hueIn.Threshold(lows, highs);
                token.ThrowIfCancellationRequested();
                region = HalconPixels.Runs(selected, bounds.X, bounds.Y, token);
            }
        }
        if (mask != null) region = RegionAnalysisResult.Intersect(region, mask, token);
        return new RegionAnalysisResult(frame.FrameId, info.Width, info.Height, region);
#else
        throw HalconPixels.MissingSdk();
#endif
    }
}

/// <summary>
/// HALCON 颜色统计（<c>halcon.color</c>）：矩形范围取图后，在（矩形 ∩ 掩码）区域上对每个通道 <c>intensity</c> 求均值，像素数取区域面积。
/// Gray8 按 R=G=B。
/// </summary>
public sealed class HalconColorAnalyzer : IColorAnalyzer
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "halcon.color";

    /// <inheritdoc/>
    public ColorAnalysisResult Analyze(ImageFrame frame, PixelBounds bounds, CancellationToken token = default, RegionGeometry? regionMask = null)
    {
        if (frame == null) throw new ArgumentNullException(nameof(frame));
        if (!bounds.Fits(frame.Image)) throw new ArgumentOutOfRangeException(nameof(bounds));
        InspectionMask.Validate(regionMask, frame.Image);
        var info = frame.Image.Info;
        if (info.Layout == EPixelLayout.Gray16) throw new NotSupportedException("Gray16 is not an 8-bit RGB encoding.");
        token.ThrowIfCancellationRequested();
#if HALCON_SDK
        HalconMemoryPolicy.Apply();
        if (bounds.Width == 0 || bounds.Height == 0) throw new InvalidOperationException("Empty inspection mask has no color mean.");
        using var area = Area(bounds, regionMask);
        long count = area.Area.Length == 0 ? 0 : area.Area.I;
        if (count == 0) throw new InvalidOperationException("Empty inspection mask has no color mean.");
        if (info.Layout == EPixelLayout.Gray8)
        {
            using var gray = HalconPixels.Image(HalconPixels.Gray8(frame.Image, bounds, token), bounds.Width, bounds.Height);
            double mean = area.Intensity(gray, out double _);
            return new ColorAnalysisResult(frame.FrameId, count, mean, mean, mean);
        }
        using var rgb = HalconColor.Image(frame.Image, bounds, token);
        using var red = rgb.Decompose3(out HImage green, out HImage blue);
        using (green)
        using (blue)
        {
            token.ThrowIfCancellationRequested();
            double r = area.Intensity(red, out double _), g = area.Intensity(green, out double _), b = area.Intensity(blue, out double _);
            return new ColorAnalysisResult(frame.FrameId, count, Clamp(r), Clamp(g), Clamp(b));
        }
#else
        throw HalconPixels.MissingSdk();
#endif
    }

#if HALCON_SDK
    /// <summary>矩形局部坐标下的统计区域。</summary>
    private static HRegion Area(PixelBounds bounds, RegionGeometry? mask)
    {
        if (mask == null)
        {
            var rectangle = new HRegion();
            rectangle.GenRectangle1(0.0, 0.0, bounds.Height - 1.0, bounds.Width - 1.0);
            return rectangle;
        }
        var runs = mask.Runs
            .Where(r => r.Row >= bounds.Y && r.Row < bounds.Y + bounds.Height)
            .Select(r => (Row: r.Row - bounds.Y, Start: Math.Max(r.Start, bounds.X) - bounds.X, End: Math.Min(r.EndExclusive, bounds.X + bounds.Width) - bounds.X))
            .Where(r => r.End > r.Start)
            .Select(r => new RegionRun(r.Row, r.Start, r.End));
        return HalconPixels.Region(runs);
    }
#endif

    private static double Clamp(double v) => Math.Max(0, Math.Min(255, v));
}
