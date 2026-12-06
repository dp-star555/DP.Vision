using System;
using System.Collections.Generic;
using System.Threading;
using DP.Vision.Algorithms;
#if HALCON_SDK
using HalconDotNet;
#endif

namespace DP.Vision.Halcon;

/// <summary>
/// HALCON 几何重采样（<c>halcon.transform</c>）。与 OpenCV 实现的差异与处理：
/// <list type="bullet">
/// <item>仿射：HALCON 的 <c>affine_trans_image_size</c> 要“输入→输出”矩阵、(行,列) 顺序、像素中心为整数；
/// 这里把契约的“输出→输入、边界坐标”矩阵先换到中心坐标再求逆并交换行列。结果图的定义域只覆盖能取到样的像素，
/// 定义域外的灰度未定义，所以用 <c>paint_region</c> 把定义域补集填成契约的填充灰度，而不是依赖 HALCON 的默认值。</item>
/// <item>极坐标：<c>polar_trans_image_ext</c> 的首/末列取在起止角上（端点包含），角度逆时针为正；
/// 契约在像素中心取样、顺时针为正，所以传入第 0 列和最后一列中心对应的角度并取负，半径同理。
/// 取样点落在图外的输出像素由本实现按契约填充（位置表按参数缓存）。</item>
/// <item>双线性在输入最外一圈像素中心以外的半像素边带，HALCON 只用图内像素、OpenCV 与填充灰度混合，契约不约束该边带。</item>
/// </list>
/// </summary>
public sealed class HalconImageTransformer : IImageTransformer
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "halcon.transform";
    private readonly object _gate = new object();
    private readonly LinkedList<(string Key, int[] Outside)> _outside = new LinkedList<(string, int[])>();

    /// <inheritdoc/>
    public IImageSource Affine(IImageSource image, ImageAffineTransform outputToInput, int width, int height,
        EImageInterpolation interpolation = EImageInterpolation.Bilinear, byte border = 0, CancellationToken token = default)
    {
        ImageTransformChecks.Affine(image, outputToInput, width, height, interpolation);
        token.ThrowIfCancellationRequested();
#if HALCON_SDK
        HalconMemoryPolicy.Apply();
        var t = outputToInput;
        // 中心坐标下：c_in = A·c_out + t'，t' = t + A·(½,½) − (½,½)；HALCON 需要 c_out = B·c_in + s，B = A⁻¹。
        var centered = new ImageAffineTransform(t.M11, t.M12, t.Tx + (t.M11 + t.M12) * .5 - .5, t.M21, t.M22, t.Ty + (t.M21 + t.M22) * .5 - .5).Inverse();
        var hom = new HTuple(centered.M22, centered.M21, centered.Ty, centered.M12, centered.M11, centered.Tx);
        HObject? input = null, warped = null, domain = null, outside = null, full = null, painted = null;
        try
        {
            input = HalconPixels.Object(image, token);
            HOperatorSet.AffineTransImageSize(input, out warped, hom, interpolation == EImageInterpolation.Nearest ? "nearest_neighbor" : "bilinear", width, height);
            HOperatorSet.GetDomain(warped, out domain);
            HOperatorSet.Complement(domain, out var complement);
            using (complement) HOperatorSet.ClipRegion(complement, out outside, 0, 0, height - 1, width - 1);
            HOperatorSet.FullDomain(warped, out full);
            HOperatorSet.PaintRegion(outside, full, out painted, (double)border, "fill");
            token.ThrowIfCancellationRequested();
            return HalconPixels.Publish(painted, token);
        }
        finally { input?.Dispose(); warped?.Dispose(); domain?.Dispose(); outside?.Dispose(); full?.Dispose(); painted?.Dispose(); }
#else
        throw HalconPixels.MissingSdk();
#endif
    }

    /// <inheritdoc/>
    public IImageSource PolarUnwrap(IImageSource image, ImagePolarUnwrapOptions options, CancellationToken token = default)
    {
        if (image == null) throw new ArgumentNullException(nameof(image));
        if (options == null) throw new ArgumentNullException(nameof(options));
        VisionImage.RequireGray8(image, "极坐标展开");
        if ((long)image.Info.Width * image.Info.Height > HalconPixels.PixelBudget) throw new ArgumentException("输入超过1600万像素预算。");
        token.ThrowIfCancellationRequested();
#if HALCON_SDK
        HalconMemoryPolicy.Apply();
        var o = options;
        double a0 = o.StartAngleRadians + .5 / o.Width * o.AngleExtentRadians, a1 = o.StartAngleRadians + (o.Width - .5) / o.Width * o.AngleExtentRadians;
        double span = o.OuterRadius - o.InnerRadius, r0 = o.InnerRadius + .5 / o.Height * span, r1 = o.InnerRadius + (o.Height - .5) / o.Height * span;
        HObject? input = null, polar = null;
        try
        {
            input = HalconPixels.Object(image, token);
            HOperatorSet.PolarTransImageExt(input, out polar, o.CenterY - .5, o.CenterX - .5, -a0, -a1, r0, r1, o.Width, o.Height,
                o.Interpolation == EImageInterpolation.Nearest ? "nearest_neighbor" : "bilinear");
            HOperatorSet.FullDomain(polar, out var full);
            using (full)
            {
                var bytes = HalconPixels.Bytes(full);
                foreach (int index in Outside(o, image.Info.Width, image.Info.Height)) bytes[index] = o.Border;
                token.ThrowIfCancellationRequested();
                return VisionImage.CopyFrom(new ImageInfo(o.Width, o.Height, EPixelLayout.Gray8), bytes);
            }
        }
        finally { input?.Dispose(); polar?.Dispose(); }
#else
        throw HalconPixels.MissingSdk();
#endif
    }

    // 取样点（像素边界坐标）落在 [0,W)×[0,H) 以外的输出像素下标；按参数与输入尺寸缓存最近 4 组。
    private int[] Outside(ImagePolarUnwrapOptions o, int width, int height)
    {
        string key = FormattableString.Invariant($"{o.CenterX:R}|{o.CenterY:R}|{o.InnerRadius:R}|{o.OuterRadius:R}|{o.StartAngleRadians:R}|{o.AngleExtentRadians:R}|{o.Width}|{o.Height}|{width}|{height}");
        lock (_gate)
        {
            for (var node = _outside.First; node != null; node = node.Next)
                if (node.Value.Key == key) { _outside.Remove(node); _outside.AddFirst(node); return node.Value.Outside; }
            var list = new List<int>();
            for (int r = 0; r < o.Height; r++)
                for (int c = 0; c < o.Width; c++)
                {
                    var p = o.Map(c, r);
                    if (p.X < 0 || p.Y < 0 || p.X >= width || p.Y >= height) list.Add(r * o.Width + c);
                }
            var result = list.ToArray();
            _outside.AddFirst((key, result));
            while (_outside.Count > 4) _outside.RemoveLast();
            return result;
        }
    }
}

