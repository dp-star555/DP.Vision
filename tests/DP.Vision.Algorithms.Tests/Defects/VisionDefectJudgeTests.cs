using System;
using System.Linq;
using DP.Vision.Conformance;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Algorithms.Tests;

/// <summary>统一缺陷结果与分级判定：来源转换、灰度量、等级归类、超限判定和未完成处理。</summary>
[TestClass]
public sealed class VisionDefectJudgeTests
{
    private static RegionGeometry Box(int x, int y, int w, int h) =>
        new RegionGeometry(Enumerable.Range(y, h).Select(row => new RegionRun(row, x, x + w)));

    private static VisionDefectSet Set(params (int X, int Y, int W, int H)[] boxes)
    {
        // 背景 200，缺陷 50：对比度 150。
        var image = ConformanceImages.Gray(100, 80, (x, y) => boxes.Any(b => x >= b.X && x < b.X + b.W && y >= b.Y && y < b.Y + b.H) ? 50 : 200);
        return VisionDefectSet.FromRegions("f", "黑点", boxes.Select(b => Box(b.X, b.Y, b.W, b.H)), image);
    }

    /// <summary>区域来源：面积、质心、等效椭圆长短轴、平均灰度和对比度。</summary>
    [TestMethod]
    public void FromRegions_MeasuresGeometryAndGray()
    {
        var set = Set((10, 20, 20, 4));
        var d = set.Defects.Single();
        Assert.AreEqual(80, d.AreaPixels);
        Assert.AreEqual(20, d.CenterX, 1e-9); Assert.AreEqual(22, d.CenterY, 1e-9);
        Assert.AreEqual(20, d.Length, .01); Assert.AreEqual(4, d.Width, .01);
        Assert.AreEqual(50, d.MeanGray, 1e-9); Assert.AreEqual(150, d.Contrast, 1e-9);
        Assert.AreEqual(EAlgorithmStatus.Completed, set.Status);
    }

    /// <summary>斜向细长缺陷：长宽沿主轴方向测量（45° 对角线，长约 √2·20，宽约 √2）。</summary>
    [TestMethod]
    public void DiagonalDefect_LengthAlongPrincipalAxis()
    {
        var region = new RegionGeometry(Enumerable.Range(0, 20).Select(i => new RegionRun(10 + i, 10 + i, 11 + i)));
        var d = VisionDefect.FromRegion("f", "划伤", region);
        Assert.AreEqual(Math.Sqrt(2) * 20, d.Length, .8);
        Assert.AreEqual(Math.Sqrt(2), d.Width, .1);
    }

    /// <summary>不给原图时灰度量为 NaN；等级要求对比度时明确报错，不静默当成不满足。</summary>
    [TestMethod]
    public void MissingContrast_IsAConfigurationError()
    {
        var set = VisionDefectSet.FromRegions("f", "黑点", new[] { Box(0, 0, 3, 3) });
        Assert.IsTrue(double.IsNaN(set.Defects[0].Contrast));
        Assert.ThrowsExactly<InvalidOperationException>(() => VisionDefectJudge.Judge(set, new[] { new VisionDefectGrade("严重", minimumContrast: 30) }));
        Assert.IsTrue(VisionDefectJudge.Judge(set, new[] { new VisionDefectGrade("严重", minimumArea: 100) }).Passed);
    }

    /// <summary>按顺序归入第一个满足的等级；不满足任何等级的可忽略；允许个数内合格。</summary>
    [TestMethod]
    public void GradesInOrder_AndAllowsCounts()
    {
        var set = Set((5, 5, 10, 10), (40, 5, 4, 4), (70, 5, 1, 1));
        var grades = new[]
        {
            new VisionDefectGrade("严重", minimumArea: 50),
            new VisionDefectGrade("轻微", minimumArea: 9, allowedCount: 2)
        };
        var judgement = VisionDefectJudge.Judge(set, grades);
        CollectionAssert.AreEqual(new[] { "严重", "轻微", "" }, judgement.Defects.Select(d => d.Grade).ToArray());
        Assert.AreEqual(EVisionDefectVerdict.Ng, judgement.Verdict);
        Assert.AreEqual("严重 1 个（允许 0）", judgement.Reason);
        Assert.IsTrue(judgement.Grades[0].Exceeded); Assert.IsFalse(judgement.Grades[1].Exceeded);
        Assert.AreEqual(2, judgement.Count);

        var tolerant = VisionDefectJudge.Judge(Set((40, 5, 4, 4), (60, 5, 4, 4)), grades);
        Assert.IsTrue(tolerant.Passed, tolerant.Summary);
    }

