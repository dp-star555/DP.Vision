using System;
using System.Linq;
using System.Threading;
using OpenCvSharp;

namespace DP.Vision.OpenCv;

/// <summary>
/// 贪心k中心核心集：在随机投影后的低维空间里反复选取离已选集合最远的点，
/// 用较少的块覆盖全部良品块的多样性（罕见笔画形态不会像随机抽样那样被丢掉）。
/// </summary>
internal static class Coreset
{
    private const int ProjectedDimensions = 24;

    /// <summary>从行特征矩阵中选出至多k行的索引。</summary>
    /// <param name = "data">N×D的CV_32F特征矩阵。</param>
    /// <param name = "k">目标行数。</param>
    /// <param name = "seed">随机投影与起点的种子，保证可复现。</param>
    /// <param name = "token">协作式取消标记。</param>
    internal static int[] Select(Mat data, int k, int seed, CancellationToken token)
    {
        int cols = data.Cols;
        return Select(
            data.Rows,
            cols,
            (row, target, offset) => System.Runtime.InteropServices.Marshal.Copy(data.Ptr(row), target, offset, cols),
            k,
            seed,
            token
        );
    }

    /// <summary>同上，但不要求全部特征先拼成矩阵：只按行号读取随机抽中的候选行（行数可达几十万时省去整块拷贝）。</summary>
    /// <param name = "n">总行数。</param>
    /// <param name = "dimensions">每行维数。</param>
    /// <param name = "copyRow">把第 row 行复制到 target[offset..offset+dimensions)。</param>
    /// <param name = "k">目标行数。</param>
    /// <param name = "seed">种子。</param>
    /// <param name = "token">取消。</param>
    internal static int[] Select(int n, int dimensions, Action<int, float[], int> copyRow, int k, int seed, CancellationToken token)
    {
        if (n <= k)
        {
            var all = new int[n];
            for (int i = 0; i < n; i++)
            {
                all[i] = i;
            }

            return all;
        }

        var random = new Random(seed);
        // 先随机抽取至多3k个候选再做k中心，代价从N×k降到3k×k；罕见形态在3倍候选中仍大概率保留。
        int[] pool = Enumerable.Range(0, n).ToArray();
        int m = Math.Min(n, 3 * k);
        for (int i = 0; i < m; i++)
        {
            int j = i + random.Next(n - i);
            (pool[i], pool[j]) = (pool[j], pool[i]);
        }

        var rows = new float[m * dimensions];
        for (int i = 0; i < m; i++)
        {
            copyRow(pool[i], rows, i * dimensions);
        }

        using var candidates = new Mat(m, dimensions, MatType.CV_32F);
        candidates.SetArray(rows);

        n = m;
        // 随机数取用顺序与逐元素 Set 时相同（行优先），投影矩阵逐位不变。
        var gaussian = new float[dimensions * ProjectedDimensions];
        for (int i = 0; i < gaussian.Length; i++)
        {
            double u1 = 1 - random.NextDouble(),
                u2 = random.NextDouble();
            gaussian[i] = (float)(Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2));
        }

        using var projection = new Mat(dimensions, ProjectedDimensions, MatType.CV_32F);
        projection.SetArray(gaussian);

        using var projected = new Mat();
        Cv2.Gemm(candidates, projection, 1, new Mat(), 0, projected);
        var nearest = new float[n];
        for (int i = 0; i < n; i++)
        {
            nearest[i] = float.MaxValue;
        }

        var selected = new int[k];
        int current = random.Next(n);
        // ‖p−c‖² = ‖p‖² − 2p·c + ‖c‖²：点积由OpenCV矩阵乘法（向量化）一次算出全部候选。
        projected.GetArray(out float[] flat);
        var norms = new float[n];
        for (int i = 0; i < n; i++)
        {
            float t = 0;
            for (int j = 0; j < ProjectedDimensions; j++)
            {
                float v = flat[i * ProjectedDimensions + j];
                t += v * v;
            }

            norms[i] = t;
        }

        using var dots = new Mat();
        var row = new float[n];
        for (int s = 0; s < k; s++)
        {
            if ((s & 255) == 0)
            {
                token.ThrowIfCancellationRequested();
            }

            selected[s] = pool[current];
            using (var center = projected.Row(current))
            {
                Cv2.Gemm(projected, center, 1, new Mat(), 0, dots, GemmFlags.B_T);
            }

            dots.GetArray(out float[] dot);
            float self = norms[current];
            for (int i = 0; i < n; i++)
            {
                row[i] = norms[i] - 2 * dot[i] + self;
            }

            int farthest = 0;
            float best = -1;
            for (int i = 0; i < n; i++)
            {
                if (row[i] < nearest[i])
                {
                    nearest[i] = row[i];
                }

                if (nearest[i] > best)
                {
                    best = nearest[i];
                    farthest = i;
                }
            }

            current = farthest;
        }

        return selected;
    }
}
