using DP.Vision.Algorithms;
using DP.Vision.Conformance;
using DP.Vision.OpenCv;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Algorithms.Tests;

/// <summary>OpenCV 预处理一致性。</summary>
[TestClass]
public sealed class OpenCvImagePreprocessorConformanceTests : ImagePreprocessorConformance
{
    /// <inheritdoc/>
    protected override IImagePreprocessor Create() => new OpenCvImagePreprocessor();
}

/// <summary>OpenCV 区域一致性。</summary>
[TestClass]
public sealed class OpenCvRegionProcessorConformanceTests : RegionProcessorConformance
{
    /// <inheritdoc/>
    protected override IRegionProcessor Create() => new OpenCvRegionProcessor();
}

/// <summary>OpenCV Blob 一致性。</summary>
[TestClass]
public sealed class OpenCvBlobAnalyzerConformanceTests : BlobAnalyzerConformance
{
    /// <inheritdoc/>
    protected override IBlobAnalyzer Create() => new OpenCvBlobAnalyzer();
}

/// <summary>OpenCV 边缘测量一致性。</summary>
[TestClass]
public sealed class OpenCvEdgeMeasurerConformanceTests : EdgeMeasurerConformance
{
    /// <inheritdoc/>
    protected override IEdgeMeasurer Create() => new OpenCvEdgeMeasurer();
}

/// <summary>托管卡尺一致性。</summary>
[TestClass]
public sealed class ManagedCaliperMeasurerConformanceTests : CaliperMeasurerConformance
{
    /// <inheritdoc/>
    protected override ICaliperMeasurer Create() => new CaliperMeasurer();
}

/// <summary>托管 N 点标定一致性。</summary>
[TestClass]
public sealed class ManagedPointCalibratorConformanceTests : PointCalibratorConformance
{
    /// <inheritdoc/>
    protected override IPointCalibrator Create() => new PointCalibrator();
}

/// <summary>OpenCV N 点标定一致性。</summary>
[TestClass]
public sealed class OpenCvPointCalibratorConformanceTests : PointCalibratorConformance
{
    /// <inheritdoc/>
    protected override IPointCalibrator Create() => new OpenCvPointCalibrator();
}

/// <summary>OpenCV QR 读码一致性。</summary>
[TestClass]
public sealed class OpenCvBarcodeReaderConformanceTests : BarcodeReaderConformance
{
    /// <inheritdoc/>
    protected override IBarcodeReader Create() => new OpenCvQrCodeReader();
}

/// <summary>OpenCV Data Matrix 读码一致性。</summary>
[TestClass]
public sealed class OpenCvDataMatrixReaderConformanceTests : DataMatrixReaderConformance
{
    /// <inheritdoc/>
    protected override IBarcodeReader Create() => new OpenCvDataMatrixReader();
}

/// <summary>OpenCV 几何重采样一致性。</summary>
[TestClass]
public sealed class OpenCvImageTransformConformanceTests : ImageTransformConformance
{
    /// <inheritdoc/>
    protected override IImageTransformer Create() => new OpenCvImageTransformer();
}

/// <summary>OpenCV 图像运算一致性。</summary>
[TestClass]
public sealed class OpenCvImageArithmeticConformanceTests : ImageArithmeticConformance
{
    /// <inheritdoc/>
    protected override IImageArithmetic Create() => new OpenCvImageArithmetic();
}

/// <summary>OpenCV 平移模板模型一致性。</summary>
[TestClass]
public sealed class OpenCvTemplateModelConformanceTests : TemplateMatcherConformance
{
    /// <inheritdoc/>
    protected override IVisionTemplateBuilder CreateBuilder() => new OpenCvTemplateModelBuilder("opencv.template-model");
    /// <inheritdoc/>
    protected override IVisionTemplatePreviewFactory CreateFactory() => new OpenCvTemplateModelFactory(false);
    /// <summary>平方差分数在均匀背景上也偏高，取更严的阈值。</summary>
    protected override double MinimumScore => .95;
}

/// <summary>OpenCV 位姿模板模型（旋转、尺度采样）一致性。</summary>
[TestClass]
public sealed class OpenCvTemplatePoseModelConformanceTests : TemplateMatcherConformance
{
    /// <inheritdoc/>
    protected override IVisionTemplateBuilder CreateBuilder() => new OpenCvTemplateModelBuilder("opencv.template-pose-model");
    /// <inheritdoc/>
    protected override IVisionTemplatePreviewFactory CreateFactory() => new OpenCvTemplateModelFactory(true);
    /// <summary>平方差分数在均匀背景上也偏高，取更严的阈值。</summary>
    protected override double MinimumScore => .95;
    /// <summary>平方差在背景和半重叠位置上也能到 0.83~0.86，放宽会把偏移位姿当成目标。</summary>
    protected override double RotatedMinimumScore => .95;
    /// <summary>逐采样位姿、整像素位置、无亚像素/亚步长细化：整像素位置的半像素误差可让相邻采样角得分更高，角度精度为 ±1 个采样步长。</summary>
    protected override double AngleTolerance => 1.01;
    /// <inheritdoc/>
    protected override bool SupportsRotation => true;
}

