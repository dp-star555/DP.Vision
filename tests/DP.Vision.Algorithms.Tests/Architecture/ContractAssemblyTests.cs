using System;
using System.Linq;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Algorithms.Tests;

/// <summary>
/// 算子契约程序集只放接口和数据类型，不放实现。
/// </summary>
/// <remarks>
/// 引擎插件都按契约 DLL 编译；实现留在契约里，改一个算法就会改变契约版本，
/// 连带所有引擎插件。纯 C# 实现属于 <c>DP.Vision.Algorithms.Managed</c>，与 OpenCv、Halcon 同级。
/// </remarks>
[TestClass]
public sealed class ContractAssemblyTests
{
    /// <summary>契约程序集里没有任何具体类型实现能力接口，也没有算法登记模块。</summary>
    [TestMethod]
    public void ContractAssembly_ContainsNoCapabilityImplementations()
    {
        var contract = typeof(EAlgorithmStatus).Assembly;
        var capabilities = contract.GetExportedTypes()
            .Where(t => t.IsInterface && t.GetCustomAttribute<VisionCapabilityAttribute>() != null)
            .ToArray();
        // 防止"扫描到 0 个能力也算通过"的假绿。
        Assert.IsTrue(capabilities.Length > 20, $"只找到 {capabilities.Length} 个能力接口，扫描可能失效。");

        var implementations = contract.GetTypes()
            .Where(t => t.IsClass && !t.IsAbstract)
            .Where(t => typeof(IVisionAlgorithmModule).IsAssignableFrom(t) || capabilities.Any(c => c.IsAssignableFrom(t)))
            .Select(t => t.FullName)
            .ToArray();
        Assert.AreEqual(0, implementations.Length, "契约程序集里出现了实现：" + string.Join(",", implementations));
    }

    /// <summary>托管实现在独立程序集里，命名空间保持不变，调用方只需加引用。</summary>
    [TestMethod]
    public void ManagedImplementations_LiveInTheirOwnAssembly()
    {
        var managed = typeof(ManagedVisionAlgorithmModule).Assembly;
        Assert.AreEqual("DP.Vision.Algorithms.Managed", managed.GetName().Name);
        Assert.AreEqual("DP.Vision.Algorithms", typeof(CaliperMeasurer).Namespace);
        Assert.AreSame(managed, typeof(CaliperMeasurer).Assembly);
        Assert.AreNotSame(managed, typeof(ICaliperMeasurer).Assembly);
    }
}
