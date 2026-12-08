using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>纯数值标定实现，不依赖厂商SDK、UI或工作流；中心化和尺度归一降低大坐标偏移的影响。</summary>
public static class CalibrationSolver
{
    /// <summary>由至少三个非共线观测求解最小二乘仿射；不做离群点删除或精度合格判定。</summary>
    /// <param name="samples">源/目标观测，调用期间不得并发修改。</param>
    /// <param name="rotationSamples">可选目标坐标旋转轨迹；空集合表示未请求，非空至少三点。</param>
    /// <param name="token">协作取消令牌。</param>
    /// <returns>仿射系数、目标坐标RMS及可选旋转中心。</returns>
    public static AffineCalibration SolveAffine(IReadOnlyList<CalibrationSample> samples,
        IReadOnlyList<Coordinate2D>? rotationSamples = null, CancellationToken token = default)
    {
        if (samples == null) throw new ArgumentNullException(nameof(samples));
        token.ThrowIfCancellationRequested();
        var copy = samples.ToArray();
        if (copy.Length < 3 || copy.Any(p => p == null))
            throw new ArgumentException("仿射标定需要至少三个非空观测。", nameof(samples));
        var source = copy.Select(p => p.Source).ToArray();
        var x = FitPlane(source, copy.Select(p => p.Target.X).ToArray(), token);
        var y = FitPlane(source, copy.Select(p => p.Target.Y).ToArray(), token);
        double squaredError = 0;
        foreach (var p in copy)
        {
            token.ThrowIfCancellationRequested();
            double dx = x[0] * p.Source.X + x[1] * p.Source.Y + x[2] - p.Target.X;
            double dy = y[0] * p.Source.X + y[1] * p.Source.Y + y[2] - p.Target.Y;
            squaredError += (dx * dx + dy * dy) / copy.Length;
        }
        Coordinate2D? center = rotationSamples != null && rotationSamples.Count > 0
            ? FitRotationCenter(rotationSamples, token) : (Coordinate2D?)null;
        return new AffineCalibration(x[0], x[1], x[2], y[0], y[1], y[2], Math.Sqrt(squaredError), center);
    }

    /// <summary>拟合圆轨迹的代数最小二乘中心；短弧或噪声仍需调用方依据实测精度验收。</summary>
    /// <param name="samples">目标坐标中的至少三个非共线旋转轨迹点。</param>
    /// <param name="token">协作取消令牌。</param>
    /// <returns>同一目标坐标系中的圆心。</returns>
    public static Coordinate2D FitRotationCenter(IReadOnlyList<Coordinate2D> samples, CancellationToken token = default)
    {
        if (samples == null) throw new ArgumentNullException(nameof(samples));
        if (samples.Count < 3) throw new ArgumentException("旋转中心拟合至少需要三个点。", nameof(samples));
        return GeometryFitting.FitCircleCenter(samples, token);
    }

    private static double[] FitPlane(Coordinate2D[] points, double[] values, CancellationToken token) =>
        GeometryFitting.FitPlane(points, values, token);
}
