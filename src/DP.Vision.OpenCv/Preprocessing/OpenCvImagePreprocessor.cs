using System;
using System.Threading;
using DP.Vision.Algorithms;
using OpenCvSharp;

namespace DP.Vision.OpenCv;

/// <summary>真实OpenCV整图预处理；输入像素预算1600万，不进行隐藏格式或坐标转换。</summary>
public sealed class OpenCvImagePreprocessor : IImagePreprocessor
{
    /// <inheritdoc/>
    public IImageSource Process(IImageSource image, ImagePreprocessingOptions options, CancellationToken token = default)
    {
        if (image == null) throw new ArgumentNullException(nameof(image));
        if (options == null) throw new ArgumentNullException(nameof(options));
        token.ThrowIfCancellationRequested();
        var info = image.Info;
        if ((long)info.Width * info.Height > 16777216) throw new ArgumentException("Image exceeds preprocessing pixel budget.");
        if (options.Operation == EImagePreprocessing.Grayscale)
        {
            if (info.Layout == EPixelLayout.Gray16) throw new NotSupportedException("Use explicit Gray16ToGray8 gain/offset.");
            // 图像不可变：已是灰度时共享同一份像素。
            if (info.Layout == EPixelLayout.Gray8) return image.Retain();
            using var color = CvPixels.Borrow(image);
            var grayInfo = new ImageInfo(info.Width, info.Height, EPixelLayout.Gray8);
            using var target = CvPixels.Output(grayInfo, out var grayWriter);
            var mode =
                info.Layout == EPixelLayout.Bgr24 ? ColorConversionCodes.BGR2GRAY
                : info.Layout == EPixelLayout.Rgb24 ? ColorConversionCodes.RGB2GRAY
                : info.Layout == EPixelLayout.Bgra32 ? ColorConversionCodes.BGRA2GRAY
                : ColorConversionCodes.RGBA2GRAY;
            Cv2.CvtColor(color, target, mode);
            token.ThrowIfCancellationRequested();
            return CvPixels.Publish(grayWriter, target);
        }
        bool sixteen = options.Operation == EImagePreprocessing.Gray16ToGray8;
        if (info.Layout != (sixteen ? EPixelLayout.Gray16 : EPixelLayout.Gray8))
            throw new NotSupportedException("Preprocessing requires the explicitly selected grayscale depth.");
        // 输入借用原图内存，输出直接写进缓冲池里的新图：整个节点不复制像素。
        using var input = CvPixels.Borrow(image);
        using var output = CvPixels.Output(new ImageInfo(info.Width, info.Height, EPixelLayout.Gray8), out var writer);
        token.ThrowIfCancellationRequested();
        switch (options.Operation)
        {
            case EImagePreprocessing.Invert: Cv2.BitwiseNot(input, output); break;
            case EImagePreprocessing.Gaussian:
                Cv2.GaussianBlur(input, output, new Size(options.KernelSize, options.KernelSize), options.Sigma, options.Sigma, BorderTypes.Reflect101); break;
            case EImagePreprocessing.Median: Cv2.MedianBlur(input, output, options.KernelSize); break;
            default: input.ConvertTo(output, MatType.CV_8UC1, options.Gain, options.Offset); break;
        }
        token.ThrowIfCancellationRequested();
        return CvPixels.Publish(writer, output);
    }
}
