using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using DP.Vision.Algorithms;

namespace DP.Vision.OpenCv;

/// <summary>
/// 动态模板（运行时绑定的模板图像）的金字塔定位：用整张模板图即时制作形状或 NCC 金字塔模型，再走与模板资源相同的粗到精搜索。
/// <para>
/// 设计要点：旧的 <see cref="OpenCvTemplatePoseLocator"/> 在全分辨率上逐角度做带掩码平方差，256×256 模板在 5MP 整图上单个角度约 230 ms，
/// 角度范围一大就是秒级并超出预算；这里与资源模式的金字塔引擎共用搜索（5MP 整图 ±180° 约 15～60 ms），分数语义与对应资源引擎相同。
/// 模型按模板内容签名（SHA-256）缓存最近一份，模板不变的连续调用不重复制作；模板每帧都变时制作开销约等于一次搜索。
/// 与旧引擎相同：模板参考为整张模板中心，结果的模板身份为模板帧标识。
/// </para>
/// </summary>
public sealed class OpenCvPyramidTemplatePoseLocator : ITemplatePoseLocator, IDisposable
{
    private readonly EOpenCvPyramidTemplateKind _kind;
    private readonly object _gate = new object();
    private string? _signature;
    private IPreparedVisionTemplateMatcher? _matcher;

    /// <summary>创建指定种类的动态模板定位。</summary>
    public OpenCvPyramidTemplatePoseLocator(EOpenCvPyramidTemplateKind kind)
    {
        if (!Enum.IsDefined(typeof(EOpenCvPyramidTemplateKind), kind)) throw new ArgumentOutOfRangeException(nameof(kind));
        _kind = kind;
    }

    /// <summary>注册标识。</summary>
    public static string ImplementationIdOf(EOpenCvPyramidTemplateKind kind) => kind == EOpenCvPyramidTemplateKind.Shape ? "opencv.template-pose-shape" : "opencv.template-pose-ncc";

    /// <summary>已制作的模型次数（诊断与测试用）。</summary>
    public int ModelBuilds { get; private set; }

    /// <inheritdoc/>
    public TemplatePoseResult Locate(ImageFrame frame, ImageFrame template, PixelBounds bounds, TemplatePoseOptions options, CancellationToken token = default, RegionGeometry? regionMask = null)
    {
        if (frame == null) throw new ArgumentNullException(nameof(frame));
        if (template == null) throw new ArgumentNullException(nameof(template));
        if (options == null) throw new ArgumentNullException(nameof(options));
        if (!bounds.Fits(frame.Image)) throw new ArgumentOutOfRangeException(nameof(bounds));
        VisionImage.RequireGray8(frame.Image, "模板匹配"); VisionImage.RequireGray8(template.Image, "模板匹配的模板图像");
        var info = template.Image.Info;
        var reference = TemplateReference.FromImage(template.Image, new PixelBounds(0, 0, info.Width, info.Height), token);
        lock (_gate)
        {
            if (_matcher == null || _signature != reference.Signature)
            {
                var definition = new VisionTemplateDefinition
                {
                    SourceWidth = info.Width, SourceHeight = info.Height, X = 0, Y = 0, Width = info.Width, Height = info.Height,
                    OriginX = info.Width / 2d, OriginY = info.Height / 2d, ReferenceIdentity = template.FrameId
                };
                var factory = new OpenCvPyramidTemplateFactory(_kind);
                // 制作与预览准备都是同步完成的 Task，直接取结果不会阻塞线程池。
                var build = new OpenCvPyramidTemplateBuilder(factory.ImplementationId, _kind)
                    .BuildAsync(new VisionTemplateBuildRequest(template, definition, null, new Dictionary<string, string>()), token).GetAwaiter().GetResult();
                var matcher = (IPreparedVisionTemplateMatcher)factory.PreparePreviewAsync(build, token).GetAwaiter().GetResult().Instance;
                (_matcher as IDisposable)?.Dispose();
                _matcher = matcher; _signature = reference.Signature; ModelBuilds++;
            }
            var result = _matcher.Match(frame, bounds, options, regionMask, token);
            return TemplatePoseResult.Create(frame.FrameId, template.FrameId, result.Score,
                result.Matches.Select(m => (m.Transform, m.Score)).ToArray(), reference, result.ModelContours);
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (_gate) { (_matcher as IDisposable)?.Dispose(); _matcher = null; _signature = null; }
    }
}
