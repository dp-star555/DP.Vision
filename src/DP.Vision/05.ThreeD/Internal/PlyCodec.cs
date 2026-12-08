using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace DP.Vision;

/// <summary>PLY 读写。只取 vertex 元素，其他元素（面、边）读取时跳过。</summary>
internal static class PlyCodec
{
    private sealed class Property
    {
        public string Name = ""; public EScalarType Type; public bool IsList; public EScalarType CountType;
    }

    private sealed class Element
    {
        public string Name = ""; public long Count; public readonly List<Property> Properties = new List<Property>();
    }

    public static VisionPointCloud Read(Stream stream, string unit)
    {
        if (HeaderReader.ReadLine(stream)?.Trim() != "ply") throw new InvalidDataException("不是 PLY 文件。");
        string format = ""; var elements = new List<Element>();
        while (true)
        {
            var line = HeaderReader.ReadLine(stream) ?? throw new InvalidDataException("PLY 头部没有 end_header。");
            var t = HeaderReader.Split(line);
            if (t.Length == 0 || t[0] == "comment" || t[0] == "obj_info") continue;
            if (t[0] == "end_header") break;
            if (t[0] == "format" && t.Length >= 2) format = t[1];
            else if (t[0] == "element" && t.Length >= 3) elements.Add(new Element { Name = t[1], Count = long.Parse(t[2], CultureInfo.InvariantCulture) });
            else if (t[0] == "property" && elements.Count > 0)
            {
                var e = elements[elements.Count - 1];
                if (t.Length >= 5 && t[1] == "list") e.Properties.Add(new Property { IsList = true, CountType = ScalarCodec.ParsePly(t[2]), Type = ScalarCodec.ParsePly(t[3]), Name = t[4] });
                else if (t.Length >= 3) e.Properties.Add(new Property { Type = ScalarCodec.ParsePly(t[1]), Name = t[2] });
                else throw new InvalidDataException("PLY 属性行无效：" + line);
            }
        }
        bool ascii = format == "ascii", big = format == "binary_big_endian";
        if (!ascii && !big && format != "binary_little_endian") throw new InvalidDataException("不支持的 PLY 格式：" + format);
        var reader = ascii ? new StreamReader(stream, Encoding.ASCII, false, 1 << 16) : null;
        foreach (var e in elements)
        {
            if (e.Name == "vertex") return ReadVertices(stream, reader, e, big, unit);
            Skip(stream, reader, e, big);
        }
        throw new InvalidDataException("PLY 文件没有 vertex 元素。");
    }

