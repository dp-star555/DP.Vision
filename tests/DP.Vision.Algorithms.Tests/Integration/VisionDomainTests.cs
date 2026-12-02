using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Algorithms.Tests;

/// <summary>每个能力都归入七个域之一，能力 Id 唯一。</summary>
[TestClass]
public sealed class VisionDomainTests
{
    /// <summary>能力分类只能是 <see cref="VisionDomains.All"/> 中的值。</summary>
    [TestMethod]
    public void EveryCapability_BelongsToOneOfSevenDomains()
    {
        var capabilities = typeof(VisionDomains).Assembly.GetTypes()
            .Select(t => (Type: t, Capability: (VisionCapabilityAttribute?)Attribute.GetCustomAttribute(t, typeof(VisionCapabilityAttribute))))
            .Where(x => x.Capability != null).ToArray();
        Assert.IsTrue(capabilities.Length >= 35);
        Assert.AreEqual(7, VisionDomains.All.Count);
        foreach (var (type, capability) in capabilities)
            CollectionAssert.Contains(VisionDomains.All.ToArray(), capability!.Category, type.Name);
        Assert.AreEqual(capabilities.Length, capabilities.Select(x => x.Capability!.Id).Distinct(StringComparer.Ordinal).Count());
        foreach (var domain in VisionDomains.All)
            Assert.IsTrue(capabilities.Any(x => x.Capability!.Category == domain), $"域“{domain}”还没有任何能力。");
    }
}
