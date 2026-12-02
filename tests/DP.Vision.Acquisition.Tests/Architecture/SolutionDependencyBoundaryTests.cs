using System;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Acquisition.Tests;

/// <summary>
/// 工程级依赖边界：测的是**声明**方向，不是编译产物方向。
/// <para>
/// 为什么必须单独测声明：Roslyn 只为**实际用到**的引用写出 <c>AssemblyRef</c>，
/// 所以"加了 <c>ProjectReference</c> 却没用到"在程序集引用清单里完全看不见——
/// 但它照样会把对方整条依赖链拷进每个消费者的输出目录。实测过：把
/// <c>DP.Vision.Acquisition.Runtime</c> 的引用加回 <c>DP.Vision.UI.csproj</c>，
/// 基于程序集引用的断言**全绿**（两个 TFM 各 1206 例 0 失败）。
/// </para>
/// <para>
/// 因此这里直接读 <c>.csproj</c> **全文**（去掉 XML 注释）而不是只看 <c>ProjectReference</c> 元素，
/// 这样 <c>&lt;Reference HintPath=…&gt;</c> / <c>PackageReference</c> 之类绕道也拦得住。
/// </para>
/// </summary>
[TestClass]
public sealed class SolutionDependencyBoundaryTests
{
    /// <summary>被禁止的依赖声明：工程文件 → 不得出现的片段 → 理由。</summary>
    private static readonly (string Project, string Forbidden, string Reason)[] Rules =
    {
        (
            "src/DP.Vision.UI/DP.Vision.UI.csproj",
            "DP.Vision.Acquisition",
            "平台中立的 UI 套件（画布 / ROI / 结果浏览器）不得依赖采集层；"
            + "否则只想画图的宿主会被拖上整条采集运行时。"),
        (
            "src/DP.Vision.Acquisition.Management/DP.Vision.Acquisition.Management.csproj",
            "DP.Vision.UI",
            "采集管理层是采集运行时之上的编排视图，不得反过来依赖宿主侧的 UI 套件。"),
        (
            "src/DP.Vision.Acquisition.WinForms/DP.Vision.Acquisition.WinForms.csproj",
            "DP.Vision.UI",
            "采集会话视图只依赖采集管理层，不依赖平台中立 UI 套件。"),
        (
            "src/DP.Vision.Acquisition.WinForms/DP.Vision.Acquisition.WinForms.csproj",
            "DP.WorkFlow",
            "DP.Vision 不认识 Workflow。"),

        // 采集与算子是两条互不依赖的线：相机驱动不引用算子，算子引擎不引用采集。
        (Abstractions, "DP.Vision.Algorithms", SeparateLines),
        (Basler, "DP.Vision.Algorithms", SeparateLines),
        (HalconCamera, "DP.Vision.Algorithms", SeparateLines),
        (Contracts, "DP.Vision.Acquisition", SeparateLines),
        (Managed, "DP.Vision.Acquisition", SeparateLines),
        (OpenCv, "DP.Vision.Acquisition", SeparateLines),
        (HalconAlgorithms, "DP.Vision.Acquisition", SeparateLines),
        (PPOcr, "DP.Vision.Acquisition", SeparateLines),

        // 契约层不绑定任何厂商 SDK；SDK 只出现在各自的实现工程里。
        (Abstractions, "Pylon", NoVendorInContracts),
        (Abstractions, "halcon", NoVendorInContracts),
        (Contracts, "OpenCvSharp", NoVendorInContracts),
        (Contracts, "halcon", NoVendorInContracts),
        (Contracts, "OnnxRuntime", NoVendorInContracts),
        (Contracts, "ZXing", NoVendorInContracts),
        (Managed, "OpenCvSharp", "托管实现不依赖原生库，才能在任何平台上作为默认实现。"),
        (Managed, "halcon", "托管实现不依赖原生库，才能在任何平台上作为默认实现。"),

        // 引擎之间互不引用：换掉一个引擎不影响另一个。
        (OpenCv, "DP.Vision.Halcon", Engines),
        (OpenCv, "DP.Vision.Algorithms.Managed", Engines),
        (HalconAlgorithms, "OpenCvSharp", Engines),
        (HalconAlgorithms, "DP.Vision.OpenCv", Engines),
        (HalconAlgorithms, "DP.Vision.Algorithms.Managed", Engines),
        (Managed, "DP.Vision.OpenCv", Engines),
        (PPOcr, "DP.Vision.OpenCv", Engines),

        // 工具层只组合契约里的算子，引擎由调用方注入：不引用任何引擎、SDK 或采集。
        (Tools, "DP.Vision.Algorithms.Managed", ToolLayer),
        (Tools, "DP.Vision.OpenCv", ToolLayer),
        (Tools, "DP.Vision.Halcon", ToolLayer),
        (Tools, "DP.Vision.PPOcr", ToolLayer),
        (Tools, "OpenCvSharp", ToolLayer),
        (Tools, "halcon", ToolLayer),
        (Tools, "DP.Vision.Acquisition", SeparateLines),
        (Tools, "DP.WorkFlow", "DP.Vision 不认识 Workflow。")
    };

