using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>HSV 颜色：色相 0..360°（不含 360），饱和度与明度 0..1。</summary>
public readonly struct HsvColor
{
    /// <summary>创建 HSV 颜色。</summary>
    public HsvColor(double hue, double saturation, double value) { Hue = hue; Saturation = saturation; Value = value; }
    /// <summary>色相，度。</summary>
    public double Hue { get; }
    /// <summary>饱和度 0..1。</summary>
    public double Saturation { get; }
    /// <summary>明度 0..1。</summary>
    public double Value { get; }
    /// <inheritdoc/>
    public override string ToString() => string.Format(CultureInfo.InvariantCulture, "H {0:F1}° S {1:F3} V {2:F3}", Hue, Saturation, Value);
}

/// <summary>CIE L*a*b* 颜色（D65 白点）。</summary>
public readonly struct LabColor
{
    /// <summary>创建 Lab 颜色。</summary>
    public LabColor(double l, double a, double b) { L = l; A = a; B = b; }
    /// <summary>明度 L*，0..100。</summary>
    public double L { get; }
    /// <summary>红绿轴 a*。</summary>
    public double A { get; }
    /// <summary>黄蓝轴 b*。</summary>
    public double B { get; }
    /// <inheritdoc/>
    public override string ToString() => string.Format(CultureInfo.InvariantCulture, "L {0:F2} a {1:F2} b {2:F2}", L, A, B);
}

/// <summary>
/// 与引擎无关的颜色换算。输入是 8 位 sRGB 编码值（0..255，可为区域均值）。
/// Lab 按 IEC 61966-2-1 sRGB 线性化、D65 白点计算；相机没有做色彩标定时它只是“相机 Lab”，
/// 适合同一台相机下与参考样比较色差，不能当作分光测色仪读数。
/// </summary>
public static class ColorMath
{
    /// <summary>sRGB 编码值转 HSV。最大最小相等时色相为 0、饱和度为 0。</summary>
    public static HsvColor ToHsv(double red, double green, double blue)
    {
        double max = Math.Max(red, Math.Max(green, blue)), min = Math.Min(red, Math.Min(green, blue)), d = max - min;
        double s = max <= 0 ? 0 : d / max, h = 0;
        if (d > 0)
        {
            if (max == red) h = 60 * (green - blue) / d;
            else if (max == green) h = 60 * (2 + (blue - red) / d);
            else h = 60 * (4 + (red - green) / d);
            if (h < 0) h += 360;
            if (h >= 360) h -= 360;
        }
        return new HsvColor(h, s, max / 255.0);
    }

    /// <summary>sRGB 编码值转 CIE Lab（D65）。</summary>
    public static LabColor ToLab(double red, double green, double blue)
    {
        double r = Linear(red), g = Linear(green), b = Linear(blue);
        double x = (0.4124564 * r + 0.3575761 * g + 0.1804375 * b) / WhiteX;
        double y = (0.2126729 * r + 0.7151522 * g + 0.0721750 * b) / WhiteY;
        double z = (0.0193339 * r + 0.1191920 * g + 0.9503041 * b) / WhiteZ;
        double fx = F(x), fy = F(y), fz = F(z);
        return new LabColor(116 * fy - 16, 500 * (fx - fy), 200 * (fy - fz));
    }

    private const double WhiteX = 0.4124564 + 0.3575761 + 0.1804375, WhiteY = 0.2126729 + 0.7151522 + 0.0721750, WhiteZ = 0.0193339 + 0.1191920 + 0.9503041;
    private static double Linear(double c)
    {
        if (double.IsNaN(c) || c < 0 || c > 255) throw new ArgumentOutOfRangeException(nameof(c), "sRGB 编码值须在 0..255。");
        c /= 255;
        return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    }
    private static double F(double t) => t > 216.0 / 24389 ? Math.Pow(t, 1.0 / 3) : (24389.0 / 27 * t + 16) / 116;

    /// <summary>CIE76 色差：Lab 欧氏距离。</summary>
    public static double DeltaE76(LabColor a, LabColor b)
    {
        double dl = a.L - b.L, da = a.A - b.A, db = a.B - b.B;
        return Math.Sqrt(dl * dl + da * da + db * db);
    }

