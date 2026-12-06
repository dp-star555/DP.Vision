using System;
using System.Collections.Generic;
using System.Threading;
using DP.Vision.Algorithms;
using OpenCvSharp;

namespace DP.Vision.OpenCv;

/// <summary>
/// OpenCV 一维码等级（<c>opencv.barcode-grade</c>）：用 <see cref="OpenCvLinearBarcodeReader"/> 的定位找到唯一的码，
/// 在条高中部 80% 内等距取 10 条扫描线（ISO 15416），每条从首条前 12 个模块到末条后 12 个模块，
/// 线性插值采样后按灰度/255 换算为反射率，交给与引擎无关的 <see cref="LinearBarcodeGrading"/> 分级。
/// 与 HALCON（<c>get_bar_code_result</c> 的 quality_isoiec15416）的差异：HALCON 在其内部扫描线上分级、只给出参数等级，
/// 这里给出每项参数的实测平均值；两者都未做反射率校准，属相对等级。测量孔径为 1 像素（未按 0.8X 孔径滤波）。
/// </summary>
public sealed class OpenCvLinearBarcodeGrader : ILinearBarcodeGrader
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "opencv.barcode-grade";

    /// <summary>ISO 15416 规定的扫描线数。</summary>
    public const int ScanLines = 10;

    /// <inheritdoc/>
    public LinearBarcodeGradeResult Grade(IImageSource frame, PixelBounds bounds, RegionGeometry? mask = null, CancellationToken token = default)
    {
        using var search = LinearSearchImage.Create(frame, bounds, mask, token);
        var symbols = LinearSymbolLocator.Find(search, token);
        if (symbols.Count == 0) return new LinearBarcodeGradeResult("not_decoded");
        if (symbols.Count > 1) return new LinearBarcodeGradeResult("ambiguous");
        var symbol = symbols[0];
        double x = symbol.Module, from = symbol.Start - 12 * x, to = symbol.End + 12 * x;
        double barHeight = symbol.Bottom - symbol.Top;
        int length = (int)Math.Ceiling(to - from);
        var scans = new List<ScanGrade>();
        var profile = new float[length];
        for (int k = 0; k < ScanLines; k++)
        {
            token.ThrowIfCancellationRequested();
            double t = symbol.Top + barHeight * (.1 + .8 * (k + .5) / ScanLines);
            // 单行条带：中心落在扫描线 t 上。
            var origin = symbol.At(from, t - .5);
            using var strip = LinearSymbolLocator.Strip(search.Image, origin, symbol.U, symbol.V, length, 1);
            strip.GetArray(out byte[] pixels);
            for (int i = 0; i < length; i++) profile[i] = pixels[i] * 100f / 255f;
            scans.Add(LinearBarcodeGrading.GradeScan(profile, symbol.Observation.Text, symbol.Observation.Format));
        }
        var (overall, parameters) = LinearBarcodeGrading.Combine(scans);
        return new LinearBarcodeGradeResult(symbol.Observation, overall, parameters, scans.Count);
    }
}
