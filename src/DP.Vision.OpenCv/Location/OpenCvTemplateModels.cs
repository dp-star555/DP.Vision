using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using DP.Vision.Algorithms;
using OpenCvSharp;

namespace DP.Vision.OpenCv;

/// <summary>OpenCV灰度SqDiff模型制作；生成独立像素和掩码，不保存Mat句柄。</summary>
public sealed class OpenCvTemplateModelBuilder : IVisionTemplateBuilder
{
    private readonly string _implementation;
    /// <summary>制作与指定匹配实现配套的模型。</summary>
    public OpenCvTemplateModelBuilder(string implementation) => _implementation = implementation;
    /// <inheritdoc/>
    public Task<VisionTemplateBuild> BuildAsync(VisionTemplateBuildRequest request, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var d = VisionTemplateStore.CopyDefinition(request.Definition); d.Validate();
        if (request.Source.Image.Info.Width != d.SourceWidth || request.Source.Image.Info.Height != d.SourceHeight) throw new ArgumentException("样图尺寸与模板定义不一致。");
        VisionImage.RequireGray8(request.Source.Image, "模板制作");
        if (request.Source.Image.Info.ByteLength > 64 * 1024 * 1024) throw new NotSupportedException("模板样图超过64MiB预算。");
        var settings = Parse(request.Settings);
        // 借用的原图只读：平滑写进独立的Mat，不能原地改写共享图像。
        using var borrowed = CvPixels.Gray(request.Source.Image);
        using var blurred = settings.Kernel > 1 ? new Mat() : null;
        if (blurred != null) Cv2.GaussianBlur(borrowed, blurred, new Size(settings.Kernel, settings.Kernel), 0);
        var gray = blurred ?? borrowed;
        using var crop = new Mat(gray, new Rect(d.X, d.Y, d.Width, d.Height));
        var pixels = Bytes(crop); var mask = Enumerable.Repeat((byte)255, d.Width * d.Height).ToArray();
        if (request.Mask != null)
        {
            InspectionMask.Validate(request.Mask, request.Source.Image); Array.Clear(mask, 0, mask.Length);
            foreach (var run in request.Mask.Runs)
            {
                token.ThrowIfCancellationRequested(); if (run.Row < d.Y || run.Row >= d.Y + d.Height) continue;
                for (int x = Math.Max(d.X, run.Start); x < Math.Min(d.X + d.Width, run.EndExclusive); x++) mask[(run.Row - d.Y) * d.Width + x - d.X] = 255;
            }
        }
        if (!mask.Any(b => b != 0)) throw new ArgumentException("模板有效区域为空，无法制作模型。");
        byte[] model;
        using (var stream = new MemoryStream())
        {
            using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true))
            { writer.Write(1); writer.Write(d.Width); writer.Write(d.Height); writer.Write(settings.Kernel);
              writer.Write(settings.MinimumAngle); writer.Write(settings.MaximumAngle); writer.Write(settings.MinimumScale); writer.Write(settings.MaximumScale);
              writer.Write(pixels); writer.Write(mask); }
            model = stream.ToArray();
        }
        var source = VisionTemplateSource.Encode(request.Source.Image, token);
        var fullMask = new byte[d.SourceWidth * d.SourceHeight];
        for (int y = 0; y < d.Height; y++) Array.Copy(mask, y * d.Width, fullMask, (y + d.Y) * d.SourceWidth + d.X, d.Width);
        using var maskImage = VisionImage.CopyFrom(new ImageInfo(d.SourceWidth, d.SourceHeight, EPixelLayout.Gray8), fullMask);
        token.ThrowIfCancellationRequested();
        return Task.FromResult(new VisionTemplateBuild(_implementation, OpenCvTemplateModelFactory.Format, d,
            request.Settings.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal),
            new[] { new VisionTemplateArtifact("source/image.bin", source), new VisionTemplateArtifact("source/mask.bin", VisionTemplateSource.Encode(maskImage, token)),
                new VisionTemplateArtifact(OpenCvTemplateModelFactory.ModelFile, model) }));
    }
    internal static byte[] Bytes(Mat mat)
    {
        var bytes = new byte[mat.Rows * mat.Cols];
        for (int y = 0; y < mat.Rows; y++) Marshal.Copy(mat.Ptr(y), bytes, y * mat.Cols, mat.Cols);
        return bytes;
    }
    internal static (int Kernel, double MinimumAngle, double MaximumAngle, double MinimumScale, double MaximumScale) Parse(IReadOnlyDictionary<string, string> settings)
    {
        if (settings.Keys.Any(k => !new[] { "blurKernel", "minimumAngle", "maximumAngle", "minimumScale", "maximumScale" }.Contains(k))) throw new ArgumentException("未知的模板制作参数。");
        double Read(string key, double fallback)
        {
            if (!settings.TryGetValue(key, out var text)) return fallback;
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) throw new ArgumentException("模板制作参数不是有效数字：" + key);
            return value;
        }
        double kernel = Read("blurKernel", 1), lo = Read("minimumAngle", -Math.PI), hi = Read("maximumAngle", Math.PI), s0 = Read("minimumScale", .1), s1 = Read("maximumScale", 10);
        if (new[] { kernel, lo, hi, s0, s1 }.Any(v => double.IsNaN(v) || double.IsInfinity(v)) || kernel != (int)kernel || kernel < 1 || kernel > 9 || (int)kernel % 2 != 1
            || lo < -Math.PI || hi > Math.PI || lo > hi || s0 < .1 || s1 > 10 || s0 > s1) throw new ArgumentException("制作参数无效：模糊核须为1..9奇数，角度为[-π,π]，尺度为[0.1,10]。");
        return ((int)kernel, lo, hi, s0, s1);
    }
}

