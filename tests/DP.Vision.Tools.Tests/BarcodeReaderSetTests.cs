using System;
using System.Threading;
using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Tools.Tests;

/// <summary>多码制组合读码：合并观测、去重、掩码能力要求。</summary>
[TestClass]
public sealed class BarcodeReaderSetTests
{
    private sealed class Fixed : IBarcodeReader
    {
        private readonly BarcodeObservation[] _observations;
        public Fixed(params BarcodeObservation[] observations) => _observations = observations;
        public BarcodeReadResult Read(IImageSource frame, PixelBounds bounds, CancellationToken token = default) =>
            new BarcodeReadResult(_observations);
    }

    private sealed class FixedMasked : IMaskedBarcodeReader
    {
        private readonly BarcodeObservation[] _observations;
        public FixedMasked(params BarcodeObservation[] observations) => _observations = observations;
        public BarcodeReadResult Read(IImageSource frame, PixelBounds bounds, CancellationToken token = default) =>
            new BarcodeReadResult(_observations);
        public BarcodeReadResult Read(IImageSource frame, PixelBounds bounds, RegionGeometry regionMask, CancellationToken token = default) =>
            new BarcodeReadResult(_observations);
    }

    /// <summary>一维码读码器读到、二维码读码器没读到时，合并结果是一个完整读取。</summary>
    [TestMethod]
    public void MergesAndDeduplicates()
    {
        using var image = VisionImage.CopyFrom(new ImageInfo(8, 8, EPixelLayout.Gray8), new byte[64]);
        var linear = new BarcodeObservation("123", "CODE_128", new PixelBounds(0, 0, 4, 4));
        var set = new BarcodeReaderSet(new Fixed(linear), new Fixed());
        var one = set.Read(image, new PixelBounds(0, 0, 8, 8));
        Assert.AreEqual(EAlgorithmStatus.Completed, one.Status);
        Assert.AreEqual("123", one.Observations[0].Text);

        var again = new BarcodeObservation("123", "CODE_128", new PixelBounds(1, 1, 4, 4));
        Assert.AreEqual(1, new BarcodeReaderSet(new Fixed(linear), new Fixed(again)).Read(image, new PixelBounds(0, 0, 8, 8)).Observations.Count);

        var qr = new BarcodeObservation("abc", "QR_CODE", new PixelBounds(4, 4, 4, 4));
        var two = new BarcodeReaderSet(new Fixed(linear), new Fixed(qr)).Read(image, new PixelBounds(0, 0, 8, 8));
        Assert.AreEqual(EAlgorithmStatus.InsufficientEvidence, two.Status);
        Assert.AreEqual("ambiguous", two.ReasonCode);

        Assert.AreEqual("not_decoded", new BarcodeReaderSet(new Fixed()).Read(image, new PixelBounds(0, 0, 8, 8)).ReasonCode);
    }

    /// <summary>掩码读码要求组合中每个读码器都支持掩码。</summary>
    [TestMethod]
    public void MaskedReadRequiresMaskedReaders()
    {
        using var image = VisionImage.CopyFrom(new ImageInfo(8, 8, EPixelLayout.Gray8), new byte[64]);
        var mask = RegionRasterizer.Compose(8, 8, new Geometry[] { new RectangleGeometry(new PointD(4, 4), 4, 4) }, Array.Empty<Geometry>());
        var observation = new BarcodeObservation("x", "QR_CODE", new PixelBounds(2, 2, 4, 4));
        Assert.AreEqual(1, new BarcodeReaderSet(new FixedMasked(observation)).Read(image, new PixelBounds(0, 0, 8, 8), mask).Observations.Count);
        Assert.ThrowsExactly<NotSupportedException>(() =>
            new BarcodeReaderSet(new FixedMasked(), new Fixed()).Read(image, new PixelBounds(0, 0, 8, 8), mask));
        Assert.ThrowsExactly<ArgumentException>(() => new BarcodeReaderSet());
    }
}
