# 算子与坐标系

按能力列出当前的中立契约和实现。契约用通用含义定义，引擎差异由实现层兼容，约定见 [CONVENTIONS.md](CONVENTIONS.md)，由 `tests/Conformance` 的一致性测试验收。

## 能力与域

每个能力归入八个域之一（`VisionDomains`，即 `VisionCapability` 的分类）。域只用于分类和显示，持久化身份是能力 Id，调整域不影响已保存的配置。`VisionDomainTests` 保证每个能力都有域、每个域都有能力。

| 域 | 能力（持久化 Id 与名称） |
|---|---|
| 图像 | `image.arithmetic` 图像运算；`image.average` 多帧平均；`image.band-pass` 频带滤波；`image.color-channel` 颜色通道；`image.flat-field` 平场校正；`image.histogram` 灰度直方图；`image.preprocess` 图像预处理；`image.read` 图像文件读取；`image.sharpness` 清晰度；`image.transform` 图像几何变换；`image.write` 图像文件保存 |
| 区域 | `color.extract` 颜色提取；`pixel.blob-select` 连通域筛选；`pixel.blob` 连通域分析；`region.dynamic-threshold` 动态阈值；`region.process` 区域处理 |
| 定位 | `location.template-build` 模板制作；`location.template-model` 模板模型匹配；`location.template-pose` 旋转尺度模板定位；`location.template` 平移模板定位；`location.translation` 平移配准 |
| 测量 | `measurement.caliper` 亚像素卡尺；`measurement.contours` 亚像素轮廓；`measurement.edges` 边缘线圆测量；`measurement.geometry` 几何直线与距离；`measurement.robust-circle` 鲁棒圆拟合；`measurement.robust-line` 鲁棒直线拟合 |
| 标定 | `calibration.camera` 相机标定；`calibration.points` N点标定；`calibration.target-detect` 标定板检测；`image.undistort` 图像去畸变 |
| 识别 | `code.read.masked` 掩码读码特征；`dl.network` 深度学习推理；`code.read` 条码读取；`text.detect-process` 文字检测前后处理；`text.detect` 文字区域检测；`text.glyph-compare` 单字比较；`text.match` 字符配对；`text.preprocess` 文字识别预处理；`text.recognize` 单行文字识别；`text.segment-candidates` 制库字符候选；`text.segment` 字符分割 |
| 检测 | `anomaly.character` 字符异常检测；`anomaly.model` 厂商模型资产运行；`anomaly.patch-grouped-training` 分组良品训练；`anomaly.patch` 块异常检测；`code.grade-2d` 二维码等级；`code.grade-linear` 一维码等级；`code.linear-quality` 一维码印刷检查；`code.qr-quality` QR印刷检查；`code.quality` 码印刷检查；`pixel.color` RGB颜色统计；`surface.blank` 空白检查；`surface.fixed` 固定图案检查；`surface.variation` 差异模型检测；`text.quality` 文字质量 |
| 三维 | `3d.cloud-filter` 点云滤波；`3d.height-measure` 高度测量；`3d.height-threshold` 高度阈值分割；`3d.profile` 截面轮廓；`3d.plane-fit` 基准平面拟合（数据模型、文件格式与显示见 [THREE_D.md](THREE_D.md)） |


### 模板定位与坐标系

`DP.Vision.Algorithms/Coordinates` 将稳定业务定义VisionCoordinateDefinition与本帧映射VisionCoordinateSystem分开。VisionCoordinateBuilder支持姿态、双点、交线、父坐标、矩阵和标定点对。模板匹配只输出位姿测量值TemplatePoseResult（中心、角度°、缩放、模板参考点及方向，角度顺时针为正），不产生坐标系；坐标系由下游构建，TemplateReference.Bind把模板参考签名并入坐标定义，模板变化时下游ROI会被拒绝。连续ROI精确转换并在本帧栅格化，Region保留原图游程。没有全局可变矩阵或上一帧回退。Workflow接入及限制见[业务坐标与ROI随动](../../DP.WorkFlow/docs/nodes/vision-coordinate-systems.md)。

### 文件与区域分析

2026-10-02增加VisionPoint、VisionLine、IGeometryMeasurer/GeometryMeasurer，支持生成直线、点点/点线/线线距离及有限线段模式。测量在所选原图或业务局部空间计算，支持一般仿射；单位为image-px/reference-px或明确标定的mm。卡尺、拟合及模板父搜索需要相似变换。Workflow几何及坐标包9节点和双平台示例见[几何测量与复核](../../DP.WorkFlow/docs/nodes/vision-geometry-measurement.md)。

