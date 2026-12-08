using System;
using System.IO;

namespace DP.Vision;

/// <summary>
/// 点云文件读写（纯托管，与引擎无关）。读取 PLY、PCD、XYZ 文本；写入 PLY（二进制小端）、PCD（binary）或 XYZ 文本。
/// 识别的逐点属性：坐标 x/y/z，强度 intensity/scalar_intensity/scalar/i，法向 nx/ny/nz（PCD 为 normal_x/y/z），
/// 颜色 red/green/blue（PCD 为打包的 rgb/rgba）。其他属性读取时跳过。
/// </summary>
public static class PointCloudFile
{
    /// <summary>读取点云文件。</summary>
    /// <param name="path">文件路径（支持非 ASCII 路径）。</param><param name="format">格式；Auto 按扩展名判断。</param><param name="unit">坐标单位，文件本身不记录单位。</param>
    /// <returns>点云。</returns>
    public static VisionPointCloud Read(string path, EPointCloudFileFormat format = EPointCloudFileFormat.Auto, string unit = "mm")
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("路径不能为空。", nameof(path));
        format = Resolve(path, format);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        return Read(stream, format, unit);
    }

    /// <summary>从流读取点云。</summary><param name="stream">可读流。</param><param name="format">格式，不能为 Auto。</param><param name="unit">单位。</param><returns>点云。</returns>
    public static VisionPointCloud Read(Stream stream, EPointCloudFileFormat format, string unit = "mm")
    {
        if (stream == null) throw new ArgumentNullException(nameof(stream));
        switch (format)
        {
            case EPointCloudFileFormat.Ply: return PlyCodec.Read(stream, unit);
            case EPointCloudFileFormat.Pcd: return PcdCodec.Read(stream, unit);
            case EPointCloudFileFormat.Xyz: return XyzCodec.Read(stream, unit);
            default: throw new ArgumentException("从流读取时必须明确格式。", nameof(format));
        }
    }

    /// <summary>写点云文件。</summary>
    /// <param name="path">文件路径。</param><param name="cloud">点云。</param><param name="format">格式；Auto 按扩展名判断。</param><param name="binary">PLY/PCD 是否写二进制（默认是，体积小、读写快）。</param>
    public static void Write(string path, VisionPointCloud cloud, EPointCloudFileFormat format = EPointCloudFileFormat.Auto, bool binary = true)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("路径不能为空。", nameof(path));
        if (cloud == null) throw new ArgumentNullException(nameof(cloud));
        format = Resolve(path, format);
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            Write(stream, cloud, format, binary);
        if (File.Exists(path)) File.Delete(path);
        File.Move(temp, path);
    }

    /// <summary>写点云到流。</summary><param name="stream">可写流。</param><param name="cloud">点云。</param><param name="format">格式，不能为 Auto。</param><param name="binary">是否二进制。</param>
    public static void Write(Stream stream, VisionPointCloud cloud, EPointCloudFileFormat format, bool binary = true)
    {
        if (stream == null) throw new ArgumentNullException(nameof(stream));
        if (cloud == null) throw new ArgumentNullException(nameof(cloud));
        switch (format)
        {
            case EPointCloudFileFormat.Ply: PlyCodec.Write(stream, cloud, binary); break;
            case EPointCloudFileFormat.Pcd: PcdCodec.Write(stream, cloud, binary); break;
            case EPointCloudFileFormat.Xyz: XyzCodec.Write(stream, cloud); break;
            default: throw new ArgumentException("写入流时必须明确格式。", nameof(format));
        }
    }

    private static EPointCloudFileFormat Resolve(string path, EPointCloudFileFormat format)
    {
        if (format != EPointCloudFileFormat.Auto) return format;
        switch (Path.GetExtension(path).ToLowerInvariant())
        {
            case ".ply": return EPointCloudFileFormat.Ply;
            case ".pcd": return EPointCloudFileFormat.Pcd;
            case ".xyz": case ".txt": case ".csv": case ".asc": case ".pts": return EPointCloudFileFormat.Xyz;
            default: throw new NotSupportedException("无法从扩展名判断点云格式：" + Path.GetExtension(path));
        }
    }
}
