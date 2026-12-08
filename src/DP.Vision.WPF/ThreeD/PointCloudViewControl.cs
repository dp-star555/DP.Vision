using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DP.Vision.WPF;

/// <summary>
/// 原生 WPF 点云查看控件：左键拖动旋转，右键或中键拖动平移，滚轮缩放，双击复位为俯视全览；鼠标悬停显示最近点坐标。
/// 渲染由与 UI 无关的 <see cref="PointCloudRenderer"/> 完成（Z 缓冲软件渲染），控件只负责贴图和交互，
/// 因此不依赖 Viewport3D/第三方 3D 库，百万级点云也不会生成海量 WPF 几何对象。拖动期间按 <see cref="InteractiveMaxPoints"/> 抽稀。
/// 高度图请用 <see cref="HeightMapRendering.ToColorImage"/> 转成伪彩图后放进 <see cref="VisionCanvasControl"/>，以复用 ROI 与测量叠加。
/// </summary>
public sealed class PointCloudViewControl : FrameworkElement
{
    private PointCloudRenderer? _renderer;
    private PointCloudFrame? _frame;
    private WriteableBitmap? _bitmap;
    private Point? _drag; private MouseButton _dragButton;
    private int? _hover;
    private PointCloudRenderOptions _options = new PointCloudRenderOptions();
    private IReadOnlyList<PointCloudOverlay> _overlays = Array.Empty<PointCloudOverlay>();

    /// <summary>创建控件。</summary>
    public PointCloudViewControl()
    {
        Focusable = true; ClipToBounds = true;
        SizeChanged += (_, __) => Redraw(false);
    }

    /// <summary>当前相机，可读写；修改后调用 <see cref="Redraw"/>。</summary>
    public PointCloudView View { get; private set; } = new PointCloudView();

    /// <summary>显示设置；赋值后自动重绘。</summary>
    public PointCloudRenderOptions Options
    {
        get => _options;
        set { _options = value ?? throw new ArgumentNullException(nameof(value)); Redraw(false); }
    }

    /// <summary>三维线框叠加（基准面、裁剪盒、截面线）；赋值后重绘。null 视为无叠加。</summary>
    public IReadOnlyList<PointCloudOverlay> Overlays
    {
        get => _overlays;
        set { _overlays = value ?? Array.Empty<PointCloudOverlay>(); InvalidateVisual(); }
    }

    /// <summary>拖动时最多绘制的点数，保证交互帧率；0 表示不抽稀。</summary>
    public int InteractiveMaxPoints { get; set; } = 300_000;

    /// <summary>显示的点云；赋值后视图复位为俯视全览。null 清空。</summary>
    public VisionPointCloud? Cloud
    {
        get => _renderer?.Cloud;
        set
        {
            _renderer = value == null ? null : new PointCloudRenderer(value);
            _hover = null;
            ResetView();
        }
    }

    /// <summary>当前悬停的点索引。</summary>
    public int? HoveredIndex => _hover;

    /// <summary>悬停点变化时触发，参数为点索引（null 表示没有点）。</summary>
    public event EventHandler<int?>? HoveredPointChanged;

    /// <summary>复位为俯视全览（屏幕右 = +X，屏幕下 = +Y，与高度图方向一致）。</summary>
    public void ResetView() { View = new PointCloudView { FieldOfView = View.FieldOfView }; if (_renderer?.Bounds is Box3D b) View.Fit(b); Redraw(false); }

    /// <summary>设为 45° 斜视。</summary>
    public void SetIsometricView() { View.Yaw = -Math.PI / 6; View.Pitch = Math.PI / 4; Redraw(false); }

    /// <summary>设为侧视（Z 向上）。</summary>
    public void SetSideView() { View.Yaw = 0; View.Pitch = 0; Redraw(false); }

    /// <summary>按当前相机重绘。</summary><param name="interactive">是否交互中（抽稀）。</param>
    public void Redraw(bool interactive = false)
    {
        int w = (int)Math.Max(1, Math.Round(ActualWidth)), h = (int)Math.Max(1, Math.Round(ActualHeight));
        if (_renderer == null || ActualWidth < 1 || ActualHeight < 1) { _frame = null; InvalidateVisual(); return; }
        var dpi = VisualTreeHelper.GetDpi(this);
        int pw = Math.Max(1, (int)Math.Round(w * dpi.DpiScaleX)), ph = Math.Max(1, (int)Math.Round(h * dpi.DpiScaleY));
        var options = new PointCloudRenderOptions
        {
            Coloring = _options.Coloring, Palette = _options.Palette, Low = _options.Low, High = _options.High, PointSize = _options.PointSize,
            Background = _options.Background, SolidColor = _options.SolidColor, Focus = _options.Focus, FocusDim = _options.FocusDim,
            MaxPoints = interactive && InteractiveMaxPoints > 0 ? (_options.MaxPoints > 0 ? Math.Min(_options.MaxPoints, InteractiveMaxPoints) : InteractiveMaxPoints) : _options.MaxPoints,
        };
        _frame = _renderer.Render(View, pw, ph, options, _frame);
        if (_bitmap == null || _bitmap.PixelWidth != pw || _bitmap.PixelHeight != ph)
            _bitmap = new WriteableBitmap(pw, ph, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Bgra32, null);
        _bitmap.WritePixels(new Int32Rect(0, 0, pw, ph), _frame.Pixels, pw * 4, 0);
        InvalidateVisual();
    }

