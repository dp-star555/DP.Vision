using System;
using System.Runtime.InteropServices;
using DP.Vision.OpenCv;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using OpenCvSharp;

namespace DP.Vision.Algorithms.Tests;

/// <summary>动态模板金字塔定位：旋转目标的位置/角度、模板参考与身份、模型缓存，以及与旧平方差引擎在平移时一致。</summary>
[TestClass]
public sealed class PyramidTemplatePoseLocatorTests
{
    private const double Degree = Math.PI / 180;

    [TestMethod]
    [DataRow(EOpenCvPyramidTemplateKind.Shape, 23.5)]
    [DataRow(EOpenCvPyramidTemplateKind.Ncc, -141.2)]
    public void FindsRotatedTarget_WithTemplateIdentityAndCenterReference(EOpenCvPyramidTemplateKind kind, double degrees)
    {
        using var source = Label(320, 240, 5);
        using var template = Crop(source, new Rect(100, 70, 120, 90), "template");
        var center = new Point2d(301.4, 212.7);
        using var scene = Scene(source, new Point2d(160, 115), 640, 480, center, degrees * Degree, 9);
        using var locator = new OpenCvPyramidTemplatePoseLocator(kind);
        var result = locator.Locate(scene, template, new PixelBounds(0, 0, 640, 480), new TemplatePoseOptions(-Math.PI, Math.PI, 1, 1, .7));
        Assert.IsTrue(result.Found, result.Summary);
        Assert.AreEqual(center.X, result.CenterX, .4); Assert.AreEqual(center.Y, result.CenterY, .4);
        Assert.AreEqual(degrees, result.AngleDegrees, kind == EOpenCvPyramidTemplateKind.Shape ? .2 : .4);
        Assert.AreEqual("template", result.TemplateFrameId);
        Assert.AreEqual(60, result.Reference.OriginX); Assert.AreEqual(45, result.Reference.OriginY);
        Assert.AreEqual(result.CenterX, result.ReferenceX, 1e-9);
    }

    [TestMethod]
    public void ReusesModelUntilTemplateContentChanges()
    {
        using var source = Label(320, 240, 6);
        using var first = Crop(source, new Rect(100, 70, 120, 90), "a");
        using var same = Crop(source, new Rect(100, 70, 120, 90), "b");
        using var other = Crop(source, new Rect(40, 30, 120, 90), "c");
        using var scene = Scene(source, new Point2d(160, 120), 400, 300, new Point2d(200, 150), 0, 4);
        using var locator = new OpenCvPyramidTemplatePoseLocator(EOpenCvPyramidTemplateKind.Shape);
        var options = new TemplatePoseOptions(-10 * Degree, 10 * Degree, 1, 1, .7);
        var bounds = new PixelBounds(0, 0, 400, 300);
        locator.Locate(scene, first, bounds, options);
        locator.Locate(scene, same, bounds, options);
        Assert.AreEqual(1, locator.ModelBuilds);
        locator.Locate(scene, other, bounds, options);
        Assert.AreEqual(2, locator.ModelBuilds);
    }

    [TestMethod]
    public void Translation_AgreesWithLegacySquaredDifference()
    {
        using var source = Label(320, 240, 7);
        using var template = Crop(source, new Rect(90, 60, 100, 80), "t");
        using var scene = Scene(source, new Point2d(160, 120), 400, 300, new Point2d(181, 163), 0, 3);
        var bounds = new PixelBounds(0, 0, 400, 300);
        var legacy = new OpenCvTemplatePoseLocator().Locate(scene, template, bounds, new TemplatePoseOptions(0, 0, 1, 1, .9, 2000000000));
        using var locator = new OpenCvPyramidTemplatePoseLocator(EOpenCvPyramidTemplateKind.Shape);
        var pyramid = locator.Locate(scene, template, bounds, new TemplatePoseOptions(0, 0, 1, 1, .7));
        Assert.IsTrue(legacy.Found && pyramid.Found, legacy.Summary + " / " + pyramid.Summary);
        Assert.AreEqual(legacy.CenterX, pyramid.CenterX, .5); Assert.AreEqual(legacy.CenterY, pyramid.CenterY, .5);
        Assert.AreEqual(legacy.ReferenceX, pyramid.ReferenceX, .5); Assert.AreEqual(legacy.ReferenceY, pyramid.ReferenceY, .5);
    }

