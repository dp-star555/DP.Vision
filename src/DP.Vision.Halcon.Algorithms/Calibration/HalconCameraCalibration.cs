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
/// HALCON 标定板检测（<c>halcon.calibration-target</c>）。与 OpenCV 实现的差异与处理：
/// <list type="bullet">
/// <item>HALCON 的 <c>find_calib_object</c> 只认 HALCON 专用标定板（带边框的六边形/圆点板），不认通用棋盘格与无边框圆点阵，所以这里只用 HALCON 求亚像素候选点，
/// 排成点阵交给契约的 <see cref="CalibrationGrid.Order"/>（与 OpenCV 共用方向规则）。</item>
/// <item>棋盘格：<c>saddle_points_sub_pix</c>（facet，σ = 1.5，Hessian 行列式阈值 5）求鞍点，即四格交点。</item>
/// <item>圆点阵：<c>binary_threshold</c>（max_separation，暗）→ <c>connection</c> → 按面积与圆度筛选 → 反相图上 <c>area_center_gray</c> 求灰度加权质心（利用边缘抗锯齿灰度，比二值质心准）。</item>
/// <item>坐标：HALCON 像素中心为整数，输出 +0.5 换成像素边界坐标。</item>
/// </list>
/// </summary>
public sealed class HalconCalibrationTargetDetector : ICalibrationTargetDetector
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "halcon.calibration-target";

    /// <inheritdoc/>
    public CalibrationTargetObservation? Detect(IImageSource image, CalibrationTargetSpec spec, CancellationToken token = default)
    {
        CameraCalibrationChecks.Detect(image, spec);
        token.ThrowIfCancellationRequested();
#if HALCON_SDK
        HalconMemoryPolicy.Apply();
        using var source = HalconPixels.Object(image, token);
        using var input = new HImage(source);
        HTuple rows, cols;
        if (spec.Kind == ECalibrationTarget.Chessboard)
        {
            input.SaddlePointsSubPix("facet", 1.5, 5.0, out rows, out cols);
        }
        else
        {
            using var dark = input.BinaryThreshold("max_separation", "dark", out HTuple _);
            using var parts = dark.Connection();
            using var circles = parts.SelectShape(new HTuple("area", "circularity"), "and", new HTuple(12.0, .5), new HTuple(1e9, 1.0));
            using var inverted = input.InvertImage();
            if (circles.CountObj() == 0) return null;
            circles.AreaCenterGray(inverted, out rows, out cols);
        }
        token.ThrowIfCancellationRequested();
        var candidates = new List<PointD>(rows.Length);
        for (int i = 0; i < rows.Length; i++) candidates.Add(new PointD(cols[i].D + .5, rows[i].D + .5));
        var ordered = CalibrationGrid.Order(candidates, spec.Columns, spec.Rows, token);
        return ordered == null ? null : new CalibrationTargetObservation(spec, ordered);
#else
        throw HalconPixels.MissingSdk();
#endif
    }
}

