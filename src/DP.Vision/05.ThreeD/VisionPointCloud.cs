using System;
using System.Collections.Generic;

namespace DP.Vision;

/// <summary>
/// 不可变点云。坐标以 float 依次存储 x,y,z；可选逐点强度、单位法向和 RGB 颜色。
/// 有序点云（结构光、线激光、ToF 输出）按行优先排列 <see cref="Width"/>×<see cref="Height"/> 个点，空洞用 NaN 坐标表示；
/// 无序点云 <see cref="Width"/> 与 <see cref="Height"/> 为 0。与图像源一样，不向外暴露内部可写数组，读取通过复制或索引完成。
/// </summary>
public sealed class VisionPointCloud
{
    /// <summary>单个点云最多容纳的点数。</summary>
    public const int MaxPoints = 200_000_000;

    private readonly float[] _positions;
    private readonly float[]? _intensities;
    private readonly float[]? _normals;
    private readonly byte[]? _colors;

    /// <summary>复制输入数组创建点云。</summary>
    /// <param name="positions">x,y,z 交错坐标，长度为 3×点数；NaN 表示无效点。</param>
    /// <param name="width">有序点云宽度；无序点云为 0。</param>
    /// <param name="height">有序点云高度；无序点云为 0。宽×高必须等于点数。</param>
    /// <param name="intensities">可选逐点强度（灰度/反射率），长度为点数。</param>
    /// <param name="normals">可选逐点法向，长度为 3×点数。</param>
    /// <param name="colors">可选逐点颜色，依次 R,G,B，长度为 3×点数。</param>
    /// <param name="unit">坐标单位，默认毫米。</param>
    public VisionPointCloud(float[] positions, int width = 0, int height = 0, float[]? intensities = null, float[]? normals = null, byte[]? colors = null, string unit = "mm")
        : this(Copy(positions)!, width, height, Copy(intensities), Copy(normals), colors == null ? null : (byte[])colors.Clone(), unit, true) { }

    private VisionPointCloud(float[] positions, int width, int height, float[]? intensities, float[]? normals, byte[]? colors, string unit, bool _)
    {
        if (positions == null) throw new ArgumentNullException(nameof(positions));
        if (positions.Length % 3 != 0) throw new ArgumentException("坐标数组长度必须是 3 的倍数。", nameof(positions));
        int count = positions.Length / 3;
        if (count > MaxPoints) throw new ArgumentException("点数超出上限。", nameof(positions));
        if (width < 0 || height < 0 || (width == 0) != (height == 0)) throw new ArgumentOutOfRangeException(nameof(width), "有序点云宽高必须同时为正，无序点云同时为 0。");
        if (width > 0 && (long)width * height != count) throw new ArgumentException("有序点云宽×高必须等于点数。");
        if (intensities != null && intensities.Length != count) throw new ArgumentException("强度数组长度必须等于点数。", nameof(intensities));
        if (normals != null && normals.Length != positions.Length) throw new ArgumentException("法向数组长度必须是 3×点数。", nameof(normals));
        if (colors != null && colors.Length != positions.Length) throw new ArgumentException("颜色数组长度必须是 3×点数。", nameof(colors));
        if (string.IsNullOrWhiteSpace(unit)) throw new ArgumentException("单位不能为空。", nameof(unit));
        _positions = positions; _intensities = intensities; _normals = normals; _colors = colors;
        Count = count; Width = width; Height = height; Unit = unit;
    }

    /// <summary>接管调用方新建的数组，不复制；调用方此后不得再修改这些数组。用于读文件、算子输出等大点云，避免整份复制。</summary>
    /// <param name="positions">x,y,z 交错坐标。</param><param name="width">有序宽度或 0。</param><param name="height">有序高度或 0。</param>
    /// <param name="intensities">可选强度。</param><param name="normals">可选法向。</param><param name="colors">可选 RGB。</param><param name="unit">单位。</param>
    /// <returns>点云。</returns>
    public static VisionPointCloud Adopt(float[] positions, int width = 0, int height = 0, float[]? intensities = null, float[]? normals = null, byte[]? colors = null, string unit = "mm")
        => new VisionPointCloud(positions, width, height, intensities, normals, colors, unit, true);

