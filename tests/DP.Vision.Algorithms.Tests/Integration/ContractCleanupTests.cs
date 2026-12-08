using System;
using System.Linq;
using DP.Vision.OpenCv;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Algorithms.Tests;

/// <summary>契约遗留问题的回归：失败归类、几何拟合与标定解耦、平移模板默认阈值、参数名。</summary>
[TestClass]
public sealed class ContractCleanupTests
{
    /// <summary>证据不足和不支持的输入能归为检测结论，其余异常仍是故障。</summary>
    [TestMethod]
    public void Classify_SeparatesVerdictsFromFaults()
    {
        Assert.AreEqual(EAlgorithmStatus.InsufficientEvidence,
            AlgorithmStatus.Classify(AlgorithmStatusException.InsufficientEvidence("x", "m")));
        Assert.AreEqual(EAlgorithmStatus.UnsupportedInput, AlgorithmStatus.Classify(new NotSupportedException()));
        Assert.IsNull(AlgorithmStatus.Classify(new InvalidOperationException()));
        Assert.IsNull(AlgorithmStatus.Classify(new ArgumentException()));
        Assert.IsNull(AlgorithmStatus.Classify(new OperationCanceledException()));
        Assert.IsInstanceOfType(AlgorithmStatusException.InsufficientEvidence("x", "m"), typeof(InvalidOperationException));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new AlgorithmStatusException(EAlgorithmStatus.Completed, "x", "m"));
    }

    /// <summary>边缘找不到时，异常带稳定的原因码。</summary>
    [TestMethod]
    public void EdgeMeasurement_InsufficientPoints_CarriesReason()
    {
        var error = Assert.ThrowsExactly<AlgorithmStatusException>(() =>
            EdgeMeasurementResult.FromPoints("f", EEdgeModel.Line, new[] { new Coordinate2D(0, 0) }, 6));
        Assert.AreEqual(EAlgorithmStatus.InsufficientEvidence, error.Status);
        Assert.AreEqual("insufficient_edge_points", error.ReasonCode);
    }

    /// <summary>测量的圆拟合不再借用标定求解器，两者结果一致。</summary>
    [TestMethod]
    public void CircleFit_SharedByMeasurementAndCalibration()
    {
        var points = Enumerable.Range(0, 12).Select(i => new Coordinate2D(
            1000 + 40 * Math.Cos(i * Math.PI / 6), -500 + 40 * Math.Sin(i * Math.PI / 6))).ToArray();
        var center = GeometryFitting.FitCircleCenter(points);
        Assert.AreEqual(1000, center.X, 1e-9); Assert.AreEqual(-500, center.Y, 1e-9);
        var rotation = CalibrationSolver.FitRotationCenter(points);
        Assert.AreEqual(center.X, rotation.X, 1e-12); Assert.AreEqual(center.Y, rotation.Y, 1e-12);
        var edge = EdgeMeasurementResult.FromPoints("f", EEdgeModel.Circle, points, 6);
        Assert.AreEqual(40, edge.Radius, 1e-9);
    }

    /// <summary>平方差分数不对对比度归一：平坦区域对花纹模板约 0.94，默认 0.95 不再误检；真实目标加噪声仍能找到。</summary>
    [TestMethod]
    public void TranslationTemplate_DefaultThreshold_RejectsFlatArea()
    {
        const int size = 16;
        var templatePixels = new byte[size * size];
        for (int y = 0; y < size; y++) for (int x = 0; x < size; x++)
            templatePixels[y * size + x] = (byte)(((x / 4 + y / 4) & 1) == 0 ? 64 : 192);
        using var templateImage = VisionImage.CopyFrom(new ImageInfo(size, size, EPixelLayout.Gray8), templatePixels);
        using var template = new ImageFrame("t", templateImage);

        var flat = Enumerable.Repeat((byte)128, 80 * 60).ToArray();
        using var flatImage = VisionImage.CopyFrom(new ImageInfo(80, 60, EPixelLayout.Gray8), flat);
        using var flatFrame = new ImageFrame("flat", flatImage);
        var locator = new OpenCvTemplateLocator();
        var miss = locator.Locate(flatFrame, new PixelBounds(0, 0, 80, 60), template, new PixelBounds(0, 0, size, size));
        Assert.IsTrue(miss.Score > .9 && miss.Score < .95, $"score {miss.Score}");
        Assert.IsFalse(miss.Found);

        var random = new Random(5);
        var scene = flat.ToArray();
        for (int y = 0; y < size; y++) for (int x = 0; x < size; x++)
            scene[(20 + y) * 80 + 30 + x] = (byte)Math.Max(0, Math.Min(255, templatePixels[y * size + x] + random.Next(-12, 13)));
        using var sceneImage = VisionImage.CopyFrom(new ImageInfo(80, 60, EPixelLayout.Gray8), scene);
        using var sceneFrame = new ImageFrame("scene", sceneImage);
        var hit = locator.Locate(sceneFrame, new PixelBounds(0, 0, 80, 60), template, new PixelBounds(0, 0, size, size));
        Assert.IsTrue(hit.Found);
        Assert.AreEqual(38, hit.CenterX, 1e-9); Assert.AreEqual(28, hit.CenterY, 1e-9);
    }

    /// <summary>多个参数一起判空时，异常指出真正为空的那个参数。</summary>
    [TestMethod]
    public void NullChecks_NameTheNullArgument()
    {
        using var image = VisionImage.CopyFrom(new ImageInfo(4, 4, EPixelLayout.Gray8), new byte[16]);
        using var frame = new ImageFrame("f", image);
        var error = Assert.ThrowsExactly<ArgumentNullException>(() =>
            new OpenCvTemplateLocator().Locate(frame, new PixelBounds(0, 0, 4, 4), null!, new PixelBounds(0, 0, 2, 2)));
        Assert.AreEqual("template", error.ParamName);
        var mask = Assert.ThrowsExactly<ArgumentNullException>(() =>
            InspectionMask.Compose(image, Array.Empty<Geometry>(), null!));
        Assert.AreEqual("exclude", mask.ParamName);
        var band = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => ImageCorrectionChecks.BandPass(image, 1, 500, 1, 0));
        Assert.AreEqual("highPassSigma", band.ParamName);
    }
}
