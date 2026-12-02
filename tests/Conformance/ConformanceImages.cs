using System;
using System.Collections.Generic;
using DP.Vision.Algorithms;

namespace DP.Vision.Conformance;

/// <summary>一致性测试用的合成图像与逐像素读取。</summary>
internal static class ConformanceImages
{
    /// <summary>按函数生成 Gray8 图像。</summary>
    public static IImageSource Gray(int width, int height, Func<int, int, int> value)
    {
        var pixels = new byte[width * height];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++) pixels[y * width + x] = (byte)Math.Max(0, Math.Min(255, value(x, y)));
        return VisionImage.CopyFrom(new ImageInfo(width, height, EPixelLayout.Gray8), pixels);
    }

    /// <summary>固定种子的随机 Gray8 图像。</summary>
    public static IImageSource Random(int width, int height, int seed)
    {
        var random = new System.Random(seed);
        var pixels = new byte[width * height];
        random.NextBytes(pixels);
        return VisionImage.CopyFrom(new ImageInfo(width, height, EPixelLayout.Gray8), pixels);
    }

    /// <summary>按超采样覆盖率渲染的抗锯齿二值形状，inside 用原图像素边界坐标判断。</summary>
    public static IImageSource Shape(int width, int height, int background, int foreground, Func<double, double, bool> inside)
    {
        const int samples = 8;
        return Gray(width, height, (x, y) =>
        {
            int hits = 0;
            for (int sy = 0; sy < samples; sy++)
                for (int sx = 0; sx < samples; sx++)
                    if (inside(x + (sx + .5) / samples, y + (sy + .5) / samples)) hits++;
            return (int)Math.Round(background + (foreground - background) * hits / (double)(samples * samples));
        });
    }

    /// <summary>复制紧凑排列的像素字节。</summary>
    public static byte[] Pixels(IImageSource source)
    {
        var data = new byte[source.Info.ByteLength];
        source.CopyTo(0, data, 0, data.Length);
        return data;
    }

    /// <summary>区域的像素集合，用于按像素集合比较区域。</summary>
    public static HashSet<(int X, int Y)> Set(RegionGeometry region)
    {
        var set = new HashSet<(int X, int Y)>();
        foreach (var run in region.Runs)
            for (int x = run.Start; x < run.EndExclusive; x++) set.Add((x, run.Row));
        return set;
    }

    /// <summary>布尔掩码转区域。</summary>
    public static RegionGeometry Region(bool[] mask, int width, int height)
    {
        var runs = new List<RegionRun>();
        for (int y = 0; y < height; y++)
        {
            int x = 0;
            while (x < width)
            {
                if (!mask[y * width + x]) { x++; continue; }
                int start = x++;
                while (x < width && mask[y * width + x]) x++;
                runs.Add(new RegionRun(y, start, x));
            }
        }

        return new RegionGeometry(runs);
    }

    /// <summary>断言两个区域像素集合相同，失败时报告第一处差异。</summary>
    public static void AssertSameRegion(HashSet<(int X, int Y)> expected, RegionGeometry actual, string context)
    {
        var set = Set(actual);
        foreach (var p in expected)
            if (!set.Contains(p)) throw new Microsoft.VisualStudio.TestTools.UnitTesting.AssertFailedException($"{context}: 缺少像素 ({p.X},{p.Y})，期望面积 {expected.Count}，实际 {set.Count}。");
        foreach (var p in set)
            if (!expected.Contains(p)) throw new Microsoft.VisualStudio.TestTools.UnitTesting.AssertFailedException($"{context}: 多出像素 ({p.X},{p.Y})，期望面积 {expected.Count}，实际 {set.Count}。");
    }
}
