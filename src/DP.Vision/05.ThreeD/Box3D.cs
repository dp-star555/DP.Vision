using System;

namespace DP.Vision;

/// <summary>轴对齐三维包围盒（闭区间）。用于点云范围、裁剪盒与显示定位。</summary>
public readonly struct Box3D
{
    /// <summary>创建包围盒；各轴最小值不得大于最大值，且均为有限值。</summary>
    /// <param name="min">最小角。</param><param name="max">最大角。</param>
    public Box3D(Point3D min, Point3D max)
    {
        if (!min.IsValid || !max.IsValid) throw new ArgumentException("包围盒坐标必须是有限值。");
        if (min.X > max.X || min.Y > max.Y || min.Z > max.Z) throw new ArgumentException("包围盒最小角不能大于最大角。");
        Min = min; Max = max;
    }
    /// <summary>最小角。</summary>
    public Point3D Min { get; }
    /// <summary>最大角。</summary>
    public Point3D Max { get; }
    /// <summary>中心。</summary>
    public Point3D Center => new Point3D((Min.X + Max.X) / 2, (Min.Y + Max.Y) / 2, (Min.Z + Max.Z) / 2);
    /// <summary>对角线长度。</summary>
    public double Diagonal => Min.DistanceTo(Max);
    /// <summary>点是否在盒内（含边界）；无效点不在盒内。</summary><param name="x">X。</param><param name="y">Y。</param><param name="z">Z。</param><returns>是否包含。</returns>
    public bool Contains(double x, double y, double z) => x >= Min.X && x <= Max.X && y >= Min.Y && y <= Max.Y && z >= Min.Z && z <= Max.Z;
}