/// <summary>
/// HALCON 图像运算（<c>halcon.arithmetic</c>）。相加、相减、相乘直接用 <c>add_image</c>/<c>sub_image</c>/<c>mult_image</c>
/// （公式与契约相同，内部一次遍历并饱和）；差的绝对值在偏置为 0 时用 <c>abs_diff_image</c>，否则先转 real 计算以免先饱和再加偏置；
/// 取小/取大用 <c>min_image</c>/<c>max_image</c> 后按需 <c>scale_image</c>。HALCON 的舍入与 OpenCV 不同，契约允许 ±1。
/// </summary>
public sealed class HalconImageArithmetic : IImageArithmetic
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "halcon.arithmetic";

    /// <inheritdoc/>
    public IImageSource Combine(IImageSource a, IImageSource b, EImageArithmetic operation, double scale = 1, double offset = 0, CancellationToken token = default)
    {
        ImageTransformChecks.Arithmetic(a, b, operation, scale, offset);
        token.ThrowIfCancellationRequested();
#if HALCON_SDK
        HalconMemoryPolicy.Apply();
        var owned = new List<HObject>();
        try
        {
            var left = HalconPixels.Object(a, token); owned.Add(left);
            var right = HalconPixels.Object(b, token); owned.Add(right);
            HObject result;
            switch (operation)
            {
                case EImageArithmetic.Add: HOperatorSet.AddImage(left, right, out result, scale, offset); break;
                case EImageArithmetic.Subtract: HOperatorSet.SubImage(left, right, out result, scale, offset); break;
                case EImageArithmetic.Multiply: HOperatorSet.MultImage(left, right, out result, scale, offset); break;
                case EImageArithmetic.AbsoluteDifference when offset == 0: HOperatorSet.AbsDiffImage(left, right, out result, scale); break;
                case EImageArithmetic.AbsoluteDifference:
                {
                    HOperatorSet.ConvertImageType(left, out var l, "real"); owned.Add(l);
                    HOperatorSet.ConvertImageType(right, out var r, "real"); owned.Add(r);
                    HOperatorSet.SubImage(l, r, out var difference, 1, 0); owned.Add(difference);
                    HOperatorSet.AbsImage(difference, out var absolute); owned.Add(absolute);
                    HOperatorSet.ScaleImage(absolute, out var scaled, scale, offset + .5); owned.Add(scaled);
                    HOperatorSet.ConvertImageType(scaled, out result, "byte");
                    break;
                }
                default:
                {
                    if (operation == EImageArithmetic.Minimum) HOperatorSet.MinImage(left, right, out result);
                    else HOperatorSet.MaxImage(left, right, out result);
                    if (scale != 1 || offset != 0) { owned.Add(result); HOperatorSet.ScaleImage(result, out result, scale, offset); }
                    break;
                }
            }
            owned.Add(result);
            token.ThrowIfCancellationRequested();
            return HalconPixels.Publish(result, token);
        }
        finally { foreach (var o in owned) o.Dispose(); }
#else
        throw HalconPixels.MissingSdk();
#endif
    }
}
