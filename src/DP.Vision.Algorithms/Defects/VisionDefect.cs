using System;
using System.ComponentModel;

namespace DP.Vision.Algorithms;

/// <summary>
/// 一个缺陷的统一描述，与产生它的算子和引擎无关：类别、原图位置与面积、长宽、灰度对比度和可选的异常分数。
/// 判定规则（<see cref="VisionDefectJudge"/>）只看这些量，所以 Blob、动态阈值、标准样比对、异常检测等来源可以共用一套分级规则。
/// 未测量的量为 NaN。
/// </summary>
public sealed class VisionDefect
{
    private VisionDefect(string frameId, string code, RegionGeometry? region, RectD bounds, long area, PointD center,
        double length, double width, double meanGray, double contrast, double score, string grade)
    {
        if (string.IsNullOrWhiteSpace(frameId)) throw new ArgumentException("缺陷需要图像身份。", nameof(frameId));
        if (string.IsNullOrWhiteSpace(code)) throw new ArgumentException("缺陷需要类别。", nameof(code));
        if (area < 1 || bounds.Width <= 0 || bounds.Height <= 0) throw new ArgumentException("缺陷面积和范围必须为正。");
        FrameId = frameId; Code = code.Trim(); Region = region; Bounds = bounds; AreaPixels = area; Center = center;
        Length = length; Width = width; MeanGray = meanGray; Contrast = contrast; Score = score; Grade = grade ?? "";
    }

    /// <summary>由精确区域建立缺陷：面积和质心取自区域；长宽是区域沿主轴方向（面积矩）的外接矩形边长。</summary>
    /// <param name="frameId">图像身份。</param><param name="code">类别，例如“黑点”“划伤”“缺墨”。</param>
    /// <param name="region">原图区域，非空。</param>
    /// <param name="meanGray">区域内平均灰度，未测量为 NaN。</param><param name="contrast">与周围背景的平均灰度差（绝对值），未测量为 NaN。</param>
    /// <param name="score">来源给出的异常分数，没有为 NaN。</param>
    public static VisionDefect FromRegion(string frameId, string code, RegionGeometry region, double meanGray = double.NaN, double contrast = double.NaN, double score = double.NaN)
    {
        if (region == null) throw new ArgumentNullException(nameof(region));
        var blob = new BlobObservation(region);
        // 长宽取沿主轴方向的外接矩形（像素单元角点投影的极值），等效椭圆轴长对矩形会偏大约15%，不适合作为“缺陷长度”。
        double c = Math.Cos(blob.Features.OrientationRadians), s = Math.Sin(blob.Features.OrientationRadians);
        double uMin = double.MaxValue, uMax = double.MinValue, vMin = double.MaxValue, vMax = double.MinValue;
        foreach (var run in region.Runs)
            foreach (double x in new double[] { run.Start, run.EndExclusive })
                for (int dy = 0; dy <= 1; dy++)
                {
                    double y = run.Row + dy, u = x * c + y * s, v = -x * s + y * c;
                    if (u < uMin) uMin = u; if (u > uMax) uMax = u; if (v < vMin) vMin = v; if (v > vMax) vMax = v;
                }
        double length = uMax - uMin, width = vMax - vMin;
        return new VisionDefect(frameId, code, region, region.Bounds, region.AreaPixels, blob.Centroid,
            Math.Max(length, width), Math.Min(length, width), meanGray, contrast, score, "");
    }

    /// <summary>只知道外接范围和面积的缺陷（例如热力图块、印刷检查记录）：长宽取外接框长短边。</summary>
    /// <param name="frameId">图像身份。</param><param name="code">类别。</param>
    /// <param name="bounds">原图外接范围。</param><param name="area">实测面积（像素），不是外接框面积。</param>
    /// <param name="score">异常分数，没有为 NaN。</param><param name="contrast">灰度对比度，没有为 NaN。</param>
    public static VisionDefect FromBounds(string frameId, string code, RectD bounds, long area, double score = double.NaN, double contrast = double.NaN) =>
        new VisionDefect(frameId, code, null, bounds, area, new PointD(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2),
            Math.Max(bounds.Width, bounds.Height), Math.Min(bounds.Width, bounds.Height), double.NaN, contrast, score, "");

    /// <summary>返回带等级的副本；空字符串表示未达到任何等级（可忽略）。</summary>
    /// <param name="grade">等级名。</param>
    public VisionDefect WithGrade(string grade) =>
        new VisionDefect(FrameId, Code, Region, Bounds, AreaPixels, Center, Length, Width, MeanGray, Contrast, Score, grade ?? "");

    /// <summary>类别。</summary>
    public string Code { get; }
    /// <summary>判定后的等级；未判定或可忽略时为空。</summary>
    public string Grade { get; }
    /// <summary>面积，原图像素数。</summary>
    public long AreaPixels { get; }
    /// <summary>中心X（区域质心或外接框中心），原图像素。</summary>
    public double CenterX => Center.X;
    /// <summary>中心Y，原图像素。</summary>
    public double CenterY => Center.Y;
    /// <summary>长度：区域沿主轴方向外接矩形的长边，或外接框长边，原图像素。</summary>
    public double Length { get; }
    /// <summary>宽度：沿主轴方向外接矩形的短边，或外接框短边，原图像素。</summary>
    public double Width { get; }
    /// <summary>区域内平均灰度；未测量为 NaN。</summary>
    public double MeanGray { get; }
    /// <summary>与周围背景平均灰度差的绝对值；未测量为 NaN。</summary>
    public double Contrast { get; }
    /// <summary>来源给出的异常分数（例如异常检测热力图最大值）；没有为 NaN。</summary>
    public double Score { get; }

    /// <summary>图像身份。</summary>
    [Browsable(false)] public string FrameId { get; }
    /// <summary>中心点。</summary>
    [Browsable(false)] public PointD Center { get; }
    /// <summary>原图外接范围。</summary>
    [Browsable(false)] public RectD Bounds { get; }
    /// <summary>精确区域；只有外接范围的来源为空。</summary>
    [Browsable(false)] public RegionGeometry? Region { get; }
    /// <summary>显示用几何：精确区域，没有时为外接框。</summary>
    [Browsable(false)] public Geometry Geometry => Region ?? (Geometry)new RectangleGeometry(Center, Bounds.Width, Bounds.Height);
}
