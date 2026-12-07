using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Algorithms.Tests;

/// <summary>按旋转矩形摆正裁剪，以及裁图上的检测框换回原图。</summary>
[TestClass]
public sealed class StraightenCropTests
{
    private static ImageFrame Gradient(out IImageSource image)
    {
        var pixels = new byte[80 * 60];
        for (int y = 0; y < 60; y++) for (int x = 0; x < 80; x++) pixels[y * 80 + x] = (byte)(x * 3);
        image = VisionImage.CopyFrom(new ImageInfo(80, 60, EPixelLayout.Gray8), pixels);
        return new ImageFrame("g", image, "cam");
    }

    [TestMethod]
    public void AxisAlignedRectangle_CopiesPixelsExactly()
    {
        using var frame = Gradient(out var image);
        using var _ = image;
        using var crop = LocatedRoiPreview.Straighten(frame, new RectangleGeometry(new PointD(30, 20), 20, 10));
        Assert.AreEqual(20, crop.Image.Info.Width);
        Assert.AreEqual(10, crop.Image.Info.Height);
        var pixels = Pixels(crop.Image);
        Assert.AreEqual((byte)(20 * 3), pixels[0]);
        Assert.AreEqual((byte)(39 * 3), pixels[19]);
        var origin = crop.PreviewToImage.Map(new Coordinate2D(0, 0));
        Assert.AreEqual(20, origin.X, 1e-12); Assert.AreEqual(15, origin.Y, 1e-12);
    }

    [TestMethod]
    public void RotatedRectangle_RunsAlongItsAxis()
    {
        using var frame = Gradient(out var image);
        using var _ = image;
        // 旋转 90°：裁图的 X 轴沿原图 +Y，梯度沿原图 X，所以裁图每行灰度相同、各行递减。
        using var crop = LocatedRoiPreview.Straighten(frame, new RectangleGeometry(new PointD(40, 30), 20, 10, Math.PI / 2));
        Assert.AreEqual(20, crop.Image.Info.Width);
        var pixels = Pixels(crop.Image);
        for (int y = 0; y < 10; y++)
        {
            Assert.IsTrue(pixels.Skip(y * 20).Take(20).All(v => v == pixels[y * 20]), $"row {y}");
            if (y > 0) Assert.IsTrue(pixels[y * 20] < pixels[(y - 1) * 20]);
        }
        Assert.ThrowsExactly<InvalidOperationException>(() => LocatedRoiPreview.Straighten(frame, new RectangleGeometry(new PointD(5, 5), 30, 10, .3)));
    }

    [TestMethod]
    public void Detections_MapBackWithCropRotation()
    {
        var cropToImage = CoordinateMatrix2D.FromAffine(0, -1, 50, 1, 0, 10); // 裁图转 90° 放在 (50,10)
        var cropResult = DeepVision.MapDetections(
            DeepVision.MapDetections(EmptyResult(new DeepDetection("x", .9, 2, 4, 6, 2)), "crop", CoordinateMatrix2D.Identity),
            "image", cropToImage);
        var d = cropResult.Detections.Single();
        Assert.AreEqual("image", cropResult.FrameId);
        Assert.AreEqual(50 - 5, d.Center.X, 1e-12); Assert.AreEqual(10 + 5, d.Center.Y, 1e-12);
        Assert.AreEqual(Math.PI / 2, d.Angle, 1e-12);
        Assert.AreEqual(6, d.Width, 1e-12); Assert.AreEqual(2, d.Height, 1e-12);
        Assert.AreEqual(Math.PI / 2, d.Box.Angle, 1e-12);
    }

    private static byte[] Pixels(IImageSource image)
    {
        var pixels = new byte[image.Info.Width * image.Info.Height];
        image.CopyTo(0, pixels, 0, pixels.Length);
        return pixels;
    }

    private static DeepDetectionResult EmptyResult(DeepDetection detection)
    {
        // DeepDetectionResult 只能由 DeepVision 生成：用恒等映射把单个框包成结果。
        var tensor = new DeepTensor(new[] { 1, 2, 5 }, new float[] { (float)detection.Center.X, (float)detection.Center.Y, (float)detection.Width, (float)detection.Height, .9f, 2, 2, 2, 2, .1f });
        using var image = VisionImage.CopyFrom(new ImageInfo(16, 16, EPixelLayout.Gray8), new byte[256]);
        using var frame = new ImageFrame("crop", image);
        DeepVision.Prepare(frame, new PixelBounds(0, 0, 16, 16), new DeepPreprocessing(16, 16), out var map);
        return DeepVision.Detect("crop", tensor, new[] { "x" }, map, .5, .5);
    }
}
