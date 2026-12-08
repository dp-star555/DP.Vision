using System;

namespace DP.Vision.Algorithms;

/// <summary>
/// 只在"成功才构造"的结果类型上使用的失败通道：输入合法，但算子没能完成测量。
/// 继承 <see cref="InvalidOperationException"/>，原有按该类型捕获的调用方行为不变；
/// 新调用方用 <see cref="AlgorithmStatus.Classify"/> 区分"测不出来"和"程序缺陷"。
/// </summary>
public sealed class AlgorithmStatusException : InvalidOperationException
{
    /// <summary>创建带状态的失败。</summary>
    /// <param name="status">不得为 <see cref="EAlgorithmStatus.Completed"/>。</param>
    /// <param name="reasonCode">稳定的机器可读原因，例如 <c>insufficient_edge_points</c>。</param>
    /// <param name="message">给人看的说明。</param>
    public AlgorithmStatusException(EAlgorithmStatus status, string reasonCode, string message) : base(message)
    {
        if (status == EAlgorithmStatus.Completed || !Enum.IsDefined(typeof(EAlgorithmStatus), status))
            throw new ArgumentOutOfRangeException(nameof(status));
        if (string.IsNullOrWhiteSpace(reasonCode)) throw new ArgumentException("原因码不能为空。", nameof(reasonCode));
        Status = status;
        ReasonCode = reasonCode;
    }

    /// <summary>未完成的原因类别。</summary>
    public EAlgorithmStatus Status { get; }

    /// <summary>稳定的机器可读原因。</summary>
    public string ReasonCode { get; }

    /// <summary>证据不足的快捷构造。</summary>
    /// <param name="reasonCode">机器可读原因。</param>
    /// <param name="message">说明。</param>
    /// <returns>异常实例。</returns>
    public static AlgorithmStatusException InsufficientEvidence(string reasonCode, string message) =>
        new AlgorithmStatusException(EAlgorithmStatus.InsufficientEvidence, reasonCode, message);
}

/// <summary>把算子异常归入 <see cref="EAlgorithmStatus"/>，结果状态和异常两条通道在调用方汇成一种判断。</summary>
public static class AlgorithmStatus
{
    /// <summary>
    /// 归类算子抛出的异常：<see cref="AlgorithmStatusException"/> 取其状态；
    /// <see cref="NotSupportedException"/>（格式、位深、几何或能力不受支持）归为 <see cref="EAlgorithmStatus.UnsupportedInput"/>；
    /// 其余（参数错误、预算或不变量违反、取消、缺 SDK）返回 null，表示应当作为故障处理而不是检测结论。
    /// </summary>
    /// <param name="exception">捕获到的异常。</param>
    /// <returns>可作为检测结论的状态；不是则为 null。</returns>
    public static EAlgorithmStatus? Classify(Exception exception)
    {
        if (exception == null) throw new ArgumentNullException(nameof(exception));
        return exception switch
        {
            AlgorithmStatusException status => status.Status,
            NotSupportedException => EAlgorithmStatus.UnsupportedInput,
            _ => null,
        };
    }
}
