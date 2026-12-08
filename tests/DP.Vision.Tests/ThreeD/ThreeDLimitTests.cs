using System;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Tests;

/// <summary>三维数据核心在异常与极限输入下：报错清楚、不按损坏的文件头分配巨量内存、显示不因 NaN/极大坐标出错。</summary>
[TestClass]
public sealed class ThreeDLimitTests
{
    private static Stream Text(string text) => new MemoryStream(Encoding.ASCII.GetBytes(text));

    /// <summary>文件头声明 1.99 亿点而数据只有几十字节：立即报“不完整”，不先申请数 GB 内存。</summary>
    [TestMethod]
    public void HugeDeclaredCounts_FailFastWithoutAllocating()
    {
        const string Ply = "ply\nformat binary_little_endian 1.0\nelement vertex 199000000\nproperty float x\nproperty float y\nproperty float z\nproperty float nx\nproperty float ny\nproperty float nz\nproperty uchar red\nproperty uchar green\nproperty uchar blue\nend_header\n";
        const string Pcd = "VERSION 0.7\nFIELDS x y z\nSIZE 4 4 4\nTYPE F F F\nCOUNT 1 1 1\nWIDTH 199000000\nHEIGHT 1\nPOINTS 199000000\nDATA binary\n";
        const string PcdAscii = "VERSION 0.7\nFIELDS x y z\nSIZE 4 4 4\nTYPE F F F\nCOUNT 1 1 1\nWIDTH 199000000\nHEIGHT 1\nPOINTS 199000000\nDATA ascii\n1 2 3\n";
#if NETCOREAPP
        long before = GC.GetAllocatedBytesForCurrentThread();
#endif
        Assert.ThrowsExactly<InvalidDataException>(() => PointCloudFile.Read(Text(Ply), EPointCloudFileFormat.Ply));
        Assert.ThrowsExactly<InvalidDataException>(() => PointCloudFile.Read(Text(Pcd), EPointCloudFileFormat.Pcd));
        Assert.ThrowsExactly<InvalidDataException>(() => PointCloudFile.Read(Text(PcdAscii), EPointCloudFileFormat.Pcd));
#if NETCOREAPP
        Assert.IsTrue(GC.GetAllocatedBytesForCurrentThread() - before < 64 << 20, "不应按声明的点数预分配");
#endif
    }

    /// <summary>LZF 解压长度与压缩长度不成比例（解压比远超 LZF 上限）时判为损坏，不按它分配。</summary>
    [TestMethod]
    public void Pcd_ImplausibleCompressionRatio_Rejected()
    {
        var header = Encoding.ASCII.GetBytes("VERSION 0.7\nFIELDS x y z\nSIZE 4 4 4\nTYPE F F F\nCOUNT 1 1 1\nWIDTH 10000000\nHEIGHT 1\nPOINTS 10000000\nDATA binary_compressed\n");
        var sizes = BitConverter.GetBytes(4).Concat(BitConverter.GetBytes(120_000_000)).Concat(new byte[] { 1, 2, 3, 4 }).ToArray();
        Assert.ThrowsExactly<InvalidDataException>(() => PointCloudFile.Read(new MemoryStream(header.Concat(sizes).ToArray()), EPointCloudFileFormat.Pcd));
    }

    /// <summary>有内容但一行都不是数字行的文本：报错，而不是静默返回空点云。</summary>
    [TestMethod]
    public void Xyz_NoParsableLines_Throws()
    {
        Assert.ThrowsExactly<InvalidDataException>(() => PointCloudFile.Read(Text("hello world\nfoo bar baz\n"), EPointCloudFileFormat.Xyz));
        Assert.AreEqual(0, PointCloudFile.Read(Text("# only comments\n\n"), EPointCloudFileFormat.Xyz).Count);
    }