/// <summary>OpenCV 金字塔 NCC 模板一致性。</summary>
[TestClass]
public sealed class OpenCvPyramidNccConformanceTests : TemplateMatcherConformance
{
    /// <inheritdoc/>
    protected override IVisionTemplateBuilder CreateBuilder() => new OpenCvPyramidTemplateBuilder("opencv.template-ncc-model", EOpenCvPyramidTemplateKind.Ncc);
    /// <inheritdoc/>
    protected override IVisionTemplatePreviewFactory CreateFactory() => new OpenCvPyramidTemplateFactory(EOpenCvPyramidTemplateKind.Ncc);
    /// <inheritdoc/>
    protected override bool SupportsRotation => true;
}

/// <summary>OpenCV 金字塔形状模板一致性。</summary>
[TestClass]
public sealed class OpenCvPyramidShapeConformanceTests : TemplateMatcherConformance
{
    /// <inheritdoc/>
    protected override IVisionTemplateBuilder CreateBuilder() => new OpenCvPyramidTemplateBuilder("opencv.template-shape-model", EOpenCvPyramidTemplateKind.Shape);
    /// <inheritdoc/>
    protected override IVisionTemplatePreviewFactory CreateFactory() => new OpenCvPyramidTemplateFactory(EOpenCvPyramidTemplateKind.Shape);
    /// <inheritdoc/>
    protected override bool SupportsRotation => true;
}

/// <summary>OpenCV 灰度直方图一致性。</summary>
[TestClass]
public sealed class OpenCvImageHistogramConformanceTests : ImageHistogramConformance
{
    /// <inheritdoc/>
    protected override IImageHistogramProvider Create() => new OpenCvImageHistogram();
}

/// <summary>OpenCV 动态阈值一致性。</summary>
[TestClass]
public sealed class OpenCvDynamicThresholdConformanceTests : DynamicThresholdConformance
{
    /// <inheritdoc/>
    protected override IRegionDynamicThreshold Create() => new OpenCvDynamicThreshold();
}

/// <summary>OpenCV 平场校正一致性。</summary>
[TestClass]
public sealed class OpenCvFlatFieldConformanceTests : FlatFieldConformance
{
    /// <inheritdoc/>
    protected override IFlatFieldCorrector Create() => new OpenCvFlatFieldCorrector();
}

/// <summary>OpenCV 频带滤波一致性。</summary>
[TestClass]
public sealed class OpenCvBandPassConformanceTests : BandPassConformance
{
    /// <inheritdoc/>
    protected override IImageBandPassFilter Create() => new OpenCvBandPassFilter();
}

/// <summary>OpenCV 差异模型比较一致性。</summary>
[TestClass]
public sealed class OpenCvVariationInspectorConformanceTests : VariationInspectorConformance
{
    /// <inheritdoc/>
    protected override IVariationInspector Create() => new OpenCvVariationInspector();
}

/// <summary>OpenCV 去畸变一致性。</summary>
[TestClass]
public sealed class OpenCvImageUndistortConformanceTests : ImageUndistortConformance
{
    /// <inheritdoc/>
    protected override IImageUndistorter Create() => new OpenCvImageUndistorter();
}

/// <summary>OpenCV 标定板检测一致性。</summary>
[TestClass]
public sealed class OpenCvCalibrationTargetConformanceTests : CalibrationTargetConformance
{
    /// <inheritdoc/>
    protected override ICalibrationTargetDetector Create() => new OpenCvCalibrationTargetDetector();
}

/// <summary>OpenCV 相机标定一致性。</summary>
[TestClass]
public sealed class OpenCvCameraCalibrationConformanceTests : CameraCalibrationConformance
{
    /// <inheritdoc/>
    protected override ICameraCalibrator Create() => new OpenCvCameraCalibrator();
}

/// <summary>OpenCV 亚像素轮廓一致性。</summary>
[TestClass]
public sealed class OpenCvContourConformanceTests : ContourConformance
{
    /// <inheritdoc/>
    protected override IContourExtractor Create() => new OpenCvContourExtractor();
}

/// <summary>OpenCV 一维码读取一致性。</summary>
[TestClass]
public sealed class OpenCvLinearBarcodeReaderConformanceTests : LinearBarcodeReaderConformance
{
    /// <inheritdoc/>
    protected override IBarcodeReader Create() => new OpenCvLinearBarcodeReader();
}