    /// <summary>总面积上限；类别限定只匹配同类缺陷；条件取等号即满足。</summary>
    [TestMethod]
    public void TotalAreaAndCodeFilter()
    {
        var set = Set((0, 0, 5, 5), (20, 0, 5, 5), (40, 0, 5, 5));
        var area = VisionDefectJudge.Judge(set, new[] { new VisionDefectGrade("一般", minimumArea: 25, allowedCount: 10, allowedTotalArea: 60) });
        Assert.AreEqual(EVisionDefectVerdict.Ng, area.Verdict); StringAssert.Contains(area.Reason, "总面积 75");
        var other = VisionDefectJudge.Judge(set, new[] { new VisionDefectGrade("划伤", code: "划伤") });
        Assert.IsTrue(other.Passed); Assert.AreEqual(0, other.Count);
    }

    /// <summary>来源未完成：无法判定、不合格，即使没有缺陷。</summary>
    [TestMethod]
    public void IncompleteSource_IsNeverPassed()
    {
        var set = VisionDefectSet.FromFindings("f", EAlgorithmStatus.Completed,
            new[] { new QualityFinding("model_missing", "模型未加载", EQualityFindingKind.Blocker) });
        var judgement = VisionDefectJudge.Judge(set, new[] { new VisionDefectGrade("严重") });
        Assert.AreEqual(EVisionDefectVerdict.Incomplete, judgement.Verdict);
        Assert.IsFalse(judgement.Passed); StringAssert.Contains(judgement.Reason, "模型未加载");
    }

    /// <summary>诊断记录来源：只取缺陷角色且有范围的记录，面积用实测面积。</summary>
    [TestMethod]
    public void FromFindings_UsesDefectEvidenceOnly()
    {
        var set = VisionDefectSet.FromFindings("f", EAlgorithmStatus.Completed, new[]
        {
            new QualityFinding("info", "覆盖", EQualityFindingKind.Information, new PixelBounds(0, 0, 10, 10)),
            new QualityFinding("anomaly", "异常", EQualityFindingKind.Defect, new PixelBounds(10, 20, 8, 4), 20)
        }, score: .8);
        var d = set.Defects.Single();
        Assert.AreEqual("anomaly", d.Code); Assert.AreEqual(20, d.AreaPixels); Assert.AreEqual(8, d.Length); Assert.AreEqual(4, d.Width);
        Assert.AreEqual(.8, d.Score); Assert.AreEqual(14, d.CenterX); Assert.AreEqual(22, d.CenterY);
    }

    /// <summary>显示：超限等级红、未超限等级橙、可忽略绿。</summary>
    [TestMethod]
    public void DisplayTonesFollowVerdict()
    {
        var set = Set((5, 5, 10, 10), (40, 5, 4, 4), (70, 5, 1, 1));
        var judgement = VisionDefectJudge.Judge(set, new[] { new VisionDefectGrade("严重", minimumArea: 50), new VisionDefectGrade("轻微", minimumArea: 9, allowedCount: 5) });
        CollectionAssert.AreEqual(new[] { EVisionDisplayTone.Ng, EVisionDisplayTone.Warning, EVisionDisplayTone.Ok }, judgement.DisplayItems.Select(i => i.Tone).ToArray());
    }

    /// <summary>等级配置校验。</summary>
    [TestMethod]
    public void GradeValidation()
    {
        Assert.ThrowsExactly<ArgumentException>(() => new VisionDefectGrade(""));
        Assert.ThrowsExactly<ArgumentException>(() => new VisionDefectGrade("a", minimumArea: -1));
        Assert.ThrowsExactly<ArgumentException>(() => new VisionDefectGrade("a", allowedCount: -1));
        Assert.ThrowsExactly<ArgumentException>(() => VisionDefectJudge.Judge(Set(), new[] { new VisionDefectGrade("a"), new VisionDefectGrade("a") }));
    }
}
