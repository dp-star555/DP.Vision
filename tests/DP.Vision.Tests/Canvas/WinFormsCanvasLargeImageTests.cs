using System;
using System.Drawing;
using System.Linq;
using DP.Vision.Winform;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Tests;

/// <summary>
/// WinForms 画布在大图（8K、16K）适应窗口、缩到很小、放到 1:1 时绘制密集轮廓不出错。
/// 以前在 Graphics 上设缩放变换、用 2/Scale 宽的画笔描边，缩小看 8K 图时画笔在原图坐标里有几十像素宽，
/// GDI+ 加宽每段不到 1 像素的折线时报 OutOfMemoryException（Demo 点“8K × 8K”即崩）。
/// </summary>
[TestClass]
public sealed class WinFormsCanvasLargeImageTests
{
    [TestMethod]
    [DataRow(2544, 1608)]
    [DataRow(8192, 8192)]
    [DataRow(16384, 16384)]
    public void DenseContoursOnLargeImage_RenderAtAnyZoom(int width, int height)
    {
        using var canvas = new VisionCanvasControl { Width = 1280, Height = 860 };
        using var source = new Pattern(width, height);
        var contours = Enumerable.Range(0, 20).Select(c => new Visual("xld-" + c, new ContourGeometry(
            Enumerable.Range(0, 5000).Select(i => new PointD(
                width * .4 + width * .5 * i / 4999,
                height * .1 + c * height * .038 + Math.Sin(i * .03) * height * .01))))).ToArray();
        var layers = new[]
        {
            new CanvasLayer("xld", ELayerKind.Xld, contours, 1),
            new CanvasLayer("rois", ELayerKind.Roi, new[]
            {
                new Visual("circle", new EllipseGeometry(new PointD(width * .2, height * .6), width * .06, width * .06), 0xFF33AAFF),
                new Visual("filled", new ContourGeometry(new[] { new PointD(width * .1, height * .7), new PointD(width * .3, height * .7), new PointD(width * .2, height * .9) }, true, true), 0xFF66FFFF),
            }, 2),
            new CanvasLayer("notes", ELayerKind.Annotation, new[]
            {
                new Visual("note", new ContourGeometry(new[] { new PointD(width * .05, height * .05) }), 0xFFFFFF55, $"{width}×{height}"),
            }, 3),
        };
        using (var frame = new CanvasFrame("large", 1, source, new GeometryOverlay("large", layers))) canvas.Present(frame);
        using var bitmap = new Bitmap(canvas.Width, canvas.Height);
        using var graphics = Graphics.FromImage(bitmap);

        canvas.FitToWindow();
        canvas.RenderTo(graphics);
        // 缩到适应窗口的 1/8，再放大到 1:1 看轮廓中段。
        var center = new PointD(canvas.Width / 2.0, canvas.Height / 2.0);
        canvas.Viewport.Zoom(.125, center);
        canvas.RenderTo(graphics);
        canvas.FitToWindow();
        canvas.Viewport.Zoom(1 / canvas.Viewport.Scale, center);
        canvas.RenderTo(graphics);
    }

    private sealed class Pattern : IImageSource
    {
        public Pattern(int width, int height) => Info = new ImageInfo(width, height, EPixelLayout.Gray8);
        public ImageInfo Info { get; }
        public IImageSource Retain() => new Pattern(Info.Width, Info.Height);

        public IImageSource ReadTile(int level, int x, int y, int size)
        {
            int factor = 1 << level;
            int width = Math.Min(size, (Info.Width + factor - 1) / factor - x * size);
            int height = Math.Min(size, (Info.Height + factor - 1) / factor - y * size);
            var pixels = new byte[width * height];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = (byte)(((x * size + i % width) / 32 + (y * size + i / width) / 32) % 2 == 0 ? 50 : 80);
            return VisionImage.CopyFrom(new ImageInfo(width, height, EPixelLayout.Gray8), pixels);
        }

        public void CopyTo(int sourceOffset, byte[] destination, int destinationOffset, int count)
        {
            for (int i = 0; i < count; i++) destination[destinationOffset + i] = 50;
        }

        public void Dispose() { }
    }
}