/// <summary>配套制作描述和资源准备；读取时校验实现与格式。</summary>
public sealed class OpenCvTemplateModelFactory : IVisionAlgorithmFactory, IVisionAlgorithmConfigurationValidator, IVisionTemplateFactoryDescription, IVisionTemplatePreviewFactory, IVisionAlgorithmResourceInspector, IVisionTemplateSearchValidator
{
    internal const string Format = "opencv.gray-sqdiff.v1";
    internal const string ModelFile = "variants/opencv-gray/model.bin";
    private readonly bool _pose;
    /// <summary>创建平移或旋转尺度模型工厂。</summary>
    public OpenCvTemplateModelFactory(bool pose) => _pose = pose;
    /// <summary>模型配套实现身份。</summary>
    public string ImplementationId => _pose ? "opencv.template-pose-model" : "opencv.template-model";
    /// <inheritdoc/>
    public string BuilderImplementationId => ImplementationId + ".build";
    /// <inheritdoc/>
    public string MethodDisplayName => _pose ? "灰度平方差（范围采样）" : "灰度平方差（固定姿态平移）";
    /// <inheritdoc/>
    public Type ContractType => typeof(IPreparedVisionTemplateMatcher);
    /// <inheritdoc/>
    public IReadOnlyList<string> ValidateSearch(VisionTemplateDefinition definition, IReadOnlyDictionary<string, string> settings, PixelBounds search, TemplatePoseOptions options)
    {
        try { OpenCvTemplateSearch.Check(definition, OpenCvTemplateModelBuilder.Parse(settings), search, options, _pose); return Array.Empty<string>(); }
        catch (ArgumentException ex) { return new[] { ex.Message }; }
        catch (InvalidOperationException ex) { return new[] { ex.Message }; }
    }
    /// <inheritdoc/>
    public IReadOnlyList<VisionAlgorithmParameter> BuildParameters => new[]
    {
        new VisionAlgorithmParameter("blurKernel", "灰度平滑核", typeof(int), "1", "1表示不平滑；仅接受1..9奇数。匹配图像使用同样平滑。", 1, 9),
        new VisionAlgorithmParameter("minimumAngle", "模型最小角度", typeof(double), (-Math.PI).ToString("R", CultureInfo.InvariantCulture), "相对制作样图的顺时针旋转下限；修改后需重新生成模型。", -Math.PI, Math.PI) { DisplayRadiansAsDegrees = true },
        new VisionAlgorithmParameter("maximumAngle", "模型最大角度", typeof(double), Math.PI.ToString("R", CultureInfo.InvariantCulture), "相对制作样图的顺时针旋转上限；运行搜索区间由节点另行设置。", -Math.PI, Math.PI) { DisplayRadiansAsDegrees = true },
        new VisionAlgorithmParameter("minimumScale", "模型最小尺度", typeof(double), "0.1", minimum: .1, maximum: 10),
        new VisionAlgorithmParameter("maximumScale", "模型最大尺度", typeof(double), "10", minimum: .1, maximum: 10)
    };
    /// <inheritdoc/>
    public IReadOnlyList<VisionAlgorithmDependency> GetDependencies(VisionAlgorithmConfiguration configuration) => Array.Empty<VisionAlgorithmDependency>();
    /// <inheritdoc/>
    public IReadOnlyList<string> ValidateConfiguration(VisionAlgorithmConfiguration configuration)
    {
        return VisionAlgorithmConfigurationRules.ValidateVersionOne(configuration, new[] { "templatePath" }, "templatePath");
    }
    /// <inheritdoc/>
    public IReadOnlyList<string> InspectResources(VisionAlgorithmConfiguration configuration)
    {
        if (!configuration.Settings.TryGetValue("templatePath", out var path) || string.IsNullOrWhiteSpace(path)) return new[] { "缺少模板资源引用。" };
        CheckManifest(VisionTemplateStore.Inspect(path)); return VisionTemplateStore.InspectFiles(path);
    }
    private void CheckManifest(VisionTemplateManifest manifest)
    {
        if (manifest.ImplementationId != ImplementationId || manifest.ModelFormat != Format) throw new InvalidDataException("模板模型与所选引擎、匹配方式或格式不兼容，请重新制作。");
    }
    /// <inheritdoc/>
    public Task<VisionAlgorithmResource> PreparePreviewAsync(VisionTemplateBuild build, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested(); var snapshot = VisionTemplateStore.CaptureBuild(build); CheckManifest(snapshot.Manifest);
        return Task.FromResult(new VisionAlgorithmResource(new OpenCvPreparedTemplateMatcher(snapshot, OpenCvPreparedTemplateMatcher.Decode(snapshot), _pose)));
    }
    /// <inheritdoc/>
    public Task<VisionAlgorithmActivation> PrepareAsync(VisionAlgorithmConfiguration configuration, IReadOnlyDictionary<string, object> dependencies, CancellationToken cancellationToken)
    {
        var errors = ValidateConfiguration(configuration); if (errors.Count > 0) throw new ArgumentException(string.Join("；", errors));
        var snapshot = VisionTemplateStore.Capture(configuration.Settings["templatePath"], cancellationToken); CheckManifest(snapshot.Manifest);
        var data = OpenCvPreparedTemplateMatcher.Decode(snapshot); _ = Cv2.GetVersionString();
        return Task.FromResult(new VisionAlgorithmActivation(snapshot.Identity, EVisionAlgorithmSharing.SharedSerial, token =>
        { token.ThrowIfCancellationRequested(); return Task.FromResult(new VisionAlgorithmResource(new OpenCvPreparedTemplateMatcher(snapshot, data, _pose))); }));
    }
}

