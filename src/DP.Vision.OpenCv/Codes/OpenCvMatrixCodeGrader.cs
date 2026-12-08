using System;
using System.Linq;
using System.Threading;
using DP.Vision.Algorithms;
using OpenCvSharp;

namespace DP.Vision.OpenCv;

/// <summary>
/// OpenCV 二维码等级（<c>opencv.matrix-grade</c>，ISO/IEC 15415）：用 <see cref="OpenCvQrCodeReader"/> 与 <see cref="OpenCvDataMatrixReader"/>
/// 找到唯一带模块网格的码，按网格实测模块用中立参考解码（<see cref="QrCodeStructure"/> / <see cref="DataMatrixDecoder.Analyze"/>）
/// 得到码字与纠错结构，再交给引擎无关的 <see cref="MatrixCodeGrading"/>。灰度/255 作反射率，属相对等级。
/// 参考解码失败时译码为 F、总等级 F。
/// </summary>
public sealed class OpenCvMatrixCodeGrader : IMatrixCodeGrader
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "opencv.matrix-grade";

    /// <inheritdoc/>
    public MatrixCodeGradeResult Grade(IImageSource frame, PixelBounds bounds, RegionGeometry? mask = null, CancellationToken token = default)
    {
        if (frame == null) throw new ArgumentNullException(nameof(frame));
        IMaskedBarcodeReader[] readers = { new OpenCvQrCodeReader(), new OpenCvDataMatrixReader() };
        var symbols = readers.SelectMany(r => (mask == null ? r.Read(frame, bounds, token) : r.Read(frame, bounds, mask, token)).Observations).ToArray();
        if (symbols.Length == 0) return new MatrixCodeGradeResult("not_decoded");
        if (symbols.Length > 1) return new MatrixCodeGradeResult("ambiguous");
        var symbol = symbols[0];
        var grid = symbol.ModuleGrid;
        if (grid == null) return new MatrixCodeGradeResult("no_module_grid");
        token.ThrowIfCancellationRequested();
        var structure = symbol.Format == QrCodeStructure.Format
            ? QrCodeStructure.Analyze(grid.SampledModules, grid.Dimension)
            : DataMatrixDecoder.Analyze(grid.SampledModules, grid.Rows, grid.Columns);
        if (structure == null)
            return new MatrixCodeGradeResult(symbol, 0, new[] { new BarcodeGradeParameter(MatrixCodeGrading.Decode, null, 0) });

        using var gray = CvPixels.Gray(frame);
        using var continuous = gray.IsContinuous() ? null : gray.Clone();
        var source = continuous ?? gray;
        int width = source.Cols, height = source.Rows;
        var pixels = new byte[width * height];
        System.Runtime.InteropServices.Marshal.Copy(source.Data, pixels, 0, pixels.Length);
        // 原图像素边界坐标 → 像素中心坐标，双线性插值，灰度/255 作反射率（%）。
        double Reflectance(double x, double y)
        {
            x -= .5; y -= .5;
            if (x < 0) x = 0; else if (x > width - 1) x = width - 1;
            if (y < 0) y = 0; else if (y > height - 1) y = height - 1;
            int x0 = (int)x, y0 = (int)y, x1 = Math.Min(x0 + 1, width - 1), y1 = Math.Min(y0 + 1, height - 1);
            double fx = x - x0, fy = y - y0;
            double top = pixels[y0 * width + x0] + (pixels[y0 * width + x1] - pixels[y0 * width + x0]) * fx;
            double bottom = pixels[y1 * width + x0] + (pixels[y1 * width + x1] - pixels[y1 * width + x0]) * fx;
            return (top + (bottom - top) * fy) * 100 / 255;
        }
        var (overall, parameters) = MatrixCodeGrading.Grade(grid, structure, Reflectance, token);
        return new MatrixCodeGradeResult(symbol, overall, parameters);
    }
}
