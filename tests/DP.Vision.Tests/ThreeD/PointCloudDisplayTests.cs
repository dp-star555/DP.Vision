using System;
using System.Linq;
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

    /// <summary>Project 与渲染同一投影：透视和正交下点都落在渲染出的方块内；相机后方返回 null。</summary>
    [TestMethod]
    public void Project_MatchesRenderedPixel()
    {
        var cloud = VisionPointCloud.FromPoints(new[] { new Point3D(0, 0, 0), new Point3D(7, 3, 2), new Point3D(-4, 6, 5) });
        var renderer = new PointCloudRenderer(cloud);
        foreach (double fov in new[] { 0.0, 30.0 })
        {
            var view = new PointCloudView { FieldOfView = fov, Yaw = .4, Pitch = .7 }; view.Fit(renderer.Bounds!.Value);
            var frame = renderer.Render(view, 300, 200, new PointCloudRenderOptions { PointSize = 1 });
            for (int index = 0; index < cloud.Count; index++)
            {
                var p = view.Project(cloud[index], 300, 200)!.Value;
                Assert.AreEqual(index, frame.Indices[(int)Math.Floor(p.Y) * 300 + (int)Math.Floor(p.X)], $"fov {fov} 点 {index}");
            }
            var behind = view.Eye; var f = view.Basis().Forward;
            Assert.IsNull(view.Project(new Point3D(behind.X - f.X, behind.Y - f.Y, behind.Z - f.Z), 300, 200));
        }
        Assert.IsNull(new PointCloudView().Project(new Point3D(0, 0, -1), 0, 100));
    }

    /// <summary>关注区域：区域内保持原色，区域外按系数变暗；无序点云忽略关注区域。</summary>
    [TestMethod]
    public void Focus_DimsPointsOutsideRegion()
    {
        var map = VisionHeightMap.FromHeights(2, 1, new[] { 1f, 1f });
        var renderer = new PointCloudRenderer(map.ToPointCloud());
        var view = new PointCloudView { FieldOfView = 0 }; view.Fit(new Box3D(new Point3D(0, -1, 0), new Point3D(1, 1, 2)));
        var options = new PointCloudRenderOptions { Coloring = EPointCloudColoring.Solid, SolidColor = 0xC8C8C8, PointSize = 1, FocusDim = .5,
            Focus = new RegionGeometry(new[] { new RegionRun(0, 0, 1) }) };
        var frame = renderer.Render(view, 100, 100, options);
        byte Blue(int index) { for (int i = 0; i < frame.Indices.Length; i++) if (frame.Indices[i] == index) return frame.Pixels[i * 4]; throw new AssertFailedException("点不可见"); }
        Assert.AreEqual(200, Blue(0));
        Assert.AreEqual(100, Blue(1));
        var loose = new PointCloudRenderer(VisionPointCloud.FromPoints(new[] { new Point3D(0, 0, 1), new Point3D(1, 0, 1) }));
        frame = loose.Render(view, 100, 100, options);
        Assert.AreEqual(200, Blue(1));
    }

    /// <summary>叠加：盒子 12 条棱、NaN 断开折线、竖直平面无网格、顶点数有上限。</summary>
    [TestMethod]
    public void Overlay_BuildsAndValidates()
    {
        var box = PointCloudOverlay.Box(new Box3D(new Point3D(0, 0, 0), new Point3D(1, 2, 3)), 0xFF0000);
        Assert.AreEqual(6, box.Polylines.Count);
        Assert.AreEqual(5 + 5 + 4 * 2, box.Polylines.Sum(l => l.Count));
        var broken = PointCloudOverlay.Polyline(new[] { new Point3D(0, 0, 0), new Point3D(1, 0, 0), new Point3D(double.NaN, 0, 0), new Point3D(2, 0, 0), new Point3D(3, 0, 0), new Point3D(double.NaN, 0, 0), new Point3D(4, 0, 0) }, 1);
        Assert.AreEqual(2, broken.Polylines.Count);
        var grid = PointCloudOverlay.PlaneGrid(new VisionPlane(0, .1, 1, 2), 0, 0, 10, 10, 0x00FF00, 4);
        Assert.AreEqual(10, grid.Polylines.Count);
        Assert.AreEqual(new VisionPlane(0, .1, 1, 2).ZAt(10, 10), grid.Polylines[8][1].Z, 1e-9);
        Assert.AreEqual(0, PointCloudOverlay.PlaneGrid(new VisionPlane(1, 0, 0, 0), 0, 0, 1, 1, 0).Polylines.Count);
        Assert.ThrowsExactly<ArgumentException>(() => PointCloudOverlay.Polyline(new Point3D[PointCloudOverlay.MaxVertices + 1], 0));
    }

    /// <summary>位姿相关叠加：坐标轴端点、有向盒角点、球与圆柱线框都落在几何上。</summary>
    [TestMethod]
    public void Overlay_PoseShapes()
    {
        var pose = Pose3D.FromEuler(10, 20, 30, 0, 0, 90);
        var axes = PointCloudOverlay.PoseAxes(pose, 5, "工件");
        Assert.AreEqual(3, axes.Count); Assert.AreEqual("工件X", axes[0].Name);
        var xEnd = axes[0].Polylines[0][1];
        Assert.AreEqual(10, xEnd.X, 1e-9); Assert.AreEqual(25, xEnd.Y, 1e-9); Assert.AreEqual(30, xEnd.Z, 1e-9);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => PointCloudOverlay.PoseAxes(pose, 0));

        var box = PointCloudOverlay.OrientedBox(pose, 4, 2, 6, 1);
        Assert.AreEqual(6, box.Polylines.Count);
        foreach (var p in box.Polylines.SelectMany(l => l))
        {
            var local = pose.Inverse().Apply(p);
            Assert.AreEqual(2, Math.Abs(local.X), 1e-9); Assert.AreEqual(1, Math.Abs(local.Y), 1e-9); Assert.AreEqual(3, Math.Abs(local.Z), 1e-9);
        }
        var sphere = PointCloudOverlay.Sphere(new Point3D(1, 2, 3), 4, 1);
        Assert.AreEqual(3, sphere.Polylines.Count);
        Assert.IsTrue(sphere.Polylines.SelectMany(l => l).All(p => Math.Abs(p.DistanceTo(new Point3D(1, 2, 3)) - 4) < 1e-9));
        var cylinder = PointCloudOverlay.Cylinder(pose, 3, 10, 1);
        Assert.AreEqual(6, cylinder.Polylines.Count);
        foreach (var p in cylinder.Polylines.SelectMany(l => l))
        {
            var local = pose.Inverse().Apply(p);
            Assert.AreEqual(3, Math.Sqrt(local.X * local.X + local.Y * local.Y), 1e-9); Assert.IsTrue(Math.Abs(local.Z) <= 5 + 1e-9);
        }
    }
}
