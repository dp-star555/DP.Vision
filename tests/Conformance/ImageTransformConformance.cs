using System;
using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Conformance;

/// <summary>
/// 几何重采样一致性：用契约定义的逐像素参考（像素边界坐标、输出→输入、像素中心双线性）给出真值。
/// 最近邻、整数平移必须完全相同；任意仿射与极坐标的双线性允许 ±1 灰度级，再加采样位置按 1/32 像素定点量化折算的误差（OpenCV 内部如此）。
/// 只检查两类像素：采样点在输入像素中心网格内部的（四个邻点都在图内），以及采样点离图像超过一个像素的（必须是填充灰度）；
/// 中间的半像素边带契约不约束。
/// </summary>
public abstract class ImageTransformConformance
{
    /// <summary>创建被测引擎。</summary>
    protected abstract IImageTransformer Create();

    private const int W = 61, H = 47;
    private const byte Border = 7;

    private static double Reference(byte[] pixels, double px, double py, EImageInterpolation interpolation, out bool checkable) =>
        Reference(pixels, px, py, interpolation, out checkable, out _);

    /// <summary>参考值；slope 为采样格子里横纵向灰度差之和，用于折算位置定点量化（≤1/32 像素）带来的误差。</summary>
    private static double Reference(byte[] pixels, double px, double py, EImageInterpolation interpolation, out bool checkable, out double slope)
    {
        slope = 0;
        if (interpolation == EImageInterpolation.Nearest)
        {
            int x = (int)Math.Floor(px), y = (int)Math.Floor(py);
            bool inside = x >= 0 && y >= 0 && x < W && y < H;
            double frac = Math.Min(Math.Abs(px - Math.Round(px)), Math.Abs(py - Math.Round(py)));
            checkable = frac > 1e-3; // 恰在像素边界上时两侧都算对
            return inside ? pixels[y * W + x] : Border;
        }
        double qx = px - .5, qy = py - .5;
        if (qx < -1 || qy < -1 || qx > W || qy > H) { checkable = qx < -1.01 || qy < -1.01 || qx > W + .01 || qy > H + .01; return Border; }
        checkable = qx >= 0 && qy >= 0 && qx <= W - 1 && qy <= H - 1;
        if (!checkable) return 0;
        int x0 = Math.Min((int)Math.Floor(qx), W - 2), y0 = Math.Min((int)Math.Floor(qy), H - 2);
        double fx = qx - x0, fy = qy - y0;
        int p00 = pixels[y0 * W + x0], p01 = pixels[y0 * W + x0 + 1], p10 = pixels[(y0 + 1) * W + x0], p11 = pixels[(y0 + 1) * W + x0 + 1];
        slope = Math.Max(Math.Abs(p01 - p00), Math.Abs(p11 - p10)) + Math.Max(Math.Abs(p10 - p00), Math.Abs(p11 - p01));
        double top = pixels[y0 * W + x0] * (1 - fx) + pixels[y0 * W + x0 + 1] * fx;
        double bottom = pixels[(y0 + 1) * W + x0] * (1 - fx) + pixels[(y0 + 1) * W + x0 + 1] * fx;
        return top * (1 - fy) + bottom * fy;
    }

    // 双线性允许：tolerance 个灰度级（舍入）+ 采样位置定点量化 1/32 像素 × 局部灰度差。
    private static double Allowed(double tolerance, double slope) => tolerance == 0 ? .5 : tolerance + .5 + slope / 32;

