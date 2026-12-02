using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using DP.Vision.Algorithms;
using OpenCvSharp;

namespace DP.Vision.OpenCv;

/// <summary>
/// OpenCV N 点标定：相似用 estimateAffinePartial2D、仿射用 estimateAffine2D（阈值放到无穷大，使全部点都是内点，
/// 结果即 LM 细化后的最小二乘解），透视用 findHomography 的最小二乘方法。OpenCV 的相似不含镜像，
/// 这里把源 Y 取反再求一次，取残差小者，与契约一致。
/// </summary>
public sealed class OpenCvPointCalibrator : IPointCalibrator
{
    /// <inheritdoc/>
    public PlaneCalibration Calibrate(IReadOnlyList<CalibrationSample> samples, ECalibrationModel model, CancellationToken token = default)
    {
        PlaneCalibration.Validate(samples, model);
        token.ThrowIfCancellationRequested();
        var copy = samples.ToArray();
        var target = copy.Select(s => new Point2d(s.Target.X, s.Target.Y)).ToArray();
        switch (model)
        {
            case ECalibrationModel.Similarity:
            {
                var proper = PlaneCalibration.FromMatrix(model, Affine(copy.Select(s => new Point2d(s.Source.X, s.Source.Y)).ToArray(), target, true), copy);
                var m = Affine(copy.Select(s => new Point2d(s.Source.X, -s.Source.Y)).ToArray(), target, true);
                // 源 Y 取反后求得的矩阵右乘 diag(1, −1, 1)，即第二列取反。
                m[1] = -m[1]; m[4] = -m[4];
                var mirrored = PlaneCalibration.FromMatrix(model, m, copy);
                return mirrored.RmsError < proper.RmsError ? mirrored : proper;
            }
            case ECalibrationModel.Affine:
                return PlaneCalibration.FromMatrix(model, Affine(copy.Select(s => new Point2d(s.Source.X, s.Source.Y)).ToArray(), target, false), copy);
            default:
            {
                using var h = Cv2.FindHomography(copy.Select(s => new Point2d(s.Source.X, s.Source.Y)), target, HomographyMethods.None);
                if (h.Empty()) throw new InvalidOperationException("OpenCV could not solve the projective calibration.");
                var values = new double[9];
                for (int r = 0; r < 3; r++) for (int c = 0; c < 3; c++) values[r * 3 + c] = h.At<double>(r, c);
                return PlaneCalibration.FromMatrix(model, values, copy);
            }
        }
    }

    private static double[] Affine(Point2d[] source, Point2d[] target, bool partial)
    {
        using var from = Mat.FromArray(source);
        using var to = Mat.FromArray(target);
        using var m = partial
            ? Cv2.EstimateAffinePartial2D(from, to, null, RobustEstimationAlgorithms.RANSAC, 1e12, 2000, .99, 100)
            : Cv2.EstimateAffine2D(from, to, null, RobustEstimationAlgorithms.RANSAC, 1e12, 2000, .99, 100);
        if (m.Empty()) throw new InvalidOperationException("OpenCV could not solve the calibration.");
        return new[] { m.At<double>(0, 0), m.At<double>(0, 1), m.At<double>(0, 2), m.At<double>(1, 0), m.At<double>(1, 1), m.At<double>(1, 2), 0, 0, 1 };
    }
}
