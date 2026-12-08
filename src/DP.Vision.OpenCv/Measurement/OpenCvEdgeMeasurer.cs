using System;
using System.Collections.Generic;
using System.Threading;
using DP.Vision.Algorithms;
using OpenCvSharp;

namespace DP.Vision.OpenCv;

/// <summary>Canny（3×3 Sobel、L1幅值，即契约定义的边缘强度）提取边缘点，再按契约统一拟合；不宣称鲁棒离群点拟合或亚像素卡尺。</summary>
public sealed class OpenCvEdgeMeasurer : IEdgeMeasurer
{
    /// <summary>裁剪外扩像素数：≥2 即保证范围内梯度与非极大抑制和整图一致，多取一些减少滞后连接的边界差异。</summary>
    private const int Margin = 8;

    /// <inheritdoc/>
    public unsafe EdgeMeasurementResult Measure(ImageFrame frame, PixelBounds bounds, EdgeMeasurementOptions options, CancellationToken token = default, RegionGeometry? regionMask = null)
    {
        if (frame == null) throw new ArgumentNullException(nameof(frame));
        if (options == null) throw new ArgumentNullException(nameof(options));
        if (!bounds.Fits(frame.Image)) throw new ArgumentOutOfRangeException(nameof(bounds));
        VisionImage.RequireGray8(frame.Image, "边缘测量");
        InspectionMask.Validate(regionMask, frame.Image);
        token.ThrowIfCancellationRequested();
        // 只在范围外扩 Margin 像素的裁剪图上做 Canny（与 halcon.edges 先裁剪一致）：3×3 Sobel 与非极大抑制
        // 只需 2 像素邻域，故范围内的梯度与整图计算完全相同；仅滞后阈值的弱边连接不再经过裁剪图以外绕回。
        // 裁剪先复制成独立 Mat，避免子矩阵的边界外推读取父图像素造成与裁剪边界相关的差异。
        var info = frame.Image.Info;
        int left = Math.Max(0, bounds.X - Margin), top = Math.Max(0, bounds.Y - Margin);
        int right = Math.Min(info.Width, bounds.X + bounds.Width + Margin), bottom = Math.Min(info.Height, bounds.Y + bounds.Height + Margin);
        using var gray = CvPixels.Gray(frame.Image);
        using var view = new Mat(gray, new Rect(left, top, right - left, bottom - top));
        using var crop = view.Clone();
        using var cropEdges = new Mat();
        Cv2.Canny(crop, cropEdges, options.LowThreshold, options.HighThreshold);
        using var edges = new Mat(cropEdges, new Rect(bounds.X - left, bounds.Y - top, bounds.Width, bounds.Height));
        var points = new List<Coordinate2D>();
        for (int y = 0; y < edges.Rows; y++)
        {
            token.ThrowIfCancellationRequested();
            // 行指针直接读（逐像素 At 是一次原生调用）。
            byte* row = (byte*)edges.Ptr(y);
            for (int x = 0; x < edges.Cols; x++) if (row[x] != 0)
            {
                if (regionMask != null && !regionMask.Contains(new PointD(bounds.X + x + .5, bounds.Y + y + .5))) continue;
                if (points.Count == 1000000) throw new InvalidOperationException("Edge evidence budget exceeded.");
                points.Add(new Coordinate2D(bounds.X + x + .5, bounds.Y + y + .5));
            }
        }
        return EdgeMeasurementResult.FromPoints(frame.FrameId, options.Model, points, options.MinimumPoints, token);
    }
}
