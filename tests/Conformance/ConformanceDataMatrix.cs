using System;
using System.Linq;

namespace DP.Vision.Conformance;

/// <summary>
/// Data Matrix ECC 200 一致性样本：由独立编码器（ZXing.Net 0.16.11 DataMatrixWriter）生成的模块图，覆盖各种尺寸与数据编码方式。
/// 模块按行排列打包成位（高位在前、1 为深色），不含静区，方向为标准方向（寻边 L 在左边和下边）。
/// </summary>
internal static class ConformanceDataMatrix
{
    /// <summary>一个样本：内容与模块图。</summary>
    public sealed class Symbol
    {
        public Symbol(string name, string text, int rows, int columns, string packedModules)
        {
            Name = name; Text = text; Rows = rows; Columns = columns;
            var bytes = Convert.FromBase64String(packedModules);
            Modules = Enumerable.Range(0, rows * columns).Select(i => (bytes[i >> 3] & (0x80 >> (i & 7))) != 0).ToArray();
        }

        public string Name { get; }
        public string Text { get; }
        public int Rows { get; }
        public int Columns { get; }
        /// <summary>行优先，true 为深色。</summary>
        public bool[] Modules { get; }

        public override string ToString() => Name;
    }

    /// <summary>最小正方形 10×10，ASCII（数字对）。</summary>
    public static readonly Symbol Square10 = new("Square10", "A1", 10, 10,
        "qqGeaqu0Kr+rU8E/8A==");

    /// <summary>长方形 8×32（两个数据区）。</summary>
    public static readonly Symbol Rectangle8x32 = new("Rectangle8x32", "RECT-123456", 8, 32,
        "qqqqqrFHjK2C8rGo6yX/T6021t7LNahVsFCQKP////8=");

    /// <summary>C40 编码。</summary>
    public static readonly Symbol C40 = new("C40", "ABCDEFGHIJKLMNOP 0123", 18, 18,
        "qqqpsPsvwmV/qa0h0fwg49Xt8Yq2XdtIOopNkrS9irk/k/INldC///A=");

    /// <summary>Text 编码。</summary>
    public static readonly Symbol Text = new("Text", "lower case text 42", 18, 18,
        "qqq1xhxoyhnv2Ks4wf9Swynhu4Em4HtXYp6juf2y3ZheW2X1wb4///A=");

    /// <summary>X12 编码。</summary>
    public static readonly Symbol X12 = new("X12", "*>\u000dABC123*>XYZ", 16, 16,
        "qqqFh4yw6ofC6KLfg6z6f51U2gPnfOI1jpqtbYJC//8=");

    /// <summary>EDIFACT 编码。</summary>
    public static readonly Symbol Edifact = new("Edifact", "EDIFACT^TEST:=?ABC", 18, 18,
        "qqqiGNow+wZHiOGt8BrQs+3hyZusn9rjKyP7vbSkDRvK06yL4US///A=");

    /// <summary>Base 256 编码（字节按 ISO-8859-1）。</summary>
    public static readonly Symbol Base256 = new("Base256", "bytes \u00e4\u00f6\u00fc\u00df", 16, 16,
        "qqqNTdRSyc+xAOLfvdS6h+WumfnJxPBt60z4/ZTS//8=");

    /// <summary>含控制字符（GS）的 ASCII。</summary>
    public static readonly Symbol ControlCharacters = new("ControlCharacters", "\u001d0109501101020917\u001d10ABC", 18, 18,
        "qqqzzBigysrv6ishIZmSyhHpjI22qjquGtet8sgwVT2kesc9puI///A=");

    /// <summary>36×36（2×2 个数据区）。</summary>
    public static readonly Symbol MultiRegion36 = new("MultiRegion36", "ZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZ", 36, 36,
        "qqqqqq44h44h8Qw8QwoY5oY/scQscUuIZuIfkMckMMmOJmPJnEMnFsiGPiCnjHEjDyjiHjj/xDGxXWhjjhD7xxCwvW4hj+UXwx23g8//////qqqqqq44npRv8QmwxqoYHuYZsdIwJYuJFhzJkNauZomLZvsRnQ6vigi5zv39g5ytM4hJ3uEH76yhH2rl/8Br6zaqzAgjloV9g5w4/y//////");

