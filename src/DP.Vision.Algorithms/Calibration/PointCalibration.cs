using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>N 点标定的映射模型。</summary>
public enum ECalibrationModel
{
    /// <summary>相似：统一缩放、旋转、平移，允许镜像（图像 Y 向下而机械 Y 向上时需要）；至少 2 点。</summary>
    [Description("相似")]
    Similarity = 0,
    /// <summary>仿射：两轴独立缩放与错切；至少 3 个不共线的点。</summary>
    [Description("仿射")]
    Affine = 1,
    /// <summary>透视（单应）：相机与平面不平行时使用；至少 4 个点，其中任意 3 点不共线。</summary>
    [Description("透视")]
    Projective = 2
}

/// <summary>
/// 平面 N 点标定结果：3×3 齐次矩阵把源坐标（通常是原图像素边界坐标）映射到目标坐标（通常是毫米或机械坐标）。
/// 矩阵按行存放，归一化为 H[8] = 1；相似、仿射模型的最后一行恒为 (0, 0, 1)。残差在目标坐标中度量。
/// 结果只陈述拟合事实，精度是否合格由调用方按 <see cref="RmsError"/>、<see cref="MaxError"/> 判断。
/// </summary>
public sealed class PlaneCalibration
{
    private readonly double[] _h;
    private readonly double[] _residuals;

    private PlaneCalibration(ECalibrationModel model, double[] h, double[] residuals)
    {
        Model = model; _h = h; _residuals = residuals;
        Residuals = Array.AsReadOnly(residuals);
        RmsError = residuals.Length == 0 ? 0 : Math.Sqrt(residuals.Sum(r => r * r) / residuals.Length);
        MaxError = residuals.Length == 0 ? 0 : residuals.Max();
    }

    /// <summary>
    /// 由矩阵与标定点生成结果；各引擎只负责求矩阵，归一化、模型检查与残差统一在这里计算，
    /// 保证同一矩阵在任何引擎下得到同一组事实。
    /// </summary>
    /// <param name="model">模型。</param>
    /// <param name="matrix">3×3 行优先矩阵，9 个元素。</param>
    /// <param name="samples">用于计算残差的标定点；可以为空集合（例如从文件加载时）。</param>
    /// <returns>标定结果。</returns>
    public static PlaneCalibration FromMatrix(ECalibrationModel model, IReadOnlyList<double> matrix, IReadOnlyList<CalibrationSample> samples)
    {
        if (!Enum.IsDefined(typeof(ECalibrationModel), model)) throw new ArgumentOutOfRangeException(nameof(model));
        if (matrix == null) throw new ArgumentNullException(nameof(matrix));
        if (samples == null) throw new ArgumentNullException(nameof(samples));
        if (matrix.Count != 9 || matrix.Any(v => double.IsNaN(v) || double.IsInfinity(v))) throw new ArgumentException("Calibration matrix must have 9 finite elements.", nameof(matrix));
        if (Math.Abs(matrix[8]) < 1e-15) throw new InvalidOperationException("Calibration matrix is degenerate.");
        var h = matrix.Select(v => v / matrix[8]).ToArray();
        if (model != ECalibrationModel.Projective && (Math.Abs(h[6]) > 1e-12 || Math.Abs(h[7]) > 1e-12))
            throw new ArgumentException("Similarity and affine calibrations must have last row (0, 0, 1).", nameof(matrix));
        if (model != ECalibrationModel.Projective) { h[6] = 0; h[7] = 0; }
        double determinant = h[0] * (h[4] * h[8] - h[5] * h[7]) - h[1] * (h[3] * h[8] - h[5] * h[6]) + h[2] * (h[3] * h[7] - h[4] * h[6]);
        if (Math.Abs(determinant) < 1e-300 || double.IsNaN(determinant)) throw new InvalidOperationException("Calibration matrix is singular.");
        var calibration = new PlaneCalibration(model, h, Array.Empty<double>());
        var residuals = new double[samples.Count];
        for (int i = 0; i < samples.Count; i++)
        {
            var mapped = calibration.Transform(samples[i].Source);
            double dx = mapped.X - samples[i].Target.X, dy = mapped.Y - samples[i].Target.Y;
            residuals[i] = Math.Sqrt(dx * dx + dy * dy);
        }

        return new PlaneCalibration(model, h, residuals);
    }

