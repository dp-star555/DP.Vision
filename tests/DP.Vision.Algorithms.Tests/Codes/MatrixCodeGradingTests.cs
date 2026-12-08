using System;
using System.Linq;
using DP.Vision.Conformance;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Algorithms.Tests;

/// <summary>中立 ISO/IEC 15415 分级规则与 QR / Data Matrix 码字结构（不经过图像引擎，直接给反射率函数）。</summary>
[TestClass]
public sealed class MatrixCodeGradingTests
{
    private const double Module = 10, Left = 40, Top = 30;

    private static BarcodeModuleGrid Grid(int rows, int columns, bool[] modules, double stretchX = 1) =>
        new(rows, columns, new[] { Left, Top, Left + columns * Module * stretchX, Top, Left + columns * Module * stretchX, Top + rows * Module, Left, Top + rows * Module }, modules);

    /// <summary>理想印刷：模块 dark/light 反射率，外面是 light 的静区。</summary>
    private static Func<double, double, double> Print(int rows, int columns, bool[] modules, double dark, double light, double stretchX = 1) => (x, y) =>
    {
        int c = (int)Math.Floor((x - Left) / (Module * stretchX)), r = (int)Math.Floor((y - Top) / Module);
        return r >= 0 && c >= 0 && r < rows && c < columns && modules[r * columns + c] ? dark : light;
    };

    private static (double Overall, BarcodeGradeParameter[] Parameters) GradeDataMatrix(bool[] printed, double dark = 5, double light = 90, double stretchX = 1)
    {
        var symbol = ConformanceDataMatrix.MultiRegion36;
        var structure = DataMatrixDecoder.Analyze(printed, symbol.Rows, symbol.Columns)!;
        var (overall, parameters) = MatrixCodeGrading.Grade(Grid(symbol.Rows, symbol.Columns, printed, stretchX), structure, Print(symbol.Rows, symbol.Columns, printed, dark, light, stretchX));
        return (overall, parameters.ToArray());
    }

    private static double GradeOf(BarcodeGradeParameter[] parameters, string id) => parameters.Single(p => p.Id == id).Grade;

    /// <summary>理想印刷：全部参数为 A，网格无偏差，未用纠错量为 1。</summary>
    [TestMethod]
    public void IdealPrint_IsGradeA()
    {
        var (overall, parameters) = GradeDataMatrix(ConformanceDataMatrix.MultiRegion36.Modules);
        Assert.AreEqual(4, overall, string.Join("; ", parameters.Select(p => p.ToString())));
        CollectionAssert.AreEqual(MatrixCodeGrading.ParameterIds.ToArray(), parameters.Select(p => p.Id).ToArray());
        Assert.AreEqual(85, parameters.Single(p => p.Id == MatrixCodeGrading.SymbolContrast).Value!.Value, 1e-6);
        Assert.AreEqual(1, parameters.Single(p => p.Id == MatrixCodeGrading.UnusedErrorCorrection).Value!.Value, 1e-9);
        Assert.IsTrue(parameters.Single(p => p.Id == MatrixCodeGrading.GridNonuniformity).Value!.Value < .1);
    }

    /// <summary>反差 30%：符号反差 D，总等级 D。</summary>
    [TestMethod]
    public void LowContrast_IsGradeD()
    {
        var (overall, parameters) = GradeDataMatrix(ConformanceDataMatrix.MultiRegion36.Modules, 40, 70);
        Assert.AreEqual(1, GradeOf(parameters, MatrixCodeGrading.SymbolContrast));
        Assert.AreEqual(1, overall);
    }

