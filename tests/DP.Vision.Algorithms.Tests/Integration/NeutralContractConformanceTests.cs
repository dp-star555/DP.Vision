using System;
using DP.Vision.OpenCv;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Algorithms.Tests;

/// <summary>
/// 中立契约里用数学定义的参数，实现必须逐像素或在给定容差内吻合。
/// 换引擎时同一组用例必须照样通过，这是"实现层负责兼容"的验收依据。
/// </summary>
[TestClass]
public sealed class NeutralContractConformanceTests
{
    /// <summary>椭圆核按契约定义的离散圆盘逐像素生成：单点膨胀后的形状就是核本身。</summary>
    [TestMethod]
    public void EllipseKernel_MatchesNeutralDiskDefinition()
    {
        const int size = 21, center = 10;
        var pixels = new byte[size * size];
        pixels[center * size + center] = 255;
        using var image = VisionImage.CopyFrom(new ImageInfo(size, size, EPixelLayout.Gray8), pixels);
        using var frame = new ImageFrame("disk", image);
        var processor = new OpenCvRegionProcessor();
        var seed = processor.Threshold(frame, new PixelBounds(0, 0, size, size), 255, 255);

        for (int r = 1; r <= 8; r++)
        {
            var disk = processor.Morphology(seed, ERegionMorphology.Dilate, r, ERegionKernel.Ellipse);
            long expectedArea = 0;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    int dy = y - center, dx = x - center;
                    bool expected = Math.Abs(dy) <= r
                        && Math.Abs(dx) <= (int)Math.Round(r * Math.Sqrt(1 - (double)dy * dy / ((double)r * r)));
                    expectedArea += expected ? 1 : 0;
                    Assert.AreEqual(expected, disk.Region.Contains(new PointD(x + .5, y + .5)), $"r={r}, dx={dx}, dy={dy}");
                }
            }

            Assert.AreEqual(expectedArea, disk.Area, $"r={r}");
        }
    }

    /// <summary>边缘强度按3×3 Sobel L1幅值计：理想阶跃的强度约为灰度差的4倍，阈值两侧结果必须分明。</summary>
    [TestMethod]
    public void EdgeStrength_IsSobelL1Magnitude()
    {
        const int width = 40, height = 40, contrast = 20;
        var pixels = new byte[width * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = width / 2; x < width; x++)
            {
                pixels[y * width + x] = contrast;
            }
        }

        using var image = VisionImage.CopyFrom(new ImageInfo(width, height, EPixelLayout.Gray8), pixels);
        using var frame = new ImageFrame("step", image);
        var measurer = new OpenCvEdgeMeasurer();
        var bounds = new PixelBounds(0, 0, width, height);

        // 强度 4 × 20 = 80：阈值70时找到整条边，阈值90时没有任何边缘点。
        var found = measurer.Measure(frame, bounds, new EdgeMeasurementOptions(EEdgeModel.Line, 70, 70));
        Assert.IsTrue(found.PointCount >= height - 2);
        Assert.AreEqual(width / 2, (found.A.X + found.B.X) / 2, 1.0);
        Assert.ThrowsExactly<InvalidOperationException>(
            () => measurer.Measure(frame, bounds, new EdgeMeasurementOptions(EEdgeModel.Line, 90, 90)));
    }
}
