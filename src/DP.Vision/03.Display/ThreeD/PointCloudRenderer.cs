using System;
using System.Threading.Tasks;

namespace DP.Vision;

/// <summary>
/// 与 UI 框架无关的点云软件渲染器（Z 缓冲、方块点）：WPF/WinForms 控件只需把 <see cref="PointCloudFrame.Pixels"/> 贴到位图。
/// 构造时只读引用点云内部数据（不复制），之后每次换视角只做投影（并行）和按条带并行光栅化。同一实例不支持多线程同时渲染。
/// </summary>
public sealed class PointCloudRenderer
{
    private readonly float[] _xyz;
    private readonly float[]? _intensity;
    private readonly byte[]? _rgb;
    private readonly int[]? _valid; // 全部有效时为 null，省一份索引表
    private readonly int _validCount;
    private readonly (double Low, double High) _heightRange, _intensityRange;
    // 投影缓冲在多次渲染间复用（交互拖动时每秒数十帧）；因此同一个渲染器不能被多个线程同时 Render。
    private int[]? _sx, _sy, _color; private float[]? _depth, _zbuffer;
    private RegionGeometry? _focusRegion; private bool[]? _focusMask;

    /// <summary>准备渲染数据：直接只读引用点云内部数组（点云不可变），不复制坐标与颜色。</summary><param name="cloud">点云。</param>
    public PointCloudRenderer(VisionPointCloud cloud)
    {
        Cloud = cloud ?? throw new ArgumentNullException(nameof(cloud));
        _xyz = cloud.RawPositions; _intensity = cloud.RawIntensities; _rgb = cloud.RawColors;
        int count = cloud.Count, n = cloud.CountValid();
        var xyz = _xyz;
        _valid = n == count ? null : Chunks.Where(count, i => xyz[i * 3] - xyz[i * 3] == 0 && xyz[i * 3 + 1] - xyz[i * 3 + 1] == 0 && xyz[i * 3 + 2] - xyz[i * 3 + 2] == 0);
        _validCount = n;
        _heightRange = HeightMapRendering.Percentiles(_xyz, 2, 3, count, .005, .995);
        if (_intensity != null) _intensityRange = HeightMapRendering.Percentiles(_intensity, 0, 1, count, .005, .995);
        Bounds = cloud.GetBounds();
    }

    /// <summary>被渲染的点云。</summary>
    public VisionPointCloud Cloud { get; }
    /// <summary>有效点包围盒；没有有效点时为 null。</summary>
    public Box3D? Bounds { get; }
    /// <summary>有效点数。</summary>
    public int ValidCount => _validCount;
    /// <summary>默认色阶（有效高度 0.5%/99.5% 分位）。</summary>
    public (double Low, double High) HeightRange => _heightRange;

