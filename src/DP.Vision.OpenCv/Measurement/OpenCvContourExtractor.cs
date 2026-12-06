using System.Runtime.InteropServices;
using System.Threading;
using DP.Vision.Algorithms;
using OpenCvSharp;

namespace DP.Vision.OpenCv;

/// <summary>
/// OpenCV 亚像素轮廓（<c>opencv.contours</c>）。设计要点：像素级边缘用 <c>Canny</c>（3×3 Sobel、L1 幅值，正是契约的边缘强度），
/// 只在范围外扩 2 像素的子图上计算（借用原图内存，不复制整图）；亚像素定位与连接交给 <see cref="SubPixelContours.Build"/>。
/// OpenCV 没有现成的亚像素边缘轮廓（findContours 是二值区域边界，精度只到像素），所以不用它。
/// </summary>
public sealed class OpenCvContourExtractor : IContourExtractor
{
    /// <inheritdoc/>
    public ContourExtractionResult Extract(ImageFrame frame, PixelBounds bounds, ContourOptions options, RegionGeometry? mask = null, CancellationToken token = default)
    {
        SubPixelContours.Check(frame, bounds, options, mask);
        token.ThrowIfCancellationRequested();
        var margin = SubPixelContours.Margin(bounds, frame.Image.Info);
        using var input = CvPixels.Borrow(frame.Image);
        using var crop = new Mat(input, CvPixels.Rect(margin));
        using var edges = new Mat();
        Cv2.Canny(crop, edges, options.LowThreshold, options.HighThreshold, 3, false);
        token.ThrowIfCancellationRequested();
        var flags = new byte[bounds.Width * bounds.Height];
        int ox = bounds.X - margin.X, oy = bounds.Y - margin.Y;
        for (int y = 0; y < bounds.Height; y++)
            Marshal.Copy(edges.Ptr(y + oy) + ox, flags, y * bounds.Width, bounds.Width);
        return SubPixelContours.Build(frame, bounds, flags, options.MinimumPoints, mask, token);
    }
}
