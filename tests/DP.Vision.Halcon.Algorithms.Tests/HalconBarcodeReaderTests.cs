using System;
using System.Linq;
using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Halcon.Algorithms.Tests;

/// <summary>HALCON读码：码制名称与其他实现统一，未装配SDK时明确不可用。</summary>
[TestClass]
public sealed class HalconBarcodeReaderTests
{
    /// <summary>HALCON码制名称映射到与OpenCV实现、印刷质量检查一致的中立名称。</summary>
    [TestMethod]
    [DataRow("Code 128", "CODE_128")]
    [DataRow("GS1-128", "CODE_128")]
    [DataRow("EAN-13", "EAN_13")]
    [DataRow("2/5 Interleaved", "ITF")]
    [DataRow("QR Code", "QR_CODE")]
    [DataRow("Data Matrix ECC 200", "DATA_MATRIX")]
    [DataRow("GS1 DataBar Omnidir", "GS1_DATABAR_OMNIDIR")]
    public void FormatNames_AreNeutral(string halcon, string neutral) =>
        Assert.AreEqual(neutral, HalconBarcodeReader.NeutralFormat(halcon));

    /// <summary>参数在调用SDK之前检查：越界范围和与搜索范围不相交的掩码直接报错。</summary>
    [TestMethod]
    public void InvalidArguments_FailBeforeNativeCalls()
    {
        using var image = VisionImage.CopyFrom(new ImageInfo(16, 16, EPixelLayout.Gray8), new byte[256]);
        var reader = new HalconBarcodeReader();
        Assert.ThrowsExactly<ArgumentException>(() => reader.Read(image, new PixelBounds(8, 8, 16, 16)));
        var outside = new RegionGeometry(new[] { new RegionRun(0, 0, 4) });
        Assert.ThrowsExactly<ArgumentException>(() => reader.Read(image, new PixelBounds(8, 8, 8, 8), outside));
    }
#if !HALCON_SDK
    /// <summary>未装配SDK的构建不会假装读不出码，而是明确报不可用。</summary>
    [TestMethod]
    public void MissingSdk_IsExplicitlyUnavailable()
    {
        using var image = VisionImage.CopyFrom(new ImageInfo(16, 16, EPixelLayout.Gray8), new byte[256]);
        Assert.ThrowsExactly<PlatformNotSupportedException>(() => new HalconBarcodeReader().Read(image, new PixelBounds(0, 0, 16, 16)));
    }
#endif
}
