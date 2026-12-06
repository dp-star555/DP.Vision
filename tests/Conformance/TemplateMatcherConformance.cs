using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Conformance;

/// <summary>
/// 模板模型匹配一致性：同一张样图、同一模板定义交给各引擎制作和匹配，结果须给出相同的原图参考点与角度。
/// 覆盖平移、找不到、搜索范围、精确区域以及（声明支持旋转的引擎）旋转。
/// 角度为原图坐标中顺时针为正；参考点是模板定义的原点在原图中的位置。
/// </summary>
public abstract class TemplateMatcherConformance
{
    /// <summary>创建被测引擎的模型制作。</summary>
    protected abstract IVisionTemplateBuilder CreateBuilder();

    /// <summary>创建被测引擎的预览模型工厂。</summary>
    protected abstract IVisionTemplatePreviewFactory CreateFactory();

    /// <summary>制作参数；默认空，即引擎默认值。</summary>
    protected virtual IReadOnlyDictionary<string, string> BuildSettings => new Dictionary<string, string>();

    /// <summary>引擎是否声明支持旋转搜索。</summary>
    protected virtual bool SupportsRotation => false;

    /// <summary>
    /// 本引擎区分“找到/没找到”的最小分数。分数由引擎定义、不能跨引擎比较，所以由各引擎给出；
    /// 一致性要求的是：完全匹配高于它，空图低于它。
    /// </summary>
    protected virtual double MinimumScore => .7;

    /// <summary>旋转测试的最小分数：旋转后采样误差会降低分数，默认放宽到 85%；在背景上分数也偏高的引擎（平方差）应保持严格阈值。</summary>
    protected virtual double RotatedMinimumScore => MinimumScore * .85;

    /// <summary>旋转测试允许的角度误差，度。灰度相关类引擎的相关峰随角度较平，精度低于形状类引擎，由各引擎如实声明。</summary>
    protected virtual double AngleTolerance => .5;

    private const int Background = 40, Foreground = 200, Width = 200, Height = 160;

    /// <summary>
    /// 非对称图案（局部坐标，中心为原点）：44×28 亮矩形，右上角切掉 12×10，左侧挖一个半径 5 的圆孔。
    /// 旋转 180° 或镜像都与自身不同，避免多解。
    /// </summary>
    private static bool Pattern(double u, double v)
    {
        if (Math.Abs(u) > 22 || Math.Abs(v) > 14) return false;
        if (u >= 10 && v <= -4) return false;
        return (u + 10) * (u + 10) + (v - 4) * (v - 4) > 25;
    }

    /// <summary>按位姿（中心、顺时针角度）放置若干图案，8×8 超采样抗锯齿。</summary>
    private static IImageSource Scene(params (double X, double Y, double Degrees)[] poses)
    {
        var transforms = poses.Select(p => (p.X, p.Y, Cos: Math.Cos(p.Degrees * Math.PI / 180), Sin: Math.Sin(p.Degrees * Math.PI / 180))).ToArray();
        return ConformanceImages.Shape(Width, Height, Background, Foreground, (x, y) => transforms.Any(t =>
        {
            double dx = x - t.X, dy = y - t.Y;
            return Pattern(t.Cos * dx + t.Sin * dy, -t.Sin * dx + t.Cos * dy);
        }));
    }

    /// <summary>样图：图案中心在 (60,60)、角度 0；模板框 [30,90)×[40,80)，原点为图案中心。</summary>
    private static VisionTemplateDefinition Definition() => new VisionTemplateDefinition
    {
        SourceWidth = Width, SourceHeight = Height, X = 30, Y = 40, Width = 60, Height = 40,
        OriginX = 60, OriginY = 60, ReferenceIdentity = "conformance"
    };

