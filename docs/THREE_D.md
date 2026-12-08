# 三维（点云与高度图）

第一阶段覆盖 2.5D：线激光、结构光、ToF 输出的高度图（深度图）和点云。目标是工业现场最常见的高度、段差、平面度、体积检测。3D 模板匹配、3D 相机采集接口、手眼标定不在本阶段。

## 数据模型（`DP.Vision`，与引擎无关）

| 类型 | 说明 |
|---|---|
| `VisionPointCloud` | 不可变点云，float 交错 xyz，可选强度、法向、RGB。有序点云（`Width`×`Height`，空洞为 NaN）与无序点云同一类型。不暴露内部数组，读取用索引、`CopyPositions` 或零拷贝租约 `AcquireData()`；`Adopt` 接管新建数组避免大点云复制。 |
| `VisionHeightMap` | 行优先 float 高度，NaN 为无效。第 c 列第 r 行的世界坐标是 `(OffsetX + c×ScaleX, OffsetY + r×ScaleY, z)`。与二维图像共用行列，二维 ROI（`RegionGeometry`）直接可用。 |
| `VisionPlane` | `n·p = d`，单位法向，约定 `NormalZ ≥ 0`，所以有向距离为正表示高于平面。所有引擎的平面结果都按此规范化。 |
| `Point3D`、`Box3D` | 三维点、轴对齐包围盒。 |

互转：`VisionHeightMap.ToPointCloud()`（有序，保留空洞）、`VisionHeightMap.FromPointCloud(cloud, scale)`（重采样，同格取最高点）、`VisionHeightMap.FromImage(gray16, zScale, zOffset, invalid)`（相机 16 位深度图换算）、`RelativeTo(plane)`（去倾斜）。

## 文件

| 格式 | 读 | 写 |
|---|---|---|
| PLY | ascii、binary 小端/大端；任意标量类型；跳过面等其他元素 | 二进制小端（默认）或 ascii |
| PCD | ascii、binary、binary_compressed（LZF）；保留 WIDTH/HEIGHT 有序结构；rgb 按 PCL 打包位 | binary（默认）或 ascii |
| XYZ/TXT/CSV/ASC/PTS | 空格/制表符/逗号/分号；跳过表头与注释；附加列按列数解释（见 `PointCloudFile`） | x y z [强度] |
| TIFF 深度图 | 单通道 8/16/32 位整型或 32/64 位浮点；未压缩、LZW、Deflate、PackBits；预测器 1/2/3；条带或分块 | 32 位浮点，横向分辨率/偏移/单位写入 ImageDescription，本库读回自动恢复 |

文件本身不记录单位，读取时由调用方给出（默认 mm）。全部是托管代码，中文路径可用。

## 算子（`三维` 域）

| 能力 | 托管 | HALCON | 契约要点 |
|---|---|---|---|
| `3d.plane-fit` 基准平面拟合 | `managed.3d-plane-fit`：固定种子三点 RANSAC + 内点正交最小二乘迭代 | `halcon.3d-plane-fit`：`fit_primitives_object_model_3d`（Tukey）作初值，再按契约选内点、中立最小二乘精修 | 内点 = 垂直距离 ≤ 阈值；无效点忽略；证据不足抛 `InsufficientEvidence` |
| `3d.cloud-filter` 点云滤波 | `managed.3d-cloud-filter` | `halcon.3d-cloud-filter`：裁剪 `select_points_object_model_3d`，体素 `sample_object_model_3d`(fast) | 顺序：去无效 → 裁剪盒 → 体素质心 → 统计离群点（k 近邻平均距离 > μ + 倍数×σ 剔除）。HALCON 无统计离群点算子，用中立 `PointCloudFiltering`；带强度/法向/颜色的点云整体走中立实现以免丢属性 |
| `3d.height-measure` 高度测量 | `managed.3d-height-measure` | 无（纯统计，HALCON 没有优势） | 区域为二维 `RegionGeometry`；有基准面时高度 = 到基准面的有向垂直距离；输出极值/均值/中位数/标准差/平面度（区域自身最小二乘面峰谷）/体积，最高最低点可叠加显示 |
| `3d.height-threshold` 高度阈值分割 | `managed.3d-height-threshold` | 无 | 选出高度在 [下限, 上限]（含边界，单侧可空）内的有效点，输出与高度图同行同列的 `RegionGeometry`，可直接接连通域、区域运算；可相对基准面（垂直距离）；可改为选无效点 |
| `3d.profile` 截面轮廓 | `managed.3d-profile` | 无 | 沿线段等距采样（图像坐标，像素中心 = 列/行 + 0.5）；双线性插值只用有效邻点；带宽内平行线取有效值平均；距离按列/行间距换算成世界单位；可相对基准面 |

段差 = 两个区域的中位数（或均值）之差；用高度图的局部区域拟合基准面时，先 `HeightMapRegion.Extract(map, region)` 取点。

## 显示

- 高度图：`HeightMapRendering.ToColorImage` 生成 Bgr24 伪彩图（默认 0.5%/99.5% 分位定色阶），放进现有 `VisionCanvasControl`，ROI、缩放、测量叠加全部复用。
- 点云：`PointCloudRenderer`（`DP.Vision`，与 UI 无关的 Z 缓冲软件渲染）+ WPF `PointCloudViewControl`（左键旋转、右键/中键平移、滚轮缩放、双击复位、悬停显示坐标）。俯视时屏幕右 = +X、屏幕下 = +Y，与高度图一致。没有用 Viewport3D 或第三方 3D 库：百万级点云不会生成海量 WPF 对象，渲染核心也能在 Linux 上测试。WinForms 控件尚未提供。
- 演示：`start-3d.cmd`（`DP.Vision.Demo.exe --3d`）。

## 整图性能（5.2M 点 = 2560×2048 高度图，云端 Linux，net8 Release，噪声约 ±30%）

| 操作 | 耗时 |
|---|---|
| 高度图 → 点云 | ~40 ms |
| 整图高度测量（含中位数、平面度） | ~30–50 ms |
| 整图基准面拟合（200 次采样） | ~70–90 ms |
| 体素下采样 0.1 | ~120–145 ms |
| 统计离群点 k=10（67 万点） | ~120–140 ms |
| 点云渲染 1600×1000（全部点 / 拖动时 30 万点） | ~90 ms / ~15 ms |
| 伪彩图 | ~40–60 ms |
| 高度阈值分割（整图，含/不含基准面） | ~5 ms |
| 截面轮廓（对角线 3277 点 × 带宽 15） | ~1 ms |
| PLY/PCD 二进制写 / 读 | ~100 ms / ~75–150 ms |
| TIFF 深度图写 / 读 | ~20 ms / ~55–65 ms |

内存：算子通过 `AcquireData()` / `AcquireHeights()`（固定内存租约，用完 `Dispose`）直接读点云和高度图，平面拟合、高度测量、渲染、裁剪、体素、离群点都不再整份复制点云；文件写出也直接读内部数组。并行部分固定分块、按序合并，结果与线程数无关。
