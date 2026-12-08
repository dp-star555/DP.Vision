using System;
using System.Collections.Generic;
using System.Linq;
using DP.Vision.Algorithms;
using DP.Vision.Conformance;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Algorithms.Tests;

/// <summary>扫描线解码规则与 ISO 15416 单线分级。</summary>
[TestClass]
public sealed class LinearBarcodeDecoderTests
{
    /// <summary>按元素宽度生成灰度剖面：左右各 quiet 个模块静区，每模块 module 个采样，面积积分抗锯齿；growth 为条宽增量（模块）。</summary>
    internal static float[] Profile(double[] widths, double module = 3, double quiet = 12, double growth = 0, float light = 230, float dark = 25, double offset = .37)
    {
        double total = widths.Sum() + 2 * quiet;
        int n = (int)Math.Ceiling(total * module) + 2;
        var bars = new List<(double, double)>();
        double s = quiet;
        for (int i = 0; i < widths.Length; i++)
        {
            if (i % 2 == 0) bars.Add(((s - growth / 2) * module + offset, (s + widths[i] + growth / 2) * module + offset));
            s += widths[i];
        }
        var profile = new float[n];
        for (int i = 0; i < n; i++)
        {
            double cover = 0;
            foreach (var (a, b) in bars) cover += Math.Max(0, Math.Min(i + 1, b) - Math.Max(i, a));
            profile[i] = (float)(light + (dark - light) * Math.Min(1, cover));
        }
        return profile;
    }

    private static LinearScanDecode One(float[] profile, string context = "")
    {
        var all = LinearBarcodeDecoder.Decode(profile);
        Assert.AreEqual(1, all.Count, context + " " + string.Join(",", all.Select(d => d.Format + ":" + d.Text)));
        return all[0];
    }

    /// <summary>EAN 校验位：经典示例 590123412345 → 7。</summary>
    [TestMethod]
    public void EanCheckDigit_MatchesStandardExample()
    {
        Assert.AreEqual(7, ConformanceLinearCodes.EanCheck("590123412345"));
        var d = One(Profile(ConformanceLinearCodes.EanWidths("590123412345", out var full)));
        Assert.AreEqual("5901234123457", full);
        Assert.AreEqual("5901234123457", d.Text);
        Assert.AreEqual(LinearBarcodeDecoder.Ean13, d.Format);
    }

    /// <summary>首位 0 的 EAN-13 报告为 UPC-A（12 位）。</summary>
    [TestMethod]
    public void LeadingZeroEan_IsUpcA()
    {
        var d = One(Profile(ConformanceLinearCodes.EanWidths("036000291452", out _)));
        Assert.AreEqual(LinearBarcodeDecoder.UpcA, d.Format);
        Assert.AreEqual("036000291452".Substring(1) + ConformanceLinearCodes.EanCheck("036000291452"), d.Text);
    }

    /// <summary>各码制解码；正反方向；位置和模块宽度。</summary>
    [TestMethod]
    public void DecodesAllSymbologies_BothDirections()
    {
        var cases = new (double[] Widths, string Text, string Format)[]
        {
            (ConformanceLinearCodes.Code128Widths("Hello, World!"), "Hello, World!", LinearBarcodeDecoder.Code128),
            (ConformanceLinearCodes.Code128Widths("20261206"), "20261206", LinearBarcodeDecoder.Code128),
            (ConformanceLinearCodes.Code39Widths("CODE 39"), "CODE 39", LinearBarcodeDecoder.Code39),
            (ConformanceLinearCodes.Code93Widths("CODE-93"), "CODE-93", LinearBarcodeDecoder.Code93),
            // 全 ASCII：(+)O(+)K = "ok"，(%)K = '['。
            (ConformanceLinearCodes.Code93Widths("dOdKbK"), "ok[", LinearBarcodeDecoder.Code93),
            (ConformanceLinearCodes.ItfWidths("00123456"), "00123456", LinearBarcodeDecoder.Itf),
            (ConformanceLinearCodes.EanWidths("1234567", out var ean8), ean8, LinearBarcodeDecoder.Ean8),
        };
        foreach (var c in cases)
        {
            var profile = Profile(c.Widths, 2.5);
            var d = One(profile);
            Assert.AreEqual(c.Text, d.Text, c.Format);
            Assert.AreEqual(c.Format, d.Format);
            Assert.IsFalse(d.Reversed);
            Assert.AreEqual(12 * 2.5 + .37, d.Start, .3, c.Format + " 起点");
            Assert.AreEqual((12 + c.Widths.Sum()) * 2.5 + .37, d.End, .3, c.Format + " 终点");
            var reversed = One(profile.Reverse().ToArray());
            Assert.AreEqual(c.Text, reversed.Text, c.Format + " 反向");
            Assert.IsTrue(reversed.Reversed);
        }
    }

