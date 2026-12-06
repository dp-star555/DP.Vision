using System.Linq;

namespace DP.Vision.Conformance;

/// <summary>读码一致性用的 QR 码：版本1、纠错等级M、内容 "DP-VISION-01" 的 21×21 模块图（不含静区）。</summary>
internal static class ConformanceQrCode
{
    /// <summary>编码内容。</summary>
    public const string Text = "DP-VISION-01";

    /// <summary>模块数。</summary>
    public const int Dimension = 21;

    /// <summary>模块图，'#' 为深色模块。</summary>
    public static readonly string[] Modules =
    {
        "#######.#..#..#######",
        "#.....#..#....#.....#",
        "#.###.#.#.#...#.###.#",
        "#.###.#...##..#.###.#",
        "#.###.#..#.##.#.###.#",
        "#.....#.##.##.#.....#",
        "#######.#.#.#.#######",
        ".........##.#........",
        "#.#...##.#.....#..#.#",
        "..##...###.#.....##.#",
        ".##.#.##.#.#######.##",
        ".###...#...#......#.#",
        "##..#.#....###..##..#",
        "........#.#....##.#.#",
        "#######.#....########",
        "#.....#..#..#....##.#",
        "#.###.#..##..##.#.#.#",
        "#.###.#..###.###.....",
        "#.###.#.##.###.##.###",
        "#.....#..#.#.##.#.#.#",
        "#######.#.######..###",
    };

    /// <summary>白底图像，左上角模块位于 (left, top)，每模块 module×module 像素；quarterTurns 为顺时针旋转 90° 的次数。</summary>
    public static IImageSource Image(int width, int height, int left, int top, int module, int quarterTurns = 0)
    {
        var pixels = Enumerable.Repeat((byte)255, width * height).ToArray();
        for (int y = 0; y < Dimension; y++)
            for (int x = 0; x < Dimension; x++)
            {
                // 顺时针旋转一次：原 (x, y) 移到 (n-1-y, x)。
                int rx = x, ry = y;
                for (int t = 0; t < (quarterTurns % 4 + 4) % 4; t++) (rx, ry) = (Dimension - 1 - ry, rx);
                if (Modules[y][x] != '#') continue;
                for (int dy = 0; dy < module; dy++)
                    for (int dx = 0; dx < module; dx++)
                        pixels[(top + ry * module + dy) * width + left + rx * module + dx] = 0;
            }
        return VisionImage.CopyFrom(new ImageInfo(width, height, EPixelLayout.Gray8), pixels);
    }
}