    /// <summary>由点序列创建无序点云。</summary><param name="points">点。</param><param name="unit">单位。</param><returns>点云。</returns>
    public static VisionPointCloud FromPoints(IEnumerable<Point3D> points, string unit = "mm")
    {
        if (points == null) throw new ArgumentNullException(nameof(points));
        var list = new List<float>();
        foreach (var p in points) { list.Add((float)p.X); list.Add((float)p.Y); list.Add((float)p.Z); }
        return Adopt(list.ToArray(), unit: unit);
    }

    // 同一程序集内的显示代码（渲染器）直接只读使用内部数组，避免整份复制；外部引擎用 AcquireData 借用。
    internal float[] RawPositions => _positions;
    internal float[]? RawIntensities => _intensities;
    internal byte[]? RawColors => _colors;
    internal float[]? RawNormals => _normals;

    /// <summary>点数（含无效点）。</summary>
    public int Count { get; }
    /// <summary>有序点云宽度；无序为 0。</summary>
    public int Width { get; }
    /// <summary>有序点云高度；无序为 0。</summary>
    public int Height { get; }
    /// <summary>是否为有序点云。</summary>
    public bool IsOrganized => Width > 0;
    /// <summary>坐标单位。</summary>
    public string Unit { get; }
    /// <summary>是否带强度。</summary>
    public bool HasIntensities => _intensities != null;
    /// <summary>是否带法向。</summary>
    public bool HasNormals => _normals != null;
    /// <summary>是否带颜色。</summary>
    public bool HasColors => _colors != null;

    /// <summary>第 index 个点。</summary><param name="index">点索引。</param><returns>点，无效点各分量为 NaN。</returns>
    public Point3D this[int index]
    {
        get { Check(index); int i = index * 3; return new Point3D(_positions[i], _positions[i + 1], _positions[i + 2]); }
    }

    /// <summary>有序点云第 row 行第 column 列的点。</summary><param name="column">列。</param><param name="row">行。</param><returns>点。</returns>
    public Point3D At(int column, int row)
    {
        if (!IsOrganized) throw new InvalidOperationException("无序点云没有行列。");
        if ((uint)column >= (uint)Width || (uint)row >= (uint)Height) throw new ArgumentOutOfRangeException(nameof(column));
        return this[row * Width + column];
    }

    /// <summary>第 index 个点的坐标是否都为有限值。</summary><param name="index">点索引。</param><returns>是否有效。</returns>
    public bool IsValid(int index) { Check(index); int i = index * 3; return Finite(_positions[i]) && Finite(_positions[i + 1]) && Finite(_positions[i + 2]); }

    /// <summary>强度；没有强度时抛出。</summary><param name="index">点索引。</param><returns>强度。</returns>
    public float GetIntensity(int index) { Check(index); return (_intensities ?? throw new InvalidOperationException("点云没有强度。"))[index]; }

    /// <summary>法向；没有法向时抛出。</summary><param name="index">点索引。</param><returns>法向。</returns>
    public Point3D GetNormal(int index) { Check(index); var n = _normals ?? throw new InvalidOperationException("点云没有法向。"); int i = index * 3; return new Point3D(n[i], n[i + 1], n[i + 2]); }

    /// <summary>颜色 (R,G,B)；没有颜色时抛出。</summary><param name="index">点索引。</param><returns>颜色。</returns>
    public (byte R, byte G, byte B) GetColor(int index) { Check(index); var c = _colors ?? throw new InvalidOperationException("点云没有颜色。"); int i = index * 3; return (c[i], c[i + 1], c[i + 2]); }

    /// <summary>复制坐标（x,y,z 交错）到调用方数组。</summary>
    /// <param name="firstPoint">起始点索引。</param><param name="destination">目标数组。</param><param name="destinationOffset">目标起始下标（float）。</param><param name="pointCount">点数。</param>
    public void CopyPositions(int firstPoint, float[] destination, int destinationOffset, int pointCount)
    {
        if (destination == null) throw new ArgumentNullException(nameof(destination));
        if (firstPoint < 0 || pointCount < 0 || (long)firstPoint + pointCount > Count) throw new ArgumentOutOfRangeException(nameof(pointCount));
        Array.Copy(_positions, firstPoint * 3, destination, destinationOffset, pointCount * 3);
    }