    private const string Abstractions = "src/DP.Vision.Acquisition.Abstractions/DP.Vision.Acquisition.Abstractions.csproj";
    private const string Basler = "src/DP.Vision.Basler/DP.Vision.Basler.csproj";
    private const string HalconCamera = "src/DP.Vision.Halcon/DP.Vision.Halcon.csproj";
    private const string Contracts = "src/DP.Vision.Algorithms/DP.Vision.Algorithms.csproj";
    private const string Managed = "src/DP.Vision.Algorithms.Managed/DP.Vision.Algorithms.Managed.csproj";
    private const string OpenCv = "src/DP.Vision.OpenCv/DP.Vision.OpenCv.csproj";
    private const string HalconAlgorithms = "src/DP.Vision.Halcon.Algorithms/DP.Vision.Halcon.Algorithms.csproj";
    private const string PPOcr = "src/DP.Vision.PPOcr.Onnx/DP.Vision.PPOcr.Onnx.csproj";
    private const string Tools = "src/DP.Vision.Tools/DP.Vision.Tools.csproj";
    private const string ToolLayer = "工具层只组合算子契约，具体引擎由调用方注入；引用某个引擎会让工具绑死在它上面。";
    private const string SeparateLines = "采集与算子互不依赖：只用相机的宿主不被拖上算子引擎，只跑算子的宿主不被拖上相机 SDK。";
    private const string NoVendorInContracts = "契约层不绑定厂商 SDK，否则所有实现和宿主都被迫部署该 SDK。";
    private const string Engines = "引擎之间互不引用，换掉或不部署某个引擎不影响其他引擎。";

    /// <summary>DP.Vision 核心只认识图像和几何，不认识上层任何一条线。</summary>
    [TestMethod]
    public void CoreProject_DependsOnNothingAbove()
    {
        var path = Path.Combine(FindRepositoryRoot(), "src", "DP.Vision", "DP.Vision.csproj");
        var text = ReadDeclarations(path);
        Assert.IsTrue(text.IndexOf("<Project", StringComparison.Ordinal) >= 0, "读到的不是工程文件：" + path);
        foreach (var forbidden in new[] { "ProjectReference", "DP.Vision.Acquisition", "DP.Vision.Algorithms", "DP.Vision.UI", "OpenCvSharp", "halcon", "Pylon" })
            Assert.IsTrue(text.IndexOf(forbidden, StringComparison.OrdinalIgnoreCase) < 0, "DP.Vision 核心工程出现了 " + forbidden);
    }

    /// <summary>上述工程文件的依赖声明里不得出现被禁片段。</summary>
    [TestMethod]
    public void ProjectFiles_DoNotDeclareForbiddenDependencies()
    {
        var root = FindRepositoryRoot();
        foreach (var rule in Rules)
        {
            var path = Path.Combine(root, rule.Project.Replace('/', Path.DirectorySeparatorChar));
            Assert.IsTrue(File.Exists(path), "找不到工程文件：" + path);

            var text = ReadDeclarations(path);

            // 反例保护：确认真的读到了工程文件内容，否则"零命中"可能只是读了个空文件。
            Assert.IsTrue(
                text.IndexOf("<ProjectReference", StringComparison.Ordinal) >= 0,
                "工程文件里没有任何 ProjectReference，扫描可能失效：" + path);

            Assert.IsTrue(
                text.IndexOf(rule.Forbidden, StringComparison.OrdinalIgnoreCase) < 0,
                rule.Project + " 的依赖声明里出现了 " + rule.Forbidden + "：" + rule.Reason);
        }
    }

    /// <summary>读工程文件全文并去掉 XML 注释：注释里提到某个库（例如说明为什么不依赖它）不算依赖声明。</summary>
    private static string ReadDeclarations(string path) =>
        Regex.Replace(File.ReadAllText(path), "<!--.*?-->", string.Empty, RegexOptions.Singleline);

    /// <summary>从测试输出目录向上找到含 <c>DP.Vision.sln</c> 的仓库根。</summary>
    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "DP.Vision.sln")))
                return directory.FullName;
            directory = directory.Parent;
        }

        throw new InvalidOperationException(
            "从 " + AppContext.BaseDirectory + " 向上找不到 DP.Vision.sln，无法定位工程文件。");
    }
}
