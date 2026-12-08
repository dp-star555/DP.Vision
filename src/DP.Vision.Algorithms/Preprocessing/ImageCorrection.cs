using System;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>
/// 平场校正模型：由白参考（均匀照明下的空场图）和可选暗参考（遮光图）得到逐像素增益，
/// 校正 = 饱和到 0..255 的 round((g − 暗)·增益)，增益 = min(最大增益, 目标 / max(白 − 暗, 1))。
/// 模型是与引擎无关的数据，制作一次后可保存、复用；引擎按模型实例缓存自己的内部表示。
/// </summary>
public sealed class FlatFieldModel
{
    private readonly float[] _gain;
    private readonly byte[]? _dark;

    private FlatFieldModel(int width, int height, float[] gain, byte[]? dark, double target)
    { Width = width; Height = height; _gain = gain; _dark = dark; Target = target; }

    /// <summary>宽。</summary>
    public int Width { get; }
    /// <summary>高。</summary>
    public int Height { get; }
    /// <summary>校正后均匀区域的目标灰度。</summary>
    public double Target { get; }
    /// <summary>复制逐像素增益（行优先，Width×Height）；引擎制作内部表示时调用一次。</summary>
    public float[] CopyGain() => (float[])_gain.Clone();
    /// <summary>复制暗参考（行优先）；没有暗参考时为 null。</summary>
    public byte[]? CopyDark() => (byte[]?)_dark?.Clone();
    /// <summary>是否有暗参考。</summary>
    public bool HasDark => _dark != null;

    /// <summary>由参考图制作模型。</summary>
    /// <param name="white">白参考，Gray8；多张平均后的效果更好。</param>
    /// <param name="dark">可选暗参考，Gray8，同尺寸。</param>
    /// <param name="target">目标灰度 1..255；0 表示取 (白 − 暗) 的平均值。</param>
    /// <param name="maximumGain">增益上限 1..64，防止坏点或暗角被放大成噪声。</param>
    /// <param name="token">取消。</param>
    public static FlatFieldModel Create(IImageSource white, IImageSource? dark = null, double target = 0, double maximumGain = 4, CancellationToken token = default)
    {
        if (white == null) throw new ArgumentNullException(nameof(white));
        VisionImage.RequireGray8(white, "平场校正白参考");
        if (dark != null)
        {
            VisionImage.RequireGray8(dark, "平场校正暗参考");
            if (dark.Info.Width != white.Info.Width || dark.Info.Height != white.Info.Height) throw new ArgumentException("暗参考与白参考尺寸必须一致。");
        }
        if (double.IsNaN(target) || target < 0 || target > 255) throw new ArgumentOutOfRangeException(nameof(target), "目标灰度必须为0..255。");
        if (double.IsNaN(maximumGain) || maximumGain < 1 || maximumGain > 64) throw new ArgumentOutOfRangeException(nameof(maximumGain), "增益上限必须为1..64。");
        int width = white.Info.Width, height = white.Info.Height;
        if ((long)width * height > 16777216) throw new ArgumentException("参考图超过1600万像素预算。");
        var whiteRow = new byte[width]; var darkRow = new byte[width];
        var difference = new int[width * height]; var darkPixels = dark == null ? null : new byte[width * height];
        double sum = 0;
        for (int y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            white.CopyTo(y * white.Info.Stride, whiteRow, 0, width);
            if (dark != null) { dark.CopyTo(y * dark.Info.Stride, darkRow, 0, width); Buffer.BlockCopy(darkRow, 0, darkPixels!, y * width, width); }
            for (int x = 0; x < width; x++)
            {
                int d = whiteRow[x] - (dark == null ? 0 : darkRow[x]);
                difference[y * width + x] = d; sum += Math.Max(0, d);
            }
        }
        double goal = target > 0 ? target : sum / ((double)width * height);
        if (goal < 1) throw new ArgumentException("白参考太暗（减去暗参考后平均不足1个灰度级），无法制作平场模型。");
        var gain = new float[width * height];
        for (int i = 0; i < gain.Length; i++) gain[i] = (float)Math.Min(maximumGain, goal / Math.Max(difference[i], 1));
        return new FlatFieldModel(width, height, gain, darkPixels, goal);
    }

    /// <summary>托管参考：单个像素的校正值（供测试和不追求速度的场合）。</summary>
    public byte Correct(int index, byte gray)
    {
        double value = (gray - (_dark == null ? 0 : _dark[index])) * (double)_gain[index];
        return (byte)Math.Max(0, Math.Min(255, Math.Round(value, MidpointRounding.AwayFromZero)));
    }
}

