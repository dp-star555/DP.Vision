using System;

namespace DP.Vision;

/// <summary>把归一化高度映射为颜色；高度图伪彩色与点云显示共用。</summary>
public static class HeightPalette
{
    /// <summary>t∈[0,1] 的颜色，超出范围截断。</summary><param name="palette">调色板。</param><param name="t">归一化高度。</param><returns>(R,G,B)。</returns>
    public static (byte R, byte G, byte B) Map(EHeightPalette palette, double t)
    {
        if (double.IsNaN(t)) t = 0;
        t = Math.Max(0, Math.Min(1, t));
        if (palette == EHeightPalette.Gray) { byte g = (byte)Math.Round(t * 255); return (g, g, g); }
        double r = Clamp(1.5 - Math.Abs(4 * t - 3)), gg = Clamp(1.5 - Math.Abs(4 * t - 2)), b = Clamp(1.5 - Math.Abs(4 * t - 1));
        return ((byte)Math.Round(r * 255), (byte)Math.Round(gg * 255), (byte)Math.Round(b * 255));
    }

    /// <summary>预先生成 256 级查找表（依次 B,G,R），绘制时按量化高度取色。</summary><param name="palette">调色板。</param><returns>768 字节。</returns>
    public static byte[] BuildBgrTable(EHeightPalette palette)
    {
        var table = new byte[256 * 3];
        for (int i = 0; i < 256; i++) { var (r, g, b) = Map(palette, i / 255.0); table[i * 3] = b; table[i * 3 + 1] = g; table[i * 3 + 2] = r; }
        return table;
    }

    private static double Clamp(double v) => v < 0 ? 0 : v > 1 ? 1 : v;
}