    /// <inheritdoc/>
    protected override void OnRender(DrawingContext drawingContext)
    {
        var bounds = new Rect(0, 0, ActualWidth, ActualHeight);
        drawingContext.DrawRectangle(new SolidColorBrush(Color.FromRgb((byte)(_options.Background >> 16), (byte)(_options.Background >> 8), (byte)_options.Background)), null, bounds);
        if (_bitmap != null && _frame != null) drawingContext.DrawImage(_bitmap, bounds);
        if (_renderer != null) DrawOverlays(drawingContext);
        string text = _renderer == null ? "无点云" : _hover is int i ? Describe(i) : FormattableString.Invariant($"{_renderer.ValidCount} 点  左键旋转 · 右键平移 · 滚轮缩放 · 双击复位");
        var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Microsoft YaHei UI"), 12, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        drawingContext.DrawRectangle(new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)), null, new Rect(4, ActualHeight - formatted.Height - 8, formatted.Width + 8, formatted.Height + 4));
        drawingContext.DrawText(formatted, new Point(8, ActualHeight - formatted.Height - 6));
    }

    // 叠加线框按当前相机投影后直接画线（逻辑像素）；线框总在点云之上，便于看清基准面和截面位置。
    private void DrawOverlays(DrawingContext drawingContext)
    {
        double legendY = 6;
        foreach (var overlay in _overlays)
        {
            var color = Color.FromRgb((byte)(overlay.Color >> 16), (byte)(overlay.Color >> 8), (byte)overlay.Color);
            var pen = new Pen(new SolidColorBrush(color), 1.5); pen.Freeze();
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                foreach (var line in overlay.Polylines)
                {
                    bool open = false;
                    foreach (var vertex in line)
                    {
                        if (View.Project(vertex, ActualWidth, ActualHeight) is not PointD p) { open = false; continue; }
                        var point = new Point(p.X, p.Y);
                        if (open) g.LineTo(point, true, false); else { g.BeginFigure(point, false, false); open = true; }
                    }
                }
            }
            geometry.Freeze();
            drawingContext.DrawGeometry(null, pen, geometry);
            if (overlay.Name.Length == 0) continue;
            var label = new FormattedText(overlay.Name, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Microsoft YaHei UI"), 12, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            drawingContext.DrawRectangle(new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)), null, new Rect(4, legendY - 2, label.Width + 26, label.Height + 4));
            drawingContext.DrawLine(pen, new Point(8, legendY + label.Height / 2), new Point(24, legendY + label.Height / 2));
            drawingContext.DrawText(label, new Point(28, legendY));
            legendY += label.Height + 6;
        }
    }

    private string Describe(int index)
    {
        var cloud = _renderer!.Cloud; var p = cloud[index];
        var text = FormattableString.Invariant($"#{index}  X {p.X:F4}  Y {p.Y:F4}  Z {p.Z:F4} {cloud.Unit}");
        if (cloud.IsOrganized) text += FormattableString.Invariant($"  (列 {index % cloud.Width}, 行 {index / cloud.Width})");
        if (cloud.HasIntensities) text += FormattableString.Invariant($"  强度 {cloud.GetIntensity(index):G5}");
        return text;
    }

    /// <inheritdoc/>
    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2) { ResetView(); e.Handled = true; return; }
        _drag = e.GetPosition(this); _dragButton = e.ChangedButton; CaptureMouse(); e.Handled = true;
    }

    /// <inheritdoc/>
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var position = e.GetPosition(this);
        if (_drag is Point start)
        {
            double dx = position.X - start.X, dy = position.Y - start.Y; _drag = position;
            if (_dragButton == MouseButton.Left) View.Orbit(dx, dy); else View.Pan(dx, dy, ActualHeight);
            Redraw(true);
            return;
        }
        if (_frame == null) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        var hit = _frame.Pick((int)(position.X * dpi.DpiScaleX), (int)(position.Y * dpi.DpiScaleY), 4);
        if (hit != _hover) { _hover = hit; HoveredPointChanged?.Invoke(this, hit); InvalidateVisual(); }
    }

    /// <inheritdoc/>
    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (_drag == null) return;
        _drag = null; ReleaseMouseCapture(); Redraw(false); e.Handled = true;
    }

    /// <inheritdoc/>
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        View.Zoom(Math.Pow(1.0015, e.Delta)); Redraw(false); e.Handled = true;
    }

    /// <inheritdoc/>
    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover != null) { _hover = null; HoveredPointChanged?.Invoke(this, null); InvalidateVisual(); }
    }
}
