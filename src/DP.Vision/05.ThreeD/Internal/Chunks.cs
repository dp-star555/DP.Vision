using System;
using System.Threading.Tasks;

namespace DP.Vision;

/// <summary>
/// 三维数据的确定性并行：按固定块长分块（块的划分只取决于数据量，与线程数无关），各块结果按块序合并，
/// 因此计数、极值、按序筛选的结果与串行逐个处理完全相同。数据量不足两块时直接在当前线程执行。
/// </summary>
internal static class Chunks
{
    /// <summary>默认块长。</summary>
    public const int Size = 1 << 16;

    /// <summary>块数。</summary>
    public static int Count(long n, int size = Size) => n <= 0 ? 0 : (int)((n + size - 1) / size);

    /// <summary>对每块 [start, end) 执行。</summary>
    public static void For(long n, Action<int, long, long> body, int size = Size)
    {
        int chunks = Count(n, size);
        if (chunks == 1) { body(0, 0, n); return; }
        if (chunks > 1) Parallel.For(0, chunks, VisionParallel.Options(), k => body(k, (long)k * size, Math.Min(n, (long)(k + 1) * size)));
    }

    /// <summary>
    /// 按序筛选：返回满足条件的下标（升序）。先并行数出每块的个数，再并行写入各块的位置。
    /// </summary>
    public static int[] Where(int n, Func<int, bool> keep, int size = Size)
    {
        int chunks = Count(n, size);
        var counts = new int[chunks + 1];
        For(n, (k, s, e) => { int c = 0; for (int i = (int)s; i < e; i++) if (keep(i)) c++; counts[k + 1] = c; }, size);
        for (int k = 0; k < chunks; k++) counts[k + 1] += counts[k];
        var result = new int[counts[chunks]];
        For(n, (k, s, e) => { int o = counts[k]; for (int i = (int)s; i < e; i++) if (keep(i)) result[o++] = i; }, size);
        return result;
    }
}
