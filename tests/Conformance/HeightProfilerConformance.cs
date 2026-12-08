using System;
using System.Linq;
using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Conformance;

/// <summary>截面轮廓一致性：采样数与世界距离、像素中心精确取值、插值、台阶高度、带宽平均、无效点、基准面、参数拒绝。</summary>
public abstract class HeightProfilerConformance
{
    /// <summary>创建被测引擎。</summary>
    protected abstract IHeightProfiler Create();

    /// <summary>40×10、间距 0.1×0.2：列 &lt; 20 高 1，列 ≥ 20 高 3（台阶）；第 5 行第 30 列无效。</summary>
    private static VisionHeightMap Step()
    {
        int w = 40, h = 10; var z = new float[w * h];
        for (int r = 0; r < h; r++) for (int c = 0; c < w; c++) z[r * w + c] = c < 20 ? 1f : 3f;
        z[5 * w + 30] = float.NaN;
        return VisionHeightMap.FromHeights(w, h, z, .1, .2);
    }

    /// <summary>沿第 2 行像素中心从列 0 到列 39：40 个采样，距离按列间距 0.1 换算，台阶两侧取值精确。</summary>
    [TestMethod]
    public void Horizontal_SamplesPixelCentres()
    {
        var p = Create().Extract(Step(), new PointD(.5, 2.5), new PointD(39.5, 2.5));
        Assert.AreEqual(40, p.Samples.Count);
        Assert.AreEqual(3.9, p.Length, 1e-9);
        Assert.AreEqual(.1, p.Samples[1].Distance, 1e-9);
        Assert.AreEqual(1, p.Samples[19].Height, 1e-9); Assert.AreEqual(3, p.Samples[20].Height, 1e-9);
        Assert.AreEqual(1, p.Min, 1e-9); Assert.AreEqual(3, p.Max, 1e-9); Assert.AreEqual(2, p.PeakToValley, 1e-9);
        Assert.AreEqual(40, p.ValidCount);
        Assert.AreEqual(3, p.DisplayItems.Count);
    }

    /// <summary>半像素采样落在两列之间，台阶处插值为 2；竖直方向距离按行间距 0.2 换算。</summary>
    [TestMethod]
    public void Interpolates_AndScalesVertically()
    {
        var p = Create().Extract(Step(), new PointD(19.5, 2.5), new PointD(20.5, 2.5), new HeightProfileOptions { Step = .5 });
        Assert.AreEqual(3, p.Samples.Count);
        Assert.AreEqual(2, p.Samples[1].Height, 1e-9);
        var v = Create().Extract(Step(), new PointD(5.5, .5), new PointD(5.5, 9.5));
        Assert.AreEqual(10, v.Samples.Count); Assert.AreEqual(1.8, v.Length, 1e-9);
    }

    /// <summary>无效点：中心线经过无效像素得到 NaN；带宽 3 时用相邻行的有效值补上。</summary>
    [TestMethod]
    public void Invalid_AndBandAverage()
    {
        var line = Create().Extract(Step(), new PointD(25.5, 5.5), new PointD(35.5, 5.5));
        Assert.IsTrue(double.IsNaN(line.Samples[5].Height));
        Assert.AreEqual(10, line.ValidCount);
        var band = Create().Extract(Step(), new PointD(25.5, 5.5), new PointD(35.5, 5.5), new HeightProfileOptions { BandWidth = 3 });
        Assert.AreEqual(3, band.Samples[5].Height, 1e-9);
        Assert.AreEqual(11, band.ValidCount);
    }

    /// <summary>相对基准面 z = 1：台阶左侧 0、右侧 2。</summary>
    [TestMethod]
    public void Reference_GivesRelativeHeights()
    {
        var p = Create().Extract(Step(), new PointD(.5, 2.5), new PointD(39.5, 2.5), new HeightProfileOptions { Reference = VisionPlane.Horizontal(1) });
        Assert.AreEqual(0, p.Samples[0].Height, 1e-9); Assert.AreEqual(2, p.Samples[39].Height, 1e-9);
        Assert.IsTrue(p.RelativeToReference);
    }

    /// <summary>采样间隔过小、带宽为 0、采样数超限拒绝。</summary>
    [TestMethod]
    public void Rejects_InvalidInput()
    {
        var engine = Create();
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => engine.Extract(Step(), new PointD(0, 0), new PointD(10, 0), new HeightProfileOptions { Step = 0 }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => engine.Extract(Step(), new PointD(0, 0), new PointD(10, 0), new HeightProfileOptions { BandWidth = 0 }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => engine.Extract(Step(), new PointD(0, 0), new PointD(10, 0), new HeightProfileOptions { MaxSamples = 5 }));
    }
}
