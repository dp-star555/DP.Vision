using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Tests;

/// <summary>高度图：TIFF 各压缩/预测器读取、浮点往返与元数据恢复、Gray16 换算、与点云互转、去倾斜。</summary>
[TestClass]
public sealed class HeightMapTests
{
    private static string Asset(string name) => Path.Combine(AppContext.BaseDirectory, "Assets", "ThreeD", name);

    /// <summary>libtiff 写出的 16 位样本（未压缩/LZW/Deflate+预测器2/PackBits）逐像素等于生成公式，换算系数生效。</summary>
    [TestMethod]
    public void ReadsUInt16Tiffs_AllCompressions()
    {
        foreach (var name in new[] { "u16_raw", "u16_lzw", "u16_deflate_pred2", "u16_packbits" })
        {
            var map = HeightMapFile.Read(Asset($"depth_{name}.tif"), new HeightMapReadOptions { ZScale = .001, ZOffset = -5, ScaleX = .02, ScaleY = .05 });
            Assert.AreEqual(120, map.Width, name); Assert.AreEqual(90, map.Height, name);
            Assert.AreEqual(.02, map.ScaleX); Assert.AreEqual(.05, map.ScaleY);
            for (int y = 0; y < map.Height; y += 7)
                for (int x = 0; x < map.Width; x += 5)
                    Assert.AreEqual((float)((x * 7 + y * 13) % 65536 * .001 - 5), map[x, y], 1e-6f, $"{name} ({x},{y})");
        }
    }

    /// <summary>32 位浮点样本（未压缩/LZW/Deflate+浮点预测器3）逐像素相同，NaN 空洞保留；无效值设置把 0 原始值置为无效。</summary>
    [TestMethod]
    public void ReadsFloatTiffs_WithNanHoles()
    {
        foreach (var name in new[] { "f32_raw", "f32_lzw", "f32_deflate_pred3" })
        {
            var map = HeightMapFile.Read(Asset($"depth_{name}.tif"));
            for (int y = 0; y < map.Height; y++)
                for (int x = 0; x < map.Width; x++)
                {
                    if (y % 11 == 0 && x % 17 == 0) { Assert.IsTrue(float.IsNaN(map[x, y]), $"{name} ({x},{y})"); continue; }
                    Assert.AreEqual((float)(x * .25f - y * .125f + .5f), map[x, y], 0f, $"{name} ({x},{y})");
                }
        }
        var masked = HeightMapFile.Read(Asset("depth_u16_raw.tif"), new HeightMapReadOptions { InvalidValue = 0 });
        Assert.IsTrue(float.IsNaN(masked[0, 0]));
        Assert.AreEqual(120 * 90 - 1, masked.CountValid());
    }

    /// <summary>写出的浮点 TIFF（多条带）读回逐位相同，横向分辨率/偏移/单位从描述恢复。</summary>
    [TestMethod]
    public void WriteRead_RoundTripsMetadata()
    {
        int w = 33, h = 150; var z = new float[w * h];
        for (int i = 0; i < z.Length; i++) z[i] = i % 9 == 0 ? float.NaN : (float)Math.Cos(i * .01) * 12.5f;
        var map = VisionHeightMap.FromHeights(w, h, z, .0125, .3, -4.5, 17.25, "um");
        using var stream = new MemoryStream();
        HeightMapFile.Write(stream, map);
        var back = HeightMapFile.Read(stream.ToArray(), new HeightMapReadOptions { ScaleX = 9, ScaleY = 9, Unit = "mm" });
        Assert.AreEqual(.0125, back.ScaleX); Assert.AreEqual(.3, back.ScaleY); Assert.AreEqual(-4.5, back.OffsetX); Assert.AreEqual(17.25, back.OffsetY); Assert.AreEqual("um", back.Unit);
        var a = map.ToHeightArray(); var b = back.ToHeightArray();
        for (int i = 0; i < a.Length; i++) { if (float.IsNaN(a[i])) Assert.IsTrue(float.IsNaN(b[i])); else Assert.AreEqual(a[i], b[i], 0f); }
    }

    /// <summary>Gray16 深度图按 原始×系数+偏移 换算，invalidValue 置 NaN。</summary>
    [TestMethod]
    public void FromGray16Image()
    {
        var bytes = new byte[3 * 2 * 2];
        ushort[] raw = { 0, 1000, 2000, 65535, 7, 0 };
        for (int i = 0; i < raw.Length; i++) { bytes[i * 2] = (byte)raw[i]; bytes[i * 2 + 1] = (byte)(raw[i] >> 8); }
        using var image = VisionImage.CopyFrom(new ImageInfo(3, 2, EPixelLayout.Gray16), bytes);
        var map = VisionHeightMap.FromImage(image, .01, 1, 0, .5, .5);
        Assert.IsTrue(float.IsNaN(map[0, 0])); Assert.AreEqual(11f, map[1, 0], 1e-5f); Assert.AreEqual(656.35f, map[0, 1], 1e-3f); Assert.IsTrue(float.IsNaN(map[2, 1]));
        Assert.AreEqual(4, map.CountValid());
    }

    /// <summary>高度图 → 有序点云（世界坐标、保留空洞）→ 按同样间距重采样回高度图，数值一致。</summary>
    [TestMethod]
    public void HeightMapPointCloudRoundTrip()
    {
        int w = 20, h = 12; var z = new float[w * h];
        for (int i = 0; i < z.Length; i++) z[i] = i == 5 ? float.NaN : i * .1f;
        var map = VisionHeightMap.FromHeights(w, h, z, .25, .5, 10, -3);
        var cloud = map.ToPointCloud();
        Assert.IsTrue(cloud.IsOrganized); Assert.AreEqual(w, cloud.Width); Assert.AreEqual(w * h - 1, cloud.CountValid());
        Assert.AreEqual(new Point3D(10 + 3 * .25, -3 + 2 * .5, (2 * w + 3) * .1f), cloud.At(3, 2));
        var back = VisionHeightMap.FromPointCloud(cloud, .25, .5);
        Assert.AreEqual(w, back.Width); Assert.AreEqual(h, back.Height); Assert.AreEqual(10, back.OffsetX, 1e-9);
        Assert.AreEqual(map[7, 9], back[7, 9]); Assert.IsTrue(float.IsNaN(back[5, 0]));
    }

    /// <summary>去倾斜：倾斜平面上的点相对该平面高度为 0；平面法向规范化为朝上。</summary>
    [TestMethod]
    public void RelativeToPlane_RemovesTilt()
    {
        var plane = new VisionPlane(.1, -.05, -1, -2); // 法向朝下传入，构造后翻转为朝上
        Assert.IsTrue(plane.NormalZ > 0);
        int w = 10, h = 8; var z = new float[w * h];
        for (int r = 0; r < h; r++) for (int c = 0; c < w; c++) z[r * w + c] = (float)plane.ZAt(c, r) + (r == 3 && c == 4 ? 1f : 0f);
        var relative = VisionHeightMap.FromHeights(w, h, z).RelativeTo(plane);
        Assert.AreEqual(0f, relative[0, 0], 1e-5f); Assert.AreEqual(1f, relative[4, 3], 1e-5f);
    }
}
