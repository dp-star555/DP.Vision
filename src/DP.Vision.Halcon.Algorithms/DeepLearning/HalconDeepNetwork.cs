using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using DP.Vision.Algorithms;
#if HALCON_SDK
using HalconDotNet;
#endif

namespace DP.Vision.Halcon;

/// <summary>
/// HALCON 推理（<c>halcon.dl-network</c>）：<c>read_dl_model</c> 读入 ONNX（或 HALCON .hdl）模型，<c>apply_dl_model</c> 运行。
/// 设计要点：
/// <list type="bullet">
/// <item>预处理不用 HALCON 的 <c>preprocess_dl_samples</c>（它按 HALCON 自己的归一化约定），中立张量的各通道平面直接用 <c>gen_image1('real')</c>
/// 生成并 <c>compose</c> 成多通道图，放进样本字典的 'image' 键；所以输入数值与 OpenCV 实现完全相同。</item>
/// <item>输出逐键取回：图像对象按 [1, 通道, 高, 宽] 读出，元组按 [1, 长度]；后处理只依赖元素顺序与最后一维，见 <see cref="DeepVision"/>。</item>
/// <item>ONNX 读入需要 HALCON 深度学习推理许可；运行设备用 HALCON 默认（有 GPU 时为 GPU），可在 HALCON 侧另行设置。</item>
/// </list>
/// 本实现只在云端做过编译检查，需要在装有 HALCON 的 Windows 上运行一致性测试确认。
/// </summary>
public sealed class HalconDeepNetwork : IDeepNetwork, IDisposable
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "halcon.dl-network";

#if HALCON_SDK
    private readonly HDlModel _model;
    private readonly object _gate = new();

    /// <summary>从模型文件载入。</summary>
    public HalconDeepNetwork(string path)
    {
        HalconMemoryPolicy.Apply();
        _model = new HDlModel(path);
        _model.SetDlModelParam("batch_size", 1);
    }
#else
    /// <summary>未装配 SDK。</summary>
    public HalconDeepNetwork(string path) => throw HalconPixels.MissingSdk();
#endif

    /// <inheritdoc/>
    public IReadOnlyList<DeepTensor> Run(DeepTensor input, CancellationToken token = default)
    {
        if (input == null) throw new ArgumentNullException(nameof(input));
        if (input.Shape.Count != 4 || input.Shape[0] != 1) throw new ArgumentException("输入须为 [1, C, H, W]。", nameof(input));
        token.ThrowIfCancellationRequested();
#if HALCON_SDK
        int c = input.Shape[1], h = input.Shape[2], w = input.Shape[3], plane = w * h;
        HImage? image = null;
        var handle = GCHandle.Alloc(input.Data, GCHandleType.Pinned);
        try
        {
            for (int k = 0; k < c; k++)
            {
                var channel = new HImage();
                channel.GenImage1("real", w, h, handle.AddrOfPinnedObject() + k * plane * sizeof(float));
                if (image == null) { image = channel; continue; }
                using (channel)
                {
                    var next = image.AppendChannel(channel);
                    image.Dispose();
                    image = next;
                }
            }
        }
        finally { handle.Free(); }
        using (image)
        using (var sample = new HDict())
        {
            sample.SetDictObject(image, "image");
            HDict[] results;
            lock (_gate) results = _model.ApplyDlModel(new[] { sample }, new HTuple());
            try
            {
                token.ThrowIfCancellationRequested();
                var result = results[0];
                using var keys = result.GetDictParam("keys", new HTuple());
                var tensors = new List<DeepTensor>();
                foreach (var key in keys.SArr)
                {
                    using var type = result.GetDictParam("key_data_type", key);
                    if (type.S == "object")
                    {
                        using var obj = result.GetDictObject(key);
                        using var output = new HImage(obj);
                        tensors.Add(Tensor(output));
                    }
                    else
                    {
                        using var tuple = result.GetDictTuple(key);
                        var values = tuple.DArr.Select(v => (float)v).ToArray();
                        tensors.Add(new DeepTensor(new[] { 1, values.Length }, values));
                    }
                }
                return tensors;
            }
            finally
            {
                foreach (var r in results) r.Dispose();
            }
        }
#else
        throw HalconPixels.MissingSdk();
#endif
    }

#if HALCON_SDK
    private static DeepTensor Tensor(HImage image)
    {
        int channels = image.CountChannels();
        image.GetImageSize(out int width, out int height);
        int plane = width * height;
        var data = new float[channels * plane];
        for (int k = 0; k < channels; k++)
        {
            using var channel = image.AccessChannel(k + 1);
            using var real = channel.ConvertImageType("real");
            var pointer = real.GetImagePointer1(out string _, out int _, out int _);
            Marshal.Copy(pointer, data, k * plane, plane);
        }
        return new DeepTensor(new[] { 1, channels, height, width }, data);
    }
#endif

    /// <inheritdoc/>
    public void Dispose()
    {
#if HALCON_SDK
        _model.Dispose();
#endif
    }

    /// <summary>算法工厂初始化：读模型字节（可校验 SHA256），激活时写临时快照交给 read_dl_model 后删除。</summary>
    internal static async Task<VisionAlgorithmActivation> PrepareAsync(VisionAlgorithmConfiguration configuration, IReadOnlyDictionary<string, object> dependencies, CancellationToken token)
    {
        if (configuration.SettingsVersion != 1 || configuration.Settings.Keys.Any(k => k != "modelPath" && k != "expectedSha256")) throw new ArgumentException("深度学习参数版本或字段不支持。");
        configuration.Settings.TryGetValue("modelPath", out var path);
        configuration.Settings.TryGetValue("expectedSha256", out var expected);
        var (bytes, hash) = await DeepModelFile.ReadAsync(path ?? string.Empty, expected, token).ConfigureAwait(false);
        var extension = Path.GetExtension(path ?? string.Empty);
        return new VisionAlgorithmActivation("dl:" + hash, EVisionAlgorithmSharing.SharedSerial, cancellation =>
        {
            cancellation.ThrowIfCancellationRequested();
            var snapshot = Path.Combine(Path.GetTempPath(), "dp-dl-" + Guid.NewGuid().ToString("N") + extension);
            VisionAlgorithmResource? resource = null;
            try { File.WriteAllBytes(snapshot, bytes); resource = new VisionAlgorithmResource(new HalconDeepNetwork(snapshot)); }
            finally { try { File.Delete(snapshot); } catch { resource?.Dispose(); throw; } }
            return Task.FromResult(resource!);
        });
    }
}
