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
