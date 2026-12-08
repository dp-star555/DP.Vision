using System;
using System.Globalization;
using System.IO;

namespace DP.Vision;

/// <summary>
/// 高度图文件读写（纯托管 TIFF）。读取单通道 8/16/32 位整型或 32/64 位浮点 TIFF（未压缩、LZW、Deflate、PackBits）；
/// 写出未压缩 32 位浮点 TIFF，无效点为 NaN，横向分辨率/偏移/单位写入 ImageDescription，本库读回时自动恢复。
/// </summary>
public static class HeightMapFile
{
    /// <summary>读取深度图 TIFF。</summary><param name="path">路径。</param><param name="options">换算设置；null 用默认值。</param><returns>高度图。</returns>
    public static VisionHeightMap Read(string path, HeightMapReadOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("路径不能为空。", nameof(path));
        return Read(File.ReadAllBytes(path), options);
    }

    /// <summary>从内存读取深度图 TIFF。</summary><param name="file">文件字节。</param><param name="options">换算设置。</param><returns>高度图。</returns>
    public static VisionHeightMap Read(byte[] file, HeightMapReadOptions? options = null)
    {
        if (file == null) throw new ArgumentNullException(nameof(file));
        options ??= new HeightMapReadOptions();
        if (!VisionPointCloud.Finite(options.ZScale) || options.ZScale == 0 || !VisionPointCloud.Finite(options.ZOffset)) throw new ArgumentOutOfRangeException(nameof(options), "高度换算系数无效。");
        var raster = TiffCodec.Read(file);
        var meta = TiffCodec.ParseDescription(raster.Description);
        double D(string key, double fallback) => meta.TryGetValue(key, out var s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;
        var heights = new float[raster.Values.Length];
        for (int i = 0; i < heights.Length; i++)
        {
            double raw = raster.Values[i];
            heights[i] = double.IsNaN(raw) || double.IsInfinity(raw) || (options.InvalidValue.HasValue && raw == options.InvalidValue.Value)
                ? float.NaN : (float)(raw * options.ZScale + options.ZOffset);
        }
        return VisionHeightMap.Adopt(raster.Width, raster.Height, heights, D("scaleX", options.ScaleX), D("scaleY", options.ScaleY), D("offsetX", 0), D("offsetY", 0),
            meta.TryGetValue("unit", out var unit) ? unit : options.Unit);
    }

    /// <summary>写高度图为 32 位浮点 TIFF。</summary><param name="path">路径。</param><param name="map">高度图。</param>
    public static void Write(string path, VisionHeightMap map)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("路径不能为空。", nameof(path));
        if (map == null) throw new ArgumentNullException(nameof(map));
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16)) Write(stream, map);
        if (File.Exists(path)) File.Delete(path);
        File.Move(temp, path);
    }

    /// <summary>写高度图到流。</summary><param name="stream">可写流。</param><param name="map">高度图。</param>
    public static void Write(Stream stream, VisionHeightMap map)
    {
        if (stream == null) throw new ArgumentNullException(nameof(stream));
        if (map == null) throw new ArgumentNullException(nameof(map));
        TiffCodec.WriteFloat(stream, map.Width, map.Height, map.ToHeightArray(), TiffCodec.Describe(map));
    }
}
