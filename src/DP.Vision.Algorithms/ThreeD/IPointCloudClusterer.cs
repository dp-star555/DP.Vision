using System;
using System.Collections.Generic;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>
/// 欧氏聚类分割：距离不超过容差的点连成一类（传递闭包），按点数从多到少输出，用于把料箱里的零件、台面上的物体、异物分开。
/// 点数少于下限的类计为噪声；多于上限的类丢弃并计数。
/// </summary>
[VisionCapability("3d.cluster", VisionDomains.ThreeD, "聚类分割")]
public interface IPointCloudClusterer
{
    /// <summary>聚类。</summary>
    /// <param name="cloud">点云。</param><param name="options">参数。</param><param name="token">取消。</param><returns>结果。</returns>
    PointCloudClusterResult Cluster(VisionPointCloud cloud, PointCloudClusterOptions options, CancellationToken token = default);
}

/// <summary>聚类参数。</summary>
public sealed class PointCloudClusterOptions
{
    /// <summary>连接距离（世界单位，&gt; 0）。</summary>
    public double Tolerance { get; set; } = 1;
    /// <summary>一类最少点数，默认 10。</summary>
    public int MinPoints { get; set; } = 10;
    /// <summary>一类最多点数，默认不限。</summary>
    public int MaxPoints { get; set; } = int.MaxValue;
    /// <summary>最多输出的类数（按点数从多到少），默认 1000。</summary>
    public int MaxClusters { get; set; } = 1000;

    /// <summary>检查参数。</summary>
    public void Validate()
    {
        if (!(Tolerance > 0) || double.IsInfinity(Tolerance)) throw new ArgumentOutOfRangeException(nameof(Tolerance), "连接距离必须是正数。");
        if (MinPoints < 1) throw new ArgumentOutOfRangeException(nameof(MinPoints));
        if (MaxPoints < MinPoints) throw new ArgumentOutOfRangeException(nameof(MaxPoints), "上限不能小于下限。");
        if (MaxClusters < 1) throw new ArgumentOutOfRangeException(nameof(MaxClusters));
    }
}

/// <summary>有向包围盒：中心、三个单位主轴（按尺寸从大到小）及各轴全长。</summary>
public readonly struct OrientedBox3D
{
    /// <summary>创建。</summary>
    public OrientedBox3D(Point3D center, Point3D axis1, Point3D axis2, Point3D axis3, double size1, double size2, double size3)
    { Center = center; Axis1 = axis1; Axis2 = axis2; Axis3 = axis3; Size1 = size1; Size2 = size2; Size3 = size3; }
    /// <summary>中心。</summary>
    public Point3D Center { get; }
    /// <summary>最长轴方向。</summary>
    public Point3D Axis1 { get; }
    /// <summary>中间轴方向。</summary>
    public Point3D Axis2 { get; }
    /// <summary>最短轴方向（扁平物体即法向）。</summary>
    public Point3D Axis3 { get; }
    /// <summary>沿最长轴全长。</summary>
    public double Size1 { get; }
    /// <summary>沿中间轴全长。</summary>
    public double Size2 { get; }
    /// <summary>沿最短轴全长。</summary>
    public double Size3 { get; }
    /// <summary>以中心为原点、三个主轴为 X/Y/Z 的位姿（右手系）。</summary>
    public Pose3D Pose => Pose3D.FromMatrix(new[] { Axis1.X, Axis2.X, Axis3.X, Axis1.Y, Axis2.Y, Axis3.Y, Axis1.Z, Axis2.Z, Axis3.Z }, Center.X, Center.Y, Center.Z, orthonormalize: true);
}

/// <summary>一个聚类。</summary>
public sealed class PointCloudCluster
{
    private readonly int[] _indices;
    /// <summary>创建。</summary><param name="indices">原点云下标（升序）。</param><param name="centroid">质心。</param><param name="bounds">轴对齐包围盒。</param><param name="box">有向包围盒。</param>
    public PointCloudCluster(int[] indices, Point3D centroid, Box3D bounds, OrientedBox3D box)
    {
        _indices = indices ?? throw new ArgumentNullException(nameof(indices));
        Centroid = centroid; Bounds = bounds; Box = box;
    }
    /// <summary>原点云下标（升序）。</summary>
    public IReadOnlyList<int> Indices => _indices;
    /// <summary>点数。</summary>
    public int Count => _indices.Length;
    /// <summary>质心。</summary>
    public Point3D Centroid { get; }
    /// <summary>轴对齐包围盒。</summary>
    public Box3D Bounds { get; }
    /// <summary>有向包围盒（主成分方向）。</summary>
    public OrientedBox3D Box { get; }
}

/// <summary>聚类结果。</summary>
public sealed class PointCloudClusterResult
{
    /// <summary>创建。</summary>
    public PointCloudClusterResult(IEnumerable<PointCloudCluster> clusters, int validCount, int noiseCount, int oversizedCount, int droppedClusters)
    {
        Clusters = new List<PointCloudCluster>(clusters ?? throw new ArgumentNullException(nameof(clusters))).AsReadOnly();
        ValidCount = validCount; NoiseCount = noiseCount; OversizedCount = oversizedCount; DroppedClusters = droppedClusters;
    }
    /// <summary>各类，按点数从多到少（点数相同按最小下标）。</summary>
    public IReadOnlyList<PointCloudCluster> Clusters { get; }
    /// <summary>有效点数。</summary>
    public int ValidCount { get; }
    /// <summary>落在过小类里的点数。</summary>
    public int NoiseCount { get; }
    /// <summary>落在过大类里的点数。</summary>
    public int OversizedCount { get; }
    /// <summary>超出类数上限而没有输出的类数。</summary>
    public int DroppedClusters { get; }
    /// <summary>说明。</summary>
    public string Summary => FormattableString.Invariant($"{Clusters.Count} 类（有效点 {ValidCount}，噪声 {NoiseCount}，过大 {OversizedCount}，超出上限 {DroppedClusters} 类）");
}
