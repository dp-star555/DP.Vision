using System;
using DP.Vision.Algorithms;
using OpenCvSharp;

namespace DP.Vision.OpenCv;

/// <summary>读码实现共用的图像准备。</summary>
internal static class CodeImages
{
    /// <summary>借用的原图只读：在副本上把掩码外像素涂白（按背景处理）。</summary>
    public static Mat Masked(Mat view, PixelBounds bounds, RegionGeometry mask)
    {
        var work = new Mat(view.Rows, view.Cols, MatType.CV_8UC1, Scalar.All(255));
        try
        {
            using var inside = new Mat(view.Rows, view.Cols, MatType.CV_8UC1, Scalar.All(0));
            bool intersects = CvPixels.FillRuns(inside, mask.Runs, bounds.X, bounds.Y, 255) > 0;
            if (!intersects) throw new ArgumentException("Mask and search bounds do not intersect.", nameof(mask));
            view.CopyTo(work, inside);
            return work;
        }
        catch { work.Dispose(); throw; }
    }
}
