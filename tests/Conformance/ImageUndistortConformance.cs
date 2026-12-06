using System;
using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Conformance;

/// <summary>
/// 去畸变一致性：几何由契约的 <see cref="CameraIntrinsics.UndistortMap"/> 定义，参考值按该映射在像素中心网格上双线性取样。
/// 只检查四个邻点都在图内的像素（±1 灰度级 + 定点量化误差）和离图像超过一个像素的像素（必须是填充灰度）。
/// </summary>
public abstract class ImageUndistortConformance
{
    /// <summary>创建被测引擎。</summary>
    protected abstract IImageUndistorter Create();

    private const int W = 80, H = 60;
    private const byte Border = 9;

    private static CameraIntrinsics Camera() => new CameraIntrinsics(W, H, 70, 72, 41.3, 29.6, k1: -.28, k2: .09, p1: .004, p2: -.003, k3: -.01);

    [TestMethod]
    public void Bilinear_MatchesNeutralMap()
    {
        var engine = Create();
        using var image = ConformanceImages.Gray(W, H, (x, y) => (int)(128 + 90 * Math.Sin(x / 5.0) * Math.Cos(y / 7.0)));
        var pixels = ConformanceImages.Pixels(image);
        var camera = Camera();
        foreach (var scale in new[] { 1.0, .8 })
        {
            using var output = engine.Undistort(image, camera, scale, EImageInterpolation.Bilinear, Border);
            var actual = ConformanceImages.Pixels(output);
            var (xs, ys) = camera.UndistortMap(camera.Rectified(scale));
            int checkedPixels = 0;
            for (int i = 0; i < actual.Length; i++)
            {
                double qx = xs[i] - .5, qy = ys[i] - .5;
                if (qx < -1.01 || qy < -1.01 || qx > W + .01 || qy > H + .01) { Assert.AreEqual(Border, actual[i], $"图外像素 {i}"); continue; }
                if (qx < 0 || qy < 0 || qx > W - 1 || qy > H - 1) continue;
                int x0 = Math.Min((int)qx, W - 2), y0 = Math.Min((int)qy, H - 2);
                double fx = qx - x0, fy = qy - y0;
                int p00 = pixels[y0 * W + x0], p01 = pixels[y0 * W + x0 + 1], p10 = pixels[(y0 + 1) * W + x0], p11 = pixels[(y0 + 1) * W + x0 + 1];
                double expected = (p00 * (1 - fx) + p01 * fx) * (1 - fy) + (p10 * (1 - fx) + p11 * fx) * fy;
                double slope = Math.Max(Math.Abs(p01 - p00), Math.Abs(p11 - p10)) + Math.Max(Math.Abs(p10 - p00), Math.Abs(p11 - p01));
                Assert.IsTrue(Math.Abs(actual[i] - expected) <= 1.5 + slope / 32, $"缩放 {scale} 像素 ({i % W},{i / W}): {actual[i]} vs {expected:F2}");
                checkedPixels++;
            }
            Assert.IsTrue(checkedPixels > W * H / 2);
        }
    }

    [TestMethod]
    public void IdealCamera_IsIdentity()
    {
        var engine = Create();
        using var image = ConformanceImages.Random(W, H, 4);
        using var output = engine.Undistort(image, new CameraIntrinsics(W, H, 100, 100, W / 2.0, H / 2.0), 1, EImageInterpolation.Nearest);
        CollectionAssert.AreEqual(ConformanceImages.Pixels(image), ConformanceImages.Pixels(output));
    }

    [TestMethod]
    public void RejectsSizeMismatch()
    {
        var engine = Create();
        using var image = ConformanceImages.Random(W + 1, H, 1);
        Assert.ThrowsExactly<ArgumentException>(() => engine.Undistort(image, Camera()));
    }
}
