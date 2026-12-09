using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>手眼标定的安装方式。</summary>
public enum EHandEyeSetup
{
    /// <summary>眼在手上：相机装在机器人末端，标定物固定在工作台上。</summary>
    [Description("眼在手上")] EyeInHand,
    /// <summary>眼在手外：相机固定，标定物装在机器人末端。</summary>
    [Description("眼在手外")] EyeToHand
}

/// <summary>
/// 一组手眼标定数据：同一时刻的机器人位姿与相机看到的标定物位姿。
/// 机器人位姿 = 工具（法兰/TCP）在基座坐标系中的位姿；标定物位姿 = 标定物在相机坐标系中的位姿
/// （2D 相机来自标定板位姿 <see cref="CameraPose.ToPose3D"/>，3D 相机来自表面匹配、球心拟合等）。
/// 机器人控制器给出的欧拉角先按其约定换成 <see cref="Pose3D"/>（<see cref="Pose3D.FromEuler"/> 的 <see cref="EEulerOrder"/>），约定错了标定残差会明显变大。
/// </summary>
public sealed class HandEyeSample
{
    /// <summary>创建。</summary>
    /// <param name="robotPose">工具在基座中的位姿。</param><param name="objectInCamera">标定物在相机中的位姿。</param>
    public HandEyeSample(Pose3D robotPose, Pose3D objectInCamera)
    {
        RobotPose = robotPose ?? throw new ArgumentNullException(nameof(robotPose));
        ObjectInCamera = objectInCamera ?? throw new ArgumentNullException(nameof(objectInCamera));
    }
    /// <summary>工具在基座中的位姿。</summary>
    public Pose3D RobotPose { get; }
    /// <summary>标定物在相机中的位姿。</summary>
    public Pose3D ObjectInCamera { get; }
}

/// <summary>手眼标定参数。</summary>
public sealed class HandEyeOptions
{
    /// <summary>安装方式。</summary>
    public EHandEyeSetup Setup { get; set; } = EHandEyeSetup.EyeInHand;
    /// <summary>
    /// 标定物尺寸（世界单位）：最终优化以标定物上相距这么远的点的位置误差为准，同时平衡旋转和平移。
    /// 0 为自动（相机到标定物距离的 1/5）。
    /// </summary>
    public double ObjectSize { get; set; }
    /// <summary>闭式解之后做整体非线性优化（推荐），默认开。</summary>
    public bool Refine { get; set; } = true;
    /// <summary>优化最多迭代次数，默认 100。</summary>
    public int MaxIterations { get; set; } = 100;

    /// <summary>检查参数。</summary>
    public void Validate()
    {
        if (!Enum.IsDefined(typeof(EHandEyeSetup), Setup)) throw new ArgumentOutOfRangeException(nameof(Setup));
        if (!(ObjectSize >= 0) || double.IsInfinity(ObjectSize)) throw new ArgumentOutOfRangeException(nameof(ObjectSize), "标定物尺寸不能为负数。");
        if (MaxIterations < 1 || MaxIterations > 10_000) throw new ArgumentOutOfRangeException(nameof(MaxIterations), "最大迭代次数必须在 1..10000。");
    }
}

/// <summary>单组数据的闭环误差：由这组数据推出的标定物位姿与整体结果之差。</summary>
public sealed class HandEyeResidual
{
    /// <summary>创建。</summary>
    public HandEyeResidual(int index, double translationError, double rotationErrorDegrees) { Index = index; TranslationError = translationError; RotationErrorDegrees = rotationErrorDegrees; }
    /// <summary>数据序号（从 0 开始）。</summary>
    [DisplayName("序号")] public int Index { get; }
    /// <summary>平移误差（世界单位）。</summary>
    [DisplayName("平移误差")] public double TranslationError { get; }
    /// <summary>旋转误差（度）。</summary>
    [DisplayName("旋转误差(°)")] public double RotationErrorDegrees { get; }
}

/// <summary>手眼标定结果。</summary>
public sealed class HandEyeResult
{
    /// <summary>创建。</summary>
    public HandEyeResult(EHandEyeSetup setup, Pose3D cameraPose, Pose3D objectPose, IReadOnlyList<HandEyeResidual> residuals, double axisMismatchDegrees)
    {
        Setup = setup;
        CameraPose = cameraPose ?? throw new ArgumentNullException(nameof(cameraPose));
        ObjectPose = objectPose ?? throw new ArgumentNullException(nameof(objectPose));
        Residuals = residuals?.ToArray() ?? throw new ArgumentNullException(nameof(residuals));
        AxisMismatchDegrees = axisMismatchDegrees;
        if (Residuals.Count > 0)
        {
            TranslationRms = Math.Sqrt(Residuals.Average(r => r.TranslationError * r.TranslationError));
            RotationRmsDegrees = Math.Sqrt(Residuals.Average(r => r.RotationErrorDegrees * r.RotationErrorDegrees));
            MaxTranslationError = Residuals.Max(r => r.TranslationError);
            MaxRotationErrorDegrees = Residuals.Max(r => r.RotationErrorDegrees);
        }
    }

