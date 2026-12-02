using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>鲁棒直线拟合的端点、内点索引和残差，不拥有图像。</summary>
public sealed class RobustLineResult : IVisionDisplayFact
{
    /// <summary>创建拟合结果；因为结果类型属于中立契约，任何引擎（托管、OpenCV、HALCON）都可以构造。</summary>
    /// <param name="frameId">来源帧。</param><param name="a">原图像素第一端点。</param><param name="b">原图像素第二端点。</param>
    /// <param name="indices">内点在输入点序列中的索引，复制保存。</param><param name="rms">原图像素RMS残差。</param>
    public RobustLineResult(string frameId, PointD a, PointD b, int[] indices, double rms)
    { if (frameId == null) throw new ArgumentNullException(nameof(frameId)); if (indices == null) throw new ArgumentNullException(nameof(indices));
      FrameId = frameId; A = a; B = b; InlierIndices = Array.AsReadOnly((int[])indices.Clone()); RmsError = rms; }
    /// <summary>定位来源；未绑定时为空。</summary>
    public VisionCoordinateSystem? CoordinateSystem { get; private set; }
    /// <summary>始终保留帧和坐标来源的第一端点。</summary>
    public VisionPoint MeasuredA => new VisionPoint(FrameId, A, CoordinateSystem);
    /// <summary>始终保留帧和坐标来源的第二端点。</summary>
    public VisionPoint MeasuredB => new VisionPoint(FrameId, B, CoordinateSystem);
    /// <summary>带来源的拟合直线，可直接连接后续距离节点。</summary>
    public VisionLine MeasuredLine => new VisionLine(MeasuredA, MeasuredB);
    /// <summary>A端的双坐标。</summary>
    public LocatedPoint? LocatedA => CoordinateSystem?.Locate(A);
    /// <summary>B端的双坐标。</summary>
    public LocatedPoint? LocatedB => CoordinateSystem?.Locate(B);
    /// <summary>局部坐标单位RMS；未绑定时为空。</summary>
    public double? LocalRmsError => CoordinateSystem is null || !CoordinateSystem.IsSimilarity ? (double?)null : RmsError / CoordinateSystem.SimilarityScale;
    /// <summary>附加同帧坐标表达。</summary><param name="system">定位。</param><returns>独立结果。</returns>
    public RobustLineResult InCoordinates(VisionCoordinateSystem system)
    {
        if (system == null) throw new ArgumentNullException(nameof(system));
        if (system.FrameId != FrameId) throw new InvalidOperationException("Result coordinate frame mismatch.");
        var copy = (RobustLineResult)MemberwiseClone(); copy.CoordinateSystem = system; return copy;
    }
    /// <summary>输入点所属帧。</summary>
    public string FrameId { get; }
    /// <summary>内点投影最小端。</summary>
    public PointD A { get; }
    /// <summary>内点投影最大端。</summary>
    public PointD B { get; }
    /// <summary>在输入点序列中的内点索引。</summary>
    public IReadOnlyList<int> InlierIndices { get; }
    /// <summary>内点数。</summary>
    public int InlierCount => InlierIndices.Count;
    /// <summary>内点正交距离RMS，像素。</summary>
    public double RmsError { get; }
    /// <summary>完成状态，不是产品判定。</summary>
    public EAlgorithmStatus Status => EAlgorithmStatus.Completed;
    /// <inheritdoc/>
    public string Summary => FormattableString.Invariant($"鲁棒直线内点 {InlierCount}；RMS {RmsError:F4}px。");
    /// <inheritdoc/>
    public IReadOnlyList<VisionDisplayItem> DisplayItems => new[] { VisionDisplayItem.Segment(A, B, EVisionDisplayRole.Result, FormattableString.Invariant($"RMS {RmsError:F3}")) };
}

/// <summary>确定性、有预算的RANSAC直线拟合能力。</summary>
[VisionCapability("measurement.robust-line", VisionDomains.Measurement, "鲁棒直线拟合")]
public interface IRobustLineFitter
{
    /// <summary>两点采样RANSAC后正交TLS重拟合；拒绝重合、证据不足和不收敛的内点集合。</summary>
    /// <param name="frameId">来源帧。</param><param name="points">原图坐标点，最多8192个。</param>
    /// <param name="distanceThreshold">内点距离阈值，像素。</param><param name="iterations">采样次数1..1024，总距离评估不超过400万。</param>
    /// <param name="minimumInliers">最少内点数，至少3。</param><param name="token">取消。</param><returns>完整内点证据。</returns>
    RobustLineResult Fit(string frameId, IReadOnlyList<PointD> points, double distanceThreshold = .5, int iterations = 256, int minimumInliers = 3, CancellationToken token = default);
}
