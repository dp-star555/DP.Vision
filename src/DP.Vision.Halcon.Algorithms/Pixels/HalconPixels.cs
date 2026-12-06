using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using DP.Vision.Algorithms;
#if HALCON_SDK
using HalconDotNet;
#endif

namespace DP.Vision.Halcon;

/// <summary>
/// HALCON 像素与区域算子的公共换算：中立图像与 HImage、中立游程与 HRegion 之间的转换，以及按中立约定构造结构元素和补边。
/// 坐标换算遵守 docs/CONVENTIONS.md：HALCON 整数坐标是像素中心，游程结束列包含在内。
/// </summary>
internal static class HalconPixels
{
    /// <summary>检查 HALCON 运行环境；未装配 SDK 时抛出 <see cref="PlatformNotSupportedException"/>。</summary>
    internal static void CheckEnvironment() => HalconTemplateNative.CheckEnvironment();

    /// <summary>像素预算，与 OpenCV 引擎一致。</summary>
    internal const long PixelBudget = 16777216;

    /// <summary>按中立约定生成半径 r 的结构元素游程，中心在 (r, r)，全部为非负坐标。</summary>
    internal static List<RegionRun> Kernel(ERegionKernel kernel, int radius)
    {
        var runs = new List<RegionRun>();
        for (int dy = -radius; dy <= radius; dy++)
        {
            int half = kernel switch
            {
                ERegionKernel.Rectangle => radius,
                ERegionKernel.Cross => dy == 0 ? radius : 0,
                _ => radius == 0 ? 0 : (int)Math.Round(radius * Math.Sqrt(1 - (double)dy * dy / ((double)radius * radius))),
            };
            runs.Add(new RegionRun(dy + radius, radius - half, radius + half + 1));
        }

        return runs;
    }

    /// <summary>在画布外补边：Reflect101（…c b | a b c … ）或 Replicate（…a a | a b c …）。</summary>
    internal static byte[] Pad(byte[] pixels, int width, int height, int margin, bool reflect101)
    {
        int paddedWidth = width + 2 * margin, paddedHeight = height + 2 * margin;
        var padded = new byte[paddedWidth * paddedHeight];
        for (int y = 0; y < paddedHeight; y++)
        {
            int sy = Source(y - margin, height, reflect101);
            for (int x = 0; x < paddedWidth; x++)
                padded[y * paddedWidth + x] = pixels[sy * width + Source(x - margin, width, reflect101)];
        }

        return padded;
    }

    private static int Source(int i, int length, bool reflect101)
    {
        if (length == 1) return 0;
        while (i < 0 || i >= length)
        {
            if (!reflect101) return i < 0 ? 0 : length - 1;
            i = i < 0 ? -i : 2 * length - 2 - i;
        }

        return i;
    }

    /// <summary>
    /// 填孔：不与画布外部 4 连通的背景像素全部变为前景。纯拓扑运算，按中立定义直接在游程上完成，
    /// 不依赖 HALCON 的 fill_up 邻域设置。
    /// </summary>
    internal static RegionGeometry FillHoles(RegionGeometry region, int width, int height, CancellationToken token)
    {
        var foreground = new bool[width * height];
        foreach (var run in region.Runs)
            for (int x = run.Start; x < run.EndExclusive; x++) foreground[run.Row * width + x] = true;
        var outside = new bool[width * height];
        var stack = new Stack<int>();
        void Seed(int x, int y)
        {
            int i = y * width + x;
            if (!foreground[i] && !outside[i]) { outside[i] = true; stack.Push(i); }
        }
        for (int x = 0; x < width; x++) { Seed(x, 0); Seed(x, height - 1); }
        for (int y = 0; y < height; y++) { Seed(0, y); Seed(width - 1, y); }
        while (stack.Count > 0)
        {
            int i = stack.Pop(), x = i % width, y = i / width;
            if (x > 0) Seed(x - 1, y);
            if (x < width - 1) Seed(x + 1, y);
            if (y > 0) Seed(x, y - 1);
            if (y < height - 1) Seed(x, y + 1);
        }

        var runs = new List<RegionRun>();
        for (int y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            int x = 0;
            while (x < width)
            {
                if (outside[y * width + x]) { x++; continue; }
                int start = x++;
                while (x < width && !outside[y * width + x]) x++;
                runs.Add(new RegionRun(y, start, x));
            }
        }

        return new RegionGeometry(runs);
    }

#if HALCON_SDK
    /// <summary>把 8 位灰度图的矩形范围按行复制为连续字节。</summary>
    internal static unsafe byte[] Gray8(IImageSource source, PixelBounds crop, CancellationToken token)
    {
        var info = source.Info;
        if ((long)info.Width * info.Height > PixelBudget) throw new ArgumentException("Image exceeds the 16M pixel budget.");
        var result = new byte[crop.Width * crop.Height];
        using var lease = source.AcquirePixels();
        byte* pixels = (byte*)lease.Pointer;
        fixed (byte* target = result)
        {
            for (int y = 0; y < crop.Height; y++)
            {
                token.ThrowIfCancellationRequested();
                Buffer.MemoryCopy(pixels + (long)(crop.Y + y) * lease.Stride + crop.X, target + (long)y * crop.Width, crop.Width, crop.Width);
            }
        }

        return result;
    }

