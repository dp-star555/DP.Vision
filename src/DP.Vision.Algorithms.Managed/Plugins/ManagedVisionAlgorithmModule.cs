using System;
using System.Threading.Tasks;

namespace DP.Vision.Algorithms;

/// <summary>已有纯 C# 算法的内置登记模块。</summary>
public sealed class ManagedVisionAlgorithmModule : IVisionAlgorithmModule
{
    /// <inheritdoc/>
    public string ExtensionId => "dp.vision.managed";
    /// <inheritdoc/>
    public void Register(IVisionAlgorithmRegistration registrations)
    {
        if (registrations == null) throw new ArgumentNullException(nameof(registrations));
        registrations.Add(new VisionAlgorithmDescriptor("managed.color", "Managed", "1", VisionAlgorithmFactory<IColorAnalyzer>.Stateless(() => new RgbColorAnalyzer())));
        registrations.Add(new VisionAlgorithmDescriptor("managed.blob-select", "Managed", "1", VisionAlgorithmFactory<IBlobSelector>.Stateless(() => new BlobSelector())));
        registrations.Add(new VisionAlgorithmDescriptor("managed.caliper", "Managed", "1", VisionAlgorithmFactory<ICaliperMeasurer>.Stateless(() => new CaliperMeasurer())));
        registrations.Add(new VisionAlgorithmDescriptor("managed.robust-line", "Managed", "1", VisionAlgorithmFactory<IRobustLineFitter>.Stateless(() => new RobustLineFitter())));
        registrations.Add(new VisionAlgorithmDescriptor("managed.robust-circle", "Managed", "1", VisionAlgorithmFactory<IRobustCircleFitter>.Stateless(() => new RobustCircleFitter())));
        registrations.Add(new VisionAlgorithmDescriptor("managed.calibration-points", "Managed", "1", VisionAlgorithmFactory<IPointCalibrator>.Stateless(() => new PointCalibrator())));
        registrations.Add(new VisionAlgorithmDescriptor("managed.geometry", "Managed", "1", VisionAlgorithmFactory<IGeometryMeasurer>.Stateless(() => new GeometryMeasurer())));
        registrations.Add(new VisionAlgorithmDescriptor(PlaneFitter.ImplementationId, "Managed", "1", VisionAlgorithmFactory<IPlaneFitter>.Stateless(() => new PlaneFitter())));
        registrations.Add(new VisionAlgorithmDescriptor(PointCloudFilter.ImplementationId, "Managed", "1", VisionAlgorithmFactory<IPointCloudFilter>.Stateless(() => new PointCloudFilter())));
        registrations.Add(new VisionAlgorithmDescriptor(HeightMeasurer.ImplementationId, "Managed", "1", VisionAlgorithmFactory<IHeightMeasurer>.Stateless(() => new HeightMeasurer())));
        registrations.Add(new VisionAlgorithmDescriptor(HeightThresholder.ImplementationId, "Managed", "1", VisionAlgorithmFactory<IHeightThresholder>.Stateless(() => new HeightThresholder())));
        registrations.Add(new VisionAlgorithmDescriptor(HeightProfiler.ImplementationId, "Managed", "1", VisionAlgorithmFactory<IHeightProfiler>.Stateless(() => new HeightProfiler())));
        registrations.Add(new VisionAlgorithmDescriptor(HeightMapFilter.ImplementationId, "Managed", "1", VisionAlgorithmFactory<IHeightMapFilter>.Stateless(() => new HeightMapFilter())));
        registrations.Add(new VisionAlgorithmDescriptor(CoplanarityMeasurer.ImplementationId, "Managed", "1", VisionAlgorithmFactory<ICoplanarityMeasurer>.Stateless(() => new CoplanarityMeasurer())));
        registrations.Add(new VisionAlgorithmDescriptor(GapFlushMeasurer.ImplementationId, "Managed", "1", VisionAlgorithmFactory<IGapFlushMeasurer>.Stateless(() => new GapFlushMeasurer())));
        registrations.Add(new VisionAlgorithmDescriptor(NormalEstimator.ImplementationId, "Managed", "1", VisionAlgorithmFactory<INormalEstimator>.Stateless(() => new NormalEstimator())));
        registrations.Add(new VisionAlgorithmDescriptor(PointCloudClusterer.ImplementationId, "Managed", "1", VisionAlgorithmFactory<IPointCloudClusterer>.Stateless(() => new PointCloudClusterer())));
        registrations.Add(new VisionAlgorithmDescriptor(PrimitiveFitter.ImplementationId, "Managed", "1", VisionAlgorithmFactory<IPrimitiveFitter>.Stateless(() => new PrimitiveFitter())));
        registrations.Add(new VisionAlgorithmDescriptor(PointCloudRegistrar.ImplementationId, "Managed", "1", VisionAlgorithmFactory<IPointCloudRegistrar>.Stateless(() => new PointCloudRegistrar())));
        registrations.Add(new VisionAlgorithmDescriptor(SurfaceMatcher.ImplementationId, "Managed", "1", VisionAlgorithmFactory<ISurfaceMatcher>.Stateless(() => new SurfaceMatcher())));
        registrations.Add(new VisionAlgorithmDescriptor(HandEyeCalibrator.ImplementationId, "Managed", "1", VisionAlgorithmFactory<IHandEyeCalibrator>.Stateless(() => new HandEyeCalibrator())));
        registrations.Add(new VisionAlgorithmDescriptor("managed.character-match", "Managed", "1", VisionAlgorithmFactory<ICharacterMatcher>.Stateless(() => new OrdinalCharacterMatcher())));
        registrations.Add(new VisionAlgorithmDescriptor("managed.text-quality", "Managed", "1", new VisionAlgorithmFactory<ITextQualityInspector>((configuration, dependencies, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (configuration.SettingsVersion != 1 || configuration.Settings.Count != 0) throw new ArgumentException("文字质量组合只接受版本1空初始化设置。");
            return Task.FromResult(new VisionAlgorithmActivation("composition:v1", EVisionAlgorithmSharing.SharedConcurrent,
                cancellation => { cancellation.ThrowIfCancellationRequested(); return Task.FromResult(new VisionAlgorithmResource(new TextQualityInspector(
                    (ICharacterSegmenter)dependencies["segmenter"], (ICharacterMatcher)dependencies["matcher"], (IGlyphComparer)dependencies["comparer"]))); }));
        }, _ => new[] { new VisionAlgorithmDependency("segmenter", typeof(ICharacterSegmenter)), new VisionAlgorithmDependency("matcher", typeof(ICharacterMatcher)), new VisionAlgorithmDependency("comparer", typeof(IGlyphComparer)) })
            .WithConfigurationPolicy(c => VisionAlgorithmConfigurationRules.ValidateVersionOne(c, Array.Empty<string>()))));
    }
}
