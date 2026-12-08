using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Tests;

/// <summary>点云文件读写：PLY/PCD/XYZ 各编码往返、属性保留、有序结构、外部工具常见写法。</summary>
[TestClass]
public sealed class PointCloudFileTests
{
    private static VisionPointCloud Sample(bool organized, bool attributes)
    {
        int w = 7, h = 5, n = w * h;
        var xyz = new float[n * 3]; var it = new float[n]; var nm = new float[n * 3]; var rgb = new byte[n * 3];
        for (int i = 0; i < n; i++)
        {
            xyz[i * 3] = i % w * .5f - 1.25f; xyz[i * 3 + 1] = i / w * .75f + 100.125f; xyz[i * 3 + 2] = (float)Math.Sin(i) * 3.5f;
            it[i] = i * 3.25f; nm[i * 3 + 2] = 1; rgb[i * 3] = (byte)i; rgb[i * 3 + 1] = (byte)(255 - i); rgb[i * 3 + 2] = (byte)(i * 7);
        }
        xyz[3 * 3] = float.NaN; xyz[3 * 3 + 1] = float.NaN; xyz[3 * 3 + 2] = float.NaN;
        return attributes ? VisionPointCloud.Adopt(xyz, organized ? w : 0, organized ? h : 0, it, nm, rgb) : VisionPointCloud.Adopt(xyz, organized ? w : 0, organized ? h : 0);
    }

    private static void AssertSame(VisionPointCloud expected, VisionPointCloud actual, bool attributes, bool keepsOrganization)
    {
        Assert.AreEqual(expected.Count, actual.Count);
        if (keepsOrganization) { Assert.AreEqual(expected.Width, actual.Width); Assert.AreEqual(expected.Height, actual.Height); }
        var a = expected.ToPositionArray(); var b = actual.ToPositionArray();
        for (int i = 0; i < a.Length; i++) { if (float.IsNaN(a[i])) Assert.IsTrue(float.IsNaN(b[i])); else Assert.AreEqual(a[i], b[i], 0f, $"坐标 {i}"); }
        Assert.AreEqual(attributes, actual.HasIntensities);
        if (!attributes) return;
        CollectionAssert.AreEqual(expected.ToIntensityArray(), actual.ToIntensityArray());
        if (actual.HasNormals) CollectionAssert.AreEqual(expected.ToNormalArray(), actual.ToNormalArray());
        if (actual.HasColors) CollectionAssert.AreEqual(expected.ToColorArray(), actual.ToColorArray());
    }

    /// <summary>PLY ascii/二进制、PCD ascii/binary 往返后坐标逐位相同，强度/法向/颜色保留；PCD 保留有序结构。</summary>
    [TestMethod]
    public void RoundTrip_PlyAndPcd_AllEncodings()
    {
        foreach (var attributes in new[] { false, true })
            foreach (var (format, binary) in new[] { (EPointCloudFileFormat.Ply, true), (EPointCloudFileFormat.Ply, false), (EPointCloudFileFormat.Pcd, true), (EPointCloudFileFormat.Pcd, false) })
            {
                var cloud = Sample(true, attributes);
                using var stream = new MemoryStream();
                PointCloudFile.Write(stream, cloud, format, binary);
                stream.Position = 0;
                var back = PointCloudFile.Read(stream, format);
                AssertSame(cloud, back, attributes, format == EPointCloudFileFormat.Pcd);
                Assert.AreEqual(format == EPointCloudFileFormat.Pcd, back.IsOrganized, $"{format} {binary}");
            }
    }

