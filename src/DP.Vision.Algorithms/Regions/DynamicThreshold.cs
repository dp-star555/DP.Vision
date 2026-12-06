using System;
using System.ComponentModel;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>动态阈值选取的像素。</summary>
public enum EDynamicThresholdPolarity
{
    /// <summary>比局部均值亮至少偏差的像素（亮缺陷）。</summary>
    [Description("亮于背景")]
    Light,
    /// <summary>比局部均值暗至少偏差的像素（暗缺陷）。</summary>
    [Description("暗于背景")]
    Dark,
    /// <summary>与局部均值相差至少偏差的像素。</summary>
    [Description("亮或暗")]
    Both
}

/// <summary>
/// 动态（局部）阈值：把每个像素与它邻域的均值比较，用于光照不均的表面上找比周围亮或暗的缺陷。
/// <para>局部均值 m = round(以该像素为中心 (2r+1)×(2r+1) 窗口的平均灰度)，窗口取自整幅图（不受矩形范围截断），
/// 越过图像边界时按镜像取值且不重复边缘像素（…cb|abc…）。窗口像素数为奇数，均值不会恰好落在 .5 上，各引擎舍入一致。</para>
/// <para>选取：亮 g − m ≥ 偏差；暗 m − g ≥ 偏差；亮或暗 |g − m| ≥ 偏差。结果限定在矩形范围（与可选掩码的交集）内。</para>
/// </summary>
[VisionCapability("region.dynamic-threshold", VisionDomains.Region, "动态阈值")]
public interface IRegionDynamicThreshold
{
    /// <summary>动态阈值分割。</summary>
    /// <param name="frame">借用的 Gray8 帧。</param><param name="bounds">原图矩形范围。</param>
    /// <param name="radius">均值窗口半径 1..255 且小于图像宽高，窗口边长 2r+1；应大于要找的缺陷尺寸。</param>
    /// <param name="offset">偏差 1..255。</param><param name="polarity">选取亮、暗或两者。</param>
    /// <param name="mask">可选原图 Region，与矩形取交集。</param><param name="token">取消。</param>
    /// <returns>同帧精确 Region，可为空。</returns>
    RegionAnalysisResult Threshold(ImageFrame frame, PixelBounds bounds, int radius, int offset, EDynamicThresholdPolarity polarity,
        RegionGeometry? mask = null, CancellationToken token = default);
}

/// <summary>两个引擎共用的参数检查。</summary>
public static class DynamicThresholdChecks
{
    /// <summary>检查参数。</summary>
    public static void Validate(ImageFrame frame, PixelBounds bounds, int radius, int offset, EDynamicThresholdPolarity polarity, RegionGeometry? mask)
    {
        if (frame == null) throw new ArgumentNullException(nameof(frame));
        VisionImage.RequireGray8(frame.Image, "动态阈值");
        if (!bounds.Fits(frame.Image)) throw new ArgumentOutOfRangeException(nameof(bounds));
        if (radius < 1 || radius > 255) throw new ArgumentOutOfRangeException(nameof(radius), "窗口半径必须为1..255。");
        if (radius >= Math.Min(frame.Image.Info.Width, frame.Image.Info.Height)) throw new ArgumentOutOfRangeException(nameof(radius), "窗口半径必须小于图像宽和高。");
        if (offset < 1 || offset > 255) throw new ArgumentOutOfRangeException(nameof(offset), "偏差必须为1..255。");
        if (!Enum.IsDefined(typeof(EDynamicThresholdPolarity), polarity)) throw new ArgumentOutOfRangeException(nameof(polarity));
        if ((long)frame.Image.Info.Width * frame.Image.Info.Height > 16777216) throw new ArgumentException("Region pixel budget exceeded.");
        InspectionMask.Validate(mask, frame.Image);
    }

    /// <summary>窗口需要的原图范围：矩形向外扩 r 并裁到图内。</summary>
    public static PixelBounds Support(PixelBounds bounds, int radius, int width, int height)
    {
        int x0 = Math.Max(0, bounds.X - radius), y0 = Math.Max(0, bounds.Y - radius);
        int x1 = Math.Min(width, bounds.X + bounds.Width + radius), y1 = Math.Min(height, bounds.Y + bounds.Height + radius);
        return new PixelBounds(x0, y0, x1 - x0, y1 - y0);
    }
}
