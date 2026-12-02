using System;

namespace DP.Vision.Algorithms;

/// <summary>文字检测模型的输入：已缩放、归一化的连续 3 通道 NCHW 张量，带回到原图的几何映射。</summary>
/// <remarks>缩放、通道顺序与归一化由检测处理实现按模型约定完成；本类只承载数据并校验形状。</remarks>
public sealed class TextDetectionInput
{
    private readonly float[] _values;

    /// <summary>复制输入张量及几何映射。</summary>
    /// <param name="width">模型输入宽度。</param><param name="height">模型输入高度。</param>
    /// <param name="imageWidth">缩放前原图宽度。</param><param name="imageHeight">缩放前原图高度。</param>
    /// <param name="values">通道优先的连续浮点值，长度为 3×height×width，均为有限值。</param>
    public TextDetectionInput(int width, int height, int imageWidth, int imageHeight, float[] values)
    {
        if (width < 1 || height < 1 || imageWidth < 1 || imageHeight < 1) throw new ArgumentOutOfRangeException(nameof(width));
        if (values == null) throw new ArgumentNullException(nameof(values));
        if (values.Length != 3L * width * height) throw new ArgumentException("检测输入张量尺寸不符。", nameof(values));
        foreach (var v in values) if (float.IsNaN(v) || float.IsInfinity(v)) throw new ArgumentException("检测输入含非有限值。", nameof(values));
        Width = width; Height = height; ImageWidth = imageWidth; ImageHeight = imageHeight;
        _values = (float[])values.Clone();
    }

    /// <summary>模型输入宽度。</summary>
    public int Width { get; }

    /// <summary>模型输入高度。</summary>
    public int Height { get; }

    /// <summary>缩放前原图宽度。</summary>
    public int ImageWidth { get; }

    /// <summary>缩放前原图高度。</summary>
    public int ImageHeight { get; }

    /// <summary>导出独立的 NCHW 缓冲区。</summary>
    public float[] CopyValues() => (float[])_values.Clone();
}