    private static int Find(Element e, params string[] names)
    {
        for (int i = 0; i < e.Properties.Count; i++)
            foreach (var n in names) if (!e.Properties[i].IsList && string.Equals(e.Properties[i].Name, n, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    private static VisionPointCloud ReadVertices(Stream stream, StreamReader? reader, Element e, bool big, string unit)
    {
        int ix = Find(e, "x"), iy = Find(e, "y"), iz = Find(e, "z");
        if (ix < 0 || iy < 0 || iz < 0) throw new InvalidDataException("PLY vertex 缺少 x/y/z。");
        int ii = Find(e, "intensity", "scalar_intensity", "scalar_Intensity", "i", "reflectance", "scalar");
        int inx = Find(e, "nx", "normal_x"), iny = Find(e, "ny", "normal_y"), inz = Find(e, "nz", "normal_z");
        int ir = Find(e, "red", "r", "diffuse_red"), ig = Find(e, "green", "g", "diffuse_green"), ib = Find(e, "blue", "b", "diffuse_blue");
        bool hasN = inx >= 0 && iny >= 0 && inz >= 0, hasC = ir >= 0 && ig >= 0 && ib >= 0;
        var values = new double[e.Properties.Count];
        bool fixedSize = !e.Properties.Exists(p => p.IsList);
        int recordSize = 0; foreach (var p in e.Properties) if (!p.IsList) recordSize += ScalarCodec.Size(p.Type);
        // 文本每个属性至少 "0 " 两个字节；二进制至少一条记录长。
        var buffer = new PointBuffer(e.Count, ii >= 0, hasN, hasC, HeaderReader.CapacityHint(stream, reader != null ? 2 * e.Properties.Count : Math.Max(1, recordSize)));
        var offsets = new int[e.Properties.Count];
        for (int i = 0, o = 0; i < offsets.Length; i++) { offsets[i] = o; if (!e.Properties[i].IsList) o += ScalarCodec.Size(e.Properties[i].Type); }
        const int Batch = 4096;
        var block = new byte[Math.Max(64, recordSize * Batch)];
        var one = new byte[8];
        var floats = new float[0];
        for (long k = 0; k < e.Count;)
        {
            if (reader != null)
            {
                var line = reader.ReadLine() ?? throw new InvalidDataException("PLY 顶点数据不完整。");
                var t = HeaderReader.Split(line);
                int pos = 0;
                for (int p = 0; p < e.Properties.Count; p++)
                {
                    if (e.Properties[p].IsList) { int n = (int)Num(t, pos++); pos += n; continue; }
                    values[p] = Num(t, pos++);
                }
                Add(buffer, values, ix, iy, iz, ii, inx, iny, inz, ir, ig, ib, e, hasC);
                k++;
            }
            else if (fixedSize && !big && BitConverter.IsLittleEndian && e.Properties.TrueForAll(p => p.Type == EScalarType.Float32))
            {
                int n = (int)Math.Min(Batch, e.Count - k);
                HeaderReader.ReadExactly(stream, block, n * recordSize);
                int fields = e.Properties.Count;
                if (floats.Length < n * fields) floats = new float[n * fields];
                Buffer.BlockCopy(block, 0, floats, 0, n * recordSize);
                for (int r = 0; r < n; r++)
                {
                    int b = r * fields;
                    for (int p = 0; p < fields; p++) values[p] = floats[b + p];
                    Add(buffer, values, ix, iy, iz, ii, inx, iny, inz, ir, ig, ib, e, hasC);
                }
                k += n;
            }
            else if (fixedSize)
            {
                int n = (int)Math.Min(Batch, e.Count - k);
                HeaderReader.ReadExactly(stream, block, n * recordSize);
                for (int r = 0; r < n; r++)
                {
                    int baseOffset = r * recordSize;
                    for (int p = 0; p < values.Length; p++) values[p] = ScalarCodec.Decode(block, baseOffset + offsets[p], e.Properties[p].Type, big);
                    Add(buffer, values, ix, iy, iz, ii, inx, iny, inz, ir, ig, ib, e, hasC);
                }
                k += n;
            }
            else
            {
                for (int p = 0; p < e.Properties.Count; p++)
                {
                    var prop = e.Properties[p];
                    if (prop.IsList)
                    {
                        HeaderReader.ReadExactly(stream, one, ScalarCodec.Size(prop.CountType));
                        long n = (long)ScalarCodec.Decode(one, 0, prop.CountType, big);
                        SkipBytes(stream, n * ScalarCodec.Size(prop.Type));
                        continue;
                    }
                    HeaderReader.ReadExactly(stream, one, ScalarCodec.Size(prop.Type));
                    values[p] = ScalarCodec.Decode(one, 0, prop.Type, big);
                }
                Add(buffer, values, ix, iy, iz, ii, inx, iny, inz, ir, ig, ib, e, hasC);
                k++;
            }
        }
        return buffer.Build(0, 0, unit);
    }

    private static void Add(PointBuffer buffer, double[] v, int ix, int iy, int iz, int ii, int inx, int iny, int inz, int ir, int ig, int ib, Element e, bool hasC)
    {
        byte r = 0, g = 0, b = 0;
        if (hasC) { r = Color(v[ir], e.Properties[ir].Type); g = Color(v[ig], e.Properties[ig].Type); b = Color(v[ib], e.Properties[ib].Type); }
        buffer.Add((float)v[ix], (float)v[iy], (float)v[iz], ii >= 0 ? (float)v[ii] : 0,
            inx >= 0 ? (float)v[inx] : 0, iny >= 0 ? (float)v[iny] : 0, inz >= 0 ? (float)v[inz] : 0, r, g, b);
    }

    /// <summary>浮点颜色按 0..1 解释，整型颜色按 0..255。</summary>
    private static byte Color(double v, EScalarType t)
    {
        if (t == EScalarType.Float32 || t == EScalarType.Float64) v *= 255;
        return (byte)Math.Max(0, Math.Min(255, Math.Round(v)));
    }

    private static double Num(string[] t, int i)
    {
        if (i >= t.Length) throw new InvalidDataException("PLY 文本行字段不足。");
        return TextNumber.Parse(t[i]);
    }

    private static void Skip(Stream stream, StreamReader? reader, Element e, bool big)
    {
        var one = new byte[8];
        for (long k = 0; k < e.Count; k++)
        {
            if (reader != null) { if (reader.ReadLine() == null) throw new InvalidDataException("PLY 数据不完整。"); continue; }
            foreach (var p in e.Properties)
            {
                if (p.IsList)
                {
                    HeaderReader.ReadExactly(stream, one, ScalarCodec.Size(p.CountType));
                    long n = (long)ScalarCodec.Decode(one, 0, p.CountType, big);
                    SkipBytes(stream, n * ScalarCodec.Size(p.Type));
                }
                else SkipBytes(stream, ScalarCodec.Size(p.Type));
            }
        }
    }

    private static void SkipBytes(Stream stream, long count)
    {
        if (count < 0) throw new InvalidDataException("PLY 列表长度无效。");
        var tmp = new byte[(int)Math.Min(count, 1 << 16)];
        while (count > 0) { int n = (int)Math.Min(count, tmp.Length); HeaderReader.ReadExactly(stream, tmp, n); count -= n; }
    }

    public static void Write(Stream stream, VisionPointCloud cloud, bool binary)
    {
        var header = new StringBuilder();
        header.Append("ply\n").Append(binary ? "format binary_little_endian 1.0\n" : "format ascii 1.0\n");
        header.Append("comment generated by DP.Vision; unit ").Append(cloud.Unit).Append('\n');
        if (cloud.IsOrganized) header.Append("obj_info organized ").Append(cloud.Width.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(cloud.Height.ToString(CultureInfo.InvariantCulture)).Append('\n');
        header.Append("element vertex ").Append(cloud.Count.ToString(CultureInfo.InvariantCulture)).Append('\n');
        header.Append("property float x\nproperty float y\nproperty float z\n");
        if (cloud.HasIntensities) header.Append("property float intensity\n");
        if (cloud.HasNormals) header.Append("property float nx\nproperty float ny\nproperty float nz\n");
        if (cloud.HasColors) header.Append("property uchar red\nproperty uchar green\nproperty uchar blue\n");
        header.Append("end_header\n");
        var bytes = Encoding.ASCII.GetBytes(header.ToString());
        stream.Write(bytes, 0, bytes.Length);
        var xyz = cloud.RawPositions; var it = cloud.RawIntensities; var nm = cloud.RawNormals; var rgb = cloud.RawColors;
        if (!binary)
        {
            var writer = new StreamWriter(stream, new UTF8Encoding(false), 1 << 16) { NewLine = "\n" };
            var sb = new StringBuilder();
            for (int i = 0; i < cloud.Count; i++)
            {
                sb.Clear();
                sb.Append(F(xyz[i * 3])).Append(' ').Append(F(xyz[i * 3 + 1])).Append(' ').Append(F(xyz[i * 3 + 2]));
                if (it != null) sb.Append(' ').Append(F(it[i]));
                if (nm != null) sb.Append(' ').Append(F(nm[i * 3])).Append(' ').Append(F(nm[i * 3 + 1])).Append(' ').Append(F(nm[i * 3 + 2]));
                if (rgb != null) sb.Append(' ').Append(rgb[i * 3]).Append(' ').Append(rgb[i * 3 + 1]).Append(' ').Append(rgb[i * 3 + 2]);
                writer.WriteLine(sb.ToString());
            }
            writer.Flush();
            return;
        }
        if (rgb == null)
        {
            // 没有颜色时每条记录都是 float：整块复制，避免逐值分配。
            int fields = 3 + (it != null ? 1 : 0) + (nm != null ? 3 : 0);
            const int FloatBatch = 8192;
            var floats = new float[fields * FloatBatch]; var bytesOut = new byte[floats.Length * 4];
            for (int start = 0; start < cloud.Count; start += FloatBatch)
            {
                int n = Math.Min(FloatBatch, cloud.Count - start), o = 0;
                for (int i = start; i < start + n; i++)
                {
                    floats[o++] = xyz[i * 3]; floats[o++] = xyz[i * 3 + 1]; floats[o++] = xyz[i * 3 + 2];
                    if (it != null) floats[o++] = it[i];
                    if (nm != null) { floats[o++] = nm[i * 3]; floats[o++] = nm[i * 3 + 1]; floats[o++] = nm[i * 3 + 2]; }
                }
                Buffer.BlockCopy(floats, 0, bytesOut, 0, o * 4);
                if (!BitConverter.IsLittleEndian) for (int b = 0; b < o * 4; b += 4) Array.Reverse(bytesOut, b, 4);
                stream.Write(bytesOut, 0, o * 4);
            }
            return;
        }
        int record = 12 + (it != null ? 4 : 0) + (nm != null ? 12 : 0) + 3;
        const int Batch = 4096;
        var block = new byte[record * Batch];
        for (int start = 0; start < cloud.Count; start += Batch)
        {
            int n = Math.Min(Batch, cloud.Count - start), o = 0;
            for (int i = start; i < start + n; i++)
            {
                Put(block, ref o, xyz[i * 3]); Put(block, ref o, xyz[i * 3 + 1]); Put(block, ref o, xyz[i * 3 + 2]);
                if (it != null) Put(block, ref o, it[i]);
                if (nm != null) { Put(block, ref o, nm[i * 3]); Put(block, ref o, nm[i * 3 + 1]); Put(block, ref o, nm[i * 3 + 2]); }
                if (rgb != null) { block[o++] = rgb[i * 3]; block[o++] = rgb[i * 3 + 1]; block[o++] = rgb[i * 3 + 2]; }
            }
            stream.Write(block, 0, o);
        }
    }

    internal static string F(float v) => float.IsNaN(v) ? "nan" : v.ToString("R", CultureInfo.InvariantCulture);

    internal static void Put(byte[] block, ref int o, float v)
    {
        var b = BitConverter.GetBytes(v);
        if (!BitConverter.IsLittleEndian) Array.Reverse(b);
        block[o++] = b[0]; block[o++] = b[1]; block[o++] = b[2]; block[o++] = b[3];
    }
}
