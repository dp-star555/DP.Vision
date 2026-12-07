using System;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>为展示生成摆正的ROI副本；读取和质量测量仍可在原图精确掩膜上运行。</summary>
public sealed class LocatedRoiPreview : IDisposable
{
    private LocatedRoiPreview(IImageSource image, CoordinateMatrix2D previewToImage, string sourceFrameId)
    {
        Image = image;
        PreviewToImage = previewToImage;
        SourceFrameId = sourceFrameId;
    }

    /// <summary>预览对象拥有的摆正图像租约；调用方不要单独释放，需独立生命周期时调用Retain。</summary>
    public IImageSource Image { get; }
    /// <summary>预览像素边界坐标到原图像素边界坐标的映射，不能用预览坐标直接标注原图。</summary>
    public CoordinateMatrix2D PreviewToImage { get; }
    /// <summary>本次预览所对应的原图身份。</summary>
    public string SourceFrameId { get; }

    /// <summary>在局部坐标中裁取轴对齐矩形，用最近邻采样生成展示副本；不替代原图检测证据。</summary>
    /// <param name="frame">原图及其帧身份。</param>
    /// <param name="coordinates">同帧的局部到原图定位坐标系。</param>
    /// <param name="localBounds">局部整数边界矩形，单位为局部坐标单位，每单位采样一个预览像素。</param>
    /// <param name="token">协作式取消。</param>
    /// <returns>调用方负责释放的摆正图像。</returns>
    public static LocatedRoiPreview Create(ImageFrame frame, VisionCoordinateSystem coordinates,
        PixelBounds localBounds, CancellationToken token = default)
    {
        if (frame == null) throw new ArgumentNullException(nameof(frame));
        if (coordinates == null) throw new ArgumentNullException(nameof(coordinates));
        coordinates.ValidateFrame(frame);
        if (localBounds.Width < 1 || localBounds.Height < 1) throw new ArgumentOutOfRangeException(nameof(localBounds));
        var matrix = coordinates.LocalToImage;
        var origin = matrix.Map(new Coordinate2D(localBounds.X, localBounds.Y));
        var previewToImage = CoordinateMatrix2D.FromAffine(matrix.M11, matrix.M12, origin.X,
            matrix.M21, matrix.M22, origin.Y);
        return new LocatedRoiPreview(AffineImageResampler.Nearest(frame.Image, previewToImage,
            localBounds.Width, localBounds.Height, token), previewToImage, frame.FrameId);
    }

    /// <summary>
    /// 把原图中的（可旋转）矩形摆正裁成独立图像，采样间距为一个原图像素：输出宽高取矩形宽高四舍五入，
    /// 输出 X 轴沿矩形角度方向。用于网络推理、字符验证等只接受矩形输入的算子跟随定位。
    /// 矩形必须完全在原图内，越界拒绝而不是填充。
    /// </summary>
    /// <param name="frame">原图及其帧身份。</param>
    /// <param name="imageRectangle">原图像素边界坐标中的矩形。</param>
    /// <param name="interpolation">插值方式。</param>
    /// <param name="token">协作式取消。</param>
    /// <returns>调用方负责释放的摆正图像；<see cref="PreviewToImage"/> 把裁图坐标换回原图。</returns>
    public static LocatedRoiPreview Straighten(ImageFrame frame, RectangleGeometry imageRectangle,
        EImageInterpolation interpolation = EImageInterpolation.Bilinear, CancellationToken token = default)
    {
        if (frame == null) throw new ArgumentNullException(nameof(frame));
        if (imageRectangle == null) throw new ArgumentNullException(nameof(imageRectangle));
        int width = Math.Max(1, (int)Math.Round(imageRectangle.Width)), height = Math.Max(1, (int)Math.Round(imageRectangle.Height));
        double sx = imageRectangle.Width / width, sy = imageRectangle.Height / height;
        double co = Math.Cos(imageRectangle.Angle), si = Math.Sin(imageRectangle.Angle);
        // 裁图 (u,v) → 原图：中心 + R(angle)·((u − W/2)·sx, (v − H/2)·sy)。
        double ox = imageRectangle.Center.X - (co * width / 2 * sx - si * height / 2 * sy);
        double oy = imageRectangle.Center.Y - (si * width / 2 * sx + co * height / 2 * sy);
        var previewToImage = CoordinateMatrix2D.FromAffine(co * sx, -si * sy, ox, si * sx, co * sy, oy);
        try
        {
            var image = interpolation == EImageInterpolation.Nearest
                ? AffineImageResampler.Nearest(frame.Image, previewToImage, width, height, token)
                : AffineImageResampler.Bilinear(frame.Image, previewToImage, width, height, token);
            return new LocatedRoiPreview(image, previewToImage, frame.FrameId);
        }
        catch (ArgumentException ex) when (ex.ParamName == "outputToSource")
        {
            throw new InvalidOperationException("摆正范围超出图像，请把范围画在图像内（跟随定位时注意工件偏移后的位置）。", ex);
        }
    }

    /// <summary>释放摆正预览副本。</summary>
    public void Dispose() => Image.Dispose();
}
