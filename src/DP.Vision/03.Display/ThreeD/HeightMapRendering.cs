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
        if (low.HasValue && !IsFinite(low.Value) || high.HasValue && !IsFinite(high.Value)) throw new ArgumentOutOfRangeException(nameof(low), "色阶上下限必须是有限数。");
        var heights = map.RawHeights;
        double lo, hi;
        if (low.HasValue && high.HasValue) { lo = low.Value; hi = high.Value; }
        else { var (pl, ph) = Percentiles(heights, .005, .995); lo = low ?? pl; hi = high ?? ph; }
        if (!(hi > lo)) hi = lo + 1e-6;
        var table = HeightPalette.BuildBgrTable(palette);
        byte ib = (byte)invalidColor, ig = (byte)(invalidColor >> 8), ir = (byte)(invalidColor >> 16);
        var info = new ImageInfo(map.Width, map.Height, EPixelLayout.Bgr24);
        using var writer = VisionImage.CreateWriter(info, clear: false);
        IntPtr basePtr = writer.Pointer;
        double k = 255 / (hi - lo);
        Chunks.For(heights.Length, (_, s, e) =>
        {
            byte* p = (byte*)basePtr + s * 3;
            for (long i = s; i < e; i++, p += 3)
            {
                float z = heights[i];
                if (z - z != 0) { p[0] = ib; p[1] = ig; p[2] = ir; continue; }
                int q = Quantize((z - lo) * k);
                p[0] = table[q * 3]; p[1] = table[q * 3 + 1]; p[2] = table[q * 3 + 2];
            }
        });
        return writer.Publish();
    }

    /// <summary>色阶量化到 0..255；NaN（例如上下限差小到倍数溢出）记为 0，不会越界。</summary>
    internal static int Quantize(double v) => v > 0 ? (v < 255 ? (int)(v + .5) : 255) : 0;

    private static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);

    /// <summary>有效值的近似分位（直方图法，1024 桶），没有有效值时返回 (0,1)。</summary><param name="values">数值。</param><param name="lowFraction">下分位。</param><param name="highFraction">上分位。</param><returns>分位值。</returns>
    public static (double Low, double High) Percentiles(float[] values, double lowFraction, double highFraction)
    {
        if (values == null) throw new ArgumentNullException(nameof(values));
        return Percentiles(values, 0, 1, values.Length, lowFraction, highFraction);
    }

    /// <summary>按步长取值的分位（如 xyz 交错数组里的 Z：offset 2、stride 3），不复制数据。</summary>
    internal static (double Low, double High) Percentiles(float[] values, int offset, int stride, int count, double lowFraction, double highFraction)
    {
        // 分块并行：先求各块极值与个数，再各块建直方图后按序相加（整数计数，结果与串行相同）。
        int chunks = Chunks.Count(count);
        var lows = new float[Math.Max(1, chunks)]; var highs = new float[lows.Length]; var counts = new long[lows.Length];
        Chunks.For(count, (c, s, e) =>
        {
            float a = float.MaxValue, b = float.MinValue; long m = 0;
            for (long k = s, i = offset + s * stride; k < e; k++, i += stride) { float z = values[i]; if (z - z != 0) continue; m++; if (z < a) a = z; if (z > b) b = z; }
            lows[c] = a; highs[c] = b; counts[c] = m;
        });
        double min = double.MaxValue, max = double.MinValue; long n = 0;
        for (int c = 0; c < chunks; c++) { if (counts[c] == 0) continue; n += counts[c]; if (lows[c] < min) min = lows[c]; if (highs[c] > max) max = highs[c]; }
        if (n == 0) return (0, 1);
        if (max <= min) return (min, max);
        const int Bins = 1024;
        double scale = (Bins - 1) / (max - min);
        // 极值相差超过 double 范围（例如 ±3e38 相减仍有限，但更大的会溢出为无穷）时退化为两端。
        if (!(scale > 0) || double.IsInfinity(scale)) return (min, max);
        int groups = Math.Max(1, Math.Min(chunks, Environment.ProcessorCount));
        var partial = new long[groups][];
        System.Threading.Tasks.Parallel.For(0, groups, VisionParallel.Options(), g =>
        {
            var h = new long[Bins];
            for (long k = (long)count * g / groups, end = (long)count * (g + 1) / groups, i = offset + k * stride; k < end; k++, i += stride)
            { float z = values[i]; if (z - z != 0) continue; h[(int)((z - min) * scale)]++; }
            partial[g] = h;
        });
        var hist = new long[Bins];
        foreach (var h in partial) for (int b = 0; b < Bins; b++) hist[b] += h[b];
        double Find(double fraction)
        {
            long target = (long)Math.Floor(fraction * (n - 1)), seen = 0;
            for (int i = 0; i < Bins; i++) { seen += hist[i]; if (seen > target) return min + i / scale; }
            return max;
        }
        return (Find(lowFraction), Math.Min(max, Find(highFraction) + 1 / scale));
    }
}
