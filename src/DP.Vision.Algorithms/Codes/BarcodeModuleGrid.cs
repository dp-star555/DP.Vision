using System;
using System.Collections.Generic;
using System.Linq;

namespace DP.Vision.Algorithms;

/// <summary>实测二维码模块网格几何（QR、Data Matrix），不是重新编码或纠错后的标准码图。</summary>
public sealed class BarcodeModuleGrid
{
    /// <summary>复制QR网格：四角按左上、右上、右下、左下给出8个原图坐标值，模块位来自检测器实测。</summary>
    /// <param name = "dimension">QR每边的模块数。</param>
    /// <param name = "corners">8个原图像素边缘坐标，按左上、右上、右下、左下的X/Y排列；集合会复制。</param>
    /// <param name = "sampledModules">检测器实测模块位，按行排列，长度为dimension的平方；不是纠错真值。</param>
    public BarcodeModuleGrid(int dimension, IEnumerable<double> corners, IEnumerable<bool> sampledModules)
        : this(dimension, dimension, corners, sampledModules, validateQr: true) { }

    /// <summary>复制任意矩阵码网格（如长方形 Data Matrix）：四角按符号标准方向的左上、右上、右下、左下给出。</summary>
    /// <param name = "rows">模块行数（含寻边/定位图形），8..177。</param>
    /// <param name = "columns">模块列数（含寻边/定位图形），8..177。</param>
    /// <param name = "corners">8个原图像素边缘坐标，按左上、右上、右下、左下的X/Y排列；集合会复制。</param>
    /// <param name = "sampledModules">实测模块位（true 为深色），按行排列，长度为 rows×columns。</param>
    public BarcodeModuleGrid(int rows, int columns, IEnumerable<double> corners, IEnumerable<bool> sampledModules)
        : this(rows, columns, corners, sampledModules, validateQr: false) { }

    private BarcodeModuleGrid(int rows, int columns, IEnumerable<double> corners, IEnumerable<bool> sampledModules, bool validateQr)
    {
        if (validateQr ? rows < 21 || rows > 177 || (rows - 21) % 4 != 0 : rows < 8 || rows > 177 || columns < 8 || columns > 177)
        {
            throw new ArgumentException(validateQr ? "Invalid QR dimension." : "Invalid module grid size.");
        }

        var points = corners?.ToArray() ?? throw new ArgumentNullException(nameof(corners));
        var bits = sampledModules?.ToArray() ?? throw new ArgumentNullException(nameof(sampledModules));
        if (
            points.Length != 8
            || points.Any(v => double.IsNaN(v) || double.IsInfinity(v) || Math.Abs(v) > 24000)
            || bits.Length != rows * columns
        )
        {
            throw new ArgumentException("Invalid module geometry.");
        }

        Rows = rows;
        Columns = columns;
        Dimension = rows == columns ? rows : 0;
        Corners = Array.AsReadOnly(points);
        SampledModules = Array.AsReadOnly(bits);
    }

    /// <summary>正方形符号每边的模块数；长方形符号为 0（看 <see cref="Rows"/>/<see cref="Columns"/>）。</summary>
    public int Dimension { get; }

    /// <summary>模块行数。</summary>
    public int Rows { get; }

    /// <summary>模块列数。</summary>
    public int Columns { get; }

    /// <summary>原图中的左上、右上、右下、左下角坐标；裁切或病态几何可能被拒绝。</summary>
    public IReadOnlyList<double> Corners { get; }

    /// <summary>解码和纠错前检测到的网格；这些位不是独立的印刷真值。</summary>
    public IReadOnlyList<bool> SampledModules { get; }
}
