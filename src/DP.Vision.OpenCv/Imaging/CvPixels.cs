using System;
using System.Collections.Generic;
using System.Threading;
using DP.Vision.Algorithms;
using OpenCvSharp;

namespace DP.Vision.OpenCv;

/// <summary>中立图像与OpenCV Mat之间的像素搬运及常用灰度转换。</summary>
internal static class CvPixels
{
    internal static bool Supports(IImageSource image)
    {
        return image.Info.Layout != EPixelLayout.Gray16;
    }

    internal static Rect Rect(PixelBounds b)
    {
        return new Rect(b.X, b.Y, b.Width, b.Height);
    }

    /// <summary>
    /// 把原图坐标的游程画进 8 位单通道 Mat（Mat 左上角对应原图 (originX, originY)，超出部分裁掉），返回画入的像素数。
    /// 直接按数据指针和步长写；不为每个游程建子矩阵再 SetTo（每个游程两三次原生调用，游程上万时比形态学本身还慢）。
    /// </summary>
    internal static unsafe long FillRuns(Mat target, IReadOnlyList<RegionRun> runs, int originX, int originY, byte value, CancellationToken token = default)
    {
        if (target.Type() != MatType.CV_8UC1) throw new ArgumentException("FillRuns needs an 8-bit single-channel Mat.", nameof(target));
        byte* data = (byte*)target.Data.ToPointer();
        long step = target.Step();
        int width = target.Cols, height = target.Rows;
        long painted = 0;
        for (int i = 0; i < runs.Count; i++)
        {
            if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
            var run = runs[i];
            int y = run.Row - originY;
            if ((uint)y >= (uint)height) continue;
            int start = Math.Max(run.Start - originX, 0), end = Math.Min(run.EndExclusive - originX, width);
            if (end <= start) continue;
            byte* row = data + y * step;
            for (int x = start; x < end; x++) row[x] = value;
            painted += end - start;
        }
        return painted;
    }

    /// <summary>借用为同布局只读Mat（零拷贝）；仅支持Gray8与Bgr24。返回的Mat不得写入，Dispose时结束借用。</summary>
    internal static Mat Mat(IImageSource frame)
    {
        if (frame.Info.Layout != EPixelLayout.Gray8 && frame.Info.Layout != EPixelLayout.Bgr24)
        {
            throw new NotSupportedException("This implementation supports Gray8 and Bgr24.");
        }

        return Borrow(frame);
    }

    /// <summary>
    /// 取得Gray8 Mat：Gray8直接借用（零拷贝、只读）；彩色借用后转换为新的灰度Mat。调用方须先用Supports排除Gray16。
    /// 返回的Mat一律按只读对待。
    /// </summary>
    internal static Mat Gray(IImageSource image)
    {
        var info = image.Info;
        if (info.Layout == EPixelLayout.Gray8)
        {
            return Borrow(image);
        }

        using var raw = Borrow(image);
        var mode =
            info.Layout == EPixelLayout.Bgr24 ? ColorConversionCodes.BGR2GRAY
            : info.Layout == EPixelLayout.Rgb24 ? ColorConversionCodes.RGB2GRAY
            : info.Layout == EPixelLayout.Bgra32 ? ColorConversionCodes.BGRA2GRAY
            : ColorConversionCodes.RGBA2GRAY;
        return Convert(raw, mode);
    }