/// <summary>
/// HALCON 相机标定（<c>halcon.camera-calibration</c>）。与 OpenCV 实现的差异与处理：
/// <list type="bullet">
/// <item>用 <c>calibrate_cameras</c>（标定数据模型），标定板以三维点元组 [X…, Y…, Z…] 传入，不需要 HALCON 标定板描述文件。</item>
/// <item>初值：主点取图像中心，焦距由各视图单应（<c>vector_to_proj_hom_mat2d</c>）的正交约束闭式估计，
/// 位姿由 <c>vector_to_pose</c>（planar_analytic）给出。像元尺寸固定为 10 µm（只有焦距/像元比可观测），Sy 不参与优化。</item>
/// <item>HALCON <c>area_scan_polynomial</c> 的多项式是“畸变点 → 理想点”，与契约（理想点 → 畸变点）方向相反，不能逐项对应。
/// 这里用 <c>project_3d_point</c> 让 HALCON 把覆盖全图的理想点投影成畸变点，再对契约选中的系数做线性最小二乘，得到契约模型；
/// 残差按契约模型重算，如实反映换算后的精度（中等畸变下与 HALCON 自报误差相差在 0.01 像素量级）。</item>
/// </list>
/// </summary>
public sealed class HalconCameraCalibrator : ICameraCalibrator
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "halcon.camera-calibration";
    private const double PixelSize = 1e-5;

    /// <inheritdoc/>
    public CameraCalibration Calibrate(IReadOnlyList<CalibrationTargetObservation> views, int width, int height,
        ECameraDistortion distortion = ECameraDistortion.Radial, CancellationToken token = default)
    {
        CameraCalibrationChecks.Calibrate(views, width, height, distortion);
        token.ThrowIfCancellationRequested();
#if HALCON_SDK
        HalconMemoryPolicy.Apply();
        double f = InitialFocal(views, width, height);
        var start = new HTuple("area_scan_polynomial");
        start.Append(new HTuple(f * PixelSize, 0.0, 0.0, 0.0, 0.0, 0.0, PixelSize, PixelSize, width / 2.0 - .5, height / 2.0 - .5));
        start.Append(new HTuple(width, height));
        HOperatorSet.CreateCalibData("calibration_object", 1, 1, out HTuple id);
        try
        {
            HOperatorSet.SetCalibDataCamParam(id, 0, new HTuple(), start);
            var spec = views[0].Spec;
            // 每个视图都可能是不同规格的板：标定数据模型只有一个标定物，这里要求规格一致。
            if (views.Any(v => v.Spec.Columns != spec.Columns || v.Spec.Rows != spec.Rows || v.Spec.Pitch != spec.Pitch))
                throw new InvalidOperationException("HALCON 相机标定要求所有视图使用同一规格的标定板。");
            var ox = new HTuple(Enumerable.Range(0, spec.Count).Select(i => spec.ObjectPoint(i).X).ToArray());
            var oy = new HTuple(Enumerable.Range(0, spec.Count).Select(i => spec.ObjectPoint(i).Y).ToArray());
            var oz = new HTuple(new double[spec.Count]);
            var descr = new HTuple(ox); descr.Append(oy); descr.Append(oz);
            HOperatorSet.SetCalibDataCalibObject(id, 0, descr);
            var index = new HTuple(Enumerable.Range(0, spec.Count).ToArray());
            for (int v = 0; v < views.Count; v++)
            {
                token.ThrowIfCancellationRequested();
                var row = new HTuple(views[v].ImagePoints.Select(p => p.Y - .5).ToArray());
                var col = new HTuple(views[v].ImagePoints.Select(p => p.X - .5).ToArray());
                HOperatorSet.VectorToPose(ox, oy, oz, row, col, start, "planar_analytic", "error", out HTuple pose, out HTuple _);
                HOperatorSet.SetCalibDataObservPoints(id, 0, 0, v, row, col, index, pose);
            }
            var excluded = new List<string> { "sy" };
            if (distortion == ECameraDistortion.None) excluded.AddRange(new[] { "k1", "k2", "k3", "p1", "p2" });
            else if (distortion == ECameraDistortion.Radial) excluded.AddRange(new[] { "k3", "p1", "p2" });
            else if (distortion == ECameraDistortion.RadialTangential) excluded.Add("k3");
            HOperatorSet.SetCalibData(id, "camera", 0, "excluded_settings", new HTuple(excluded.ToArray()));
            HOperatorSet.CalibrateCameras(id, out HTuple _);
            token.ThrowIfCancellationRequested();
            HOperatorSet.GetCalibData(id, "camera", 0, "params", out HTuple cam);
            var camera = ToContract(cam, width, height, distortion);
            var poses = new CameraPose[views.Count];
            for (int v = 0; v < views.Count; v++)
            {
                HOperatorSet.GetCalibData(id, "calib_obj_pose", new HTuple(0, v), "pose", out HTuple pose);
                HOperatorSet.PoseToHomMat3d(pose, out HTuple m);
                poses[v] = new CameraPose(new[] { m[0].D, m[1].D, m[2].D, m[4].D, m[5].D, m[6].D, m[8].D, m[9].D, m[10].D }, m[3].D, m[7].D, m[11].D);
            }
            return CameraCalibration.Create(camera, poses, views);
        }
        catch (HalconException ex)
        {
            throw new InvalidOperationException("HALCON 相机标定失败：" + ex.Message, ex);
        }
        finally
        {
            HOperatorSet.ClearCalibData(id);
        }
#else
        throw HalconPixels.MissingSdk();
#endif
    }

