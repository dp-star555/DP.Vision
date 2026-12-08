using System;

namespace DP.Vision;

/// <summary>
/// 高度图（2.5D 深度图、距离图）：行优先 float 高度，NaN 表示无效（遮挡、无回波、超量程）。
/// 第 c 列第 r 行采样点的世界坐标为 (OffsetX + c×ScaleX, OffsetY + r×ScaleY, 高度)，即采样点位于整数下标处；
/// 线激光的 ScaleY 是扫描步距，结构光/ToF 正交化后的 ScaleX/ScaleY 是横向分辨率。
/// 与二维图像共用行列下标，因此二维 ROI（<see cref="RegionGeometry"/>）可以直接作用在高度图上。
/// </summary>
public sealed class VisionHeightMap
{
    private readonly float[] _heights;

    private VisionHeightMap(int width, int height, float[] heights, double scaleX, double scaleY, double offsetX, double offsetY, string unit)
    {
        if (width < 1 || height < 1 || width > ImageInfo.MaxDimension || height > ImageInfo.MaxDimension) throw new ArgumentOutOfRangeException(nameof(width));
        if (heights == null) throw new ArgumentNullException(nameof(heights));
        if ((long)width * height != heights.Length) throw new ArgumentException("高度数组长度必须等于宽×高。", nameof(heights));
        if (!(scaleX > 0) || !(scaleY > 0) || double.IsInfinity(scaleX) || double.IsInfinity(scaleY)) throw new ArgumentOutOfRangeException(nameof(scaleX), "横向分辨率必须为正的有限值。");
        if (!VisionPointCloud.Finite(offsetX) || !VisionPointCloud.Finite(offsetY)) throw new ArgumentOutOfRangeException(nameof(offsetX));
        if (string.IsNullOrWhiteSpace(unit)) throw new ArgumentException("单位不能为空。", nameof(unit));
        Width = width; Height = height; _heights = heights; ScaleX = scaleX; ScaleY = scaleY; OffsetX = offsetX; OffsetY = offsetY; Unit = unit;
    }

    /// <summary>复制高度数组创建高度图。</summary>
    /// <param name="width">列数。</param><param name="height">行数。</param><param name="heights">行优先高度，NaN 为无效。</param>
    /// <param name="scaleX">列方向采样间距（单位/列）。</param><param name="scaleY">行方向采样间距（单位/行）。</param>
    /// <param name="offsetX">第 0 列的 X。</param><param name="offsetY">第 0 行的 Y。</param><param name="unit">单位。</param>
    /// <returns>高度图。</returns>
    public static VisionHeightMap FromHeights(int width, int height, float[] heights, double scaleX = 1, double scaleY = 1, double offsetX = 0, double offsetY = 0, string unit = "mm")
        => new VisionHeightMap(width, height, (float[])(heights ?? throw new ArgumentNullException(nameof(heights))).Clone(), scaleX, scaleY, offsetX, offsetY, unit);

    /// <summary>接管调用方新建的高度数组，不复制；调用方此后不得再修改。</summary>
    /// <param name="width">列数。</param><param name="height">行数。</param><param name="heights">行优先高度。</param>
    /// <param name="scaleX">列间距。</param><param name="scaleY">行间距。</param><param name="offsetX">X 偏移。</param><param name="offsetY">Y 偏移。</param><param name="unit">单位。</param>
    /// <returns>高度图。</returns>
    public static VisionHeightMap Adopt(int width, int height, float[] heights, double scaleX = 1, double scaleY = 1, double offsetX = 0, double offsetY = 0, string unit = "mm")
        => new VisionHeightMap(width, height, heights, scaleX, scaleY, offsetX, offsetY, unit);

