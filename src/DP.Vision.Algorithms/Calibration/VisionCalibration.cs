using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>
/// 原图像素到一个平面（世界/机械坐标）的映射。对位、坐标映射等只需要“点怎么映射、旋转中心在哪”的使用方依赖它，
/// 不关心背后是仿射、透视还是带镜头畸变。
/// </summary>
public interface IPlaneTransform
{
    /// <summary>原图像素边界坐标映射到目标平面坐标。</summary>
    /// <param name="source">原图像素边界坐标。</param><returns>目标平面坐标。</returns>
    Coordinate2D Transform(Coordinate2D source);

    /// <summary>目标平面中的旋转中心；没有标定旋转中心时为空。</summary>
    Coordinate2D? RotationCenter { get; }
}

/// <summary>
/// 一台相机到一个平面坐标（世界/机械坐标）的完整标定：可选镜头畸变 + 平面 N 点映射（相似/仿射/透视）+ 可选旋转中心。
/// <para>
/// 设计要点：
/// 1. 镜头畸变只作用在点上（像素 → 理想像素），检测仍在原图上做，不需要每帧把整图重采样；
/// 2. 平面映射由 <see cref="IPointCalibrator"/> 的引擎求解（OpenCV/HALCON/托管），去畸变、旋转中心和校验是引擎无关的共享规则；
/// 3. 绑定相机身份与图像尺寸：<see cref="ValidateFrame"/> 拒绝来自别的相机或尺寸不同的图像。
/// </para>
/// </summary>
public sealed class VisionCalibration : IPlaneTransform
{
    private readonly CameraIntrinsics? _ideal;

    private VisionCalibration(PlaneCalibration plane, string worldName, string unit, string cameraId, int imageWidth, int imageHeight,
        CameraIntrinsics? lens, Coordinate2D? rotationCenter)
    {
        Plane = plane; WorldName = worldName; Unit = unit; CameraId = cameraId;
        ImageWidth = imageWidth; ImageHeight = imageHeight; Lens = lens; RotationCenter = rotationCenter;
        _ideal = lens?.WithoutDistortion();
    }

    /// <summary>
    /// 由已求解的平面映射组装标定。<paramref name="plane"/> 的源坐标必须是去畸变后的理想像素（没有镜头参数时就是原图像素）。
    /// </summary>
    /// <param name="plane">平面映射。</param><param name="worldName">目标坐标名称，例如“机械坐标”。</param>
    /// <param name="unit">目标坐标单位，例如 mm。</param><param name="cameraId">相机身份；空表示不检查。</param>
    /// <param name="imageWidth">标定图像宽。</param><param name="imageHeight">标定图像高。</param>
    /// <param name="lens">镜头参数；空表示不做点去畸变。</param><param name="rotationCenter">目标坐标中的旋转中心。</param>
    public static VisionCalibration Create(PlaneCalibration plane, string worldName, string unit, string cameraId,
        int imageWidth, int imageHeight, CameraIntrinsics? lens = null, Coordinate2D? rotationCenter = null)
    {
        if (plane == null) throw new ArgumentNullException(nameof(plane));
        if (string.IsNullOrWhiteSpace(worldName)) throw new ArgumentException("目标坐标名称不能为空。", nameof(worldName));
        if (string.IsNullOrWhiteSpace(unit)) throw new ArgumentException("单位不能为空。", nameof(unit));
        if (imageWidth < 1 || imageHeight < 1) throw new ArgumentOutOfRangeException(nameof(imageWidth), "标定图像尺寸必须为正。");
        if (lens != null && (lens.Width != imageWidth || lens.Height != imageHeight))
            throw new ArgumentException("镜头参数的图像尺寸与标定图像尺寸不同。", nameof(lens));
        return new VisionCalibration(plane, worldName.Trim(), unit.Trim(), (cameraId ?? string.Empty).Trim(), imageWidth, imageHeight,
            lens is { IsIdeal: true } ? null : lens, rotationCenter);
    }

    /// <summary>
    /// 求解标定：先把每个样本的原图像素去畸变，再由引擎拟合平面映射；给了旋转轨迹点（原图像素）时，
    /// 用求得的映射换到目标坐标后拟合旋转中心。
    /// </summary>
    /// <param name="calibrator">平面 N 点标定引擎。</param>
    /// <param name="samples">原图像素 → 目标坐标的样本。</param>
    /// <param name="model">平面映射模型。</param>
    /// <param name="worldName">目标坐标名称。</param><param name="unit">单位。</param><param name="cameraId">相机身份；空表示不检查。</param>
    /// <param name="imageWidth">图像宽。</param><param name="imageHeight">图像高。</param>
    /// <param name="lens">镜头参数；空表示不去畸变。</param>
    /// <param name="rotationSamples">旋转轨迹点（原图像素），至少 3 个；空或空集合表示不标旋转中心。</param>
    /// <param name="token">取消。</param>
    public static VisionCalibration Solve(IPointCalibrator calibrator, IReadOnlyList<CalibrationSample> samples, ECalibrationModel model,
        string worldName, string unit, string cameraId, int imageWidth, int imageHeight, CameraIntrinsics? lens = null,
        IReadOnlyList<Coordinate2D>? rotationSamples = null, CancellationToken token = default)
    {
        if (calibrator == null) throw new ArgumentNullException(nameof(calibrator));
        if (samples == null) throw new ArgumentNullException(nameof(samples));
        var corrector = Create(PlaneCalibration.FromMatrix(ECalibrationModel.Affine, new double[] { 1, 0, 0, 0, 1, 0, 0, 0, 1 }, Array.Empty<CalibrationSample>()),
            worldName, unit, cameraId, imageWidth, imageHeight, lens);
        var corrected = samples.Select(s => s == null ? throw new ArgumentException("标定样本不能为空。", nameof(samples))
            : new CalibrationSample(corrector.Correct(s.Source), s.Target)).ToArray();
        PlaneCalibration.Validate(corrected, model);
        token.ThrowIfCancellationRequested();
        var plane = calibrator.Calibrate(corrected, model, token) ?? throw new InvalidOperationException("标定引擎返回空结果。");
        var calibration = Create(plane, worldName, unit, cameraId, imageWidth, imageHeight, lens);
        if (rotationSamples == null || rotationSamples.Count == 0) return calibration;
        if (rotationSamples.Count < 3) throw new InvalidOperationException("旋转中心至少需要 3 个旋转轨迹点。");
        var center = CalibrationSolver.FitRotationCenter(rotationSamples.Select(calibration.Transform).ToArray(), token);
        return Create(plane, worldName, unit, cameraId, imageWidth, imageHeight, lens, center);
    }

