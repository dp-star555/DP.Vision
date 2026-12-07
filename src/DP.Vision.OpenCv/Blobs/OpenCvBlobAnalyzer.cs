using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using DP.Vision.Algorithms;
using OpenCvSharp;

namespace DP.Vision.OpenCv;

/// <summary>固定灰度闭区间阈值及4/8连通域实现；保留原图Region，不填孔、不裁剪、不做形态学修补。</summary>
public sealed class OpenCvBlobAnalyzer : IBlobAnalyzer
{
    /// <inheritdoc/>
    public unsafe BlobAnalysisResult Analyze(ImageFrame frame, PixelBounds bounds, BlobOptions options, CancellationToken token = default, RegionGeometry? regionMask = null)
    {
        if (frame == null) throw new ArgumentNullException(nameof(frame));
        if (options == null) throw new ArgumentNullException(nameof(options));
        if (!bounds.Fits(frame.Image)) throw new ArgumentOutOfRangeException(nameof(bounds));
        VisionImage.RequireGray8(frame.Image, "连通域分析");
        token.ThrowIfCancellationRequested();
        InspectionMask.Validate(regionMask, frame.Image);
        using var gray = CvPixels.Gray(frame.Image);
        using var roi = new Mat(gray, CvPixels.Rect(bounds));
        using var mask = new Mat();
        Cv2.InRange(roi, new Scalar(options.MinimumGray), new Scalar(options.MaximumGray), mask);
        if (regionMask != null)
        {
            // 掩码直接按行段写入（不为每个行段创建子矩阵），再与灰度区间求交。
            using var allowed = new Mat(bounds.Height, bounds.Width, MatType.CV_8UC1, Scalar.All(0));
            CvPixels.FillRuns(allowed, regionMask.Runs, bounds.X, bounds.Y, 255, token);
            Cv2.BitwiseAnd(mask, allowed, mask);
        }
        using var labels = new Mat();
        token.ThrowIfCancellationRequested();
        // 只要标签图：带统计的版本还要算外接框和双精度质心，整图约慢 3～4 倍；面积由下面的行段扫描得到。
        int count = Cv2.ConnectedComponents(mask, labels,
            options.EightConnected ? PixelConnectivity.Connectivity8 : PixelConnectivity.Connectivity4, MatType.CV_32S);
        var area = new long[count];
        ScanRuns(labels, bounds.Width, bounds.Height, token, (y, start, end, label) => area[label] += end - start);
        var slot = new int[count];
        var components = new List<List<RegionRun>>();
        for (int i = 0; i < count; i++)
        {
            if (i == 0 || area[i] < options.MinimumArea) { slot[i] = -1; continue; }
            slot[i] = components.Count;
            components.Add(new List<RegionRun>());
        }
        // 第二遍只收集面积达标的标签；预算限制防止证据无界增长。
        int runCount = 0;
        ScanRuns(labels, bounds.Width, bounds.Height, token, (y, start, end, label) =>
        {
            int target = slot[label];
            if (target < 0) return;
            if (++runCount > 2000000) throw new InvalidOperationException("Blob evidence exceeds the run budget.");
            components[target].Add(new RegionRun(y + bounds.Y, start + bounds.X, end + bounds.X));
        });
        token.ThrowIfCancellationRequested();
        var blobs = components.Select(r => new BlobObservation(new RegionGeometry(r), token))
            .OrderBy(b => b.Region.Runs[0].Row).ThenBy(b => b.Region.Runs[0].Start).ToArray();
        return new BlobAnalysisResult(frame.FrameId, blobs);
    }

    /// <summary>
    /// 按行扫描标签图，对每个非零标签的行段回调 (行, 起, 止, 标签)。行指针直接读（逐像素 At 是一次原生调用，整图要上百毫秒），
    /// 背景按 8 字节（两个标签）一组跳过。
    /// </summary>
    private static unsafe void ScanRuns(Mat labels, int width, int height, CancellationToken token, Action<int, int, int, int> visit)
    {
        for (int y = 0; y < height; y++)
        {
            if ((y & 63) == 0) token.ThrowIfCancellationRequested();
            int* row = (int*)labels.Ptr(y);
            int x = 0;
            while (x < width)
            {
                if (row[x] == 0)
                {
                    while (x + 2 <= width && *(long*)(row + x) == 0) x += 2;
                    while (x < width && row[x] == 0) x++;
                    if (x >= width) break;
                }
                int start = x, label = row[x++];
                while (x < width && row[x] == label) x++;
                visit(y, start, x, label);
            }
        }
    }
}
