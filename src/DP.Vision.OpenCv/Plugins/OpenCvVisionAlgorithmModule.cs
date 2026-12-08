using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using DP.Vision.Algorithms;

namespace DP.Vision.OpenCv;

/// <summary>OpenCV 算法模块；登记不触发原生运算或加载模型。</summary>
public sealed class OpenCvVisionAlgorithmModule : IVisionAlgorithmModule
{
    /// <inheritdoc/>
    public string ExtensionId => "dp.vision.opencv";
    /// <inheritdoc/>
    public void Register(IVisionAlgorithmRegistration registrations)
    {
        if (registrations == null) throw new ArgumentNullException(nameof(registrations));
        Add<IImageFileReader>(registrations, "image-read", () => new OpenCvImageFileReader());
        Add<IImageFileWriter>(registrations, "image-write", () => new OpenCvImageFileWriter());
        Add<IImagePreprocessor>(registrations, "preprocess", () => new OpenCvImagePreprocessor());
        Add<IRegionProcessor>(registrations, "region", () => new OpenCvRegionProcessor());
        Add<IImageTransformer>(registrations, "transform", () => new OpenCvImageTransformer());
        Add<IImageArithmetic>(registrations, "arithmetic", () => new OpenCvImageArithmetic());
        Add<IImageHistogramProvider>(registrations, "histogram", () => new OpenCvImageHistogram());
        Add<IRegionDynamicThreshold>(registrations, "dynamic-threshold", () => new OpenCvDynamicThreshold());
        Add<IColorChannelExtractor>(registrations, "color-channel", () => new OpenCvColorChannelExtractor());
        Add<IColorExtractor>(registrations, "color-extract", () => new OpenCvColorExtractor());
        Add<IColorAnalyzer>(registrations, "color", () => new OpenCvColorAnalyzer());
        Add<IImageSharpnessMeter>(registrations, "sharpness", () => new OpenCvSharpnessMeter());
        Add<IImageAverager>(registrations, "average", () => new OpenCvImageAverager());
        Add<IFlatFieldCorrector>(registrations, "flat-field", () => new OpenCvFlatFieldCorrector());
        Add<IImageBandPassFilter>(registrations, "band-pass", () => new OpenCvBandPassFilter());
        Add<IVariationInspector>(registrations, "variation", () => new OpenCvVariationInspector());
        Add<IImageUndistorter>(registrations, "undistort", () => new OpenCvImageUndistorter());
        Add<ICalibrationTargetDetector>(registrations, "calibration-target", () => new OpenCvCalibrationTargetDetector());
        Add<ICameraCalibrator>(registrations, "camera-calibration", () => new OpenCvCameraCalibrator());
        Add<IBlobAnalyzer>(registrations, "blob", () => new OpenCvBlobAnalyzer());
        Add<IEdgeMeasurer>(registrations, "edges", () => new OpenCvEdgeMeasurer());
        Add<IContourExtractor>(registrations, "contours", () => new OpenCvContourExtractor());
        Add<ITemplateLocator>(registrations, "template", () => new OpenCvTemplateLocator());
        Add<ITemplatePoseLocator>(registrations, "template-pose", () => new OpenCvTemplatePoseLocator());
        foreach (var kind in new[] { EOpenCvPyramidTemplateKind.Shape, EOpenCvPyramidTemplateKind.Ncc })
            // 每个绑定独立实例：实例内缓存本节点模板的金字塔模型，多个节点共享会互相冲掉缓存。
            registrations.Add(new VisionAlgorithmDescriptor(OpenCvPyramidTemplatePoseLocator.ImplementationIdOf(kind), "OpenCV", "1",
                new VisionAlgorithmFactory<ITemplatePoseLocator>((configuration, dependencies, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    if (configuration.SettingsVersion != 1 || configuration.Settings.Count != 0) throw new ArgumentException("此实现只支持版本1的空初始化配置。");
                    _ = OpenCvSharp.Cv2.GetVersionString();
                    return Task.FromResult(new VisionAlgorithmActivation("pyramid-pose:v1", EVisionAlgorithmSharing.Exclusive,
                        cancellation => Task.FromResult(new VisionAlgorithmResource(new OpenCvPyramidTemplatePoseLocator(kind)))));
                }).WithConfigurationPolicy(configuration => VisionAlgorithmConfigurationRules.ValidateVersionOne(configuration, Array.Empty<string>())),
                features: new[] { "translation", "rotation", "scale", "pyramid" }));
        foreach (bool pose in new[] { false, true })
        {
            var factory = new OpenCvTemplateModelFactory(pose);
            registrations.Add(new VisionAlgorithmDescriptor(factory.ImplementationId, "OpenCV", "1", factory,
                features: pose ? new[] { "translation", "rotation", "scale", "masked-template" } : new[] { "translation", "masked-template" },
                parameters: new[] { new VisionAlgorithmParameter("templatePath", "模板资源", typeof(string), description: "已发布版本的manifest.json。", isFilePath: true) }));
            registrations.Add(new VisionAlgorithmDescriptor(factory.BuilderImplementationId, "OpenCV", "1",
                VisionAlgorithmFactory<IVisionTemplateBuilder>.Stateless(() => new OpenCvTemplateModelBuilder(factory.ImplementationId), () => _ = OpenCvSharp.Cv2.GetVersionString())));
        }
        foreach (var kind in new[] { EOpenCvPyramidTemplateKind.Ncc, EOpenCvPyramidTemplateKind.Shape })
        {
            var factory = new OpenCvPyramidTemplateFactory(kind);
            registrations.Add(new VisionAlgorithmDescriptor(factory.ImplementationId, "OpenCV", "1", factory,
                features: new[] { "translation", "rotation", "scale", "masked-template", "pyramid" },
                parameters: new[] { new VisionAlgorithmParameter("templatePath", "模板资源", typeof(string), description: "已发布版本的manifest.json。", isFilePath: true) }));
            registrations.Add(new VisionAlgorithmDescriptor(factory.BuilderImplementationId, "OpenCV", "1",
                VisionAlgorithmFactory<IVisionTemplateBuilder>.Stateless(() => new OpenCvPyramidTemplateBuilder(factory.ImplementationId, kind), () => _ = OpenCvSharp.Cv2.GetVersionString())));
        }
        Add<ITranslationRegistrar>(registrations, "translation", () => new OpenCvTranslationRegistrar());
        Add<IPointCalibrator>(registrations, "calibration-points", () => new OpenCvPointCalibrator());
        Add<ICharacterSegmenter>(registrations, "character-segment", () => new OpenCvCharacterSegmenter(), "glyph-candidates");
        Add<IGlyphComparer>(registrations, "glyph-compare", () => new OpenCvGlyphComparer());
        Add<ITextLinePreprocessor>(registrations, "text-preprocess", () => new OpenCvTextLinePreprocessor());
        Add<ITextDetectionProcessor>(registrations, "text-detect-process", () => new OpenCvTextDetectionProcessor());
        Add<IBlankQualityInspector>(registrations, "blank", () => new OpenCvInkInspector());
        Add<IFixedQualityInspector>(registrations, "fixed", () => new OpenCvInkInspector());
        Add<ILinearBarcodeQualityInspector>(registrations, "linear-quality", () => new OpenCvBarcodePrintInspector());
        Add<IQrQualityInspector>(registrations, "qr-quality", () => new OpenCvQrPrintInspector());
        Add<IBarcodeReader>(registrations, "qr-code", () => new OpenCvQrCodeReader(), "masked", "module-grid");
        Add<IBarcodeReader>(registrations, "barcode", () => new OpenCvLinearBarcodeReader(), "masked", "linear");
        Add<IBarcodeReader>(registrations, "data-matrix", () => new OpenCvDataMatrixReader(), "masked", "module-grid");
        Add<ILinearBarcodeGrader>(registrations, "barcode-grade", () => new OpenCvLinearBarcodeGrader(), "masked");
        Add<IMatrixCodeGrader>(registrations, "matrix-grade", () => new OpenCvMatrixCodeGrader(), "masked", "qr", "data-matrix");
        Add<IPatchAnomalyDetector>(registrations, "patch", () => new OpenCvPatchAnomalyDetector(), "grouped-training");
        registrations.Add(new VisionAlgorithmDescriptor("opencv.cnn-patch", "OpenCV", "1", new VisionAlgorithmFactory<IPatchAnomalyDetector>(PrepareCnnAsync)
            .WithConfigurationPolicy(c => VisionAlgorithmConfigurationRules.ValidateVersionOne(c, new[] { "backbonePath", "scale" }, "backbonePath")),
            parameters: new[] { new VisionAlgorithmParameter("backbonePath", "骨干模型", typeof(string), description: "ONNX骨干模型路径，准备时捕获内容快照。", isFilePath: true),
                new VisionAlgorithmParameter("scale", "输入放大倍数", typeof(double), "2", "1至4；必须与参考模型一致。", minimum: 1, maximum: 4) }));
        registrations.Add(new VisionAlgorithmDescriptor("opencv.dl-network", "OpenCV", "1", new VisionAlgorithmFactory<IDeepNetwork>(OpenCvDeepNetwork.PrepareAsync)
            .WithConfigurationPolicy(c => VisionAlgorithmConfigurationRules.ValidateVersionOne(c, new[] { "modelPath", "expectedSha256" }, "modelPath")),
            parameters: new[] { new VisionAlgorithmParameter("modelPath", "ONNX模型", typeof(string), description: "ONNX 模型路径，准备时读入内存。", isFilePath: true),
                new VisionAlgorithmParameter("expectedSha256", "预期模型SHA256", typeof(string), description: "可选；不匹配则拒绝加载。") }));
        registrations.Add(new VisionAlgorithmDescriptor("opencv.character-anomaly", "OpenCV", "1", new VisionAlgorithmFactory<ICharacterAnomalyDetector>((configuration, dependencies, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (configuration.SettingsVersion != 1 || configuration.Settings.Count != 0) throw new ArgumentException("字符异常检测初始化只接受版本1空配置。");
            return Task.FromResult(new VisionAlgorithmActivation("character:v1", EVisionAlgorithmSharing.SharedConcurrent,
                cancellation => { cancellation.ThrowIfCancellationRequested(); return Task.FromResult(new VisionAlgorithmResource(new OpenCvCharacterAnomalyDetector((IPatchAnomalyDetector)dependencies["trainer"]))); }));
        }, _ => new[] { new VisionAlgorithmDependency("trainer", typeof(IPatchAnomalyDetector)) })
            .WithConfigurationPolicy(c => VisionAlgorithmConfigurationRules.ValidateVersionOne(c, Array.Empty<string>()))));
    }