    /// <summary>
    /// 借用中立图像内存为只读Mat，不复制像素。8位布局按每像素字节数取通道数；Gray16为CV_16UC1。
    /// </summary>
    internal static Mat Borrow(IImageSource image)
    {
        var lease = image.AcquirePixels();
        try
        {
            var type =
                lease.Info.Layout == EPixelLayout.Gray16
                    ? MatType.CV_16UC1
                    : MatType.CV_8UC(lease.Info.BytesPerPixel);
            return new LeasedMat(lease, type);
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    /// <summary>
    /// 为一张新的中立图像准备输出：像素在缓冲池里，返回的Mat直接指向它，让OpenCV把结果写进来，
    /// 随后用<see cref="Publish"/>发布，全程不复制。
    /// </summary>
    internal static Mat Output(ImageInfo info, out FrameWriter writer)
    {
        writer = VisionImage.CreateWriter(info, clear: false);
        try
        {
            return OpenCvSharp.Mat.FromPixelData(info.Height, info.Width, MatType.CV_8UC(info.BytesPerPixel), writer.Pointer, info.Stride);
        }
        catch
        {
            writer.Dispose();
            throw;
        }
    }

    /// <summary>
    /// 发布<see cref="Output"/>准备的结果。若OpenCV因尺寸或类型不符重新分配了目标Mat，
    /// 结果不在缓冲区里：此时校验尺寸后复制一次。
    /// </summary>
    internal static IImageSource Publish(FrameWriter writer, Mat output)
    {
        using (writer)
        {
            if (output.Data != writer.Pointer)
            {
                var info = writer.Info;
                if (output.Rows != info.Height || output.Cols != info.Width || output.Type() != MatType.CV_8UC(info.BytesPerPixel))
                {
                    throw new InvalidOperationException("OpenCV output does not match the prepared image.");
                }

                CopyRows(output, writer.Pointer, info.Stride, info.Height);
            }

            return writer.Publish();
        }
    }

    /// <summary>Gray8原样克隆，其余按BGR转灰度。</summary>
    internal static Mat Gray(Mat image)
    {
        return image.Channels() == 1 ? image.Clone() : Convert(image, ColorConversionCodes.BGR2GRAY);
    }

    /// <summary>把OpenCV结果复制为中立图像：一次逐行复制进缓冲池，不经过中间托管数组。</summary>
    internal static IImageSource Buffer(Mat image)
    {
        var info = new ImageInfo(
            image.Cols,
            image.Rows,
            image.Channels() == 1 ? EPixelLayout.Gray8 : EPixelLayout.Bgr24
        );
        using var writer = VisionImage.CreateWriter(info, clear: false);
        CopyRows(image, writer.Pointer, info.Stride, info.Height);
        return writer.Publish();
    }

    private static unsafe void CopyRows(Mat image, IntPtr destination, int stride, int rows)
    {
        byte* to = (byte*)destination;
        if (image.IsContinuous())
        {
            long total = (long)stride * rows;
            System.Buffer.MemoryCopy((void*)image.Data, to, total, total);
            return;
        }

        for (int y = 0; y < rows; y++)
        {
            System.Buffer.MemoryCopy((void*)image.Ptr(y), to + (long)y * stride, stride, stride);
        }
    }

    internal static Mat Ink(Mat gray, int threshold)
    {
        var result = new Mat();
        try
        {
            Cv2.Threshold(gray, result, threshold - 1, 255, ThresholdTypes.BinaryInv);
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    internal static unsafe Mat Otsu(Mat image)
    {
        using var gray = Gray(image);
        var histogram = new int[256];
        for (int y = 0; y < gray.Rows; y++)
        {
            byte* row = (byte*)gray.Ptr(y);
            for (int x = 0; x < gray.Cols; x++)
            {
                histogram[row[x]]++;
            }
        }

        long n = (long)gray.Rows * gray.Cols,
            sum = 0;
        int low = 0,
            high = 255;
        for (int i = 0; i < 256; i++)
        {
            sum += histogram[i];
            if (sum > Math.Floor((n - 1) * .02))
            {
                low = i;
                break;
            }
        }

        sum = 0;
        for (int i = 0; i < 256; i++)
        {
            sum += histogram[i];
            if (sum > Math.Floor((n - 1) * .98))
            {
                high = i;
                break;
            }
        }

        if (high - low < 12)
        {
            return new Mat(gray.Rows, gray.Cols, MatType.CV_8UC1, Scalar.All(0));
        }

        var output = new Mat();
        try
        {
            Cv2.Threshold(gray, output, 0, 255, ThresholdTypes.BinaryInv | ThresholdTypes.Otsu);
            return output;
        }
        catch
        {
            output.Dispose();
            throw;
        }
    }

    private static Mat Convert(Mat image, ColorConversionCodes mode)
    {
        var output = new Mat();
        try
        {
            Cv2.CvtColor(image, output, mode);
            return output;
        }
        catch
        {
            output.Dispose();
            throw;
        }
    }
}
