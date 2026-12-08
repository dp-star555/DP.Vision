using System;

namespace DP.Vision;

/// <summary>
/// 与 UI 框架无关的点云软件渲染器（Z 缓冲、方块点）：WPF/WinForms 控件只需把 <see cref="PointCloudFrame.Pixels"/> 贴到位图。
/// 构造时复制一次坐标与颜色，之后每次换视角只做投影，百万点约十几毫秒。
/// </summary>
public sealed class PointCloudRenderer
{
    private readonly float[] _xyz;
    private readonly float[]? _intensity;
    private readonly byte[]? _rgb;
    private readonly int[] _valid;
    private readonly (double Low, double High) _heightRange, _intensityRange;

    /// <summary>准备渲染数据。</summary><param name="cloud">点云。</param>
    public PointCloudRenderer(VisionPointCloud cloud)
    {
        Cloud = cloud ?? throw new ArgumentNullException(nameof(cloud));
        _xyz = cloud.ToPositionArray(); _intensity = cloud.ToIntensityArray(); _rgb = cloud.ToColorArray();
        var valid = new int[cloud.Count]; int n = 0;
        var z = new float[cloud.Count];
        for (int i = 0; i < cloud.Count; i++)
        {
            float x = _xyz[i * 3], y = _xyz[i * 3 + 1], zz = _xyz[i * 3 + 2];
            if (float.IsNaN(x) || float.IsNaN(y) || float.IsNaN(zz) || float.IsInfinity(x) || float.IsInfinity(y) || float.IsInfinity(zz)) continue;
            valid[n] = i; z[n] = zz; n++;
        }
        Array.Resize(ref valid, n); Array.Resize(ref z, n);
        _valid = valid;
        _heightRange = HeightMapRendering.Percentiles(z, .005, .995);
        if (_intensity != null) { var it = new float[n]; for (int k = 0; k < n; k++) it[k] = _intensity[valid[k]]; _intensityRange = HeightMapRendering.Percentiles(it, .005, .995); }
        Bounds = cloud.GetBounds();
    }

    /// <summary>被渲染的点云。</summary>
    public VisionPointCloud Cloud { get; }
    /// <summary>有效点包围盒；没有有效点时为 null。</summary>
    public Box3D? Bounds { get; }
    /// <summary>有效点数。</summary>
    public int ValidCount => _valid.Length;
    /// <summary>默认色阶（有效高度 0.5%/99.5% 分位）。</summary>
    public (double Low, double High) HeightRange => _heightRange;

    /// <summary>渲染一帧。</summary><param name="view">相机。</param><param name="width">像素宽。</param><param name="height">像素高。</param><param name="options">设置；null 用默认。</param><returns>帧。</returns>
    public PointCloudFrame Render(PointCloudView view, int width, int height, PointCloudRenderOptions? options = null)
    {
        if (view == null) throw new ArgumentNullException(nameof(view));
        if (width < 1 || height < 1 || (long)width * height > 64_000_000) throw new ArgumentOutOfRangeException(nameof(width));
        options ??= new PointCloudRenderOptions();
        int size = Math.Max(1, Math.Min(8, options.PointSize));
        var pixels = new byte[width * height * 4];
        var indices = new int[width * height];
        var depth = new float[width * height];
        byte bgB = (byte)options.Background, bgG = (byte)(options.Background >> 8), bgR = (byte)(options.Background >> 16);
        for (int i = 0, o = 0; i < indices.Length; i++, o += 4) { pixels[o] = bgB; pixels[o + 1] = bgG; pixels[o + 2] = bgR; pixels[o + 3] = 255; indices[i] = -1; depth[i] = float.MaxValue; }

        var (r, u, f) = view.Basis(); var eye = view.Eye;
        bool ortho = view.FieldOfView <= 0;
        double focal = height / 2.0 / Math.Tan((ortho ? 30 : view.FieldOfView) * Math.PI / 360);
        double orthoScale = focal / view.Distance, cx = width / 2.0, cy = height / 2.0, near = view.Distance * 1e-3;
        var coloring = options.Coloring;
        if (coloring == EPointCloudColoring.Intensity && _intensity == null) coloring = EPointCloudColoring.Height;
        if (coloring == EPointCloudColoring.Rgb && _rgb == null) coloring = EPointCloudColoring.Height;
        var (lo, hi) = coloring == EPointCloudColoring.Intensity ? _intensityRange : _heightRange;
        if (coloring == EPointCloudColoring.Height) { lo = options.Low ?? lo; hi = options.High ?? hi; }
        if (!(hi > lo)) hi = lo + 1e-6;
        double k = 255 / (hi - lo);
        var table = HeightPalette.BuildBgrTable(coloring == EPointCloudColoring.Intensity ? EHeightPalette.Gray : options.Palette);
        byte sB = (byte)options.SolidColor, sG = (byte)(options.SolidColor >> 8), sR = (byte)(options.SolidColor >> 16);
        int step = options.MaxPoints > 0 && _valid.Length > options.MaxPoints ? (_valid.Length + options.MaxPoints - 1) / options.MaxPoints : 1;
        int half = (size - 1) / 2;
        for (int v = 0; v < _valid.Length; v += step)
        {
            int i = _valid[v], o3 = i * 3;
            double dx = _xyz[o3] - eye.X, dy = _xyz[o3 + 1] - eye.Y, dz = _xyz[o3 + 2] - eye.Z;
            double zc = dx * f.X + dy * f.Y + dz * f.Z;
            if (zc <= near) continue;
            double xc = dx * r.X + dy * r.Y + dz * r.Z, yc = dx * u.X + dy * u.Y + dz * u.Z;
            double s = ortho ? orthoScale : focal / zc;
            int sx = (int)Math.Floor(cx + xc * s) - half, sy = (int)Math.Floor(cy - yc * s) - half;
            if (sx >= width || sy >= height || sx + size <= 0 || sy + size <= 0) continue;
            byte b, g, rr;
            switch (coloring)
            {
                case EPointCloudColoring.Rgb: rr = _rgb![o3]; g = _rgb[o3 + 1]; b = _rgb[o3 + 2]; break;
                case EPointCloudColoring.Solid: b = sB; g = sG; rr = sR; break;
                default:
                {
                    double value = coloring == EPointCloudColoring.Intensity ? _intensity![i] : _xyz[o3 + 2];
                    double q = (value - lo) * k; int qi = q <= 0 ? 0 : q >= 255 ? 255 : (int)(q + .5);
                    b = table[qi * 3]; g = table[qi * 3 + 1]; rr = table[qi * 3 + 2]; break;
                }
            }
            float d = (float)zc;
            for (int yy = Math.Max(0, sy); yy < Math.Min(height, sy + size); yy++)
                for (int xx = Math.Max(0, sx); xx < Math.Min(width, sx + size); xx++)
                {
                    int p = yy * width + xx;
                    if (d >= depth[p]) continue;
                    depth[p] = d; indices[p] = i;
                    int o = p * 4; pixels[o] = b; pixels[o + 1] = g; pixels[o + 2] = rr;
                }
        }
        return new PointCloudFrame(width, height, pixels, indices);
    }
}
