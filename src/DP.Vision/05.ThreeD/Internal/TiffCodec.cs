using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace DP.Vision;

/// <summary>
/// 单通道 TIFF 深度图读写。读：条带或分块，未压缩 / LZW / Deflate / PackBits，预测器 1/2/3，
/// 样本为 8/16/32 位整型或 32/64 位浮点。写：未压缩 32 位浮点，并把横向分辨率等写入 ImageDescription。
/// </summary>
internal static class TiffCodec
{
    internal const string DescriptionPrefix = "DP.Vision heightmap";

    internal sealed class Raster
    {
        public int Width, Height; public double[] Values = Array.Empty<double>(); public bool IsFloat; public string? Description;
    }

    private sealed class Reader
    {
        private readonly byte[] _data; private readonly bool _big;
        public Reader(byte[] data, bool big) { _data = data; _big = big; }
        public int U16(long o) { Check(o, 2); return _big ? _data[o] << 8 | _data[o + 1] : _data[o] | _data[o + 1] << 8; }
        public uint U32(long o) { Check(o, 4); return _big ? (uint)(_data[o] << 24 | _data[o + 1] << 16 | _data[o + 2] << 8 | _data[o + 3]) : (uint)(_data[o] | _data[o + 1] << 8 | _data[o + 2] << 16 | _data[o + 3] << 24); }
        public byte[] Data => _data; public bool Big => _big;
        private void Check(long o, int n) { if (o < 0 || o + n > _data.Length) throw new InvalidDataException("TIFF 偏移越界。"); }
    }