    /// <summary>最大 144×144（36 个数据区、10 个交织块）。</summary>
    public static readonly Symbol Largest144 = new("Largest144", string.Concat(Enumerable.Range(0, 3000).Select(i => (char)('0' + i % 10))), 144, 144,
        "qqqqqqqqqqqqqqqqqqqqqqqq3FXdmxsXxV3HsbFx1dxtmxcTvtm+omJu7Zvopib62b6I4m+2l3EX1dXF9xF13Vxd8RdX1cXfpuYm2NiI7mJ2jYia5idi2Im+xF7F+3uxxexft7sR3sXt+7ERmIua/v7miLm+7+5ii5v6/uY6+7txxEbfu7cRxG3vu3ERxt7dr+Ii6OiK/iI6joi+4iOi6IuY7Fbt+3W7xW7ft1ux1u3t9bsTjt+47nfi7fua534637m49+J213Gx7FxV9xsbxcVd8bGx3FXd5vomib7Y76Jim+2a+iYmvti8xF1d1xdxxdXV8XcR3V1dl3sRmJ2M4ibmidjYom5inY2Ipv46+xe37sRfsXt77EXtl7e7xEbdrm/u+5iK5v7+uYi47+/umOuc7cRFm3u73ERHt7u3xERt+3sfiI6Ooi/iiOjoov4ijo6IrmJu27e31uxXu3t17sVvt7db7FXt/ubm347e7m52+O365ud+idiIxsbF8Vdx7GxdlXcbxsXF13tR6Jia+2b6iYm+tm+imJvs4v9m////////////////////////qqqqqqqqqqqqqqqqqqqqqqqq9XVx3cRd11cX3EXV9XF37EXd9jYim5ic42ImuYnYtiJu+OuM3t7tkXsX7e7Fl7F73uxFm3G/v7+44i5u+/uYoub+v7mOrmPikRG37u3FkRt77txFkbe37GxVujoiv4iOo6Iu+IjouiLmib7c3t1vsVu37dbtlbt73W7F17d3m534u37mud+Ot+5unfic4ibmmxcV3cbHsXFX3GxtlxV37URF4m+2m+iYpvtmvomI77Yu/ZiY1cXdkXV13F3Fl1dXxd7Fl3t72Im44nY2iJuYp2Niib+Ori4++7EX7F7fuxF7xe3vsRG3xu7B/uYiub++7mIum/v65jrmj4+cxt7vtxER7e7t8REb3t7HsVEb6Iv4ojo6iL+Io6Oii5ia+3va9bsV7t7d27Fb7e3XuxV73dsl9+O2+5uc/jt+ubne4nYim5tC3FXdmxsXxV3HsbFx1d7VkRB5vtm+omJu7Zvopib62L/Y4msil3EX1dXF9xF13Vxd+xF37d3BpuYm2NiI7mJ2jYia/jriuJLY////////////////////////qqqqqqqqqqqqqqqqqqqqqqqqxF7F+3uxxexft7sRxtxvupBpmIua/v7miLm+7+5i65j4v0nE+7txxEbfu7cRxG3t+xsVxLCFr+Ii6OiK/iI6joi44m+26aJQ7Fbt+3W7xW7ft1ux1e3d+ooTjt+47nfi7fua534m2Im45akG13Gx7FxV9xsbxcVd+1ER2OLp5vomib7Y76Jim+2K/2YCyi2MxF1d1xdxxdXV8Xexxd7Tw/2ZmJ2M4ibmidjYom/i64u099QI+xe37sRfsXt77ERt8bu5vSjdrm/u+5iK5v7+uY644+GCi0PM7cRFm3u73ERHt7ex7FQL+JKniI6Ooi/iiOjoouYmvt2Q01D227e31uxXu3t17sVft3fD3Kah/ubm347e7m52+J2IptN6imFoxsbF8Vdx7GxdlXe1xHDFsTfh6Jia+2b6iYm+ti/2mASciN3g9XVx3cRd11cX3sRd+zxjiFrl9jYim5ic42Imv464rhGynyy83t7tkXsX7e7Fkbcb7bUz1dPnv7+44i5u+/uYuuY+g0gg8lZq////////////////////////qqqqqqqqqqqqqqqqqqqqqqqqkRG37u3FkRt73sbF3QRxg2/hujoiv4iOo6IumJvs+yMutYX83t1vsVu37dbtlXt3ygsLkGThm534u37mud+I9iJs3vVAviZQmxcV3cbHsXFX3tRHkwNNgF5l4m+2m+iYpvtiv9mM3g8YiYlw1cXdkXV13F3tkXe/9AeJzcLz2Im44nY2iJv4uuLgxUImqntK+7EX7F7fuxEb3G7R8moXuqzl/uYiub++7mOumPgAnjRelU4Mxt7vtxER7e3tmxWVm6ijhY/h6Iv4ojo6iLmI77but1FUsxgW9bsV7t7d27FX7d/T9D4L1eyF9+O2+5uc/idiibacriX62Im63FXdmxsXxV3t0RVD5TGT6OFBvtm+omJu7Yv85jm2wJ96kn3Cl3EX1dXF97EX3umVqdWblxxdpuYm2NiI7+Oui5forYFUn0rsxF7F+3uxxG3HuwsH/nMZ9cYxmIua/v7mjrmO4EJogQMSz52a+7txxEbft7Gx1Y2/lO4zioxtr+Ii6OiK5ib62NNWu0Zmj3LQ////////////////////////qqqqqqqqqqqqqqqqqqqqqqqq7Fbt+3W7xV7d+/gL5QPfh4wbjt+47nfinYia3va0y6Ro4Jga13Gx7FxV97URwh7zs/9bykkB5vomib7Yr/Zi8R9mm5J2gwAIxF1d1xd7xF3t7ZU7rmHFvqwbmJ2M4ib+jri2llk+rYkUsNMM+xe37sRHtxu9rRZdusgjtndtrm/u+5jq5j4G84HA0DZm8pEs7cRFm3t7xsVJ/ym/sg+d3QtPiI6Ooi5im+2atWeotKyej7eq27e31uxV+3eJ7UT53KnHwRSB/ubm34nYomw+wHtA18UIraDIxsbF8Vd71Eflm3gfp+Zfw7fl6Jia+2L+2YxEk1iy5IYOmQyc9XVx3exF97Kpqw87lqbb7Jul9jYim/jq4txiytMqgP1AwM/c3t7tkRtx7uUBhuX/0PORm3u/v7+4465i+O5K9i0wpwRkqTU+kRG37extleUx89X/yBWLgRK9ujoiuYm+tm1289kG0yQerawQ3t1vsVe33V6vpNN7ob/B4gp/m534p2ImsZxS0RpW4QlmmUFa////////////////////////qqqqqqqqqqqqqqqqqqqqqqqqmxcV3e1Fm4VPid/RgnFD3GbF4m+2i/2YtZ6wo6E+m0FIwPUA1cXfsRd7whTLi6nx/knlrm2z2Im+464sw+3c4Rws+bUC9rMS+7ER7cbt2sH12VFf1faztFFF/uY6uY+O4Jlst/6Q4Mqmqwy0xt7fsbFbjZphwRkz788xnOKF6IuYpvtq1Nwi8SPM2V6khFtU9bsV3t3F045dpDWhpvCP9pG99+J2iJsqpR1Ix/GahSYe8pJ63FXftRF/vLA72zkH6hnx4YjZvti+9mKc/tIe4Et6xv3yhIfel3sR3e87vxqTpiGX+XN17CaJpv46uLVc+0O06f6ihVOI0PNoxEbdm7ODxgjt2rmXpzxBq/LfmOuYvjKGmlt800Hw4rwE2brk+3sbxVhD7gSl9UVV2kALrZZ1rmJu7X8ujpp4psguwoXs9zbo7FXt99MT1S8T+3291z8H5iB7idiI7NK0rYcUqRbyjutI+9tG13vRxPNxlR9x/g5Nw6cl7G3N03423zk616M244uU8DN0uzjc////////////////////////");

