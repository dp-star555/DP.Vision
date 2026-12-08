using System;
using System.IO;
using System.Linq;
using System.Threading;
using DP.Vision.Algorithms;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Conformance;

/// <summary>
/// 图像保存一致性：BMP 按托管解析器逐像素回读（无损、与引擎无关）；各格式文件头正确；覆盖规则、扩展名检查、
/// 中文目录、不留临时文件。
/// </summary>
public abstract class ImageFileWriterConformance
{
    /// <summary>创建被测引擎。</summary>
    protected abstract IImageFileWriter Create();

    private string _folder = "";

    /// <summary>每个用例一个独立的中文目录。</summary>
    [TestInitialize]
    public void CreateFolder() => _folder = Path.Combine(Path.GetTempPath(), "dp-vision-写图-" + Guid.NewGuid().ToString("N"));

    /// <summary>清理。</summary>
    [TestCleanup]
    public void DeleteFolder() { if (Directory.Exists(_folder)) Directory.Delete(_folder, true); }

    [TestMethod]
    public void Bmp_RoundTripsGrayAndBgrPixels()
    {
        var engine = Create();
        using var gray = ConformanceImages.Gray(37, 21, (x, y) => (x * 7 + y * 13) % 256);
        string grayPath = Path.Combine(_folder, "灰度.bmp");
        Assert.IsTrue(engine.Write(gray, grayPath, new ImageWriteOptions(EImageFileFormat.Bmp)) > 0);
        var (w, h, pixels) = ReadBmpAsBgr(grayPath);
        Assert.AreEqual(37, w); Assert.AreEqual(21, h);
        var expected = ConformanceImages.Pixels(gray);
        for (int i = 0; i < w * h; i++)
            Assert.IsTrue(pixels[i * 3] == expected[i] && pixels[i * 3 + 1] == expected[i] && pixels[i * 3 + 2] == expected[i], "灰度像素 " + i);

        var info = new ImageInfo(19, 11, EPixelLayout.Bgr24);
        var bgr = new byte[info.ByteLength];
        for (int y = 0; y < 11; y++) for (int x = 0; x < 19; x++) { int o = y * info.Stride + x * 3; bgr[o] = (byte)(x * 11); bgr[o + 1] = (byte)(y * 23); bgr[o + 2] = (byte)(x + y); }
        using var color = VisionImage.CopyFrom(info, bgr);
        string colorPath = Path.Combine(_folder, "彩色.bmp");
        engine.Write(color, colorPath, new ImageWriteOptions(EImageFileFormat.Bmp));
        var (cw, ch, read) = ReadBmpAsBgr(colorPath);
        Assert.AreEqual(19, cw); Assert.AreEqual(11, ch);
        for (int y = 0; y < 11; y++) for (int x = 0; x < 19; x++)
            for (int c = 0; c < 3; c++) Assert.AreEqual(bgr[y * info.Stride + x * 3 + c], read[(y * 19 + x) * 3 + c], $"彩色像素 ({x},{y}) 通道{c}，文件须按 B,G,R 存");
    }

    [TestMethod]
    public void EveryFormat_WritesItsSignature_AndLeavesNoTemporaryFile()
    {
        var engine = Create();
        using var gray = ConformanceImages.Gray(64, 48, (x, y) => (x ^ y) & 255);
        foreach (var (format, magic) in new[]
        {
            (EImageFileFormat.Png, new byte[] { 0x89, 0x50, 0x4E, 0x47 }),
            (EImageFileFormat.Bmp, new byte[] { 0x42, 0x4D }),
            (EImageFileFormat.Jpeg, new byte[] { 0xFF, 0xD8 }),
            (EImageFileFormat.Tiff, Array.Empty<byte>())
        })
        {
            string path = Path.Combine(_folder, "子目录", "图" + ImageFileWriting.Extension(format));
            long length = engine.Write(gray, path, new ImageWriteOptions(format));
            var bytes = File.ReadAllBytes(path);
            Assert.AreEqual(bytes.Length, length, format + " 返回字节数");
            if (format == EImageFileFormat.Tiff) Assert.IsTrue(bytes[0] == 0x49 && bytes[1] == 0x49 || bytes[0] == 0x4D && bytes[1] == 0x4D, "TIFF 字节序标记");
            else CollectionAssert.AreEqual(magic, bytes.Take(magic.Length).ToArray(), format + " 文件头");
        }
        Assert.AreEqual(4, Directory.GetFiles(Path.Combine(_folder, "子目录")).Length, "不应留下临时文件");
    }