    public static Raster Read(byte[] file)
    {
        if (file.Length < 8) throw new InvalidDataException("不是 TIFF 文件。");
        bool big = file[0] == 'M' && file[1] == 'M';
        if (!big && !(file[0] == 'I' && file[1] == 'I')) throw new InvalidDataException("不是 TIFF 文件。");
        var r = new Reader(file, big);
        if (r.U16(2) != 42) throw new InvalidDataException("不支持 BigTIFF 或文件头无效。");
        long ifd = r.U32(4);
        int count = r.U16(ifd);
        var tags = new Dictionary<int, uint[]>(); string? description = null;
        for (int i = 0; i < count; i++)
        {
            long e = ifd + 2 + i * 12;
            int tag = r.U16(e), type = r.U16(e + 2); uint n = r.U32(e + 4);
            int size = type switch { 1 or 2 or 6 or 7 => 1, 3 or 8 => 2, 4 or 9 or 11 => 4, 5 or 10 or 12 => 8, _ => 0 };
            if (size == 0) continue;
            long valueOffset = (long)size * n <= 4 ? e + 8 : r.U32(e + 8);
            if (tag == 270 && type == 2) { description = Encoding.ASCII.GetString(file, (int)valueOffset, (int)Math.Min(n, file.Length - valueOffset)).TrimEnd('\0'); continue; }
            if (type != 3 && type != 4) continue;
            if (n > 10_000_000) throw new InvalidDataException("TIFF 标签过大。");
            var v = new uint[n];
            for (int k = 0; k < n; k++) v[k] = type == 3 ? (uint)r.U16(valueOffset + k * 2) : r.U32(valueOffset + k * 4);
            tags[tag] = v;
        }
        uint Tag(int id, uint def) => tags.TryGetValue(id, out var v) && v.Length > 0 ? v[0] : def;
        int width = (int)Tag(256, 0), height = (int)Tag(257, 0);
        int bits = (int)Tag(258, 1), compression = (int)Tag(259, 1), spp = (int)Tag(277, 1), predictor = (int)Tag(317, 1), format = (int)Tag(339, 1), planar = (int)Tag(284, 1);
        if (width < 1 || height < 1 || width > ImageInfo.MaxDimension || height > ImageInfo.MaxDimension || (long)width * height > 400_000_000) throw new InvalidDataException("TIFF 尺寸无效。");
        if (spp != 1) throw new NotSupportedException("深度图 TIFF 必须是单通道。");
        _ = planar;
        if (!(bits == 8 || bits == 16 || bits == 32 || (bits == 64 && format == 3))) throw new NotSupportedException("不支持的 TIFF 位深：" + bits);
        if (format == 3 && bits < 32) throw new NotSupportedException("不支持 16 位浮点 TIFF。");
        int bps = bits / 8;
        bool tiled = tags.ContainsKey(322);
        int blockW = tiled ? (int)Tag(322, 0) : width, blockH = tiled ? (int)Tag(323, 0) : (int)Math.Min(Tag(278, (uint)height), (uint)height);
        if (blockW < 1 || blockH < 1) throw new InvalidDataException("TIFF 分块尺寸无效。");
        var offsets = tags.TryGetValue(tiled ? 324 : 273, out var o1) ? o1 : throw new InvalidDataException("TIFF 缺少数据偏移。");
        var counts = tags.TryGetValue(tiled ? 325 : 279, out var c1) ? c1 : throw new InvalidDataException("TIFF 缺少数据长度。");
        int across = (width + blockW - 1) / blockW, down = (height + blockH - 1) / blockH;
        if (offsets.Length < across * down || counts.Length < across * down) throw new InvalidDataException("TIFF 块数不足。");
        var result = new Raster { Width = width, Height = height, Values = new double[(long)width * height], IsFloat = format == 3, Description = description };
        int blockBytes = blockW * blockH * bps;
        for (int by = 0; by < down; by++)
            for (int bx = 0; bx < across; bx++)
            {
                int index = by * across + bx;
                if ((long)offsets[index] + counts[index] > file.Length) throw new InvalidDataException("TIFF 数据越界。");
                var block = Decode(file, (int)offsets[index], (int)counts[index], compression, blockBytes);
                int rowsInBlock = tiled ? blockH : Math.Min(blockH, height - by * blockH);
                Unpredict(block, predictor, blockW, rowsInBlock, bps, big);
                int cols = Math.Min(blockW, width - bx * blockW);
                for (int y = 0; y < rowsInBlock; y++)
                {
                    int row = by * blockH + y; if (row >= height) break;
                    long dst = (long)row * width + bx * blockW; int src = y * blockW * bps;
                    if (src + cols * bps > block.Length) { for (int x = 0; x < cols; x++) result.Values[dst + x] = double.NaN; continue; }
                    var values = result.Values;
                    // 常见类型按行批量解码，避免逐样本分派。
                    if (!big && bits == 16 && format != 2) for (int x = 0, o = src; x < cols; x++, o += 2) values[dst + x] = block[o] | block[o + 1] << 8;
                    else if (!big && bits == 32 && format == 3 && BitConverter.IsLittleEndian) for (int x = 0, o = src; x < cols; x++, o += 4) values[dst + x] = BitConverter.ToSingle(block, o);
                    else if (bits == 8 && format != 2) for (int x = 0, o = src; x < cols; x++, o++) values[dst + x] = block[o];
                    else for (int x = 0; x < cols; x++) values[dst + x] = Sample(block, src + x * bps, bits, format, big);
                }
            }
        return result;
    }

    private static double Sample(byte[] b, int o, int bits, int format, bool big)
    {
        if (o + bits / 8 > b.Length) return double.NaN;
        EScalarType t = (bits, format) switch
        {
            (8, 2) => EScalarType.Int8, (8, _) => EScalarType.UInt8,
            (16, 2) => EScalarType.Int16, (16, _) => EScalarType.UInt16,
            (32, 3) => EScalarType.Float32, (32, 2) => EScalarType.Int32, (32, _) => EScalarType.UInt32,
            _ => EScalarType.Float64,
        };
        return ScalarCodec.Decode(b, o, t, big);
    }

