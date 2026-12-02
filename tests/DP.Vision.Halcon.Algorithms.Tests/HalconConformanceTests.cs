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