    private static int CompareAffine(IImageTransformer engine, ImageAffineTransform t, int width, int height, EImageInterpolation interpolation, double tolerance)
    {
        using var input = ConformanceImages.Random(W, H, 11);
        var source = ConformanceImages.Pixels(input);
        using var output = engine.Affine(input, t, width, height, interpolation, Border);
        Assert.AreEqual(width, output.Info.Width); Assert.AreEqual(height, output.Info.Height); Assert.AreEqual(EPixelLayout.Gray8, output.Info.Layout);
        var actual = ConformanceImages.Pixels(output);
        int checkedCount = 0;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                var p = t.Map(new PointD(x + .5, y + .5));
                double expected = Reference(source, p.X, p.Y, interpolation, out bool checkable, out double slope);
                if (!checkable) continue;
                checkedCount++;
                Assert.AreEqual(expected, actual[y * width + x], Allowed(tolerance, slope), $"{interpolation} 输出({x},{y}) 采样({p.X:F3},{p.Y:F3})");
            }
        CollectionAssert.AreEqual(source, ConformanceImages.Pixels(input), "输入图像必须保持不变。");
        return checkedCount;
    }

    /// <summary>恒等映射：两种插值都原样输出。</summary>
    [TestMethod]
    public void Identity_IsExact()
    {
        var identity = new ImageAffineTransform(1, 0, 0, 0, 1, 0);
        Assert.AreEqual(W * H, CompareAffine(Create(), identity, W, H, EImageInterpolation.Nearest, 0));
        Assert.AreEqual(W * H, CompareAffine(Create(), identity, W, H, EImageInterpolation.Bilinear, 0));
    }

    /// <summary>整数平移（输出比输入宽高，含图外区域）：图内完全相同，图外为填充灰度。</summary>
    [TestMethod]
    public void IntegerTranslation_IsExact_AndFillsBorder()
    {
        var shift = new ImageAffineTransform(1, 0, -9, 0, 1, 6);
        CompareAffine(Create(), shift, W + 20, H + 5, EImageInterpolation.Nearest, 0);
        CompareAffine(Create(), shift, W + 20, H + 5, EImageInterpolation.Bilinear, 0);
    }

    /// <summary>摆正：旋转 23°、缩放 0.8，最近邻精确、双线性 ±1。</summary>
    [TestMethod]
    public void Upright_RotationAndScale()
    {
        var t = ImageAffineTransform.Upright(new PointD(31.3, 22.7), 23 * Math.PI / 180, 50, 40, .8);
        Assert.IsTrue(CompareAffine(Create(), t, 50, 40, EImageInterpolation.Nearest, 0) > 1500);
        Assert.IsTrue(CompareAffine(Create(), t, 50, 40, EImageInterpolation.Bilinear, 1) > 1500);
    }

    /// <summary>摆正的方向：输入中朝 30° 方向的亮线，摆正后落在输出中心行上。</summary>
    [TestMethod]
    public void Upright_AlignsDirectionWithOutputX()
    {
        double a = 30 * Math.PI / 180;
        using var input = ConformanceImages.Shape(W, H, 20, 220, (x, y) => Math.Abs(-(x - 30) * Math.Sin(a) + (y - 23) * Math.Cos(a)) < 1.5);
        using var output = Create().Affine(input, ImageAffineTransform.Upright(new PointD(30, 23), a, 31, 15), 31, 15, EImageInterpolation.Bilinear);
        var p = ConformanceImages.Pixels(output);
        for (int x = 5; x < 26; x++) { Assert.IsTrue(p[7 * 31 + x] > 150, $"中心行 x={x}"); Assert.IsTrue(p[2 * 31 + x] < 60, $"偏离行 x={x}"); }
    }

    private void ComparePolar(ImagePolarUnwrapOptions o, double tolerance)
    {
        using var input = ConformanceImages.Random(W, H, 12);
        var source = ConformanceImages.Pixels(input);
        using var output = Create().PolarUnwrap(input, o);
        Assert.AreEqual(o.Width, output.Info.Width); Assert.AreEqual(o.Height, output.Info.Height);
        var actual = ConformanceImages.Pixels(output);
        int count = 0;
        for (int r = 0; r < o.Height; r++)
            for (int c = 0; c < o.Width; c++)
            {
                var p = o.Map(c, r);
                double expected = Reference(source, p.X, p.Y, o.Interpolation, out bool checkable, out double slope);
                if (!checkable) continue;
                count++;
                Assert.AreEqual(expected, actual[r * o.Width + c], Allowed(tolerance, slope), $"{o.Interpolation} 列{c} 行{r}");
            }
        Assert.IsTrue(count > o.Width * o.Height / 3, "可检查的像素太少。");
    }

    /// <summary>整圆与扇环展开（部分落在图外）：与参考一致，图外为填充灰度。</summary>
    [TestMethod]
    public void PolarUnwrap_MatchesReference()
    {
        ComparePolar(new ImagePolarUnwrapOptions(30.2, 23.6, 5, 20, 0, 2 * Math.PI, 90, 12, EImageInterpolation.Bilinear, Border), 1);
        ComparePolar(new ImagePolarUnwrapOptions(30.2, 23.6, 5, 20, 0, 2 * Math.PI, 90, 12, EImageInterpolation.Nearest, Border), 0);
        ComparePolar(new ImagePolarUnwrapOptions(10.4, 40.1, 3, 25, -.7, 2.1, 40, 18, EImageInterpolation.Bilinear, Border), 1);
    }

    /// <summary>角度方向：0° 指向 +X，顺时针为正——输入里朝正下方（90°）的亮线出现在 90° 对应的列。</summary>
    [TestMethod]
    public void PolarUnwrap_AngleIsClockwiseFromX()
    {
        using var input = ConformanceImages.Shape(W, H, 20, 220, (x, y) => Math.Abs(x - 30) < 1.5 && y > 23);
        using var output = Create().PolarUnwrap(input, new ImagePolarUnwrapOptions(30, 23, 4, 20, 0, 2 * Math.PI, 360, 8));
        var p = ConformanceImages.Pixels(output);
        Assert.IsTrue(p[4 * 360 + 90] > 150, "90° 列应为亮线");
        Assert.IsTrue(p[4 * 360 + 270] < 60, "270° 列应为背景");
    }

    /// <summary>参数检查：只接受 Gray8，输入不可被修改。</summary>
    [TestMethod]
    public void RejectsColor()
    {
        var engine = Create(); // 缺 SDK 时在断言外报不确定
        using var color = VisionImage.CopyFrom(new ImageInfo(4, 4, EPixelLayout.Bgr24), new byte[48]);
        Assert.ThrowsExactly<NotSupportedException>(() => engine.Affine(color, new ImageAffineTransform(1, 0, 0, 0, 1, 0), 4, 4));
    }
}

