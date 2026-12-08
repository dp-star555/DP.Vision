using System.Collections.Generic;

namespace DP.Vision.Algorithms;

/// <summary>
/// 能力所属的域，即 <see cref="VisionCapabilityAttribute.Category"/> 的取值。域只用于分类与显示，
/// 能力的持久化身份是 <see cref="VisionCapabilityAttribute.Id"/>，调整域不会影响已保存的配置。
/// </summary>
public static class VisionDomains
{
    /// <summary>图像：读取、预处理、格式与几何变换。</summary>
    public const string Image = "图像";
    /// <summary>区域：阈值分割、形态学、连通域与区域筛选。</summary>
    public const string Region = "区域";
    /// <summary>定位：模板匹配、配准，产生本帧坐标系。</summary>
    public const string Location = "定位";
    /// <summary>测量：卡尺、边缘、拟合与几何距离。</summary>
    public const string Measurement = "测量";
    /// <summary>标定：像素坐标与物理/机械坐标之间的映射。</summary>
    public const string Calibration = "标定";
    /// <summary>识别：读码与文字识别。</summary>
    public const string Recognition = "识别";
    /// <summary>检测：质量检查、颜色、异常检测等判定依据。</summary>
    public const string Inspection = "检测";
    /// <summary>三维：点云与高度图的读写、滤波、基准面、高度/平面度/体积测量。</summary>
    public const string ThreeD = "三维";

    /// <summary>按作业顺序排列的全部域。</summary>
    public static IReadOnlyList<string> All { get; } = new[] { Image, Region, Location, Measurement, Calibration, Recognition, Inspection, ThreeD };
}
