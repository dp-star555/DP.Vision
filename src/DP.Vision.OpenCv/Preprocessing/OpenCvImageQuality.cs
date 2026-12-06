using System;
using System.Collections.Generic;
using System.Threading;
using DP.Vision.Algorithms;
using OpenCvSharp;

namespace DP.Vision.OpenCv;

/// <summary>
/// OpenCV 清晰度（<c>opencv.sharpness</c>）。只处理统计矩形外扩 1 像素的子图：<c>Laplacian</c>(ksize=1，正是 4 邻域核) 与两次 3×3 <c>Sobel</c>
/// 都输出 16S（不溢出），再用带掩码的 <c>norm(L2SQR)</c> 直接得到平方和（double 累加，不生成平方中间图），ΣL 用带掩码的 <c>mean</c>×像素数。
/// </summary>
public sealed class OpenCvSharpnessMeter : IImageSharpnessMeter
{
    /// <inheritdoc/>
    public SharpnessResult Measure(ImageFrame frame, PixelBounds bounds, RegionGeometry? mask = null, CancellationToken token = default)
    {
        ImageQualityChecks.Sharpness(frame, bounds, mask);
        token.ThrowIfCancellationRequested();
        var info = frame.Image.Info;
        if (ImageQualityChecks.Interior(bounds, info.Width, info.Height) is not PixelBounds interior) return SharpnessResult.FromSums(frame.FrameId, 0, 0, 0, 0);
        var support = new Rect(interior.X - 1, interior.Y - 1, interior.Width + 2, interior.Height + 2);
        var local = new Rect(1, 1, interior.Width, interior.Height);
        using var source = CvPixels.Borrow(frame.Image);
        using var area = new Mat(source, support);
        using var lap = new Mat(); using var gx = new Mat(); using var gy = new Mat();
        Cv2.Laplacian(area, lap, MatType.CV_16S, 1);
        Cv2.Sobel(area, gx, MatType.CV_16S, 1, 0, 3);
        Cv2.Sobel(area, gy, MatType.CV_16S, 0, 1, 3);
        token.ThrowIfCancellationRequested();
        using var lapRoi = new Mat(lap, local); using var gxRoi = new Mat(gx, local); using var gyRoi = new Mat(gy, local);
        IImageSource? maskImage = mask == null ? null : InspectionMask.ToImage(mask, interior, token);
        try
        {
            using var maskMat = maskImage == null ? new Mat() : CvPixels.Borrow(maskImage);
            long count = maskImage == null ? (long)interior.Width * interior.Height : Cv2.CountNonZero(maskMat);
            if (count == 0) return SharpnessResult.FromSums(frame.FrameId, 0, 0, 0, 0);
            double sum = Cv2.Mean(lapRoi, maskMat).Val0 * count;
            double squares = Cv2.Norm(lapRoi, NormTypes.L2SQR, maskMat);
            double gradient = Cv2.Norm(gxRoi, NormTypes.L2SQR, maskMat) + Cv2.Norm(gyRoi, NormTypes.L2SQR, maskMat);
            return SharpnessResult.FromSums(frame.FrameId, count, sum, squares, gradient);
        }
        finally
        {
            maskImage?.Dispose();
        }
    }
}

/// <summary>
/// OpenCV 多帧平均（<c>opencv.average</c>）。<c>add</c> 累加到一张 16U 图（和 ≤ 255×64 = 16320 不溢出；比 32F 累加少一半内存流量，16MP 时约快 40%），
/// 再一次 <c>convertTo</c>：值 = (Σ + ⌊N/2⌋ + 0.5)/N − 0.5 后就近舍入。真实商 (Σ+⌊N/2⌋)/N 离下一个整数至少 1/N，
/// 加的 0.5/N 余量远大于浮点误差，所以结果恰好是 floor((Σ+⌊N/2⌋)/N)，与契约逐像素相同。结果直接写进池化输出缓冲。
/// </summary>
public sealed class OpenCvImageAverager : IImageAverager
{
    /// <inheritdoc/>
    public IImageSource Average(IReadOnlyList<IImageSource> images, CancellationToken token = default)
    {
        ImageQualityChecks.Average(images);
        var info = images[0].Info;
        int n = images.Count;
        using var sum = new Mat();
        using (var first = CvPixels.Borrow(images[0])) first.ConvertTo(sum, MatType.CV_16UC1);
        for (int i = 1; i < n; i++)
        {
            token.ThrowIfCancellationRequested();
            using var pixels = CvPixels.Borrow(images[i]);
            Cv2.Add(sum, pixels, sum, null, MatType.CV_16UC1.Value);
        }
        token.ThrowIfCancellationRequested();
        using var target = CvPixels.Output(new ImageInfo(info.Width, info.Height, EPixelLayout.Gray8), out var writer);
        try
        {
            sum.ConvertTo(target, MatType.CV_8UC1, 1.0 / n, (n / 2 + 0.5) / n - 0.5);
        }
        catch
        {
            writer.Dispose();
            throw;
        }
        return CvPixels.Publish(writer, target);
    }
}
