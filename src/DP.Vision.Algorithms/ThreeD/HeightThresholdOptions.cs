using System;

namespace DP.Vision.Algorithms;

/// <summary>高度阈值。下限、上限都包含边界；为 null 表示该侧不限。</summary>
public sealed class HeightThresholdOptions
{
    /// <summary>下限。</summary>
    public double? Lower { get; set; }
    /// <summary>上限。</summary>
    public double? Upper { get; set; }
    /// <summary>基准面；null 时直接比较 Z。</summary>
    public VisionPlane? Reference { get; set; }
    /// <summary>改为选出无效点（NaN），此时忽略上下限。</summary>
    public bool SelectInvalid { get; set; }

    /// <summary>检查参数。</summary>
    public void Validate()
    {
        if (SelectInvalid) return;
        if (Lower is null && Upper is null) throw new ArgumentException("至少给出下限或上限。");
        if (Lower is double lo && (double.IsNaN(lo) || double.IsInfinity(lo)) || Upper is double hi && (double.IsNaN(hi) || double.IsInfinity(hi)))
            throw new ArgumentException("阈值必须是有限数。");
        if (Lower > Upper) throw new ArgumentException("下限不能大于上限。");
        if (Reference != null && Reference.NormalZ < 1e-6) throw new ArgumentException("基准面不能是竖直面。");
    }
}
