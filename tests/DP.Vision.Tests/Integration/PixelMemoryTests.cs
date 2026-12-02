using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DP.Vision.Tests;

/// <summary>像素借用、缓冲池、外部内存接管与泄漏诊断。</summary>
[TestClass]
public sealed class PixelMemoryTests
{
    private static byte[] Ramp(int length) => Enumerable.Range(0, length).Select(i => (byte)(i * 7 % 251)).ToArray();

    private static byte[] Read(PixelLease lease)
    {
        var bytes = new byte[lease.Length];
        Marshal.Copy(lease.Pointer, bytes, 0, bytes.Length);
        return bytes;
    }

    /// <summary>VisionImage创建的图像直接借出自身内存：同一图像两次借用得到同一地址，内容正确。</summary>
    [TestMethod]
    public void BorrowIsZeroCopy()
    {
        var info = new ImageInfo(64, 48, EPixelLayout.Gray8);
        var pixels = Ramp(info.ByteLength);
        using var image = VisionImage.CopyFrom(info, pixels);
        using var first = image.AcquirePixels();
        using var second = image.AcquirePixels();
        Assert.IsTrue(first.IsBorrowed);
        Assert.AreEqual(first.Pointer, second.Pointer);
        Assert.AreEqual(info.Stride, first.Stride);
        CollectionAssert.AreEqual(pixels, Read(first));
    }