    /// <summary>CIEDE2000 色差（kL = kC = kH = 1），按 Sharma 等人 2005 的实现说明。</summary>
    public static double DeltaE2000(LabColor x, LabColor y)
    {
        const double deg = Math.PI / 180, pow25To7 = 6103515625.0;
        double c1 = Math.Sqrt(x.A * x.A + x.B * x.B), c2 = Math.Sqrt(y.A * y.A + y.B * y.B);
        double cMean7 = Math.Pow((c1 + c2) / 2, 7);
        double g = 0.5 * (1 - Math.Sqrt(cMean7 / (cMean7 + pow25To7)));
        double a1 = (1 + g) * x.A, a2 = (1 + g) * y.A;
        double cp1 = Math.Sqrt(a1 * a1 + x.B * x.B), cp2 = Math.Sqrt(a2 * a2 + y.B * y.B);
        double h1 = Hue(x.B, a1), h2 = Hue(y.B, a2);
        double dL = y.L - x.L, dC = cp2 - cp1, dh;
        if (cp1 * cp2 == 0) dh = 0;
        else
        {
            dh = h2 - h1;
            if (dh > 180) dh -= 360; else if (dh < -180) dh += 360;
        }
        double dH = 2 * Math.Sqrt(cp1 * cp2) * Math.Sin(dh / 2 * deg);
        double lMean = (x.L + y.L) / 2, cpMean = (cp1 + cp2) / 2, hMean;
        if (cp1 * cp2 == 0) hMean = h1 + h2;
        else if (Math.Abs(h1 - h2) <= 180) hMean = (h1 + h2) / 2;
        else hMean = h1 + h2 < 360 ? (h1 + h2 + 360) / 2 : (h1 + h2 - 360) / 2;
        double t = 1 - 0.17 * Math.Cos((hMean - 30) * deg) + 0.24 * Math.Cos(2 * hMean * deg)
            + 0.32 * Math.Cos((3 * hMean + 6) * deg) - 0.20 * Math.Cos((4 * hMean - 63) * deg);
        double dTheta = 30 * Math.Exp(-Math.Pow((hMean - 275) / 25, 2));
        double cpMean7 = Math.Pow(cpMean, 7);
        double rc = 2 * Math.Sqrt(cpMean7 / (cpMean7 + pow25To7));
        double l50 = (lMean - 50) * (lMean - 50);
        double sl = 1 + 0.015 * l50 / Math.Sqrt(20 + l50), sc = 1 + 0.045 * cpMean, sh = 1 + 0.015 * cpMean * t;
        double rt = -Math.Sin(2 * dTheta * deg) * rc;
        double pl = dL / sl, pc = dC / sc, ph = dH / sh;
        return Math.Sqrt(pl * pl + pc * pc + ph * ph + rt * pc * ph);
    }

    private static double Hue(double b, double a)
    {
        if (a == 0 && b == 0) return 0;
        double h = Math.Atan2(b, a) * 180 / Math.PI;
        return h < 0 ? h + 360 : h;
    }
}

/// <summary>
/// HSV 选取范围。色相单位为度：最小 ≤ 最大时取 [最小, 最大]；最小 &gt; 最大时跨过 0°（如红色 340..20）；0..360 表示不限色相。
/// 饱和度与明度为 0..1 闭区间。
/// </summary>
public sealed class HsvRange
{
    /// <summary>创建范围。</summary>
    public HsvRange(double hueMin, double hueMax, double saturationMin = 0, double saturationMax = 1, double valueMin = 0, double valueMax = 1)
    {
        if (!In(hueMin, 0, 360) || !In(hueMax, 0, 360)) throw new ArgumentOutOfRangeException(nameof(hueMin), "色相须在 0..360°。");
        if (!In(saturationMin, 0, 1) || !In(saturationMax, 0, 1) || saturationMin > saturationMax) throw new ArgumentOutOfRangeException(nameof(saturationMin), "饱和度范围须在 0..1 且最小不大于最大。");
        if (!In(valueMin, 0, 1) || !In(valueMax, 0, 1) || valueMin > valueMax) throw new ArgumentOutOfRangeException(nameof(valueMin), "明度范围须在 0..1 且最小不大于最大。");
        HueMin = hueMin; HueMax = hueMax; SaturationMin = saturationMin; SaturationMax = saturationMax; ValueMin = valueMin; ValueMax = valueMax;
    }
    private static bool In(double v, double lo, double hi) => !double.IsNaN(v) && v >= lo && v <= hi;

