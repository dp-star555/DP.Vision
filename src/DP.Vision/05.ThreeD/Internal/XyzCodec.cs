using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace DP.Vision;

/// <summary>
/// 文本点云：每行 x y z，可带附加列。分隔符为空格、制表符、逗号或分号；以 # 或 // 开头的行、无法解析为数字的表头行跳过。
/// 附加列按首个数据行的列数解释：4 列 = 强度；6 列 = RGB（三列都是 0..255 整数）否则法向；7 列 = 强度 + RGB；9 列 = RGB + 法向。
/// </summary>
internal static class XyzCodec
{
    private static readonly char[] Separators = { ' ', '\t', ',', ';' };

    public static VisionPointCloud Read(Stream stream, string unit)
    {
        var reader = new StreamReader(stream, Encoding.UTF8, true, 1 << 16);
        PointBuffer? buffer = null; int columns = 0; bool rgb6 = false;
        var values = new double[9];
        string? line; long lineNo = 0, content = 0;
        while ((line = reader.ReadLine()) != null)
        {
            lineNo++;
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith("#", StringComparison.Ordinal) || trimmed.StartsWith("//", StringComparison.Ordinal)) continue;
            content++;
            var t = trimmed.Split(Separators, StringSplitOptions.RemoveEmptyEntries);
            if (t.Length < 3) { if (buffer == null) continue; throw new InvalidDataException($"第 {lineNo} 行少于 3 列。"); }
            int n = Math.Min(t.Length, 9);
            bool ok = true;
            for (int i = 0; i < n && ok; i++) ok = TextNumber.TryParse(t[i], out values[i]);
            if (!ok) { if (buffer == null) continue; throw new InvalidDataException($"第 {lineNo} 行无法解析为数字。"); }
            if (buffer == null)
            {
                columns = n;
                if (columns == 5 || columns == 8) columns = columns == 5 ? 4 : 7;
                rgb6 = columns == 6 && IsByte(values[3]) && IsByte(values[4]) && IsByte(values[5]);
                bool intensity = columns == 4 || columns == 7;
                bool color = rgb6 || columns == 7 || columns == 9;
                bool normal = (columns == 6 && !rgb6) || columns == 9;
                buffer = new PointBuffer(1024, intensity, normal, color);
            }
            if (n < columns) throw new InvalidDataException($"第 {lineNo} 行列数少于首行。");
            float it = 0, nx = 0, ny = 0, nz = 0; byte r = 0, g = 0, b = 0;
            switch (columns)
            {
                case 4: it = (float)values[3]; break;
                case 6 when rgb6: r = B(values[3]); g = B(values[4]); b = B(values[5]); break;
                case 6: nx = (float)values[3]; ny = (float)values[4]; nz = (float)values[5]; break;
                case 7: it = (float)values[3]; r = B(values[4]); g = B(values[5]); b = B(values[6]); break;
                case 9: r = B(values[3]); g = B(values[4]); b = B(values[5]); nx = (float)values[6]; ny = (float)values[7]; nz = (float)values[8]; break;
            }
            buffer.Add((float)values[0], (float)values[1], (float)values[2], it, nx, ny, nz, r, g, b);
        }
        // 有内容却一行都解析不出来：不是点云文本（或分隔符不认识），不能当成空点云静默通过。
        if (buffer == null && content > 0) throw new InvalidDataException($"文本中没有可解析的点（{content} 行都不是“x y z”数字行）。");
        return (buffer ?? new PointBuffer(0, false, false, false)).Build(0, 0, unit);
    }

    private static bool IsByte(double v) => v >= 0 && v <= 255 && Math.Abs(v - Math.Round(v)) < 1e-9;
    private static byte B(double v) => (byte)Math.Max(0, Math.Min(255, Math.Round(v)));

    public static void Write(Stream stream, VisionPointCloud cloud)
    {
        var writer = new StreamWriter(stream, new UTF8Encoding(false), 1 << 16) { NewLine = "\n" };
        var xyz = cloud.RawPositions; var it = cloud.RawIntensities;
        var sb = new StringBuilder();
        for (int i = 0; i < cloud.Count; i++)
        {
            sb.Clear();
            sb.Append(PlyCodec.F(xyz[i * 3])).Append(' ').Append(PlyCodec.F(xyz[i * 3 + 1])).Append(' ').Append(PlyCodec.F(xyz[i * 3 + 2]));
            if (it != null) sb.Append(' ').Append(PlyCodec.F(it[i]));
            writer.WriteLine(sb.ToString());
        }
        writer.Flush();
    }
}
