using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using DP.Vision.Algorithms;
#if HALCON_SDK
using System.Runtime.InteropServices;
using HalconDotNet;
#endif

namespace DP.Vision.Halcon;

/// <summary>
/// HALCON 读码（<c>halcon.code</c>）：一维码用 <c>find_bar_code</c> 自动识别码制，二维码依次尝试 QR Code、Data Matrix ECC 200 和 PDF417。
/// 掩码模式把搜索限制在掩码内（<c>reduce_domain</c>），不做修复预处理。码制名称与 OpenCV 实现统一（例如 <c>CODE_128</c>、<c>QR_CODE</c>）。
/// 不提供 QR 模块网格；需要 QR 印刷质量检查时请选 <c>opencv.qr-code</c>。
/// </summary>
public sealed class HalconBarcodeReader : IMaskedBarcodeReader
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "halcon.code";

    /// <inheritdoc/>
    public BarcodeReadResult Read(IImageSource frame, PixelBounds bounds, CancellationToken token = default) =>
        new BarcodeReadResult(Decode(frame, bounds, null, token));

    /// <inheritdoc/>
    public BarcodeReadResult Read(IImageSource frame, PixelBounds bounds, RegionGeometry regionMask, CancellationToken token = default)
    {
        if (regionMask == null) throw new ArgumentNullException(nameof(regionMask));
        return new BarcodeReadResult(Decode(frame, bounds, regionMask, token));
    }

    /// <summary>HALCON 码制名称到中立名称；未列出的按大写加下划线规则转换。</summary>
    internal static string NeutralFormat(string halconType)
    {
        switch (halconType)
        {
            case "Code 128": case "GS1-128": return "CODE_128";
            case "Code 39": return "CODE_39";
            case "Code 93": return "CODE_93";
            case "EAN-13": return "EAN_13";
            case "EAN-8": return "EAN_8";
            case "UPC-A": return "UPC_A";
            case "UPC-E": return "UPC_E";
            case "2/5 Interleaved": return "ITF";
            case "Codabar": return "CODABAR";
            case "QR Code": return "QR_CODE";
            case "Data Matrix ECC 200": return "DATA_MATRIX";
            case "PDF417": return "PDF_417";
        }
        var chars = halconType.Trim().ToUpperInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray();
        return new string(chars);
    }

    private static IReadOnlyList<BarcodeObservation> Decode(IImageSource frame, PixelBounds bounds, RegionGeometry? mask, CancellationToken token)
    {
        var runs = Validate(frame, bounds, mask, token);
#if HALCON_SDK
        HalconMemoryPolicy.Apply();
        var gray = GrayBytes(frame, bounds, token);
        using var full = HalconTemplateNative.Image(gray, bounds.Width, bounds.Height);
        using var reduced = runs == null ? null : Reduce(full, runs);
        var image = reduced ?? full;
        var result = new List<BarcodeObservation>();
        ReadLinear(image, bounds, result, token);
        foreach (var type in new[] { "QR Code", "Data Matrix ECC 200", "PDF417" }) ReadTwoDimensional(image, type, bounds, result, token);
        return result;
#else
        throw new PlatformNotSupportedException("HALCON读码未装配SDK。请以HalconDotNetPath构建引擎，并部署匹配版本的HALCON运行环境和许可。");
#endif
    }

    /// <summary>校验输入；返回掩码在搜索范围内的局部行程（无掩码时为空）。</summary>
    internal static List<RegionRun>? Validate(IImageSource frame, PixelBounds bounds, RegionGeometry? mask, CancellationToken token)
    {
        if (frame == null) throw new ArgumentNullException(nameof(frame));
        if (!bounds.Fits(frame)) throw new ArgumentException("Barcode ROI outside image.");
        token.ThrowIfCancellationRequested();
        if (frame.Info.Layout != EPixelLayout.Gray8 && frame.Info.Layout != EPixelLayout.Bgr24)
            throw new NotSupportedException("Reader supports Gray8 and Bgr24.");
        if (mask != null && (mask.AreaPixels == 0 || mask.Runs.Any(r =>
            r.Row < 0 || r.Row >= frame.Info.Height || r.Start < 0 || r.EndExclusive > frame.Info.Width)))
            throw new ArgumentException("Mask must be nonempty and inside the original image.", nameof(mask));
        var runs = mask == null ? null : LocalRuns(mask, bounds);
        if (runs != null && runs.Count == 0) throw new ArgumentException("Mask and search bounds do not intersect.", nameof(mask));
        return runs;
    }

    /// <summary>掩码裁到搜索范围并换成搜索范围内的局部坐标。</summary>
    internal static List<RegionRun> LocalRuns(RegionGeometry mask, PixelBounds bounds)
    {
        var runs = new List<RegionRun>();
        foreach (var run in mask.Runs)
        {
            int y = run.Row - bounds.Y;
            if (y < 0 || y >= bounds.Height) continue;
            int start = Math.Max(run.Start, bounds.X) - bounds.X, end = Math.Min(run.EndExclusive, bounds.X + bounds.Width) - bounds.X;
            if (end > start) runs.Add(new RegionRun(y, start, end));
        }
        return runs;
    }

