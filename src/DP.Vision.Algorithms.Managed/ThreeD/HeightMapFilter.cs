using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;

namespace DP.Vision.Algorithms;

/// <summary>
/// 托管高度图滤波（<c>managed.3d-heightmap-filter</c>）。
/// 补洞：行方向、列方向分别在两侧有效点之间线性插值，两方向都能补时按孔长倒数加权（短孔更可信）；
/// 列方向按 64 列一组逐行扫描，保持行优先访问。
/// 均值/高斯：可分离的归一化卷积（分子 = 核 ⊗ (高度×有效)，分母 = 核 ⊗ 有效），按 128 行一带并行，带内先横后纵，不需要整图中间缓冲。
/// 中值：窗口内有效值快速选择。各带、各组独立计算，结果与线程数无关。
/// </summary>
public sealed class HeightMapFilter : IHeightMapFilter
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "managed.3d-heightmap-filter";
    private const int Band = 128, Tile = 64;

    /// <inheritdoc/>
    public HeightMapFilterResult Filter(VisionHeightMap map, HeightMapFilterOptions options, CancellationToken token = default)
    {
        if (map == null) throw new ArgumentNullException(nameof(map));
        if (options == null) throw new ArgumentNullException(nameof(options));
        options.Validate();
        int w = map.Width, h = map.Height;
        float[] src = map.ToHeightArray(), current = src;
        long filled = 0;
        if (options.MaxHoleSize > 0)
        {
            current = FillHoles(src, w, h, options.MaxHoleSize, token);
            filled = CountGained(src, current, token);
            src = null!; // 平滑只读补洞结果；尽早放掉原图，大图时峰值内存少一张。
        }
        float[] output = options.Smoothing switch
        {
            EHeightSmoothing.None => current,
            EHeightSmoothing.Median => Median(current, w, h, options.KernelSize / 2, token),
            _ => Separable(current, w, h, Kernel(options.Smoothing, options.KernelSize), token)
        };
        var result = VisionHeightMap.Adopt(w, h, output, map.ScaleX, map.ScaleY, map.OffsetX, map.OffsetY, map.Unit);
        return new HeightMapFilterResult(result, filled, result.CountValid());
    }

    private static bool Valid(float z) => !float.IsNaN(z) && !float.IsInfinity(z);

    private static long CountGained(float[] before, float[] after, CancellationToken token)
    {
        int chunks = Math.Max(1, Math.Min(64, before.Length >> 16));
        var counts = new long[chunks];
        Parallel.For(0, chunks, VisionParallel.Options(token), k =>
        {
            int from = (int)((long)before.Length * k / chunks), to = (int)((long)before.Length * (k + 1) / chunks); long n = 0;
            for (int i = from; i < to; i++) if (!Valid(before[i]) && Valid(after[i])) n++;
            counts[k] = n;
        });
        long total = 0; foreach (var n in counts) total += n; return total;
    }

    /// <summary>
    /// 行、列方向分别线性插值，两者都有时按跨度倒数加权（跨度短的更可信）。
    /// 行插值直接写进输出（原本无效的位置），只另存行跨度（ushort，跨度 ≤ 4097），额外内存是高度图的一半；以前另存行值与行跨度两张 float 图。
    /// </summary>
    internal static float[] FillHoles(float[] src, int w, int h, int maxHole, CancellationToken token)
    {
        var output = (float[])src.Clone();
        var rowSpan = new ushort[src.Length];
        var options = VisionParallel.Options(token);
        int rowChunks = Math.Max(1, Math.Min(256, h));
        Parallel.For(0, rowChunks, options, k =>
        {
            for (int r = (int)((long)h * k / rowChunks), end = (int)((long)h * (k + 1) / rowChunks); r < end; r++)
            {
                if ((r & 31) == 0) token.ThrowIfCancellationRequested();
                int baseIndex = r * w, last = -1;
                for (int c = 0; c < w; c++)
                {
                    int i = baseIndex + c;
                    if (!Valid(src[i])) continue;
                    int gap = c - last - 1;
                    if (last >= 0 && gap > 0 && gap <= maxHole)
                    {
                        double z0 = src[baseIndex + last], z1 = src[i], span = gap + 1;
                        for (int g = last + 1; g < c; g++) { output[baseIndex + g] = (float)(z0 + (z1 - z0) * (g - last) / span); rowSpan[baseIndex + g] = (ushort)span; }
                    }
                    last = c;
                }
            }
        });
        int tiles = (w + Tile - 1) / Tile;
        Parallel.For(0, tiles, options, t =>
        {
            int c0 = t * Tile, c1 = Math.Min(w, c0 + Tile);
            var last = new int[c1 - c0];
            for (int j = 0; j < last.Length; j++) last[j] = -1;
            for (int r = 0; r < h; r++)
            {
                if ((r & 255) == 0) token.ThrowIfCancellationRequested();
                int baseIndex = r * w;
                for (int c = c0; c < c1; c++)
                {
                    int i = baseIndex + c;
                    if (!Valid(src[i])) continue;
                    int l = last[c - c0], gap = r - l - 1;
                    if (l >= 0 && gap > 0 && gap <= maxHole)
                    {
                        double z0 = src[l * w + c], z1 = src[i], span = gap + 1;
                        for (int g = l + 1; g < r; g++)
                        {
                            int k = g * w + c;
                            double v = z0 + (z1 - z0) * (g - l) / span;
                            int rs = rowSpan[k];
                            output[k] = rs == 0 ? (float)v : (float)((output[k] / (float)rs + v / span) / (1 / (float)rs + 1 / span));
                        }
                    }
                    last[c - c0] = r;
                }
            }
        });
        return output;
    }

    internal static double[] Kernel(EHeightSmoothing kind, int size)
    {
        var kernel = new double[size]; int radius = size / 2;
        // 高斯 σ 与常见库一致：0.3·((size−1)/2 − 1) + 0.8。
        double sigma = 0.3 * ((size - 1) * 0.5 - 1) + 0.8;
        for (int i = 0; i < size; i++) kernel[i] = kind == EHeightSmoothing.Gaussian ? Math.Exp(-(i - radius) * (i - radius) / (2 * sigma * sigma)) : 1;
        return kernel;
    }

    internal static float[] Separable(float[] src, int w, int h, double[] kernel, CancellationToken token)
    {
        var output = new float[src.Length];
        int radius = kernel.Length / 2, bands = (h + Band - 1) / Band;
        // 每个工作线程复用一份行缓冲（以前每带新分配，1 亿点的图累计分配 2 GB 以上）。
        long bufferLength = (long)Math.Min(h, Band + 2 * radius) * w;
        Parallel.For(0, bands, VisionParallel.Options(token), () => (Sum: new double[bufferLength], Weight: new double[bufferLength]), (b, _, buffers) =>
        {
            int r0 = b * Band, r1 = Math.Min(h, r0 + Band), s0 = Math.Max(0, r0 - radius), s1 = Math.Min(h, r1 + radius);
            var sum = buffers.Sum; var weight = buffers.Weight;
            for (int r = s0; r < s1; r++)
            {
                int line = r * w, local = (r - s0) * w;
                for (int c = 0; c < w; c++)
                {
                    double s = 0, ws = 0;
                    int a = Math.Max(0, c - radius), e = Math.Min(w - 1, c + radius);
                    for (int x = a; x <= e; x++)
                    {
                        float z = src[line + x];
                        if (!Valid(z)) continue;
                        double k = kernel[x - c + radius]; s += k * z; ws += k;
                    }
                    sum[local + c] = s; weight[local + c] = ws;
                }
            }
            for (int r = r0; r < r1; r++)
            {
                int line = r * w, a = Math.Max(0, r - radius), e = Math.Min(h - 1, r + radius);
                for (int c = 0; c < w; c++)
                {
                    if (!Valid(src[line + c])) { output[line + c] = float.NaN; continue; }
                    double s = 0, ws = 0;
                    for (int y = a; y <= e; y++) { double k = kernel[y - r + radius]; int i = (y - s0) * w + c; s += k * sum[i]; ws += k * weight[i]; }
                    output[line + c] = (float)(s / ws);
                }
            }
            return buffers;
        }, _ => { });
        return output;
    }

    internal static float[] Median(float[] src, int w, int h, int radius, CancellationToken token)
    {
        var output = new float[src.Length];
        int chunks = Math.Max(1, Math.Min(256, h)), side = 2 * radius + 1, lanes = Vector<float>.Count;
        var network = Vector.IsHardwareAccelerated ? MedianNetwork.For(side * side) : null;
        Parallel.For(0, chunks, VisionParallel.Options(token), k =>
        {
            var window = new float[side * side];
            var wires = network == null ? null : new Vector<float>[network.Wires];
            for (int r = (int)((long)h * k / chunks), end = (int)((long)h * (k + 1) / chunks); r < end; r++)
            {
                int c = 0;
                // 整窗都在图内的像素按向量一组用中值比较网络（与逐点快速选择结果相同），贴边的逐点算。
                if (wires != null && r >= radius && r + radius < h)
                {
                    c = radius;
                    for (; c + lanes - 1 + radius < w; c += lanes) MedianVector(src, w, r, c, radius, network!, wires, output);
                    for (int j = 0; j < radius; j++) MedianScalar(src, w, h, r, j, radius, window, output);
                }
                for (; c < w; c++) MedianScalar(src, w, h, r, c, radius, window, output);
            }
        });
        return output;
    }

    /// <summary>
    /// 一组像素的中值。第 k 个无效点按 k 的奇偶替换成 −∞/+∞：无效点偶数个时两侧抵消，中值线仍是有效值的中值；
    /// 奇数个时多一个 −∞，中值线与下一条线正好是有效值的两个中间值，取均值（与逐点算法同一公式）。
    /// </summary>
    private static void MedianVector(float[] src, int w, int r, int c, int radius, MedianNetwork network, Vector<float>[] wires, float[] output)
    {
        var odd = Vector<int>.Zero; var centerFinite = Vector<int>.Zero;
        int wire = 0, center = radius * (2 * radius + 1) + radius;
        for (int y = r - radius; y <= r + radius; y++)
        {
            int line = y * w + c - radius;
            for (int x = 0; x <= 2 * radius; x++)
            {
                var v = new Vector<float>(src, line + x);
                var finite = Vector.Equals(v - v, Vector<float>.Zero);
                if (wire == center) centerFinite = finite;
                wires[wire++] = Vector.ConditionalSelect(finite, v, Vector.ConditionalSelect(odd, network.High, network.Low));
                odd ^= ~finite;
            }
        }
        for (; wire < network.Wires; wire++) wires[wire] = wire < network.Count + network.LowPad ? network.Low : network.High;
        var a = network.A; var b = network.B;
        for (int i = 0; i < a.Length; i++)
        {
            var p = wires[a[i]]; var q = wires[b[i]];
            wires[a[i]] = Vector.Min(p, q); wires[b[i]] = Vector.Max(p, q);
        }
        int at = r * w + c;
        var nan = new Vector<float>(float.NaN);
        if (Vector.EqualsAll(odd, Vector<int>.Zero))
        {
            Vector.ConditionalSelect(centerFinite, wires[network.Target], nan).CopyTo(output, at);
            return;
        }
        var lower = wires[network.Target]; var upper = wires[network.Target + 1];
        for (int j = 0; j < Vector<float>.Count; j++)
            output[at + j] = centerFinite[j] == 0 ? float.NaN : odd[j] != 0 ? (float)((lower[j] + (double)upper[j]) / 2) : lower[j];
    }

    private static void MedianScalar(float[] src, int w, int h, int r, int c, int radius, float[] window, float[] output)
    {
        int i = r * w + c;
        if (!Valid(src[i])) { output[i] = float.NaN; return; }
        int y0 = Math.Max(0, r - radius), y1 = Math.Min(h - 1, r + radius), x0 = Math.Max(0, c - radius), x1 = Math.Min(w - 1, c + radius), n = 0;
        for (int y = y0; y <= y1; y++)
        {
            int line = y * w;
            for (int x = x0; x <= x1; x++) { float z = src[line + x]; if (Valid(z)) window[n++] = z; }
        }
        int mid = n / 2;
        float upper = Select(window, n, mid);
        // 偶数个取两个中间值的均值；Select 后 [0, mid) 都不大于 upper，下中位是其中最大者。
        if ((n & 1) == 0) { float lower = window[0]; for (int j = 1; j < mid; j++) if (window[j] > lower) lower = window[j]; output[i] = (float)((lower + (double)upper) / 2); }
        else output[i] = upper;
    }

    /// <summary>
    /// n（奇数）个数的中值比较网络：Batcher 奇偶归并排序网络补到 2 的幂（补位一半 −∞ 一半 +∞，中值所在线随之平移），
    /// 再从中值线和下一条线倒推，只保留影响它们的比较器。
    /// </summary>
    internal sealed class MedianNetwork
    {
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, MedianNetwork> Cache = new();
        public int Count, Wires, LowPad, Target; public int[] A = Array.Empty<int>(), B = Array.Empty<int>();
        public readonly Vector<float> Low = new(float.NegativeInfinity), High = new(float.PositiveInfinity);

        public static MedianNetwork For(int n) => Cache.GetOrAdd(n, Build);

        private static MedianNetwork Build(int n)
        {
            int wires = 1; while (wires < n) wires <<= 1;
            int pad = wires - n, low = pad / 2;
            // 输入在 [0, n)，−∞ 在 [n, n+low)，+∞ 在其后；排序后 −∞ 在最前，中值在 low + n/2。
            int target = low + n / 2;
            var pairs = new List<(int, int)>();
            for (int p = 1; p < wires; p <<= 1)
                for (int k = p; k >= 1; k >>= 1)
                    for (int j = k % p; j <= wires - 1 - k; j += 2 * k)
                        for (int i = 0; i <= Math.Min(k - 1, wires - j - k - 1); i++)
                            if ((i + j) / (2 * p) == (i + j + k) / (2 * p)) pairs.Add((i + j, i + j + k));
            var needed = new bool[wires]; needed[target] = needed[target + 1] = true;
            var kept = new List<(int, int)>();
            for (int i = pairs.Count - 1; i >= 0; i--)
            {
                var (a, b) = pairs[i];
                if (!needed[a] && !needed[b]) continue;
                needed[a] = needed[b] = true; kept.Add((a, b));
            }
            kept.Reverse();
            var result = new MedianNetwork { Count = n, Wires = wires, LowPad = low, Target = target, A = new int[kept.Count], B = new int[kept.Count] };
            for (int i = 0; i < kept.Count; i++) { result.A[i] = kept[i].Item1; result.B[i] = kept[i].Item2; }
            return result;
        }
    }

    /// <summary>快速选择：返回第 k 小的值，并把更小的值放到 [0, k)。</summary>
    internal static float Select(float[] a, int n, int k)
    {
        int lo = 0, hi = n - 1;
        while (lo < hi)
        {
            float pivot = a[(lo + hi) >> 1]; int i = lo, j = hi;
            while (i <= j)
            {
                while (a[i] < pivot) i++;
                while (a[j] > pivot) j--;
                if (i <= j) { (a[i], a[j]) = (a[j], a[i]); i++; j--; }
            }
            if (k <= j) hi = j; else if (k >= i) lo = i; else break;
        }
        return a[k];
    }
}
