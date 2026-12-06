using System;
using System.Collections.Generic;
using System.Threading;
using DP.Vision.Algorithms;
using OpenCvSharp;

namespace DP.Vision.OpenCv;

/// <summary>
/// OpenCV 图像去畸变（<c>opencv.undistort</c>）。设计要点：契约的畸变模型与 OpenCV 相同（k1,k2,p1,p2,k3），只需把主点从像素边界坐标换到 OpenCV 的像素中心坐标（−0.5）；
/// <c>initUndistortRectifyMap</c> 生成 CV_16SC2 定点映射（remap 最快的格式），按内参和缩放缓存（最多 4 组），产线同一相机每帧只剩一次 <c>remap</c>。
/// 双线性按 1/32 像素定点插值，与浮点定义最多差 1 个灰度级。最近邻的取整规则与 OpenCV 定点表不同，改用契约映射生成整数表（见 NearestMap）。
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
            var (map1, map2) = Maps(camera, scale, interpolation, token);
            Cv2.Remap(input, output, map1, map2, interpolation == EImageInterpolation.Nearest ? InterpolationFlags.Nearest : InterpolationFlags.Linear,
                BorderTypes.Constant, Scalar.All(border));
        }
        token.ThrowIfCancellationRequested();
        return CvPixels.Publish(writer, output);
    }

    private (Mat, Mat) Maps(CameraIntrinsics camera, double scale, EImageInterpolation interpolation, CancellationToken token)
    {
        bool nearest = interpolation == EImageInterpolation.Nearest;
        string key = camera.Key + FormattableString.Invariant($"|{scale:R}|{nearest}");
        for (var node = _maps.First; node != null; node = node.Next)
            if (node.Value.Key == key) { _maps.Remove(node); _maps.AddFirst(node); return (node.Value.Map1, node.Value.Map2); }
        var target = camera.Rectified(scale);
        if (nearest) return Add(key, NearestMap(camera, target, token), new Mat());
        using var k = Matrix(camera); using var newK = Matrix(target);
        using var distortion = new Mat(1, 5, MatType.CV_64FC1);
        distortion.Set(0, 0, camera.K1); distortion.Set(0, 1, camera.K2); distortion.Set(0, 2, camera.P1); distortion.Set(0, 3, camera.P2); distortion.Set(0, 4, camera.K3);
        var map1 = new Mat(); var map2 = new Mat();
        using var identity = new Mat();
        Cv2.InitUndistortRectifyMap(k, distortion, identity, newK, new Size(camera.Width, camera.Height), MatType.CV_16SC2, map1, map2);
        return Add(key, map1, map2);
    }

    private (Mat, Mat) Add(string key, Mat map1, Mat map2)
    {
        _maps.AddFirst((key, map1, map2));
        while (_maps.Count > 4) { var last = _maps.Last!.Value; last.Map1.Dispose(); last.Map2.Dispose(); _maps.RemoveLast(); }
        return (map1, map2);
    }

    /// <summary>
    /// 最近邻按契约取“采样点所在的像素”= floor(像素边界坐标)。OpenCV 的定点表在最近邻时取 floor(像素中心坐标)，相差半个像素，
    /// 且不同版本的浮点路径在整数点附近会落到两侧，所以最近邻直接用契约映射生成整数表（只在首次构建，之后同样是一次 remap）。
    /// </summary>
    private static Mat NearestMap(CameraIntrinsics camera, CameraIntrinsics target, CancellationToken token)
    {
        var (xs, ys) = camera.UndistortMap(target, token);
        int w = camera.Width, h = camera.Height;
        var data = new Vec2s[xs.Length];
        for (int i = 0; i < xs.Length; i++)
            data[i] = new Vec2s((short)Math.Max(-1, Math.Min(w, Math.Floor(xs[i]))), (short)Math.Max(-1, Math.Min(h, Math.Floor(ys[i]))));
        var map = new Mat(h, w, MatType.CV_16SC2);
        map.SetArray(data);
        return map;
    }

    private static Mat Matrix(CameraIntrinsics c)
    {
        var m = new Mat(3, 3, MatType.CV_64FC1, Scalar.All(0));
        m.Set(0, 0, c.Fx); m.Set(0, 2, c.Cx - .5); m.Set(1, 1, c.Fy); m.Set(1, 2, c.Cy - .5); m.Set(2, 2, 1.0);
        return m;
    }
}