    /// <summary>
    /// 36×36 有 42 个纠错码字：翻转 12 个码字里各一个模块，纠错用掉 2×12/42，未用纠错量 ≈ 0.43 为 C；
    /// 这些码字颜色错误，反射率余量同样按码字分级为 C；调制比不看颜色，仍为 A。
    /// </summary>
    [TestMethod]
    public void CodewordErrors_LowerUnusedErrorCorrectionAndMargin()
    {
        var symbol = ConformanceDataMatrix.MultiRegion36;
        var structure = DataMatrixDecoder.Analyze(symbol.Modules, symbol.Rows, symbol.Columns)!;
        var printed = (bool[])symbol.Modules.Clone();
        for (int k = 0; k < 12; k++) printed[structure.Codewords[k * 7][3]] ^= true;
        var (_, parameters) = GradeDataMatrix(printed);
        Assert.AreEqual(1 - 24.0 / 42, parameters.Single(p => p.Id == MatrixCodeGrading.UnusedErrorCorrection).Value!.Value, 1e-9);
        Assert.AreEqual(2, GradeOf(parameters, MatrixCodeGrading.UnusedErrorCorrection));
        Assert.AreEqual(2, GradeOf(parameters, MatrixCodeGrading.ReflectanceMargin));
        Assert.AreEqual(4, GradeOf(parameters, MatrixCodeGrading.Modulation));
    }

    /// <summary>左实线 L1 断 4 个模块（36 个中 11%）：固定图形损伤 C。</summary>
    [TestMethod]
    public void FinderDamage_LowersFixedPatternDamage()
    {
        var printed = (bool[])ConformanceDataMatrix.MultiRegion36.Modules.Clone();
        foreach (int r in new[] { 5, 6, 20, 21 }) printed[r * 36] = false;
        var (_, parameters) = GradeDataMatrix(printed);
        Assert.AreEqual(2, GradeOf(parameters, MatrixCodeGrading.FixedPatternDamage));
    }

    /// <summary>模块横向拉长 10%：轴向不均匀度 ≈ 0.095，为 C。</summary>
    [TestMethod]
    public void StretchedModules_LowerAxialNonuniformity()
    {
        var (_, parameters) = GradeDataMatrix(ConformanceDataMatrix.MultiRegion36.Modules, stretchX: 1.1);
        Assert.AreEqual(.1 / 1.05, parameters.Single(p => p.Id == MatrixCodeGrading.AxialNonuniformity).Value!.Value, 1e-6);
        Assert.AreEqual(2, GradeOf(parameters, MatrixCodeGrading.AxialNonuniformity));
    }

    /// <summary>QR 结构：读格式信息、纠错块与固定图形；理想印刷为 A，误码保护（1-M 为 2）计入未用纠错量。</summary>
    [TestMethod]
    public void QrStructure_IsGradeA()
    {
        int n = ConformanceQrCode.Dimension;
        var modules = Enumerable.Range(0, n * n).Select(i => ConformanceQrCode.Modules[i / n][i % n] == '#').ToArray();
        var structure = QrCodeStructure.Analyze(modules, n)!;
        CollectionAssert.AreEqual(modules, structure.IdealModules.ToArray());
        Assert.AreEqual(26, structure.Codewords.Count);
        var block = structure.Blocks.Single();
        Assert.AreEqual(10, block.EccCodewords);
        Assert.AreEqual(2, block.MisdecodeProtection);
        var (overall, parameters) = MatrixCodeGrading.Grade(new BarcodeModuleGrid(n, new[] { Left, Top, Left + n * Module, Top, Left + n * Module, Top + n * Module, Left, Top + n * Module }, modules),
            structure, Print(n, n, modules, 5, 90));
        Assert.AreEqual(4, overall, string.Join("; ", parameters.Select(p => p.ToString())));

        // 两个码字出错：纠正 2 个，未用纠错量 1 − 4/8 = 0.5（B）。
        var damaged = (bool[])modules.Clone();
        damaged[structure.Codewords[0][0]] ^= true; damaged[structure.Codewords[20][5]] ^= true;
        var repaired = QrCodeStructure.Analyze(damaged, n)!;
        Assert.AreEqual(2, repaired.Blocks.Single().CorrectedErrors);
        CollectionAssert.AreEqual(modules, repaired.IdealModules.ToArray());
    }

    /// <summary>参数名称有中文。</summary>
    [TestMethod]
    public void ParameterNames_AreLocalized()
    {
        Assert.AreEqual("固定图形损伤", new BarcodeGradeParameter(MatrixCodeGrading.FixedPatternDamage, null, 4).Name);
        Assert.AreEqual("符号反差", new BarcodeGradeParameter(MatrixCodeGrading.SymbolContrast, 50, 2).Name);
    }
}