    private static void Add<T>(IVisionAlgorithmRegistration registrations, string id, Func<T> create, params string[] features) where T : class =>
        registrations.Add(new VisionAlgorithmDescriptor("opencv." + id, "OpenCV", "1",
            VisionAlgorithmFactory<T>.Stateless(create, () => { _ = OpenCvSharp.Cv2.GetVersionString(); }), features));

    private static async Task<VisionAlgorithmActivation> PrepareCnnAsync(VisionAlgorithmConfiguration configuration,
        System.Collections.Generic.IReadOnlyDictionary<string, object> dependencies, CancellationToken token)
    {
        if (configuration.SettingsVersion != 1 || configuration.Settings.Keys.Any(k => k != "backbonePath" && k != "scale"))
            throw new ArgumentException("CNN参数版本或字段不支持。");
        if (!configuration.Settings.TryGetValue("backbonePath", out var path) || string.IsNullOrWhiteSpace(path)) throw new ArgumentException("需要骨干模型路径 backbonePath。");
        var scale = configuration.Settings.TryGetValue("scale", out var text) ? double.Parse(text, CultureInfo.InvariantCulture) : 2;
        if (double.IsNaN(scale) || scale < 1 || scale > 4) throw new ArgumentOutOfRangeException("scale");
        byte[] bytes;
        using (var stream = new FileStream(Path.GetFullPath(path), FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true))
        {
            if (stream.Length < 1 || stream.Length > 256L * 1024 * 1024) throw new ArgumentException("骨干模型大小不支持。");
            bytes = new byte[checked((int)stream.Length)]; var offset = 0;
            while (offset < bytes.Length) { var read = await stream.ReadAsync(bytes, offset, bytes.Length - offset, token).ConfigureAwait(false); if (read == 0) throw new EndOfStreamException(); offset += read; }
        }
        string identity;
        using (var sha = SHA256.Create()) identity = Convert.ToBase64String(sha.ComputeHash(bytes)) + ":" + scale.ToString("R", CultureInfo.InvariantCulture);
        return new VisionAlgorithmActivation(identity, EVisionAlgorithmSharing.SharedSerial, cancellation =>
        {
            cancellation.ThrowIfCancellationRequested();
            var snapshotPath = Path.GetTempFileName();
            VisionAlgorithmResource? resource = null;
            try { File.WriteAllBytes(snapshotPath, bytes); resource = new VisionAlgorithmResource(new OpenCvCnnPatchAnomalyDetector(snapshotPath, scale)); }
            finally { try { File.Delete(snapshotPath); } catch { resource?.Dispose(); throw; } }
            return Task.FromResult(resource!);
        });
    }
}