    /// <summary>全部样本。</summary>
    public static Symbol[] All => new[] { Square10, Rectangle8x32, C40, Text, X12, Edifact, Base256, ControlCharacters, MultiRegion36, Largest144 };

    /// <summary>
    /// 浅底（255）深码（0）图像，左上角模块位于 (left, top)，每模块 module×module 像素。
    /// quarterTurns 为顺时针旋转 90° 的次数；mirrored 先左右镜像；lightModules 反色（深底浅码）。
    /// </summary>
    public static IImageSource Image(Symbol symbol, int width, int height, int left, int top, int module,
        int quarterTurns = 0, bool mirrored = false, bool lightModules = false)
    {
        var pixels = Enumerable.Repeat(lightModules ? (byte)0 : (byte)255, width * height).ToArray();
        int turns = (quarterTurns % 4 + 4) % 4;
        for (int y = 0; y < symbol.Rows; y++)
            for (int x = 0; x < symbol.Columns; x++)
            {
                if (!symbol.Modules[y * symbol.Columns + (mirrored ? symbol.Columns - 1 - x : x)]) continue;
                // 顺时针旋转一次：(x, y) 在 W×H 中移到 (H-1-y, x)，宽高互换。
                int rx = x, ry = y, w = symbol.Columns, h = symbol.Rows;
                for (int t = 0; t < turns; t++) { (rx, ry) = (h - 1 - ry, rx); (w, h) = (h, w); }
                for (int dy = 0; dy < module; dy++)
                    for (int dx = 0; dx < module; dx++)
                        pixels[(top + ry * module + dy) * width + left + rx * module + dx] = lightModules ? (byte)255 : (byte)0;
            }
        return VisionImage.CopyFrom(new ImageInfo(width, height, EPixelLayout.Gray8), pixels);
    }
}
