using System;
using System.IO;
using System.Text;

namespace DP.Vision;

/// <summary>按字节读取文本头部（PLY/PCD），不缓冲越过头部，使后续二进制数据从流的当前位置开始。</summary>
internal static class HeaderReader
{
    /// <summary>读一行（去掉 \r\n）；流结束返回 null。头部行长度上限 4096。</summary>
    public static string? ReadLine(Stream stream)
    {
        var bytes = new byte[4096]; int n = 0;
        while (true)
        {
            int b = stream.ReadByte();
            if (b < 0) return n == 0 ? null : Encoding.ASCII.GetString(bytes, 0, n);
            if (b == '\n') break;
            if (n == bytes.Length) throw new InvalidDataException("文件头部行过长。");
            bytes[n++] = (byte)b;
        }
        if (n > 0 && bytes[n - 1] == '\r') n--;
        return Encoding.ASCII.GetString(bytes, 0, n);
    }

    /// <summary>按空白拆分。</summary>
    public static string[] Split(string line) => line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// 按文件剩余字节估计点数上限：头部声明的点数只作参考，按它预分配会让一个几百字节的损坏/恶意文件申请数 GB 内存。
    /// 不可定位的流给 100 万点的起始容量，之后按需增长。
    /// </summary>
    /// <param name="stream">流（位于数据开头）。</param><param name="minBytesPerPoint">每点至少占的字节数。</param>
    public static long CapacityHint(Stream stream, int minBytesPerPoint)
    {
        if (!stream.CanSeek) return 1 << 20;
        long remaining = Math.Max(0, stream.Length - stream.Position);
        return remaining / Math.Max(1, minBytesPerPoint) + 1;
    }

    /// <summary>读取指定长度的数据块：可定位的流先核对剩余长度，不可定位的流分段读入，避免按损坏的长度一次性分配。</summary>
    public static byte[] ReadBlock(Stream stream, long length)
    {
        if (length < 0 || length > int.MaxValue) throw new InvalidDataException("数据块过大。");
        if (stream.CanSeek && stream.Length - stream.Position < length) throw new InvalidDataException("文件数据不完整。");
        const int Piece = 64 << 20;
        if (stream.CanSeek || length <= Piece) { var all = new byte[length]; ReadExactly(stream, all, (int)length); return all; }
        var pieces = new System.Collections.Generic.List<byte[]>();
        for (long left = length; left > 0; left -= Piece) { var b = new byte[Math.Min(Piece, left)]; ReadExactly(stream, b, b.Length); pieces.Add(b); }
        var result = new byte[length]; long at = 0;
        foreach (var b in pieces) { Buffer.BlockCopy(b, 0, result, (int)at, b.Length); at += b.Length; }
        return result;
    }

    /// <summary>精确读满。</summary>
    public static void ReadExactly(Stream stream, byte[] buffer, int count)
    {
        int read = 0;
        while (read < count)
        {
            int n = stream.Read(buffer, read, count - read);
            if (n <= 0) throw new InvalidDataException("文件数据不完整。");
            read += n;
        }
    }
}
