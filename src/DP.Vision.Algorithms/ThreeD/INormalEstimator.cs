using System;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>
/// 点云法向估计：每个有效点取 k 近邻（可再限半径）做主成分分析，最小特征值方向为法向，并统一朝向视点（默认 +Z，即朝向俯视的传感器）。
/// 输出点云带法向（覆盖原有法向），坐标、强度、颜色、有序结构不变；邻点不足 3 个或邻域共线的点法向为 NaN。
/// </summary>
[VisionCapability("3d.normals", VisionDomains.ThreeD, "法向估计")]
public interface INormalEstimator
{
    /// <summary>估计法向。</summary>
    /// <param name="cloud">点云。</param><param name="options">参数；null 用默认值。</param><param name="token">取消。</param><returns>结果。</returns>
    NormalEstimationResult Estimate(VisionPointCloud cloud, NormalEstimationOptions? options = null, CancellationToken token = default);
}

/// <summary>法向估计参数。</summary>
public sealed class NormalEstimationOptions
{
    /// <summary>近邻数（含自身），3..100，默认 12。</summary>
    public int Neighbors { get; set; } = 12;
    /// <summary>邻域半径上限；0 为不限。</summary>
    public double Radius { get; set; }
    /// <summary>
    /// 有序点云（相机直出、由高度图转来）用图像邻域代替三维 k 近邻，默认 true：取含至少 k 格的最小奇数窗口（k=12 为 5×5）内的有效点，
    /// 比 k-d 树快一个数量级。半径为 0 时自动排除深度跳变：图像偏移 (du, dv) 的邻点距离须 ≤ 3·max(|du|,|dv|)·s（s 为该点到最近有效 4 邻点的距离）。
    /// </summary>
    public bool UseImageNeighbors { get; set; } = true;
    /// <summary>视点；null 时法向朝 +Z。</summary>
    public Point3D? Viewpoint { get; set; }

    /// <summary>检查参数。</summary>
    public void Validate()
    {
        if (Neighbors < 3 || Neighbors > 100) throw new ArgumentOutOfRangeException(nameof(Neighbors), "近邻数必须在 3..100。");
        if (!(Radius >= 0) || double.IsInfinity(Radius)) throw new ArgumentOutOfRangeException(nameof(Radius), "半径必须是非负有限数。");
        if (Viewpoint is Point3D v && !v.IsValid) throw new ArgumentException("视点必须是有限值。", nameof(Viewpoint));
    }
}

/// <summary>法向估计结果。</summary>
public sealed class NormalEstimationResult
{
    /// <summary>创建。</summary><param name="cloud">带法向的点云。</param><param name="estimatedCount">得到法向的点数。</param><param name="meanCurvature">平均曲率（最小特征值占比），平面约 0，各向同性最大 1/3。</param>
    public NormalEstimationResult(VisionPointCloud cloud, int estimatedCount, double meanCurvature)
    {
        Cloud = cloud ?? throw new ArgumentNullException(nameof(cloud));
        EstimatedCount = estimatedCount; MeanCurvature = meanCurvature;
    }
    /// <summary>带法向的点云。</summary>
    public VisionPointCloud Cloud { get; }
    /// <summary>得到法向的点数。</summary>
    public int EstimatedCount { get; }
    /// <summary>平均曲率。</summary>
    public double MeanCurvature { get; }
    /// <summary>说明。</summary>
    public string Summary => FormattableString.Invariant($"法向 {EstimatedCount}/{Cloud.Count} 点，平均曲率 {MeanCurvature:G4}");
}
