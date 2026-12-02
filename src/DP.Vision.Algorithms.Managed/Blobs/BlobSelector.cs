using System;
using System.ComponentModel;
using System.Linq;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>不依赖SDK的确定性Blob选择。</summary>
public sealed class BlobSelector : IBlobSelector
{
    /// <inheritdoc/>
    public BlobAnalysisResult Select(BlobAnalysisResult input, BlobSelectionOptions options, CancellationToken token = default)
    {
        if (input == null) throw new ArgumentNullException(nameof(input));
        if (options == null) throw new ArgumentNullException(nameof(options));
        token.ThrowIfCancellationRequested();
        var selected = input.Blobs.Where(b =>
        {
            token.ThrowIfCancellationRequested();
            return b.Area >= options.MinimumArea && b.Area <= options.MaximumArea && b.Features.Circularity >= options.MinimumCircularity
                && b.Features.Elongation <= options.MaximumElongation;
        });
        if (options.SortKey != EBlobSortKey.None)
        {
            // 稳定排序：同值保持输入顺序；质心随定位坐标排序，工件旋转后“从左到右”仍按工件方向。
            Func<BlobObservation, double> key = options.SortKey switch
            {
                EBlobSortKey.Area => b => b.Area,
                EBlobSortKey.Circularity => b => b.Features.Circularity,
                EBlobSortKey.CentroidX => b => Centroid(b).X,
                _ => b => Centroid(b).Y
            };
            selected = options.Descending ? selected.OrderByDescending(key) : selected.OrderBy(key);
        }
        var result = new BlobAnalysisResult(input.FrameId, selected);
        return input.CoordinateSystem is null ? result : result.InCoordinates(input.CoordinateSystem);

        Coordinate2D Centroid(BlobObservation blob) => input.CoordinateSystem is { } system
            ? system.Locate(blob.Centroid).LocalPosition : new Coordinate2D(blob.Centroid.X, blob.Centroid.Y);
    }
}
