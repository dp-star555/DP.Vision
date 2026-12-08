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