    /// <summary>
    /// 由相机输出的整型深度图换算：高度 = 原始值×zScale + zOffset；原始值等于 invalidValue 时为无效。
    /// 支持 Gray8 与 Gray16（线激光、结构光常见的 16 位深度图）。
    /// </summary>
    /// <param name="image">单通道深度图。</param><param name="zScale">每个原始灰度单位对应的高度。</param><param name="zOffset">原始值 0 对应的高度。</param>
    /// <param name="invalidValue">表示无效的原始值，常见为 0；传 null 表示没有无效值。</param>
    /// <param name="scaleX">列间距。</param><param name="scaleY">行间距。</param><param name="unit">单位。</param>
    /// <returns>新高度图。</returns>
    public static unsafe VisionHeightMap FromImage(IImageSource image, double zScale, double zOffset = 0, int? invalidValue = 0, double scaleX = 1, double scaleY = 1, string unit = "mm")
    {
        if (image == null) throw new ArgumentNullException(nameof(image));
        if (!VisionPointCloud.Finite(zScale) || zScale == 0 || !VisionPointCloud.Finite(zOffset)) throw new ArgumentOutOfRangeException(nameof(zScale));
        var info = image.Info;
        if (info.Layout != EPixelLayout.Gray8 && info.Layout != EPixelLayout.Gray16) throw new NotSupportedException("深度图只支持 Gray8 或 Gray16。");
        var heights = new float[info.Width * info.Height];
        using (var lease = image.AcquirePixels())
        {
            if (info.Layout == EPixelLayout.Gray8)
            {
                byte* p = (byte*)lease.Pointer;
                for (int i = 0; i < heights.Length; i++) heights[i] = invalidValue.HasValue && p[i] == invalidValue.Value ? float.NaN : (float)(p[i] * zScale + zOffset);
            }
            else
            {
                ushort* p = (ushort*)lease.Pointer;
                for (int i = 0; i < heights.Length; i++) heights[i] = invalidValue.HasValue && p[i] == invalidValue.Value ? float.NaN : (float)(p[i] * zScale + zOffset);
            }
        }
        return Adopt(info.Width, info.Height, heights, scaleX, scaleY, 0, 0, unit);
    }

    /// <summary>
    /// 有序点云重采样为高度图：XY 落入同一格的点取最高 Z（俯视可见面），没有点的格为 NaN。
    /// 格子中心为 (bounds.MinX + c×scaleX, bounds.MinY + r×scaleY)。
    /// </summary>
    /// <param name="cloud">点云（有序或无序）。</param><param name="scaleX">列间距。</param><param name="scaleY">行间距；默认与 scaleX 相同。</param>
    /// <returns>高度图；点云没有有效点时抛出。</returns>
    public static VisionHeightMap FromPointCloud(VisionPointCloud cloud, double scaleX, double? scaleY = null)
    {
        if (cloud == null) throw new ArgumentNullException(nameof(cloud));
        double sy = scaleY ?? scaleX;
        if (!(scaleX > 0) || !(sy > 0)) throw new ArgumentOutOfRangeException(nameof(scaleX));
        var bounds = cloud.GetBounds() ?? throw new InvalidOperationException("点云没有有效点。");
        long w = (long)Math.Floor((bounds.Max.X - bounds.Min.X) / scaleX + .5) + 1, h = (long)Math.Floor((bounds.Max.Y - bounds.Min.Y) / sy + .5) + 1;
        if (w > ImageInfo.MaxDimension || h > ImageInfo.MaxDimension || w * h > 400_000_000) throw new ArgumentOutOfRangeException(nameof(scaleX), "采样间距过小，高度图过大。");
        var heights = new float[w * h];
        for (int i = 0; i < heights.Length; i++) heights[i] = float.NaN;
        var xyz = cloud.RawPositions;
        for (int i = 0; i < xyz.Length; i += 3)
        {
            float x = xyz[i], y = xyz[i + 1], z = xyz[i + 2];
            if (!VisionPointCloud.Finite(x) || !VisionPointCloud.Finite(y) || !VisionPointCloud.Finite(z)) continue;
            long c = (long)Math.Floor((x - bounds.Min.X) / scaleX + .5), r = (long)Math.Floor((y - bounds.Min.Y) / sy + .5);
            long k = r * w + c;
            if (float.IsNaN(heights[k]) || z > heights[k]) heights[k] = z;
        }
        return Adopt((int)w, (int)h, heights, scaleX, sy, bounds.Min.X, bounds.Min.Y, cloud.Unit);
    }

    // 同一程序集内的写文件、伪彩渲染只读使用内部数组，避免整份复制。
    internal float[] RawHeights => _heights;

    /// <summary>列数。</summary>
    public int Width { get; }
    /// <summary>行数。</summary>
    public int Height { get; }
    /// <summary>列方向采样间距。</summary>
    public double ScaleX { get; }
    /// <summary>行方向采样间距。</summary>
    public double ScaleY { get; }
    /// <summary>第 0 列的 X。</summary>
    public double OffsetX { get; }
    /// <summary>第 0 行的 Y。</summary>
    public double OffsetY { get; }
    /// <summary>单位。</summary>
    public string Unit { get; }
    /// <summary>每个采样点代表的面积，用于体积积分。</summary>
    public double CellArea => ScaleX * ScaleY;

