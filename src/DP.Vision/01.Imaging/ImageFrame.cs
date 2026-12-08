using System;

namespace DP.Vision;

/// <summary>具有原图身份的只读图像租约；同一身份只能表示同一份像素内容。</summary>
public sealed class ImageFrame : IDisposable
{
    /// <summary>保留独立图像租约，调用者仍拥有输入句柄。</summary>
    /// <param name="frameId">原图内容身份；重新采集或修改像素必须换身份。</param>
    /// <param name="image">借用的只读图像。</param>
    public ImageFrame(string frameId, IImageSource image) : this(frameId, image, string.Empty)
    {
    }

    /// <summary>保留独立图像租约并记录拍摄来源。</summary>
    /// <param name="frameId">原图内容身份；重新采集或修改像素必须换身份。</param>
    /// <param name="image">借用的只读图像。</param>
    /// <param name="sourceId">拍摄来源（相机/逻辑源）身份；未知时为空。</param>
    public ImageFrame(string frameId, IImageSource image, string sourceId)
    {
        if (!Identity.IsValid(frameId))
            throw new ArgumentException("Invalid frame identity.", nameof(frameId));
        FrameId = frameId;
        SourceId = (sourceId ?? throw new ArgumentNullException(nameof(sourceId))).Trim();
        Image = (image ?? throw new ArgumentNullException(nameof(image))).Retain();
    }

    /// <summary>原图身份。</summary>
    public string FrameId { get; }

    /// <summary>
    /// 拍摄来源（相机/逻辑源）身份，标定据此确认“这张图来自标定过的那台相机”；未知时为空。
    /// 像素几何不变的派生图（预处理、滤波、灰度转换）沿用来源；几何改变的派生图（几何变换、去畸变）必须换成新的来源身份或清空，
    /// 因为原相机的标定不再适用。
    /// </summary>
    public string SourceId { get; }

    /// <summary>借用图像；消费者不得释放此句柄，需要独立生命周期时调用Retain。</summary>
    public IImageSource Image { get; }

    /// <summary>创建独立帧租约。</summary>
    /// <returns>调用者释放的新句柄。</returns>
    public ImageFrame Retain() => new ImageFrame(FrameId, Image, SourceId);

    /// <summary>释放本帧拥有的图像租约。</summary>
    public void Dispose() => Image.Dispose();
}
