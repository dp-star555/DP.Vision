using System;
using System.Linq;
using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Algorithms.Tests;

/// <summary>多模板分类规则：按类别取最高分，须达标且领先最小分差。</summary>
[TestClass]
public sealed class TemplateClassificationTests
{
    private static TemplatePoseResult Result(double score, bool found, string frame = "f") => new(frame, "t", score,
        found ? new TemplatePoseTransform(20, 10, new PointD(50, 40), 0, 1) : null, new TemplateReference(10, 5, 0, "r"));

    [TestMethod]
    public void BestFoundClassWins_SameLabelTemplatesMerge()
    {
        var result = TemplateClassification.Classify("f", new[]
        {
            ("A", Result(.91, true)), ("B", Result(.70, false)), ("A", Result(.95, true)), ("C", Result(.80, false)),
        }, .1);
        Assert.AreEqual(EAlgorithmStatus.Completed, result.Status, result.Summary);
        Assert.AreEqual("A", result.Label);
        Assert.AreEqual(.95, result.Score, 1e-12);
        Assert.AreEqual(.15, result.Margin, 1e-12);
        CollectionAssert.AreEqual(new[] { "A", "C", "B" }, result.Classes.Select(c => c.Label).ToArray());
        Assert.AreEqual(.95, result.Match!.Score, 1e-12);
        Assert.IsTrue(result.DisplayItems.Count > 0);
    }

    [TestMethod]
    public void CloseSecond_IsAmbiguous()
    {
        var result = TemplateClassification.Classify("f", new[] { ("A", Result(.93, true)), ("B", Result(.90, true)) }, .05);
        Assert.AreEqual(EAlgorithmStatus.InsufficientEvidence, result.Status);
        Assert.AreEqual("ambiguous", result.ReasonCode);
        Assert.AreEqual("", result.Label);
        Assert.IsNull(result.Match);
        Assert.AreEqual(.03, result.Margin, 1e-12);
        StringAssert.Contains(result.Summary, "无法区分");
    }

    [TestMethod]
    public void NothingFound_IsNoMatch()
    {
        var result = TemplateClassification.Classify("f", new[] { ("A", Result(.6, false)), ("B", Result(.5, false)) }, 0);
        Assert.AreEqual("no_match", result.ReasonCode);
        Assert.AreEqual(.6, result.Score, 1e-12);
        Assert.AreEqual(0, result.DisplayItems.Count);
    }

    [TestMethod]
    public void SingleClass_MarginIsItsScore_AndInputsAreValidated()
    {
        Assert.AreEqual(.9, TemplateClassification.Classify("f", new[] { ("A", Result(.9, true)) }, .5).Margin, 1e-12);
        Assert.ThrowsExactly<ArgumentException>(() => TemplateClassification.Classify("f", new[] { ("A", Result(.9, true, "other")) }, 0));
        Assert.ThrowsExactly<ArgumentException>(() => TemplateClassification.Classify("f", new[] { (" ", Result(.9, true)) }, 0));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => TemplateClassification.Classify("f", new[] { ("A", Result(.9, true)) }, 2));
    }
}
