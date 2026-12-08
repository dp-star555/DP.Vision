using System.Linq;
using DP.Vision.Algorithms;
using DP.Vision.Conformance;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Halcon.Algorithms.Tests;

/// <summary>未装配 HALCON SDK 时一致性测试显示为跳过。</summary>
internal static class HalconConformance
{
    public static T Engine<T>(System.Func<T> create)
    {
#if HALCON_SDK
        return create();
#else
        Assert.Inconclusive("未装配HALCON SDK。");
        return default!;
#endif
    }
}

/// <summary>HALCON 预处理一致性。</summary>
[TestClass]
public sealed class HalconImagePreprocessorConformanceTests : ImagePreprocessorConformance
{
    /// <inheritdoc/>
    protected override IImagePreprocessor Create() => HalconConformance.Engine<IImagePreprocessor>(() => new HalconImagePreprocessor());
}

/// <summary>HALCON 区域一致性。</summary>
[TestClass]
public sealed class HalconRegionProcessorConformanceTests : RegionProcessorConformance
{
    /// <inheritdoc/>
    protected override IRegionProcessor Create() => HalconConformance.Engine<IRegionProcessor>(() => new HalconRegionProcessor());
}

/// <summary>HALCON Blob 一致性。</summary>
[TestClass]
public sealed class HalconBlobAnalyzerConformanceTests : BlobAnalyzerConformance
{
    /// <inheritdoc/>
    protected override IBlobAnalyzer Create() => HalconConformance.Engine<IBlobAnalyzer>(() => new HalconBlobAnalyzer());
}

/// <summary>HALCON 边缘测量一致性。</summary>
[TestClass]
public sealed class HalconEdgeMeasurerConformanceTests : EdgeMeasurerConformance
{
    /// <inheritdoc/>
    protected override IEdgeMeasurer Create() => HalconConformance.Engine<IEdgeMeasurer>(() => new HalconEdgeMeasurer());
}

/// <summary>HALCON 卡尺一致性。</summary>
[TestClass]
public sealed class HalconCaliperMeasurerConformanceTests : CaliperMeasurerConformance
{
    /// <inheritdoc/>
    protected override ICaliperMeasurer Create() => HalconConformance.Engine<ICaliperMeasurer>(() => new HalconCaliperMeasurer());
}

/// <summary>HALCON N 点标定一致性。</summary>
[TestClass]
public sealed class HalconPointCalibratorConformanceTests : PointCalibratorConformance
{
    /// <inheritdoc/>
    protected override IPointCalibrator Create() => HalconConformance.Engine<IPointCalibrator>(() => new HalconPointCalibrator());
}

/// <summary>HALCON 读码一致性（QR）。</summary>
[TestClass]
public sealed class HalconBarcodeReaderConformanceTests : BarcodeReaderConformance
{
    /// <inheritdoc/>
    protected override IBarcodeReader Create() => HalconConformance.Engine<IBarcodeReader>(() => new HalconBarcodeReader());
}

/// <summary>HALCON 读码一致性（Data Matrix）。</summary>
[TestClass]
public sealed class HalconDataMatrixReaderConformanceTests : DataMatrixReaderConformance
{
    /// <inheritdoc/>
    protected override IBarcodeReader Create() => HalconConformance.Engine<IBarcodeReader>(() => new HalconBarcodeReader());
}

/// <summary>HALCON 几何重采样一致性。</summary>
[TestClass]
public sealed class HalconImageTransformConformanceTests : ImageTransformConformance
{
    /// <inheritdoc/>
    protected override IImageTransformer Create() => HalconConformance.Engine<IImageTransformer>(() => new HalconImageTransformer());
}

/// <summary>HALCON 图像运算一致性。</summary>
[TestClass]
public sealed class HalconImageArithmeticConformanceTests : ImageArithmeticConformance
{
    /// <inheritdoc/>
    protected override IImageArithmetic Create() => HalconConformance.Engine<IImageArithmetic>(() => new HalconImageArithmetic());
}

/// <summary>HALCON NCC 模板一致性。</summary>
[TestClass]
public sealed class HalconNccTemplateConformanceTests : TemplateMatcherConformance
{
    /// <inheritdoc/>
    protected override IVisionTemplateBuilder CreateBuilder() => HalconConformance.Engine<IVisionTemplateBuilder>(() => new HalconTemplateModelBuilder(false));
    /// <inheritdoc/>
    protected override IVisionTemplatePreviewFactory CreateFactory() => new HalconTemplateModelFactory(false);
    /// <inheritdoc/>
    protected override bool SupportsRotation => true;
}