    /// <summary>零拷贝只读借用全部逐点数据，调用方负责 Dispose。</summary><returns>借用。</returns>
    public PointCloudData AcquireData() => new PointCloudData(_positions, _intensities, _normals, _colors, Count);

    /// <summary>复制全部坐标为新数组。</summary><returns>x,y,z 交错的独立副本。</returns>
    public float[] ToPositionArray() => (float[])_positions.Clone();
    /// <summary>复制强度；没有时返回 null。</summary><returns>独立副本。</returns>
    public float[]? ToIntensityArray() => (float[]?)_intensities?.Clone();
    /// <summary>复制法向；没有时返回 null。</summary><returns>独立副本。</returns>
    public float[]? ToNormalArray() => (float[]?)_normals?.Clone();
    /// <summary>复制颜色；没有时返回 null。</summary><returns>独立副本。</returns>
    public byte[]? ToColorArray() => (byte[]?)_colors?.Clone();

    /// <summary>有效点数。</summary>
    public int CountValid()
    {
        var p = _positions; int n = Count;
        var counts = new int[Math.Max(1, Chunks.Count(n))];
        Chunks.For(n, (k, s, e) => { int c = 0; for (long i = s * 3, end = e * 3; i < end; i += 3) if (Finite3(p[i], p[i + 1], p[i + 2])) c++; counts[k] = c; });
        int total = 0; foreach (var c in counts) total += c;
        return total;
    }

    /// <summary>有效点的包围盒；没有有效点时返回 null。</summary><returns>包围盒。</returns>
    public Box3D? GetBounds()
    {
        var p = _positions; int n = Count, chunks = Chunks.Count(n);
        var parts = new double[Math.Max(1, chunks) * 6];
        for (int k = 0; k < chunks; k++) { parts[k * 6] = parts[k * 6 + 1] = parts[k * 6 + 2] = double.MaxValue; parts[k * 6 + 3] = parts[k * 6 + 4] = parts[k * 6 + 5] = double.MinValue; }
        Chunks.For(n, (k, s, e) =>
        {
            float ax = float.MaxValue, ay = float.MaxValue, az = float.MaxValue, bx = float.MinValue, by = float.MinValue, bz = float.MinValue;
            for (long i = s * 3, end = e * 3; i < end; i += 3)
            {
                float x = p[i], y = p[i + 1], z = p[i + 2];
                if (!Finite3(x, y, z)) continue;
                if (x < ax) ax = x; if (x > bx) bx = x;
                if (y < ay) ay = y; if (y > by) by = y;
                if (z < az) az = z; if (z > bz) bz = z;
            }
            if (ax > bx) return;
            int o = k * 6; parts[o] = ax; parts[o + 1] = ay; parts[o + 2] = az; parts[o + 3] = bx; parts[o + 4] = by; parts[o + 5] = bz;
        });
        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
        for (int k = 0; k < chunks; k++)
        {
            int o = k * 6; if (parts[o] > parts[o + 3]) continue;
            minX = Math.Min(minX, parts[o]); minY = Math.Min(minY, parts[o + 1]); minZ = Math.Min(minZ, parts[o + 2]);
            maxX = Math.Max(maxX, parts[o + 3]); maxY = Math.Max(maxY, parts[o + 4]); maxZ = Math.Max(maxZ, parts[o + 5]);
        }
        return minX <= maxX ? new Box3D(new Point3D(minX, minY, minZ), new Point3D(maxX, maxY, maxZ)) : (Box3D?)null;
    }

