using System;
using System.Linq;
using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Algorithms.Tests.DeepLearning;

[TestClass]
public sealed class DeepVisionTests
{
    private static ImageFrame Solid(EPixelLayout layout, byte c0, byte c1, byte c2)
    {
        var info = new ImageInfo(4, 4, layout);
        var bytes = new byte[info.ByteLength];
        for (int i = 0; i < 16; i++)
        {
            if (info.BytesPerPixel == 1) { bytes[i] = c0; continue; }
            bytes[i * info.BytesPerPixel] = c0; bytes[i * info.BytesPerPixel + 1] = c1; bytes[i * info.BytesPerPixel + 2] = c2;
        }
        using var image = VisionImage.CopyFrom(info, bytes);
        return new ImageFrame("f", image);
    }

    [TestMethod]
    public void Prepare_ChannelOrderNormalizationAndGray()
    {
        using var bgr = Solid(EPixelLayout.Bgr24, 10, 20, 30); // B=10 G=20 R=30
        var rgb = DeepVision.Prepare(bgr, new PixelBounds(0, 0, 4, 4), new DeepPreprocessing(8, 8, scale: 1, mean: new[] { 1.0, 2, 3 }, std: new[] { 1.0, 2, 4 }), out _);
        CollectionAssert.AreEqual(new[] { 1, 3, 8, 8 }, rgb.Shape.ToArray());
        Assert.AreEqual(29f, rgb.Data[0]); Assert.AreEqual(9f, rgb.Data[64]); Assert.AreEqual(1.75f, rgb.Data[128]);
        var asBgr = DeepVision.Prepare(bgr, new PixelBounds(0, 0, 4, 4), new DeepPreprocessing(8, 8, channels: EDeepChannels.Bgr, scale: 1), out _);
        Assert.AreEqual(10f, asBgr.Data[0]); Assert.AreEqual(30f, asBgr.Data[128]);
        var gray = DeepVision.Prepare(bgr, new PixelBounds(0, 0, 4, 4), new DeepPreprocessing(8, 8, channels: EDeepChannels.Gray, scale: 1), out _);
        Assert.AreEqual(1, gray.Shape[1]);
        Assert.AreEqual(.299f * 30 + .587f * 20 + .114f * 10, gray.Data[0], 1e-4f);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new DeepPreprocessing(4, 4));
        Assert.ThrowsExactly<ArgumentException>(() => new DeepPreprocessing(8, 8, mean: new[] { 1.0, 2 }));
        Assert.ThrowsExactly<ArgumentException>(() => new DeepPreprocessing(8, 8, std: new[] { double.NaN }));
    }

    [TestMethod]
    public void Detect_AcceptsRowLayout()
    {
        using var frame = Solid(EPixelLayout.Gray8, 0, 0, 0);
        DeepVision.Prepare(frame, new PixelBounds(0, 0, 4, 4), new DeepPreprocessing(8, 8), out var map);
        // [1, N=2, 4+1]：每行一个候选。
        var output = new DeepTensor(new[] { 1, 2, 5 }, new float[] { 4, 4, 2, 2, .9f, 2, 2, 2, 2, .2f });
        var result = DeepVision.Detect("f", output, new[] { "x" }, map, .5, .5);
        var d = result.Detections.Single();
        Assert.AreEqual((1.5, 1.5, 1.0, 1.0), (d.X, d.Y, d.Width, d.Height));
        Assert.ThrowsExactly<ArgumentException>(() => DeepVision.Detect("f", output, new[] { "x", "y" }, map, .5, .5));
    }

    [TestMethod]
    public void Segment_SingleChannelUsesPositiveLogit_AndClassifyChecksLabels()
    {
        using var frame = Solid(EPixelLayout.Gray8, 0, 0, 0);
        DeepVision.Prepare(frame, new PixelBounds(0, 0, 4, 4), new DeepPreprocessing(8, 8), out var map);
        var logits = Enumerable.Range(0, 64).Select(i => i % 8 < 4 ? 1f : -1f).ToArray();
        var result = DeepVision.Segment("f", new DeepTensor(new[] { 1, 1, 8, 8 }, logits), new[] { "left" }, map);
        Assert.AreEqual(8, result.Area);
        Assert.IsTrue(result.Segments.Single().Region.Runs.All(r => r.Start == 0 && r.EndExclusive == 2));
        Assert.ThrowsExactly<ArgumentException>(() => DeepVision.Classify("f", new DeepTensor(new[] { 1, 3 }, new float[3]), new[] { "a" }, true, .5));
        var probabilities = DeepVision.Classify("f", new DeepTensor(new[] { 1, 2 }, new[] { .3f, .7f }), Array.Empty<string>(), false, .8);
        Assert.AreEqual("low_score", probabilities.ReasonCode);
        Assert.AreEqual("1", probabilities.Classes[0].Label);
    }
}