    /// <summary>印刷增宽（条宽 +0.35 模块）与 1.6 采样/模块的细码仍能解码。</summary>
    [TestMethod]
    public void ToleratesBarGrowthAndFineModules()
    {
        var widths = ConformanceLinearCodes.Code128Widths("GROWTH-01");
        Assert.AreEqual("GROWTH-01", One(Profile(widths, 3, growth: .35), "128 增宽").Text);
        Assert.AreEqual("GROWTH-01", One(Profile(widths, 1.6), "128 细码").Text);
        Assert.AreEqual("GROWTH-01", One(Profile(ConformanceLinearCodes.Code39Widths("GROWTH-01"), 3, growth: .35), "39 增宽").Text);
    }

    /// <summary>Code 128 字符集切换：B 中插入 C 的数字串。</summary>
    [TestMethod]
    public void Code128_SetSwitchingAndShift()
    {
        // 104(B) 'A' 'B' 99(→C) 12 34 100(→B) 'z' 98(SHIFT，下一个按 A 集：77=CR) 'q'
        var values = new List<int> { 104, 'A' - 32, 'B' - 32, 99, 12, 34, 100, 'z' - 32, 98, 77, 'q' - 32 };
        var widths = ConformanceLinearCodes.Code128FromValues(values);
        Assert.AreEqual("AB1234z\rq", One(Profile(widths)).Text);
    }

    /// <summary>校验错误、静区不足、对比度不足都不解码。</summary>
    [TestMethod]
    public void RejectsBadChecksumQuietZoneAndContrast()
    {
        var widths = ConformanceLinearCodes.Code128Widths("CHECK");
        // 把校验字符换成另一个字符（倒数第 13..8 个元素）。
        var broken = widths.ToArray();
        var replacement = new double[] { 2, 1, 2, 2, 2, 2 }; // 值 0
        Array.Copy(replacement, 0, broken, broken.Length - 13, 6);
        Assert.AreEqual(0, LinearBarcodeDecoder.Decode(Profile(broken)).Count, "校验错误");
        Assert.AreEqual(0, LinearBarcodeDecoder.Decode(Profile(widths, quiet: 2)).Count, "静区不足");
        Assert.AreEqual(0, LinearBarcodeDecoder.Decode(Profile(widths, light: 130, dark: 115)).Count, "对比度不足");
    }

    /// <summary>同一扫描线上两个码都读出。</summary>
    [TestMethod]
    public void TwoSymbolsOnOneLine()
    {
        var a = ConformanceLinearCodes.Code128Widths("ONE");
        var b = ConformanceLinearCodes.Code39Widths("TWO");
        var joined = a.Concat(new[] { 20.0 }).Concat(b).ToArray();
        var all = LinearBarcodeDecoder.Decode(Profile(joined));
        CollectionAssert.AreEqual(new[] { "ONE", "TWO" }, all.Select(d => d.Text).ToArray());
    }

    /// <summary>理想剖面分级全部为 A；低反差、污点、静区不足分别降低对应参数。</summary>
    [TestMethod]
    public void GradeScan_Parameters()
    {
        var widths = ConformanceLinearCodes.Code128Widths("ISO15416");
        static float[] Reflectance(float[] p) => p.Select(v => v * 100f / 255f).ToArray();

        var clean = LinearBarcodeGrading.GradeScan(Reflectance(Profile(widths, 4)), "ISO15416", LinearBarcodeDecoder.Code128);
        Assert.AreEqual(4, clean.Grade, string.Join(",", clean.Grades));
        Assert.IsTrue(clean.Values[6] > .9, $"可译码度 {clean.Values[6]}");

        var low = LinearBarcodeGrading.GradeScan(Reflectance(Profile(widths, 4, light: 160, dark: 100)), "ISO15416", LinearBarcodeDecoder.Code128);
        Assert.AreEqual(1, low.Grades[1], "符号反差 D");
        Assert.AreEqual(0, low.Grades[2], "Rmin > 0.5 Rmax");

        // 第一个宽空中间的暗点：缺陷度升高。
        var spotted = Profile(widths, 4);
        int center = (12 + 7 + 2) * 4; // 起始符 211214 的 4 模块空的中心
        for (int i = center - 1; i <= center + 1; i++) spotted[i] = 150;
        var defect = LinearBarcodeGrading.GradeScan(Reflectance(spotted), "ISO15416", LinearBarcodeDecoder.Code128);
        Assert.IsTrue(defect.Values[5] > .25, $"缺陷度 {defect.Values[5]}");
        Assert.IsTrue(defect.Grades[5] < 4);

        var tight = LinearBarcodeGrading.GradeScan(Reflectance(Profile(widths, 4, quiet: 6)), "ISO15416", LinearBarcodeDecoder.Code128);
        Assert.AreEqual(4, tight.Grades[0], "5X 以上静区可以译码");
        Assert.AreEqual(0, tight.Grades[7], "但不满足 10X 静区要求");

        var wrong = LinearBarcodeGrading.GradeScan(Reflectance(Profile(widths, 4)), "OTHER", LinearBarcodeDecoder.Code128);
        Assert.AreEqual(0, wrong.Grade);
    }

    /// <summary>平均等级换算字母。</summary>
    [TestMethod]
    public void Letters()
    {
        CollectionAssert.AreEqual(new[] { "A", "B", "C", "D", "F" }, new[] { 3.5, 2.5, 1.5, .5, .49 }.Select(LinearBarcodeGrading.Letter).ToArray());
    }
}
