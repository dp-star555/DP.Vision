using System;
using System.Linq;
using System.Threading;
using DP.Vision.Algorithms;

namespace DP.Vision.Tools;

/// <summary>
/// 直线卡尺：采样间隔为 1px 时调用可替换的直线卡尺算子（<see cref="ICaliperMeasurer"/>，任意引擎）；
/// 其它间隔使用同一规则的托管采样（双线性、垂直方向求平均、中心差分、抛物线插值、间距抑制）。
/// </summary>
public static class VisionLineCaliper
{
    /// <summary>测量直线卡尺。</summary>
    /// <param name="frame">Gray8 输入帧。</param><param name="options">采样带。</param><param name="scanStep">沿起点→终点的剖面采样间隔 0.1..10。</param>
    /// <param name="measurer">1px 采样间隔时使用的直线卡尺算子；为空时始终用托管采样。</param><param name="token">取消。</param>
    /// <returns>卡尺证据。</returns>
    public static VisionCaliperMeasurement Measure(ImageFrame frame, CaliperOptions options, double scanStep, Func<CaliperOptions, CaliperResult>? measurer,
        CancellationToken token = default)
    {
        if (frame == null) throw new ArgumentNullException(nameof(frame));
        if (options == null) throw new ArgumentNullException(nameof(options));
        if (!CaliperProfile.IsFinite(scanStep) || scanStep < .1 || scanStep > 10) throw new ArgumentException("采样间隔须为 0.1..10 像素。");
        if (measurer != null && Math.Abs(scanStep - 1) < 1e-12) return VisionCaliperMeasurement.FromLine(measurer(options));
        using var sampler = new GraySampler(frame);
        double dx = options.End.X - options.Start.X, dy = options.End.Y - options.Start.Y, length = Math.Sqrt(dx * dx + dy * dy);
        dx /= length; dy /= length;
        double half = options.HalfWidth * options.BandSampleStep;
        foreach (var p in new[] { options.Start, options.End })
            foreach (int sign in new[] { -1, 1 })
                if (!sampler.Inside(new PointD(p.X - dy * half * sign, p.Y + dx * half * sign)))
                    throw new ArgumentException("Caliper band extends outside sampleable pixel centers.");
        int count = (int)Math.Ceiling(length / scanStep) + 1; double step = length / (count - 1);
        var profile = new double[count];
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            for (int b = -options.HalfWidth; b <= options.HalfWidth; b++)
                profile[i] += sampler.Sample(options.Start.X + dx * i * step - dy * b * options.BandSampleStep, options.Start.Y + dy * i * step + dx * b * options.BandSampleStep);
            profile[i] /= options.HalfWidth * 2 + 1;
        }

        var edges = CaliperProfile.FindEdges(profile, step, options.MinimumGradient, options.Polarity, options.MinimumSeparation, token)
            .Select(e => new VisionCaliperEdge(new PointD(options.Start.X + dx * e.Distance, options.Start.Y + dy * e.Distance), e.Distance, e.Gradient, null))
            .ToArray();
        return VisionCaliperMeasurement.FromLineProfile(frame.FrameId, options.Start, options.End, step, profile, Array.AsReadOnly(edges));
    }
}
