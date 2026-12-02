using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using DP.Vision.Algorithms;
using OpenCvSharp;

namespace DP.Vision.OpenCv;

/// <summary>
/// PP-OCR DB 文字检测的前后处理。前处理：最长边缩放到 736、边长按 32 对齐、BGR、ImageNet 均值方差归一化。
/// 后处理：概率 &gt; 0.3 二值化、轮廓按面积取前 1000 个，丢弃过小、不够扁（宽 &lt; 1.3×高）、长边倾斜超过 15°、
/// 区域内平均概率 &lt; 0.6 的轮廓，外接框按 DB 的 unclip 比例 1.5 外扩并映射回原图，重叠超过较小者 70% 的去重，最多 64 个。
/// </summary>
/// <remarks>只给出保守的水平候选，不含旋转或透视文本；阈值与筛选顺序和 DP.LabelInspection 迁移前的实现逐条一致。</remarks>
public sealed class OpenCvTextDetectionProcessor : ITextDetectionProcessor
{
    /// <summary>检测输入的最长边目标尺寸。</summary>
    public const double LongestSide = 736.0;

    /// <summary>模型输入边长的对齐粒度。</summary>
    public const int Alignment = 32;

    /// <summary>二值化阈值；不高于该值的概率不参与轮廓提取。</summary>
    public const float BinarizationThreshold = .3f;

    /// <summary>候选区域内平均概率下限。</summary>
    public const double MeanProbabilityFloor = .6;

    /// <summary>候选数量上限。</summary>
    public const int MaxCandidates = 64;

    /// <summary>参与筛选的轮廓数量上限，按面积降序取前若干个。</summary>
    public const int MaxContours = 1000;

    /// <inheritdoc/>
    public TextDetectionInput Prepare(IImageSource image, CancellationToken token = default)
    {
        if (image == null) throw new ArgumentNullException(nameof(image));
        token.ThrowIfCancellationRequested();
        if (image.Info.Layout != EPixelLayout.Gray8 && image.Info.Layout != EPixelLayout.Bgr24)
            throw new NotSupportedException("文字检测只支持 Gray8 或 Bgr24。");
        int imageWidth = image.Info.Width, imageHeight = image.Info.Height;
        double ratio = Math.Min(1, LongestSide / Math.Max(imageWidth, imageHeight));
        int width = Math.Max(Alignment, (int)Math.Round(imageWidth * ratio / Alignment) * Alignment);
        int height = Math.Max(Alignment, (int)Math.Round(imageHeight * ratio / Alignment) * Alignment);
        using var raw = CvPixels.Mat(image);
        using var bgr = new Mat();
        if (raw.Channels() == 1) Cv2.CvtColor(raw, bgr, ColorConversionCodes.GRAY2BGR);
        else raw.CopyTo(bgr);
        using var resized = new Mat();
        Cv2.Resize(bgr, resized, new Size(width, height));
        var source = new byte[width * height * 3];
        Marshal.Copy(resized.Data, source, 0, source.Length);
        var values = new float[width * height * 3];
        float[] mean = { .485f, .456f, .406f }, std = { .229f, .224f, .225f };
        for (int i = 0; i < width * height; i++)
            for (int c = 0; c < 3; c++)
                values[c * width * height + i] = (source[3 * i + c] / 255f - mean[c]) / std[c];
        token.ThrowIfCancellationRequested();
        return new TextDetectionInput(width, height, imageWidth, imageHeight, values);
    }