    /// <summary>第 row 行第 column 列的高度，NaN 为无效。</summary><param name="column">列。</param><param name="row">行。</param><returns>高度。</returns>
    public float this[int column, int row]
    {
        get { if ((uint)column >= (uint)Width || (uint)row >= (uint)Height) throw new ArgumentOutOfRangeException(nameof(column)); return _heights[row * Width + column]; }
    }

    /// <summary>采样点的世界坐标。</summary><param name="column">列。</param><param name="row">行。</param><returns>点，无效时 Z 为 NaN。</returns>
    public Point3D ToWorld(int column, int row) => new Point3D(OffsetX + column * ScaleX, OffsetY + row * ScaleY, this[column, row]);

    /// <summary>复制一段行优先高度到调用方数组。</summary>
    /// <param name="sourceIndex">起始下标（row×Width+column）。</param><param name="destination">目标。</param><param name="destinationIndex">目标起点。</param><param name="count">个数。</param>
    public void CopyHeights(int sourceIndex, float[] destination, int destinationIndex, int count)
    {
        if (destination == null) throw new ArgumentNullException(nameof(destination));
        if (sourceIndex < 0 || count < 0 || (long)sourceIndex + count > _heights.Length) throw new ArgumentOutOfRangeException(nameof(count));
        Array.Copy(_heights, sourceIndex, destination, destinationIndex, count);
    }

    /// <summary>零拷贝只读借用高度数组，调用方负责 Dispose。</summary><returns>借用。</returns>
    public HeightMapData AcquireHeights() => new HeightMapData(_heights);

    /// <summary>复制全部高度。</summary><returns>独立副本。</returns>
    public float[] ToHeightArray() => (float[])_heights.Clone();

    /// <summary>有效点数。</summary><returns>个数。</returns>
    public int CountValid() { int n = 0; foreach (var z in _heights) if (VisionPointCloud.Finite(z)) n++; return n; }

    /// <summary>有效高度的最小、最大值；没有有效点时返回 null。</summary><returns>范围。</returns>
    public (double Min, double Max)? GetHeightRange()
    {
        double min = double.MaxValue, max = double.MinValue;
        foreach (var z in _heights) { if (!VisionPointCloud.Finite(z)) continue; if (z < min) min = z; if (z > max) max = z; }
        return min <= max ? (min, max) : ((double, double)?)null;
    }

    /// <summary>转成有序点云（保留 NaN 空洞，宽高与高度图相同）。</summary><returns>点云。</returns>
    public VisionPointCloud ToPointCloud()
    {
        var xyz = new float[_heights.Length * 3];
        for (int r = 0, k = 0; r < Height; r++)
        {
            float y = (float)(OffsetY + r * ScaleY);
            for (int c = 0; c < Width; c++, k++)
            {
                float z = _heights[k];
                bool valid = VisionPointCloud.Finite(z);
                xyz[k * 3] = valid ? (float)(OffsetX + c * ScaleX) : float.NaN;
                xyz[k * 3 + 1] = valid ? y : float.NaN;
                xyz[k * 3 + 2] = z;
            }
        }
        return VisionPointCloud.Adopt(xyz, Width, Height, unit: Unit);
    }

    /// <summary>每个采样减去参考平面在该处的 Z（去倾斜/基准归零），无效点保持 NaN。这是竖直差，与垂直距离 <see cref="VisionPlane.SignedDistance(double, double, double)"/> 相差 cos(倾角) 倍（倾角 1° 时约 0.015%）。</summary><param name="reference">参考平面，不能竖直。</param><returns>新高度图。</returns>
    public VisionHeightMap RelativeTo(VisionPlane reference)
    {
        if (reference == null) throw new ArgumentNullException(nameof(reference));
        if (reference.NormalZ < 1e-6) throw new ArgumentException("参考平面不能是竖直面。", nameof(reference));
        var result = new float[_heights.Length];
        for (int r = 0, k = 0; r < Height; r++)
        {
            double y = OffsetY + r * ScaleY;
            for (int c = 0; c < Width; c++, k++)
            {
                float z = _heights[k];
                result[k] = VisionPointCloud.Finite(z) ? (float)(z - reference.ZAt(OffsetX + c * ScaleX, y)) : float.NaN;
            }
        }
        return Adopt(Width, Height, result, ScaleX, ScaleY, OffsetX, OffsetY, Unit);
    }
}
