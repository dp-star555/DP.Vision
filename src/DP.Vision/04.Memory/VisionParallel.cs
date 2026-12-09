using System;
using System.Threading;
using System.Threading.Tasks;

namespace DP.Vision;

/// <summary>
/// 算子内部并行的统一上限。托管算子的并行循环都从这里取 <see cref="ParallelOptions"/>：
/// 默认最多用 CPU 核数 − 1 个线程（至少 1 个），给界面、相机回调和其他流程留出线程池线程，
/// 避免一个大点云把线程池占满、其他工作排队上秒。宿主可按工位情况调整（例如多流程并发时调小）。
/// 结果与线程数无关：各算子的分块方式只取决于数据量。
/// </summary>
public static class VisionParallel
{
    private static int _maxDegree = DefaultMaxDegree;

    /// <summary>默认上限：CPU 核数 − 1，至少 1。</summary>
    public static int DefaultMaxDegree => Math.Max(1, Environment.ProcessorCount - 1);

    /// <summary>单个算子调用最多同时使用的线程数（含调用线程）。设为 0 恢复默认。</summary>
    public static int MaxDegreeOfParallelism
    {
        get => Volatile.Read(ref _maxDegree);
        set
        {
            if (value < 0) throw new ArgumentOutOfRangeException(nameof(value), "并行线程数不能为负数。");
            Volatile.Write(ref _maxDegree, value == 0 ? DefaultMaxDegree : value);
        }
    }

    /// <summary>带取消令牌和线程上限的并行选项。</summary>
    /// <param name="token">取消令牌。</param>
    public static ParallelOptions Options(CancellationToken token = default) =>
        new() { CancellationToken = token, MaxDegreeOfParallelism = MaxDegreeOfParallelism };
}
