using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Algorithms.Tests;

/// <summary>多目标选择规则：分数门槛、降序、重叠抑制、数量上限；结果对象暴露全部匹配。</summary>
[TestClass]
public sealed class TemplatePoseSelectionTests
{
    private static TemplatePoseTransform At(double x, double y, double degrees = 0) => new TemplatePoseTransform(20, 10, new PointD(x, y), degrees * Math.PI / 180, 1);
    private static TemplatePoseOptions Options(int matches, double overlap = .5, double score = .5) => new TemplatePoseOptions(0, 0, 1, 1, score, maximumMatches: matches, maximumOverlap: overlap);

    /// <summary>低于门槛的丢弃，其余按分数从高到低。</summary>
    [TestMethod]
    public void FiltersByScoreAndSortsDescending()
    {
        var selected = TemplatePoseSelection.Select(new[] { (At(0, 0), .6), (At(100, 0), .9), (At(200, 0), .4) }, Options(5));
        CollectionAssert.AreEqual(new[] { .9, .6 }, selected.Select(s => s.Score).ToArray());
    }

    /// <summary>与已选匹配框重叠超过较小者面积的比例时丢弃低分者；恰好在比例上保留。</summary>
    [TestMethod]
    public void SuppressesOverlapAboveRatio()
    {
        // 20×10 的框：横移 5 → 重叠 15/20 = 0.75；横移 10 → 0.5（等于上限，保留）。
        var selected = TemplatePoseSelection.Select(new[] { (At(0, 0), .9), (At(5, 0), .8), (At(10, 0), .7) }, Options(5));
        CollectionAssert.AreEqual(new[] { .9, .7 }, selected.Select(s => s.Score).ToArray());
        Assert.AreEqual(.75, TemplatePoseSelection.OverlapRatio(At(0, 0), At(5, 0)), 1e-9);
        Assert.AreEqual(0, TemplatePoseSelection.OverlapRatio(At(0, 0), At(30, 0)), 1e-9);
    }

    /// <summary>旋转框按真实多边形求交：十字交叉的两个 20×10 框重叠 10×10，占较小者 0.5。</summary>
    [TestMethod]
    public void RotatedOverlapUsesPolygonIntersection()
    {
        Assert.AreEqual(.5, TemplatePoseSelection.OverlapRatio(At(0, 0), At(0, 0, 90)), 1e-9);
    }

    /// <summary>数量上限；上限为 1 时只留最佳。</summary>
    [TestMethod]
    public void RespectsMaximumMatches()
    {
        var candidates = Enumerable.Range(0, 6).Select(i => (At(i * 50, 0), .5 + i * .05)).ToArray();
        Assert.AreEqual(3, TemplatePoseSelection.Select(candidates, Options(3)).Count);
        var best = TemplatePoseSelection.Select(candidates, Options(1));
        Assert.AreEqual(1, best.Count); Assert.AreEqual(.75, best[0].Score, 1e-12);
    }

    /// <summary>结果对象：Count/Matches 与单结果成员一致，第一个为最佳，序号从 0 开始。</summary>
    [TestMethod]
    public void ResultExposesAllMatches()
    {
        var reference = new TemplateReference(10, 5, 0, "r");
        var result = TemplatePoseResult.Create("f", "t", .9, new[] { (At(100, 50), .9), (At(30, 20, 90), .8) }, reference);
        Assert.IsTrue(result.Found); Assert.AreEqual(2, result.Count);
        Assert.AreEqual(100, result.CenterX, 1e-9); Assert.AreEqual(result.Matches[0].CenterX, result.CenterX, 1e-9);
        Assert.AreEqual(1, result.Matches[1].Index); Assert.AreEqual(90, result.Matches[1].AngleDegrees, 1e-9);
        Assert.AreEqual(30, result.Matches[1].ReferenceX, 1e-9); Assert.AreEqual(20, result.Matches[1].ReferenceY, 1e-9);
        var none = new TemplatePoseResult("f", "t", .3, null, reference);
        Assert.IsFalse(none.Found); Assert.AreEqual(0, none.Count); Assert.AreEqual(0, none.Matches.Count);
    }
}