    /// <summary>借用独立于句柄：句柄释放后借用仍有效，借用结束才回收。</summary>
    [TestMethod]
    public void LeaseOutlivesHandle()
    {
        var info = new ImageInfo(16, 16, EPixelLayout.Gray8);
        var pixels = Ramp(info.ByteLength);
        var image = VisionImage.CopyFrom(info, pixels);
        var before = VisionMemory.GetSnapshot().LiveCount;
        var lease = image.AcquirePixels();
        image.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => image.AcquirePixels());
        CollectionAssert.AreEqual(pixels, Read(lease));
        lease.Dispose();
        lease.Dispose();
        Assert.AreEqual(before - 1, VisionMemory.GetSnapshot().LiveCount);
    }

    /// <summary>缓冲池复用同尺寸块：释放后再申请拿到同一块内存；clear为true时内容清零。</summary>
    [TestMethod]
    public void PooledBlocksAreReused()
    {
        var info = new ImageInfo(97, 13, EPixelLayout.Bgr24);
        IntPtr first;
        using (var image = VisionImage.CopyFrom(info, Ramp(info.ByteLength)))
        using (var lease = image.AcquirePixels())
        {
            first = lease.Pointer;
        }

        using var writer = VisionImage.CreateWriter(info, clear: true);
        Assert.AreEqual(first, writer.Pointer);
        using var cleared = writer.Publish();
        using var check = cleared.AcquirePixels();
        Assert.IsTrue(Read(check).All(b => b == 0));
    }

    /// <summary>未发布的写入方Dispose后内存回池；下一次同尺寸申请复用它。</summary>
    [TestMethod]
    public void UnpublishedWriterReturnsBlock()
    {
        var info = new ImageInfo(211, 7, EPixelLayout.Gray8);
        IntPtr first;
        var live = VisionMemory.GetSnapshot().LiveCount;
        using (var writer = VisionImage.CreateWriter(info, clear: false))
        {
            first = writer.Pointer;
            Assert.AreEqual(live + 1, VisionMemory.GetSnapshot().LiveCount);
        }

        Assert.AreEqual(live, VisionMemory.GetSnapshot().LiveCount);
        using var again = VisionImage.CreateWriter(info, clear: false);
        Assert.AreEqual(first, again.Pointer);
    }

    /// <summary>原生代码经Pointer写入，Publish后为只读图像，写入方失去写权限。</summary>
    [TestMethod]
    public void WriterPointerPublishesWithoutCopy()
    {
        var info = new ImageInfo(8, 4, EPixelLayout.Gray8);
        var pixels = Ramp(info.ByteLength);
        using var writer = VisionImage.CreateWriter(info, clear: false);
        var pointer = writer.Pointer;
        Marshal.Copy(pixels, 0, pointer, pixels.Length);
        using var image = writer.Publish();
        using var lease = image.AcquirePixels();
        Assert.AreEqual(pointer, lease.Pointer);
        CollectionAssert.AreEqual(pixels, Read(lease));
        Assert.ThrowsExactly<InvalidOperationException>(() => _ = writer.Pointer);
        Assert.ThrowsExactly<InvalidOperationException>(() => writer.Write(0, pixels, 0, 1));
    }

    /// <summary>接管外部内存：所有租约（包括借用）结束后才调用一次释放方法。</summary>
    [TestMethod]
    public void AdoptReleasesOnceAfterLastLease()
    {
        var info = new ImageInfo(10, 10, EPixelLayout.Gray8);
        var native = Marshal.AllocHGlobal(info.ByteLength);
        int released = 0;
        var image = VisionImage.Adopt(info, native, () =>
        {
            released++;
            Marshal.FreeHGlobal(native);
        });
        var retained = image.Retain();
        var lease = image.AcquirePixels();
        Assert.AreEqual(native, lease.Pointer);
        Assert.IsTrue(VisionMemory.GetSnapshot().ForeignBytes >= info.ByteLength);
        image.Dispose();
        retained.Dispose();
        Assert.AreEqual(0, released);
        lease.Dispose();
        Assert.AreEqual(1, released);
    }

    /// <summary>Gray8转灰度共享像素；彩色转换结果与亮度公式一致。</summary>
    [TestMethod]
    public void ToGray8SharesGrayAndConvertsColor()
    {
        var grayInfo = new ImageInfo(5, 3, EPixelLayout.Gray8);
        using var gray = VisionImage.CopyFrom(grayInfo, Ramp(grayInfo.ByteLength));
        using var same = VisionImage.ToGray8(gray);
        using (var a = gray.AcquirePixels())
        using (var b = same.AcquirePixels())
        {
            Assert.AreEqual(a.Pointer, b.Pointer);
        }

        var colorInfo = new ImageInfo(2, 1, EPixelLayout.Bgr24);
        using var color = VisionImage.CopyFrom(colorInfo, new byte[] { 255, 0, 0, 10, 200, 30 });
        using var converted = VisionImage.ToGray8(color);
        var result = new byte[2];
        converted.CopyTo(0, result, 0, 2);
        CollectionAssert.AreEqual(new byte[] { (byte)((255 * 1868 + 8192) >> 14), (byte)((30 * 4899 + 200 * 9617 + 10 * 1868 + 8192) >> 14) }, result);
    }

    /// <summary>裁剪逐行复制正确区域。</summary>
    [TestMethod]
    public void CropCopiesRegion()
    {
        var info = new ImageInfo(6, 5, EPixelLayout.Bgr24);
        var pixels = Ramp(info.ByteLength);
        using var image = VisionImage.CopyFrom(info, pixels);
        using var crop = image.Crop(1, 2, 3, 2);
        var bytes = new byte[crop.Info.ByteLength];
        crop.CopyTo(0, bytes, 0, bytes.Length);
        var expected = Enumerable.Range(0, 2).SelectMany(r => pixels.Skip((2 + r) * info.Stride + 3).Take(9)).ToArray();
        CollectionAssert.AreEqual(expected, bytes);
    }

    /// <summary>不支持借用的图像源退回复制，借用仍然可用。</summary>
    [TestMethod]
    public void ForeignSourceFallsBackToCopy()
    {
        var info = new ImageInfo(4, 4, EPixelLayout.Gray8);
        var pixels = Ramp(info.ByteLength);
        using var inner = VisionImage.CopyFrom(info, pixels);
        using var wrapped = new WrappedSource(inner);
        using var lease = wrapped.AcquirePixels();
        Assert.IsFalse(lease.IsBorrowed);
        CollectionAssert.AreEqual(pixels, Read(lease));
    }

    /// <summary>句柄未释放就被GC回收：报告泄漏、带创建调用栈，并回收内存。</summary>
    [TestMethod]
    public void LeakIsDetectedWithAllocationStack()
    {
        // 独特尺寸，便于在可能存在的其它泄漏中认出本测试的那一块。
        var info = new ImageInfo(173, 3, EPixelLayout.Gray16);
        var leaks = new ConcurrentQueue<VisionMemoryAllocation>();
        EventHandler<VisionMemoryLeakEventArgs> handler = (_, e) =>
        {
            if (e.Allocation.Bytes == info.ByteLength) leaks.Enqueue(e.Allocation);
        };
        var track = VisionMemory.TrackAllocations;
        VisionMemory.LeakDetected += handler;
        try
        {
            VisionMemory.TrackAllocations = true;
            var before = VisionMemory.GetSnapshot().LeakCount;
            LeakOne(info);
            Assert.IsTrue(VisionMemory.GetLiveAllocations(TimeSpan.Zero).Any(a => a.Bytes == info.ByteLength));
            for (int i = 0; i < 5 && leaks.IsEmpty; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            Assert.AreEqual(1, leaks.Count);
            Assert.IsTrue(leaks.Single().AllocationStack!.Contains(nameof(LeakOne)));
            Assert.IsTrue(VisionMemory.GetSnapshot().LeakCount > before);
            Assert.IsFalse(VisionMemory.GetLiveAllocations(TimeSpan.Zero).Any(a => a.Bytes == info.ByteLength));
        }
        finally
        {
            VisionMemory.LeakDetected -= handler;
            VisionMemory.TrackAllocations = track;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void LeakOne(ImageInfo info)
    {
        // 故意不Dispose。
        VisionImage.CopyFrom(info, new byte[info.ByteLength]);
    }

    /// <summary>空闲上限为0时归还的块立即释放，池内不保留空闲字节。</summary>
    [TestMethod]
    public void IdleLimitBoundsPool()
    {
        var limit = VisionMemory.PoolIdleLimitBytes;
        try
        {
            VisionMemory.PoolIdleLimitBytes = 0;
            using (VisionImage.CopyFrom(new ImageInfo(32, 32, EPixelLayout.Gray8), new byte[1024])) { }
            Assert.AreEqual(0, VisionMemory.GetSnapshot().PoolIdleBytes);
        }
        finally
        {
            VisionMemory.PoolIdleLimitBytes = limit;
        }
    }

    private sealed class WrappedSource : IImageSource
    {
        private readonly IImageSource _inner;

        public WrappedSource(IImageSource inner) => _inner = inner.Retain();

        public ImageInfo Info => _inner.Info;

        public IImageSource Retain() => new WrappedSource(_inner);

        public IImageSource ReadTile(int level, int tileX, int tileY, int tileSize) => _inner.ReadTile(level, tileX, tileY, tileSize);

        public void CopyTo(int sourceOffset, byte[] destination, int destinationOffset, int count) =>
            _inner.CopyTo(sourceOffset, destination, destinationOffset, count);

        public void Dispose() => _inner.Dispose();
    }
}