/// <summary>平场校正：消除镜头暗角和照明不均。结果允许与 <see cref="FlatFieldModel.Correct"/> 相差 ±1 个灰度级（舍入方式不同）。</summary>
[VisionCapability("image.flat-field", VisionDomains.Image, "平场校正")]
public interface IFlatFieldCorrector
{
    /// <summary>校正一幅图。</summary>
    /// <param name="image">借用的 Gray8 图像，尺寸与模型一致。</param><param name="model">平场模型。</param><param name="token">取消。</param>
    /// <returns>调用方拥有的新 Gray8 图像。</returns>
    IImageSource Correct(IImageSource image, FlatFieldModel model, CancellationToken token = default);
}

/// <summary>
/// 高斯带通（频带）滤波：输出 = 饱和到 0..255 的 round(增益·(L − H) + 偏置)，
/// L = 低通σ &gt; 0 时为 σ=低通σ 的高斯平滑结果，否则为原图；H = 高通σ &gt; 0 时为 σ=高通σ 的高斯平滑结果，否则为 0。
/// <list type="bullet">
/// <item>平滑：低通σ &gt; 0、高通σ = 0。</item>
/// <item>去背景/去光照不均（高通）：低通σ = 0、高通σ 取比缺陷大几倍的值，偏置 128。</item>
/// <item>带通（突出某一尺度的纹理或缺陷）：0 &lt; 低通σ &lt; 高通σ，偏置 128。</item>
/// </list>
/// 高斯为连续高斯核，图像边界按镜像且不重复边缘像素延拓。大 σ 时引擎可以用降采样、频域等近似，
/// 契约要求与精确卷积相差不超过 2 个灰度级（增益为 1 时），一致性测试按此验收。
/// </summary>
[VisionCapability("image.band-pass", VisionDomains.Image, "频带滤波")]
public interface IImageBandPassFilter
{
    /// <summary>滤波。</summary>
    /// <param name="image">借用的 Gray8 图像。</param>
    /// <param name="lowPassSigma">低通 σ，0 或 0.3..200。</param><param name="highPassSigma">高通 σ，0 或大于低通 σ 且 ≤ 200。</param>
    /// <param name="gain">增益，有限数。</param><param name="offset">偏置，有限数。</param><param name="token">取消。</param>
    /// <returns>调用方拥有的新 Gray8 图像。</returns>
    IImageSource Filter(IImageSource image, double lowPassSigma, double highPassSigma, double gain = 1, double offset = 0, CancellationToken token = default);
}

/// <summary>两个引擎共用的参数检查。</summary>
public static class ImageCorrectionChecks
{
    /// <summary>检查平场校正参数。</summary>
    public static void FlatField(IImageSource image, FlatFieldModel model)
    {
        if (image == null) throw new ArgumentNullException(nameof(image));
        if (model == null) throw new ArgumentNullException(nameof(model));
        VisionImage.RequireGray8(image, "平场校正");
        if (image.Info.Width != model.Width || image.Info.Height != model.Height) throw new ArgumentException("图像尺寸与平场模型不一致。");
    }

    /// <summary>检查带通参数。</summary>
    public static void BandPass(IImageSource image, double lowPassSigma, double highPassSigma, double gain, double offset)
    {
        if (image == null) throw new ArgumentNullException(nameof(image));
        VisionImage.RequireGray8(image, "频带滤波");
        if ((long)image.Info.Width * image.Info.Height > 16777216) throw new ArgumentException("输入超过1600万像素预算。");
        static bool Valid(double sigma) => sigma == 0 || sigma >= .3 && sigma <= 200;
        if (!Valid(lowPassSigma)) throw new ArgumentOutOfRangeException(nameof(lowPassSigma), "σ必须为0或0.3..200。");
        if (!Valid(highPassSigma)) throw new ArgumentOutOfRangeException(nameof(highPassSigma), "σ必须为0或0.3..200。");
        if (lowPassSigma == 0 && highPassSigma == 0) throw new ArgumentException("低通σ和高通σ不能都为0。");
        if (highPassSigma > 0 && highPassSigma <= lowPassSigma) throw new ArgumentException("高通σ必须大于低通σ。", nameof(highPassSigma));
        if (double.IsNaN(gain) || double.IsInfinity(gain) || double.IsNaN(offset) || double.IsInfinity(offset)) throw new ArgumentException("增益和偏置必须为有限数。");
    }
}
