# 三维（点云与高度图）

第一阶段覆盖 2.5D：线激光、结构光、ToF 输出的高度图（深度图）和点云。目标是工业现场最常见的高度、段差、平面度、体积检测。3D 模板匹配、3D 相机采集接口、手眼标定不在本阶段。

## 数据模型（`DP.Vision`，与引擎无关）

| 类型 | 说明 |
|---|---|
| `VisionPointCloud` | 不可变点云，float 交错 xyz，可选强度、法向、RGB。有序点云（`Width`×`Height`，空洞为 NaN）与无序点云同一类型。不暴露内部数组，读取用索引、`CopyPositions` 或零拷贝租约 `AcquireData()`；`Adopt` 接管新建数组避免大点云复制。 |
| `VisionHeightMap` | 行优先 float 高度，NaN 为无效。第 c 列第 r 行的世界坐标是 `(OffsetX + c×ScaleX, OffsetY + r×ScaleY, z)`。与二维图像共用行列，二维 ROI（`RegionGeometry`）直接可用。 |
| `VisionPlane` | `n·p = d`，单位法向，约定 `NormalZ ≥ 0`，所以有向距离为正表示高于平面。所有引擎的平面结果都按此规范化。 |
| `Point3D`、`Box3D` | 三维点、轴对齐包围盒。 |
| `Pose3D` | 刚体位姿 p' = R·p + t，`a * b` = 先 b 后 a。欧拉角（度）三种顺序：`FixedXYZ`（R = Rz·Ry·Rx，Fanuc W/P/R；KUKA A/B/C 对应 c/b/a）、`MovingXYZ`（R = Rx·Ry·Rz）、`MovingZYZ`；四元数 (w, x, y, z)、旋转向量、轴角互转；`ToMatrix()` 直接给 `VisionPointCloud.Transform`。 |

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
| `3d.plane-fit` 基准平面拟合 | `managed.3d-plane-fit`：固定种子三点 RANSAC（自适应次数：按最好候选的内点比例补采样到 99% 置信度，上限 1 万次，追加批次先在 1/10 点上预筛）+ 内点正交最小二乘迭代 | `halcon.3d-plane-fit`：`fit_primitives_object_model_3d`（Tukey）作初值，再按契约选内点、中立最小二乘精修 | 内点 = 垂直距离 ≤ 阈值；无效点忽略；证据不足抛 `InsufficientEvidence` |
| `3d.cloud-filter` 点云滤波 | `managed.3d-cloud-filter` | `halcon.3d-cloud-filter`：裁剪 `select_points_object_model_3d`，体素 `sample_object_model_3d`(fast) | 顺序：去无效 → 裁剪盒 → 体素质心 → 统计离群点（k 近邻平均距离 > μ + 倍数×σ 剔除）。HALCON 无统计离群点算子，用中立 `PointCloudFiltering`；带强度/法向/颜色的点云整体走中立实现以免丢属性 |
| `3d.height-measure` 高度测量 | `managed.3d-height-measure` | 无（纯统计，HALCON 没有优势） | 区域为二维 `RegionGeometry`；有基准面时高度 = 到基准面的有向垂直距离；输出极值/均值/中位数/标准差/平面度（区域自身最小二乘面峰谷）/体积，最高最低点可叠加显示 |
| `3d.height-threshold` 高度阈值分割 | `managed.3d-height-threshold` | 无 | 选出高度在 [下限, 上限]（含边界，单侧可空）内的有效点，输出与高度图同行同列的 `RegionGeometry`，可直接接连通域、区域运算；可相对基准面（垂直距离）；可改为选无效点 |
| `3d.profile` 截面轮廓 | `managed.3d-profile` | 无 | 沿线段等距采样（图像坐标，像素中心 = 列/行 + 0.5）；双线性插值只用有效邻点；带宽内平行线取有效值平均；距离按列/行间距换算成世界单位；可相对基准面 |
| `3d.heightmap-filter` 高度图滤波 | `managed.3d-heightmap-filter` | 无 | 先补洞（行、列方向在两侧有效点间线性插值，孔长 ≤ 上限才补，两方向都能补时按孔长倒数加权；贴边缺口不补），再平滑（均值/高斯/中值，只用有效点，原本无效的点保持无效）。中值用向量化比较网络，无效点按奇偶替换为 ±∞，结果与逐点算法相同 |
| `3d.coplanarity` 共面度 | `managed.3d-coplanarity` | 无 | 多个特征区域各取代表高度（最高/最低/均值/中值/百分位），与最小二乘面、贴合面或给定平面比较；偏差 = 有向垂直距离，共面度 = 最大 − 最小。贴合面 = 特征中心重心正上方的上凸包面（JEDEC seating plane），用 3 行单纯形精确求解，退化（重心在边上、全部共面）也给出合法支撑面 |
| `3d.gap-flush` 间隙面差 | `managed.3d-gap-flush` | 无 | 输入截面轮廓。两端表面段拟合直线（2.5 倍均方根外的点剔除后重拟合），向中间找第一个缺数据或低于“直线 − 深度阈值”的采样，边缘在阈值线交点插值；间隙 = 两边缘沿截面距离，面差 = 间隙中点处右表面 − 左表面 |
| `3d.normals` 法向估计 | `managed.3d-normals` | 无 | 有序点云默认用图像窗口邻域（k=12 为 5×5，自动排除深度跳变），否则 k-d 树 k 近邻；协方差解析特征分解；法向朝视点（默认 +Z）；共线/孤立点为 NaN |
| `3d.cluster` 聚类分割 | `managed.3d-cluster` | 无 | 欧氏连通（距离 ≤ 容差的传递闭包），与暴力结果一致。格边长 = 容差/√3（同格必连通），只在格间做无锁并查集；输出按点数降序，带质心、包围盒、主成分有向包围盒 |
| `3d.primitive-fit` 形状拟合 | `managed.3d-primitive-fit` | 无 | 球（4 点）、圆柱（2 点 + 法向，没有法向时自行估计）、直线（2 点）RANSAC，2 万点抽样计分 + 99% 置信度提前结束，几何距离 LM 精修；结果含 `Pose`（Z 沿轴） |

