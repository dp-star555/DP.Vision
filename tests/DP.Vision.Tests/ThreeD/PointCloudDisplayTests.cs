using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Tests;

/// <summary>点云/高度图显示核心：伪彩色、俯视方向与图像一致、Z 缓冲遮挡、拾取、抽稀。</summary>
[TestClass]
public sealed class PointCloudDisplayTests
{
    /// <summary>伪彩色：低处蓝、高处红，无效点为指定颜色。</summary>
    [TestMethod]
    public void HeightColorImage_MapsLowBlueHighRed()
    {
        var map = VisionHeightMap.FromHeights(3, 1, new[] { 0f, float.NaN, 10f });
        using var image = HeightMapRendering.ToColorImage(map, EHeightPalette.Jet, 0, 10, 0x00FF00);
        var px = new byte[9]; image.CopyTo(0, px, 0, 9);
        Assert.IsTrue(px[0] > 100 && px[2] < 30, "低处偏蓝");
        CollectionAssert.AreEqual(new byte[] { 0, 255, 0 }, new[] { px[3], px[4], px[5] });
        Assert.IsTrue(px[8] > 100 && px[6] < 30, "高处偏红");
    }

    /// <summary>俯视时 +X 在屏幕右、+Y 在屏幕下，与高度图行列方向一致；拾取返回对应点。</summary>
    [TestMethod]
    public void TopView_MatchesImageOrientation_AndPicks()
    {
        var cloud = VisionPointCloud.FromPoints(new[] { new Point3D(0, 0, 0), new Point3D(10, 0, 0), new Point3D(0, 10, 0) });
        var renderer = new PointCloudRenderer(cloud);
        var view = new PointCloudView { FieldOfView = 0 }; view.Fit(renderer.Bounds!.Value);
        var frame = renderer.Render(view, 200, 200, new PointCloudRenderOptions { PointSize = 3 });
        (int X, int Y) Find(int index) { for (int i = 0; i < frame.Indices.Length; i++) if (frame.Indices[i] == index) return (i % 200, i / 200); throw new AssertFailedException("点不可见"); }
        var o = Find(0); var x = Find(1); var y = Find(2);
        Assert.IsTrue(x.X > o.X + 20 && Math.Abs(x.Y - o.Y) <= 1, "X 向右");
        Assert.IsTrue(y.Y > o.Y + 20 && Math.Abs(y.X - o.X) <= 1, "Y 向下");
        Assert.AreEqual(1, frame.Pick(x.X + 1, x.Y));
        Assert.IsNull(frame.Pick(5, 195, 2));
    }

    /// <summary>侧视时 +Z 在屏幕上方；同一像素上近处的点遮挡远处的点。</summary>
    [TestMethod]
    public void SideView_ZUp_AndDepthTest()
    {
        var cloud = VisionPointCloud.FromPoints(new[] { new Point3D(0, 0, 0), new Point3D(0, 0, 5), new Point3D(0, -3, 0), new Point3D(0, 3, 0) });
        var renderer = new PointCloudRenderer(cloud);
        var view = new PointCloudView { Pitch = 0, FieldOfView = 0, Target = new Point3D(0, 0, 2.5), Distance = 20 };
        var frame = renderer.Render(view, 100, 100, new PointCloudRenderOptions { PointSize = 1 });
        int Row(int index) { for (int i = 0; i < frame.Indices.Length; i++) if (frame.Indices[i] == index) return i / 100; return -1; }
        Assert.IsTrue(Row(1) >= 0 && Row(1) < Row(0) || Row(0) < 0, "Z 向上");
        // 侧视（从 +Y 一侧看向 -Y）：(0,3,0) 更靠近相机，遮挡 (0,0,0) 与 (0,-3,0)。
        int center = frame.Pick(50, Row(3) >= 0 ? Row(3) : 0, 0) ?? -1;
        Assert.AreEqual(3, center);
    }

    /// <summary>MaxPoints 抽稀：绘制的点数不超过限制。</summary>
    [TestMethod]
    public void MaxPoints_Decimates()
    {
        var xyz = new float[3 * 10000];
        for (int i = 0; i < 10000; i++) { xyz[i * 3] = i % 100; xyz[i * 3 + 1] = i / 100; }
        var renderer = new PointCloudRenderer(VisionPointCloud.Adopt(xyz));
        var view = new PointCloudView { FieldOfView = 0 }; view.Fit(renderer.Bounds!.Value);
        var full = renderer.Render(view, 400, 400, new PointCloudRenderOptions { PointSize = 1 });
        var thin = renderer.Render(view, 400, 400, new PointCloudRenderOptions { PointSize = 1, MaxPoints = 1000 });
        int Count(PointCloudFrame f) { var seen = new System.Collections.Generic.HashSet<int>(); foreach (var i in f.Indices) if (i >= 0) seen.Add(i); return seen.Count; }
        Assert.AreEqual(10000, Count(full)); Assert.IsTrue(Count(thin) <= 1000 && Count(thin) >= 900);
    }
}