    /// <inheritdoc/>
    public IReadOnlyList<PixelBounds> Extract(TextProbabilityMap map, CancellationToken token = default)
    {
        if (map == null) throw new ArgumentNullException(nameof(map));
        token.ThrowIfCancellationRequested();
        int width = map.Width, height = map.Height, imageWidth = map.ImageWidth, imageHeight = map.ImageHeight;
        var probability = map.CopyValues();
        var binary = new byte[probability.Length];
        for (int i = 0; i < probability.Length; i++) binary[i] = probability[i] > BinarizationThreshold ? (byte)255 : (byte)0;
        using var mask = new Mat(height, width, MatType.CV_8UC1);
        Marshal.Copy(binary, 0, mask.Data, binary.Length);
        Cv2.FindContours(mask, out Point[][] contours, out _, RetrievalModes.List, ContourApproximationModes.ApproxSimple);
        var regions = new List<PixelBounds>();
        foreach (var contour in contours.OrderByDescending(c => Cv2.ContourArea(c)).Take(MaxContours))
        {
            token.ThrowIfCancellationRequested();
            var box = Cv2.BoundingRect(contour);
            if (box.Width < 4 || box.Height < 3 || box.Width < box.Height * 1.3) continue;
            if (LongSideSlope(Cv2.MinAreaRect(contour)) > Math.Tan(Math.PI / 12)) continue;
            if (MeanInside(contour, box, probability, width) is not { } mean || mean < MeanProbabilityFloor) continue;
            // DB 的 unclip：外扩距离 = 面积×1.5/周长（这里用外接框近似多边形）。
            double pad = box.Width * box.Height * 1.5 / (2.0 * (box.Width + box.Height));
            int left = Math.Max(0, (int)Math.Floor((box.Left - pad) * imageWidth / width));
            int top = Math.Max(0, (int)Math.Floor((box.Top - pad) * imageHeight / height));
            int right = Math.Min(imageWidth, (int)Math.Ceiling((box.Right + pad) * imageWidth / width));
            int bottom = Math.Min(imageHeight, (int)Math.Ceiling((box.Bottom + pad) * imageHeight / height));
            if (right - left < 4 || bottom - top < 4 || bottom - top > 512 || right - left > 6000) continue;
            var candidate = new PixelBounds(left, top, right - left, bottom - top);
            if (regions.Any(r => Intersection(r, candidate) > .7 * Math.Min((long)r.Width * r.Height, (long)candidate.Width * candidate.Height))) continue;
            regions.Add(candidate);
            if (regions.Count == MaxCandidates) break;
        }
        return regions.OrderBy(r => r.Y).ThenBy(r => r.X).ToArray();
    }

    // 最小外接矩形最长边的 |dy/dx|。
    private static double LongSideSlope(RotatedRect oriented)
    {
        var vertices = oriented.Points();
        double longest = 0, slope = 0;
        for (int i = 0; i < 4; i++)
        {
            var a = vertices[i]; var b = vertices[(i + 1) % 4];
            double dx = b.X - a.X, dy = b.Y - a.Y, length = dx * dx + dy * dy;
            if (length > longest) { longest = length; slope = Math.Abs(dy) / Math.Max(.001, Math.Abs(dx)); }
        }
        return slope;
    }

    // 轮廓填充区域内的平均概率；只在外接框大小的画布上填充。
    private static double? MeanInside(Point[] contour, Rect box, float[] probability, int width)
    {
        using var area = new Mat(box.Height, box.Width, MatType.CV_8UC1, Scalar.All(0));
        Cv2.FillPoly(area, new[] { contour }, Scalar.All(255), LineTypes.Link8, 0, new Point(-box.X, -box.Y));
        var filled = new byte[box.Width * box.Height];
        Marshal.Copy(area.Data, filled, 0, filled.Length);
        double sum = 0; int n = 0;
        for (int y = 0; y < box.Height; y++)
            for (int x = 0; x < box.Width; x++)
                if (filled[y * box.Width + x] != 0) { sum += probability[(y + box.Y) * width + x + box.X]; n++; }
        return n == 0 ? null : sum / n;
    }

    private static long Intersection(PixelBounds a, PixelBounds b) =>
        Math.Max(0, Math.Min(a.X + a.Width, b.X + b.Width) - Math.Max(a.X, b.X))
        * (long)Math.Max(0, Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y));
}