    /// <summary>安装方式。</summary>
    public EHandEyeSetup Setup { get; }
    /// <summary>相机位姿：眼在手上为相机在工具坐标系中的位姿；眼在手外为相机在基座坐标系中的位姿。</summary>
    public Pose3D CameraPose { get; }
    /// <summary>标定物位姿：眼在手上为标定物在基座中的位姿；眼在手外为标定物在工具中的位姿。</summary>
    public Pose3D ObjectPose { get; }
    /// <summary>每组数据的闭环误差，用来找出拍错或位姿录错的组。</summary>
    public IReadOnlyList<HandEyeResidual> Residuals { get; }
    /// <summary>平移误差均方根。</summary>
    public double TranslationRms { get; }
    /// <summary>旋转误差均方根（度）。</summary>
    public double RotationRmsDegrees { get; }
    /// <summary>最大平移误差。</summary>
    public double MaxTranslationError { get; }
    /// <summary>最大旋转误差（度）。</summary>
    public double MaxRotationErrorDegrees { get; }
    /// <summary>
    /// 相对运动的转角一致性（度，各组之间机器人转角与相机看到的转角之差的中位数）。
    /// 刚体运动下两者必然相等；明显不为 0 说明机器人欧拉角约定、单位（度/弧度）或位姿方向（正/逆）录错了。
    /// </summary>
    public double AxisMismatchDegrees { get; }

    /// <summary>把相机测得的位姿换到机器人基座坐标系。</summary>
    /// <param name="inCamera">相机坐标系中的位姿（例如匹配到的工件）。</param>
    /// <param name="robotPose">拍照时的机器人位姿（工具在基座中）；眼在手外时不用，可为 null。</param>
    /// <returns>基座坐标系中的位姿。</returns>
    public Pose3D ToBase(Pose3D inCamera, Pose3D? robotPose = null)
    {
        if (inCamera == null) throw new ArgumentNullException(nameof(inCamera));
        if (Setup == EHandEyeSetup.EyeToHand) return CameraPose * inCamera;
        if (robotPose == null) throw new ArgumentNullException(nameof(robotPose), "眼在手上需要拍照时的机器人位姿。");
        return robotPose * CameraPose * inCamera;
    }

    /// <summary>把相机测得的点换到机器人基座坐标系。</summary>
    /// <param name="inCamera">相机坐标系中的点。</param><param name="robotPose">拍照时的机器人位姿；眼在手外时不用。</param>
    /// <returns>基座坐标系中的点。</returns>
    public Point3D ToBase(Point3D inCamera, Pose3D? robotPose = null) => ToBase(Pose3D.FromTranslation(inCamera.X, inCamera.Y, inCamera.Z), robotPose).Translation;

    /// <summary>一行摘要。</summary>
    public string Summary => string.Format(CultureInfo.InvariantCulture, "{0} 组，平移 RMS {1:G4}（最大 {2:G4}），旋转 RMS {3:G4}°（最大 {4:G4}°）{5}；相机 {6}",
        Residuals.Count, TranslationRms, MaxTranslationError, RotationRmsDegrees, MaxRotationErrorDegrees,
        AxisMismatchDegrees > .5 || RotationRmsDegrees > 1
            ? string.Format(CultureInfo.InvariantCulture, "；转角不一致 {0:G3}°，误差过大，检查机器人位姿约定（欧拉角顺序、度/弧度、位姿是否取逆）", AxisMismatchDegrees) : "", CameraPose);
}

/// <summary>
/// 手眼标定：由多组（机器人位姿，标定物在相机中的位姿）求相机与机器人的相对位姿，同时得到标定物位姿。
/// 机器人在各组之间要绕至少两个不平行的轴转动（建议 10–20 组、转角 10°–30°）；只绕一个轴转（例如 4 轴 SCARA）时手眼问题不可解，
/// 平面场景请用 N 点标定（<see cref="IPointCalibrator"/>），三维点对用 <see cref="RigidTransform"/>。
/// </summary>
[VisionCapability("calibration.hand-eye", VisionDomains.Calibration, "手眼标定")]
public interface IHandEyeCalibrator
{
    /// <summary>标定。</summary>
    /// <param name="samples">至少 3 组。</param><param name="options">参数。</param><param name="token">取消。</param>
    HandEyeResult Calibrate(IReadOnlyList<HandEyeSample> samples, HandEyeOptions options, CancellationToken token = default);
}

/// <summary>
/// 手眼标定结果的文本存取（产线配置保存）：安装方式 + 相机位姿 3×4 矩阵 12 个数（行优先，R 与 t 交错：r00 r01 r02 tx r10 … tz），空格分隔，不变区域格式。
/// 只保存使用时需要的相机位姿；标定物位姿只在标定时有用。
/// </summary>
public static class HandEyeCalibrationText
{
    /// <summary>格式化。</summary>
    public static string Format(EHandEyeSetup setup, Pose3D cameraPose)
    {
        if (cameraPose == null) throw new ArgumentNullException(nameof(cameraPose));
        if (!Enum.IsDefined(typeof(EHandEyeSetup), setup)) throw new ArgumentOutOfRangeException(nameof(setup));
        return setup + " " + string.Join(" ", cameraPose.ToMatrix().Select(v => v.ToString("R", CultureInfo.InvariantCulture)));
    }

    /// <summary>解析。</summary>
    public static (EHandEyeSetup Setup, Pose3D CameraPose) Parse(string text)
    {
        if (text == null) throw new ArgumentNullException(nameof(text));
        var parts = text.Split(new[] { ' ', '\t', ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 13) throw new FormatException("手眼标定需要安装方式 + 12 个数（3×4 位姿矩阵）。");
        if (!Enum.TryParse(parts[0], ignoreCase: true, out EHandEyeSetup setup) || !Enum.IsDefined(typeof(EHandEyeSetup), setup))
            throw new FormatException($"未知的安装方式：{parts[0]}（EyeInHand 或 EyeToHand）。");
        var values = parts.Skip(1).Select(p => double.Parse(p, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray();
        return (setup, Pose3D.FromMatrix(values, orthonormalize: true));
    }
}
