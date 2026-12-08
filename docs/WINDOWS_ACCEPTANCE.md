# Windows 验收清单

云端（Linux）和 CI（Windows，无 HALCON/Basler SDK）覆盖不到的项目，留到最后在装有 SDK 的工作站上一次验完。每项都写了怎么跑、看什么；失败时把测试名和输出贴回来即可。

## 1. 全量脚本

```powershell
./verify.ps1            # 不加 -SkipSmoke：两框架、两套 UI 的演示冒烟和原生探针
```

通过标准：最后一行是 `PASS: ...`。

## 2. HALCON 算子（需 HALCON SDK 与许可）

设好 `HALCONROOT` 后运行：

```powershell
dotnet test tests/DP.Vision.Halcon.Algorithms.Tests -c Release
```

没有 SDK 时这些测试显示"跳过"，装上后必须全部"通过"。重点关注：

| 测试类 | 要确认的假设 |
|---|---|
| `HalconColor*ConformanceTests` | HALCON byte 色相按每圈 255 级换算（中立契约是 256 级） |
| `HalconDeepNetworkConformanceTests` | 需要 HALCON 深度学习许可；没有许可应明确报错而不是崩溃 |
| `HalconLinearBarcodeGraderConformanceTests` | `quality_isoiec15416` 各项标签与中立分级的对应 |
| `HalconMatrixCodeGraderConformanceTests` | `quality_isoiec15415_labels` 的标签名与映射一致（`Contrast`、`Fixed Pattern Damage` 等），清晰码为 A |
| `HalconDataMatrixReaderConformanceTests` | Data Matrix 设了 `symbol_shape`/`polarity`/`mirrored` = `any` 后，长方形与多数据区码都能读出 |
| `HalconShapeTemplateConformanceTests`、`HalconNccTemplateConformanceTests` | 参考点与角度（HALCON 逆时针为正，契约顺时针为正） |
| `HalconPlaneFitterConformanceTests` | `fit_primitives_object_model_3d` 的 `primitive_parameter` 为 [nx,ny,nz,d]（d 的符号已自动判别）；20% 外点下 Tukey 初值仍落在真平面附近 |
| `HalconPointCloudFilterConformanceTests` | `select_points_object_model_3d` 三属性同时限定；`sample_object_model_3d`（fast）的体素网格原点与托管实现不同，点数应在测试容差内 |
| 其余 `Halcon*ConformanceTests` | 与 OpenCV 共用同一套一致性测试，应无引擎特例 |

另外在 `DP.Vision.Halcon.Algorithms.Tests` 里确认 `image.write`（HALCON 存图）能写中文路径。

## 3. 相机（需真实设备）

- **Basler**：连续取流 10 分钟，帧率稳定、无丢帧告警；断线重连后能恢复。
- **HALCON 采集**：彩色相机出图颜色正确（R/B 未互换）。这一路已改为从三个原生平面直接交错写入，只验证颜色和速度。
- **耐久与泄漏**：持续运行 1 小时，`VisionMemory` 诊断里租约数不增长，进程内存平稳。

## 4. 界面（需人工点击）

- WinForms、WPF 各打开演示程序：ROI 绘制/拖动/旋转、结果浏览器图层切换、直方图拖选。
- WPF 物理鼠标与键盘路由（自动化测试覆盖不到）。
- WPF 3D 演示（`start-3d.cmd` 或 `DP.Vision.Demo.exe --3d`）：示例台阶面在点云页可旋转/平移/缩放、悬停显示坐标；打开实际相机导出的 PLY/PCD/TIFF 深度图，方向与高度图页一致（俯视时屏幕右 = +X、下 = +Y）。
- DP.WorkFlow 中 Vision 节点窗口：参数页、结果表格、直方图、显示开关；`UI.Windows` 测试在 Windows 上全部通过。