    /// <summary>从连续字节创建 HImage（HALCON 内部复制一次）。</summary>
    internal static HImage Image(byte[] pixels, int width, int height) => HalconTemplateNative.Image(pixels, width, height);

    /// <summary>把单通道 byte 图像复制进缓冲池里的新中立图像。</summary>
    internal static unsafe IImageSource Publish(HImage image, CancellationToken token)
    {
        var pointer = image.GetImagePointer1(out string type, out int width, out int height);
        if (type != "byte") throw new InvalidOperationException("HALCON returned a " + type + " image where byte was expected.");
        var info = new ImageInfo(width, height, EPixelLayout.Gray8);
        using var writer = VisionImage.CreateWriter(info, clear: false);
        byte* source = (byte*)pointer, target = (byte*)writer.Pointer;
        for (int y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            Buffer.MemoryCopy(source + (long)y * width, target + (long)y * writer.Stride, width, width);
        }

        return writer.Publish();
    }

    /// <summary>
    /// Gray8 中立图像直接生成 HALCON 图像对象：从借用的像素指针调用 <c>gen_image1</c>（HALCON 内部只复制一次），
    /// 不经过托管中间数组。
    /// </summary>
    internal static HObject Object(IImageSource source, CancellationToken token)
    {
        var info = source.Info;
        if (info.Layout != EPixelLayout.Gray8) throw new NotSupportedException("HALCON图像对象只接受Gray8。");
        if ((long)info.Width * info.Height > PixelBudget) throw new ArgumentException("Image exceeds the 16M pixel budget.");
        token.ThrowIfCancellationRequested();
        using var lease = source.AcquirePixels();
        if (lease.Stride != info.Width)
        {
            var copy = Gray8(source, new PixelBounds(0, 0, info.Width, info.Height), token);
            using var image = Image(copy, info.Width, info.Height);
            return image.Clone();
        }
        HOperatorSet.GenImage1(out HObject result, "byte", info.Width, info.Height, lease.Pointer);
        return result;
    }

    /// <summary>把单通道 byte 图像对象复制进缓冲池里的新中立图像。</summary>
    internal static unsafe IImageSource Publish(HObject image, CancellationToken token)
    {
        HOperatorSet.GetImagePointer1(image, out HTuple pointer, out HTuple type, out HTuple width, out HTuple height);
        if (type.S != "byte") throw new InvalidOperationException("HALCON returned a " + type.S + " image where byte was expected.");
        int w = width.I, h = height.I;
        var info = new ImageInfo(w, h, EPixelLayout.Gray8);
        using var writer = VisionImage.CreateWriter(info, clear: false);
        byte* source = (byte*)pointer.IP, target = (byte*)writer.Pointer;
        for (int y = 0; y < h; y++)
        {
            token.ThrowIfCancellationRequested();
            Buffer.MemoryCopy(source + (long)y * w, target + (long)y * writer.Stride, w, w);
        }
        return writer.Publish();
    }

