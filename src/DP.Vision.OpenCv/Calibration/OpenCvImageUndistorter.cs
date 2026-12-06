using System;
using System.Collections.Generic;
using System.Threading;
using DP.Vision.Algorithms;
using OpenCvSharp;

namespace DP.Vision.OpenCv;

/// <summary>
/// OpenCV 图像去畸变（<c>opencv.undistort</c>）。设计要点：契约的畸变模型与 OpenCV 相同（k1,k2,p1,p2,k3），只需把主点从像素边界坐标换到 OpenCV 的像素中心坐标（−0.5）；
/// <c>initUndistortRectifyMap</c> 生成 CV_16SC2 定点映射（remap 最快的格式），按内参和缩放缓存（最多 4 组），产线同一相机每帧只剩一次 <c>remap</c>。
/// 双线性按 1/32 像素定点插值，与浮点定义最多差 1 个灰度级。
/// </summary>
public sealed class OpenCvImageUndistorter : IImageUndistorter
{
    private readonly object _gate = new object();
    private readonly LinkedList<(string Key, Mat Map1, Mat Map2)> _maps = new LinkedList<(string, Mat, Mat)>();

    /// <inheritdoc/>
    public IImageSource Undistort(IImageSource image, CameraIntrinsics camera, double scale = 1, EImageInterpolation interpolation = EImageInterpolation.Bilinear,
        byte border = 0, CancellationToken token = default)
    {
        CameraModelChecks.Undistort(image, camera, scale, interpolation);
        token.ThrowIfCancellationRequested();
        using var input = CvPixels.Borrow(image);
        using var output = CvPixels.Output(new ImageInfo(camera.Width, camera.Height, EPixelLayout.Gray8), out var writer);
        lock (_gate)
        {
            var (map1, map2) = Maps(camera, scale);
            Cv2.Remap(input, output, map1, map2, interpolation == EImageInterpolation.Nearest ? InterpolationFlags.Nearest : InterpolationFlags.Linear,
                BorderTypes.Constant, Scalar.All(border));
        }
        token.ThrowIfCancellationRequested();
        return CvPixels.Publish(writer, output);
    }

    private (Mat, Mat) Maps(CameraIntrinsics camera, double scale)
    {
        string key = camera.Key + FormattableString.Invariant($"|{scale:R}");
        for (var node = _maps.First; node != null; node = node.Next)
            if (node.Value.Key == key) { _maps.Remove(node); _maps.AddFirst(node); return (node.Value.Map1, node.Value.Map2); }
        var target = camera.Rectified(scale);
        using var k = Matrix(camera); using var newK = Matrix(target);
        using var distortion = new Mat(1, 5, MatType.CV_64FC1);
        distortion.Set(0, 0, camera.K1); distortion.Set(0, 1, camera.K2); distortion.Set(0, 2, camera.P1); distortion.Set(0, 3, camera.P2); distortion.Set(0, 4, camera.K3);
        var map1 = new Mat(); var map2 = new Mat();
        using var identity = new Mat();
        Cv2.InitUndistortRectifyMap(k, distortion, identity, newK, new Size(camera.Width, camera.Height), MatType.CV_16SC2, map1, map2);
        _maps.AddFirst((key, map1, map2));
        while (_maps.Count > 4) { var last = _maps.Last!.Value; last.Map1.Dispose(); last.Map2.Dispose(); _maps.RemoveLast(); }
        return (map1, map2);
    }

    private static Mat Matrix(CameraIntrinsics c)
    {
        var m = new Mat(3, 3, MatType.CV_64FC1, Scalar.All(0));
        m.Set(0, 0, c.Fx); m.Set(0, 2, c.Cx - .5); m.Set(1, 1, c.Fy); m.Set(1, 2, c.Cy - .5); m.Set(2, 2, 1.0);
        return m;
    }
}