- `ImageFrame`：图像内容身份与独立租约，图像修改必须换身份。
- `VisionImage.RequireGray8` / `VisionImage.ToGray8`：模板匹配（OpenCV/HALCON）、卡尺、边缘测量、阈值分割和Blob只接受Gray8，其它格式抛出NotSupportedException，不做隐式转换；需要时调用ToGray8把彩色按亮度显式转换（Gray16需指定增益，不在此转换）。
- `IImageFileReader` / `OpenCvImageFileReader`：真实文件解码，保持Gray8/BGR/BGRA/Gray16。
- `IBlobAnalyzer` / `OpenCvBlobAnalyzer`、`HalconBlobAnalyzer`：灰度闭区间、4/8连通、面积过滤，返回原图精确Region及像素中心质心；正常空结果成功。
- `IColorAnalyzer` / `RgbColorAnalyzer`：明确RGB通道均值，Gray8复制三通道，Alpha不加权；不做产品判定。
- `InspectionMask`：精确包含/排除组合；Blob/颜色可在矩形内使用Region掩码，保留孔洞。
- `IEdgeMeasurer` / `OpenCvEdgeMeasurer`、`HalconEdgeMeasurer`：按边缘强度（3×3 Sobel L1 幅值）滞后阈值提取边缘点，再统一由`EdgeMeasurementResult.FromPoints`做正交线/代数圆拟合，不宣称亚像素卡尺。
- `ITemplateLocator` / `OpenCvTemplateLocator`：固定方向/尺度的平移定位，明确分数与正常空结果。
- `IImagePreprocessor` / `OpenCvImagePreprocessor`、`HalconImagePreprocessor`：显式灰度、反相、Gaussian/中值、固定增益/偏置及Gray16→Gray8。
- `IRegionProcessor` / `OpenCvRegionProcessor`、`HalconRegionProcessor`：闭区间分割、精确掩码、零背景形态学与四连通背景填孔。
- `BlobObservation.Features` / `BlobSelector`：栅格周长、圆度、面积矩等效椭圆及确定性筛选；可按面积、质心X/Y（绑定坐标系时按业务坐标）、圆度排序，`BlobAnalysisResult.First`为排序首个。
- `ICaliperMeasurer` / `CaliperMeasurer`：双线性带采样、灰度剖面、梯度峰抛物线亚像素插值及极性/间距控制。`HalconCaliperMeasurer`用HALCON测量矩形（measure_pos，sigma 0.4）给出边缘，距离、极性、间距抑制和排序遵守同一契约；剖面采样数由HALCON决定。