    /// <summary>
    /// 检查标定点是否足以求解给定模型：数量不足、非有限值、退化（重合、共线）时抛出 <see cref="InvalidOperationException"/>。
    /// 各引擎在求解前调用，保证同样的输入在任何引擎下得到同样的失败。
    /// </summary>
    /// <param name="samples">标定点。</param><param name="model">模型。</param>
    public static void Validate(IReadOnlyList<CalibrationSample> samples, ECalibrationModel model)
    {
        if (samples == null) throw new ArgumentNullException(nameof(samples));
        if (!Enum.IsDefined(typeof(ECalibrationModel), model)) throw new ArgumentOutOfRangeException(nameof(model));
        if (samples.Any(s => s == null)) throw new ArgumentException("Calibration samples must not contain null.", nameof(samples));
        int minimum = model == ECalibrationModel.Similarity ? 2 : model == ECalibrationModel.Affine ? 3 : 4;
        if (samples.Count < minimum) throw new InvalidOperationException($"{model} calibration needs at least {minimum} samples.");
        foreach (var points in new[] { samples.Select(s => s.Source).ToArray(), samples.Select(s => s.Target).ToArray() })
        {
            double mx = points.Average(p => p.X), my = points.Average(p => p.Y), xx = 0, yy = 0, xy = 0;
            foreach (var p in points) { double x = p.X - mx, y = p.Y - my; xx += x * x; yy += y * y; xy += x * y; }
            double spread = xx + yy;
            if (!(spread > 0) || double.IsInfinity(spread)) throw new InvalidOperationException("Calibration points coincide or are out of numeric range.");
            if (model == ECalibrationModel.Similarity) continue;
            // 最小特征值与总离散度之比：接近 0 表示所有点几乎在一条直线上。
            double minor = (xx + yy - Math.Sqrt((xx - yy) * (xx - yy) + 4 * xy * xy)) / 2;
            if (minor <= 1e-10 * spread) throw new InvalidOperationException("Calibration points are collinear.");
        }

        if (model == ECalibrationModel.Projective)
        {
            var source = samples.Select(s => s.Source).ToArray();
            if (!HasGeneralQuadruple(source)) throw new InvalidOperationException("Projective calibration needs 4 points with no 3 collinear.");
        }
    }

    private static bool HasGeneralQuadruple(Coordinate2D[] p)
    {
        double scale = 0;
        foreach (var a in p) foreach (var b in p) scale = Math.Max(scale, (a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
        double tolerance = 1e-9 * scale;
        bool Collinear(int i, int j, int k) => Math.Abs((p[j].X - p[i].X) * (p[k].Y - p[i].Y) - (p[j].Y - p[i].Y) * (p[k].X - p[i].X)) <= tolerance;
        int n = Math.Min(p.Length, 64);
        for (int a = 0; a < n; a++)
            for (int b = a + 1; b < n; b++)
                for (int c = b + 1; c < n; c++)
                {
                    if (Collinear(a, b, c)) continue;
                    for (int d = c + 1; d < n; d++)
                        if (!Collinear(a, b, d) && !Collinear(a, c, d) && !Collinear(b, c, d)) return true;
                }
        return false;
    }

    /// <summary>映射模型。</summary>
    public ECalibrationModel Model { get; }
    /// <summary>3×3 行优先矩阵的副本，H[8] = 1。</summary>
    public double[] Matrix => (double[])_h.Clone();
    /// <summary>每个标定点在目标坐标中的残差距离，与输入同序。</summary>
    public IReadOnlyList<double> Residuals { get; }
    /// <summary>残差均方根，目标坐标单位。</summary>
    public double RmsError { get; }
    /// <summary>最大残差，目标坐标单位。</summary>
    public double MaxError { get; }
    /// <summary>参与拟合的点数。</summary>
    public int SampleCount => _residuals.Length;

    /// <summary>源坐标映射到目标坐标。</summary>
    /// <param name="source">源坐标。</param><returns>目标坐标。</returns>
    public Coordinate2D Transform(Coordinate2D source)
    {
        double w = _h[6] * source.X + _h[7] * source.Y + _h[8];
        if (Math.Abs(w) < 1e-15) throw new InvalidOperationException("Point maps to infinity.");
        return new Coordinate2D((_h[0] * source.X + _h[1] * source.Y + _h[2]) / w, (_h[3] * source.X + _h[4] * source.Y + _h[5]) / w);
    }

    /// <summary>目标坐标反算回源坐标。</summary>
    /// <param name="target">目标坐标。</param><returns>源坐标。</returns>
    public Coordinate2D InverseTransform(Coordinate2D target)
    {
        var h = _h;
        // 伴随矩阵求逆，齐次坐标下无需除以行列式。
        double a = h[4] * h[8] - h[5] * h[7], b = h[2] * h[7] - h[1] * h[8], c = h[1] * h[5] - h[2] * h[4];
        double d = h[5] * h[6] - h[3] * h[8], e = h[0] * h[8] - h[2] * h[6], f = h[2] * h[3] - h[0] * h[5];
        double g = h[3] * h[7] - h[4] * h[6], k = h[1] * h[6] - h[0] * h[7], l = h[0] * h[4] - h[1] * h[3];
        double w = g * target.X + k * target.Y + l;
        if (Math.Abs(w) < 1e-300) throw new InvalidOperationException("Point maps to infinity.");
        return new Coordinate2D((a * target.X + b * target.Y + c) / w, (d * target.X + e * target.Y + f) / w);
    }
}

/// <summary>
/// 平面 N 点标定：在给定模型下使目标坐标中的残差平方和最小。相似、仿射是线性最小二乘，结果唯一；
/// 透视是非线性最小二乘，引擎可用各自的初值与迭代方法，但残差不应劣于真实映射。
/// 点数不足或退化时抛出 <see cref="InvalidOperationException"/>；不自动剔除离群点。
/// </summary>
[VisionCapability("calibration.points", VisionDomains.Calibration, "N点标定")]
public interface IPointCalibrator
{
    /// <summary>求解标定。</summary>
    /// <param name="samples">源/目标观测对。</param><param name="model">映射模型。</param><param name="token">取消。</param>
    /// <returns>不可变标定结果。</returns>
    PlaneCalibration Calibrate(IReadOnlyList<CalibrationSample> samples, ECalibrationModel model, CancellationToken token = default);
}
