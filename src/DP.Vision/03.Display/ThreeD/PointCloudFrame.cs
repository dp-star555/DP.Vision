using System;

namespace DP.Vision;

/// <summary>一次渲染的结果：预乘不透明的 BGRA32 像素和每像素对应的点索引（-1 为背景），用于拾取点坐标。</summary>
public sealed class PointCloudFrame
{
    internal PointCloudFrame(int width, int height, byte[] pixels, int[] indices) { Width = width; Height = height; Pixels = pixels; Indices = indices; }
    /// <summary>宽度。</summary>
    public int Width { get; }
    /// <summary>高度。</summary>
    public int Height { get; }
    /// <summary>BGRA32 像素，行距 Width×4，Alpha 恒为 255。属于本帧，调用方可直接交给位图。</summary>
    public byte[] Pixels { get; }
    /// <summary>每个像素最近可见点的索引，-1 为背景。</summary>
    public int[] Indices { get; }

    /// <summary>拾取屏幕位置附近（radius 像素内）离该位置最近的可见点。</summary><param name="x">屏幕 X。</param><param name="y">屏幕 Y。</param><param name="radius">搜索半径。</param><returns>点索引，没有时为 null。</returns>
    public int? Pick(int x, int y, int radius = 4)
    {
        int best = -1; int bestD = int.MaxValue;
        for (int dy = -radius; dy <= radius; dy++)
            for (int dx = -radius; dx <= radius; dx++)
            {
                int px = x + dx, py = y + dy;
                if ((uint)px >= (uint)Width || (uint)py >= (uint)Height) continue;
                int i = Indices[py * Width + px]; int d = dx * dx + dy * dy;
                if (i >= 0 && d < bestD) { best = i; bestD = d; }
            }
        return best >= 0 ? best : (int?)null;
    }
}
