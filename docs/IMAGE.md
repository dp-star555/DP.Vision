# 图像模型：所有权、零拷贝内存与泄漏诊断

## 客户只管理自己取得的源

`VisionImage.CopyFrom(info, pixels)`、`IImageFileReader.ReadAsync`及`FrameWriter.Publish()`统一返回`IImageSource`。相机像素不从这里进入：真实采集统一走`DP.Vision.Acquisition`的中立契约与Provider插件体系，旧`ICameraCapture`已删除。内部`ImageBuffer`、`MemoryImageSource`不再导出，没有旧公开类型的兼容别名；宿主及自定义算法需要重新编译。

通用OCR、条码、分割、字形及表面质量接口现在接受`IImageSource`。带原图身份的`ImageFrame`和带叠加证据的`CanvasFrame`仍是元数据/证据包，内部持有源，不是另一套像素存储入口。Blob、测量等已有带身份契约保持其证据语义，不删除帧身份。

## 最小用法

```csharp
using DP.Vision;
using DP.Vision.UI;

using var source = VisionImage.CopyFrom(info, pixels);
canvas.SetImage(source, "capture-001", 1); // UI线程调用，画布内部保留。
var bytes = new byte[source.Info.ByteLength];
source.CopyTo(0, bytes, 0, bytes.Length);
```

创建、`Retain`、`ReadTile`返回的每个源由取得者独立释放。变量赋值不是保留。像素不可修改；`CopyTo`只写客户拥有的目标数组。

- `Retain`共享存储，新增独立租约。
- `ReadTile`按采样级别和固定网格生成独立源，仅边缘可能小于常规正方形；低分辨率按间隔取样，不能代替原图缺陷复核。
- `CopyTo`的偏移和数量单位为字节，不是像素。

图像源不提供通用裁剪入口。算法内部自行处理ROI及所需像素；窗口显示局部范围由视口和图块规划负责，不要求客户先裁图。

