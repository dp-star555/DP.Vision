using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DP.Vision.Algorithms;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace DP.Vision.PPOcr.Onnx;

/// <summary>
/// ONNX Runtime 推理（<c>onnx.dl-network</c>）：从内存字节建会话（CPU，图优化全开），支持动态输入尺寸和完整 ONNX 算子集，
/// 通常比 OpenCV DNN 快且兼容更新的模型导出。输入张量直接包成 <see cref="DenseTensor{T}"/>（不复制），输出按声明顺序复制成中立张量。
/// </summary>
public sealed class OnnxRuntimeDeepNetwork : IDeepNetwork, IDisposable
{
    private readonly InferenceSession _session;
    private readonly string _input;

    /// <summary>从 ONNX 字节建会话。</summary>
    public OnnxRuntimeDeepNetwork(byte[] onnx)
    {
        if (onnx == null || onnx.Length == 0) throw new ArgumentException("需要 ONNX 模型。", nameof(onnx));
        using var options = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
        _session = new InferenceSession(onnx, options);
        if (_session.InputMetadata.Count != 1) { _session.Dispose(); throw new NotSupportedException("只支持单输入模型。"); }
        _input = _session.InputMetadata.Keys.Single();
    }

    /// <inheritdoc/>
    public IReadOnlyList<DeepTensor> Run(DeepTensor input, CancellationToken token = default)
    {
        if (input == null) throw new ArgumentNullException(nameof(input));
        token.ThrowIfCancellationRequested();
        var tensor = new DenseTensor<float>(new Memory<float>(input.Data), input.Shape.ToArray());
        using var results = _session.Run(new[] { NamedOnnxValue.CreateFromTensor(_input, tensor) });
        token.ThrowIfCancellationRequested();
        return results.Select(r =>
        {
            var t = r.AsTensor<float>();
            return new DeepTensor(t.Dimensions.ToArray(), t.ToArray());
        }).ToArray();
    }

    /// <inheritdoc/>
    public void Dispose() => _session.Dispose();

    /// <summary>算法工厂初始化。</summary>
    internal static async Task<VisionAlgorithmActivation> PrepareAsync(VisionAlgorithmConfiguration configuration, IReadOnlyDictionary<string, object> dependencies, CancellationToken token)
    {
        if (configuration.SettingsVersion != 1 || configuration.Settings.Keys.Any(k => k != "modelPath" && k != "expectedSha256")) throw new ArgumentException("深度学习参数版本或字段不支持。");
        configuration.Settings.TryGetValue("modelPath", out var path);
        configuration.Settings.TryGetValue("expectedSha256", out var expected);
        var (bytes, hash) = await DeepModelFile.ReadAsync(path ?? string.Empty, expected, token).ConfigureAwait(false);
        return new VisionAlgorithmActivation("onnx:" + hash, EVisionAlgorithmSharing.SharedSerial, cancellation =>
        {
            cancellation.ThrowIfCancellationRequested();
            return Task.FromResult(new VisionAlgorithmResource(new OnnxRuntimeDeepNetwork(bytes)));
        });
    }
}
