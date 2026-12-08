using System;
using System.Globalization;

namespace DP.Vision;

/// <summary>三维点，单位由所属点云或高度图的 <c>Unit</c> 决定（通常为毫米）。坐标为右手系，Z 为高度方向。</summary>
public readonly struct Point3D : IEquatable<Point3D>
{
    /// <summary>创建三维点；允许 NaN，表示无效点（有序点云中的空洞）。</summary>
    /// <param name="x">X。</param><param name="y">Y。</param><param name="z">Z（高度）。</param>
    public Point3D(double x, double y, double z) { X = x; Y = y; Z = z; }
    /// <summary>X 坐标。</summary>
    public double X { get; }
    /// <summary>Y 坐标。</summary>
    public double Y { get; }
    /// <summary>Z 坐标（高度）。</summary>
    public double Z { get; }
    /// <summary>三个分量都是有限值。</summary>
    public bool IsValid => !double.IsNaN(X) && !double.IsInfinity(X) && !double.IsNaN(Y) && !double.IsInfinity(Y) && !double.IsNaN(Z) && !double.IsInfinity(Z);
    /// <summary>到另一点的欧氏距离。</summary><param name="other">另一点。</param><returns>距离。</returns>
    public double DistanceTo(Point3D other) { double dx = X - other.X, dy = Y - other.Y, dz = Z - other.Z; return Math.Sqrt(dx * dx + dy * dy + dz * dz); }
    /// <inheritdoc/>
    public bool Equals(Point3D other) => X.Equals(other.X) && Y.Equals(other.Y) && Z.Equals(other.Z);
    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is Point3D p && Equals(p);
    /// <inheritdoc/>
    public override int GetHashCode() { unchecked { return (X.GetHashCode() * 397 ^ Y.GetHashCode()) * 397 ^ Z.GetHashCode(); } }
    /// <inheritdoc/>
    public override string ToString() => string.Format(CultureInfo.InvariantCulture, "({0:G6}, {1:G6}, {2:G6})", X, Y, Z);
    /// <summary>相等。</summary><param name="a">左。</param><param name="b">右。</param><returns>是否相等。</returns>
    public static bool operator ==(Point3D a, Point3D b) => a.Equals(b);
    /// <summary>不等。</summary><param name="a">左。</param><param name="b">右。</param><returns>是否不等。</returns>
    public static bool operator !=(Point3D a, Point3D b) => !a.Equals(b);
}