/// <summary>HALCON 形状模板一致性。</summary>
[TestClass]
public sealed class HalconShapeTemplateConformanceTests : TemplateMatcherConformance
{
    /// <inheritdoc/>
    protected override IVisionTemplateBuilder CreateBuilder() => HalconConformance.Engine<IVisionTemplateBuilder>(() => new HalconTemplateModelBuilder(true));
    /// <inheritdoc/>
    protected override IVisionTemplatePreviewFactory CreateFactory() => new HalconTemplateModelFactory(true);
    /// <inheritdoc/>
    protected override bool SupportsRotation => true;
}

/// <summary>HALCON 灰度直方图一致性。</summary>
[TestClass]
public sealed class HalconImageHistogramConformanceTests : ImageHistogramConformance
{
    /// <inheritdoc/>
    protected override IImageHistogramProvider Create() => HalconConformance.Engine<IImageHistogramProvider>(() => new HalconImageHistogram());
}

/// <summary>HALCON 动态阈值一致性。</summary>
[TestClass]
public sealed class HalconDynamicThresholdConformanceTests : DynamicThresholdConformance
{
    /// <inheritdoc/>
    protected override IRegionDynamicThreshold Create() => HalconConformance.Engine<IRegionDynamicThreshold>(() => new HalconDynamicThreshold());
}

/// <summary>HALCON 平场校正一致性。</summary>
[TestClass]
public sealed class HalconFlatFieldConformanceTests : FlatFieldConformance
{
    /// <inheritdoc/>
    protected override IFlatFieldCorrector Create() => HalconConformance.Engine<IFlatFieldCorrector>(() => new HalconFlatFieldCorrector());
}

/// <summary>HALCON 频带滤波一致性。</summary>
[TestClass]
public sealed class HalconBandPassConformanceTests : BandPassConformance
{
    /// <inheritdoc/>
    protected override IImageBandPassFilter Create() => HalconConformance.Engine<IImageBandPassFilter>(() => new HalconBandPassFilter());
}

/// <summary>HALCON 差异模型比较一致性。</summary>
[TestClass]
public sealed class HalconVariationInspectorConformanceTests : VariationInspectorConformance
{
    /// <inheritdoc/>
    protected override IVariationInspector Create() => HalconConformance.Engine<IVariationInspector>(() => new HalconVariationInspector());
}

/// <summary>HALCON 去畸变一致性。</summary>
[TestClass]
public sealed class HalconImageUndistortConformanceTests : ImageUndistortConformance
{
    /// <inheritdoc/>
    protected override IImageUndistorter Create() => HalconConformance.Engine<IImageUndistorter>(() => new HalconImageUndistorter());
}

/// <summary>HALCON 标定板检测一致性。</summary>
[TestClass]
public sealed class HalconCalibrationTargetConformanceTests : CalibrationTargetConformance
{
    /// <inheritdoc/>
    protected override ICalibrationTargetDetector Create() => HalconConformance.Engine<ICalibrationTargetDetector>(() => new HalconCalibrationTargetDetector());
}

/// <summary>HALCON 相机标定一致性。</summary>
[TestClass]
public sealed class HalconCameraCalibrationConformanceTests : CameraCalibrationConformance
{
    /// <inheritdoc/>
    protected override ICameraCalibrator Create() => HalconConformance.Engine<ICameraCalibrator>(() => new HalconCameraCalibrator());
}

/// <summary>HALCON 亚像素轮廓一致性。</summary>
[TestClass]
public sealed class HalconContourConformanceTests : ContourConformance
{
    /// <inheritdoc/>
    protected override IContourExtractor Create() => HalconConformance.Engine<IContourExtractor>(() => new HalconContourExtractor());
}

/// <summary>HALCON 一维码读取一致性（halcon.code 的一维部分）。</summary>
[TestClass]
public sealed class HalconLinearBarcodeReaderConformanceTests : LinearBarcodeReaderConformance
{
    /// <inheritdoc/>
    protected override IBarcodeReader Create() => HalconConformance.Engine<IBarcodeReader>(() => new HalconBarcodeReader());
}

/// <summary>HALCON 一维码等级一致性。</summary>
[TestClass]
public sealed class HalconLinearBarcodeGraderConformanceTests : LinearBarcodeGraderConformance
{
    /// <inheritdoc/>
    protected override ILinearBarcodeGrader Create() => HalconConformance.Engine<ILinearBarcodeGrader>(() => new HalconLinearBarcodeGrader());
}

