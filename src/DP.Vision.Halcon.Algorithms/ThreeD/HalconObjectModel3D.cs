#if HALCON_SDK
using System;
using HalconDotNet;

namespace DP.Vision.Halcon;

/// <summary>中立点云与 HALCON 3D 对象模型之间的转换（只传坐标；无效点在转换前去掉）。调用方负责 ClearObjectModel3d。</summary>
internal static class HalconObjectModel3D
{
    /// <summary>由只含有效点的点云生成对象模型。</summary>
    public static HTuple FromCloud(VisionPointCloud cloud)
    {
        var xyz = cloud.ToPositionArray(); int n = cloud.Count;
        var x = new double[n]; var y = new double[n]; var z = new double[n];
        for (int i = 0; i < n; i++) { x[i] = xyz[i * 3]; y[i] = xyz[i * 3 + 1]; z[i] = xyz[i * 3 + 2]; }
        HOperatorSet.GenObjectModel3dFromPoints(new HTuple(x), new HTuple(y), new HTuple(z), out HTuple model);
        return model;
    }

    /// <summary>读出对象模型的坐标为无序点云。</summary>
    public static VisionPointCloud ToCloud(HTuple model, string unit)
    {
        HOperatorSet.GetObjectModel3dParams(model, "num_points", out HTuple count);
        int n = count.I;
        if (n == 0) return VisionPointCloud.Adopt(Array.Empty<float>(), unit: unit);
        HOperatorSet.GetObjectModel3dParams(model, "point_coord_x", out HTuple x);
        HOperatorSet.GetObjectModel3dParams(model, "point_coord_y", out HTuple y);
        HOperatorSet.GetObjectModel3dParams(model, "point_coord_z", out HTuple z);
        double[] xs = x.ToDArr(), ys = y.ToDArr(), zs = z.ToDArr();
        var xyz = new float[n * 3];
        for (int i = 0; i < n; i++) { xyz[i * 3] = (float)xs[i]; xyz[i * 3 + 1] = (float)ys[i]; xyz[i * 3 + 2] = (float)zs[i]; }
        return VisionPointCloud.Adopt(xyz, unit: unit);
    }

    public static void Clear(HTuple? model) { if (model != null && model.Length > 0) HOperatorSet.ClearObjectModel3d(model); }
}
#endif