    /// <summary>按索引取子集，结果为无序点云并保留全部逐点属性。</summary><param name="indices">点索引。</param><returns>新点云。</returns>
    public VisionPointCloud Select(IReadOnlyList<int> indices)
    {
        if (indices == null) throw new ArgumentNullException(nameof(indices));
        int n = indices.Count;
        var p = new float[n * 3]; var it = _intensities == null ? null : new float[n]; var nm = _normals == null ? null : new float[n * 3]; var c = _colors == null ? null : new byte[n * 3];
        for (int k = 0; k < n; k++) Check(indices[k]);
        Chunks.For(n, (_, s, e) =>
        {
            for (int k = (int)s; k < e; k++)
            {
                int i = indices[k];
                p[k * 3] = _positions[i * 3]; p[k * 3 + 1] = _positions[i * 3 + 1]; p[k * 3 + 2] = _positions[i * 3 + 2];
                if (it != null) it[k] = _intensities![i];
                if (nm != null) { nm[k * 3] = _normals![i * 3]; nm[k * 3 + 1] = _normals[i * 3 + 1]; nm[k * 3 + 2] = _normals[i * 3 + 2]; }
                if (c != null) { c[k * 3] = _colors![i * 3]; c[k * 3 + 1] = _colors[i * 3 + 1]; c[k * 3 + 2] = _colors[i * 3 + 2]; }
            }
        });
        return Adopt(p, 0, 0, it, nm, c, Unit);
    }

    /// <summary>去掉无效点，结果为无序点云。</summary><returns>只含有效点的新点云；本身已无无效点且无序时返回自身。</returns>
    public VisionPointCloud RemoveInvalid()
    {
        int valid = CountValid();
        if (valid == Count && !IsOrganized) return this;
        if (valid == Count) return Adopt((float[])_positions.Clone(), 0, 0, (float[]?)_intensities?.Clone(), (float[]?)_normals?.Clone(), (byte[]?)_colors?.Clone(), Unit);
        var positions = _positions;
        return Select(Chunks.Where(Count, i => Finite3(positions[i * 3], positions[i * 3 + 1], positions[i * 3 + 2])));
    }

    /// <summary>对每个点做刚体/仿射变换 p' = R·p + t（3×4 行优先矩阵），法向只乘 R 后单位化。</summary>
    /// <param name="matrix">12 个元素：r00 r01 r02 tx r10 r11 r12 ty r20 r21 r22 tz。</param><returns>新点云，保持有序结构。</returns>
    public VisionPointCloud Transform(IReadOnlyList<double> matrix)
    {
        if (matrix == null || matrix.Count != 12) throw new ArgumentException("变换矩阵必须是 3×4 共 12 个元素。", nameof(matrix));
        var m = new double[12]; for (int i = 0; i < 12; i++) { m[i] = matrix[i]; if (!Finite(m[i])) throw new ArgumentException("变换矩阵必须是有限值。", nameof(matrix)); }
        var p = new float[_positions.Length];
        for (int i = 0; i < p.Length; i += 3)
        {
            double x = _positions[i], y = _positions[i + 1], z = _positions[i + 2];
            p[i] = (float)(m[0] * x + m[1] * y + m[2] * z + m[3]);
            p[i + 1] = (float)(m[4] * x + m[5] * y + m[6] * z + m[7]);
            p[i + 2] = (float)(m[8] * x + m[9] * y + m[10] * z + m[11]);
        }
        float[]? nm = null;
        if (_normals != null)
        {
            nm = new float[_normals.Length];
            for (int i = 0; i < nm.Length; i += 3)
            {
                double x = _normals[i], y = _normals[i + 1], z = _normals[i + 2];
                double a = m[0] * x + m[1] * y + m[2] * z, b = m[4] * x + m[5] * y + m[6] * z, c = m[8] * x + m[9] * y + m[10] * z;
                double l = Math.Sqrt(a * a + b * b + c * c); if (l > 0) { a /= l; b /= l; c /= l; }
                nm[i] = (float)a; nm[i + 1] = (float)b; nm[i + 2] = (float)c;
            }
        }
        return Adopt(p, Width, Height, (float[]?)_intensities?.Clone(), nm, (byte[]?)_colors?.Clone(), Unit);
    }

    private void Check(int index) { if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index)); }
    /// <remarks>有限值减自身为 0，NaN/无穷减自身为 NaN；比 IsNaN+IsInfinity 两次调用快。</remarks>
    internal static bool Finite(double v) => v - v == 0;
    private static bool Finite3(float x, float y, float z) => x - x == 0 && y - y == 0 && z - z == 0;
    private static float[]? Copy(float[]? a) => a == null ? null : (float[])a.Clone();
}
