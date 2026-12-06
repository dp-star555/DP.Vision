using System;
using System.IO;
using System.Linq;
using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Conformance;

/// <summary>
/// 深度学习推理一致性：三个极小 ONNX 模型（`tools/make_deep_test_models.py` 生成）跑在被测引擎上，
/// 原始输出与已知数学关系一致，再经 <see cref="DeepVision"/> 的分类、检测、分割后处理得到预期结果。
/// </summary>
public abstract class DeepNetworkConformance
{
    /// <summary>从模型文件载入被测网络。</summary>
    protected abstract IDeepNetwork Load(string path);

    private static string Model(string name) => Path.Combine(AppContext.BaseDirectory, "Assets", "DeepLearning", name + ".onnx");

    private static ImageFrame Halves(string id)
    {
        var rgb = new (int, int, int)[64 * 48];
        for (int i = 0; i < rgb.Length; i++) rgb[i] = i % 64 < 32 ? (220, 30, 40) : (40, 50, 210);
        using var image = ColorImages.Image(EPixelLayout.Bgr24, 64, 48, rgb);
        return new ImageFrame(id, image);
    }

    private IDeepNetwork Open(string name)
    {
        var network = Load(Model(name));
        Assert.IsNotNull(network);
        return network;
    }

    [TestMethod]
    public void Classifier_RawLogitsAndClassification()
    {
        var network = Open("classifier");
        try
        {
            using var frame = Halves("cls");
            var prep = new DeepPreprocessing(32, 32);
            foreach (var (bounds, label) in new[] { (new PixelBounds(0, 0, 32, 48), "R"), (new PixelBounds(32, 0, 32, 48), "B") })
            {
                var input = DeepVision.Prepare(frame, bounds, prep, out _);
                var output = network.Run(input).Single();
                Assert.AreEqual(3, output.Data.Length);
                for (int k = 0; k < 3; k++)
                {
                    double mean = input.Data.Skip(k * 1024).Take(1024).Average(v => (double)v);
                    Assert.AreEqual(10 * mean, output.Data[k], 1e-4, $"logit {k}");
                }
                var result = DeepVision.Classify("cls", output, new[] { "R", "G", "B" }, softmax: true, minimumScore: .9);
                Assert.AreEqual(EAlgorithmStatus.Completed, result.Status);
                Assert.AreEqual(label, result.Label);
                Assert.IsTrue(result.Score > .99, result.Summary);
            }
        }
        finally { (network as IDisposable)?.Dispose(); }
    }

    [TestMethod]
    public void Detector_YoloOutput_NmsAndLetterboxMapping()
    {
        var network = Open("detector");
        try
        {
            using var image = ConformanceImages.Random(128, 128, 3);
            using var frame = new ImageFrame("det", image);
            var prep = new DeepPreprocessing(64, 64, EDeepResize.Letterbox);
            var input = DeepVision.Prepare(frame, new PixelBounds(0, 0, 128, 128), prep, out var map);
            var output = network.Run(input).Single();
            Assert.AreEqual(24, output.Data.Length);
            var result = DeepVision.Detect("det", output, new[] { "a", "b" }, map, confidence: .5, iou: .45);
            Assert.AreEqual(2, result.Count, result.Summary);
            var a = result.Detections[0]; var b = result.Detections[1];
            Assert.AreEqual(("a", "b"), (a.Label, b.Label));
            Assert.AreEqual(.9, a.Score, 1e-5); Assert.AreEqual(.7, b.Score, 1e-5);
            Assert.AreEqual(24, a.X, 1e-4); Assert.AreEqual(24, a.Y, 1e-4); Assert.AreEqual(16, a.Width, 1e-4); Assert.AreEqual(16, a.Height, 1e-4);
            Assert.AreEqual(26, b.X, 1e-4);

            // 非正方形范围：等比缩放 0.5，上下各补 16 行。
            var wide = DeepVision.Prepare(frame, new PixelBounds(0, 32, 128, 64), prep, out var wideMap);
            Assert.AreEqual((.5, 0d, 16d), (wideMap.ScaleX, wideMap.PadX, wideMap.PadY));
            Assert.AreEqual(114f / 255, wide.Data[0], 1e-6f);
            var shifted = DeepVision.Detect("det", network.Run(wide).Single(), new[] { "a", "b" }, wideMap, .5, .45);
            Assert.AreEqual(32, shifted.Detections[0].Y, 1e-4); // 网络 y=12 → (12−16)/0.5 + 32 = 24，裁到范围上边 32
        }
        finally { (network as IDisposable)?.Dispose(); }
    }

    [TestMethod]
    public void Segmenter_RawOutputAndRegion()
    {
        var network = Open("segmenter");
        try
        {
            const int w = 64, h = 64;
            var rgb = new (int, int, int)[w * h];
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) rgb[y * w + x] = (x - 32) * (x - 32) + (y - 32) * (y - 32) < 400 ? (230, 40, 40) : (30, 40, 40);
            using var image = ColorImages.Image(EPixelLayout.Rgb24, w, h, rgb);
            using var frame = new ImageFrame("seg", image);
            var input = DeepVision.Prepare(frame, new PixelBounds(0, 0, w, h), new DeepPreprocessing(32, 32), out var map);
            var output = network.Run(input).Single();
            Assert.AreEqual(2 * 32 * 32, output.Data.Length);
            for (int i = 0; i < 1024; i++)
            {
                Assert.AreEqual(.5f, output.Data[i], 1e-6f);
                Assert.AreEqual(input.Data[i], output.Data[1024 + i], 1e-6f);
            }
            var segmentation = DeepVision.Segment("seg", new DeepTensor(new[] { 1, 2, 32, 32 }, output.Data), new[] { "red" }, map);
            var red = segmentation.Segments.Single();
            Assert.AreEqual("red", red.Label);
            Assert.AreEqual(Math.PI * 400, red.Area, Math.PI * 400 * .08, segmentation.Summary);
        }
        finally { (network as IDisposable)?.Dispose(); }
    }
}