#if HALCON_SDK
    /// <summary>主点取图像中心、无畸变、fx = fy 时，各视图单应 H 的两列满足 h1ᵀωh2 = 0 与 h1ᵀωh1 = h2ᵀωh2（ω = diag(1/f², 1/f², 1)），对 1/f² 线性最小二乘。</summary>
    private static double InitialFocal(IReadOnlyList<CalibrationTargetObservation> views, int width, int height)
    {
        double num = 0, den = 0;
        foreach (var view in views)
        {
            var px = new HTuple(Enumerable.Range(0, view.Spec.Count).Select(i => view.Spec.ObjectPoint(i).X).ToArray());
            var py = new HTuple(Enumerable.Range(0, view.Spec.Count).Select(i => view.Spec.ObjectPoint(i).Y).ToArray());
            var qx = new HTuple(view.ImagePoints.Select(p => p.X - width / 2.0).ToArray());
            var qy = new HTuple(view.ImagePoints.Select(p => p.Y - height / 2.0).ToArray());
            HOperatorSet.VectorToProjHomMat2d(px, py, qx, qy, "normalized_dlt", new HTuple(), new HTuple(), new HTuple(), new HTuple(), new HTuple(), new HTuple(), out HTuple h, out HTuple _);
            double h0 = h[0].D, h1 = h[1].D, h3 = h[3].D, h4 = h[4].D, h6 = h[6].D, h7 = h[7].D;
            double norm = h0 * h0 + h1 * h1 + h3 * h3 + h4 * h4;
            if (!(norm > 0)) continue;
            foreach (var (a, b) in new[] { (h0 * h1 + h3 * h4, h6 * h7), (h0 * h0 + h3 * h3 - h1 * h1 - h4 * h4, h6 * h6 - h7 * h7) })
            {
                num -= a * b / (norm * norm); den += a * a / (norm * norm);
            }
        }
        double inv = den > 0 ? num / den : 0;
        return inv > 0 && !double.IsInfinity(inv) ? 1 / Math.Sqrt(inv) : Math.Max(width, height);
    }

    private static CameraIntrinsics ToContract(HTuple cam, int width, int height, ECameraDistortion distortion)
    {
        if (cam[0].S != "area_scan_polynomial") throw new InvalidOperationException("意外的 HALCON 相机模型：" + cam[0].S);
        double focus = cam[1].D, sx = cam[7].D, sy = cam[8].D;
        double fx = focus / sx, fy = focus / sy, cx = cam[9].D + .5, cy = cam[10].D + .5;
        var ideal = new CameraIntrinsics(width, height, fx, fy, cx, cy);
        if (distortion == ECameraDistortion.None) return ideal;
        // 理想像素网格（含图像边界）→ HALCON 投影得到畸变像素；对契约系数线性最小二乘。
        const int n = 25;
        var xs = new List<double>(); var ys = new List<double>();
        for (int r = 0; r < n; r++)
            for (int c = 0; c < n; c++) { xs.Add((c * (double)width / (n - 1) - cx) / fx); ys.Add((r * (double)height / (n - 1) - cy) / fy); }
        HOperatorSet.Project3dPoint(new HTuple(xs.ToArray()), new HTuple(ys.ToArray()), new HTuple(Enumerable.Repeat(1.0, xs.Count).ToArray()), cam, out HTuple rows, out HTuple cols);
        // 未知量顺序 k1, k2, k3, p1, p2；按模型选取列。
        var use = distortion switch
        {
            ECameraDistortion.Radial => new[] { 0, 1 },
            ECameraDistortion.RadialTangential => new[] { 0, 1, 3, 4 },
            _ => new[] { 0, 1, 2, 3, 4 }
        };
        int m = use.Length;
        var ata = new double[m, m]; var atb = new double[m];
        var row = new double[5];
        for (int i = 0; i < xs.Count; i++)
        {
            double x = xs[i], y = ys[i], r2 = x * x + y * y;
            double xd = (cols[i].D + .5 - cx) / fx, yd = (rows[i].D + .5 - cy) / fy;
            for (int axis = 0; axis < 2; axis++)
            {
                double v = axis == 0 ? x : y, rhs = (axis == 0 ? xd : yd) - v;
                row[0] = v * r2; row[1] = v * r2 * r2; row[2] = v * r2 * r2 * r2;
                row[3] = axis == 0 ? 2 * x * y : r2 + 2 * y * y;
                row[4] = axis == 0 ? r2 + 2 * x * x : 2 * x * y;
                for (int a = 0; a < m; a++)
                {
                    atb[a] += row[use[a]] * rhs;
                    for (int b = 0; b < m; b++) ata[a, b] += row[use[a]] * row[use[b]];
                }
            }
        }
        var k = Solve(ata, atb);
        var full = new double[5];
        for (int a = 0; a < m; a++) full[use[a]] = k[a];
        return new CameraIntrinsics(width, height, fx, fy, cx, cy, full[0], full[1], full[3], full[4], full[2]);
    }

    private static double[] Solve(double[,] a, double[] b)
    {
        int n = b.Length;
        for (int c = 0; c < n; c++)
        {
            int p = c;
            for (int r = c + 1; r < n; r++) if (Math.Abs(a[r, c]) > Math.Abs(a[p, c])) p = r;
            if (Math.Abs(a[p, c]) < 1e-300) throw new InvalidOperationException("畸变换算退化。");
            for (int k = 0; k < n; k++) (a[c, k], a[p, k]) = (a[p, k], a[c, k]);
            (b[c], b[p]) = (b[p], b[c]);
            for (int r = c + 1; r < n; r++)
            {
                double s = a[r, c] / a[c, c];
                for (int k = c; k < n; k++) a[r, k] -= s * a[c, k];
                b[r] -= s * b[c];
            }
        }
        var x = new double[n];
        for (int r = n - 1; r >= 0; r--)
        {
            double s = b[r];
            for (int k = r + 1; k < n; k++) s -= a[r, k] * x[k];
            x[r] = s / a[r, r];
        }
        return x;
    }
#endif
}