    /// <summary>平面映射（源为去畸变后的理想像素）。</summary>
    public PlaneCalibration Plane { get; }
    /// <summary>映射模型。</summary>
    public ECalibrationModel Model => Plane.Model;
    /// <summary>目标坐标名称。多相机标到同一名称即共用一个世界坐标。</summary>
    public string WorldName { get; }
    /// <summary>目标坐标单位。</summary>
    public string Unit { get; }
    /// <summary>相机身份；空表示不检查。</summary>
    public string CameraId { get; }
    /// <summary>标定图像宽。</summary>
    public int ImageWidth { get; }
    /// <summary>标定图像高。</summary>
    public int ImageHeight { get; }
    /// <summary>镜头参数；空表示不做点去畸变。</summary>
    public CameraIntrinsics? Lens { get; }
    /// <inheritdoc/>
    public Coordinate2D? RotationCenter { get; }
    /// <summary>拟合残差均方根（目标单位）。</summary>
    public double RmsError => Plane.RmsError;
    /// <summary>拟合最大残差（目标单位）。</summary>
    public double MaxError => Plane.MaxError;
    /// <summary>是否能用一个仿射矩阵完整表达（非透视且无镜头畸变），可直接作为本帧坐标系使用。</summary>
    public bool IsAffine => Model != ECalibrationModel.Projective && Lens == null;

    /// <summary>概要。</summary>
    public string Summary => string.Format(CultureInfo.InvariantCulture,
        "{0}标定 → {1}（{2}）；相机 {3}；{4}×{5}；RMS {6:G4}{2}，最大 {7:G4}{2}{8}{9}。",
        ModelName, WorldName, Unit, CameraId.Length == 0 ? "未指定" : CameraId, ImageWidth, ImageHeight, RmsError, MaxError,
        Lens == null ? string.Empty : "；含镜头畸变",
        RotationCenter is { } c ? string.Format(CultureInfo.InvariantCulture, "；旋转中心 ({0:G6}, {1:G6})", c.X, c.Y) : string.Empty);

    private string ModelName => Model switch { ECalibrationModel.Similarity => "相似", ECalibrationModel.Affine => "仿射", _ => "透视" };

    /// <summary>原图像素 → 去畸变的理想像素（同一相机的无畸变版本）；没有镜头参数时原样返回。</summary>
    /// <param name="pixel">原图像素边界坐标。</param><returns>理想像素坐标。</returns>
    public Coordinate2D Correct(Coordinate2D pixel)
    {
        if (Lens == null) return pixel;
        var p = _ideal!.Project(Lens.Normalize(new PointD(pixel.X, pixel.Y)));
        return new Coordinate2D(p.X, p.Y);
    }

    /// <inheritdoc/>
    public Coordinate2D Transform(Coordinate2D source) => Plane.Transform(Correct(source));

    /// <summary>目标坐标反算回原图像素（含镜头畸变），用于在图上画出目标位置。</summary>
    /// <param name="world">目标坐标。</param><returns>原图像素边界坐标。</returns>
    public Coordinate2D ToImage(Coordinate2D world)
    {
        var ideal = Plane.InverseTransform(world);
        if (Lens == null) return ideal;
        var p = Lens.Project(new PointD((ideal.X - Lens.Cx) / Lens.Fx, (ideal.Y - Lens.Cy) / Lens.Fy));
        return new Coordinate2D(p.X, p.Y);
    }

    /// <summary>图像中的点和方向（度，图像中顺时针为正）映射成目标坐标中的位置和方向（度，从 +X 转向 +Y 为正）。</summary>
    public AlignmentPose MapPose(Coordinate2D imagePoint, double imageAngleDegrees) => AlignmentSolver.MapPose(Transform, imagePoint, imageAngleDegrees);

    /// <summary>确认图像来自标定的相机且尺寸相同；相机身份任一方为空时不比较。</summary>
    /// <param name="frame">要映射的图像。</param>
    public void ValidateFrame(ImageFrame frame)
    {
        if (frame == null) throw new ArgumentNullException(nameof(frame));
        if (frame.Image.Info.Width != ImageWidth || frame.Image.Info.Height != ImageHeight)
            throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture,
                "图像尺寸 {0}×{1} 与标定图像 {2}×{3} 不同。", frame.Image.Info.Width, frame.Image.Info.Height, ImageWidth, ImageHeight));
        if (CameraId.Length > 0 && frame.SourceId.Length > 0 && !string.Equals(CameraId, frame.SourceId, StringComparison.Ordinal))
            throw new InvalidOperationException($"图像来自相机 {frame.SourceId}，标定属于相机 {CameraId}。");
    }
}
