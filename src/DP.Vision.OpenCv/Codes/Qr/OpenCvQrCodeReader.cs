using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using DP.Vision.Algorithms;
using OpenCvSharp;

namespace DP.Vision.OpenCv;

/// <summary>
/// OpenCV QR 读码（<c>opencv.qr-code</c>）。只读 QR Code；一维码、DataMatrix 等请选 HALCON 读码实现。
/// 每个读出的码都附带实测模块网格，可直接交给 QR 印刷质量检查。掩码模式下掩码外像素按白色背景处理，不做修复预处理。
/// </summary>
public sealed class OpenCvQrCodeReader : IMaskedBarcodeReader
{
    /// <summary>与其他读码实现一致的中立码制名称。</summary>
    public const string QrFormat = "QR_CODE";

    /// <inheritdoc/>
    public BarcodeReadResult Read(IImageSource frame, PixelBounds bounds, CancellationToken token = default) =>
        new BarcodeReadResult(Decode(frame, bounds, null, token));

    /// <inheritdoc/>
    public BarcodeReadResult Read(IImageSource frame, PixelBounds bounds, RegionGeometry regionMask, CancellationToken token = default)
    {
        if (regionMask == null) throw new ArgumentNullException(nameof(regionMask));
        return new BarcodeReadResult(Decode(frame, bounds, regionMask, token));
    }

    private static IReadOnlyList<BarcodeObservation> Decode(IImageSource frame, PixelBounds bounds, RegionGeometry? mask, CancellationToken token)
    {
        if (frame == null) throw new ArgumentNullException(nameof(frame));
        if (!bounds.Fits(frame)) throw new ArgumentException("Barcode ROI outside image.");
        token.ThrowIfCancellationRequested();
        if (frame.Info.Layout != EPixelLayout.Gray8 && frame.Info.Layout != EPixelLayout.Bgr24)
            throw new NotSupportedException("Reader supports Gray8 and Bgr24.");
        if (mask != null && (mask.AreaPixels == 0 || mask.Runs.Any(r =>
            r.Row < 0 || r.Row >= frame.Info.Height || r.Start < 0 || r.EndExclusive > frame.Info.Width)))
            throw new ArgumentException("Mask must be nonempty and inside the original image.", nameof(mask));

        using var gray = CvPixels.Gray(frame);
        using var view = new Mat(gray, CvPixels.Rect(bounds));
        // 借用的原图只读：掩码模式在副本上把掩码外像素涂白。
        using var work = mask == null ? view.Clone() : Masked(view, bounds, mask);
        token.ThrowIfCancellationRequested();

        using var detector = new QRCodeDetector();
        if (!detector.DetectMulti(work, out var points) || points.Length < 4) return Array.Empty<BarcodeObservation>();
        token.ThrowIfCancellationRequested();
        detector.DecodeMulti(work, points, out var texts, out var straight);
        try
        {
            var result = new List<BarcodeObservation>();
            for (int i = 0; i < texts.Length && (i + 1) * 4 <= points.Length; i++)
            {
                if (string.IsNullOrEmpty(texts[i])) continue;
                // OpenCV 以像素中心为整数坐标；中立几何使用像素边界坐标，故加 0.5。
                var corners = points.Skip(i * 4).Take(4).Select(p => new PointD(bounds.X + p.X + .5, bounds.Y + p.Y + .5)).ToArray();
                var grid = straight != null && i < straight.Length ? Grid(straight[i], corners) : null;
                result.Add(new BarcodeObservation(texts[i]!, QrFormat, bounds, grid, "", corners));
            }
            return result;
        }
        finally
        {
            if (straight != null) foreach (var m in straight) m?.Dispose();
        }
    }

    /// <summary>复制搜索范围，并把不在掩码内的像素设为白色；掩码与搜索范围不相交时报错。</summary>
    private static Mat Masked(Mat view, PixelBounds bounds, RegionGeometry mask)
    {
        var work = new Mat(view.Rows, view.Cols, MatType.CV_8UC1, Scalar.All(255));
        try
        {
            using var inside = new Mat(view.Rows, view.Cols, MatType.CV_8UC1, Scalar.All(0));
            bool intersects = false;
            foreach (var run in mask.Runs)
            {
                int y = run.Row - bounds.Y;
                if (y < 0 || y >= bounds.Height) continue;
                int start = Math.Max(run.Start, bounds.X) - bounds.X, end = Math.Min(run.EndExclusive, bounds.X + bounds.Width) - bounds.X;
                if (end <= start) continue;
                inside.Row(y).ColRange(start, end).SetTo(Scalar.All(255));
                intersects = true;
            }
            if (!intersects) throw new ArgumentException("Mask and search bounds do not intersect.", nameof(mask));
            view.CopyTo(work, inside);
            return work;
        }
        catch { work.Dispose(); throw; }
    }

    /// <summary>OpenCV 输出的矫正码图每个模块一个像素、深色为 0；转成中立模块网格，尺寸不合法时不给网格。</summary>
    private static BarcodeModuleGrid? Grid(Mat straight, IReadOnlyList<PointD> corners)
    {
        if (straight == null || straight.Empty() || straight.Rows != straight.Cols || straight.Type() != MatType.CV_8UC1) return null;
        int n = straight.Rows;
        if (n < 21 || n > 177 || (n - 21) % 4 != 0) return null;
        var bits = new bool[n * n];
        for (int y = 0; y < n; y++) for (int x = 0; x < n; x++) bits[y * n + x] = straight.At<byte>(y, x) < 128;
        return new BarcodeModuleGrid(n, corners.SelectMany(p => new[] { p.X, p.Y }), bits);
    }
}