    private async Task<TemplatePoseResult> Match(IImageSource scene, PixelBounds search, TemplatePoseOptions options, RegionGeometry? region = null)
    {
        using var source = new ImageFrame("template-source", Scene((60, 60, 0)));
        var build = await CreateBuilder().BuildAsync(new VisionTemplateBuildRequest(source, Definition(), null, BuildSettings));
        using var resource = await CreateFactory().PreparePreviewAsync(build);
        var matcher = (IPreparedVisionTemplateMatcher)resource.Instance;
        using var frame = new ImageFrame("scene", scene);
        return matcher.Match(frame, search, options, region);
    }

    private TemplatePoseOptions Fixed() => new TemplatePoseOptions(0, 0, 1, 1, MinimumScore);

    private static void AssertReference(TemplatePoseResult result, double x, double y, double degrees, double position, double angle, string context)
    {
        Assert.IsTrue(result.Found, $"{context}：未找到。");
        string actual = FormattableString.Invariant($"{context}：得到 ({result.ReferenceX:F3},{result.ReferenceY:F3}) {result.ReferenceAngleDegrees:F3}° 尺度 {result.Scale:F4} 分数 {result.Score:F4}，期望 ({x},{y}) {degrees}°");
        Assert.IsTrue(result.Score > 0 && result.Score <= 1 + 1e-9, actual);
        Assert.AreEqual(x, result.ReferenceX, position, actual);
        Assert.AreEqual(y, result.ReferenceY, position, actual);
        double delta = (result.ReferenceAngleDegrees - degrees + 540) % 360 - 180;
        Assert.AreEqual(0, delta, angle, actual);
        Assert.AreEqual(1, result.Scale, .02, actual);
    }

    /// <summary>平移后的图案：参考点随之平移，角度 0。</summary>
    [TestMethod]
    public async Task Translation_ReportsReferencePointInScene()
    {
        var result = await Match(Scene((103, 97, 0)), new PixelBounds(0, 0, Width, Height), Fixed());
        AssertReference(result, 103, 97, 0, .5, .5, "平移");
    }

    /// <summary>图中没有图案：不报告结果，不抛异常。</summary>
    [TestMethod]
    public async Task EmptyScene_IsNotFound()
    {
        var result = await Match(ConformanceImages.Gray(Width, Height, (x, y) => Background), new PixelBounds(0, 0, Width, Height), Fixed());
        Assert.IsFalse(result.Found, FormattableString.Invariant($"空图不应找到模板：分数 {result.Score:F4}，位置 ({result.ReferenceX:F2},{result.ReferenceY:F2})。"));
    }

    /// <summary>两份图案、搜索范围只框住第二份：只能找到第二份。</summary>
    [TestMethod]
    public async Task SearchBounds_LimitWhereTheTemplateIsFound()
    {
        var result = await Match(Scene((50, 50, 0), (150, 110, 0)), new PixelBounds(110, 80, 80, 70), Fixed());
        AssertReference(result, 150, 110, 0, .5, .5, "搜索范围");
    }

    /// <summary>两份图案、全图搜索但精确区域只覆盖第二份：只能找到第二份。</summary>
    [TestMethod]
    public async Task Region_LimitsWhereTheTemplateIsFound()
    {
        var region = new RegionGeometry(Enumerable.Range(80, 70).Select(row => new RegionRun(row, 110, 190)).ToArray());
        var result = await Match(Scene((50, 50, 0), (150, 110, 0)), new PixelBounds(0, 0, Width, Height), Fixed(), region);
        AssertReference(result, 150, 110, 0, .5, .5, "精确区域");
    }

    /// <summary>旋转 25°（顺时针）的图案：在 [15°,35°] 内搜索，得到角度和旋转后的参考点。</summary>
    [TestMethod]
    public async Task Rotation_ReportsClockwiseAngleAndReferencePoint()
    {
        if (!SupportsRotation) Assert.Inconclusive("引擎未声明支持旋转。");
        var result = await Match(Scene((100, 80, 25)), new PixelBounds(0, 0, Width, Height),
            new TemplatePoseOptions(15 * Math.PI / 180, 35 * Math.PI / 180, 1, 1, RotatedMinimumScore, 2000000000));
        AssertReference(result, 100, 80, 25, 1, AngleTolerance, "旋转");
    }

