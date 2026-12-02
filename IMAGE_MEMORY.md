# 图像内存：零拷贝借用、缓冲池与泄漏诊断

中立图像（`IImageSource`）仍然是唯一的图像格式，不可变、有租约。变化在底层：像素不再固定放在托管 `byte[]` 里，而是放在一块"内存 + 释放方法"里，并能直接借给 OpenCV / HALCON / unsafe 托管代码，不必每个节点复制整图。

## 三种存储

| `EPixelStorageKind` | 来源 | 释放（最后一个租约结束时） |
|---|---|---|
| `Pooled` | `VisionImage.CopyFrom` / `CreateWriter`，进程共享的非托管缓冲池 | 归还缓冲池 |
| `Foreign` | `VisionImage.Adopt`，接管 HALCON / OpenCV 的原生内存 | 调用原主人的释放方法（如 `himage.Dispose`） |
| `Managed` | `FrameBufferPool`、图块等内部托管数组 | 归还对应的池或交给 GC |

## 四个方向

```csharp
// 中立 → OpenCV（零拷贝，只读）
using var lease = image.AcquirePixels();             // 借用期间图像不会被回收
using var src = Mat.FromPixelData(h, w, MatType.CV_8UC1, lease.Pointer, lease.Stride);

// OpenCV → 中立（零拷贝）：OpenCV 直接写进缓冲池里的新图
using var writer = VisionImage.CreateWriter(info, clear: false);
using var dst = Mat.FromPixelData(h, w, MatType.CV_8UC1, writer.Pointer, writer.Stride);
Cv2.GaussianBlur(src, dst, new Size(5, 5), 0);
using var result = writer.Publish();                 // 只读中立图像

// 中立 → HALCON：GenImage1(type, w, h, lease.Pointer)（HALCON 内部复制一次）

// HALCON → 中立（单通道，零拷贝）：交出 HImage 的所有权
var p = himage.GetImagePointer1(out var type, out var w, out var h);
using var image = VisionImage.Adopt(info, p, himage.Dispose);
```

库内部：`CvPixels.Gray/Mat/Borrow` 返回借用的只读 `LeasedMat`；预处理、仿射等输出直接写进 `CreateWriter`；卡尺、ZXing 直接读借用的内存；HALCON 单通道、Basler 采集帧一次写进缓冲池。HALCON 彩色是平面存储，仍需一次交错。

## 规则

1. **谁 `Retain` 谁 `Dispose`**。流程、显示、算法各自持有自己的租约，互不需要知道对方。最后一个释放时内存立即回收。
2. **借来的像素只读**。`AcquirePixels` 和 `CvPixels` 返回的 Mat 指向共享图像，原地改写会污染其它节点和显示。Debug 构建下 `LeasedMat` 在 Dispose 时校验内容，改写会直接抛异常。
3. **`CreateWriter(clear: false)` 的内容未定义**，调用方必须写满全部像素；不确定时用 `clear: true`。
4. **`Adopt` 之后不得再使用或修改原对象**，它的生命周期归中立图像管理。

## 判断内存泄漏

```csharp
var s = VisionMemory.GetSnapshot();
// s.LiveCount / s.LiveBytes：在用的图像存储；流程稳定运行时应在固定范围内波动，只涨不跌就是漏了
// s.LeakCount：句柄未 Dispose 就被 GC 回收的次数，正常应始终为 0
// s.PoolIdleBytes / s.PoolAllocatedBytes：缓冲池空闲与总量

VisionMemory.LeakDetected += (_, e) => log.Warn($"图像泄漏 {e.Allocation}\n{e.Allocation.AllocationStack}");

// 排查时打开调用栈跟踪，列出存活过久的图像及其创建位置
VisionMemory.TrackAllocations = true;
foreach (var a in VisionMemory.GetLiveAllocations(TimeSpan.FromSeconds(10)))
    log.Info($"{a}\n{a.AllocationStack}");
```

- 泄漏兜底：存储对象被 GC 回收时若计数仍大于 0，终结器会报告泄漏并释放自有内存（缓冲池块直接释放，外部对象交给它自己的终结器）。兜底时间不确定，不能代替 Dispose。
- `TrackAllocations` 每张图多几微秒开销，建议只在排查时打开。
- `VisionMemory.PoolIdleLimitBytes`（默认 512 MB）限制缓冲池保留的空闲内存；`VisionMemory.TrimPool()` 立即释放全部空闲块。

## 实测（全图，不用 ROI）

真实库代码的流程：相机进图 →（彩色转灰度）→ 高斯预处理 → 3 次 Blob → 4 把卡尺，全部作用于整张图。云端 4 核 Xeon，.NET 8，OpenCvSharp；每种尺寸 15 帧取中位数。

| 图像 | 改造前 | 改造后 | 每帧托管分配 | 15 帧内完整 GC |
|---|---|---|---|---|
| 5MP Gray8 | 199 ms | 185 ms | 57 → 1.8 MB | 27 → 0 |
| 12MP Gray8 | 537 ms | 400 ms | 137 → 2.0 MB | 30 → 0 |
| 16MP Gray8 | 769 ms | 583 ms | 187 → 2.0 MB | 38 → 0 |
| 5MP BGR24 | 217 ms | 171 ms | 92 → 1.8 MB | 17 → 0 |
| 16MP BGR24 | 721 ms | 581 ms | 304 → 2.0 MB | 19 → 0 |

每轮结束后 `VisionMemory` 显示在用 0、泄漏 0。剩余耗时主要是算子本身（Blob 分析）。工控机上的绝对值会不同，请以现场复测为准。
