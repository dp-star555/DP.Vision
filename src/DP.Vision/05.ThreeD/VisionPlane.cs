using System;
using System.Globalization;

namespace DP.Vision;

/// <summary>
/// 三维平面 n·p = d，n 为单位法向。约定法向 Z 分量不小于 0（指向"上方"），因此 <see cref="SignedDistance(double, double, double)"/> 为正表示点高于平面；
/// 法向 Z 为 0 的竖直平面取 X（再 Y）分量非负。任何引擎的拟合结果都按此约定规范化，便于比较和持久化。
/// </summary>
public sealed class VisionPlane
{
    /// <summary>由法向和距离创建平面，法向会被单位化并按约定翻转符号。</summary>
    /// <param name="nx">法向X。</param><param name="ny">法向Y。</param><param name="nz">法向Z。</param><param name="d">原点到平面的有向距离（n·p = d）。</param>
    public VisionPlane(double nx, double ny, double nz, double d)
    {
        double length = Math.Sqrt(nx * nx + ny * ny + nz * nz);
        if (!(length > 1e-12) || double.IsInfinity(length) || double.IsNaN(d) || double.IsInfinity(d)) throw new ArgumentException("平面法向必须非零且为有限值。");
        nx /= length; ny /= length; nz /= length; d /= length;
        bool flip = nz < 0 || (nz == 0 && (nx < 0 || (nx == 0 && ny < 0)));
        if (flip) { nx = -nx; ny = -ny; nz = -nz; d = -d; }
        NormalX = nx; NormalY = ny; NormalZ = nz; Distance = d;
    }
    /// <summary>水平面 z = height。</summary><param name="height">高度。</param><returns>平面。</returns>
    public static VisionPlane Horizontal(double height) => new VisionPlane(0, 0, 1, height);
    /// <summary>经过一点、法向给定的平面。</summary><param name="point">平面上一点。</param><param name="nx">法向X。</param><param name="ny">法向Y。</param><param name="nz">法向Z。</param><returns>平面。</returns>
    public static VisionPlane FromPointNormal(Point3D point, double nx, double ny, double nz) => new VisionPlane(nx, ny, nz, nx * point.X + ny * point.Y + nz * point.Z);
    /// <summary>单位法向X。</summary>
    public double NormalX { get; }
    /// <summary>单位法向Y。</summary>
    public double NormalY { get; }
    /// <summary>单位法向Z（不小于0）。</summary>
    public double NormalZ { get; }
    /// <summary>n·p = d 中的 d。</summary>
    public double Distance { get; }
    /// <summary>平面相对水平面的倾角，弧度。</summary>
    public double TiltRadians => Math.Acos(Math.Min(1, NormalZ));
    /// <summary>点到平面的有向距离，正值在法向一侧（上方）。</summary><param name="x">X。</param><param name="y">Y。</param><param name="z">Z。</param><returns>有向距离。</returns>
    public double SignedDistance(double x, double y, double z) => NormalX * x + NormalY * y + NormalZ * z - Distance;
    /// <summary>点到平面的有向距离。</summary><param name="point">点。</param><returns>有向距离。</returns>
    public double SignedDistance(Point3D point) => SignedDistance(point.X, point.Y, point.Z);
    /// <summary>平面在 (x, y) 处的 Z；竖直平面返回 NaN。</summary><param name="x">X。</param><param name="y">Y。</param><returns>Z。</returns>
    public double ZAt(double x, double y) => NormalZ < 1e-12 ? double.NaN : (Distance - NormalX * x - NormalY * y) / NormalZ;
    /// <inheritdoc/>
    public override string ToString() => string.Format(CultureInfo.InvariantCulture, "n=({0:F6}, {1:F6}, {2:F6}) d={3:G6}", NormalX, NormalY, NormalZ, Distance);
}