/// <summary>共享串行模型：灰度/掩码一次加载，姿态候选按参数缓存。</summary>
internal sealed class OpenCvPreparedTemplateMatcher : IPreparedVisionTemplateMatcher, IDisposable
{
    private readonly Mat _gray, _mask;
    private readonly bool _pose;
    private readonly VisionTemplateDefinition _definition;
    private readonly TemplateReference _reference;
    private readonly (int Kernel, double MinimumAngle, double MaximumAngle, double MinimumScale, double MaximumScale) _settings;
    private readonly Dictionary<(double Angle, double Scale), (Mat Image, Mat Mask)> _candidates = new Dictionary<(double, double), (Mat, Mat)>();
    private long _candidateBytes;
    private readonly IReadOnlyList<IReadOnlyList<Coordinate2D>> _contours;
    internal OpenCvPreparedTemplateMatcher(VisionTemplateSnapshot snapshot, ModelData data, bool pose)
    {
        _definition = VisionTemplateStore.CopyDefinition(snapshot.Manifest.Definition); ModelIdentity = snapshot.Identity; _pose = pose;
        _reference = _definition.Reference(); _settings = data.Settings;
        _gray = new Mat(_definition.Height, _definition.Width, MatType.CV_8UC1);
        try { _mask = new Mat(_definition.Height, _definition.Width, MatType.CV_8UC1); }
        catch { _gray.Dispose(); throw; }
        try
        {
            Marshal.Copy(data.Pixels, 0, _gray.Data, data.Pixels.Length); Marshal.Copy(data.Mask, 0, _mask.Data, data.Mask.Length);
            _contours = Contours(data.Mask);
        }
        catch { _gray.Dispose(); _mask.Dispose(); throw; }
    }
    // 显示用模型轮廓：掩码内模板图像的边缘（Otsu 阈值定 Canny 上下限），以及非矩形掩码的有效区域边界。
    private IReadOnlyList<IReadOnlyList<Coordinate2D>> Contours(byte[] mask)
    {
        var result = new List<IReadOnlyList<Coordinate2D>>();
        using (var binary = new Mat())
        using (var edges = new Mat())
        {
            double high = Cv2.Threshold(_gray, binary, 0, 255, ThresholdTypes.Binary | ThresholdTypes.Otsu);
            Cv2.Canny(_gray, edges, Math.Max(1, high / 2), Math.Max(2, high));
            Cv2.BitwiseAnd(edges, _mask, edges);
            Cv2.FindContours(edges, out OpenCvSharp.Point[][] found, out _, RetrievalModes.List, ContourApproximationModes.ApproxSimple);
            // 像素中心为 (x+0.5, y+0.5) 的边界坐标；太短的碎边不显示。
            result.AddRange(found.Where(c => c.Length >= 4)
                .Select(c => (IReadOnlyList<Coordinate2D>)c.Select(p => new Coordinate2D(p.X + .5, p.Y + .5)).ToArray()));
        }
        if (!TemplateModelContours.IsFull(mask)) result.AddRange(TemplateModelContours.FromMask(mask, _definition.Width, _definition.Height));
        return TemplateModelContours.Limit(result);
    }
    public VisionTemplateDefinition Definition => VisionTemplateStore.CopyDefinition(_definition);
    public string ModelIdentity { get; }
    internal sealed class ModelData
    {
        internal byte[] Pixels = Array.Empty<byte>(), Mask = Array.Empty<byte>();
        internal (int Kernel, double MinimumAngle, double MaximumAngle, double MinimumScale, double MaximumScale) Settings;
    }
    internal static ModelData Decode(VisionTemplateSnapshot snapshot)
    {
        using var stream = new MemoryStream(snapshot.Read(OpenCvTemplateModelFactory.ModelFile)); using var reader = new BinaryReader(stream);
        var d = snapshot.Manifest.Definition;
        if (reader.ReadInt32() != 1 || reader.ReadInt32() != d.Width || reader.ReadInt32() != d.Height) throw new InvalidDataException("OpenCV模板尺寸或格式无效。");
        int kernel = reader.ReadInt32(); double lo = reader.ReadDouble(), hi = reader.ReadDouble(), s0 = reader.ReadDouble(), s1 = reader.ReadDouble();
        var settings = OpenCvTemplateModelBuilder.Parse(snapshot.Manifest.BuildSettings);
        if ((kernel, lo, hi, s0, s1) != settings) throw new InvalidDataException("制作参数与模型文件不一致。");
        int area = checked(d.Width * d.Height); var pixels = reader.ReadBytes(area); var mask = reader.ReadBytes(area);
        if (pixels.Length != area || mask.Length != area || stream.Position != stream.Length || !mask.Any(b => b != 0) || mask.Any(b => b != 0 && b != 255)) throw new InvalidDataException("模板像素或掩码无效。");
        return new ModelData { Pixels = pixels, Mask = mask, Settings = settings };
    }
    public TemplatePoseResult Match(ImageFrame frame, PixelBounds searchBounds, TemplatePoseOptions options, RegionGeometry? region = null, CancellationToken token = default)
    {
        VisionImage.RequireGray8(frame.Image, "模板匹配");
        if (!searchBounds.Fits(frame.Image)) throw new ArgumentException("匹配范围越界。");
        if ((long)frame.Image.Info.Width * frame.Image.Info.Height > 16777216) throw new ArgumentException("匹配图像超过像素预算。");
        InspectionMask.Validate(region, frame.Image);
        // 模板必须整体落在区域内：先把搜索矩形收缩到区域外接框（工作量预算也按收缩后计算），区域窗口只建一次供所有角度/缩放候选共用。
        var narrowed = RegionMatchMinimum.Narrow(searchBounds, region);
        var (angles, scales) = OpenCvTemplateSearch.Check(_definition, _settings, narrowed ?? searchBounds, options, _pose);
        if (narrowed is not { } effective) return new TemplatePoseResult(frame.FrameId, ModelIdentity, 0, null, _reference, _contours);
        searchBounds = effective;
        using var window = RegionWindow.Create(region, frame, searchBounds, token);
        token.ThrowIfCancellationRequested();
        if (_candidates.Count + angles.Length * scales.Length > 512) ClearCandidates();
        // 借用的原图只读：平滑写进独立的Mat，不能原地改写共享图像。
        using var borrowed = CvPixels.Gray(frame.Image);
        using var blurred = _settings.Kernel > 1 ? new Mat() : null;
        if (blurred != null) Cv2.GaussianBlur(borrowed, blurred, new Size(_settings.Kernel, _settings.Kernel), 0);
        var gray = blurred ?? borrowed;
        using var search = new Mat(gray, new Rect(searchBounds.X, searchBounds.Y, searchBounds.Width, searchBounds.Height));
        double best = -1; TemplatePoseTransform? transform = null;
        foreach (double angle in angles) foreach (double scale in scales)
        {
            token.ThrowIfCancellationRequested(); var size = SizeFor(angle, scale);
            if (size.Width > searchBounds.Width || size.Height > searchBounds.Height) continue;
            if (!_candidates.TryGetValue((angle, scale), out var candidate))
            {
                if (_candidates.Count >= 512 || _candidateBytes + 2L * size.Width * size.Height > 64L * 1024 * 1024) ClearCandidates();
                using var matrix = new Mat(2, 3, MatType.CV_64FC1);
                double a = scale * Math.Cos(angle), b = -scale * Math.Sin(angle);
                matrix.Set(0, 0, a); matrix.Set(0, 1, b); matrix.Set(0, 2, (size.Width - 1) / 2d - a * (_gray.Cols - 1) / 2d - b * (_gray.Rows - 1) / 2d);
                matrix.Set(1, 0, -b); matrix.Set(1, 1, a); matrix.Set(1, 2, (size.Height - 1) / 2d + b * (_gray.Cols - 1) / 2d - a * (_gray.Rows - 1) / 2d);
                var image = new Mat(); var mask = new Mat();
                try { Cv2.WarpAffine(_gray, image, matrix, size, InterpolationFlags.Linear, BorderTypes.Replicate);
                    Cv2.WarpAffine(_mask, mask, matrix, size, InterpolationFlags.Nearest, BorderTypes.Constant, Scalar.All(0));
                    candidate = (image, mask); _candidates.Add((angle, scale), candidate); _candidateBytes += 2L * size.Width * size.Height; }
                catch { image.Dispose(); mask.Dispose(); throw; }
            }
            int area = Cv2.CountNonZero(candidate.Mask); if (area == 0) continue;
            using var scores = new Mat(); Cv2.MatchTemplate(search, candidate.Image, scores, TemplateMatchModes.SqDiff, candidate.Mask);
            if (!RegionMatchMinimum.Find(scores, window, size.Width, size.Height, candidate.Mask, token, out var minimum, out var location)) continue;
            if (double.IsNaN(minimum) || double.IsInfinity(minimum)) throw new InvalidOperationException("模板匹配分数非有限值。");
            double score = Math.Max(0, Math.Min(1, 1 - minimum / (65025d * area)));
            if (score > best) { best = score; transform = new TemplatePoseTransform(_gray.Cols, _gray.Rows,
                new PointD(searchBounds.X + location.X + size.Width / 2d, searchBounds.Y + location.Y + size.Height / 2d), angle, scale); }
        }
        token.ThrowIfCancellationRequested();
        return new TemplatePoseResult(frame.FrameId, ModelIdentity, Math.Max(0, best), best >= options.MinimumScore ? transform : null, _reference, _contours);
    }
    private Size SizeFor(double angle, double scale) => new Size(
        Math.Max(1, (int)Math.Ceiling(scale * (Math.Abs(Math.Cos(angle)) * _gray.Cols + Math.Abs(Math.Sin(angle)) * _gray.Rows) - 1e-10)),
        Math.Max(1, (int)Math.Ceiling(scale * (Math.Abs(Math.Sin(angle)) * _gray.Cols + Math.Abs(Math.Cos(angle)) * _gray.Rows) - 1e-10)));
    private void ClearCandidates() { foreach (var c in _candidates.Values) { c.Image.Dispose(); c.Mask.Dispose(); } _candidates.Clear(); _candidateBytes = 0; }
    public void Dispose() { ClearCandidates(); _gray.Dispose(); _mask.Dispose(); }
}

