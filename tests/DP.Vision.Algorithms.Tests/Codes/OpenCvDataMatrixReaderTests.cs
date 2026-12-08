using System;
using System.Linq;
using DP.Vision.Conformance;
using DP.Vision.OpenCv;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using OpenCvSharp;

namespace DP.Vision.Algorithms.Tests;

/// <summary>OpenCV Data Matrix 读码：网格几何、任意角度与透视、反色、镜像、掩码、点阵打标、多码、大符号。</summary>
[TestClass]
public sealed class OpenCvDataMatrixReaderTests
{
    private static BarcodeReadResult Read(IImageSource image) =>
        new OpenCvDataMatrixReader().Read(image, new PixelBounds(0, 0, image.Info.Width, image.Info.Height));

    private static IImageSource FromMat(Mat mat)
    {
        var pixels = new byte[mat.Rows * mat.Cols];
        mat.GetArray(out byte[] data);
        Array.Copy(data, pixels, pixels.Length);
        return VisionImage.CopyFrom(new ImageInfo(mat.Cols, mat.Rows, EPixelLayout.Gray8), pixels);
    }

    /// <summary>把样本按标准方向画到 8 像素/模块的平面上，再用透视变换把四角放到 corners（像素边界坐标，左上、右上、右下、左下）。</summary>
    private static Mat Warped(ConformanceDataMatrix.Symbol symbol, int width, int height, Point2f[] corners, double blur = .6)
    {
        const int cell = 8;
        using var flat = new Mat(symbol.Rows * cell, symbol.Columns * cell, MatType.CV_8UC1, Scalar.All(220));
        for (int r = 0; r < symbol.Rows; r++)
            for (int c = 0; c < symbol.Columns; c++)
                if (symbol.Modules[r * symbol.Columns + c]) flat.Rectangle(new Rect(c * cell, r * cell, cell, cell), Scalar.All(35), -1);
        var source = new[] { new Point2f(-.5f, -.5f), new Point2f(flat.Cols - .5f, -.5f), new Point2f(flat.Cols - .5f, flat.Rows - .5f), new Point2f(-.5f, flat.Rows - .5f) };
        using var transform = Cv2.GetPerspectiveTransform(source, corners.Select(p => new Point2f(p.X - .5f, p.Y - .5f)).ToArray());
        var result = new Mat();
        Cv2.WarpPerspective(flat, result, transform, new Size(width, height), InterpolationFlags.Linear, BorderTypes.Constant, Scalar.All(220));
        if (blur > 0) Cv2.GaussianBlur(result, result, new Size(0, 0), blur);
        return result;
    }

    /// <summary>轴对齐的码：四角是外缘的像素边界坐标，网格行列与实测模块和样本一致，原图直接读出。</summary>
    [TestMethod]
    public void AxisAligned_GridIsExact()
    {
        var symbol = ConformanceDataMatrix.Rectangle8x32;
        const int module = 6, left = 40, top = 50;
        using var image = ConformanceDataMatrix.Image(symbol, 300, 150, left, top, module);
        var observation = Read(image).Observations.Single();
        Assert.AreEqual(symbol.Text, observation.Text);
        Assert.AreEqual("", observation.Preprocessing);
        var grid = observation.ModuleGrid!;
        Assert.AreEqual(8, grid.Rows);
        Assert.AreEqual(32, grid.Columns);
        Assert.AreEqual(0, grid.Dimension, "长方形没有单一边长");
        double right = left + symbol.Columns * module, bottom = top + symbol.Rows * module;
        double[] expected = { left, top, right, top, right, bottom, left, bottom };
        for (int i = 0; i < 8; i++) Assert.AreEqual(expected[i], grid.Corners[i], .25, "corner " + i);
        CollectionAssert.AreEqual(symbol.Modules, grid.SampledModules.ToArray());
    }

    /// <summary>任意角度加透视（上边比下边短 6%）：读出，四角误差小于 0.4 模块。</summary>
    [TestMethod]
    public void RotatedWithPerspective_IsReadWithAccurateCorners()
    {
        foreach (var symbol in new[] { ConformanceDataMatrix.C40, ConformanceDataMatrix.MultiRegion36, ConformanceDataMatrix.Rectangle8x32 })
        {
            const double module = 5;
            double w = symbol.Columns * module, h = symbol.Rows * module;
            int size = (int)(Math.Max(w, h) * 1.6 + 40);
            foreach (double degrees in new[] { 17.0, 123.0, 251.0 })
            {
                double a = degrees * Math.PI / 180, cx = size / 2.0, cy = size / 2.0;
                Point2f At(double dx, double dy) => new((float)(cx + dx * Math.Cos(a) - dy * Math.Sin(a)), (float)(cy + dx * Math.Sin(a) + dy * Math.Cos(a)));
                var corners = new[] { At(-w / 2 * .97, -h / 2), At(w / 2 * .97, -h / 2), At(w / 2 * 1.03, h / 2), At(-w / 2 * 1.03, h / 2) };
                using var mat = Warped(symbol, size, size, corners);
                using var image = FromMat(mat);
                var observation = Read(image).Observations.Single();
                Assert.AreEqual(symbol.Text, observation.Text, $"{symbol.Name} {degrees}°");
                var grid = observation.ModuleGrid!;
                for (int i = 0; i < 4; i++)
                {
                    double error = Math.Sqrt(Math.Pow(grid.Corners[2 * i] - corners[i].X, 2) + Math.Pow(grid.Corners[2 * i + 1] - corners[i].Y, 2));
                    Assert.IsTrue(error < .4 * module, $"{symbol.Name} {degrees}° corner {i} error {error:F2}px");
                }
            }
        }
    }

