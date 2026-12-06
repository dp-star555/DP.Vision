using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using DP.Vision.Algorithms;
using OpenCvSharp;

namespace DP.Vision.OpenCv;

/// <summary>
/// OpenCV 标定板检测（<c>opencv.calibration-target</c>）。设计要点：
/// 棋盘格用 <c>findChessboardCornersSB</c>（扇区法，自带亚像素精度，对模糊与噪声比经典 findChessboardCorners+cornerSubPix 稳健）；
/// 圆点阵用 <c>findCirclesGrid</c>（SimpleBlobDetector 找深色斑点，多阈值质心）。大于约 1.2MP 的图先在缩小图上找，再回原图精化（棋盘格）或按倍数换算（圆点质心）。
/// OpenCV 自带排序方向不固定，结果统一经 <see cref="CalibrationGrid.Canonicalize"/>；坐标由像素中心（OpenCV）换成像素边界（+0.5）。
/// </summary>
public sealed class OpenCvCalibrationTargetDetector : ICalibrationTargetDetector
{
    /// <inheritdoc/>
    public CalibrationTargetObservation? Detect(IImageSource image, CalibrationTargetSpec spec, CancellationToken token = default)
    {
        CameraCalibrationChecks.Detect(image, spec);
        token.ThrowIfCancellationRequested();
        using var input = CvPixels.Borrow(image);
        var size = new Size(spec.Columns, spec.Rows);
        // 大图先在 INTER_AREA 缩小到约 1.2MP 的图上找（SB 与斑点检测的耗时随像素数增长，5MP 全图约 1.1 s），找不到再用原图。
        int factor = (int)Math.Ceiling(Math.Sqrt((double)image.Info.Width * image.Info.Height / 1.2e6));
        Point2f[]? corners = null;
        if (factor > 1)
        {
            using var small = new Mat();
            Cv2.Resize(input, small, new Size(image.Info.Width / factor, image.Info.Height / factor), 0, 0, InterpolationFlags.Area);
            corners = Find(small, size, spec.Kind);
            if (corners != null)
                for (int i = 0; i < corners.Length; i++) corners[i] = new Point2f((corners[i].X + .5f) * factor - .5f, (corners[i].Y + .5f) * factor - .5f);
        }
        token.ThrowIfCancellationRequested();
        corners ??= Find(input, size, spec.Kind);
        token.ThrowIfCancellationRequested();
        if (corners == null || corners.Length != spec.Count) return null;
        if (spec.Kind == ECalibrationTarget.Chessboard)
        {
            // SB 的亚像素来自扇区拟合，格子小时误差约 0.2~0.5 像素（缩小图上还要乘缩放倍数）；再用 cornerSubPix（梯度正交条件）在原图 1/3 格距窗口内精化。
            double spacing = double.PositiveInfinity;
            for (int i = 0; i + 1 < corners.Length; i++)
                if ((i + 1) % spec.Columns != 0) spacing = Math.Min(spacing, Math.Sqrt(Math.Pow(corners[i + 1].X - corners[i].X, 2) + Math.Pow(corners[i + 1].Y - corners[i].Y, 2)));
            int half = (int)Math.Max(2, Math.Min(25, spacing / 3));
            corners = Cv2.CornerSubPix(input, corners, new Size(half, half), new Size(-1, -1), new TermCriteria(CriteriaTypes.Count | CriteriaTypes.Eps, 40, .001));
        }
        var points = corners.Select(p => new PointD(p.X + .5, p.Y + .5)).ToArray();
        return new CalibrationTargetObservation(spec, CalibrationGrid.Canonicalize(points, spec.Columns, spec.Rows));
    }

    private static Point2f[]? Find(Mat image, Size size, ECalibrationTarget kind)
    {
        Point2f[] corners;
        bool found;
        if (kind == ECalibrationTarget.Chessboard)
            found = Cv2.FindChessboardCornersSB(image, size, out corners, ChessboardFlags.Accuracy | ChessboardFlags.NormalizeImage);
        else
        {
            // Windows 版 OpenCV 在斑点太少时不返回 false，而是在内部聚类处抛 “samples is empty”；按“找不到”处理。
            try { found = Cv2.FindCirclesGrid(image, size, out corners, FindCirclesGridFlags.SymmetricGrid); }
            catch (OpenCVException) { return null; }
        }
        return found && corners != null && corners.Length == size.Width * size.Height ? corners : null;
    }
}

/// <summary>
/// OpenCV 相机标定（<c>opencv.camera-calibration</c>）：<c>calibrateCamera</c>（Zhang 初值 + LM），畸变模型与契约相同（k1,k2,p1,p2,k3），
/// 契约未选的项用 Fix/Zero 标志固定为 0；主点从像素中心坐标换回像素边界坐标（+0.5）。旋转向量经 Rodrigues 转矩阵。
/// </summary>
public sealed class OpenCvCameraCalibrator : ICameraCalibrator
{
    /// <inheritdoc/>
    public CameraCalibration Calibrate(IReadOnlyList<CalibrationTargetObservation> views, int width, int height,
        ECameraDistortion distortion = ECameraDistortion.Radial, CancellationToken token = default)
    {
        CameraCalibrationChecks.Calibrate(views, width, height, distortion);
        token.ThrowIfCancellationRequested();
        var objects = views.Select(v => Enumerable.Range(0, v.Spec.Count).Select(i => { var o = v.Spec.ObjectPoint(i); return new Point3f((float)o.X, (float)o.Y, 0); }).ToArray()).ToArray();
        var images = views.Select(v => v.ImagePoints.Select(p => new Point2f((float)(p.X - .5), (float)(p.Y - .5))).ToArray()).ToArray();
        var k = new double[3, 3];
        var d = new double[5];
        var flags = distortion switch
        {
            ECameraDistortion.None => CalibrationFlags.FixK1 | CalibrationFlags.FixK2 | CalibrationFlags.FixK3 | CalibrationFlags.ZeroTangentDist,
            ECameraDistortion.Radial => CalibrationFlags.FixK3 | CalibrationFlags.ZeroTangentDist,
            ECameraDistortion.RadialTangential => CalibrationFlags.FixK3,
            _ => CalibrationFlags.None
        };
        Cv2.CalibrateCamera(objects, images, new Size(width, height), k, d, out var rvecs, out var tvecs, flags,
            new TermCriteria(CriteriaTypes.Count | CriteriaTypes.Eps, 100, 1e-12));
        token.ThrowIfCancellationRequested();
        var camera = new CameraIntrinsics(width, height, k[0, 0], k[1, 1], k[0, 2] + .5, k[1, 2] + .5, d[0], d[1], d[2], d[3], d[4]);
        var poses = new CameraPose[views.Count];
        for (int v = 0; v < poses.Length; v++)
        {
            Cv2.Rodrigues(new[] { rvecs[v].Item0, rvecs[v].Item1, rvecs[v].Item2 }, out var r, out _);
            poses[v] = new CameraPose(new[] { r[0, 0], r[0, 1], r[0, 2], r[1, 0], r[1, 1], r[1, 2], r[2, 0], r[2, 1], r[2, 2] }, tvecs[v].Item0, tvecs[v].Item1, tvecs[v].Item2);
        }
        return CameraCalibration.Create(camera, poses, views);
    }
}
