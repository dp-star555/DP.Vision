# 显示：画布、几何模型、缓存与大图

两种原生控件（WinForms/GDI+、WPF）共享 `DP.Vision.UI.IVisionCanvas`，图像和几何不包含 GDI/WPF/厂商类型。

ROI定义、编辑器、编辑文档和`IVisionCanvas`已移至共享UI层 **DP.Vision.UI**，WinForms/WPF共同引用。底座保留Region、轮廓、图像与纯几何栅格化，不再依赖编辑对象；确认的ROI可通过`ToRegion`生成独立后台快照。详见 [ROI_EDITOR.md](ROI_EDITOR.md)。
控件共享`DP.Vision.UI.IVisionCanvas`，图像和几何不包含GDI/WPF/厂商类型。未来Direct2D可在同一Seam实现，当前尚未实现。

## 已实现的标准模型

- `ImageInfo` / `EPixelLayout`：Gray8、**无符号小端Gray16**、Bgr24、Rgb24、Bgra32、Rgba32；四通道采用直通Alpha，不是预乘。
- `PointD` / `RectD`：有限double原图坐标、半开矩形。
- `RectangleGeometry`：轴对齐/旋转矩形；角度为图像坐标中的顺时针弧度。
- `EllipseGeometry`：圆/旋转椭圆。
- `ContourGeometry`：点、线、开放/闭合亚像素轮廓、偶奇填充多边形；允许保留空XLD对象。`Closed`不自动意味着`Filled`。
- `RegionGeometry` / `RegionRun`：精确游程，保留孔洞、分离部分、单像素与空对象；面积、原始像素成员查询。
- `RoiDefinition`：独立的配置身份、Include/Exclude用途、Enabled及Circle/AxisAligned约束。
- `RoiDocument` / `RoiEditor` / `RoiDocumentXml`：共享的ROI创建/控制点编辑、事务、撤销重做及版本化XML持久化；不改检测证据。
- `Visual` / `CanvasLayer` / `GeometryOverlay`：Region、XLD、ROI、提示、交互层，独立顺序/可见性/颜色；覆盖层必须绑定图像身份。

### 坐标约定必须明确

DP.Vision统一采用**原图像素边界坐标**：像素(column,row)占据`[column,column+1) × [row,row+1)`，中心是`(column+.5,row+.5)`。RegionRun结束列不包含在内。

HALCON/旧CanvasGeometry的XLD整数坐标表示像素中心；适配时Column/Row→X/Y，并加`.5`，反向减`.5`。这是坐标原点转换，不是取整或丢失亚像素。HALCON包含式游程结束列需加1。

相机标定、毫米坐标、图像裁剪原点、旋转/配准变换需要适配器显式处理。没有宣称完整HALCON对象语义、全部XLD子类型或所有ROI布尔算子已经实现。

## 图像/几何更新与缓存

- `CanvasFrame.FrameId`是**不可变图像内容身份**。改变像素必须换FrameId；同一图像只更新叠加层时，可保持FrameId但提高Sequence，从而复用图块。
- `GeometryOverlay.FrameId`必须与图像一致；不匹配直接拒绝。
- 更换图像不再无条件重建几何；复用相同不可变Geometry引用即可复用路径/掩码。新几何对象会重建相应显示缓存。
- Gray8在GDI+中用灰度索引位图，在WPF中用Gray8 WriteableBitmap，不转整幅BGR24。
- Gray16通过`CanvasOptions(gray16Low:..., gray16High:...)`映射显示；原始16位值与格式不变。
- 图块与Region掩码LRU共用指定的总预算，分别使用一半；按满块32位载荷保守记账。这个预算**不是整个进程内存上限**，不含源图像、原始几何、路径对象、WPF合成器或驱动副本。
- 同尺寸/同格式图块可直接覆盖已经存在的Bitmap/WriteableBitmap。新帧依据修订号刷新像素，不能读旧缓存。
- Region采用分块0/255成员掩码叠加原始ARGB颜色；不把区域替换成外接矩形。level 0精确保留原始像素；粗层按最近邻采样，微小缺陷可能在缩略视图中不可见，复核必须放大。

## XLD显示LOD

默认关闭。开启：

```csharp
canvas.Options = new CanvasOptions(contourLod: true,
    maximumScreenError: 0.5, tileCacheBytes: 64L * 1024 * 1024);
```

- 只简化**开放轮廓**；闭合/填充轮廓保留全部点，避免改变拓扑。
- 使用有工作量上限的迭代RDP，保留首尾点；超预算回退原始点。
- 容差根据缩放保守量化，几何偏差不超过指定屏幕误差；WPF计算时纳入设备DPI。
- 到达1:1及以上自动使用原始点；这个误差不是抗锯齿颜色误差，也不是尺寸检测公差。
- 原始`ContourGeometry.Points`不改变；面积、拾取、持久化应始终使用原始几何。
- 每条轮廓只保留当前显示级别路径，避免无限累积LOD版本。

**适用场景是静态/少变化轮廓的浏览。** 实测10万点缓存重绘从约30.14ms降到8.86ms，但每次更换10万点并重新简化的场景，LOD重建＋绘制约68.60ms，反而比关闭LOD的45.81ms慢。不能把LOD当成所有场景默认加速；后台预计算尚未实现。

## 8K/16K大图

`IImageSource.ReadTile(level,x,y,size)`提供独立拥有的图块。全图浏览请求粗层，放大读取局部level 0。原图不需要先变成巨大BGR Bitmap或完整金字塔。

- 内部`MemoryImageSource`持有原图只读租约，按需采样图块；客户通过统一工厂取得源，**原始图像本身仍占内存**。源不提供通用裁剪入口；算法自行处理ROI，局部显示由视口和图块规划负责。
- 示例的8K/16K图像源是按需生成的棋盘图，不分配整图，用于证明请求/显示缓存边界，不是相机或JPEG/TIFF解码性能。
- TIFF/大文件分块解码、磁盘/网络异步预取适配器尚未实现。当前ReadTile在渲染线程同步调用，provider应返回已在内存或预取好的块，不能把慢I/O直接放进OnPaint/OnRender。
- 检测算法需要整图还是分块，与画布显示策略分开决定。

## 视图浏览器

两种原生 `ResultBrowserControl` 只管理 **视图集合 → 图像与图层**。通过 `VisionView` 和 `SetViews` 提交完整集合，提供视图下拉、图层多选/全选/全不选/默认、有限预览保留及源租约回收；图层切换不重跑算法、不使底图缓存失效。节点、运行批次、执行状态和异步结果是否过期都由外层管理，Vision不承载这些流程概念。接入与演示见 [RESULT_BROWSER.md](RESULT_BROWSER.md)。

示例追加 `--results`，WPF再追加 `--wpf`；不改变原ROI演示。控件可独立接入宿主，没有自动改写现有Workflow节点编辑页面或标签工作台布局。
