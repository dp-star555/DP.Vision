using System;

namespace DP.Vision;

/// <summary>高度图转显示图像：伪彩色 Bgr24 交给现有二维画布显示，ROI、缩放、测量叠加都可以直接复用。</summary>
public static class HeightMapRendering
{
    /// <summary>
    /// 渲染为 Bgr24 图像，高度在 [low, high] 线性映射到调色板，无效点为 invalidColor。
    /// low/high 为空时取有效高度的 0.5%/99.5% 分位，避免个别飞点把色阶压扁。
    /// </summary>
    /// <param name="map">高度图。</param><param name="palette">调色板。</param><param name="low">色阶下限。</param><param name="high">色阶上限。</param>
    /// <param name="invalidColor">无效点颜色 0xRRGGBB，默认黑。</param><returns>调用方释放的图像。</returns>
    public static unsafe IImageSource ToColorImage(VisionHeightMap map, EHeightPalette palette = EHeightPalette.Jet, double? low = null, double? high = null, int invalidColor = 0)
    {
        if (map == null) throw new ArgumentNullException(nameof(map));
        var heights = map.RawHeights;
        double lo, hi;
        if (low.HasValue && high.HasValue) { lo = low.Value; hi = high.Value; }
        else { var (pl, ph) = Percentiles(heights, .005, .995); lo = low ?? pl; hi = high ?? ph; }
        if (!(hi > lo)) hi = lo + 1e-6;
        var table = HeightPalette.BuildBgrTable(palette);
        byte ib = (byte)invalidColor, ig = (byte)(invalidColor >> 8), ir = (byte)(invalidColor >> 16);
        var info = new ImageInfo(map.Width, map.Height, EPixelLayout.Bgr24);
        using var writer = VisionImage.CreateWriter(info, clear: false);
        byte* p = (byte*)writer.Pointer;
        double k = 255 / (hi - lo);
        for (int i = 0; i < heights.Length; i++, p += 3)
        {
            float z = heights[i];
            if (float.IsNaN(z) || float.IsInfinity(z)) { p[0] = ib; p[1] = ig; p[2] = ir; continue; }
            double v = (z - lo) * k; int q = v <= 0 ? 0 : v >= 255 ? 255 : (int)(v + .5);
            p[0] = table[q * 3]; p[1] = table[q * 3 + 1]; p[2] = table[q * 3 + 2];
        }
        return writer.Publish();
    }

    /// <summary>有效值的近似分位（直方图法，1024 桶），没有有效值时返回 (0,1)。</summary><param name="values">数值。</param><param name="lowFraction">下分位。</param><param name="highFraction">上分位。</param><returns>分位值。</returns>
    public static (double Low, double High) Percentiles(float[] values, double lowFraction, double highFraction)
    {
        if (values == null) throw new ArgumentNullException(nameof(values));
        return Percentiles(values, 0, 1, values.Length, lowFraction, highFraction);
    }

    /// <summary>按步长取值的分位（如 xyz 交错数组里的 Z：offset 2、stride 3），不复制数据。</summary>
    internal static (double Low, double High) Percentiles(float[] values, int offset, int stride, int count, double lowFraction, double highFraction)
    {
        double min = double.MaxValue, max = double.MinValue; long n = 0;
        for (int k = 0, i = offset; k < count; k++, i += stride) { float z = values[i]; if (z - z != 0) continue; n++; if (z < min) min = z; if (z > max) max = z; }
        if (n == 0) return (0, 1);
        if (max <= min) return (min, max);
        const int Bins = 1024;
        var hist = new long[Bins]; double scale = (Bins - 1) / (max - min);
        for (int k = 0, i = offset; k < count; k++, i += stride) { float z = values[i]; if (z - z != 0) continue; hist[(int)((z - min) * scale)]++; }
        double Find(double fraction)
        {
            long target = (long)Math.Floor(fraction * (n - 1)), seen = 0;
            for (int i = 0; i < Bins; i++) { seen += hist[i]; if (seen > target) return min + i / scale; }
            return max;
        }
        return (Find(lowFraction), Math.Min(max, Find(highFraction) + 1 / scale));
    }
}