    [TestMethod]
    public void ExistingFile_FailsUnlessOverwrite()
    {
        var engine = Create();
        using var a = ConformanceImages.Gray(8, 8, (x, y) => 10);
        using var b = ConformanceImages.Gray(16, 4, (x, y) => 200);
        string path = Path.Combine(_folder, "同名.bmp");
        engine.Write(a, path, new ImageWriteOptions(EImageFileFormat.Bmp));
        Assert.ThrowsExactly<IOException>(() => engine.Write(b, path, new ImageWriteOptions(EImageFileFormat.Bmp)));
        Assert.AreEqual(8, ReadBmpAsBgr(path).Width, "拒绝覆盖时原文件不变");
        engine.Write(b, path, new ImageWriteOptions(EImageFileFormat.Bmp, overwrite: true));
        Assert.AreEqual(16, ReadBmpAsBgr(path).Width);
        Assert.AreEqual(1, Directory.GetFiles(_folder).Length);
    }

    [TestMethod]
    public void InvalidRequests_AreRejectedBeforeWriting()
    {
        var engine = Create();
        using var gray = ConformanceImages.Gray(8, 8, (x, y) => 1);
        Assert.ThrowsExactly<ArgumentException>(() => engine.Write(gray, Path.Combine(_folder, "a.png"), new ImageWriteOptions(EImageFileFormat.Bmp)));
        Assert.ThrowsExactly<ArgumentException>(() => engine.Write(gray, "relative.bmp", new ImageWriteOptions(EImageFileFormat.Bmp)));
        var info16 = new ImageInfo(4, 4, EPixelLayout.Gray16);
        using var deep = VisionImage.CopyFrom(info16, new byte[info16.ByteLength]);
        Assert.ThrowsExactly<NotSupportedException>(() => engine.Write(deep, Path.Combine(_folder, "a.jpg"), new ImageWriteOptions(EImageFileFormat.Jpeg)));
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        Assert.ThrowsExactly<OperationCanceledException>(() => engine.Write(gray, Path.Combine(_folder, "c.bmp"), new ImageWriteOptions(EImageFileFormat.Bmp), cancelled.Token));
        Assert.IsFalse(Directory.Exists(_folder) && Directory.GetFiles(_folder).Length > 0, "失败请求不应写出文件");
    }

    /// <summary>托管 BMP 解析：支持 8 位调色板和 24 位，统一返回 B,G,R 连续像素（自上而下）。</summary>
    internal static (int Width, int Height, byte[] Bgr) ReadBmpAsBgr(string path)
    {
        var b = File.ReadAllBytes(path);
        Assert.AreEqual((byte)'B', b[0]); Assert.AreEqual((byte)'M', b[1]);
        int offset = BitConverter.ToInt32(b, 10), headerSize = BitConverter.ToInt32(b, 14);
        int width = BitConverter.ToInt32(b, 18), rawHeight = BitConverter.ToInt32(b, 22);
        int bits = BitConverter.ToInt16(b, 28), compression = BitConverter.ToInt32(b, 30);
        Assert.AreEqual(0, compression, "BMP 不应压缩");
        int height = Math.Abs(rawHeight); bool bottomUp = rawHeight > 0;
        int stride = ((width * bits + 31) / 32) * 4;
        var result = new byte[width * height * 3];
        for (int y = 0; y < height; y++)
        {
            int row = offset + (bottomUp ? height - 1 - y : y) * stride;
            for (int x = 0; x < width; x++)
            {
                int target = (y * width + x) * 3;
                if (bits == 24) { result[target] = b[row + x * 3]; result[target + 1] = b[row + x * 3 + 1]; result[target + 2] = b[row + x * 3 + 2]; }
                else if (bits == 8)
                {
                    int palette = 14 + headerSize + b[row + x] * 4;
                    result[target] = b[palette]; result[target + 1] = b[palette + 1]; result[target + 2] = b[palette + 2];
                }
                else Assert.Fail("不支持的 BMP 位深 " + bits);
            }
        }
        return (width, height, result);
    }
}
