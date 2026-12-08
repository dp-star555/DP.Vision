using System;
using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Conformance;

/// <summary>
/// 边缘测量一致性：边缘强度是 3×3 Sobel 的 L1 幅值，阈值两侧结果分明；直线、圆在像素级容差内吻合真值；
/// 掩码只筛选点，不产生伪边缘；证据不足明确抛错。
/// </summary>
public abstract class EdgeMeasurerConformance
{
    /// <summary>创建被测引擎。</summary>
    protected abstract IEdgeMeasurer Create();

    /// <summary>
    /// 0 | 10 | 20 的竖直斜坡：中间列的 L1 强度为 4×20 = 80，两侧为 40，极大值唯一。
    /// 阈值 70 找到整条边（位于 x = 20.5），阈值 90 没有边缘点。
    /// </summary>
    [TestMethod]
    public void EdgeStrength_IsSobelL1Magnitude()
    {
        var engine = Create();
        const int size = 40;
        using var image = ConformanceImages.Gray(size, size, (x, y) => x < 20 ? 0 : x == 20 ? 10 : 20);
        using var frame = new ImageFrame("edge-strength", image);
        var bounds = new PixelBounds(0, 0, size, size);
        var found = engine.Measure(frame, bounds, new EdgeMeasurementOptions(EEdgeModel.Line, 70, 70));
        Assert.IsTrue(found.PointCount >= size - 2, $"points={found.PointCount}");
        Assert.AreEqual(20.5, found.A.X, .01); Assert.AreEqual(20.5, found.B.X, .01);
        Assert.AreEqual(0, found.RmsError, .01);
        Assert.ThrowsExactly<AlgorithmStatusException>(() => engine.Measure(frame, bounds, new EdgeMeasurementOptions(EEdgeModel.Line, 90, 90)));
    }

    /// <summary>斜直线：抗锯齿渲染的 x = 15.3 + 0.2·y，拟合方向与位置在像素级容差内。</summary>
    [TestMethod]
    public void Line_FitsTruth()
    {
        var engine = Create();
        const int width = 48, height = 40;
        using var image = ConformanceImages.Shape(width, height, 30, 200, (x, y) => x > 15.3 + .2 * y);
        using var frame = new ImageFrame("edge-line", image);
        var result = engine.Measure(frame, new PixelBounds(2, 2, width - 4, height - 4), new EdgeMeasurementOptions(EEdgeModel.Line, 100, 200));
        Assert.AreEqual(EEdgeModel.Line, result.Model);
        double angle = Math.Atan2(result.B.Y - result.A.Y, result.B.X - result.A.X);
        double truth = Math.Atan2(1, .2);
        double difference = Math.Abs(Math.IEEERemainder(angle - truth, Math.PI));
        Assert.IsTrue(difference < 2 * Math.PI / 180, $"angle error {difference * 180 / Math.PI:F2}°");
        foreach (var p in new[] { result.A, result.B, new PointD((result.A.X + result.B.X) / 2, (result.A.Y + result.B.Y) / 2) })
        {
            double distance = Math.Abs(p.X - (15.3 + .2 * p.Y)) / Math.Sqrt(1 + .2 * .2);
            Assert.IsTrue(distance < .75, $"point ({p.X:F2},{p.Y:F2}) is {distance:F2}px from the true line");
        }
    }

    /// <summary>圆：抗锯齿渲染的圆心 (32.3, 30.7)、半径 14.2。</summary>
    [TestMethod]
    public void Circle_FitsTruth()
    {
        var engine = Create();
        const int width = 64, height = 60;
        double cx = 32.3, cy = 30.7, radius = 14.2;
        using var image = ConformanceImages.Shape(width, height, 220, 40, (x, y) => (x - cx) * (x - cx) + (y - cy) * (y - cy) < radius * radius);
        using var frame = new ImageFrame("edge-circle", image);
        var result = engine.Measure(frame, new PixelBounds(0, 0, width, height), new EdgeMeasurementOptions(EEdgeModel.Circle, 100, 200));
        Assert.AreEqual(EEdgeModel.Circle, result.Model);
        Assert.AreEqual(cx, result.A.X, .3); Assert.AreEqual(cy, result.A.Y, .3);
        Assert.AreEqual(radius, result.Radius, .75);
        Assert.IsTrue(result.RmsError < .75, $"rms={result.RmsError:F3}");
    }

    /// <summary>掩码先提取实际边缘再筛选点：只保留下半部分的点，掩码边界不产生伪边缘。</summary>
    [TestMethod]
    public void Mask_FiltersPointsWithoutPhantomEdges()
    {
        var engine = Create();
        const int size = 40;
        using var image = ConformanceImages.Gray(size, size, (x, y) => x < 20 ? 0 : x == 20 ? 60 : 120);
        using var frame = new ImageFrame("edge-mask", image);
        var lower = new RegionGeometry(new[] { new RegionRun(25, 5, 35), new RegionRun(26, 5, 35), new RegionRun(27, 5, 35), new RegionRun(28, 5, 35) });
        var result = engine.Measure(frame, new PixelBounds(0, 0, size, size), new EdgeMeasurementOptions(EEdgeModel.Line, 100, 200, 3), regionMask: lower);
        Assert.AreEqual(4, result.PointCount);
        Assert.AreEqual(20.5, result.A.X, .01); Assert.AreEqual(20.5, result.B.X, .01);
        Assert.AreEqual(25.5, Math.Min(result.A.Y, result.B.Y), .01); Assert.AreEqual(28.5, Math.Max(result.A.Y, result.B.Y), .01);
    }

    /// <summary>平坦图像没有边缘证据，明确抛出证据不足的 AlgorithmStatusException。</summary>
    [TestMethod]
    public void FlatImage_ThrowsInsufficientEvidence()
    {
        var engine = Create();
        using var image = ConformanceImages.Gray(20, 20, (x, y) => 90);
        using var frame = new ImageFrame("edge-flat", image);
        Assert.ThrowsExactly<AlgorithmStatusException>(() => engine.Measure(frame, new PixelBounds(0, 0, 20, 20), new EdgeMeasurementOptions(EEdgeModel.Circle)));
    }

    /// <summary>彩色输入不隐式转换。</summary>
    [TestMethod]
    public void ColorInput_IsNotSupported()
    {
        var engine = Create();
        using var image = VisionImage.CopyFrom(new ImageInfo(8, 8, EPixelLayout.Bgr24), new byte[192]);
        using var frame = new ImageFrame("edge-color", image);
        Assert.ThrowsExactly<NotSupportedException>(() => engine.Measure(frame, new PixelBounds(0, 0, 8, 8), new EdgeMeasurementOptions(EEdgeModel.Line)));
    }
}
