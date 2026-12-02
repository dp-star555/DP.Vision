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