近邻索引 `PointCloudIndex`（k-d 树，精确 k 近邻/半径查询，建好后可多线程查询）是公共工具，法向、配准、匹配共用。

段差 = 两个区域的中位数（或均值）之差；用高度图的局部区域拟合基准面时用 `HeightMapRegion.FitPlane(fitter, map, region, options)`：按高度图原点取局部坐标拟合再平移回世界坐标（点云是单精度，偏移上千毫米、间距微米级时世界坐标会丢位）。

### 异常与极限输入（托管实现的约定）

- 空输入、全无效：测量给 NaN 统计和 0 体积；阈值分割给空区域；截面全 NaN；滤波给空点云；平面拟合抛 `InsufficientEvidence`。
- 平面度在少于 3 点或区域在 XY 上共线（单行/单列）时为 NaN。WorkFlow 基准面拟合拒绝接近竖直的结果（ROI 近似一条线）。
- 统计离群点：点分布均匀时用二维均匀网格；网格工作量超过 64·n·k（远处飞点把格子撑大、点聚团）时改用 k-d 树，两者都是精确 k 近邻，结果相同。以前一个公里外的飞点能让 10 万点从 0.2 s 变成 13 s。
- 体素边长相对坐标过小（体素编号超出 long）、点云转高度图尺寸超限：抛参数异常，不再溢出成错误结果。
- 文件：预分配按文件剩余字节估计，不按头部声明的点数（损坏的头部曾让几百字节的文件申请 5 GB）；PCD 压缩比超过 LZF 上限判为损坏；文本有内容却没有一行能解析时报错。
- 色阶：伪彩图拒绝非有限的上下限；点云渲染把非有限的手动色阶当自动；量化对 NaN 安全。渲染深度按相机距离归一，坐标到 1e38 量级也能正确遮挡。