    /// <summary>把 byte 图像对象复制成连续字节。</summary>
    internal static byte[] Bytes(HObject image)
    {
        HOperatorSet.GetImagePointer1(image, out HTuple pointer, out HTuple type, out HTuple width, out HTuple height);
        if (type.S != "byte") throw new InvalidOperationException("HALCON returned a " + type.S + " image where byte was expected.");
        var result = new byte[width.I * height.I];
        System.Runtime.InteropServices.Marshal.Copy(pointer.IP, result, 0, result.Length);
        return result;
    }

    /// <summary>把 byte 图像复制成连续字节。</summary>
    internal static unsafe byte[] Bytes(HImage image)
    {
        var pointer = image.GetImagePointer1(out string type, out int width, out int height);
        if (type != "byte") throw new InvalidOperationException("HALCON returned a " + type + " image where byte was expected.");
        var result = new byte[width * height];
        System.Runtime.InteropServices.Marshal.Copy(pointer, result, 0, result.Length);
        return result;
    }

    /// <summary>中立游程转 HRegion。</summary>
    internal static HRegion Region(IEnumerable<RegionRun> runs) => HalconTemplateNative.Region(runs);

    /// <summary>整幅画布矩形，用于把结果裁回画布。</summary>
    internal static HRegion Canvas(int width, int height)
    {
        var canvas = new HRegion();
        canvas.GenRectangle1(0.0, 0.0, height - 1.0, width - 1.0);
        return canvas;
    }

    /// <summary>
    /// HRegion 转中立游程：结束列 +1 变成半开区间，再平移到原图坐标；按行列排序并合并相邻游程，结果与引擎内部的游程拆分方式无关。
    /// </summary>
    internal static RegionGeometry Runs(HRegion region, int offsetX, int offsetY, CancellationToken token)
    {
        region.GetRegionRuns(out HTuple rows, out HTuple begins, out HTuple ends);
        int[] r = rows.Length == 0 ? Array.Empty<int>() : rows.ToIArr(), b = begins.Length == 0 ? Array.Empty<int>() : begins.ToIArr(), e = ends.Length == 0 ? Array.Empty<int>() : ends.ToIArr();
        if (r.Length > 2000000) throw new InvalidOperationException("Region run budget exceeded.");
        var order = Enumerable.Range(0, r.Length).OrderBy(i => r[i]).ThenBy(i => b[i]);
        var runs = new List<RegionRun>(r.Length);
        foreach (int i in order)
        {
            token.ThrowIfCancellationRequested();
            int row = r[i] + offsetY, start = b[i] + offsetX, end = e[i] + 1 + offsetX;
            if (runs.Count > 0 && runs[runs.Count - 1].Row == row && runs[runs.Count - 1].EndExclusive >= start)
            {
                var last = runs[runs.Count - 1];
                runs[runs.Count - 1] = new RegionRun(row, last.Start, Math.Max(last.EndExclusive, end));
                continue;
            }

            runs.Add(new RegionRun(row, start, end));
        }

        return new RegionGeometry(runs);
    }

    /// <summary>
    /// 在临时设置的 HALCON 连通邻域下执行操作。邻域是 HALCON 的进程级系统参数，这里加锁设置并在结束时恢复；
    /// 同一进程里其它直接依赖该参数的 HALCON 调用若与之并发，可能短暂看到被修改的值。
    /// </summary>
    internal static T WithNeighborhood<T>(bool eightConnected, Func<T> action)
    {
        lock (NeighborhoodGate)
        {
            HOperatorSet.GetSystem("neighborhood", out HTuple previous);
            HOperatorSet.SetSystem("neighborhood", eightConnected ? 8 : 4);
            try { return action(); }
            finally { HOperatorSet.SetSystem("neighborhood", previous); }
        }
    }

    private static readonly object NeighborhoodGate = new object();

#else
    /// <summary>未装配 SDK。</summary>
    internal static PlatformNotSupportedException MissingSdk() =>
        new PlatformNotSupportedException("HALCON算子未装配SDK。请以HalconDotNetPath构建引擎，并部署匹配版本的HALCON运行环境和许可。");
#endif
}