    private static byte[] Decode(byte[] file, int offset, int count, int compression, int expected)
    {
        switch (compression)
        {
            case 1: { var b = new byte[Math.Max(expected, count)]; Buffer.BlockCopy(file, offset, b, 0, count); return b; }
            case 5: return Lzw(file, offset, count, expected);
            case 8: case 32946:
            {
                // zlib：跳过 2 字节头，尾部 Adler32 由 DeflateStream 忽略。
                using var input = new MemoryStream(file, offset + 2, count - 2);
                using var deflate = new DeflateStream(input, CompressionMode.Decompress);
                var b = new byte[expected]; int read = 0, n;
                while (read < expected && (n = deflate.Read(b, read, expected - read)) > 0) read += n;
                return b;
            }
            case 32773:
            {
                var b = new byte[expected]; int ip = offset, end = offset + count, op = 0;
                while (ip < end && op < expected)
                {
                    int h = (sbyte)file[ip++];
                    if (h >= 0) { int len = Math.Min(h + 1, expected - op); Buffer.BlockCopy(file, ip, b, op, len); ip += h + 1; op += len; }
                    else if (h != -128) { byte v = file[ip++]; for (int k = 0; k < 1 - h && op < expected; k++) b[op++] = v; }
                }
                return b;
            }
            default: throw new NotSupportedException("不支持的 TIFF 压缩方式：" + compression);
        }
    }

    private static byte[] Lzw(byte[] file, int offset, int count, int expected)
    {
        var output = new byte[expected]; int op = 0;
        var prefix = new int[4096]; var suffix = new byte[4096]; var length = new int[4096];
        for (int i = 0; i < 256; i++) { prefix[i] = -1; suffix[i] = (byte)i; length[i] = 1; }
        int next = 258, width = 9, old = -1; long bitPos = (long)offset * 8, bitEnd = (long)(offset + count) * 8;
        var stack = new byte[4096];
        while (bitPos + width <= bitEnd && op < expected)
        {
            int code = 0;
            for (int i = 0; i < width; i++) { long p = bitPos + i; code = code << 1 | (file[p >> 3] >> (7 - (int)(p & 7)) & 1); }
            bitPos += width;
            if (code == 257) break;
            if (code == 256) { next = 258; width = 9; old = -1; continue; }
            int emit;
            if (old < 0) { if (code > 255) throw new InvalidDataException("TIFF LZW 数据损坏。"); output[op++] = (byte)code; old = code; continue; }
            if (code < next) emit = code;
            else if (code == next) emit = old;
            else throw new InvalidDataException("TIFF LZW 数据损坏。");
            int len = length[emit], sp = len;
            for (int c = emit; c >= 0; c = prefix[c]) stack[--sp] = suffix[c];
            byte first = stack[0];
            for (int i = 0; i < len && op < expected; i++) output[op++] = stack[i];
            if (code == next && op < expected) output[op++] = first;
            if (next < 4096) { prefix[next] = old; suffix[next] = first; length[next] = length[old] + 1; next++; }
            if (next + 1 >= 1 << width && width < 12) width++;
            old = code;
        }
        return output;
    }

    private static void Unpredict(byte[] b, int predictor, int w, int h, int bps, bool big)
    {
        if (predictor == 2)
        {
            for (int y = 0; y < h; y++)
            {
                int row = y * w * bps;
                for (int x = 1; x < w; x++)
                {
                    int o = row + x * bps, p = o - bps;
                    if (bps == 1) b[o] = (byte)(b[o] + b[p]);
                    else if (bps == 2)
                    {
                        int cur = big ? b[o] << 8 | b[o + 1] : b[o] | b[o + 1] << 8, prev = big ? b[p] << 8 | b[p + 1] : b[p] | b[p + 1] << 8;
                        int v = (cur + prev) & 0xffff;
                        if (big) { b[o] = (byte)(v >> 8); b[o + 1] = (byte)v; } else { b[o] = (byte)v; b[o + 1] = (byte)(v >> 8); }
                    }
                    else
                    {
                        uint cur = Read32(b, o, big), prev = Read32(b, p, big), v = unchecked(cur + prev);
                        Write32(b, o, v, big);
                    }
                }
            }
        }
        else if (predictor == 3)
        {
            // 浮点预测器：每行先按字节累加，再把按字节平面（高位在前）存放的字节重排回样本。
            var row = new byte[w * bps];
            for (int y = 0; y < h; y++)
            {
                int start = y * w * bps;
                for (int i = 1; i < w * bps; i++) b[start + i] = (byte)(b[start + i] + b[start + i - 1]);
                Buffer.BlockCopy(b, start, row, 0, w * bps);
                for (int x = 0; x < w; x++)
                    for (int k = 0; k < bps; k++)
                    {
                        byte v = row[k * w + x];
                        // 平面 k=0 是最高位字节；按文件字节序写回。
                        b[start + x * bps + (big ? k : bps - 1 - k)] = v;
                    }
            }
        }
    }