同一能力的各引擎实现都必须通过`tests/Conformance`下的一致性测试，约定见[CONVENTIONS.md](CONVENTIONS.md)。
- `IRobustLineFitter` / `RobustLineFitter`：确定性RANSAC＋正交TLS，内点索引/RMS和退化拒绝。
- `IPointCalibrator` / `PointCalibrator`、`OpenCvPointCalibrator`、`HalconPointCalibrator`：平面 N 点标定，相似（允许镜像）、仿射、透视三种模型，目标坐标残差最小二乘；`PlaneCalibration` 保存 3×3 矩阵、逐点残差、RMS 和最大误差，可正反变换，`FromMatrix` 可从保存的矩阵恢复。旧的 `CalibrationSolver.SolveAffine` 保留给坐标系构建使用。
- `IRobustCircleFitter` / `RobustCircleFitter`：确定性三点RANSAC，内点代数拟合后几何细化，输出圆心、半径、内点和RMS；共线或证据不足明确报错。Workflow的“找线”“找圆”由多把卡尺加鲁棒拟合组成。
- `BarcodeObservation.Location`：码的近似位置（引擎定位点平均值），`Bounds`为搜索范围；读码实现填入定位点（OpenCV为QR四角，HALCON为码区域四角），供按位置排序。
- `ITemplatePoseLocator` / `OpenCvTemplatePoseLocator`：显式角度/尺度上下限，OpenCV按步长采样并包含端点，使用有效模板掩码，输出独立姿态正反变换；HALCON资源模型直接使用原生范围搜索。多目标：`MaximumMatches`/`MaximumOverlap` 由各引擎给候选、`TemplatePoseSelection` 统一筛选，结果 `Matches` 列出全部匹配（第一个为最佳），见[模板匹配](TEMPLATE_MATCHING.md#多目标所有引擎共用语义)。
- 模板资源匹配：OpenCV提供形状匹配（梯度方向·金字塔）、灰度NCC（金字塔）和旧平方差三种方式；金字塔引擎按位姿假设计预算、自适应步长、粗到精并行搜索与亚像素精化，见 [TEMPLATE_MATCHING.md](TEMPLATE_MATCHING.md)。

这些算子已接入Workflow节点与双宿主（Workflow 2026-10-06起不再提供基于`IEdgeMeasurer`的边缘线圆测量节点和基于`ITemplateLocator`的平移定位节点，接口仍保留在算法库）。节点参数用到的枚举在取值上标注 `[Description]` 中文标签，供属性面板显示。用法和准确边界见[算子说明](../../DP.WorkFlow/docs/nodes/vision-operators.md)。相机实机工作延期，不以合成边缘测试冒充现场精度验收。
- 分析使用8位输入，越界/Gray16明确拒绝；测量和模板定位只接受声明的矩形范围，不自动取任意ROI外接框或降位深。

## 几何变换与图像运算

`Preprocessing/ImageTransform.cs`，只接受 Gray8，输出新图像（调用方拥有）。

- `IImageTransformer.Affine`：`ImageAffineTransform` 是**输出→输入**映射，用像素边界坐标（像素 (c,r) 的中心是 (c+.5, r+.5)），与所有引擎的像素中心约定无关；`Upright(中心, 方向, 输出宽高, 每输出像素对应的原图像素)` 把以中心、方向给出的一块转正，方向顺时针为正，可直接用模板定位的参考点和方向。双线性/最近邻，采样点落在图外时填充指定灰度。
- `IImageTransformer.PolarUnwrap`：圆环展开，列为角度（从起始角顺时针）、行为半径（内→外），第 c 列取角 start + extent·(c+.5)/W，第 r 行取半径 r0 + (r1−r0)·(r+.5)/H。
- `IImageArithmetic.Combine`：相加、相减、差的绝对值、相乘、取小、取大；结果 = saturate(round(运算值·比例 + 偏置))，允许 ±1 的舍入差。
- OpenCV（`OpenCvImageTransformer`/`OpenCvImageArithmetic`）：WarpAffine 用 WarpInverseMap 直接吃逆映射，平移项换算到像素中心约定；极坐标用 Remap，映射表按参数缓存（最多 4 组），产线重复同一参数时不重算；运算只在比例/偏置非恒等时多做一次 ConvertTo，相乘经 32F。双线性按 1/32 像素量化插值权重。
- HALCON（`HalconImageTransformer`/`HalconImageArithmetic`）：affine_trans_image_size 用中心坐标的输入→输出矩阵，实现里换算并求逆；HALCON 把映射到图外的像素留为未定义域，实现按契约把未定义区域涂成边界灰度。极坐标用 polar_trans_image_ext，HALCON 的角度逆时针、首末列取在端点上，实现换算成契约的顺时针、列中心取样。运算用 add/sub/mult/abs_diff/min/max_image，带偏置的差绝对值走实数路径以保证舍入一致。
- 一致性测试：`tests/Conformance/ImageTransformConformance.cs`（恒等精确、整数平移精确、转正方向、极坐标与参考实现一致、运算公式）。

## 表面检测基础：自动阈值、动态阈值、平场校正、频带滤波

- 自动阈值：`IImageHistogramProvider`（`image.histogram`）只数像素（矩形 ∩ 掩码），阈值规则统一在 `ImageHistogram` 里——Otsu（类间方差最大，并列取小）和三角法（峰到远端连线的最远点，拐点归峰所在一类），换引擎阈值不变。阈值含义：暗类 ≤ t，亮类 > t，再用 `IRegionProcessor.Threshold` 分割。直方图还给出均值、标准差、分位数，供成像质量等后续能力使用。OpenCV 无掩码时用 calcHist，有掩码时按游程逐行计数（不再渲染掩码，5MP/60% 掩码 16.5 ms → 2.0 ms），HALCON 用 gray_histo；HALCON 的 binary_threshold 规则不同，不使用。
- `IRegionDynamicThreshold`（`region.dynamic-threshold`）：与 (2r+1)² 窗口均值 m = round(均值) 比较，亮 g − m ≥ d、暗 m − g ≥ d、亮或暗 |g − m| ≥ d；窗口取自整图，原图边界 Reflect101。OpenCV 用 boxFilter(32S) 得到精确窗口和，把比较化成整数不等式（不受 8 位 blur 舍入影响）；HALCON 不用 dyn_threshold（亮/暗非严格、not_equal 严格，且比较 8 位均值），改为实数均值差加闭区间 threshold，并按契约自行补边。逐像素一致性测试含图像边界。
- 平场校正：`FlatFieldModel.Create(白参考, 暗参考?, 目标, 增益上限)` 是与引擎无关的模型数据；`IFlatFieldCorrector`（`image.flat-field`）按 round((g − 暗)·增益) 校正，±1。OpenCV 每帧一次饱和减法加一次 8U×32F→8U 乘法；HALCON 实数减、乘（加 0.5）再转 byte；两者都按模型实例缓存增益表。
- `IImageBandPassFilter`（`image.band-pass`）：round(增益·(G_低 − G_高) + 偏置)，σ 为 0 表示不做该项（低通取原图、高通取 0），Reflect101；大 σ 允许近似，误差 ≤ 2 级。OpenCV：σ ≤ 8 直接高斯，σ > 8 在原分辨率补边后整数倍块平均降采样、小图高斯（扣除块平均方差）、线性放大；HALCON：σ ≤ 8 用 derivate_gauss，σ > 8 走频域（一次 rft、合成带通滤波器、一次逆变换）。
- 4096×4096（16MP）OpenCV 实测（4 核容器）：直方图 3 ms，动态阈值 r=15 约 30 ms（128 行条带，32S 中间图留在缓存；5MP 约 9 ms），平场 12 ms，低通 σ=2 15 ms，去背景高通 σ=50 38 ms。
- 一致性测试：`tests/Conformance/ImageCorrectionConformance.cs`；规则测试：`Preprocessing/ImageHistogramRuleTests.cs`。

## 差异模型（变化模型）

`Surfaces/VariationModel.cs`。适合位置固定（或先用“摆正/裁剪”对齐）的印刷、装配、外观检查：与良品逐像素比较，偏亮、偏暗都能检出。

- `VariationModel` 是与引擎无关的数据：`Train`（≥2 张已对齐良品，逐像素均值与总体标准差）或 `FromGolden`（单张金样，允许偏差取 8 邻域最大灰度差，边缘处容差自动变大）。
- `Prepare(绝对容差, 相对容差)` 得到 `VariationLimits`：上限 floor(均值 + max(a, b·偏差))、下限 ceil(均值 − max(a, b·偏差))，钳位到 0..255；偏亮 ⇔ g > 上限、偏暗 ⇔ g < 下限。上下限预先取整，所以各引擎逐像素一致。
- `IVariationInspector`（`surface.variation`）在矩形（∩掩码）内比较，返回 `VariationComparison`（偏亮/偏暗区域）；`ToDefects` 按 8 连通分量（`RegionConnectivity.Split`，游程并查集，与引擎无关）转成统一缺陷，交给缺陷判定。
- OpenCV：上下限按实例缓存成 Mat，每帧两次 compare，16MP 约 13 ms。HALCON（`halcon.variation-compare`）：不用 compare_variation_model（内部实数上下限、训练方式不同），用同一份整数上下限加 dyn_threshold(偏差 1)；原来的 `halcon.variation` 异常模型资产保留。
- 训练 5×16MP 约 0.6 s，金样约 0.5 s，准备上下限约 0.2 s（都是一次性的，节点按文件缓存）。
- 一致性测试：`tests/Conformance/VariationInspectorConformance.cs`；规则测试：`Surfaces/VariationModelTests.cs`。

## 亚像素轮廓

`Measurement/SubPixelContours.cs`。`IContourExtractor`（`measurement.contours`）返回 `ContourExtractionResult`：有序的 `ContourGeometry`（像素边界坐标，闭合轮廓不重复首点）。

- 引擎只做像素级边缘（契约边缘强度：3×3 Sobel L1，非极大值抑制，滞后阈值，与 `measurement.edges` 相同），在范围外扩 2 像素的子图上计算。OpenCV 用 Canny；HALCON 用 sobel_dir + nonmax_suppression_dir + hysteresis_threshold（不用 edges_sub_pix：滤波、幅值和连接规则都不同，结果在两引擎间不可比）。
- 亚像素与连接统一在 `SubPixelContours.Build`：沿梯度方向每 0.5 像素双线性取灰度，取穿过两侧电平中点的位置（各方向误差 ≤ 0.11 像素；直接对 Sobel 幅值做抛物线插值在 45° 边上可达 0.23）；8 连通连接，端点优先，分叉处拆分，首尾相邻为闭合。
- 16MP、8 万个边缘点约 60 ms（Canny 约 10 ms，亚像素按轮廓并行）。
- 一致性测试：`tests/Conformance/ContourConformance.cs`；规则测试：`Measurement/SubPixelContourTests.cs`。

## 一维码读取与等级

`Codes/LinearBarcodeDecoder.cs`、`Codes/LinearBarcodeGrading.cs`。

- 解码规则与引擎无关：`LinearBarcodeDecoder` 解一条灰度剖面上的 Code 128、Code 39、EAN-13、EAN-8、UPC-A（EAN-13 首位为 0）、ITF。元素边界取剖面越过 GT=(Rmax+Rmin)/2 的线性插值位置（5% 滞回）；Code 128 用边到相似边的 e 值判读（抗整体增减宽），EAN 按 7 模块归一化最小误差匹配，Code 39/ITF 按宽窄分类。静区 ≥5 模块；无校验位的 Code 39/ITF 需两条扫描线一致，ITF 至少 6 位。
- `opencv.barcode`（`code.read`，masked）：OpenCvSharp 4.10 没有封装 BarcodeDetector（且它只认 EAN/UPC），所以自己定位：全分辨率 Sobel 结构张量按 4×4 格 INTER_AREA 积分（512 行分带，16MP 约 40MB），梯度一致度 ≥0.75 的连通区且整体方向一致（排除圆弧等弯曲边）即候选，主梯度方向就是扫描方向；候选用一次 warpAffine 拉成水平条带，取 3～15 条扫描线（每条 3 行平均）解码。没有候选时再对整个范围做水平/竖直扫描兜底。全图：5MP 约 34 ms，16MP 约 80 ms。`halcon.code` 的一维部分用 find_bar_code 自动码制，两者码制名称统一。
- `ILinearBarcodeGrader`（`code.grade-linear`）：框选一个码，按 ISO/IEC 15416 给出总等级（各扫描线等级的平均，A≥3.5…D≥0.5）与参数：译码、符号反差、最小反射率、最小边缘反差、调制比、缺陷度、可译码度、附加要求（静区）。以灰度/255 代替经过标定的反射率，属相对等级，不同成像系统之间不可直接比较。OpenCV：条高中部 80% 内 10 条扫描线、每条到码外 12 模块，规则在 `LinearBarcodeGrading.GradeScan`（与引擎无关）；HALCON：find_bar_code（persistence=1）后取 quality_isoiec15416 的等级、标签和实测值，按标签映射到中立 Id，扫描线由 HALCON 决定。
- 一致性测试：`tests/Conformance/LinearBarcodeConformance.cs`（编码器 `ConformanceLinearCodes.cs`，HALCON 一致性同时验证编码本身）；规则测试：`Codes/LinearBarcodeDecoderTests.cs`。

## 二维码（Data Matrix）读取与 ISO 15415 等级

`Codes/DataMatrixDecoder.cs`、`Codes/QrCodeStructure.cs`、`Codes/ReedSolomon.cs`、`Codes/MatrixCodeGrading.cs`。

- 解码规则与引擎无关：`DataMatrixDecoder` 解 ECC 200 全部 30 种尺寸（码字布放、按块交织的 Reed-Solomon 纠错、ASCII/C40/Text/X12/EDIFACT/Base 256）；`QrCodeStructure` 读 QR 格式信息、去掩模、拆块纠错（不翻译内容）。两者都输出 `MatrixSymbolStructure`：纠错后重新布放的标准模块图、每个码字的模块、纠错块（含误码保护 p）、固定图形分段。
- `opencv.data-matrix`（`code.read`，masked、module-grid）：二值图外轮廓的最小外接矩形作候选（寻边 L 的外接矩形即整个符号），沿四边从外向内找边缘点、一致性取样拟合四条边求四角（容许透视）；8 种方向 × 比例相符的尺寸按固定图形打分，高分者逐模块取样（0.2 模块邻域平均，阈值取固定图形深浅中位数中点）交解码规则，纠错校验通过才算读出。支持浅色模块、镜像、长方形；读不出且（有近似候选或范围 ≤100 万像素）时依次试中值、墨迹增长（点阵打标）、墨迹收缩、缩小。500 万像素整图两个码约 66 ms，无码约 90 ms。`halcon.code` 的 Data Matrix 设 symbol_shape/polarity/mirrored = any 与之对齐。
- `IMatrixCodeGrader`（`code.grade-2d`）：框选一个 QR 或 Data Matrix，按 ISO/IEC 15415 给出总等级（各参数最低）与参数：译码、符号反差、调制比、反射率余量、固定图形损伤、轴向不均匀度、网格不均匀度、未用纠错量。灰度/255 作反射率，属相对等级。OpenCV：读码器网格 + 中立结构 + `MatrixCodeGrading`（0.8X 圆孔；调制比/反射率余量按码字分级并折算名义未用纠错量；网格不均匀度只沿时序轨道测量）；HALCON：find_data_code_2d（persistence=1）后按 quality_isoiec15415 标签映射。分段阈值是对标准的整理，正式使用前须用标准样张与认证校验器比对。
- 一致性测试：`tests/Conformance/DataMatrixReaderConformance.cs`、`MatrixCodeGraderConformance.cs`（样本 `ConformanceDataMatrix.cs` 由独立编码器生成）；规则测试：`Codes/DataMatrixDecoderTests.cs`、`Codes/MatrixCodeGradingTests.cs`。

## 多模板分类与字符验证

- 多模板分类 `TemplateClassification`（`Location/TemplateClassification.cs`，纯规则、与引擎无关）：每个模板用 `location.template-model` 各自匹配，引擎只给分数；按类别取最高分（同一类别可放多个模板），胜出须有模板达到最小分数且领先第二名“最小分差”，否则 no_match / ambiguous。模板分数由引擎定义，同一次分类的模板须用同一个匹配实现。OpenCV、HALCON 的模板模型都可直接用。
- 字符验证（OCV）沿用 `text.quality` 组合（`managed.text-quality` = 分割 + 配对 + 单字比较），期望文本作为字符身份。参考图库命名规则在 `Text/Quality/GlyphLibrary.cs`：文件名是单个字符（`A.png`），或 `U+0061` 码位形式（文件名不允许的字符、需要区分大小写的字母）。注意：`text.segment`、`text.glyph-compare` 目前只有 OpenCV 实现。

## 颜色

`Color/ColorSpaces.cs`、`Color/ColorJudging.cs`、`Color/ColorAnalysis.cs`。输入都是 8 位彩色图（Bgr24/Rgb24/Bgra32/Rgba32，Alpha 忽略）。

- 换算 `ColorMath`（与引擎无关）：sRGB→HSV；sRGB→Lab（IEC 61966-2-1 线性化，D65）；色差 ΔE76、CIEDE2000（Sharma 2005 数据验证）。相机没有色彩标定时 Lab 是“相机 Lab”，只适合同一相机、同一光源下与参考样比较。
- 8 位 HSV 量化 `HsvLevels`（颜色通道、颜色提取共用）：V = max(R,G,B)，S = round(255·(max−min)/max)，H 每圈 256 级（1.40625°/级）。阈值按“该级代表的值落在闭区间内”换算，所以边界半级以内的像素在引擎之间可能不同；R/G/B/V 逐像素一致，H、S 最多差 1 级。
  - OpenCV：`cvtColor *2HSV_FULL`（色相本身就是 256 级，12 位定点除法个别像素差 1 级）。
  - HALCON：`trans_from_rgb 'hsv'` 对 byte 图把色相 [0, 2π) 映射到 0..255（255 级每圈）。颜色提取按 255 级换算阈值；颜色通道输出前用 `lut_trans` 换成中立 256 级。HALCON 实现未在云端运行过，需要在 Windows 上跑一致性测试确认这一缩放。
- `IColorChannelExtractor`（`image.color-channel`）：取 R/G/B/色相/饱和度/明度成 Gray8，供灰度工具在该通道上工作。OpenCV：R/G/B 用 extractChannel 直接写进输出缓冲，HSV 先整图转换；HALCON：gen_image_interleaved 一次取图，明度用两次 max_image。
- `IColorExtractor`（`color.extract`）：矩形（∩ 掩码）内 HSV 落在 `HsvRange` 内的像素组成 Region。色相最小 > 最大表示跨 0°（红色 340..20）。OpenCV：只转换矩形子图，一次 inRange 同时比较三通道，跨 0° 两次 inRange 再按位或（比三通道 LUT 快约一倍）；HALCON：只取矩形图，明度 threshold 后 reduce_domain 依次阈值饱和度、色相，跨 0° 用 threshold 多区间一次完成。OpenCV 按 128 行条带转换+筛选（HSV 中间图不出缓存）。全图（含读出 Region）OpenCV：5MP 约 12 ms，16MP 约 40～50 ms（4 核容器，波动较大）。
- `IColorAnalyzer`（`pixel.color`）新增 `opencv.color`（cv::mean 加掩码，5MP 约 4 ms，托管实现约 21 ms）与 `halcon.color`（区域上逐通道 intensity）。
- 颜色判定 `ColorJudge`（规则，与引擎无关）：区域 RGB 均值换算 Lab，与各参考颜色比色差（默认 ΔE2000），最近且不超过最大色差者胜出，否则 no_match。先求 RGB 均值再换算，与多数商用颜色工具一致；区域内颜色不均时先用颜色提取或掩码挑出要比较的像素。
- 一致性测试：`tests/Conformance/ColorConformance.cs`；规则测试：`Color/ColorMathTests.cs`。

## 成像质量：清晰度、曝光、多帧平均

`Preprocessing/ImageQuality.cs`。只接受 Gray8。

- `IImageSharpnessMeter`（`image.sharpness`）：拉普拉斯方差（4 邻域核 L 的总体方差）与 Tenengrad（3×3 Sobel 的 Gx²+Gy² 均值），只在 3×3 邻域完全在图内的像素上统计（图像最外一圈不参与），邻域取自整图。两个值随画面内容变化，只在同一场景下比较。整数核结果逐像素相同，各实现给出同样的累加量，再由 `SharpnessResult.FromSums` 统一换算。OpenCV：Laplacian(ksize=1)/Sobel 输出 16S，带掩码 norm(L2SQR) 直接求平方和，按 512 行条带累加，5MP 约 6 ms、16MP 约 17 ms；HALCON：转 int2 后 convol_image 自定义核（byte 上会钳掉负值，内置 laplace/sobel_amp 尺度不同），intensity 还原 ΣL、ΣL²。
- 曝光：沿用 `image.histogram`（5MP 约 1 ms），由 `ImageQuality.Judge` 统一给出平均、标准差、过曝/欠曝比例和合格原因（限值为空的项不判）。用于产线自检：光源衰减、曝光漂移、失焦时报警。
- `IImageAverager`（`image.average`）：2..64 幅同尺寸 Gray8 逐像素平均，结果 floor((Σ+⌊N/2⌋)/N)（.5 向上），各引擎逐像素相同。OpenCV：16U 累加后一次 convertTo（加 0.5/N 余量避免浮点落在整数下方），5MP 4 帧约 6 ms，16MP 约 30 ms；HALCON：实数 add_image 累加、scale_image 后转 byte（截断）。
- 一致性测试：`tests/Conformance/ImageQualityConformance.cs`；规则测试：`Preprocessing/ImageQualityTests.cs`。

## 深度学习推理

`DeepLearning/DeepNetwork.cs`。算子层只有一个能力：引擎把 NCHW float 输入张量变成输出张量，模型由实现的初始化参数 `modelPath`（可选 `expectedSha256`）决定，准备时读入一次，按模型内容哈希共享、串行运行。

- 图像前处理与后处理统一在 `DeepVision`（与引擎无关），换引擎不改变结果含义：
  - `Prepare`：原图范围双线性缩放到网络尺寸（像素中心对齐，同 OpenCV INTER_LINEAR 约定），拉伸或等比补边（补 114），RGB/BGR/灰度，(像素×比例 − 均值)/标准差；返回网络坐标与原图坐标的映射。
  - `Classify`：可选 softmax，最高概率不低于最小分数才完成（否则 low_score）。
  - `Detect`：YOLOv8 输出 [1, 4+C, N] 或 [1, N, 4+C]（按最后一维判断），每个候选取最高类别分，逐类 NMS，映射回原图并裁到范围。
  - `Segment`：[1, C, h, w] 取最大类（类别 0 为背景）；C = 1 时按 logit > 0。原图每个像素按中心映射到输出图（最近邻），得到精确 Region。实现上先在输出图逐点取一次类，原图一行按“列→输出列”切成等列段，映射到同一输出行的原图行共用游程，结果与逐像素相同（5MP 0.4 ms）。
- 实现：
  - `opencv.dl-network`：OpenCV DNN 从内存字节读 ONNX，CPU 后端。支持的算子是 ONNX 的子集（新的 YOLO 导出需 opset ≤ 17、静态尺寸）。Linux slim 运行库不含 dnn，云端测不了，靠 Windows CI。
  - `onnx.dl-network`（PP-OCR ONNX 包内）：ONNX Runtime，完整算子集与动态尺寸，CPU 上通常最快，推荐默认。
  - `halcon.dl-network`：read_dl_model 读 ONNX 或 .hdl，apply_dl_model 运行；不用 HALCON 的 preprocess_dl_samples，中立张量各通道直接 gen_image1('real') 组成输入，所以输入数值与其它引擎相同；输出图像对象按 [1, 通道, 高, 宽] 读出。需要 HALCON 深度学习推理许可，只做了编译检查。
- 一致性测试：`tests/Conformance/DeepNetworkConformance.cs`，用 `tools/make_deep_test_models.py` 生成的三个几百字节的模型（分类、YOLO 风格检测、分割）验证原始输出与后处理；规则测试：`DeepLearning/DeepVisionTests.cs`。

## 相机标定与去畸变

`Calibration/CameraModel.cs`、`Calibration/CameraCalibration.cs`。先去畸变，再用 N 点标定做像素→毫米/机械坐标，测量才是线性的。

- `CameraIntrinsics`：Brown–Conrady 针孔模型（fx, fy, cx, cy, k1, k2, p1, p2, k3），像素边界坐标，方向“理想点 → 畸变点”（与 OpenCV 相同）。`UndistortMap` 是与引擎无关的去畸变几何定义；`CameraIntrinsicsText` 以 11 个数的文本保存。
- `IImageUndistorter`（`image.undistort`）：输出相机为 `Rectified(scale)`（同主点，焦距 × scale）。OpenCV 用 initUndistortRectifyMap（CV_16SC2 定点表，按参数缓存）+ remap，16MP 首次 141 ms、之后每帧约 34 ms。HALCON 的多项式模型方向相反，不能直接用 gen_radial_distortion_map，改用契约映射生成相对向量场 + unwarp_image_vector_field，几何与 OpenCV 一致。
- `ICalibrationTargetDetector`（`calibration.target-detect`）：棋盘格（内角点）与对称圆点阵（浅底深圆）。点序由 `CalibrationGrid.Canonicalize` 统一（0 号点在左上，方阵右手），只给无序候选的引擎用 `CalibrationGrid.Order` 排点阵（透视、畸变、杂点下按外推生长）。OpenCV：findChessboardCornersSB + cornerSubPix 精化 / findCirclesGrid，大于约 1.2MP 先在缩小图上找（5MP 棋盘格 1.1 s → 0.13 s）。HALCON：find_calib_object 只认 HALCON 专用板，所以用 saddle_points_sub_pix（棋盘格）或阈值 + 灰度加权质心（圆点）给候选，再走契约排序。
- `ICameraCalibrator`（`calibration.camera`）：≥3 个倾斜视图，`ECameraDistortion` 选择估计的畸变项（None / Radial / RadialTangential / Full）。结果 `CameraCalibration` 含内参、每视图位姿、重投影误差（由契约统一重算）。OpenCV：calibrateCamera，未选项用 Fix/Zero 标志。HALCON：calibrate_cameras，标定物以点元组传入，初值由单应正交约束估焦距；其多项式模型经 project_3d_point 采样后线性拟合成契约系数，残差如实反映换算精度。
- 相机到世界坐标 `VisionCalibration`（`Calibration/VisionCalibration.cs`，与引擎无关，平面映射由 `calibration.points` 引擎求解）：镜头畸变只在点上去除，支持相似/仿射/透视、旋转中心、相机身份与图像尺寸校验、反算回图像；`IPlaneTransform` 是对位、坐标映射使用的统一接口（`AffineCalibration` 也实现它）。仿射且无畸变时 `VisionCoordinateBuilder.FromCalibration` 直接得到毫米坐标系。
- 摆正裁剪 `LocatedRoiPreview.Straighten`：把原图中的旋转矩形按一个原图像素的间距摆正裁出（双线性或最近邻），供网络推理、字符验证等只接受矩形输入的算子跟随定位；`DeepVision.MapDetections` 把裁图上的检测框换回原图（框随之旋转，`DeepDetection.Angle`）。
- 对位计算 `AlignmentSolver`（`Calibration/Alignment.cs`，纯几何、与引擎无关）：`MapPose` 把图像中的点 + 角度经标定映射成机械位姿，`FromPoints` 由两个 Mark 点得到位姿；`Solve` 求 XYθ 平台补偿（先绕旋转中心转 dθ 再平移，角度取最短转向），两点对位另报两点距离差；`AxisMoves` 把补偿换成 UVW/XXY 各轴位移。旋转中心来自 `CalibrationSolver.FitRotationCenter`。
- 一致性测试：`tests/Conformance/ImageUndistortConformance.cs`、`CameraCalibrationConformance.cs`（合成渲染，点误差 ≤ 0.2 像素，标定焦距 < 0.5%）；规则测试：`Calibration/CameraModelTests.cs`、`Calibration/AlignmentTests.cs`。

## 缺陷结果与分级判定

各种表面检测来源都转换成统一的 `VisionDefectSet`（`Defects/`），再由 `VisionDefectJudge` 按同一套等级表判定，来源换引擎或换算法都不影响判定配置。

- `VisionDefect`：类别、面积、中心、长宽（区域沿主轴方向的外接矩形；只有外接框的来源取框的长短边）、平均灰度、对比度（与外接框外扩环背景的平均灰度差）、异常分数；未测量的量为 NaN。
- 来源：`FromBlobs`/`FromRegions`（给原图时由 `VisionDefectGray` 测灰度，纯托管按行读取，每个缺陷只读一次外扩框）、`FromInk`、`FromFindings`（异常检测、码/文字质量的缺陷记录；阻断记录使集合未完成）。
- `VisionDefectGrade`：名称、限定类别、最小面积/长度/宽度/对比度/分数（0 不限）、允许个数、允许总面积（负数不限）。缺陷归入第一个满足全部条件的等级，都不满足的可忽略。
- `VisionDefectJudgement`：合格 / 不合格 / 无法判定（来源未完成，绝不当作合格），各等级统计和原因；显示时超限等级红、未超限橙、可忽略绿。等级要求的量来源没测时报错，不静默当成不满足。
- 判定是与引擎无关的纯规则，不是能力契约；差异只在来源算子里，由各自的 OpenCV/HALCON 实现负责。

## 工具层

`DP.Vision.Tools` 由算子组合出完整工具，只引用契约，具体引擎由调用方注入（例如 `new VisionShapeFinder(caliper, lineFitter, circleFitter)`，任何引擎的 `ICaliperMeasurer`、`IRobustLineFitter`、`IRobustCircleFitter` 都可以）。DP.WorkFlow 的节点对应这一层，节点只负责参数、ROI 与坐标系换算。

- `VisionCaliperLayout`：按搜索框、期望圆、期望矩形排布卡尺（原图像素、弧度）。
- `VisionShapeFinder`：找线、找圆、找矩形；部分超出图像的卡尺只测图内部分并计数，按首个/最强/末个取边或边缘对，带"忽略点数"鲁棒拟合，相邻边求交得矩形角点。
- `VisionLineCaliper`、`VisionArcCaliper`、`VisionSectorCaliper`：直线、圆弧、圆环扇形卡尺，剖面找边规则与 `CaliperMeasurer` 一致；`VisionCaliperMeasurement.WithEdgeMode` 配对边缘对并给出宽度。
- 采样直接借用原图像素，不复制整图。

## 图像保存（image.write）

- `IImageFileWriter`：按选项里的格式编码（PNG/BMP/JPEG/TIFF），不按扩展名猜；不静默降位深或丢通道（Gray16 只能 PNG/TIFF，JPEG 不存 Alpha）；先写同目录临时文件再改名，失败不留半个文件；默认不覆盖。
- OpenCV（`opencv.image-write`）：`imencode` 到内存再由 .NET 写盘，避开 `imwrite` 在 Windows 上不支持中文路径的问题。HALCON（`halcon.image-write`）：`write_image`，不支持带 Alpha 的布局；中文路径依赖 `filename_encoding`=utf8。
- 5MP 整图实测（Linux 4 核，OpenCV）：Gray8 BMP 5 ms、JPEG95 16 ms、PNG(1) 146 ms、TIFF 56 ms；Bgr24 BMP 17 ms、JPEG95 19 ms、PNG(1) 293 ms、PNG(6) 617 ms。PNG 太慢不能放在节拍里，所以工作流的“图像存储”节点默认后台写。