    /// <summary>点云转高度图：跨度/间距超出范围时报清楚的参数错误（以前转换溢出，可能得到 1×1 的错误结果）。</summary>
    [TestMethod]
    public void FromPointCloud_HugeSpan_ThrowsInsteadOfOverflow()
    {
        var cloud = VisionPointCloud.FromPoints(new[] { new Point3D(0, 0, 0), new Point3D(1e30, 1e30, 1) });
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => VisionHeightMap.FromPointCloud(cloud, 1));
        var wide = VisionPointCloud.FromPoints(new[] { new Point3D(-3e38, 0, 0), new Point3D(3e38, 0, 1) });
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => VisionHeightMap.FromPointCloud(wide, 1));
    }

    /// <summary>色阶：伪彩图拒绝 NaN 上下限；点云渲染把 NaN 手动色阶当自动；上下限相差极小也不会越界。</summary>
    [TestMethod]
    public void ColorRange_NaNAndDegenerate_DoNotCrash()
    {
        var map = VisionHeightMap.FromHeights(4, 1, new[] { 0f, 1f, 2f, 3f });
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => HeightMapRendering.ToColorImage(map, EHeightPalette.Jet, double.NaN, 1));
        using (HeightMapRendering.ToColorImage(map, EHeightPalette.Jet, 0, 1e-310)) { }
        var renderer = new PointCloudRenderer(map.ToPointCloud());
        var view = new PointCloudView { FieldOfView = 0 }; view.Fit(renderer.Bounds!.Value);
        var frame = renderer.Render(view, 40, 40, new PointCloudRenderOptions { Low = double.NaN, High = double.PositiveInfinity });
        Assert.AreEqual(4, frame.Indices.Where(i => i >= 0).Distinct().Count());
    }

    /// <summary>坐标达到 1e38 量级：深度按相机距离归一，Z 缓冲仍然有效，点能画出来。</summary>
    [TestMethod]
    public void Render_ExtremeCoordinates_StillDraws()
    {
        var cloud = VisionPointCloud.FromPoints(new[] { new Point3D(-3e38, 0, 0), new Point3D(3e38, 0, 0), new Point3D(0, 3e38, 1e38) });
        var renderer = new PointCloudRenderer(cloud);
        var view = new PointCloudView(); view.Fit(renderer.Bounds!.Value);
        var frame = renderer.Render(view, 100, 100);
        Assert.IsTrue(frame.Indices.Any(i => i >= 0));
    }

    /// <summary>并行化后的统计与串行定义一致：含 NaN/无穷的点云计数、包围盒、高度范围、按序去无效点。</summary>
    [TestMethod]
    public void ParallelStatistics_MatchSerialDefinition()
    {
        var random = new Random(8); int n = 300_000;
        var xyz = new float[n * 3];
        for (int i = 0; i < xyz.Length; i++) xyz[i] = (float)(random.NextDouble() * 200 - 100);
        for (int i = 0; i < n; i += 7) xyz[i * 3 + i % 3] = i % 2 == 0 ? float.NaN : float.PositiveInfinity;
        var cloud = VisionPointCloud.Adopt(xyz, 600, 500);
        var valid = Enumerable.Range(0, n).Where(i => cloud[i].IsValid).ToArray();
        Assert.AreEqual(valid.Length, cloud.CountValid());
        var bounds = cloud.GetBounds()!.Value;
        Assert.AreEqual(valid.Min(i => cloud[i].X), bounds.Min.X); Assert.AreEqual(valid.Max(i => cloud[i].Z), bounds.Max.Z);
        var cleaned = cloud.RemoveInvalid();
        Assert.AreEqual(valid.Length, cleaned.Count);
        Assert.AreEqual(cloud[valid[valid.Length - 1]].Y, cleaned[cleaned.Count - 1].Y);
        var heights = Enumerable.Range(0, n).Select(i => xyz[i * 3 + 2]).ToArray();
        var map = VisionHeightMap.FromHeights(600, 500, heights);
        var finite = heights.Where(z => !float.IsNaN(z) && !float.IsInfinity(z)).ToArray();
        Assert.AreEqual(finite.Length, map.CountValid());
        Assert.AreEqual((finite.Min(), finite.Max()), ((float)map.GetHeightRange()!.Value.Min, (float)map.GetHeightRange()!.Value.Max));
    }
}