    /// <summary>色相下限，度。</summary>
    public double HueMin { get; }
    /// <summary>色相上限，度。</summary>
    public double HueMax { get; }
    /// <summary>饱和度下限。</summary>
    public double SaturationMin { get; }
    /// <summary>饱和度上限。</summary>
    public double SaturationMax { get; }
    /// <summary>明度下限。</summary>
    public double ValueMin { get; }
    /// <summary>明度上限。</summary>
    public double ValueMax { get; }

    /// <summary>色相是否在范围内（360° 与 0° 视为同一色相）。</summary>
    public bool ContainsHue(double hue)
    {
        double h = hue % 360;
        if (h < 0) h += 360;
        if (HueMin <= HueMax) return h >= HueMin && h <= HueMax || h == 0 && HueMax >= 360;
        return h >= HueMin || h <= HueMax;
    }

    /// <summary>连续 HSV 是否在范围内（无量化）。</summary>
    public bool Contains(HsvColor color) =>
        ContainsHue(color.Hue) && color.Saturation >= SaturationMin && color.Saturation <= SaturationMax && color.Value >= ValueMin && color.Value <= ValueMax;
}

/// <summary>
/// 8 位 HSV 量化规则，颜色提取与颜色通道两个能力共用。
/// <para>V8 = max(R,G,B)；S8 = round(255·(max−min)/max)；H8 = round(H·N/360) mod N，N 为每圈色相级数。
/// 中立规定 N = 256（每级 1.40625°）；引擎内部级数不同时由实现换算（见各实现说明）。</para>
/// <para>阈值换算：某一级代表的色相/饱和度/明度落在闭区间内即选中，所以边界上下半级以内的像素可能因引擎舍入不同而相差。</para>
/// </summary>
public static class HsvLevels
{
    /// <summary>中立色相级数（每圈）。</summary>
    public const int HueLevels = 256;

    /// <summary>按 <paramref name="levelsPerTurn"/> 级色相列出选中的级，长度为级数（最多 256）。</summary>
    public static bool[] HueTable(HsvRange range, int levelsPerTurn)
    {
        if (range == null) throw new ArgumentNullException(nameof(range));
        if (levelsPerTurn < 2 || levelsPerTurn > 256) throw new ArgumentOutOfRangeException(nameof(levelsPerTurn));
        var table = new bool[levelsPerTurn];
        for (int i = 0; i < levelsPerTurn; i++) table[i] = range.ContainsHue(i * 360.0 / levelsPerTurn);
        return table;
    }

    /// <summary>把选中表拆成连续闭区间（不跨表尾回绕，跨 0° 的范围得到两段）。</summary>
    public static IReadOnlyList<(int Low, int High)> Intervals(bool[] table)
    {
        if (table == null) throw new ArgumentNullException(nameof(table));
        var result = new List<(int, int)>();
        for (int i = 0; i < table.Length;)
        {
            if (!table[i]) { i++; continue; }
            int start = i;
            while (i < table.Length && table[i]) i++;
            result.Add((start, i - 1));
        }
        return result;
    }

    /// <summary>0..1 闭区间换成 0..255 级的闭区间；区间内没有级时 Low &gt; High。</summary>
    public static (int Low, int High) Unit(double min, double max)
    {
        int low = (int)Math.Ceiling(min * 255 - 1e-9), high = (int)Math.Floor(max * 255 + 1e-9);
        return (Math.Max(0, low), Math.Min(255, high));
    }
}