internal static class OpenCvTemplateSearch
{
    internal static (double[] Angles, double[] Scales) Sample(TemplatePoseOptions options)
    {
        var angles = Axis(options.MinimumAngleRadians, options.MaximumAngleRadians, options.AngleStepRadians)
            .Select(a => Math.Atan2(Math.Sin(a), Math.Cos(a))).Distinct().ToArray();
        var scales = Axis(options.MinimumScale, options.MaximumScale, options.ScaleStep);
        if ((long)angles.Length * scales.Length > 4096)
            throw new ArgumentException("OpenCV范围采样超过4096组，请缩小搜索范围或增大采样步长。");
        return (angles, scales);
    }
    private static double[] Axis(double minimum, double maximum, double step)
    {
        double segments = Math.Ceiling((maximum - minimum) / step - 1e-10);
        if (segments > 4095) throw new ArgumentException("OpenCV单轴采样超过4096项，请缩小搜索范围或增大采样步长。");
        int count = Math.Max(0, (int)segments);
        var values = new double[count + 1];
        for (int i = 0; i < count; i++) values[i] = minimum + i * step;
        values[count] = maximum;
        return values;
    }
    internal static (double[] Angles, double[] Scales) Check(VisionTemplateDefinition definition,
        (int Kernel, double MinimumAngle, double MaximumAngle, double MinimumScale, double MaximumScale) settings,
        PixelBounds bounds, TemplatePoseOptions options, bool pose)
    {
        if (!pose && (options.MinimumAngleRadians != options.MaximumAngleRadians || options.MinimumScale != options.MaximumScale)) throw new ArgumentException("平移模型只能使用一个固定姿态，搜索区间的上下限须相同。");
        foreach (var interval in options.AngleIntervals())
            if (interval.Minimum < settings.MinimumAngle - 1e-10 || interval.Maximum > settings.MaximumAngle + 1e-10)
                throw new ArgumentException("搜索角度超出模型制作范围。");
        if (options.MinimumScale < settings.MinimumScale - 1e-10 || options.MaximumScale > settings.MaximumScale + 1e-10)
            throw new ArgumentException("搜索尺度超出模型制作范围。");
        var (angles, scales) = Sample(options);
        long work = 0;
        foreach (double angle in angles) foreach (double scale in scales)
        {
            int width = Math.Max(1, (int)Math.Ceiling(scale * (Math.Abs(Math.Cos(angle)) * definition.Width + Math.Abs(Math.Sin(angle)) * definition.Height) - 1e-10));
            int height = Math.Max(1, (int)Math.Ceiling(scale * (Math.Abs(Math.Sin(angle)) * definition.Width + Math.Abs(Math.Cos(angle)) * definition.Height) - 1e-10));
            if (width > bounds.Width || height > bounds.Height) continue;
            long cost = (long)(bounds.Width - width + 1) * (bounds.Height - height + 1) * width * height;
            work = checked(work + cost);
        }
        if (work > options.MaximumWork) throw new InvalidOperationException($"模板比较预算超限：预计 {work:N0}，上限 {options.MaximumWork:N0}；搜索 {bounds.Width}×{bounds.Height}，模板 {definition.Width}×{definition.Height}。请缩小搜索ROI、角度/尺度范围或增大采样步长，大范围搜索请改用“形状匹配（梯度方向·金字塔）”或“灰度NCC（金字塔）”；模型自检可选择制作区域。");
        return (angles, scales);
    }
}