    private static uint Read32(byte[] b, int o, bool big) => big ? (uint)(b[o] << 24 | b[o + 1] << 16 | b[o + 2] << 8 | b[o + 3]) : (uint)(b[o] | b[o + 1] << 8 | b[o + 2] << 16 | b[o + 3] << 24);
    private static void Write32(byte[] b, int o, uint v, bool big)
    {
        if (big) { b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v; }
        else { b[o] = (byte)v; b[o + 1] = (byte)(v >> 8); b[o + 2] = (byte)(v >> 16); b[o + 3] = (byte)(v >> 24); }
    }

    /// <summary>写未压缩小端 32 位浮点单通道 TIFF，每 64 行一个条带。</summary>
    public static void WriteFloat(Stream stream, int width, int height, float[] values, string description)
    {
        const int RowsPerStrip = 64;
        int strips = (height + RowsPerStrip - 1) / RowsPerStrip;
        var desc = Encoding.ASCII.GetBytes(description + "\0");
        const int TagCount = 12;
        long ifdOffset = 8, ifdSize = 2 + TagCount * 12 + 4;
        long descOffset = ifdOffset + ifdSize, offsetsOffset = descOffset + desc.Length + (desc.Length & 1), countsOffset = offsetsOffset + strips * 4;
        long dataOffset = countsOffset + strips * 4;
        if (dataOffset + (long)values.Length * 4 > uint.MaxValue) throw new NotSupportedException("高度图过大，超出 TIFF 4GB 限制。");
        using var w = new BinaryWriter(stream, Encoding.ASCII, true);
        w.Write((byte)'I'); w.Write((byte)'I'); w.Write((ushort)42); w.Write((uint)ifdOffset);
        w.Write((ushort)TagCount);
        void Tag(ushort id, ushort type, uint n, uint value) { w.Write(id); w.Write(type); w.Write(n); w.Write(value); }
        Tag(256, 4, 1, (uint)width); Tag(257, 4, 1, (uint)height); Tag(258, 3, 1, 32); Tag(259, 3, 1, 1); Tag(262, 3, 1, 1);
        Tag(270, 2, (uint)desc.Length, (uint)descOffset);
        Tag(273, 4, (uint)strips, strips == 1 ? (uint)dataOffset : (uint)offsetsOffset);
        Tag(277, 3, 1, 1); Tag(278, 4, 1, RowsPerStrip);
        Tag(279, 4, (uint)strips, strips == 1 ? (uint)((long)width * height * 4) : (uint)countsOffset);
        Tag(284, 3, 1, 1); Tag(339, 3, 1, 3);
        w.Write(0u);
        w.Write(desc); if ((desc.Length & 1) == 1) w.Write((byte)0);
        for (int s = 0; s < strips; s++) w.Write((uint)(dataOffset + (long)s * RowsPerStrip * width * 4));
        for (int s = 0; s < strips; s++) w.Write((uint)((long)Math.Min(RowsPerStrip, height - s * RowsPerStrip) * width * 4));
        var buffer = new byte[width * 4];
        for (int y = 0; y < height; y++)
        {
            Buffer.BlockCopy(values, y * width * 4, buffer, 0, buffer.Length);
            if (!BitConverter.IsLittleEndian) for (int i = 0; i < buffer.Length; i += 4) Array.Reverse(buffer, i, 4);
            w.Write(buffer);
        }
    }

    internal static string Describe(VisionHeightMap map) => string.Format(CultureInfo.InvariantCulture,
        "{0} scaleX={1:R} scaleY={2:R} offsetX={3:R} offsetY={4:R} unit={5}", DescriptionPrefix, map.ScaleX, map.ScaleY, map.OffsetX, map.OffsetY, map.Unit);

    internal static Dictionary<string, string> ParseDescription(string? description)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (description == null || !description.StartsWith(DescriptionPrefix, StringComparison.Ordinal)) return result;
        foreach (var part in description.Substring(DescriptionPrefix.Length).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = part.IndexOf('='); if (eq > 0) result[part.Substring(0, eq)] = part.Substring(eq + 1);
        }
        return result;
    }
}
