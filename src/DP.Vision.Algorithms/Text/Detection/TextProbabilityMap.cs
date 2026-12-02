using System;

namespace DP.Vision.Algorithms;

/// <summary>文字检测模型输出的逐像素文字概率图（模型输入尺寸），带回到原图的几何映射。</summary>
public sealed class TextProbabilityMap
{
    /// <summary>概率图像素数上限，超出即拒绝，避免无界内存。</summary>
    public const long MaxCount = 4_000_000;

    private readonly float[] _values;

    /// <summary>复制概率图并校验取值在 [0,1]。</summary>
    /// <param name="width">概率图宽度。</param><param name="height">概率图高度。</param>
    /// <param name="imageWidth">缩放前原图宽度。</param><param name="imageHeight">缩放前原图高度。</param>
    /// <param name="values">行主序概率值，长度为 width×height。</param>
    public TextProbabilityMap(int width, int height, int imageWidth, int imageHeight, float[] values)
    {
        if (width < 1 || height < 1 || imageWidth < 1 || imageHeight < 1) throw new ArgumentOutOfRangeException(nameof(width));
        if (values == null) throw new ArgumentNullException(nameof(values));
        if ((long)width * height > MaxCount) throw new ArgumentOutOfRangeException(nameof(width), "概率图超过像素预算。");
        if (values.Length != (long)width * height) throw new ArgumentException("概率图尺寸不符。", nameof(values));
        foreach (var v in values) if (float.IsNaN(v) || v < 0 || v > 1) throw new ArgumentException("概率值超出 [0,1]。", nameof(values));
        Width = width; Height = height; ImageWidth = imageWidth; ImageHeight = imageHeight;
        _values = (float[])values.Clone();
    }

    /// <summary>概率图宽度。</summary>
    public int Width { get; }

    /// <summary>概率图高度。</summary>
    public int Height { get; }

    /// <summary>缩放前原图宽度。</summary>
    public int ImageWidth { get; }

    /// <summary>缩放前原图高度。</summary>
    public int ImageHeight { get; }

    /// <summary>导出独立的概率值副本。</summary>
    public float[] CopyValues() => (float[])_values.Clone();
}
