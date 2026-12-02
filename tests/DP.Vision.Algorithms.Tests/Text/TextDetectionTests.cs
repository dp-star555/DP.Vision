using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using DP.Vision.Algorithms;
using DP.Vision.Conformance;
using DP.Vision.OpenCv;
using DP.Vision.PPOcr.Onnx;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Algorithms.Tests;

/// <summary>
/// 文字区域检测：DB 后处理用真实 PP-OCRv4 模型冻结的概率图离线回归（迁移自 DP.LabelInspection，结果须逐框一致）；
/// 端到端用一个极小的假检测模型（概率 = sigmoid(-4×三通道均值)，暗处为文字）验证推理与前后处理的衔接。
/// </summary>
[TestClass]
public sealed class TextDetectionTests
{
    private static readonly string Assets = Path.Combine(AppContext.BaseDirectory, "Assets");

    /// <summary>真实模型冻结概率图离线重放，得到当时的候选数量、坐标与顺序。</summary>
    [TestMethod]
    public void FrozenProbabilityMap_ReproducesTheRealModelCandidates()
    {
        var (map, expected) = LoadFixture();
        var candidates = new OpenCvTextDetectionProcessor().Extract(map);
        Assert.AreEqual(string.Join(",", expected), string.Join(",", candidates.Select(Format)));
    }

    /// <summary>候选按先 Y 后 X 排序，数量不超过上限。</summary>
    [TestMethod]
    public void Candidates_AreOrderedAndBounded()
    {
        var candidates = new OpenCvTextDetectionProcessor().Extract(LoadFixture().Map);
        Assert.IsTrue(candidates.Count > 0 && candidates.Count <= OpenCvTextDetectionProcessor.MaxCandidates);
        for (int i = 1; i < candidates.Count; i++)
            Assert.IsTrue(candidates[i].Y > candidates[i - 1].Y || candidates[i].Y == candidates[i - 1].Y && candidates[i].X > candidates[i - 1].X,
                $"候选顺序改变：{Format(candidates[i - 1])} -> {Format(candidates[i])}");
    }

    /// <summary>前处理：最长边缩放到 736、边长按 32 对齐，按 ImageNet 均值方差归一化。</summary>
    [TestMethod]
    public void Prepare_ScalesToAlignedInputAndNormalizes()
    {
        var input = new OpenCvTextDetectionProcessor().Prepare(ConformanceImages.Gray(2592, 1944, (x, y) => 255));
        Assert.AreEqual(736, input.Width);
        Assert.AreEqual(544, input.Height);
        Assert.AreEqual(2592, input.ImageWidth);
        Assert.AreEqual(1944, input.ImageHeight);
        var values = input.CopyValues();
        int plane = input.Width * input.Height;
        Assert.AreEqual((1 - .485f) / .229f, values[0], 1e-5);
        Assert.AreEqual((1 - .406f) / .225f, values[2 * plane], 1e-5);
    }

    /// <summary>全零概率图没有候选。</summary>
    [TestMethod]
    public void EmptyMap_HasNoCandidates()
    {
        var map = new TextProbabilityMap(64, 32, 640, 320, new float[64 * 32]);
        Assert.AreEqual(0, new OpenCvTextDetectionProcessor().Extract(map).Count);
    }

    /// <summary>端到端：推理加前后处理在原图坐标中框出两条文字行。</summary>
    [TestMethod]
    public void OnnxDetector_FindsDarkTextLinesInImageCoordinates()
    {
        // 白底上两条暗的“文字行”。
        static bool Line(int x, int y) => x >= 100 && x < 400 && y >= 80 && y < 110 || x >= 600 && x < 900 && y >= 400 && y < 440;
        var image = ConformanceImages.Gray(1000, 600, (x, y) => Line(x, y) ? 20 : 235);
        using var detector = new OnnxTextRegionDetector(Path.Combine(Assets, "fake_db_detector.onnx"), new OpenCvTextDetectionProcessor());
        var regions = detector.Detect(image);
        Assert.AreEqual(2, regions.Count, string.Join(",", regions.Select(Format)));
        AssertCovers(regions[0], 100, 80, 400, 110);
        AssertCovers(regions[1], 600, 400, 900, 440);
        Assert.AreEqual(64, detector.ModelIdentity.Length);
    }

    /// <summary>预期哈希不匹配时拒绝加载。</summary>
    [TestMethod]
    public void OnnxDetector_RejectsWrongModelHash()
    {
        Assert.ThrowsExactly<ArgumentException>(() => new OnnxTextRegionDetector(Path.Combine(Assets, "fake_db_detector.onnx"), new OpenCvTextDetectionProcessor(), new string('0', 64)));
    }

    // 候选须包住整行，外扩不超过行高的 1.5 倍（DB unclip）。
    private static void AssertCovers(PixelBounds box, int left, int top, int right, int bottom)
    {
        string text = Format(box);
        Assert.IsTrue(box.X <= left && box.Y <= top && box.X + box.Width >= right && box.Y + box.Height >= bottom, "没有包住整行：" + text);
        double pad = 1.5 * (bottom - top);
        Assert.IsTrue(left - box.X <= pad && top - box.Y <= pad && box.X + box.Width - right <= pad && box.Y + box.Height - bottom <= pad, "外扩过多：" + text);
    }

    private static string Format(PixelBounds b) => $"[{b.X},{b.Y},{b.Width},{b.Height}]";

    private static (TextProbabilityMap Map, string[] Expected) LoadFixture()
    {
        string directory = Path.Combine(Assets, "PpocrDetection");
        string json = File.ReadAllText(Path.Combine(directory, "evidence.json"));
        int Number(string name) => int.Parse(Regex.Match(json, "\"" + name + "\"\\s*:\\s*(\\d+)").Groups[1].Value);
        string Text(string name) => Regex.Match(json, "\"" + name + "\"\\s*:\\s*\"([^\"]*)\"").Groups[1].Value;
        byte[] raw;
        using (var file = File.OpenRead(Path.Combine(directory, Text("probability_file"))))
        using (var gzip = new GZipStream(file, CompressionMode.Decompress))
        using (var memory = new MemoryStream()) { gzip.CopyTo(memory); raw = memory.ToArray(); }
        using (var sha = SHA256.Create())
            Assert.AreEqual(Text("probability_sha256"), BitConverter.ToString(sha.ComputeHash(raw)).Replace("-", "").ToLowerInvariant(), "冻结概率图已被改动。");
        var values = new float[raw.Length / sizeof(float)];
        Buffer.BlockCopy(raw, 0, values, 0, raw.Length);
        var map = new TextProbabilityMap(Number("map_width"), Number("map_height"), Number("image_width"), Number("image_height"), values);
        // expected_candidates 是 evidence.json 的最后一个字段。
        var block = json.Substring(json.IndexOf("\"expected_candidates\"", StringComparison.Ordinal));
        var expected = Regex.Matches(block, @"\[\s*(\d+),\s*(\d+),\s*(\d+),\s*(\d+)\s*\]").Cast<Match>()
            .Select(m => $"[{m.Groups[1].Value},{m.Groups[2].Value},{m.Groups[3].Value},{m.Groups[4].Value}]").ToArray();
        Assert.IsTrue(expected.Length > 0, "缺少期望候选。");
        return (map, expected);
    }
}
