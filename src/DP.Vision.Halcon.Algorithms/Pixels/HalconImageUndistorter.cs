using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using DP.Vision.Algorithms;
#if HALCON_SDK
using HalconDotNet;
#endif

namespace DP.Vision.Halcon;

/// <summary>
/// HALCON 图像去畸变（<c>halcon.undistort</c>）。与 OpenCV 实现的差异与处理：
/// <list type="bullet">
/// <item>HALCON 的多项式相机模型方向与契约相反（由畸变点求理想点），不能把契约参数直接交给 <c>gen_radial_distortion_map</c>。
/// 这里用契约自己的映射 <see cref="CameraIntrinsics.UndistortMap"/>（理想 → 畸变，与 OpenCV 相同），换成相对位移向量场，
/// 交给 <c>unwarp_image_vector_field</c> 做双线性重采样，所以两引擎的几何完全一致。</item>
/// <item>坐标：契约是像素边界坐标，HALCON 像素中心为整数，位移 = 采样点 − 0.5 − 输出像素中心（行、列各一张实数图）。</item>
/// <item>取样点在图外的像素：HALCON 结果的定义域会去掉它们，这里按契约填成边界灰度（位置表按参数缓存）。</item>
/// <item>向量场按内参和缩放缓存（最多 2 组，16MP 约 128 MB）。最近邻插值没有对应的向量场算子，按最近像素的位移取整后同样走向量场。</item>
/// </list>
/// </summary>
public sealed class HalconImageUndistorter : IImageUndistorter
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "halcon.undistort";
#if HALCON_SDK
    private readonly object _gate = new object();
    private readonly LinkedList<(string Key, HImage Field, HRegion Outside)> _fields = new LinkedList<(string, HImage, HRegion)>();
#endif

    /// <inheritdoc/>
    public IImageSource Undistort(IImageSource image, CameraIntrinsics camera, double scale = 1, EImageInterpolation interpolation = EImageInterpolation.Bilinear,
        byte border = 0, CancellationToken token = default)
    {
        CameraModelChecks.Undistort(image, camera, scale, interpolation);
        token.ThrowIfCancellationRequested();
#if HALCON_SDK
        HalconMemoryPolicy.Apply();
        using var source = HalconPixels.Object(image, token);
        using var input = new HImage(source);
        lock (_gate)
        {
            var (field, outside) = Field(camera, scale, interpolation, token);
            using var unwarped = input.UnwarpImageVectorField(field);
            using var full = unwarped.FullDomain();
            using var painted = outside.PaintRegion(full, (double)border, "fill");
            token.ThrowIfCancellationRequested();
            return HalconPixels.Publish(painted, token);
        }
#else
        throw HalconPixels.MissingSdk();
#endif
    }

#if HALCON_SDK
    private (HImage Field, HRegion Outside) Field(CameraIntrinsics camera, double scale, EImageInterpolation interpolation, CancellationToken token)
    {
        string key = camera.Key + FormattableString.Invariant($"|{scale:R}|{interpolation}");
        for (var node = _fields.First; node != null; node = node.Next)
            if (node.Value.Key == key) { _fields.Remove(node); _fields.AddFirst(node); return (node.Value.Field, node.Value.Outside); }
        var (xs, ys) = camera.UndistortMap(camera.Rectified(scale), token);
        int w = camera.Width, h = camera.Height;
        var rows = new float[w * h]; var cols = new float[w * h];
        var outside = new List<RegionRun>();
        for (int r = 0; r < h; r++)
        {
            token.ThrowIfCancellationRequested();
            int start = -1;
            for (int c = 0; c <= w; c++)
            {
                bool off = false;
                if (c < w)
                {
                    int i = r * w + c;
                    double x = xs[i] - .5, y = ys[i] - .5;
                    if (interpolation == EImageInterpolation.Nearest) { x = Math.Floor(xs[i]); y = Math.Floor(ys[i]); }
                    off = x < -.5 || y < -.5 || x > w - .5 || y > h - .5;
                    rows[i] = (float)(y - r); cols[i] = (float)(x - c);
                }
                if (off && start < 0) start = c;
                if (!off && start >= 0) { outside.Add(new RegionRun(r, start, c)); start = -1; }
            }
        }
        using var rowImage = Real(rows, w, h); using var colImage = Real(cols, w, h);
        var field = rowImage.RealToVectorField(colImage, "vector_field_relative");
        var region = HalconPixels.Region(outside);
        _fields.AddFirst((key, field, region));
        while (_fields.Count > 2) { var last = _fields.Last!.Value; last.Field.Dispose(); last.Outside.Dispose(); _fields.RemoveLast(); }
        return (field, region);
    }

    private static HImage Real(float[] values, int width, int height)
    {
        var pin = GCHandle.Alloc(values, GCHandleType.Pinned);
        try { var image = new HImage(); image.GenImage1("real", width, height, pin.AddrOfPinnedObject()); return image; }
        finally { pin.Free(); }
    }
#endif
}