## 显示

- 高度图：`HeightMapRendering.ToColorImage` 生成 Bgr24 伪彩图（默认 0.5%/99.5% 分位定色阶），放进现有 `VisionCanvasControl`，ROI、缩放、测量叠加全部复用。
- 点云：`PointCloudRenderer`（`DP.Vision`，与 UI 无关的 Z 缓冲软件渲染）+ WPF `PointCloudViewControl`（左键旋转、右键/中键平移、滚轮缩放、双击复位、悬停显示坐标）。俯视时屏幕右 = +X、屏幕下 = +Y，与高度图一致。没有用 Viewport3D 或第三方 3D 库：百万级点云不会生成海量 WPF 对象，渲染核心也能在 Linux 上测试。WinForms 控件尚未提供。
- 演示：`start-3d.cmd`（`DP.Vision.Demo.exe --3d`）。

## 整图性能（5.2M 点 = 2560×2048 高度图，云端 Linux 4 核，net8 Release，噪声约 ±30%）

| 操作 | 耗时 |
|---|---|
| 高度图 → 点云 | ~15–20 ms |
| 高度范围 / 有效点数 | ~4 ms |
| 去倾斜（减基准面） | ~12–15 ms |
| 点云 → 高度图 | ~50–65 ms |
| 包围盒 / 点云有效点数 | ~12 ms / ~9 ms |
| 取 ROI 点（130 万点区域） | ~9 ms |
| 整图高度测量（含中位数、平面度） | ~30–45 ms |
| 整图基准面拟合（200 次采样） | ~80–100 ms |
| 裁剪 | ~55–60 ms |
| 体素下采样 0.1 | ~120–140 ms |
| 统计离群点 k=10（67 万点） | ~150 ms |
| 点云渲染：建渲染器 / 1600×1000 全部点 / 拖动时 30 万点 | ~40 ms / ~110 ms / ~15 ms |
| 伪彩图 | ~18–20 ms |
| 高度阈值分割（整图，含/不含基准面） | ~6–8 ms |
| 截面轮廓（对角线 3277 点 × 带宽 15） | ~1.5 ms |
| 补洞（5% 随机无效点，孔长 ≤ 8） | ~65 ms |
| 均值 5×5 / 15×15，高斯 7×7 / 31×31 | ~55 / ~100 / ~50 / ~230 ms |
| 中值 3×3 / 5×5 / 11×11（含 5% 无效点） | ~45 / ~100 / ~440 ms |
| 共面度 2000 个特征（贴合面 / 最小二乘） | ~22 / ~8 ms |
| 近邻索引建立（520 万 / 150 万点） | ~620 / ~130 ms |
| 法向 k=12：有序 520 万点 / k-d 树 520 万点 / 无序 150 万点 | ~380 ms / ~3 s / ~0.8 s |
| 聚类 520 万点（容差 0.05 / 0.5） | ~0.7 / ~1.1 s |
| 球 150 万点（三分之一离群）/ 圆柱 100 万点（有法向 / 需估计法向） | ~0.1 s / ~0.2 / ~0.7 s |
| PLY/PCD 二进制写 / 读 | ~100 ms / ~95 ms |
| TIFF 深度图写 / 读 | ~20 ms / ~50–80 ms |
| XYZ / PLY 文本（67 万点）写 / 读 | ~300–400 ms（文本格式本身慢约 10 倍，大点云请用二进制） |

内存：算子通过 `AcquireData()` / `AcquireHeights()`（固定内存租约，用完 `Dispose`）直接读点云和高度图，平面拟合、高度测量、渲染、裁剪、体素、离群点都不再整份复制点云；文件写出也直接读内部数组。并行部分固定分块、按序合并，结果与线程数无关。