#if HALCON_SDK
    /// <summary>搜索范围按行复制为8位灰度；Bgr24按与其他读码实现一致的整数权重转灰度。</summary>
    internal static unsafe byte[] GrayBytes(IImageSource frame, PixelBounds bounds, CancellationToken token)
    {
        var gray = new byte[bounds.Width * bounds.Height];
        int channels = frame.Info.Layout == EPixelLayout.Gray8 ? 1 : 3;
        using var lease = frame.AcquirePixels();
        byte* pixels = (byte*)lease.Pointer;
        for (int y = 0; y < bounds.Height; y++)
        {
            token.ThrowIfCancellationRequested();
            byte* row = pixels + (long)(bounds.Y + y) * lease.Stride + bounds.X * channels;
            int target = y * bounds.Width;
            if (channels == 1) Marshal.Copy((IntPtr)row, gray, target, bounds.Width);
            else for (int x = 0; x < bounds.Width; x++, row += 3)
                gray[target + x] = (byte)((29 * row[0] + 150 * row[1] + 77 * row[2] + 128) >> 8);
        }
        return gray;
    }

    internal static HImage Reduce(HImage image, IEnumerable<RegionRun> runs)
    {
        using var region = HalconTemplateNative.Region(runs);
        return image.ReduceDomain(region);
    }

    private static void ReadLinear(HImage image, PixelBounds bounds, List<BarcodeObservation> result, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var model = new HBarCode(new HTuple(), new HTuple());
        using var symbols = model.FindBarCode(image, new HTuple("auto"), out HTuple texts);
        token.ThrowIfCancellationRequested();
        int count = texts.Length;
        if (count == 0) return;
        var types = model.GetBarCodeResult(new HTuple("all"), "decoded_types");
        for (int i = 0; i < count; i++)
        {
            using var symbol = symbols.SelectObj(i + 1);
            result.Add(new BarcodeObservation(texts[i].S, NeutralFormat(types[i].S), bounds, null, "", Corners(symbol, bounds)));
        }
    }

    /// <summary>码区域最小外接矩形的四个角（原图像素边界坐标）。</summary>
    internal static PointD[] Corners(HRegion symbol, PixelBounds bounds)
    {
        symbol.SmallestRectangle2(out double row, out double column, out double phi, out double length1, out double length2);
        double c = Math.Cos(phi), s = Math.Sin(phi);
        // HALCON以像素中心为整数坐标，中立几何用像素边界坐标，故加0.5。
        return new[] { (-1, -1), (1, -1), (1, 1), (-1, 1) }.Select(k =>
        {
            double dx = k.Item1 * length1, dy = k.Item2 * length2;
            return new PointD(bounds.X + column + dx * c + dy * s + .5, bounds.Y + row - dx * s + dy * c + .5);
        }).ToArray();
    }

    private static void ReadTwoDimensional(HImage image, string type, PixelBounds bounds, List<BarcodeObservation> result, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var model = new HDataCode2D(type, new HTuple(), new HTuple());
        // 与 opencv.data-matrix 能力一致：长方形、深底浅码、镜像都读（HALCON 默认只读正方形、浅底深码）。
        if (type == "Data Matrix ECC 200")
            model.SetDataCode2dParam(new HTuple("symbol_shape", "polarity", "mirrored"), new HTuple("any", "any", "any"));
        using var symbols = model.FindDataCode2d(image, new HTuple(), new HTuple(), out HTuple handles, out HTuple texts);
        token.ThrowIfCancellationRequested();
        for (int i = 0; i < texts.Length; i++)
        {
            using var contour = symbols.SelectObj(i + 1);
            contour.GetContourXld(out HTuple rows, out HTuple columns);
            // 轮廓首尾闭合，去掉重复的终点。
            int n = rows.Length > 1 && rows[0].D == rows[rows.Length - 1].D && columns[0].D == columns[columns.Length - 1].D ? rows.Length - 1 : rows.Length;
            var corners = Enumerable.Range(0, n).Select(k => new PointD(bounds.X + columns[k].D + .5, bounds.Y + rows[k].D + .5));
            result.Add(new BarcodeObservation(texts[i].S, NeutralFormat(type), bounds, null, "", corners));
        }
    }
#endif
}