    /// <summary>深底浅码与镜像码都能读出。</summary>
    [TestMethod]
    public void LightModulesAndMirrored_AreRead()
    {
        var symbol = ConformanceDataMatrix.Text;
        using (var light = ConformanceDataMatrix.Image(symbol, 200, 200, 46, 46, 6, lightModules: true))
            Assert.AreEqual(symbol.Text, Read(light).Observations.Single().Text, "反色");
        using (var mirrored = ConformanceDataMatrix.Image(symbol, 200, 200, 46, 46, 6, quarterTurns: 1, mirrored: true))
            Assert.AreEqual(symbol.Text, Read(mirrored).Observations.Single().Text, "镜像");
    }

    /// <summary>同一幅图里的两个码都读出；掩码只覆盖其中一个时只读出那一个。</summary>
    [TestMethod]
    public void TwoSymbols_AndMask()
    {
        var first = ConformanceDataMatrix.Square10; var second = ConformanceDataMatrix.X12;
        using var a = ConformanceDataMatrix.Image(first, 400, 200, 40, 60, 6);
        var pixels = new byte[400 * 200];
        a.CopyTo(0, pixels, 0, pixels.Length);
        using (var b = ConformanceDataMatrix.Image(second, 400, 200, 250, 50, 6))
        {
            var other = new byte[pixels.Length];
            b.CopyTo(0, other, 0, other.Length);
            for (int i = 0; i < pixels.Length; i++) pixels[i] = Math.Min(pixels[i], other[i]);
        }
        using var image = VisionImage.CopyFrom(new ImageInfo(400, 200, EPixelLayout.Gray8), pixels);
        var texts = Read(image).Observations.Select(o => o.Text).OrderBy(t => t).ToArray();
        CollectionAssert.AreEqual(new[] { first.Text, second.Text }.OrderBy(t => t).ToArray(), texts);

        var mask = new RegionGeometry(Enumerable.Range(0, 200).Select(y => new RegionRun(y, 200, 400)));
        var masked = new OpenCvDataMatrixReader().Read(image, new PixelBounds(0, 0, 400, 200), mask);
        Assert.AreEqual(second.Text, masked.Observations.Single().Text);
    }

    /// <summary>点阵打标（模块为分离的圆点）：原图连不成寻边 L，经"墨迹增长"修复后读出并记下预处理。</summary>
    [TestMethod]
    public void DotPeen_ReadAfterInkGrowth()
    {
        var symbol = ConformanceDataMatrix.Square10;
        const int module = 8, margin = 30, size = 10 * module + 2 * margin;
        using var mat = new Mat(size, size, MatType.CV_8UC1, Scalar.All(200));
        for (int r = 0; r < symbol.Rows; r++)
            for (int c = 0; c < symbol.Columns; c++)
                if (symbol.Modules[r * symbol.Columns + c])
                    mat.Circle(new Point(margin + c * module + module / 2, margin + r * module + module / 2), 3, Scalar.All(40), -1, LineTypes.AntiAlias);
        using var image = FromMat(mat);
        var observation = Read(image).Observations.Single();
        Assert.AreEqual(symbol.Text, observation.Text);
        Assert.AreEqual("ink_grow3", observation.Preprocessing);
    }

    /// <summary>144×144（36 个数据区）旋转后读出。</summary>
    [TestMethod]
    public void Largest_RotatedIsRead()
    {
        var symbol = ConformanceDataMatrix.Largest144;
        const double module = 4;
        double half = symbol.Columns * module / 2, a = 31 * Math.PI / 180;
        int size = (int)(symbol.Columns * module * 1.5);
        Point2f At(double dx, double dy) => new((float)(size / 2.0 + dx * Math.Cos(a) - dy * Math.Sin(a)), (float)(size / 2.0 + dx * Math.Sin(a) + dy * Math.Cos(a)));
        using var mat = Warped(symbol, size, size, new[] { At(-half, -half), At(half, -half), At(half, half), At(-half, half) }, blur: .5);
        using var image = FromMat(mat);
        Assert.AreEqual(symbol.Text, Read(image).Observations.Single().Text);
    }

    /// <summary>没有码的文字图：读不到，状态为证据不足。</summary>
    [TestMethod]
    public void TextOnly_IsNotDecoded()
    {
        using var mat = new Mat(240, 400, MatType.CV_8UC1, Scalar.All(210));
        for (int i = 0; i < 6; i++) mat.PutText($"LOT 2026-12-0{i} L", new Point(10, 35 + i * 36), HersheyFonts.HersheySimplex, 1, Scalar.All(30), 2);
        using var image = FromMat(mat);
        var result = Read(image);
        Assert.AreEqual(0, result.Observations.Count);
        Assert.AreEqual("not_decoded", result.ReasonCode);
    }
}
