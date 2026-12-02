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
/// HALCON 连通域分析（<c>halcon.blob</c>）：threshold → 与掩码求交 → connection → 按面积筛选。
/// 质心与形状特征由中立的 <see cref="BlobObservation"/> 从精确游程计算，与引擎无关。
/// 4/8 连通通过临时设置 HALCON 的 neighborhood 系统参数实现，设置期间加锁并在结束后恢复。
/// </summary>
public sealed class HalconBlobAnalyzer : IBlobAnalyzer
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "halcon.blob";

    /// <inheritdoc/>
    public BlobAnalysisResult Analyze(ImageFrame frame, PixelBounds bounds, BlobOptions options, CancellationToken token = default, RegionGeometry? regionMask = null)
    {
        if (frame == null) throw new ArgumentNullException(nameof(frame));
        if (options == null) throw new ArgumentNullException(nameof(options));
        if (!bounds.Fits(frame.Image)) throw new ArgumentOutOfRangeException(nameof(bounds));
        VisionImage.RequireGray8(frame.Image, "连通域分析");
        InspectionMask.Validate(regionMask, frame.Image);
        token.ThrowIfCancellationRequested();
#if HALCON_SDK
        HalconMemoryPolicy.Apply();
        var pixels = HalconPixels.Gray8(frame.Image, bounds, token);
        using var image = HalconPixels.Image(pixels, bounds.Width, bounds.Height);
        using var thresholded = image.Threshold((double)options.MinimumGray, options.MaximumGray);
        HRegion selected = thresholded;
        HRegion? masked = null;
        if (regionMask != null)
        {
            using var local = HalconPixels.Region(regionMask.Runs.Select(r => new RegionRun(r.Row - bounds.Y, r.Start - bounds.X, r.EndExclusive - bounds.X)));
            masked = thresholded.Intersection(local);
            selected = masked;
        }

        using (masked)
        {
            using var components = HalconPixels.WithNeighborhood(options.EightConnected, () => selected.Connection());
            int count = components.CountObj();
            var blobs = new List<BlobObservation>();
            int runCount = 0;
            for (int i = 1; i <= count; i++)
            {
                token.ThrowIfCancellationRequested();
                using var component = components.SelectObj(i);
                var runs = HalconPixels.Runs(component, bounds.X, bounds.Y, token);
                if (runs.AreaPixels < options.MinimumArea) continue;
                runCount += runs.Runs.Count;
                if (runCount > 2000000) throw new InvalidOperationException("Blob evidence exceeds the run budget.");
                blobs.Add(new BlobObservation(runs, token));
            }

            var ordered = blobs.OrderBy(b => b.Region.Runs[0].Row).ThenBy(b => b.Region.Runs[0].Start).ToArray();
            return new BlobAnalysisResult(frame.FrameId, ordered);
        }
#else
        throw HalconPixels.MissingSdk();
#endif
    }
}
