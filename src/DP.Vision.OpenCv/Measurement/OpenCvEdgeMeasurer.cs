using System;
using System.Collections.Generic;
using System.Threading;
using DP.Vision.Algorithms;
using OpenCvSharp;

namespace DP.Vision.OpenCv;

/// <summary>Canny（3×3 Sobel、L1幅值，即契约定义的边缘强度）提取边缘点，再按契约统一拟合；不宣称鲁棒离群点拟合或亚像素卡尺。</summary>
public sealed class OpenCvEdgeMeasurer : IEdgeMeasurer
{
    /// <inheritdoc/>
    public EdgeMeasurementResult Measure(ImageFrame frame, PixelBounds bounds, EdgeMeasurementOptions options, CancellationToken token = default, RegionGeometry? regionMask = null)
    {
        if (frame == null) throw new ArgumentNullException(nameof(frame));
        if (options == null) throw new ArgumentNullException(nameof(options));
        if (!bounds.Fits(frame.Image)) throw new ArgumentOutOfRangeException(nameof(bounds));
        VisionImage.RequireGray8(frame.Image, "边缘测量");
        InspectionMask.Validate(regionMask, frame.Image);
        token.ThrowIfCancellationRequested();
        using var gray = CvPixels.Gray(frame.Image);
        using var allEdges = new Mat();
        Cv2.Canny(gray, allEdges, options.LowThreshold, options.HighThreshold);
        using var edges = new Mat(allEdges, CvPixels.Rect(bounds));
        var points = new List<Coordinate2D>();
        for (int y = 0; y < edges.Rows; y++)
        {
            token.ThrowIfCancellationRequested();
            for (int x = 0; x < edges.Cols; x++) if (edges.At<byte>(y, x) != 0)
            {
                if (regionMask != null && !regionMask.Contains(new PointD(bounds.X + x + .5, bounds.Y + y + .5))) continue;
                if (points.Count == 1000000) throw new InvalidOperationException("Edge evidence budget exceeded.");
                points.Add(new Coordinate2D(bounds.X + x + .5, bounds.Y + y + .5));
            }
        }
        return EdgeMeasurementResult.FromPoints(frame.FrameId, options.Model, points, options.MinimumPoints, token);
    }
}