    /// <summary>渲染一帧。</summary><param name="view">相机。</param><param name="width">像素宽。</param><param name="height">像素高。</param><param name="options">设置；null 用默认。</param><returns>帧。</returns>
    /// <param name="reuse">上一帧；尺寸相同时直接覆盖它的像素与索引缓冲（交互时避免每帧新分配数十 MB），返回的就是它。</param>
    public PointCloudFrame Render(PointCloudView view, int width, int height, PointCloudRenderOptions? options = null, PointCloudFrame? reuse = null)
    {
        if (view == null) throw new ArgumentNullException(nameof(view));
        if (width < 1 || height < 1 || (long)width * height > 64_000_000) throw new ArgumentOutOfRangeException(nameof(width));
        options ??= new PointCloudRenderOptions();
        int size = Math.Max(1, Math.Min(8, options.PointSize));
        bool reusing = reuse != null && reuse.Width == width && reuse.Height == height;
        var pixels = reusing ? reuse!.Pixels : new byte[width * height * 4];
        var indices = reusing ? reuse!.Indices : new int[width * height];
        if (_zbuffer == null || _zbuffer.Length != width * height) _zbuffer = new float[width * height];
        var depth = _zbuffer;
        byte bgB = (byte)options.Background, bgG = (byte)(options.Background >> 8), bgR = (byte)(options.Background >> 16);
        for (int i = 0, o = 0; i < indices.Length; i++, o += 4) { pixels[o] = bgB; pixels[o + 1] = bgG; pixels[o + 2] = bgR; pixels[o + 3] = 255; indices[i] = -1; depth[i] = float.MaxValue; }

        var (r, u, f) = view.Basis(); var eye = view.Eye;
        bool ortho = view.FieldOfView <= 0;
        double focal = height / 2.0 / Math.Tan((ortho ? 30 : view.FieldOfView) * Math.PI / 360);
        double orthoScale = focal / view.Distance, cx = width / 2.0, cy = height / 2.0, near = view.Distance * 1e-3;
        // 深度按相机距离归一后存 float：坐标极大（1e38 量级）时直接存 float 会变成无穷大，深度比较全部失效。
        double invDistance = 1 / view.Distance;
        var coloring = options.Coloring;
        if (coloring == EPointCloudColoring.Intensity && _intensity == null) coloring = EPointCloudColoring.Height;
        if (coloring == EPointCloudColoring.Rgb && _rgb == null) coloring = EPointCloudColoring.Height;
        var (lo, hi) = coloring == EPointCloudColoring.Intensity ? _intensityRange : _heightRange;
        if (coloring == EPointCloudColoring.Height)
        {
            // 非有限的手动色阶按自动处理，避免 NaN 让颜色索引越界。
            if (options.Low is double l && l - l == 0) lo = l;
            if (options.High is double h && h - h == 0) hi = h;
        }
        if (!(hi > lo)) hi = lo + 1e-6;
        double k = 255 / (hi - lo);
        var table = HeightPalette.BuildBgrTable(coloring == EPointCloudColoring.Intensity ? EHeightPalette.Gray : options.Palette);
        byte sB = (byte)options.SolidColor, sG = (byte)(options.SolidColor >> 8), sR = (byte)(options.SolidColor >> 16);
        int step = options.MaxPoints > 0 && _validCount > options.MaxPoints ? (_validCount + options.MaxPoints - 1) / options.MaxPoints : 1;
        int half = (size - 1) / 2;
        var focus = FocusMask(options.Focus);
        double dim = double.IsNaN(options.FocusDim) ? .3 : Math.Max(0, Math.Min(1, options.FocusDim));
        int dimScale = (int)Math.Round(dim * 256);
        int drawn = (_validCount + step - 1) / step;
        if (_sx == null || _sx.Length < drawn) { _sx = new int[drawn]; _sy = new int[drawn]; _depth = new float[drawn]; _color = new int[drawn]; }
        int[] psx = _sx, psy = _sy!, pcol = _color!; float[] pdep = _depth!;
        // 第一步并行投影：屏幕位置、深度、颜色；不可见的点 sx 记 int.MinValue。
        const int Chunk = 1 << 15;
        Parallel.For(0, (drawn + Chunk - 1) / Chunk, VisionParallel.Options(), chunk =>
        {
            for (int m = chunk * Chunk, end = Math.Min(drawn, m + Chunk); m < end; m++)
            {
                int i = _valid == null ? m * step : _valid[m * step], o3 = i * 3;
                double dx = _xyz[o3] - eye.X, dy = _xyz[o3 + 1] - eye.Y, dz = _xyz[o3 + 2] - eye.Z;
                double zc = dx * f.X + dy * f.Y + dz * f.Z;
                if (zc <= near) { psx[m] = int.MinValue; continue; }
                double xc = dx * r.X + dy * r.Y + dz * r.Z, yc = dx * u.X + dy * u.Y + dz * u.Z;
                double s = ortho ? orthoScale : focal / zc;
                double fx = Math.Floor(cx + xc * s), fy = Math.Floor(cy - yc * s);
                if (fx - half >= width || fy - half >= height || fx - half + size <= 0 || fy - half + size <= 0) { psx[m] = int.MinValue; continue; }
                psx[m] = (int)fx - half; psy[m] = (int)fy - half; pdep[m] = (float)(zc * invDistance);
                int color;
                switch (coloring)
                {
                    case EPointCloudColoring.Rgb: color = _rgb![o3 + 2] | _rgb[o3 + 1] << 8 | _rgb[o3] << 16; break;
                    case EPointCloudColoring.Solid: color = sB | sG << 8 | sR << 16; break;
                    default:
                    {
                        double value = coloring == EPointCloudColoring.Intensity ? _intensity![i] : _xyz[o3 + 2];
                        int qi = HeightMapRendering.Quantize((value - lo) * k);
                        color = table[qi * 3] | table[qi * 3 + 1] << 8 | table[qi * 3 + 2] << 16; break;
                    }
                }
                if (focus != null && !focus[i])
                    color = ((color & 0xFF) * dimScale >> 8) | (((color >> 8) & 0xFF) * dimScale >> 8) << 8 | (((color >> 16) & 0xFF) * dimScale >> 8) << 16;
                pcol[m] = color;
            }
        });
        // 第二步按水平条带并行光栅化：每条带只写自己的行，点仍按原顺序处理，结果与串行逐点绘制完全相同。
        int bands = Math.Max(1, Math.Min(Environment.ProcessorCount, height / 16));
        Parallel.For(0, bands, VisionParallel.Options(), band =>
        {
            int top = (int)((long)height * band / bands), bottom = (int)((long)height * (band + 1) / bands);
            for (int m = 0; m < drawn; m++)
            {
                int sx = psx[m]; if (sx == int.MinValue) continue;
                int sy = psy[m]; if (sy >= bottom || sy + size <= top) continue;
                float d = pdep[m]; int color = pcol[m], i = _valid == null ? m * step : _valid[m * step];
                for (int yy = Math.Max(top, sy); yy < Math.Min(bottom, sy + size); yy++)
                    for (int xx = Math.Max(0, sx); xx < Math.Min(width, sx + size); xx++)
                    {
                        int p = yy * width + xx;
                        if (d >= depth[p]) continue;
                        depth[p] = d; indices[p] = i;
                        int o = p * 4; pixels[o] = (byte)color; pixels[o + 1] = (byte)(color >> 8); pixels[o + 2] = (byte)(color >> 16);
                    }
            }
        });
        return reusing ? reuse! : new PointCloudFrame(width, height, pixels, indices);
    }

    // 关注掩膜按区域实例缓存：同一区域反复重绘（拖动视角）时只展开一次游程。
    private bool[]? FocusMask(RegionGeometry? region)
    {
        if (region == null || !Cloud.IsOrganized) return null;
        if (ReferenceEquals(region, _focusRegion)) return _focusMask;
        int w = Cloud.Width, h = Cloud.Height;
        var mask = new bool[Cloud.Count];
        foreach (var run in region.Runs)
        {
            if (run.Row < 0 || run.Row >= h) continue;
            int start = Math.Max(0, run.Start), end = Math.Min(w, run.EndExclusive);
            for (int c = start, o = run.Row * w + start; c < end; c++, o++) mask[o] = true;
        }
        _focusRegion = region; _focusMask = mask;
        return mask;
    }
}