/// <summary>HALCON 二维码等级一致性。</summary>
[TestClass]
public sealed class HalconMatrixCodeGraderConformanceTests : MatrixCodeGraderConformance
{
    /// <inheritdoc/>
    protected override IMatrixCodeGrader Create() => HalconConformance.Engine<IMatrixCodeGrader>(() => new HalconMatrixCodeGrader());
}

/// <summary>HALCON 颜色通道一致性。</summary>
[TestClass]
public sealed class HalconColorChannelConformanceTests : ColorChannelConformance
{
    /// <inheritdoc/>
    protected override IColorChannelExtractor Create() => HalconConformance.Engine<IColorChannelExtractor>(() => new HalconColorChannelExtractor());
}

/// <summary>HALCON 颜色提取一致性。</summary>
[TestClass]
public sealed class HalconColorExtractorConformanceTests : ColorExtractorConformance
{
    /// <inheritdoc/>
    protected override IColorExtractor Create() => HalconConformance.Engine<IColorExtractor>(() => new HalconColorExtractor());
}

/// <summary>HALCON 颜色统计一致性。</summary>
[TestClass]
public sealed class HalconColorAnalyzerConformanceTests : ColorAnalyzerConformance
{
    /// <inheritdoc/>
    protected override IColorAnalyzer Create() => HalconConformance.Engine<IColorAnalyzer>(() => new HalconColorAnalyzer());
}

/// <summary>HALCON 清晰度一致性。</summary>
[TestClass]
public sealed class HalconSharpnessConformanceTests : SharpnessConformance
{
    /// <inheritdoc/>
    protected override IImageSharpnessMeter Create() => HalconConformance.Engine<IImageSharpnessMeter>(() => new HalconSharpnessMeter());
}

/// <summary>HALCON 多帧平均一致性。</summary>
[TestClass]
public sealed class HalconImageAveragerConformanceTests : ImageAveragerConformance
{
    /// <inheritdoc/>
    protected override IImageAverager Create() => HalconConformance.Engine<IImageAverager>(() => new HalconImageAverager());
}

/// <summary>HALCON 推理一致性（需要深度学习推理许可）。</summary>
[TestClass]
public sealed class HalconDeepNetworkConformanceTests : DeepNetworkConformance
{
    /// <inheritdoc/>
    protected override IDeepNetwork Load(string path) => HalconConformance.Engine<IDeepNetwork>(() => new HalconDeepNetwork(path));
}

/// <summary>HALCON 图像保存一致性。</summary>
[TestClass]
public sealed class HalconImageFileWriterConformanceTests : ImageFileWriterConformance
{
    /// <inheritdoc/>
    protected override IImageFileWriter Create() => HalconConformance.Engine<IImageFileWriter>(() => new HalconImageFileWriter());
}

/// <summary>HALCON quality_isoiec15415 标签到中立参数的映射（无需 SDK）。</summary>
[TestClass]
public sealed class HalconMatrixCodeGradeMappingTests
{
    /// <summary>总等级取 Overall Quality；已知标签按中立顺序排列，未知标签忽略。</summary>
    [TestMethod]
    public void Map_UsesLabelsAndNeutralOrder()
    {
        var (overall, parameters) = HalconMatrixCodeGrader.Map(
            new[] { "Overall Quality", "Contrast", "Modulation", "Fixed Pattern Damage", "Decode", "Axial Nonuniformity", "Grid Nonuniformity", "Unused Error Correction", "Reflectance Margin", "Print Growth" },
            new double[] { 2, 4, 3, 2, 4, 4, 4, 4, 3, 1 });
        Assert.AreEqual(2, overall);
        CollectionAssert.AreEqual(MatrixCodeGrading.ParameterIds.ToArray(), parameters.Select(p => p.Id).ToArray());
        Assert.AreEqual(3, parameters.Single(p => p.Id == MatrixCodeGrading.Modulation).Grade);
    }
}

/// <summary>HALCON 基准平面拟合一致性。</summary>
[TestClass]
public sealed class HalconPlaneFitterConformanceTests : PlaneFitterConformance
{
    /// <inheritdoc/>
    protected override IPlaneFitter Create() => HalconConformance.Engine<IPlaneFitter>(() => new HalconPlaneFitter());
}

/// <summary>HALCON 点云滤波一致性。</summary>
[TestClass]
public sealed class HalconPointCloudFilterConformanceTests : PointCloudFilterConformance
{
    /// <inheritdoc/>
    protected override IPointCloudFilter Create() => HalconConformance.Engine<IPointCloudFilter>(() => new HalconPointCloudFilter());
}