    /// <summary>XYZ 文本往返坐标与强度；按扩展名自动识别格式，支持中文路径。</summary>
    [TestMethod]
    public void RoundTrip_XyzFile_ByExtension()
    {
        var dir = Path.Combine(Path.GetTempPath(), "点云测试" + Guid.NewGuid().ToString("N"));
        try
        {
            var cloud = Sample(false, false);
            var path = Path.Combine(dir, "样本.xyz");
            PointCloudFile.Write(path, cloud);
            var back = PointCloudFile.Read(path);
            AssertSame(cloud, back, false, false);
            foreach (var ext in new[] { ".ply", ".pcd" })
            {
                var other = Path.Combine(dir, "样本" + ext);
                PointCloudFile.Write(other, Sample(true, true));
                AssertSame(Sample(true, true), PointCloudFile.Read(other), true, ext == ".pcd");
            }
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    /// <summary>大端二进制 PLY（含 double 坐标、uchar 颜色、面元素与列表属性）正确解析，面元素跳过。</summary>
    [TestMethod]
    public void Ply_BigEndianWithFacesAndDoubles()
    {
        var header = "ply\nformat binary_big_endian 1.0\ncomment test\nelement vertex 3\nproperty double x\nproperty double y\nproperty double z\nproperty uchar red\nproperty uchar green\nproperty uchar blue\nproperty float scalar_intensity\nelement face 1\nproperty list uchar int vertex_indices\nend_header\n";
        var data = new List<byte>(Encoding.ASCII.GetBytes(header));
        void D(double v) { var b = BitConverter.GetBytes(v); Array.Reverse(b); data.AddRange(b); }
        void F(float v) { var b = BitConverter.GetBytes(v); Array.Reverse(b); data.AddRange(b); }
        for (int i = 0; i < 3; i++) { D(i + .5); D(-i); D(i * 1e3); data.Add((byte)(10 * i)); data.Add(20); data.Add(30); F(i * 2.5f); }
        data.Add(3); foreach (var v in new[] { 0, 1, 2 }) { var b = BitConverter.GetBytes(v); Array.Reverse(b); data.AddRange(b); }
        var cloud = PointCloudFile.Read(new MemoryStream(data.ToArray()), EPointCloudFileFormat.Ply);
        Assert.AreEqual(3, cloud.Count);
        Assert.AreEqual(new Point3D(2.5, -2, 2000), cloud[2]);
        Assert.AreEqual(((byte)20, (byte)20, (byte)30), cloud.GetColor(2));
        Assert.AreEqual(5f, cloud.GetIntensity(2));
    }

    /// <summary>ASCII PLY 中 nan 坐标、浮点颜色（0..1）、法向别名都能读。</summary>
    [TestMethod]
    public void Ply_AsciiFloatColorsAndNan()
    {
        var text = "ply\r\nformat ascii 1.0\r\nelement vertex 2\r\nproperty float x\r\nproperty float y\r\nproperty float z\r\nproperty float nx\r\nproperty float ny\r\nproperty float nz\r\nproperty float red\r\nproperty float green\r\nproperty float blue\r\nend_header\r\n1 2 3 0 0 1 1 0.5 0\r\nnan nan nan 0 1 0 0 0 0\r\n";
        var cloud = PointCloudFile.Read(new MemoryStream(Encoding.ASCII.GetBytes(text)), EPointCloudFileFormat.Ply);
        Assert.AreEqual(2, cloud.Count); Assert.AreEqual(1, cloud.CountValid());
        Assert.AreEqual(((byte)255, (byte)128, (byte)0), cloud.GetColor(0));
        Assert.AreEqual(new Point3D(0, 0, 1), cloud.GetNormal(0));
        Assert.IsFalse(cloud.IsValid(1));
    }

    /// <summary>PCD binary_compressed（LZF，按字段分列）解析为与原始数据相同的有序点云，rgb 打包位模式正确。</summary>
    [TestMethod]
    public void Pcd_BinaryCompressed()
    {
        int w = 4, h = 2, n = w * h;
        var columns = new List<byte>();
        for (int f = 0; f < 3; f++) for (int i = 0; i < n; i++) columns.AddRange(BitConverter.GetBytes(f == 2 ? 7f : i * (f + 1) * .5f));
        for (int i = 0; i < n; i++) columns.AddRange(BitConverter.GetBytes((uint)(0x102030 + i)));
        var raw = columns.ToArray();
        // LZF 字面量指令（每段至多 32 字节）；回溯指令由 Pcd_CompressedBackReference 覆盖。
        var packed = new List<byte>();
        int pos = 0;
        while (pos < raw.Length)
        {
            int len = Math.Min(32, raw.Length - pos);
            packed.Add((byte)(len - 1)); for (int k = 0; k < len; k++) packed.Add(raw[pos + k]);
            pos += len;
        }
        var header = $"# .PCD v0.7\nVERSION 0.7\nFIELDS x y z rgb\nSIZE 4 4 4 4\nTYPE F F F U\nCOUNT 1 1 1 1\nWIDTH {w}\nHEIGHT {h}\nVIEWPOINT 0 0 0 1 0 0 0\nPOINTS {n}\nDATA binary_compressed\n";
        var data = new List<byte>(Encoding.ASCII.GetBytes(header));
        data.AddRange(BitConverter.GetBytes(packed.Count)); data.AddRange(BitConverter.GetBytes(raw.Length)); data.AddRange(packed);
        var cloud = PointCloudFile.Read(new MemoryStream(data.ToArray()), EPointCloudFileFormat.Pcd);
        Assert.AreEqual(w, cloud.Width); Assert.AreEqual(h, cloud.Height);
        Assert.AreEqual(new Point3D(2.5, 5, 7), cloud.At(1, 1));
        Assert.AreEqual(((byte)0x10, (byte)0x20, (byte)0x35), cloud.GetColor(5));
    }

    /// <summary>LZF 回溯引用（含长引用）按规范展开。</summary>
    [TestMethod]
    public void Pcd_CompressedBackReference()
    {
        // 期望 12 字节 = 4 字节 "ABCD" 重复 3 次 → 字面量 4 + 回溯(偏移 4, 长度 8)。
        var expectedBytes = Encoding.ASCII.GetBytes("ABCDABCDABCD");
        var packed = new byte[] { 3, (byte)'A', (byte)'B', (byte)'C', (byte)'D', (byte)((8 - 2) << 5 | 0), 3 };
        var header = "VERSION 0.7\nFIELDS x y z\nSIZE 4 4 4\nTYPE U U U\nCOUNT 1 1 1\nWIDTH 1\nHEIGHT 1\nPOINTS 1\nDATA binary_compressed\n";
        // 1 点 × 3 字段 × 4 字节 = 12 字节，按列即 x 列、y 列、z 列各 4 字节。
        var data = new List<byte>(Encoding.ASCII.GetBytes(header));
        data.AddRange(BitConverter.GetBytes(packed.Length)); data.AddRange(BitConverter.GetBytes(12)); data.AddRange(packed);
        var cloud = PointCloudFile.Read(new MemoryStream(data.ToArray()), EPointCloudFileFormat.Pcd);
        uint v = BitConverter.ToUInt32(expectedBytes, 0);
        Assert.AreEqual(new Point3D((float)v, (float)v, (float)v), cloud[0]);
    }

    /// <summary>XYZ 文本：表头和注释跳过；逗号/分号分隔；6 列按 0..255 整数识别为颜色，否则为法向；7 列为强度+颜色。</summary>
    [TestMethod]
    public void Xyz_ColumnsInterpretation()
    {
        PointCloudFile.Read(new MemoryStream(Encoding.UTF8.GetBytes("x,y,z\n# c\n1,2,3\n4;5;6\n")), EPointCloudFileFormat.Xyz);
        var rgb = PointCloudFile.Read(new MemoryStream(Encoding.UTF8.GetBytes("1 2 3 255 0 7\n4 5 6 1 2 3\n")), EPointCloudFileFormat.Xyz);
        Assert.IsTrue(rgb.HasColors); Assert.IsFalse(rgb.HasNormals); Assert.AreEqual(((byte)255, (byte)0, (byte)7), rgb.GetColor(0));
        var normals = PointCloudFile.Read(new MemoryStream(Encoding.UTF8.GetBytes("1 2 3 0 0.6 0.8\n")), EPointCloudFileFormat.Xyz);
        Assert.IsTrue(normals.HasNormals); Assert.AreEqual(.8, normals.GetNormal(0).Z, 1e-6);
        var seven = PointCloudFile.Read(new MemoryStream(Encoding.UTF8.GetBytes("1\t2\t3\t9.5\t1\t2\t3\n")), EPointCloudFileFormat.Xyz);
        Assert.AreEqual(9.5f, seven.GetIntensity(0)); Assert.AreEqual(((byte)1, (byte)2, (byte)3), seven.GetColor(0));
        Assert.ThrowsExactly<InvalidDataException>(() => PointCloudFile.Read(new MemoryStream(Encoding.UTF8.GetBytes("1 2 3\n4 5\n")), EPointCloudFileFormat.Xyz));
    }

    /// <summary>未知扩展名、损坏头部明确报错。</summary>
    [TestMethod]
    public void Errors_AreExplicit()
    {
        Assert.ThrowsExactly<NotSupportedException>(() => PointCloudFile.Read("a.stl"));
        Assert.ThrowsExactly<InvalidDataException>(() => PointCloudFile.Read(new MemoryStream(Encoding.ASCII.GetBytes("plx\n")), EPointCloudFileFormat.Ply));
        Assert.ThrowsExactly<InvalidDataException>(() => PointCloudFile.Read(new MemoryStream(Encoding.ASCII.GetBytes("ply\nformat binary_little_endian 1.0\nelement vertex 2\nproperty float x\nproperty float y\nproperty float z\nend_header\n\0\0")), EPointCloudFileFormat.Ply));
    }
}
