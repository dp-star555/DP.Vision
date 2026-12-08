# DP.Vision 0.1.0-preview.2

通用视觉底座：用中立契约封装图像、采集和视觉算子，底层可以接入不同的算法引擎（托管、OpenCV、HALCON、ONNX Runtime）和不同厂商的相机，而上层流程不需要知道用的是哪一家。

- **中立契约 + 可替换引擎**：契约用通用含义定义，引擎差异由实现层兼容；带数学定义的参数由一致性测试验收。
- **两条独立的线**：采集（相机驱动）和算子（算法引擎）互不依赖，各自以插件形式部署。
- **两层**：算子层是由引擎实现的原子操作；工具层把算子组合成带 ROI、坐标跟随和结果显示的工具，DP.WorkFlow 的节点对应工具层。
- **零拷贝图像**：唯一图像格式 `IImageSource` 不可变、带租约，像素可直接借给 OpenCV/HALCON，并带内存泄漏诊断。

设计取舍和仍未解决的问题见 [设计决定摘要](docs/DESIGN_DECISIONS.md)。

## 工程

| 工程 | 目标 | 内容 |
|---|---|---|
| `src/DP.Vision` | net48 / net8.0 | 图像布局/只读租约/有界缓冲池、ROI/Region/XLD几何、图层、帧身份、预览邮箱、分块规划、LRU、显示LOD |
| `src/DP.Vision.Algorithms` | net48 / net8.0 | 算子中立契约：Blob/颜色、测量/定位、标定及既有业务算法的接口与数据类型；**不含实现** |
| `src/DP.Vision.Tools` | net48 / net8.0 | 工具层：由算子组合的完整工具（找线、找圆、找矩形、弧形卡尺、边缘对），负责卡尺排布、图外裁剪、边缘选择、忽略点拟合与显示；只依赖算子契约，引擎由调用方注入。DP.WorkFlow 节点对应这一层 |
| `src/DP.Vision.Algorithms.Managed` | net48 / net8.0 | 纯C#算子实现（卡尺、鲁棒直线/圆、几何距离、颜色、Blob筛选、字符比对、文字质检组合），与OpenCV/HALCON引擎同级；命名空间沿用 `DP.Vision.Algorithms` |
| `src/DP.Plugins.Runtime` | net48 / net8.0 | 采集、算法和 Workflow 共用的包加载会话、共享契约、包级依赖解析与诊断 |
| `src/DP.Vision.Algorithms.Runtime` | net48 / net8.0 | 算法目录、类型化工厂准备、资源租约、共享与并发调度 |
| `src/DP.Vision.Acquisition.Abstractions` | net48 / net8.0 | 采集公共契约：DriverModule/设备/逻辑源/请求/结果/错误、可选健康报告；只引用 `DP.Vision` |
| `src/DP.Vision.Acquisition.Drivers` | net48 / net8.0 | 相机驱动公共基础库（设备生命周期、取流通道互斥）；Basler、HALCON 与第三方驱动直接引用 |
| `src/DP.Vision.Acquisition.Runtime` | net48 / net8.0 | 不可变Provider组合、机器级逻辑源绑定、设备生命周期与按ResourceKey互斥、Driver Module 目录扫描与加载 |
| `src/DP.Vision.Acquisition.Management` | net48 / net8.0 | 采集配置/发现/监控快照与呈现模型（`AcquisitionManagementPresenter`）；**不引用任何 UI 套件** |
| `src/DP.Vision.Acquisition.WinForms` | net48 / net8.0-windows | 采集会话视图 `AcquisitionManagementControl`；**只依赖 Management** |
| `src/DP.Vision.OpenCv` | net48 / net8.0，x64 | 文件、Blob、测量、定位及既有业务算法的真实OpenCV实现 |
| `src/DP.Vision.Halcon` | net48 / net8.0-windows，x64 | HALCON 相机采集（面阵/线扫）和中立像素复制；可选SDK构建；**只引用采集契约** |
| `src/DP.Vision.Halcon.Algorithms` | net48 / net8.0-windows，x64 | HALCON 算子引擎：NCC/尺度形状模板匹配、深度异常检测与变差模型；可选SDK构建；**只引用算法契约**，与相机驱动分开部署 |
| `src/DP.Vision.Basler` | net48 / net8.0-windows，x64 | Basler pylon 相机采集（官方 NuGet 包 `Basler.Pylon.NET.x64`，免费）；显式像素格式映射；作为采集 Driver Module 被目录扫描发现 |
| `src/DP.Vision.UI` | net48 / net8.0 | ROI编辑、画布接口、共享结果浏览会话与呈现器 |
| `src/DP.Vision.Winform` | net48 / net8.0-windows，x64 | `VisionCanvasControl`及`ResultBrowserControl`，GDI+ |
| `src/DP.Vision.WPF` | net48 / net8.0-windows，x64 | `VisionCanvasControl`及`ResultBrowserControl`，WriteableBitmap/原生DrawingContext |
| `samples/DP.Vision.Demo` | 两框架 | 可运行的WinForms/WPF示例，分层、拾取、LOD开关、4MP/8K/16K演示 |

不依赖 Windows 的工程统一为 `net48;net8.0`；只有相机驱动、HALCON 算子、WinForms/WPF 依赖 Windows，用 `net48;net8.0-windows`。

## 依赖方向

