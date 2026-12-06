using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using DP.Vision.Algorithms;
using OpenCvSharp;
using OpenCvSharp.Dnn;

namespace DP.Vision.OpenCv;

/// <summary>
/// OpenCV DNN 推理（<c>opencv.dl-network</c>）：<c>readNetFromONNX</c> 直接从内存字节载入（不落临时文件），CPU 后端。
/// 输入张量按指针一次复制进 4 维 blob（多维 Mat 不能用 SetArray）；输出取全部未连接层，按指针复制成中立张量。
/// OpenCV DNN 支持的 ONNX 算子是 ONNX Runtime 的子集（较新的 YOLO 导出需 opset ≤ 17、静态输入尺寸），不支持时载入或首次运行即报错。
/// </summary>
public sealed class OpenCvDeepNetwork : IDeepNetwork, IDisposable
{
    private readonly Net _net;
    private readonly string[] _outputs;
    private readonly object _gate = new();

    /// <summary>从 ONNX 字节载入。</summary>
    public OpenCvDeepNetwork(byte[] onnx)
    {
        if (onnx == null || onnx.Length == 0) throw new ArgumentException("需要 ONNX 模型。", nameof(onnx));
        _net = CvDnn.ReadNetFromOnnx(onnx) ?? throw new InvalidDataException("OpenCV DNN 无法载入该 ONNX 模型。");
        _net.SetPreferableBackend(Backend.OPENCV);
        _net.SetPreferableTarget(Target.CPU);
        _outputs = (_net.GetUnconnectedOutLayersNames() ?? Array.Empty<string?>()).Where(n => n != null).Select(n => n!).ToArray();
        if (_outputs.Length == 0) { _net.Dispose(); throw new InvalidDataException("模型没有输出。"); }
    }

    /// <inheritdoc/>
    public IReadOnlyList<DeepTensor> Run(DeepTensor input, CancellationToken token = default)
    {
        if (input == null) throw new ArgumentNullException(nameof(input));
        if (input.Shape.Count != 4 || input.Shape[0] != 1) throw new ArgumentException("输入须为 [1, C, H, W]。", nameof(input));
        token.ThrowIfCancellationRequested();
        using var blob = new Mat(input.Shape.ToArray(), MatType.CV_32FC1);
        Marshal.Copy(input.Data, 0, blob.Data, input.Data.Length);
        var outs = _outputs.Select(_ => new Mat()).ToArray();
        try
        {
            lock (_gate)
            {
                _net.SetInput(blob);
                _net.Forward(outs, _outputs);
            }
            token.ThrowIfCancellationRequested();
            return outs.Select(Tensor).ToArray();
        }
        finally
        {
            foreach (var m in outs) m.Dispose();
        }
    }

    private static DeepTensor Tensor(Mat mat)
    {
        if (mat.Type().Depth != MatType.CV_32F) throw new InvalidDataException("模型输出不是 float。");
        if (!mat.IsContinuous()) throw new InvalidDataException("模型输出不连续。");
        var dense = mat;
        var shape = Enumerable.Range(0, dense.Dims).Select(i => dense.Size(i)).ToArray();
        if (dense.Channels() > 1) shape = shape.Concat(new[] { dense.Channels() }).ToArray();
        var data = new float[checked((int)(dense.Total() * dense.Channels()))];
        Marshal.Copy(dense.Data, data, 0, data.Length);
        return new DeepTensor(shape, data);
    }

    /// <inheritdoc/>
    public void Dispose() => _net.Dispose();

    /// <summary>算法工厂的初始化：读模型字节（可校验 SHA256），每个模型内容一份网络，串行共享。</summary>
    internal static async Task<VisionAlgorithmActivation> PrepareAsync(VisionAlgorithmConfiguration configuration, IReadOnlyDictionary<string, object> dependencies, CancellationToken token)
    {
        if (configuration.SettingsVersion != 1 || configuration.Settings.Keys.Any(k => k != "modelPath" && k != "expectedSha256")) throw new ArgumentException("深度学习参数版本或字段不支持。");
        configuration.Settings.TryGetValue("modelPath", out var path);
        configuration.Settings.TryGetValue("expectedSha256", out var expected);
        var (bytes, hash) = await DeepModelFile.ReadAsync(path ?? string.Empty, expected, token).ConfigureAwait(false);
        return new VisionAlgorithmActivation("onnx:" + hash, EVisionAlgorithmSharing.SharedSerial, cancellation =>
        {
            cancellation.ThrowIfCancellationRequested();
            return Task.FromResult(new VisionAlgorithmResource(new OpenCvDeepNetwork(bytes)));
        });
    }
}
