using System;
using DP.Vision.Algorithms;

namespace DP.Vision.Tools;

/// <summary>找线、找圆、找矩形中每把卡尺的取点参数；长度类参数全部是原图像素（绑定坐标系时由调用方换算）。</summary>
public sealed class VisionCaliperProbeOptions
{
    /// <summary>创建取点参数。</summary>
    /// <param name="halfWidth">垂直于扫描方向的单侧采样步数 0..63。</param>
    /// <param name="bandSampleStep">垂直采样间隔 0.1..10 像素。</param>
    /// <param name="minimumGradient">最小绝对梯度，灰度/像素。</param>
    /// <param name="polarity">沿扫描方向的极性；边缘对模式下指第一个边缘。</param>
    /// <param name="edgeChoice">一把卡尺找到多条边（多对）时取哪一条（对）。</param>
    /// <param name="edgeMode">单边缘或边缘对。</param>
    /// <param name="minimumPairWidth">边缘对最小宽度（含）。</param>
    /// <param name="maximumPairWidth">边缘对最大宽度（含）。</param>
    /// <param name="minimumSeparation">同一把卡尺内的边缘最小间距。</param>
    public VisionCaliperProbeOptions(int halfWidth = 2, double bandSampleStep = 1, double minimumGradient = 5, ECaliperPolarity polarity = ECaliperPolarity.Any,
        EVisionEdgeChoice edgeChoice = EVisionEdgeChoice.First, EVisionCaliperEdgeMode edgeMode = EVisionCaliperEdgeMode.Single,
        double minimumPairWidth = 0, double maximumPairWidth = 1000, double minimumSeparation = 2)
    {
        if (halfWidth < 0 || halfWidth > 63) throw new ArgumentException("采样半宽必须为0..63。", nameof(halfWidth));
        if (!CaliperProfile.IsFinite(bandSampleStep) || bandSampleStep < .1 || bandSampleStep > 10) throw new ArgumentException("垂直采样间隔换算到原图须在0.1..10像素。", nameof(bandSampleStep));
        if (!CaliperProfile.IsFinite(minimumGradient) || minimumGradient <= 0) throw new ArgumentException("最小梯度必须为正数。", nameof(minimumGradient));
        if (!CaliperProfile.IsFinite(minimumSeparation) || minimumSeparation <= 0) throw new ArgumentException("边缘最小间距必须为正数。", nameof(minimumSeparation));
        if (!Enum.IsDefined(typeof(ECaliperPolarity), polarity) || !Enum.IsDefined(typeof(EVisionEdgeChoice), edgeChoice) || !Enum.IsDefined(typeof(EVisionCaliperEdgeMode), edgeMode))
            throw new ArgumentException("卡尺枚举参数无效。");
        if (!CaliperProfile.IsFinite(minimumPairWidth) || !CaliperProfile.IsFinite(maximumPairWidth) || minimumPairWidth < 0 || maximumPairWidth <= minimumPairWidth)
            throw new ArgumentException("边缘对宽度范围无效：最小宽度 ≥ 0 且小于最大宽度。");
        HalfWidth = halfWidth; BandSampleStep = bandSampleStep; MinimumGradient = minimumGradient; Polarity = polarity; EdgeChoice = edgeChoice;
        EdgeMode = edgeMode; MinimumPairWidth = minimumPairWidth; MaximumPairWidth = maximumPairWidth; MinimumSeparation = minimumSeparation;
    }

    /// <summary>单侧采样步数。</summary>
    public int HalfWidth { get; }
    /// <summary>垂直采样间隔，原图像素。</summary>
    public double BandSampleStep { get; }
    /// <summary>单侧带宽 = 半宽 × 间隔，原图像素。</summary>
    public double HalfBand => HalfWidth * BandSampleStep;
    /// <summary>最小绝对梯度。</summary>
    public double MinimumGradient { get; }
    /// <summary>极性。</summary>
    public ECaliperPolarity Polarity { get; }
    /// <summary>边缘选择。</summary>
    public EVisionEdgeChoice EdgeChoice { get; }
    /// <summary>边缘模式。</summary>
    public EVisionCaliperEdgeMode EdgeMode { get; }
    /// <summary>边缘对最小宽度，原图像素。</summary>
    public double MinimumPairWidth { get; }
    /// <summary>边缘对最大宽度，原图像素。</summary>
    public double MaximumPairWidth { get; }
    /// <summary>边缘最小间距，原图像素。</summary>
    public double MinimumSeparation { get; }
}

/// <summary>由卡尺边缘点拟合直线或圆的参数；距离为原图像素。</summary>
public sealed class VisionShapeFitOptions
{
    /// <summary>创建拟合参数。</summary>
    /// <param name="distanceThreshold">内点距离阈值，原图像素。</param>
    /// <param name="ignoreCount">按残差从大到小逐个剔除并重新拟合的点数。</param>
    /// <param name="minimumInliers">最少内点，至少 3。</param>
    /// <param name="iterations">鲁棒拟合迭代次数。</param>
    public VisionShapeFitOptions(double distanceThreshold = 1, int ignoreCount = 0, int minimumInliers = 3, int iterations = 256)
    {
        if (!CaliperProfile.IsFinite(distanceThreshold) || distanceThreshold <= 0) throw new ArgumentException("内点距离阈值必须为正数。", nameof(distanceThreshold));
        if (minimumInliers < 3) throw new ArgumentException("最少内点至少为3。", nameof(minimumInliers));
        if (ignoreCount < 0) throw new ArgumentException("忽略点数不能为负。", nameof(ignoreCount));
        if (iterations < 1) throw new ArgumentException("迭代次数至少为1。", nameof(iterations));
        DistanceThreshold = distanceThreshold; IgnoreCount = ignoreCount; MinimumInliers = minimumInliers; Iterations = iterations;
    }

    /// <summary>内点距离阈值。</summary>
    public double DistanceThreshold { get; }
    /// <summary>忽略点数。</summary>
    public int IgnoreCount { get; }
    /// <summary>最少内点。</summary>
    public int MinimumInliers { get; }
    /// <summary>鲁棒拟合迭代次数。</summary>
    public int Iterations { get; }
}