    /// <summary>两份图案、允许最多 5 个匹配：恰好报告两份（不重复计入同一目标），按分数降序，第一个与单结果成员一致。</summary>
    [TestMethod]
    public async Task MultipleMatches_ReportEveryInstanceOnce()
    {
        var options = new TemplatePoseOptions(0, 0, 1, 1, MinimumScore, maximumMatches: 5);
        var result = await Match(Scene((50, 50, 0), (150, 110, 0)), new PixelBounds(0, 0, Width, Height), options);
        string summary = string.Join("; ", result.Matches.Select(m => FormattableString.Invariant($"({m.ReferenceX:F2},{m.ReferenceY:F2}) {m.Score:F4}")));
        Assert.AreEqual(2, result.Count, summary);
        Assert.IsTrue(result.Matches[0].Score >= result.Matches[1].Score, summary);
        Assert.AreEqual(result.Matches[0].ReferenceX, result.ReferenceX, 1e-9); Assert.AreEqual(result.Matches[0].ReferenceY, result.ReferenceY, 1e-9);
        var found = result.Matches.OrderBy(m => m.ReferenceX).ToArray();
        Assert.AreEqual(50, found[0].ReferenceX, .5, summary); Assert.AreEqual(50, found[0].ReferenceY, .5, summary);
        Assert.AreEqual(150, found[1].ReferenceX, .5, summary); Assert.AreEqual(110, found[1].ReferenceY, .5, summary);
        for (int i = 0; i < result.Count; i++) Assert.AreEqual(i, result.Matches[i].Index);
    }

    /// <summary>默认只要一个匹配：两份图案时只报告一个。</summary>
    [TestMethod]
    public async Task DefaultOptions_ReportSingleMatch()
    {
        var result = await Match(Scene((50, 50, 0), (150, 110, 0)), new PixelBounds(0, 0, Width, Height), Fixed());
        Assert.AreEqual(1, result.Count);
        Assert.IsTrue(result.Found);
    }

    /// <summary>上限小于实际数量：只报告上限个。</summary>
    [TestMethod]
    public async Task MultipleMatches_RespectMaximum()
    {
        var options = new TemplatePoseOptions(0, 0, 1, 1, MinimumScore, maximumMatches: 2);
        var result = await Match(Scene((40, 40, 0), (150, 40, 0), (95, 115, 0)), new PixelBounds(0, 0, Width, Height), options);
        Assert.AreEqual(2, result.Count);
    }

    /// <summary>两份不同角度的图案（声明支持旋转的引擎）：各自报告自己的角度。</summary>
    [TestMethod]
    public async Task MultipleMatches_WithRotation()
    {
        if (!SupportsRotation) Assert.Inconclusive("引擎未声明支持旋转。");
        var options = new TemplatePoseOptions(-5 * Math.PI / 180, 30 * Math.PI / 180, 1, 1, RotatedMinimumScore, 2000000000, maximumMatches: 4);
        var result = await Match(Scene((50, 48, 0), (145, 105, 20)), new PixelBounds(0, 0, Width, Height), options);
        string summary = string.Join("; ", result.Matches.Select(m => FormattableString.Invariant($"({m.ReferenceX:F2},{m.ReferenceY:F2}) {m.ReferenceAngleDegrees:F2}° {m.Score:F4}")));
        Assert.AreEqual(2, result.Count, summary);
        var found = result.Matches.OrderBy(m => m.ReferenceX).ToArray();
        Assert.AreEqual(50, found[0].ReferenceX, 1, summary); Assert.AreEqual(48, found[0].ReferenceY, 1, summary);
        Assert.AreEqual(0, found[0].ReferenceAngleDegrees, AngleTolerance, summary);
        Assert.AreEqual(145, found[1].ReferenceX, 1, summary); Assert.AreEqual(105, found[1].ReferenceY, 1, summary);
        Assert.AreEqual(20, found[1].ReferenceAngleDegrees, AngleTolerance, summary);
    }
}
