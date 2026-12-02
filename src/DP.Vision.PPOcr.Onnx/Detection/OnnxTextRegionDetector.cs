using System;
using System.Collections.Generic;
using System.Threading;
using DP.Vision.Algorithms;

namespace DP.Vision.PPOcr.Onnx;

/// <summary>PP-OCR DB 文字区域检测：宿主选择的处理实现准备输入、提取候选，本类只负责 ONNX 推理。</summary>
/// <remarks>调用与释放串行执行；取消是协作式的，不强制中断原生推理。</remarks>
public sealed class OnnxTextRegionDetector : ITextRegionDetector
{
    private readonly PPOcrDetectionTask _task;
    private readonly ITextDetectionProcessor _processor;

    /// <summary>加载本地检测模型快照。</summary>
    /// <param name="modelPath">PP-OCR DB 检测 ONNX 模型路径。</param>
    /// <param name="processor">宿主选择的前后处理实现，不由本检测器拥有。</param>
    /// <param name="expectedSha256">可选的预期模型哈希，不匹配时拒绝加载。</param>
    public OnnxTextRegionDetector(string modelPath, ITextDetectionProcessor processor, string? expectedSha256 = null)
    {
        _processor = processor ?? throw new ArgumentNullException(nameof(processor));
        if (string.IsNullOrWhiteSpace(modelPath)) throw new ArgumentException("需要检测模型路径。", nameof(modelPath));
        _task = new PPOcrDetectionTask(modelPath);
        if (expectedSha256 != null && !string.Equals(expectedSha256, _task.ModelIdentity, StringComparison.OrdinalIgnoreCase))
        {
            _task.Dispose();
            throw new ArgumentException("检测模型SHA256不匹配。", nameof(expectedSha256));
        }
    }

    /// <inheritdoc/>
    public string ModelIdentity => _task.ModelIdentity;

    /// <inheritdoc/>
    public IReadOnlyList<PixelBounds> Detect(IImageSource image, CancellationToken token = default)
    {
        if (image == null) throw new ArgumentNullException(nameof(image));
        var input = _processor.Prepare(image, token);
        var output = _task.Detect(new PPOcrDetectionInput(input.Width, input.Height, input.ImageWidth, input.ImageHeight, input.CopyValues()), token);
        var map = new TextProbabilityMap(output.Width, output.Height, output.ImageWidth, output.ImageHeight, output.CopyValues());
        return _processor.Extract(map, token);
    }

    /// <inheritdoc/>
    public void Dispose() => _task.Dispose();
}
