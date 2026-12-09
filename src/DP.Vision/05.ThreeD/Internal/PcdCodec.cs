using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace DP.Vision;

/// <summary>PCD 读写（v0.7 头部）。保留 WIDTH×HEIGHT 有序结构；rgb/rgba 按 PCL 约定的打包位模式解析。</summary>
internal static class PcdCodec
{
    private sealed class Field
    {
        public string Name = ""; public int Size; public EScalarType Type; public int Count = 1; public int Offset;
    }

    public static VisionPointCloud Read(Stream stream, string unit)
    {
        var fields = new List<Field>(); int width = 0, height = 1; long points = -1; string data = "";
        string[]? sizes = null, types = null, counts = null;
        while (true)
        {
            var line = HeaderReader.ReadLine(stream) ?? throw new InvalidDataException("PCD 头部没有 DATA 行。");
            var t = HeaderReader.Split(line);
            if (t.Length == 0 || t[0].StartsWith("#", StringComparison.Ordinal)) continue;
            switch (t[0].ToUpperInvariant())
            {
                case "FIELDS": for (int i = 1; i < t.Length; i++) fields.Add(new Field { Name = t[i] }); break;
                case "SIZE": sizes = t; break;
                case "TYPE": types = t; break;
                case "COUNT": counts = t; break;
                case "WIDTH": width = int.Parse(t[1], CultureInfo.InvariantCulture); break;
                case "HEIGHT": height = int.Parse(t[1], CultureInfo.InvariantCulture); break;
                case "POINTS": points = long.Parse(t[1], CultureInfo.InvariantCulture); break;
                case "DATA": data = t.Length > 1 ? t[1].ToLowerInvariant() : ""; break;
            }
            if (t[0].Equals("DATA", StringComparison.OrdinalIgnoreCase)) break;
        }
        if (fields.Count == 0 || sizes == null || types == null || sizes.Length != fields.Count + 1 || types.Length != fields.Count + 1)
            throw new InvalidDataException("PCD 头部 FIELDS/SIZE/TYPE 不一致。");
        int record = 0;
        for (int i = 0; i < fields.Count; i++)
        {
            var f = fields[i];
            f.Size = int.Parse(sizes[i + 1], CultureInfo.InvariantCulture);
            f.Type = ScalarCodec.ParsePcd(types[i + 1].ToUpperInvariant(), f.Size);
            f.Count = counts != null && counts.Length == fields.Count + 1 ? int.Parse(counts[i + 1], CultureInfo.InvariantCulture) : 1;
            if (f.Count < 1) throw new InvalidDataException("PCD COUNT 无效。");
            f.Offset = record; record += f.Size * f.Count;
        }
        if (points < 0) points = (long)width * height;
        if (points > VisionPointCloud.MaxPoints) throw new InvalidDataException("PCD 点数超出上限。");
        int n = (int)points;
        int Find(params string[] names) { for (int i = 0; i < fields.Count; i++) foreach (var name in names) if (string.Equals(fields[i].Name, name, StringComparison.OrdinalIgnoreCase)) return i; return -1; }
        int ix = Find("x"), iy = Find("y"), iz = Find("z");
        if (ix < 0 || iy < 0 || iz < 0) throw new InvalidDataException("PCD 缺少 x/y/z 字段。");
        int ii = Find("intensity", "i", "reflectance"), inx = Find("normal_x", "nx"), iny = Find("normal_y", "ny"), inz = Find("normal_z", "nz"), irgb = Find("rgb", "rgba");
        bool hasN = inx >= 0 && iny >= 0 && inz >= 0;
        var buffer = new PointBuffer(n, ii >= 0, hasN, irgb >= 0, data == "binary_compressed" ? 1 << 20 : HeaderReader.CapacityHint(stream, data == "binary" ? Math.Max(1, record) : 2 * fields.Count));

        if (data == "ascii")
        {
            var reader = new StreamReader(stream, Encoding.ASCII, false, 1 << 16);
            // 文本中每个字段按 COUNT 个值依次出现；先算出各字段第一个值所在的列。
            var column = new int[fields.Count]; for (int i = 0, c = 0; i < fields.Count; i++) { column[i] = c; c += fields[i].Count; }
            for (int k = 0; k < n; k++)
            {
                string? line;
                do { line = reader.ReadLine() ?? throw new InvalidDataException("PCD 数据不完整。"); } while (line.Trim().Length == 0);
                var t = HeaderReader.Split(line);
                double V(int f) => f < 0 ? 0 : TextNumber.Parse(t[column[f]]);
                uint rgb = 0;
                if (irgb >= 0)
                {
                    var text = t[column[irgb]];
                    // PCL 写 ASCII 时 rgb 为打包后的 float 文本；也有工具直接写整数。
                    if (fields[irgb].Type == EScalarType.Float32) rgb = BitConverter.ToUInt32(BitConverter.GetBytes((float)TextNumber.Parse(text)), 0);
                    else rgb = (uint)TextNumber.Parse(text);
                }
                buffer.Add((float)V(ix), (float)V(iy), (float)V(iz), (float)V(ii), (float)V(inx), (float)V(iny), (float)V(inz), (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            }
        }
        else if (data == "binary" || data == "binary_compressed")
        {
            byte[] raw;
            if (data == "binary")
            {
                if ((long)record * n > int.MaxValue) throw new InvalidDataException("PCD 数据过大。");
                raw = HeaderReader.ReadBlock(stream, (long)record * n);
            }
            else
            {
                var sizesBytes = new byte[8]; HeaderReader.ReadExactly(stream, sizesBytes, 8);
                int compressed = BitConverter.ToInt32(sizesBytes, 0), uncompressed = BitConverter.ToInt32(sizesBytes, 4);
                // LZF 一个回引用 3 字节最多展开 264 字节，解压比不可能超过约 90 倍；超出说明头部损坏，不按它分配。
                if (compressed < 0 || uncompressed != (long)record * n || uncompressed > (long)compressed * 128 + 4096) throw new InvalidDataException("PCD 压缩头无效。");
                var packed = HeaderReader.ReadBlock(stream, compressed);
                var columns = new byte[uncompressed];
                Lzf.Decompress(packed, compressed, columns, uncompressed);
                // binary_compressed 按字段分列存放（先全部 x，再全部 y ...），转回逐点记录。
                raw = new byte[uncompressed];
                int columnStart = 0;
                foreach (var f in fields)
                {
                    int width1 = f.Size * f.Count;
                    for (int k = 0; k < n; k++) Buffer.BlockCopy(columns, columnStart + k * width1, raw, k * record + f.Offset, width1);
                    columnStart += width1 * n;
                }
            }
            if (BitConverter.IsLittleEndian && fields.TrueForAll(f => f.Size == 4 && f.Count == 1 && (f.Type == EScalarType.Float32 || f.Name.StartsWith("rgb", StringComparison.OrdinalIgnoreCase))))
            {
                // 常见情形（全部字段为 4 字节且无数组字段）：整块转成 float，按字段下标直接取值。
                int stride = fields.Count;
                var floats = new float[(long)stride * n];
                Buffer.BlockCopy(raw, 0, floats, 0, raw.Length);
                for (int k = 0, b = 0; k < n; k++, b += stride)
                {
                    uint rgb = irgb >= 0 ? BitConverter.ToUInt32(raw, b * 4 + fields[irgb].Offset) : 0;
                    buffer.Add(floats[b + ix], floats[b + iy], floats[b + iz], ii >= 0 ? floats[b + ii] : 0,
                        hasN ? floats[b + inx] : 0, hasN ? floats[b + iny] : 0, hasN ? floats[b + inz] : 0, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
                }
                return buffer.Build(height > 1 ? width : 0, height > 1 ? height : 0, unit);
            }
            for (int k = 0; k < n; k++)
            {
                int o = k * record;
                double V(int f) => f < 0 ? 0 : ScalarCodec.Decode(raw, o + fields[f].Offset, fields[f].Type, false);
                uint rgb = irgb >= 0 ? (fields[irgb].Size == 4 ? ScalarCodec.DecodePackedBits(raw, o + fields[irgb].Offset) : 0) : 0;
                buffer.Add((float)V(ix), (float)V(iy), (float)V(iz), (float)V(ii), (float)V(inx), (float)V(iny), (float)V(inz), (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            }
        }
        else throw new InvalidDataException("不支持的 PCD DATA 类型：" + data);
        return buffer.Build(height > 1 ? width : 0, height > 1 ? height : 0, unit);
    }

    public static void Write(Stream stream, VisionPointCloud cloud, bool binary)
    {
        var names = new List<string> { "x", "y", "z" };
        if (cloud.HasIntensities) names.Add("intensity");
        if (cloud.HasNormals) { names.Add("normal_x"); names.Add("normal_y"); names.Add("normal_z"); }
        if (cloud.HasColors) names.Add("rgb");
        int fieldCount = names.Count;
        string Repeat(string v) => string.Join(" ", System.Linq.Enumerable.Repeat(v, fieldCount));
        int width = cloud.IsOrganized ? cloud.Width : cloud.Count, height = cloud.IsOrganized ? cloud.Height : 1;
        var header = new StringBuilder();
        header.Append("# .PCD v0.7 - Point Cloud Data file format (DP.Vision, unit ").Append(cloud.Unit).Append(")\n");
        header.Append("VERSION 0.7\nFIELDS ").Append(string.Join(" ", names)).Append('\n');
        header.Append("SIZE ").Append(Repeat("4")).Append("\nTYPE ").Append(Repeat("F")).Append("\nCOUNT ").Append(Repeat("1")).Append('\n');
        header.Append("WIDTH ").Append(width.ToString(CultureInfo.InvariantCulture)).Append("\nHEIGHT ").Append(height.ToString(CultureInfo.InvariantCulture)).Append('\n');
        header.Append("VIEWPOINT 0 0 0 1 0 0 0\nPOINTS ").Append(cloud.Count.ToString(CultureInfo.InvariantCulture)).Append('\n');
        header.Append(binary ? "DATA binary\n" : "DATA ascii\n");
        var bytes = Encoding.ASCII.GetBytes(header.ToString());
        stream.Write(bytes, 0, bytes.Length);
        var xyz = cloud.RawPositions; var it = cloud.RawIntensities; var nm = cloud.RawNormals; var rgb = cloud.RawColors;
        float Packed(int i) => BitConverter.ToSingle(BitConverter.GetBytes((uint)(rgb![i * 3] << 16 | rgb[i * 3 + 1] << 8 | rgb[i * 3 + 2])), 0);
        if (!binary)
        {
            var writer = new StreamWriter(stream, new UTF8Encoding(false), 1 << 16) { NewLine = "\n" };
            var sb = new StringBuilder();
            for (int i = 0; i < cloud.Count; i++)
            {
                sb.Clear();
                sb.Append(PlyCodec.F(xyz[i * 3])).Append(' ').Append(PlyCodec.F(xyz[i * 3 + 1])).Append(' ').Append(PlyCodec.F(xyz[i * 3 + 2]));
                if (it != null) sb.Append(' ').Append(PlyCodec.F(it[i]));
                if (nm != null) sb.Append(' ').Append(PlyCodec.F(nm[i * 3])).Append(' ').Append(PlyCodec.F(nm[i * 3 + 1])).Append(' ').Append(PlyCodec.F(nm[i * 3 + 2]));
                if (rgb != null) sb.Append(' ').Append(PlyCodec.F(Packed(i)));
                writer.WriteLine(sb.ToString());
            }
            writer.Flush();
            return;
        }
        // 全部字段都是 4 字节浮点：先填 float 批次，再整块按字节复制（小端主机），避免逐值分配。
        const int Batch = 8192;
        var floats = new float[fieldCount * Batch]; var block = new byte[floats.Length * 4];
        for (int start = 0; start < cloud.Count; start += Batch)
        {
            int count = Math.Min(Batch, cloud.Count - start), o = 0;
            for (int i = start; i < start + count; i++)
            {
                floats[o++] = xyz[i * 3]; floats[o++] = xyz[i * 3 + 1]; floats[o++] = xyz[i * 3 + 2];
                if (it != null) floats[o++] = it[i];
                if (nm != null) { floats[o++] = nm[i * 3]; floats[o++] = nm[i * 3 + 1]; floats[o++] = nm[i * 3 + 2]; }
                if (rgb != null) floats[o++] = Packed(i);
            }
            Buffer.BlockCopy(floats, 0, block, 0, o * 4);
            if (!BitConverter.IsLittleEndian) for (int b = 0; b < o * 4; b += 4) Array.Reverse(block, b, 4);
            stream.Write(block, 0, o * 4);
        }
    }
}
