using System;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>
/// 缺陷灰度量：区域内平均灰度，以及与周围背景（外接框四周外扩 ring 像素、去掉区域本身）的平均灰度差。
/// 纯托管、按行读取：每个缺陷只读一次外扩外接框（行拷贝 + 游程求和），与引擎无关，OpenCV/HALCON 来源得到同一结果。
/// </summary>
public static class VisionDefectGray
{
    /// <summary>测量区域的平均灰度与对比度。</summary>
    /// <param name="image">Gray8 原图。</param><param name="region">原图区域。</param>
    /// <param name="ring">背景环宽，像素，1..64。</param><param name="token">取消。</param>
    /// <returns>平均灰度与对比度；背景为空（区域铺满外扩框）时对比度为 NaN。</returns>
    public static (double MeanGray, double Contrast) Measure(IImageSource image, RegionGeometry region, int ring = 3, CancellationToken token = default)
    {
        if (image == null) throw new ArgumentNullException(nameof(image));
        if (region == null) throw new ArgumentNullException(nameof(region));
        if (ring < 1 || ring > 64) throw new ArgumentOutOfRangeException(nameof(ring), "背景环宽必须为1..64。");
        VisionImage.RequireGray8(image, "缺陷灰度测量");
        if (region.AreaPixels == 0) return (double.NaN, double.NaN);
        var info = image.Info; var b = region.Bounds;
        int x0 = Math.Max(0, (int)Math.Floor(b.X) - ring), y0 = Math.Max(0, (int)Math.Floor(b.Y) - ring);
        int x1 = Math.Min(info.Width, (int)Math.Ceiling(b.X + b.Width) + ring), y1 = Math.Min(info.Height, (int)Math.Ceiling(b.Y + b.Height) + ring);
        if (x1 <= x0 || y1 <= y0) return (double.NaN, double.NaN);
        var row = new byte[x1 - x0];
        long boxSum = 0, boxCount = 0, inSum = 0, inCount = 0;
        int runIndex = 0; var runs = region.Runs;
        for (int y = y0; y < y1; y++)
        {
            token.ThrowIfCancellationRequested();
            image.CopyTo(y * info.Stride + x0, row, 0, row.Length);
            long sum = 0; for (int i = 0; i < row.Length; i++) sum += row[i];
            boxSum += sum; boxCount += row.Length;
            while (runIndex < runs.Count && runs[runIndex].Row < y) runIndex++;
            for (int k = runIndex; k < runs.Count && runs[k].Row == y; k++)
            {
                int s = Math.Max(runs[k].Start, x0), e = Math.Min(runs[k].EndExclusive, x1);
                for (int x = s; x < e; x++) inSum += row[x - x0];
                if (e > s) inCount += e - s;
            }
        }
        if (inCount == 0) return (double.NaN, double.NaN);
        double mean = (double)inSum / inCount;
        long backgroundCount = boxCount - inCount;
        double contrast = backgroundCount == 0 ? double.NaN : Math.Abs(mean - (double)(boxSum - inSum) / backgroundCount);
        return (mean, contrast);
    }
}