    private static ImageFrame Label(int width, int height, int seed)
    {
        var random = new Random(seed);
        using var mat = new Mat(height, width, MatType.CV_8UC1, Scalar.All(200));
        for (int i = 0; i < width * height / 900; i++)
        {
            var p = new OpenCvSharp.Point(random.Next(width), random.Next(height));
            switch (random.Next(3))
            {
                case 0: Cv2.PutText(mat, "DP" + random.Next(1000), p, HersheyFonts.HersheySimplex, .4 + random.NextDouble(), Scalar.All(random.Next(10, 90)), 1 + random.Next(2)); break;
                case 1: Cv2.Rectangle(mat, new Rect(p.X, p.Y, 5 + random.Next(30), 5 + random.Next(20)), Scalar.All(random.Next(0, 255)), -1); break;
                default: Cv2.Line(mat, p, new OpenCvSharp.Point(p.X + random.Next(-40, 40), p.Y + random.Next(-40, 40)), Scalar.All(random.Next(0, 120)), 1 + random.Next(3)); break;
            }
        }
        Cv2.GaussianBlur(mat, mat, new OpenCvSharp.Size(3, 3), .8);
        return Frame("label-" + seed, mat);
    }

    private static ImageFrame Crop(ImageFrame frame, Rect rect, string id)
    {
        using var mat = ToMat(frame); using var crop = new Mat(mat, rect);
        return Frame(id, crop.Clone());
    }

    /// <summary>把样图中 sourceCenter（像素边界坐标）旋转 angle（顺时针为正）后放到 center，背景为另一张随机图。</summary>
    private static ImageFrame Scene(ImageFrame source, Point2d sourceCenter, int width, int height, Point2d center, double angle, int seed)
    {
        using var src = ToMat(source);
        double c = Math.Cos(angle), s = Math.Sin(angle), px = sourceCenter.X - .5, py = sourceCenter.Y - .5, qx = center.X - .5, qy = center.Y - .5;
        using var matrix = new Mat(2, 3, MatType.CV_64FC1);
        matrix.Set(0, 0, c); matrix.Set(0, 1, -s); matrix.Set(0, 2, qx - (c * px - s * py));
        matrix.Set(1, 0, s); matrix.Set(1, 1, c); matrix.Set(1, 2, qy - (s * px + c * py));
        using var warped = new Mat(); Cv2.WarpAffine(src, warped, matrix, new OpenCvSharp.Size(width, height), InterpolationFlags.Cubic, BorderTypes.Constant, Scalar.All(0));
        using var ones = new Mat(src.Size(), MatType.CV_8UC1, Scalar.All(255)); using var cover = new Mat();
        Cv2.WarpAffine(ones, cover, matrix, new OpenCvSharp.Size(width, height), InterpolationFlags.Nearest, BorderTypes.Constant, Scalar.All(0));
        using var background = Label(width, height, 1000 + seed);
        using var scene = ToMat(background);
        warped.CopyTo(scene, cover);
        return Frame("scene-" + seed, scene);
    }

    private static Mat ToMat(ImageFrame frame)
    {
        var info = frame.Image.Info; var bytes = new byte[info.Width * info.Height];
        frame.Image.CopyTo(0, bytes, 0, bytes.Length);
        var mat = new Mat(info.Height, info.Width, MatType.CV_8UC1);
        Marshal.Copy(bytes, 0, mat.Data, bytes.Length);
        return mat;
    }

    private static ImageFrame Frame(string id, Mat mat)
    {
        var bytes = new byte[mat.Rows * mat.Cols];
        for (int y = 0; y < mat.Rows; y++) Marshal.Copy(mat.Ptr(y), bytes, y * mat.Cols, mat.Cols);
        using var image = VisionImage.CopyFrom(new ImageInfo(mat.Cols, mat.Rows, EPixelLayout.Gray8), bytes);
        return new ImageFrame(id, image);
    }
}
