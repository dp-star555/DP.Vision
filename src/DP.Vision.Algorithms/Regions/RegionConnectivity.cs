using System;
using System.Collections.Generic;
using System.Threading;

namespace DP.Vision.Algorithms;

/// <summary>
/// 区域连通分量：纯拓扑运算，直接在游程上用并查集完成（与引擎无关，结果唯一）。
/// 分量按首个游程的位置（行、列）排序。
/// </summary>
public static class RegionConnectivity
{
    /// <summary>把区域拆成连通分量。</summary>
    /// <param name="region">区域。</param><param name="eightConnected">true 为 8 连通（对角相邻也算），false 为 4 连通。</param>
    /// <param name="minimumArea">面积小于该值的分量丢弃，≥1。</param><param name="token">取消。</param>
    public static IReadOnlyList<RegionGeometry> Split(RegionGeometry region, bool eightConnected = true, int minimumArea = 1, CancellationToken token = default)
    {
        if (region == null) throw new ArgumentNullException(nameof(region));
        if (minimumArea < 1) throw new ArgumentOutOfRangeException(nameof(minimumArea));
        var runs = region.Runs; int count = runs.Count;
        var parent = new int[count];
        for (int i = 0; i < count; i++) parent[i] = i;
        int Find(int i) { while (parent[i] != i) { parent[i] = parent[parent[i]]; i = parent[i]; } return i; }
        void Union(int a, int b) { a = Find(a); b = Find(b); if (a != b) { if (a < b) parent[b] = a; else parent[a] = b; } }
        int reach = eightConnected ? 1 : 0;
        int previousStart = 0, previousEnd = 0, rowStart = 0;
        for (int i = 0; i < count; i++)
        {
            if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
            if (i == 0 || runs[i].Row != runs[i - 1].Row)
            {
                // 新的一行：上一行的游程区间是 [previousStart, previousEnd)，仅当上一行正好是 row − 1 时才相邻。
                bool adjacent = i > 0 && runs[i - 1].Row == runs[i].Row - 1;
                previousStart = adjacent ? rowStart : i; previousEnd = adjacent ? i : i;
                rowStart = i;
            }
            var run = runs[i];
            for (int j = previousStart; j < previousEnd; j++)
            {
                var above = runs[j];
                if (above.EndExclusive + reach <= run.Start) { previousStart = j + 1; continue; }
                if (above.Start >= run.EndExclusive + reach) break;
                Union(i, j);
            }
        }
        var groups = new Dictionary<int, List<RegionRun>>();
        var order = new List<int>();
        for (int i = 0; i < count; i++)
        {
            int root = Find(i);
            if (!groups.TryGetValue(root, out var list)) { groups[root] = list = new List<RegionRun>(); order.Add(root); }
            list.Add(runs[i]);
        }
        var result = new List<RegionGeometry>(order.Count);
        foreach (int root in order)
        {
            var list = groups[root];
            long area = 0; foreach (var r in list) area += r.EndExclusive - r.Start;
            if (area >= minimumArea) result.Add(new RegionGeometry(list));
        }
        return result;
    }
}