/// <summary>OpenCV 一维码等级一致性。</summary>
[TestClass]
public sealed class OpenCvLinearBarcodeGraderConformanceTests : LinearBarcodeGraderConformance
{
    /// <inheritdoc/>
    protected override ILinearBarcodeGrader Create() => new OpenCvLinearBarcodeGrader();
}

/// <summary>OpenCV 颜色通道一致性。</summary>
[TestClass]
public sealed class OpenCvColorChannelConformanceTests : ColorChannelConformance
{
    /// <inheritdoc/>
    protected override IColorChannelExtractor Create() => new OpenCvColorChannelExtractor();
}

/// <summary>OpenCV 颜色提取一致性。</summary>
[TestClass]
public sealed class OpenCvColorExtractorConformanceTests : ColorExtractorConformance
{
    /// <inheritdoc/>
    protected override IColorExtractor Create() => new OpenCvColorExtractor();
}

/// <summary>OpenCV 颜色统计一致性。</summary>
[TestClass]
public sealed class OpenCvColorAnalyzerConformanceTests : ColorAnalyzerConformance
{
    /// <inheritdoc/>
    protected override IColorAnalyzer Create() => new OpenCvColorAnalyzer();
}

/// <summary>托管颜色统计一致性。</summary>
[TestClass]
public sealed class ManagedColorAnalyzerConformanceTests : ColorAnalyzerConformance
{
    /// <inheritdoc/>
    protected override IColorAnalyzer Create() => new RgbColorAnalyzer();
}

/// <summary>OpenCV 清晰度一致性。</summary>
[TestClass]
public sealed class OpenCvSharpnessConformanceTests : SharpnessConformance
{
    /// <inheritdoc/>
    protected override IImageSharpnessMeter Create() => new OpenCvSharpnessMeter();
}

/// <summary>OpenCV 多帧平均一致性。</summary>
[TestClass]
public sealed class OpenCvImageAveragerConformanceTests : ImageAveragerConformance
{
    /// <inheritdoc/>
    protected override IImageAverager Create() => new OpenCvImageAverager();
}

/// <summary>OpenCV DNN 推理一致性。</summary>
[TestClass]
public sealed class OpenCvDeepNetworkConformanceTests : DeepNetworkConformance
{
    /// <inheritdoc/>
    protected override IDeepNetwork Load(string path) => new OpenCvDeepNetwork(System.IO.File.ReadAllBytes(path));
}

/// <summary>ONNX Runtime 推理一致性。</summary>
[TestClass]
public sealed class OnnxRuntimeDeepNetworkConformanceTests : DeepNetworkConformance
{
    /// <inheritdoc/>
    protected override IDeepNetwork Load(string path) => new DP.Vision.PPOcr.Onnx.OnnxRuntimeDeepNetwork(System.IO.File.ReadAllBytes(path));
}

/// <summary>OpenCV 图像保存一致性。</summary>
[TestClass]
public sealed class OpenCvImageFileWriterConformanceTests : ImageFileWriterConformance
{
    /// <inheritdoc/>
    protected override IImageFileWriter Create() => new OpenCvImageFileWriter();
}

/// <summary>OpenCV 二维码等级一致性。</summary>
[TestClass]
public sealed class OpenCvMatrixCodeGraderConformanceTests : MatrixCodeGraderConformance
{
    /// <inheritdoc/>
    protected override IMatrixCodeGrader Create() => new OpenCvMatrixCodeGrader();
}

/// <summary>托管基准平面拟合一致性。</summary>
[TestClass]
public sealed class ManagedPlaneFitterConformanceTests : PlaneFitterConformance
{
    /// <inheritdoc/>
    protected override IPlaneFitter Create() => new PlaneFitter();
}

/// <summary>托管点云滤波一致性。</summary>
[TestClass]
public sealed class ManagedPointCloudFilterConformanceTests : PointCloudFilterConformance
{
    /// <inheritdoc/>
    protected override IPointCloudFilter Create() => new PointCloudFilter();
}

/// <summary>托管高度测量一致性。</summary>
[TestClass]
public sealed class ManagedHeightMeasurerConformanceTests : HeightMeasurerConformance
{
    /// <inheritdoc/>
    protected override IHeightMeasurer Create() => new HeightMeasurer();
}

/// <summary>托管高度阈值分割一致性。</summary>
[TestClass]
public sealed class ManagedHeightThresholderConformanceTests : HeightThresholderConformance
{
    /// <inheritdoc/>
    protected override IHeightThresholder Create() => new HeightThresholder();
}

/// <summary>托管截面轮廓一致性。</summary>
[TestClass]
public sealed class ManagedHeightProfilerConformanceTests : HeightProfilerConformance
{
    /// <inheritdoc/>
    protected override IHeightProfiler Create() => new HeightProfiler();
}
