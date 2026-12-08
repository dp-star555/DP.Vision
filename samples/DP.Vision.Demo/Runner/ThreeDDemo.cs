using System;
using System.IO;
using DP.Vision.Algorithms;
using Controls = System.Windows.Controls;
using Wpf = System.Windows;

namespace DP.Vision.Demo;

/// <summary>
/// 3D 演示（WPF，参数 --3d）：打开 PLY/PCD/XYZ 点云或 TIFF 深度图，点云查看 + 伪彩高度图，并用基准面拟合和高度测量给出整幅统计。
/// "生成示例"是合成的台阶面，仅用于操作演示，不是检测验收数据。
/// </summary>
internal static class ThreeDDemo
{
    internal static void Run()
    {
        var app = new Wpf.Application();
        var view = new DP.Vision.WPF.PointCloudViewControl();
        var canvas = new DP.Vision.WPF.VisionCanvasControl();
        var status = new Controls.TextBlock { Margin = new Wpf.Thickness(6), TextWrapping = Wpf.TextWrapping.Wrap };
        var tabs = new Controls.TabControl();
        tabs.Items.Add(new Controls.TabItem { Header = "点云", Content = view });
        tabs.Items.Add(new Controls.TabItem { Header = "高度图（伪彩）", Content = canvas });
        var toolbar = new Controls.WrapPanel { Margin = new Wpf.Thickness(4) };
        long sequence = 0;

        void Show(VisionPointCloud cloud, VisionHeightMap? map)
        {
            view.Cloud = cloud;
            string text = FormattableString.Invariant($"点数 {cloud.Count}，有效 {cloud.CountValid()}{(cloud.IsOrganized ? $"，有序 {cloud.Width}×{cloud.Height}" : "")}。");
            try
            {
                var plane = new PlaneFitter().Fit(cloud, new PlaneFitOptions { DistanceThreshold = .05 });
                text += "\n" + plane.Summary;
                if (map != null) text += "\n相对基准面：" + new HeightMeasurer().Measure(map, null, plane.Plane).Summary;
            }
            catch (Exception error) { text += "\n基准面：" + error.Message; }
            if (map != null)
            {
                using var image = HeightMapRendering.ToColorImage(map);
                using var frame = new CanvasFrame("height", ++sequence, image);
                canvas.Present(frame);
                canvas.FitToWindow();
            }
            status.Text = text;
        }

        Controls.Button Button(string text, Action click)
        {
            var b = new Controls.Button { Content = text, Margin = new Wpf.Thickness(2), Padding = new Wpf.Thickness(8, 2, 8, 2) };
            b.Click += (_, __) => { try { click(); } catch (Exception error) { Wpf.MessageBox.Show(error.Message, "3D 演示"); } };
            toolbar.Children.Add(b); return b;
        }

        Button("生成示例", () => { var map = Sample(); Show(map.ToPointCloud(), map); });
        Button("打开点云…", () =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "点云|*.ply;*.pcd;*.xyz;*.txt;*.csv;*.asc;*.pts|所有文件|*.*" };
            if (dialog.ShowDialog() != true) return;
            var cloud = PointCloudFile.Read(dialog.FileName);
            Show(cloud, null);
        });
        Button("打开深度图…", () =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "深度图 TIFF|*.tif;*.tiff" };
            if (dialog.ShowDialog() != true) return;
            var map = HeightMapFile.Read(dialog.FileName, new HeightMapReadOptions { InvalidValue = Path.GetFileName(dialog.FileName).Contains("u16") ? 0 : (double?)null });
            Show(map.ToPointCloud(), map);
        });
        Button("俯视", view.ResetView);
        Button("斜视", view.SetIsometricView);
        Button("侧视", view.SetSideView);
        Button("切换着色", () =>
        {
            var o = view.Options; o.Coloring = (EPointCloudColoring)(((int)o.Coloring + 1) % 4); view.Options = o;
        });
        Button("透视/正交", () => { view.View.FieldOfView = view.View.FieldOfView > 0 ? 0 : 30; view.Redraw(); });

        var root = new Controls.DockPanel();
        Controls.DockPanel.SetDock(toolbar, Controls.Dock.Top); Controls.DockPanel.SetDock(status, Controls.Dock.Bottom);
        root.Children.Add(toolbar); root.Children.Add(status); root.Children.Add(tabs);
        var window = new Wpf.Window { Title = "DP.Vision — 3D 点云与高度图（演示数据非检测验收）", Width = 1200, Height = 850, Content = root };
        window.Loaded += (_, __) => { var map = Sample(); Show(map.ToPointCloud(), map); };
        app.Run(window);
    }

    /// <summary>合成 400×300 台阶面：倾斜底面 + 凸台 + 圆孔 + 少量噪声与空洞。</summary>
    private static VisionHeightMap Sample()
    {
        int w = 400, h = 300; var z = new float[w * h]; var random = new Random(1);
        for (int r = 0; r < h; r++)
            for (int c = 0; c < w; c++)
            {
                double v = .002 * c + .001 * r + (random.NextDouble() - .5) * .01;
                if (c > 120 && c < 280 && r > 90 && r < 210) v += 2;
                double dx = c - 320, dy = r - 220; if (dx * dx + dy * dy < 900) v -= 1;
                z[r * w + c] = random.NextDouble() < .002 ? float.NaN : (float)v;
            }
        return VisionHeightMap.Adopt(w, h, z, .05, .05);
    }
}