/// <summary>颜色通道。</summary>
public enum EColorChannel
{
    /// <summary>红。</summary>
    [Description("红")] Red,
    /// <summary>绿。</summary>
    [Description("绿")] Green,
    /// <summary>蓝。</summary>
    [Description("蓝")] Blue,
    /// <summary>色相，0..255 对应 0..360°（见 <see cref="HsvLevels"/>）。</summary>
    [Description("色相")] Hue,
    /// <summary>饱和度，0..255。</summary>
    [Description("饱和度")] Saturation,
    /// <summary>明度 max(R,G,B)。</summary>
    [Description("明度")] Value
}

/// <summary>
/// 从 8 位彩色图（Bgr24/Rgb24/Bgra32/Rgba32，Alpha 忽略）取出一个通道成 Gray8，供灰度工具（测量、阈值、匹配）在该通道上工作。
/// R、G、B、明度在各引擎间逐像素相同；色相与饱和度按 <see cref="HsvLevels"/> 量化，引擎之间最多差 1 级（色相按圈计）。
/// </summary>
[VisionCapability("image.color-channel", VisionDomains.Image, "颜色通道")]
public interface IColorChannelExtractor
{
    /// <summary>取出通道。</summary>
    /// <param name="image">借用的彩色图。</param><param name="channel">通道。</param><param name="token">取消。</param>
    /// <returns>与原图同尺寸的新 Gray8 图像，调用者拥有。</returns>
    IImageSource Extract(IImageSource image, EColorChannel channel, CancellationToken token = default);
}

/// <summary>
/// 按 HSV 范围选取颜色区域（如“找出所有红色像素”）。在矩形范围（与可选掩码的交集）内，像素的 8 位 HSV（<see cref="HsvLevels"/>）落在
/// <see cref="HsvRange"/> 内即选中。只接受 8 位彩色图。
/// </summary>
[VisionCapability("color.extract", VisionDomains.Region, "颜色提取")]
public interface IColorExtractor
{
    /// <summary>颜色提取。</summary>
    /// <param name="frame">借用的彩色帧。</param><param name="bounds">原图矩形范围。</param><param name="range">HSV 范围。</param>
    /// <param name="mask">可选原图 Region，与矩形取交集。</param><param name="token">取消。</param>
    /// <returns>同帧精确 Region，可为空。</returns>
    RegionAnalysisResult Extract(ImageFrame frame, PixelBounds bounds, HsvRange range, RegionGeometry? mask = null, CancellationToken token = default);
}

/// <summary>颜色能力共用的参数检查。</summary>
public static class ColorChecks
{
    /// <summary>是否为 8 位彩色布局。</summary>
    public static bool IsColor(EPixelLayout layout) =>
        layout == EPixelLayout.Bgr24 || layout == EPixelLayout.Rgb24 || layout == EPixelLayout.Bgra32 || layout == EPixelLayout.Rgba32;

    /// <summary>要求 8 位彩色图。</summary>
    public static void RequireColor(IImageSource image, string feature)
    {
        if (image == null) throw new ArgumentNullException(nameof(image));
        if (!IsColor(image.Info.Layout)) throw new NotSupportedException(feature + "需要8位彩色图（Bgr24/Rgb24/Bgra32/Rgba32），当前为" + image.Info.Layout + "。");
        if ((long)image.Info.Width * image.Info.Height > 16777216) throw new ArgumentException("Image exceeds the 16M pixel budget.");
    }

    /// <summary>颜色提取参数检查。</summary>
    public static void Extract(ImageFrame frame, PixelBounds bounds, HsvRange range, RegionGeometry? mask)
    {
        if (frame == null) throw new ArgumentNullException(nameof(frame));
        if (range == null) throw new ArgumentNullException(nameof(range));
        RequireColor(frame.Image, "颜色提取");
        if (!bounds.Fits(frame.Image)) throw new ArgumentOutOfRangeException(nameof(bounds));
        InspectionMask.Validate(mask, frame.Image);
    }

    /// <summary>颜色通道参数检查。</summary>
    public static void Channel(IImageSource image, EColorChannel channel)
    {
        RequireColor(image, "颜色通道");
        if (!Enum.IsDefined(typeof(EColorChannel), channel)) throw new ArgumentOutOfRangeException(nameof(channel));
    }
}