```text
DP.Vision（图像、几何；不依赖任何上层和SDK）
 ├─ DP.Vision.Acquisition.Abstractions（采集契约）
 │    ├─ Acquisition.Drivers（驱动公共基础库）
 │    ├─ Acquisition.Runtime → Management → Acquisition.WinForms
 │    └─ 相机驱动：Basler（pylon）、Halcon（HALCON采集），均引用 Acquisition.Drivers
 ├─ DP.Vision.Algorithms（算子契约，不含实现）
 │    ├─ Algorithms.Runtime（目录、准备、租约）
 │    ├─ 算子引擎：Algorithms.Managed、OpenCv、Halcon.Algorithms、PPOcr.Onnx
 │    └─ Tools（工具层：组合算子，只引用契约）
 └─ DP.Vision.UI → Winform / WPF
```

- 采集和算子是两条互不依赖的线：相机驱动不引用算子契约，算子引擎不引用采集契约。
- 契约层不引用任何厂商SDK；各引擎之间互不引用，换掉或不部署某个引擎不影响其他引擎。
- 算子层与工具层分开：算子是引擎实现的原子能力；工具由算子组合，负责排布、筛选、拟合和显示，只引用契约，不引用任何引擎。
- 这些规则由 `SolutionDependencyBoundaryTests`（工程声明）和 `ContractAssemblyTests`（契约程序集不含实现）守住。

## 坐标约定

统一采用**原图像素边界坐标**：像素 (column,row) 占据 `[column,column+1) × [row,row+1)`，中心是 `(column+.5,row+.5)`；角度在图像坐标中顺时针为正。HALCON 的整数坐标表示像素中心，适配时加 0.5，反向减 0.5。

## 读码

ZXing 引擎已删除，条码契约 `IBarcodeReader` / `IMaskedBarcodeReader` 保留，由两个引擎实现（多码制混读用 `DP.Vision.Tools` 的 `BarcodeReaderSet` 组合）：

| 实现 | 码制 | 说明 |
|---|---|---|
| `opencv.qr-code` | QR Code | 无需额外授权；附带实测模块网格，可直接交给 QR 印刷质量检查 |
| `opencv.barcode` | Code 128、Code 39、Code 93、EAN-13/UPC-A、EAN-8、ITF | 无需额外授权；任意角度 |
| `opencv.data-matrix` | Data Matrix ECC 200（正方形、长方形） | 无需额外授权；解码规则在中立层 `DataMatrixDecoder`；附带实测模块网格 |
| `halcon.code` | 一维码（自动识别码制）、QR Code、Data Matrix ECC 200、PDF417 | 需要 HALCON 运行环境和许可；不提供 QR 模块网格 |

两者的码制名称统一（`CODE_128`、`EAN_13`、`QR_CODE`、`DATA_MATRIX` 等），和印刷质量检查使用的名称一致。

## 构建与验证

```powershell
dotnet build DP.Vision.sln -c Release
.\verify.ps1              # 构建、全部测试工程（两个框架）、原生探针与 WinForms/WPF 演示冒烟
.\verify.ps1 -SkipSmoke   # 只跑构建和测试，CI 用这个
```

每个 PR 由 GitHub Actions（Windows）构建并运行全部测试工程。HALCON、Basler SDK 不在 CI 上，相关路径由测试替身覆盖；真实设备需在装有 SDK 的工作站上验证。

运行示例：

```powershell
dotnet build DP.Vision.sln -c Release
.\start-winforms.cmd
.\start-wpf.cmd
# 或运行net8版本：
dotnet samples/DP.Vision.Demo/bin/Release/net8.0-windows/DP.Vision.Demo.dll --wpf
```

## 与标签检测的关系

标签业务（`../DP.LabelInspection`）单向引用 DP.Vision；兼容适配器在 `DP.LabelInspection.Adapter.Vision`。读码、OCR 等标准功能由 Vision 提供完整能力，标签检测作为复合节点在业务侧组合它们。

## 文档

| 文档 | 内容 |
|---|---|
| [设计决定摘要](docs/DESIGN_DECISIONS.md) | 仍然有效的设计决定、未解决问题、尚未验证的范围 |
| [中立约定](docs/CONVENTIONS.md) | 坐标、像素、结构元素、区域与边缘语义、失败语义、一致性测试 |
| [算子与坐标系](docs/OPERATORS.md) | 当前算子契约与实现清单、坐标系构建 |
| [算法插件](docs/ALGORITHM_PLUGINS.md) | 插件部署、装配、实现选择、新节点接入 |
| [模板匹配](docs/TEMPLATE_MATCHING.md) | OpenCV 形状/NCC 金字塔匹配引擎 |
| [采集](docs/ACQUISITION.md) | 采集现状、不变式、验收状态与待办 |
| [图像模型](docs/IMAGE.md) | 图像源所有权、零拷贝借用、缓冲池、泄漏诊断 |
| [显示](docs/DISPLAY.md) | 几何模型、画布缓存、LOD、8K/16K 大图、视图浏览器 |
| [ROI 编辑](docs/ROI_EDITOR.md) | ROI 编辑与配置持久化 |
| [结果浏览器](docs/RESULT_BROWSER.md) | 视图集合与图层浏览 |
| [术语表](docs/GLOSSARY.md) | 统一用语 |
| [目录与命名规范](docs/STRUCTURE.md) | 文件、类型与功能目录规范 |
| [代码排版](docs/READABILITY.md) | 中文注释与格式规则 |