像素借用（`AcquirePixels`）、写入方（`VisionImage.CreateWriter`）、外部内存接管（`VisionImage.Adopt`）和泄漏诊断见下文[像素内存](#像素内存零拷贝借用缓冲池与泄漏诊断)。

## 显示分支

`SetImage(source, frameId, sequence, overlay)`和`PostImage(...)`是`DP.Vision.UI`中的扩展方法：内部创建临时预览包、调用原生画布并释放临时租约。客户不必同时管理源和预览包。

- `SetImage`在UI线程使用。
- `PostImage`允许生产者线程提交；返回前已经保留，拒绝旧序号时不遗留租约。
- 帧身份随原图内容改变，序号在画布会话内递增；同帧证据必须匹配身份，不以自动生成的新身份掩盖证据错配。
- 画布换图、`ClearImage()`或释放时交还自己的源。清空也释放调用时已排队的预览和显示缓存，不重置预览序号水位。并发生产者随后提交的新帧仍可进入；停止预览应先停止生产者。
- 最后显示的一帧会继续占用池化槽位，这是有意的所有权保证。缓存限制不是整个进程的内存限制。

## 后台处理分支

```csharp
Task<byte> task;
using (var source = VisionImage.CopyFrom(info, pixels))
{
    canvas.PostImage(source, "capture-002", 2);
    task = ImageProcessing.RunAsync(source, (input, token) =>
    {
        // 仅演示像素读取；真实算法同样借用input，不得释放传入句柄。
        var data = new byte[1];
        input.CopyTo(0, data, 0, 1);
        return Task.FromResult(data[0]);
    }, cancellationToken);
}
byte firstPixel = await task; // 原始客户源已释放，任务自己的租约仍安全。
```

`RunAsync`同步保留输入，再排队；不能在后台启动后才Retain。处理返回的任务必须覆盖全部图像访问，不得脱离任务启动后台读取。结果若仍持有原图，结果本身须另行保留，调用方再按结果契约释放。

不将取消标记传给`Task.Run`：排队期间取消也必须进入清理路径，不能跳过委托而泄漏已保留租约。入口在开始处理前检查取消，处理中由算法协作响应；不强行提前释放仍在读取的源。同步算法直接调用时只借用输入，客户维持有效期到调用结束；需要独立后台生命周期时使用此入口。

## 缓冲池

`FrameWriter.Publish()`不复制像素，返回源后写句柄永久失去写权限。发布后的writer.Dispose不会归还源；最后一个源租约结束才回池。未发布时writer.Dispose直接归还槽位。

池仍懒分配、保留清零及容量上限：局部Write后也能Publish，因此不能仅因同尺寸而删除清零。Write仍复制外部数组，发布及Retain不复制；没有零分配、全链零复制或吞吐保证。

## 标签检测与工作台

引用`DP.LabelInspection.Adapter.Vision`并导入同名命名空间后，`IInspectionEngine`及具体引擎可直接使用源扩展入口：

```csharp
using DP.LabelInspection.Adapter.Vision;

Task<InspectionReport> task;
using (var source = VisionImage.CopyFrom(info, pixels))
{
    canvas.PostImage(source, "capture-003", 3);
    task = engine.InspectAsync(source, recipe,
        reference: referenceSource,
        cycleId: "cycle-003",
        cancellationToken: cancellationToken);
}
var report = await task;
```

实际图和可选参考图在返回任务前都已保留，成功、失败、取消后释放内部租约。引擎仍必须存活到任务结束。正式ROI分阶段执行、原始读取、质量判定和阻断语义未改变。

两个标签工作台的`SetActualImage`及`SetReferenceImage`也改为接收源；返回后客户可释放输入。**工作台及检测适配内部仍复制为标签不可变业务快照**，支持Gray8/Bgr24、单边最大12000、总像素不超过1600万。Gray16等布局显式拒绝，不静默降位深。

`DP.LabelInspection.Contracts.ImageFrame`仍用于配方资源、字库和报告持久化，以及低层业务快照请求；不是需要客户再管理的租约。未重写存储格式，也未宣称标签链路全程共享原始数组。业务快照到通用算法的转换仍有复制，后续性能优化需要单独验证，不以修改证据所有权换取速度。

## 扩展实现迁移

自定义`IImageSource`除了Info、Retain、Dispose，现在还需提供CopyTo；ReadTile返回类型改为IImageSource。各读取方式必须表示同一份不可变原始内容，支持并发读取和安全保留。自定义图像源若需要慢I/O，不得在画布同步渲染期间执行阻塞网络访问。

旧`ImageBuffer.CopyFrom`调用改为`VisionImage.CopyFrom`；旧`new MemoryImageSource(buffer)`不再需要。通用算法声明中的ImageBuffer改为IImageSource。返回图像的结果仍保留原有独立租约规则。

## 验证与边界

- 边缘采样图块像素正确，原图释放后图块仍独立有效。
- 同一池化源的预览与后台独立存活；后台异常、运行中取消及排队后立即取消不泄漏槽位。
- 双输入标签源保留、实际图保留失败的参考图清理、不支持位深的释放和真实引擎接入。
- 真实WinForms/WPF探针覆盖客户释放后绘制、换图归还、旧序号拒绝及清空待显示帧，两个框架均运行。
- 仍有ImageInfo/int数组容量限制；不因统一源接口就获得超过2GiB逻辑图像、文件按需解码或相机吞吐保证。
- WPF物理输入路由仍未验证；此次不发布新安装包，旧artifacts/dist中的包不是新接口版本。

## 像素内存：零拷贝借用、缓冲池与泄漏诊断

中立图像（`IImageSource`）仍然是唯一的图像格式，不可变、有租约。变化在底层：像素不再固定放在托管 `byte[]` 里，而是放在一块"内存 + 释放方法"里，并能直接借给 OpenCV / HALCON / unsafe 托管代码，不必每个节点复制整图。

### 三种存储

| `EPixelStorageKind` | 来源 | 释放（最后一个租约结束时） |
|---|---|---|
| `Pooled` | `VisionImage.CopyFrom` / `CreateWriter`，进程共享的非托管缓冲池 | 归还缓冲池 |
| `Foreign` | `VisionImage.Adopt`，接管 HALCON / OpenCV 的原生内存 | 调用原主人的释放方法（如 `himage.Dispose`） |
| `Managed` | `FrameBufferPool`、图块等内部托管数组 | 归还对应的池或交给 GC |

### 四个方向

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

库内部：`CvPixels.Gray/Mat/Borrow` 返回借用的只读 `LeasedMat`；预处理、仿射等输出直接写进 `CreateWriter`；卡尺、读码直接读借用的内存；HALCON 单通道、Basler 采集帧一次写进缓冲池。HALCON 彩色是平面存储，仍需一次交错。

### 规则

1. **谁 `Retain` 谁 `Dispose`**。流程、显示、算法各自持有自己的租约，互不需要知道对方。最后一个释放时内存立即回收。
2. **借来的像素只读**。`AcquirePixels` 和 `CvPixels` 返回的 Mat 指向共享图像，原地改写会污染其它节点和显示。Debug 构建下 `LeasedMat` 在 Dispose 时校验内容，改写会直接抛异常。
3. **`CreateWriter(clear: false)` 的内容未定义**，调用方必须写满全部像素；不确定时用 `clear: true`。
4. **`Adopt` 之后不得再使用或修改原对象**，它的生命周期归中立图像管理。

### 判断内存泄漏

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

### 实测（全图，不用 ROI）

真实库代码的流程：相机进图 →（彩色转灰度）→ 高斯预处理 → 3 次 Blob → 4 把卡尺，全部作用于整张图。云端 4 核 Xeon，.NET 8，OpenCvSharp；每种尺寸 15 帧取中位数。

| 图像 | 改造前 | 改造后 | 每帧托管分配 | 15 帧内完整 GC |
|---|---|---|---|---|
| 5MP Gray8 | 199 ms | 185 ms | 57 → 1.8 MB | 27 → 0 |
| 12MP Gray8 | 537 ms | 400 ms | 137 → 2.0 MB | 30 → 0 |
| 16MP Gray8 | 769 ms | 583 ms | 187 → 2.0 MB | 38 → 0 |
| 5MP BGR24 | 217 ms | 171 ms | 92 → 1.8 MB | 17 → 0 |
| 16MP BGR24 | 721 ms | 581 ms | 304 → 2.0 MB | 19 → 0 |

每轮结束后 `VisionMemory` 显示在用 0、泄漏 0。剩余耗时主要是算子本身（Blob 分析）。工控机上的绝对值会不同，请以现场复测为准。

## 图像缓冲的实际用法


客户统一使用`IImageSource`：通过`VisionImage.CopyFrom`、文件读取器或`FrameWriter.Publish`取得源。`Retain()`保留独立生命周期，不复制原图；`Dispose()`只释放自己的使用权。`ImageBuffer`和`MemoryImageSource`已转为内部实现，不再由客户创建。完整规则及迁移说明见[统一图像源](#客户只管理自己取得的源)。

`FrameBufferPool`按固定分辨率/布局限定槽位数和字节预算，懒分配、复用。`FrameWriter.Publish()`把写权限永久移交给只读图像，发布后再写会抛异常。算法/画布任何一方仍持有租约，槽位都不会被重用。

```csharp
var info = new ImageInfo(2544, 1608, EPixelLayout.Gray8);
using var pool = new FrameBufferPool(info, capacity: 3,
    byteBudget: 3L * info.ByteLength);

if (!pool.TryRent(out var writer))
    throw new InvalidOperationException("处理背压：不能默默丢弃检测任务");

using (writer)
{
    writer!.Write(0, cameraPixels, 0, cameraPixels.Length);
    using var source = writer.Publish();
    canvas.PostImage(source, "capture-001", 1); // 需要using DP.Vision.UI，内部保留显示租约。

    // 仅演示后台读取，不代表执行完整检测；RunAsync在排队前保留独立源。
    byte firstPixel = await ImageProcessing.RunAsync(source, (input, token) =>
    {
        var bytes = new byte[1];
        input.CopyTo(0, bytes, 0, 1);
        return Task.FromResult(bytes[0]);
    });
    // 算法要改图时，另用自己的工作缓冲，不能修改共享原图。
}
```

厂商适配不强求零拷贝：算法不能借用该布局/生命周期时，适配器仍然复制。Pool释放后，已经发布的读者仍有效；最后一个读者释放后不再保留该槽位。

**预览与算法队列分离**：`LatestFrameMailbox`容量1，只保留最新预览；被替换的预览立即释放自己的租约，不影响算法持有的租约。`PostFrame`线程安全，其余控件方法在UI线程调用。序号在一个控件会话内严格递增。
