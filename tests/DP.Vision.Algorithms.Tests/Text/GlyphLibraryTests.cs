using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Algorithms.Tests;

/// <summary>字符参考图库命名规则。</summary>
[TestClass]
public sealed class GlyphLibraryTests
{
    [TestMethod]
    public void KeysFromFileNames()
    {
        Assert.AreEqual("A", GlyphLibrary.KeyOf(System.IO.Path.Combine("lib", "A.png")));
        Assert.AreEqual("7", GlyphLibrary.KeyOf("7.bmp"));
        Assert.AreEqual("a", GlyphLibrary.KeyOf("U+0061 小写a.png"));
        Assert.AreEqual("/", GlyphLibrary.KeyOf("u+002f.png"));
        Assert.AreEqual("中", GlyphLibrary.KeyOf("中.png"));
        Assert.IsNull(GlyphLibrary.KeyOf("AB.png"));
        Assert.IsNull(GlyphLibrary.KeyOf("U+12.png"));
        Assert.IsNull(GlyphLibrary.KeyOf("U+0041x.png"));
        Assert.IsNull(GlyphLibrary.KeyOf("U+0007.png"));
    }

    [TestMethod]
    public void RecommendedStemsRoundTrip()
    {
        foreach (var c in new[] { "A", "9", "a", "/", "-", "中" })
            Assert.AreEqual(c, GlyphLibrary.KeyOf(GlyphLibrary.FileStemOf(c) + ".png"));
        Assert.AreEqual("A", GlyphLibrary.FileStemOf("A"));
        Assert.AreEqual("U+0061", GlyphLibrary.FileStemOf("a"));
    }
}
