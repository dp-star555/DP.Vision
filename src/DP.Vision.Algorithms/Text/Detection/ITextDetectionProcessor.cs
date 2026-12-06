using System.Collections.Generic;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>
/// 文字检测的图像侧处理：把原图准备成检测模型输入，把模型输出的文字概率图变成原图坐标的文本候选。
/// 与推理引擎分开，推理实现（如 ONNX）不必依赖图像库。
/// </summary>
[VisionCapability("text.detect-process", VisionDomains.Recognition, "文字检测前后处理")]
public interface ITextDetectionProcessor
{
    /// <summary>缩放、转三通道并归一化，保留原图几何。</summary>
    /// <param name="image">借用的不可变原图（Gray8 或 Bgr24）。</param>
    /// <param name="token">协作式取消标记。</param>
    TextDetectionInput Prepare(IImageSource image, CancellationToken token = default);

    /// <summary>从概率图提取原图坐标的水平文本候选，按先 Y 后 X 排序。</summary>
    /// <param name="map">模型输出的概率图。</param>
    /// <param name="token">协作式取消标记。</param>
    IReadOnlyList<PixelBounds> Extract(TextProbabilityMap map, CancellationToken token = default);
}
