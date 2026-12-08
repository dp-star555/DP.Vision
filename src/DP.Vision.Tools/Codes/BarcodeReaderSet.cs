using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

using DP.Vision.Algorithms;

namespace DP.Vision.Tools;

/// <summary>
/// 多码制读码：依次调用若干读码器（例如一维码 + 二维码），合并它们的观测。
/// 只做组合，不改变任何读码器的判定；同一码制、同一文本、位置相交的重复观测只保留第一个。
/// 结果状态按合并后的观测数计算，与单个读码器的语义相同（恰好一个才是无歧义完成）。
/// </summary>
public sealed class BarcodeReaderSet : IMaskedBarcodeReader
{
    private readonly IBarcodeReader[] _readers;

    /// <summary>按给定顺序组合读码器；读码器仅借用，不由本对象释放。</summary>
    /// <param name="readers">至少一个读码器。</param>
    public BarcodeReaderSet(params IBarcodeReader[] readers)
    {
        if (readers == null) throw new ArgumentNullException(nameof(readers));
        if (readers.Length == 0) throw new ArgumentException("至少需要一个读码器。", nameof(readers));
        if (readers.Any(r => r == null)) throw new ArgumentException("读码器不能为空。", nameof(readers));
        _readers = readers.ToArray();
    }

    /// <summary>组合中的读码器，按调用顺序。</summary>
    public IReadOnlyList<IBarcodeReader> Readers => Array.AsReadOnly(_readers);

    /// <inheritdoc/>
    public BarcodeReadResult Read(IImageSource frame, PixelBounds bounds, CancellationToken token = default) =>
        Merge(reader => reader.Read(frame, bounds, token), token);

    /// <inheritdoc/>
    /// <exception cref="NotSupportedException">组合中有读码器不支持掩码。</exception>
    public BarcodeReadResult Read(IImageSource frame, PixelBounds bounds, RegionGeometry regionMask, CancellationToken token = default)
    {
        if (regionMask == null) throw new ArgumentNullException(nameof(regionMask));
        if (_readers.Any(r => r is not IMaskedBarcodeReader))
            throw new NotSupportedException("组合中有读码器不支持掩码读码。");
        return Merge(reader => ((IMaskedBarcodeReader)reader).Read(frame, bounds, regionMask, token), token);
    }

    private BarcodeReadResult Merge(Func<IBarcodeReader, BarcodeReadResult> read, CancellationToken token)
    {
        var merged = new List<BarcodeObservation>();
        foreach (var reader in _readers)
        {
            token.ThrowIfCancellationRequested();
            foreach (var observation in read(reader).Observations)
            {
                bool duplicate = merged.Any(m => m.Format == observation.Format && m.Text == observation.Text
                    && m.Bounds.Intersects(observation.Bounds));
                if (!duplicate) merged.Add(observation);
            }
        }
        return new BarcodeReadResult(merged);
    }
}
