using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>鲁棒圆拟合的圆心、半径、内点索引和残差，不拥有图像。</summary>
public sealed class RobustCircleResult : IVisionDisplayFact
{
    /// <summary>创建拟合结果；因为结果类型属于中立契约，任何引擎（托管、OpenCV、HALCON）都可以构造。</summary>
    /// <param name="frameId">来源帧。</param><param name="center">原图像素圆心。</param><param name="radius">原图像素半径。</param>
    /// <param name="indices">内点在输入点序列中的索引，复制保存。</param><param name="rms">原图像素RMS残差。</param>
    public RobustCircleResult(string frameId, PointD center, double radius, int[] indices, double rms)
    { if (frameId == null) throw new ArgumentNullException(nameof(frameId)); if (indices == null) throw new ArgumentNullException(nameof(indices));
      FrameId = frameId; Center = center; Radius = radius; InlierIndices = Array.AsReadOnly((int[])indices.Clone()); RmsError = rms; }
    /// <summary>定位来源；未绑定时为空。</summary>
    public VisionCoordinateSystem? CoordinateSystem { get; private set; }
    /// <summary>带帧和坐标来源的圆心，可直接连接后续几何节点。</summary>
    public VisionPoint MeasuredCenter => new VisionPoint(FrameId, Center, CoordinateSystem);
    /// <summary>圆心的双坐标；未绑定时为空。</summary>
    public LocatedPoint? LocatedCenter => CoordinateSystem?.Locate(Center);
    /// <summary>局部坐标单位半径；未绑定或非相似变换时为空。</summary>
    public double? LocalRadius => CoordinateSystem is null || !CoordinateSystem.IsSimilarity ? (double?)null : Radius / CoordinateSystem.SimilarityScale;
    /// <summary>局部坐标单位RMS；未绑定或非相似变换时为空。</summary>
    public double? LocalRmsError => CoordinateSystem is null || !CoordinateSystem.IsSimilarity ? (double?)null : RmsError / CoordinateSystem.SimilarityScale;
    /// <summary>附加同帧坐标表达。</summary><param name="system">定位。</param><returns>独立结果。</returns>
    public RobustCircleResult InCoordinates(VisionCoordinateSystem system)
    {
        if (system == null) throw new ArgumentNullException(nameof(system));
        if (system.FrameId != FrameId) throw new InvalidOperationException("圆拟合结果与坐标系不是同一帧。");
        var copy = (RobustCircleResult)MemberwiseClone(); copy.CoordinateSystem = system; return copy;
    }
    /// <summary>输入点所属帧。</summary>
    public string FrameId { get; }
    /// <summary>圆心，原图像素边界坐标。</summary>
    public PointD Center { get; }
    /// <summary>半径，原图像素。</summary>
    public double Radius { get; }
    /// <summary>直径，原图像素。</summary>
    public double Diameter => 2 * Radius;
    /// <summary>在输入点序列中的内点索引。</summary>
    public IReadOnlyList<int> InlierIndices { get; }
    /// <summary>内点数。</summary>
    public int InlierCount => InlierIndices.Count;
    /// <summary>内点径向距离RMS，像素。</summary>
    public double RmsError { get; }
    /// <summary>完成状态，不是产品判定。</summary>
    public EAlgorithmStatus Status => EAlgorithmStatus.Completed;
    /// <inheritdoc/>
    public IReadOnlyList<VisionDisplayItem> DisplayItems => new[]
    {
        new VisionDisplayItem(new EllipseGeometry(Center, Radius, Radius), EVisionDisplayRole.Result, FormattableString.Invariant($"R {Radius:F3}")),
        VisionDisplayItem.Point(Center, EVisionDisplayRole.Result)
    };
    /// <inheritdoc/>
    public string Summary => FormattableString.Invariant($"鲁棒圆 圆心({Center.X:F3},{Center.Y:F3}) 半径 {Radius:F3}px；内点 {InlierCount}；RMS {RmsError:F4}px。");
}

/// <summary>确定性、有预算的RANSAC圆拟合能力。</summary>
[VisionCapability("measurement.robust-circle", VisionDomains.Measurement, "鲁棒圆拟合")]
public interface IRobustCircleFitter
{
    /// <summary>三点采样RANSAC后对内点代数拟合并几何细化；拒绝共线、证据不足和不收敛的内点集合。</summary>
    /// <param name="frameId">来源帧。</param><param name="points">原图坐标点，最多8192个。</param>
    /// <param name="distanceThreshold">内点径向距离阈值，像素。</param><param name="iterations">采样次数1..1024，总距离评估不超过400万。</param>
    /// <param name="minimumInliers">最少内点数，至少3。</param><param name="token">取消。</param><returns>完整内点证据。</returns>
    RobustCircleResult Fit(string frameId, IReadOnlyList<PointD> points, double distanceThreshold = .5, int iterations = 256, int minimumInliers = 3, CancellationToken token = default);
}
