namespace DP.Vision;

/// <summary>
/// 可选能力：图像源能把自身像素内存直接借出（零拷贝）。
/// 统一通过<see cref="ImagePixels.AcquirePixels"/>调用，它会对不支持本接口的源自动退回复制。
/// </summary>
public interface IPixelMemorySource
{
    /// <summary>借出像素内存；借用期间图像不会被回收。</summary>
    /// <returns>必须Dispose的借用。</returns>
    PixelLease AcquirePixels();
}
