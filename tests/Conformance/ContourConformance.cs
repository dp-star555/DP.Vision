using System;
using System.Linq;
using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Conformance;

/// <summary>
/// 亚像素轮廓一致性：抗锯齿渲染的圆与矩形，轮廓点到真实边界的距离 ≤ 0.15 像素，闭合与条数符合预期；掩码与范围只筛选、不产生伪边缘。
/// </summary>
public abstract class ContourConformance
{
    /// <summary>创建被测引擎。</summary>
    protected abstract IContourExtractor Create();

    private const double Cx = 40.4, Cy = 35.7, R = 18.3;

    /// <summary>8×8 超采样渲染。</summary>
    private static IImageSource Render(int w, int h, Func<double, double, bool> inside, int background = 40, int foreground = 200) =>
        ConformanceImages.Gray(w, h, (x, y) =>
        {
            int n = 0;
            for (int sy = 0; sy < 8; sy++) for (int sx = 0; sx < 8; sx++) if (inside(x + (sx + .5) / 8, y + (sy + .5) / 8)) n++;
            return (int)Math.Round(background + (foreground - background) * n / 64.0);
        });

    private static bool Disc(double x, double y) => (x - Cx) * (x - Cx) + (y - Cy) * (y - Cy) <= R * R;

    [TestMethod]
    public void Circle_IsOneClosedSubPixelContour()
    {
        var engine = Create();
        using var image = Render(90, 75, Disc);
        using var frame = new ImageFrame("f", image);
        var result = engine.Extract(frame, new PixelBounds(0, 0, 90, 75), new ContourOptions(100, 200));
        Assert.AreEqual("f", result.FrameId);
        Assert.AreEqual(1, result.Count, "条数");
        var contour = result.Contours[0];
        Assert.IsTrue(contour.Closed, "应闭合");
        Assert.IsTrue(contour.Points.Count > 100);
        double worst = contour.Points.Max(p => Math.Abs(Math.Sqrt((p.X - Cx) * (p.X - Cx) + (p.Y - Cy) * (p.Y - Cy)) - R));
        Assert.IsTrue(worst <= .15, $"最大偏差 {worst:F3}");
        Assert.AreEqual(2 * Math.PI * R, result.TotalLength, 2 * Math.PI * R * .08);
    }

    [TestMethod]
    public void MaskAndBounds_OnlySelectEdges()
    {
        var engine = Create();
        using var image = Render(120, 60, (x, y) => (x >= 10.3 && x <= 40.6 && y >= 12.2 && y <= 45.7) || (x >= 70.5 && x <= 105.2 && y >= 15.4 && y <= 40.1));
        using var frame = new ImageFrame("f", image);
        var all = engine.Extract(frame, new PixelBounds(0, 0, 120, 60), new ContourOptions(100, 200));
        Assert.AreEqual(2, all.Count);
        Assert.IsTrue(all.Contours.All(c => c.Closed));
        // 左矩形的竖边应落在 10.3 和 40.6 附近。
        var left = all.Contours.First(c => c.Points[0].X < 60);
        Assert.IsTrue(left.Points.Where(p => p.Y > 20 && p.Y < 38 && p.X < 25).All(p => Math.Abs(p.X - 10.3) <= .15));
        var mask = new RegionGeometry(Enumerable.Range(0, 60).Select(y => new RegionRun(y, 60, 120)));
        var masked = engine.Extract(frame, new PixelBounds(0, 0, 120, 60), new ContourOptions(100, 200), mask);
        Assert.AreEqual(1, masked.Count);
        Assert.IsTrue(masked.Contours[0].Points.All(p => p.X > 60));
        var part = engine.Extract(frame, new PixelBounds(0, 0, 25, 60), new ContourOptions(100, 200));
        Assert.IsTrue(part.Count >= 1 && part.Contours.All(c => !c.Closed && c.Points.All(p => p.X < 25.5)));
    }

    [TestMethod]
    public void FlatImage_HasNoContours()
    {
        var engine = Create();
        using var image = ConformanceImages.Gray(40, 30, (x, y) => 128);
        using var frame = new ImageFrame("f", image);
        Assert.AreEqual(0, engine.Extract(frame, new PixelBounds(0, 0, 40, 30), new ContourOptions()).Count);
    }
}
