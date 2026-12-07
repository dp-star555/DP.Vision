using System;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;

namespace DP.Vision.OpenCv;

/// <summary>
/// 记忆库最近邻（精确 L2）：每个查询块到记忆库中最近块的欧氏距离，供局部块异常检测（手工特征与 CNN 特征）共用。
/// <para>
/// 原来用 BFMatcher 逐对暴力计算（N×M×D）。这里同样是精确最近邻，只是少算明显不可能更近的块：
/// 记忆库按向量长度排序，从与查询长度最接近处向两侧展开，三角不等式给出下界 (‖q‖−‖m‖)² ≤ ‖q−m‖²，下界已不小于当前最小值即停止；
/// 单个距离按 SIMD 分段累加，部分和已超过当前最小值就提前放弃（partial distance）。查询按块并行。
/// 印刷墨量特征长度分布很宽，实测 512² 区域 4 万个查询 × 6000 记忆块：BFMatcher 2.2～3.6 s → 约 0.4 s。
/// 与 BFMatcher 的差别只是浮点累加顺序（距离相差 1e−7 量级），最近距离本身不变。
/// </para>
/// </summary>
internal static class PatchNearest
{
    /// <summary>下界剪枝的相对余量，抵消长度与距离各自的浮点舍入，保证不会因舍入错过真正的最近块。</summary>
    private const float BoundSlack = 1.0001f;

    /// <summary>计算每个查询到记忆库最近块的 L2 距离；记忆库为空时全部为 0（与 BFMatcher 无匹配时一致）。</summary>
    /// <param name="queries">查询特征，行优先 queryCount×dimensions。</param>
    /// <param name="queryCount">查询数。</param>
    /// <param name="memory">记忆库特征，行优先 memoryCount×dimensions。</param>
    /// <param name="memoryCount">记忆块数。</param>
    /// <param name="dimensions">特征维数。</param>
    /// <param name="token">取消。</param>
    internal static float[] Distances(float[] queries, int queryCount, float[] memory, int memoryCount, int dimensions, CancellationToken token = default)
    {
        if (queries == null) throw new ArgumentNullException(nameof(queries));
        if (memory == null) throw new ArgumentNullException(nameof(memory));
        if (dimensions <= 0 || queries.Length < (long)queryCount * dimensions || memory.Length < (long)memoryCount * dimensions)
            throw new ArgumentException("Feature array size does not match.");
        var scores = new float[queryCount];
        if (queryCount == 0 || memoryCount == 0) return scores;

        // 记忆库按长度排序后连续存放，展开时顺序读内存。
        var norms = new float[memoryCount];
        for (int i = 0; i < memoryCount; i++) norms[i] = (float)Math.Sqrt(SquaredLength(memory, i * dimensions, dimensions));
        var order = Enumerable.Range(0, memoryCount).OrderBy(i => norms[i]).ToArray();
        var sorted = new float[memoryCount * dimensions];
        var sortedNorms = new float[memoryCount];
        for (int i = 0; i < memoryCount; i++)
        {
            Array.Copy(memory, order[i] * dimensions, sorted, i * dimensions, dimensions);
            sortedNorms[i] = norms[order[i]];
        }

        const int Block = 256;
        int blocks = (queryCount + Block - 1) / Block;
        Parallel.For(0, blocks, new ParallelOptions { CancellationToken = token }, b =>
        {
            int end = Math.Min(queryCount, (b + 1) * Block);
            for (int q = b * Block; q < end; q++)
                scores[q] = (float)Math.Sqrt(Nearest(queries, q * dimensions, sorted, sortedNorms, dimensions));
        });
        return scores;
    }

    /// <summary>一个查询到排序后记忆库的最小平方距离。</summary>
    private static float Nearest(float[] queries, int offset, float[] sorted, float[] sortedNorms, int dimensions)
    {
        float length = (float)Math.Sqrt(SquaredLength(queries, offset, dimensions));
        int count = sortedNorms.Length;
        int start = Array.BinarySearch(sortedNorms, length);
        if (start < 0) start = ~start;
        int low = start - 1, high = start;
        float best = float.MaxValue;
        while (low >= 0 || high < count)
        {
            float gapLow = low >= 0 ? length - sortedNorms[low] : float.MaxValue;
            float gapHigh = high < count ? sortedNorms[high] - length : float.MaxValue;
            int index;
            float gap;
            if (gapLow <= gapHigh) { index = low--; gap = gapLow; }
            else { index = high++; gap = gapHigh; }
            if (gap > 0 && gap * gap > best * BoundSlack) break;
            float d = Distance(queries, offset, sorted, index * dimensions, dimensions, best);
            if (d < best) best = d;
        }
        return best;
    }

    /// <summary>平方距离；部分和已不小于 limit 时提前返回（返回值此时只保证 ≥ limit）。</summary>
    private static float Distance(float[] a, int ao, float[] b, int bo, int dimensions, float limit)
    {
        int width = Vector<float>.Count, j = 0;
        float sum = 0;
        if (Vector.IsHardwareAccelerated)
        {
            // 每 4 个向量检查一次提前放弃条件，减少分支。
            for (; j + 4 * width <= dimensions; j += 4 * width)
            {
                var d0 = new Vector<float>(a, ao + j) - new Vector<float>(b, bo + j);
                var d1 = new Vector<float>(a, ao + j + width) - new Vector<float>(b, bo + j + width);
                var d2 = new Vector<float>(a, ao + j + 2 * width) - new Vector<float>(b, bo + j + 2 * width);
                var d3 = new Vector<float>(a, ao + j + 3 * width) - new Vector<float>(b, bo + j + 3 * width);
                sum += Vector.Dot(d0, d0) + Vector.Dot(d1, d1) + Vector.Dot(d2, d2) + Vector.Dot(d3, d3);
                if (sum >= limit) return sum;
            }
            for (; j + width <= dimensions; j += width)
            {
                var d = new Vector<float>(a, ao + j) - new Vector<float>(b, bo + j);
                sum += Vector.Dot(d, d);
            }
        }
        for (; j < dimensions; j++)
        {
            float t = a[ao + j] - b[bo + j];
            sum += t * t;
        }
        return sum;
    }

    private static double SquaredLength(float[] values, int offset, int dimensions)
    {
        double sum = 0;
        for (int j = 0; j < dimensions; j++) sum += (double)values[offset + j] * values[offset + j];
        return sum;
    }
}
