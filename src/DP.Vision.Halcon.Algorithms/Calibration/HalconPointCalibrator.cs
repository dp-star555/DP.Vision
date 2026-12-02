using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using DP.Vision.Algorithms;
#if HALCON_SDK
using HalconDotNet;
#endif

namespace DP.Vision.Halcon;

/// <summary>
/// HALCON N 点标定（<c>halcon.calibration-points</c>）：vector_to_similarity、vector_to_hom_mat2d、
/// vector_to_proj_hom_mat2d（gold_standard）。HALCON 的相似不含镜像，这里把源 Y 取反再求一次，取残差小者。
/// HALCON 的 Px/Py 是通用坐标，这里直接传 X/Y，矩阵含义与契约相同，无需行列互换。
/// </summary>
public sealed class HalconPointCalibrator : IPointCalibrator
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "halcon.calibration-points";

    /// <inheritdoc/>
    public PlaneCalibration Calibrate(IReadOnlyList<CalibrationSample> samples, ECalibrationModel model, CancellationToken token = default)
    {
        PlaneCalibration.Validate(samples, model);
        token.ThrowIfCancellationRequested();
#if HALCON_SDK
        HalconMemoryPolicy.Apply();
        var copy = samples.ToArray();
        var px = new HTuple(copy.Select(s => s.Source.X).ToArray());
        var py = new HTuple(copy.Select(s => s.Source.Y).ToArray());
        var qx = new HTuple(copy.Select(s => s.Target.X).ToArray());
        var qy = new HTuple(copy.Select(s => s.Target.Y).ToArray());
        switch (model)
        {
            case ECalibrationModel.Similarity:
            {
                HOperatorSet.VectorToSimilarity(px, py, qx, qy, out HTuple proper);
                HOperatorSet.VectorToSimilarity(px, new HTuple(copy.Select(s => -s.Source.Y).ToArray()), qx, qy, out HTuple flipped);
                var m = Affine(flipped);
                // 源 Y 取反后求得的矩阵右乘 diag(1, −1, 1)，即第二列取反。
                m[1] = -m[1]; m[4] = -m[4];
                var a = PlaneCalibration.FromMatrix(model, Affine(proper), copy);
                var b = PlaneCalibration.FromMatrix(model, m, copy);
                return b.RmsError < a.RmsError ? b : a;
            }
            case ECalibrationModel.Affine:
            {
                HOperatorSet.VectorToHomMat2d(px, py, qx, qy, out HTuple affine);
                return PlaneCalibration.FromMatrix(model, Affine(affine), copy);
            }
            default:
            {
                var empty = new HTuple();
                HOperatorSet.VectorToProjHomMat2d(px, py, qx, qy, "gold_standard", empty, empty, empty, empty, empty, empty, out HTuple projective, out _);
                var values = projective.ToDArr();
                if (values.Length != 9) throw new InvalidOperationException("HALCON returned an unexpected projective matrix.");
                return PlaneCalibration.FromMatrix(model, values, copy);
            }
        }
#else
        throw HalconPixels.MissingSdk();
#endif
    }

#if HALCON_SDK
    /// <summary>HALCON 2×3 齐次矩阵（行优先 6 个元素）补成 3×3。</summary>
    private static double[] Affine(HTuple homMat2D)
    {
        var v = homMat2D.ToDArr();
        if (v.Length != 6) throw new InvalidOperationException("HALCON returned an unexpected affine matrix.");
        return new[] { v[0], v[1], v[2], v[3], v[4], v[5], 0, 0, 1 };
    }
#endif
}
