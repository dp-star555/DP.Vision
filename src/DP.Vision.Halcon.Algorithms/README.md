# DP.Vision.Halcon.Algorithms

HALCON 算子引擎：模板匹配（NCC、尺度形状）、异常检测（深度异常检测 `halcon.anomaly-detection`、变差模型 `halcon.variation`）、读码，以及像素与测量基础算子的第二实现。只引用算法契约，不引用采集；HALCON 相机驱动在独立的 [`DP.Vision.Halcon`](../DP.Vision.Halcon/README.md)，两者可以分别部署。

## 构建

目标 `net48;net8.0-windows`，x64。与相机驱动相同，通过 `HALCONROOT/bin/dotnet35/halcondotnet.dll` 或显式 MSBuild `HalconDotNetPath` 引用本机合法安装的 SDK。没有 SDK 也可构建，发现阶段只登记描述；显式制作或准备时报不可用。

## 像素与测量基础算子

与 OpenCV/托管实现同一套中立契约（[CONVENTIONS.md](../../docs/CONVENTIONS.md)），通过同一套一致性测试（`tests/DP.Vision.Halcon.Algorithms.Tests/HalconConformanceTests.cs`，无 SDK 时显示为跳过）。

| 实现 | 能力 | 与 HALCON 原生行为的差异如何兼容 |
|---|---|---|
| `halcon.preprocess` | 灰度、反相、Gaussian、中值、增益偏置、Gray16→Gray8 | 边界先按契约补边再调用原生滤波；灰度转换直接用契约公式；Gaussian 用契约核做整数卷积掩码 |
| `halcon.region` | 阈值、膨胀/腐蚀/开/闭、填孔 | 结构元素按契约逐行构造；结果显式裁回画布；填孔按 4 连通定义在游程上完成 |
| `halcon.blob` | 阈值、掩码、4/8 连通、面积筛选 | 连通性临时设置 `neighborhood` 系统参数（加锁并恢复）；特征由中立 `BlobObservation` 计算 |
| `halcon.edges` | 边缘线圆测量 | Sobel 幅值系数首次使用时用已知阶跃标定，换算契约 L1 阈值；拟合统一走 `EdgeMeasurementResult.FromPoints` |
| `halcon.caliper` | 亚像素卡尺 | 角度取反换成 HALCON 逆时针；坐标 +0.5；距离、间距抑制与排序按契约重算 |
| `halcon.calibration-points` | N 点标定 | 相似不含镜像，源 Y 取反再求一次取较优；透视用 gold_standard |

这些实现目前只在云端做过编译检查，需要在装有 HALCON 的 Windows 上运行一致性测试验收。

## 模板匹配

`DP.Vision.Halcon.Algorithms.dll`提供`HalconVisionAlgorithmModule`算法入口（HALCON相机驱动在独立的`DP.Vision.Halcon.dll`）。发现阶段只登记描述，不检查许可或加载模型；未装配SDK时仍可查看算法元数据，显式制作/准备会报不可用。

| 匹配实现 | 制作实现 | 能力 |
|---|---|---|
| `halcon.template-ncc-model` | `halcon.template-ncc-model.build` | 灰度NCC，平移/旋转、精确制作掩码，尺度固定1 |
| `halcon.template-shape-model` | `halcon.template-shape-model.build` | 原生尺度形状匹配，平移/旋转/尺度、精确制作掩码 |

工厂提供金字塔、角度/尺度范围和步长、极性、对比度等制作参数；样图支持8位灰度/RGB/BGR，16位需先显式转换。模板只使用裁剪范围与有效掩码交集。资源通过共同`VisionTemplateStore`管理不可变版本、内容校验、样图和参考几何；原生序列化模型存放`variants/halcon/model.bin`，不能直接读取OpenCV模型或旧工程的shm/ncm。准备时解码并验证原生环境，同内容资源共享串行实例，最后租约退出后清理SDK模型句柄。

部署包包含`DP.Vision.Halcon.Algorithms.dll`、`halcondotnet.dll`、私有托管依赖，以及net8构建的`DP.Vision.Halcon.Algorithms.deps.json`；运行环境和许可由HALCON安装提供。宿主共享`DP.Vision.dll`、`DP.Vision.Algorithms.dll`，不重复投放。net48同进程依赖版本一致，框架已经提供的`System.ValueTuple.dll`不放入引擎包。共用加载器跳过仅依赖框架的SDK模块候选，避免为纯算法扫描HALCON的WPF/WinForms控件。

运行直接按节点角度/尺度上下限调用原生范围搜索。共同顺时针角度[a,b]转换为HALCON起始角度−b、跨度b−a；跨越±180°时拆成两段，整周范围保持360°。制作范围必须覆盖运行区间；NCC尺度须固定为1。模型制作采样及原生插值影响实际返回角度/尺度，运行不使用OpenCV采样步长。NCC和形状分数各有含义，阈值需分别确认。完整有效模板必须在搜索ROI中，保留排除孔洞；原生位置转换为共同像素边界坐标后构建业务坐标系。每段最多1024个检出，共同工作预算约束ROI验证，不估算HALCON内部计算量；取消不能中断单次原生调用。旧候选列表接口已删除，配置不迁移，宿主与引擎需同步重建。