/// <summary>图像运算一致性：契约公式 round(f(a,b)·比例+偏置) 饱和，允许 ±1。</summary>
public abstract class ImageArithmeticConformance
{
    /// <summary>创建被测引擎。</summary>
    protected abstract IImageArithmetic Create();

    /// <summary>六种运算各两组比例/偏置。</summary>
    [TestMethod]
    public void AllOperations_MatchFormula()
    {
        using var a = ConformanceImages.Random(33, 21, 21);
        using var b = ConformanceImages.Random(33, 21, 22);
        var pa = ConformanceImages.Pixels(a); var pb = ConformanceImages.Pixels(b);
        foreach (EImageArithmetic op in Enum.GetValues(typeof(EImageArithmetic)))
            foreach (var (scale, offset) in new[] { (1d, 0d), (op == EImageArithmetic.Multiply ? 1 / 255d : .5, op == EImageArithmetic.Subtract ? 128d : 10d) })
            {
                using var output = Create().Combine(a, b, op, scale, offset);
                var actual = ConformanceImages.Pixels(output);
                for (int i = 0; i < pa.Length; i++)
                {
                    double f = op switch
                    {
                        EImageArithmetic.Add => pa[i] + pb[i],
                        EImageArithmetic.Subtract => pa[i] - pb[i],
                        EImageArithmetic.AbsoluteDifference => Math.Abs(pa[i] - pb[i]),
                        EImageArithmetic.Multiply => pa[i] * pb[i],
                        EImageArithmetic.Minimum => Math.Min(pa[i], pb[i]),
                        _ => Math.Max(pa[i], pb[i])
                    };
                    double expected = Math.Max(0, Math.Min(255, Math.Round(f * scale + offset)));
                    Assert.AreEqual(expected, actual[i], 1.0, $"{op} ×{scale}+{offset} i={i} a={pa[i]} b={pb[i]}");
                }
            }
    }

    /// <summary>尺寸不同拒绝。</summary>
    [TestMethod]
    public void RejectsSizeMismatch()
    {
        using var a = ConformanceImages.Random(5, 5, 1);
        using var b = ConformanceImages.Random(6, 5, 1);
        var engine = Create(); // 缺 SDK 时在断言外报不确定
        Assert.ThrowsExactly<ArgumentException>(() => engine.Combine(a, b, EImageArithmetic.Add));
    }
}
