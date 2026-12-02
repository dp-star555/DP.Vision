using System;
using System.Linq;
using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Conformance;

/// <summary>
/// 卡尺一致性：沿 Start→End 采样，Rising 为沿采样方向由暗到亮；对称斜坡边缘的位置在 0.1 像素内吻合；
/// 反向采样极性反转；边缘按距离排序；采样带越界明确抛错；没有边缘是正常完成。
/// </summary>
public abstract class CaliperMeasurerConformance
{
    /// <summary>创建被测引擎。</summary>
    protected abstract ICaliperMeasurer Create();

    private const int Size = 52;

    /// <summary>沿 x 方向：x = 20.5 处由暗到亮、x = 35.5 处由亮到暗（中间列取半值，边缘位置对称）。</summary>
    private static IImageSource Columns() => ConformanceImages.Gray(Size, Size, (x, y) => x < 20 ? 20 : x == 20 ? 70 : x < 35 ? 120 : x == 35 ? 70 : 20);

    /// <summary>两种极性都找到，位置、距离、梯度符号和排序符合契约。</summary>
    [TestMethod]
    public void Horizontal_FindsBothEdgesInOrder()
    {
        var engine = Create();
        using var image = Columns();
        using var frame = new ImageFrame("caliper-h", image);
        var result = engine.Measure(frame, new CaliperOptions(new PointD(5.5, 25.5), new PointD(45.5, 25.5), 2, 10));
        Assert.AreEqual(2, result.Count);
        Assert.AreEqual(20.5, result.Edges[0].Position.X, .1); Assert.AreEqual(25.5, result.Edges[0].Position.Y, .1);
        Assert.AreEqual(15, result.Edges[0].Distance, .1); Assert.IsTrue(result.Edges[0].Gradient > 0);
        Assert.AreEqual(35.5, result.Edges[1].Position.X, .1); Assert.AreEqual(30, result.Edges[1].Distance, .1);
        Assert.IsTrue(result.Edges[1].Gradient < 0);
        Assert.IsTrue(result.Profile.Count >= 2);
        Assert.AreEqual(40, result.SampleStep * (result.Profile.Count - 1), 1e-6);
        Assert.AreEqual(20, result.Profile[0], 1); Assert.AreEqual(120, result.Profile[result.Profile.Count / 2], 1);
    }

    /// <summary>极性筛选：Rising 只要由暗到亮，Falling 只要由亮到暗。</summary>
    [TestMethod]
    public void Polarity_SelectsDirection()
    {
        var engine = Create();
        using var image = Columns();
        using var frame = new ImageFrame("caliper-polarity", image);
        var rising = engine.Measure(frame, new CaliperOptions(new PointD(5.5, 25.5), new PointD(45.5, 25.5), 2, 10, ECaliperPolarity.Rising));
        Assert.AreEqual(1, rising.Count); Assert.AreEqual(20.5, rising.Edges[0].Position.X, .1);
        var falling = engine.Measure(frame, new CaliperOptions(new PointD(5.5, 25.5), new PointD(45.5, 25.5), 2, 10, ECaliperPolarity.Falling));
        Assert.AreEqual(1, falling.Count); Assert.AreEqual(35.5, falling.Edges[0].Position.X, .1);
    }

    /// <summary>反向采样：同一条边在反方向上极性相反，距离从新的起点量起。</summary>
    [TestMethod]
    public void Reversed_FlipsPolarityAndDistance()
    {
        var engine = Create();
        using var image = Columns();
        using var frame = new ImageFrame("caliper-reverse", image);
        var result = engine.Measure(frame, new CaliperOptions(new PointD(45.5, 25.5), new PointD(5.5, 25.5), 2, 10, ECaliperPolarity.Rising));
        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(35.5, result.Edges[0].Position.X, .1); Assert.AreEqual(10, result.Edges[0].Distance, .1);
        Assert.IsTrue(result.Edges[0].Gradient > 0);
    }

    /// <summary>沿 y 向下与沿 y 向上：校验角度换算（图像 y 向下，顺时针为正）。</summary>
    [TestMethod]
    public void Vertical_RespectsImageAxisDirection()
    {
        var engine = Create();
        using var image = ConformanceImages.Gray(Size, Size, (x, y) => y < 20 ? 30 : y == 20 ? 80 : 130);
        using var frame = new ImageFrame("caliper-v", image);
        var down = engine.Measure(frame, new CaliperOptions(new PointD(25.5, 5.5), new PointD(25.5, 45.5), 2, 10, ECaliperPolarity.Rising));
        Assert.AreEqual(1, down.Count); Assert.AreEqual(20.5, down.Edges[0].Position.Y, .1); Assert.AreEqual(25.5, down.Edges[0].Position.X, .1);
        var up = engine.Measure(frame, new CaliperOptions(new PointD(25.5, 45.5), new PointD(25.5, 5.5), 2, 10, ECaliperPolarity.Rising));
        Assert.AreEqual(0, up.Count);
    }

    /// <summary>斜向 45° 采样穿过竖直边缘：交点位置与距离吻合。</summary>
    [TestMethod]
    public void Diagonal_LocatesCrossing()
    {
        var engine = Create();
        using var image = Columns();
        using var frame = new ImageFrame("caliper-d", image);
        var result = engine.Measure(frame, new CaliperOptions(new PointD(8.5, 10.5), new PointD(28.5, 30.5), 1, 5, ECaliperPolarity.Rising));
        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(20.5, result.Edges[0].Position.X, .15); Assert.AreEqual(22.5, result.Edges[0].Position.Y, .15);
        Assert.AreEqual(12 * Math.Sqrt(2), result.Edges[0].Distance, .2);
    }

    /// <summary>平坦图像没有边缘，正常完成。</summary>
    [TestMethod]
    public void Flat_IsEmptyResult()
    {
        var engine = Create();
        using var image = ConformanceImages.Gray(Size, Size, (x, y) => 77);
        using var frame = new ImageFrame("caliper-flat", image);
        var result = engine.Measure(frame, new CaliperOptions(new PointD(5.5, 25.5), new PointD(45.5, 25.5)));
        Assert.AreEqual(0, result.Count); Assert.AreEqual(EAlgorithmStatus.Completed, result.Status);
        Assert.IsTrue(result.Profile.All(v => Math.Abs(v - 77) < 1e-6));
    }

    /// <summary>采样带超出像素中心范围时抛出参数异常。</summary>
    [TestMethod]
    public void BandOutsideImage_Throws()
    {
        var engine = Create();
        using var image = Columns();
        using var frame = new ImageFrame("caliper-outside", image);
        Assert.Throws<ArgumentException>(() => engine.Measure(frame, new CaliperOptions(new PointD(5.5, 1.5), new PointD(45.5, 1.5), 3)));
    }
}
