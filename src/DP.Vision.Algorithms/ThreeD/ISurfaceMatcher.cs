using System;
using System.Collections.Generic;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>
/// 基于表面的三维匹配：用模型点云（CAD 采样或示教扫描）在场景点云里找出全部实例的 6 自由度位姿（料箱抓取、来料定位）。
/// 模型与场景按相同的采样距离抽稀并带法向；位姿 = 模型 → 场景；得分 = 模型采样点中在场景里找到对应表面（距离与法向都相符）的比例，
/// 单视角扫描只看得到朝向传感器的面，满分约等于可见面积占比（常见 0.25~0.6），最低得分要按它设。
/// 模型法向须朝外（没有法向时实现自行估计并朝外），场景法向朝传感器。
/// 料箱、台面场景应先去掉支撑平面（平面拟合 + 高度阈值/裁剪）：大平面上的点对既拖慢投票，也可能与零件的平底面形成假匹配。
/// </summary>
[VisionCapability("3d.surface-match", VisionDomains.ThreeD, "三维表面匹配")]
public interface ISurfaceMatcher
{
    /// <summary>由模型点云建立模型。</summary>
    /// <param name="model">模型点云（单位与场景一致）。</param><param name="options">参数；null 用默认值。</param><param name="token">取消。</param><returns>模型。</returns>
    SurfaceModel CreateModel(VisionPointCloud model, SurfaceModelOptions? options = null, CancellationToken token = default);

    /// <summary>在场景中查找。</summary>
    /// <param name="model">模型。</param><param name="scene">场景点云。</param><param name="options">参数；null 用默认值。</param><param name="token">取消。</param><returns>按得分降序的匹配。</returns>
    SurfaceMatchResult Find(SurfaceModel model, VisionPointCloud scene, SurfaceMatchOptions? options = null, CancellationToken token = default);
}

/// <summary>建模参数。</summary>
public sealed class SurfaceModelOptions
{
    /// <summary>采样距离相对模型直径的比例，默认 0.03（越小越精细、越慢）。</summary>
    public double SamplingRatio { get; set; } = 0.03;
    /// <summary>检查参数。</summary>
    public void Validate()
    {
        if (!(SamplingRatio >= 0.005 && SamplingRatio <= 0.2)) throw new ArgumentOutOfRangeException(nameof(SamplingRatio), "采样比例必须在 0.005..0.2。");
    }
}

/// <summary>
/// 表面模型（与实现无关）：抽稀后带法向的模型点云、采样距离、直径、包围盒中心。各实现可以在此基础上建立自己的加速结构。
/// </summary>
public sealed class SurfaceModel
{
    /// <summary>创建。</summary>
    /// <param name="sampled">抽稀后的模型点（必须带法向，坐标为模型原坐标系）。</param><param name="samplingDistance">采样距离。</param><param name="diameter">模型直径（包围盒对角线）。</param>
    public SurfaceModel(VisionPointCloud sampled, double samplingDistance, double diameter)
    {
        Sampled = sampled ?? throw new ArgumentNullException(nameof(sampled));
        if (!sampled.HasNormals) throw new ArgumentException("模型点必须带法向。", nameof(sampled));
        if (sampled.Count < 3) throw new ArgumentException("模型点太少。", nameof(sampled));
        if (!(samplingDistance > 0) || !(diameter > samplingDistance)) throw new ArgumentOutOfRangeException(nameof(samplingDistance));
        SamplingDistance = samplingDistance; Diameter = diameter;
    }
    /// <summary>抽稀后带法向的模型点。</summary>
    public VisionPointCloud Sampled { get; }
    /// <summary>采样距离。</summary>
    public double SamplingDistance { get; }
    /// <summary>模型直径。</summary>
    public double Diameter { get; }
    /// <summary>说明。</summary>
    public string Summary => FormattableString.Invariant($"表面模型 {Sampled.Count} 点，采样 {SamplingDistance:G4}，直径 {Diameter:G5}{Sampled.Unit}");
}

/// <summary>匹配参数。</summary>
public sealed class SurfaceMatchOptions
{
    /// <summary>最多返回的实例数，默认 1。</summary>
    public int MaxMatches { get; set; } = 1;
    /// <summary>最低得分（0..1），默认 0.2。</summary>
    public double MinScore { get; set; } = 0.2;
    /// <summary>场景参考点间隔（每几个采样点取一个参考点），默认 5；越小越可靠、越慢。</summary>
    public int ReferenceStep { get; set; } = 5;
    /// <summary>是否用 ICP 精修位姿，默认 true。</summary>
    public bool Refine { get; set; } = true;
    /// <summary>判对应表面的距离（世界单位）；0 为采样距离。</summary>
    public double ScoreDistance { get; set; }
    /// <summary>判对应表面的法向夹角上限（度），默认 30。</summary>
    public double ScoreNormalAngle { get; set; } = 30;

    /// <summary>检查参数。</summary>
    public void Validate()
    {
        if (MaxMatches < 1 || MaxMatches > 1000) throw new ArgumentOutOfRangeException(nameof(MaxMatches));
        if (!(MinScore >= 0 && MinScore <= 1)) throw new ArgumentOutOfRangeException(nameof(MinScore), "最低得分必须在 0..1。");
        if (ReferenceStep < 1 || ReferenceStep > 100) throw new ArgumentOutOfRangeException(nameof(ReferenceStep));
        if (!(ScoreDistance >= 0) || double.IsInfinity(ScoreDistance)) throw new ArgumentOutOfRangeException(nameof(ScoreDistance));
        if (!(ScoreNormalAngle > 0 && ScoreNormalAngle <= 90)) throw new ArgumentOutOfRangeException(nameof(ScoreNormalAngle));
    }
}

/// <summary>一个匹配实例。</summary>
public sealed class SurfaceMatch
{
    /// <summary>创建。</summary><param name="pose">模型 → 场景。</param><param name="score">得分。</param><param name="votes">投票数（粗定位阶段）。</param><param name="rms">精修后对应点距离均方根；未精修为 NaN。</param>
    public SurfaceMatch(Pose3D pose, double score, int votes, double rms) { Pose = pose ?? throw new ArgumentNullException(nameof(pose)); Score = score; Votes = votes; Rms = rms; }
    /// <summary>位姿：模型 → 场景。</summary>
    public Pose3D Pose { get; }
    /// <summary>得分。</summary>
    public double Score { get; }
    /// <summary>投票数。</summary>
    public int Votes { get; }
    /// <summary>精修 RMS。</summary>
    public double Rms { get; }
}

/// <summary>匹配结果。</summary>
public sealed class SurfaceMatchResult
{
    /// <summary>创建。</summary><param name="matches">按得分降序。</param><param name="sceneSampled">场景采样点数。</param>
    public SurfaceMatchResult(IEnumerable<SurfaceMatch> matches, int sceneSampled)
    {
        Matches = new List<SurfaceMatch>(matches ?? throw new ArgumentNullException(nameof(matches))).AsReadOnly(); SceneSampled = sceneSampled;
    }
    /// <summary>匹配，按得分降序。</summary>
    public IReadOnlyList<SurfaceMatch> Matches { get; }
    /// <summary>场景采样点数。</summary>
    public int SceneSampled { get; }
    /// <summary>说明。</summary>
    public string Summary => Matches.Count == 0 ? FormattableString.Invariant($"未找到（场景采样 {SceneSampled} 点）")
        : FormattableString.Invariant($"找到 {Matches.Count} 个，最高得分 {Matches[0].Score:P1}；{Matches[0].Pose}");
}
