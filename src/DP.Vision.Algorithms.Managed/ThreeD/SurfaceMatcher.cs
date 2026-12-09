using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace DP.Vision.Algorithms;

/// <summary>
/// 托管表面匹配（<c>managed.3d-surface-match</c>），点对特征（PPF，Drost 2010）：
/// 模型与场景按采样距离体素抽稀（每格取离格心最近的点，保留其法向）；模型全部点对的特征（距离、两法向与连线夹角、法向夹角）量化后建哈希表；
/// 场景每隔几个采样点取参考点，与直径内的场景点组成点对查表，按（模型点, 绕法向转角）投票，峰值给出候选位姿；
/// 候选位姿按平移（直径/10）与旋转（12°）聚类累加票数，取前若干类用 ICP（点到面）精修，按表面对应比例打分，去重后输出。
/// 量化与投票全部是整数，参考点并行、候选按参考点顺序合并，结果与线程数无关。
/// </summary>
public sealed class SurfaceMatcher : ISurfaceMatcher
{
    /// <summary>实现 Id。</summary>
    public const string ImplementationId = "managed.3d-surface-match";
    private const int AngleBins = 30;
    private const double AngleStep = 2 * Math.PI / AngleBins;
    private const int MaxModelPoints = 4000;
    private static readonly ConditionalWeakTable<SurfaceModel, PpfTable> Tables = new();

    /// <inheritdoc/>
    public SurfaceModel CreateModel(VisionPointCloud model, SurfaceModelOptions? options = null, CancellationToken token = default)
    {
        if (model == null) throw new ArgumentNullException(nameof(model));
        options ??= new SurfaceModelOptions();
        options.Validate();
        model = WithoutWildPoints(model);
        var bounds = model.GetBounds() ?? throw AlgorithmStatusException.InsufficientEvidence("too-few-points", "模型点云没有有效点。");
        double dx = bounds.Max.X - bounds.Min.X, dy = bounds.Max.Y - bounds.Min.Y, dz = bounds.Max.Z - bounds.Min.Z;
        double diameter = Math.Sqrt(dx * dx + dy * dy + dz * dz);
        if (!(diameter > 0)) throw AlgorithmStatusException.InsufficientEvidence("degenerate", "模型点全部重合。");
        double step = diameter * options.SamplingRatio;
        // 没有法向时先按 1/3 采样距离抽稀再估计并统一朝外（背离包围盒中心）：与单视角扫描里朝向传感器的可见面法向一致。
        // 先抽稀：百万点的模型不必逐点估法向（12 近邻在 1/3 采样距离的点上已经足够平滑），耗时与内存只随表面积增长。
        var center = new Point3D((bounds.Min.X + bounds.Max.X) / 2, (bounds.Min.Y + bounds.Max.Y) / 2, (bounds.Min.Z + bounds.Max.Z) / 2);
        var (positions, normals) = WithNormals(model, step / 3, center, token);
        var (p, n) = Sample(positions, normals, step);
        if (p.Length / 3 < 10) throw AlgorithmStatusException.InsufficientEvidence("too-few-points", $"抽稀后模型只有 {p.Length / 3} 个带法向的点，请减小采样比例。");
        if (p.Length / 3 > MaxModelPoints) throw new ArgumentOutOfRangeException(nameof(options), $"抽稀后模型有 {p.Length / 3} 点（上限 {MaxModelPoints}），请加大采样比例。");
        return new SurfaceModel(VisionPointCloud.Adopt(p, normals: n!, unit: model.Unit), step, diameter);
    }

    /// <summary>
    /// 去掉离谱点：每轴取有效点（最多等距 2 万点）的 0.1% 与 99.9% 分位，向外各放宽一个分位跨度，之外的点丢弃。
    /// 模型直径决定采样距离，一个 1e30 的坏点会让直径变成 1e30、整个模型抽稀成几个点；正常模型的点都在放宽后的范围内，原样返回。
    /// </summary>
    private static VisionPointCloud WithoutWildPoints(VisionPointCloud cloud)
    {
        var xyz = cloud.ToPositionArray(); var valid = new List<int>(cloud.Count);
        for (int i = 0; i < cloud.Count; i++) { float x = xyz[i * 3], y = xyz[i * 3 + 1], z = xyz[i * 3 + 2]; if (x - x == 0 && y - y == 0 && z - z == 0) valid.Add(i); }
        if (valid.Count < 10) return cloud;
        var lo = new double[3]; var hi = new double[3];
        int m = Math.Min(valid.Count, 20_000); var v = new float[m];
        for (int axis = 0; axis < 3; axis++)
        {
            for (int k = 0; k < m; k++) v[k] = xyz[valid[(int)((long)k * valid.Count / m)] * 3 + axis];
            Array.Sort(v);
            double a = v[(int)(m * .001)], b = v[Math.Min(m - 1, (int)(m * .999))], span = b - a;
            lo[axis] = a - span; hi[axis] = b + span;
        }
        var keep = new List<int>(valid.Count);
        foreach (int i in valid)
            if (xyz[i * 3] >= lo[0] && xyz[i * 3] <= hi[0] && xyz[i * 3 + 1] >= lo[1] && xyz[i * 3 + 1] <= hi[1] && xyz[i * 3 + 2] >= lo[2] && xyz[i * 3 + 2] <= hi[2]) keep.Add(i);
        return keep.Count == valid.Count ? cloud : cloud.Select(keep);
    }

    /// <summary>
    /// 带法向的点：自带法向的直接用；有序点云按图像邻域估计（快，且保留扫描结构）；无序点云先按 <paramref name="thin"/> 抽稀再按 k 近邻估计。
    /// <paramref name="outward"/> 给出时法向统一背离该点（模型）；否则朝向原点一侧的传感器（场景）。
    /// </summary>
    private static (float[] Positions, float[] Normals) WithNormals(VisionPointCloud cloud, double thin, Point3D? outward, CancellationToken token)
    {
        if (cloud.HasNormals) return (cloud.ToPositionArray(), cloud.ToNormalArray()!);
        VisionPointCloud source = cloud; var options = new NormalEstimationOptions();
        if (outward is { } c) { options.Viewpoint = c; options.UseImageNeighbors = false; }
        if (!cloud.IsOrganized || outward != null)
        {
            var (thinned, _) = Sample(cloud.ToPositionArray(), null, thin);
            source = VisionPointCloud.Adopt(thinned, unit: cloud.Unit);
        }
        var normals = NormalEstimator.For(source, options, token, out _, out _);
        if (outward != null) for (int i = 0; i < normals.Length; i++) normals[i] = -normals[i];
        return (source.ToPositionArray(), normals);
    }

    /// <summary>
    /// 体素抽稀：每格取离格内质心最近的有效点（给了法向时须有有效法向），按格键顺序输出。
    /// 离中位数超过 10¹⁵ 格的点（传感器给出的离谱值）无法编号，当作无效点丢弃，不影响其余点。
    /// </summary>
    internal static (float[] Positions, float[]? Normals) Sample(float[] xyz, float[]? normals, double step)
    {
        int count = xyz.Length / 3;
        var valid = new List<int>(count);
        for (int i = 0; i < count; i++)
        {
            float x = xyz[i * 3], y = xyz[i * 3 + 1], z = xyz[i * 3 + 2];
            if (x - x != 0 || y - y != 0 || z - z != 0) continue;
            if (normals != null) { float a = normals[i * 3], b = normals[i * 3 + 1], c = normals[i * 3 + 2]; if (a - a != 0 || b - b != 0 || c - c != 0) continue; }
            valid.Add(i);
        }
        // 先按中位数剔除无法编号的离谱点，再以剩余点的最小坐标为格原点（与正常数据下的旧网格完全一致：网格相位会影响抽到哪些点）。
        double mx = Median(xyz, valid, 0), my = Median(xyz, valid, 1), mz = Median(xyz, valid, 2);
        const double MaxKey = 1e15;
        int kept = 0;
        double ox = double.MaxValue, oy = double.MaxValue, oz = double.MaxValue;
        for (int k = 0; k < valid.Count; k++)
        {
            int i = valid[k]; float x = xyz[i * 3], y = xyz[i * 3 + 1], z = xyz[i * 3 + 2];
            if (!(Math.Abs(x - mx) / step < MaxKey && Math.Abs(y - my) / step < MaxKey && Math.Abs(z - mz) / step < MaxKey)) continue;
            valid[kept++] = i; if (x < ox) ox = x; if (y < oy) oy = y; if (z < oz) oz = z;
        }
        valid.RemoveRange(kept, valid.Count - kept);
        var cells = new Dictionary<(long, long, long), (double Sx, double Sy, double Sz, int Count, int Best, double BestD)>();
        var keyOf = new (long, long, long)[valid.Count];
        for (int k = 0; k < kept; k++)
        {
            int i = valid[k];
            var key = ((long)Math.Floor((xyz[i * 3] - ox) / step), (long)Math.Floor((xyz[i * 3 + 1] - oy) / step), (long)Math.Floor((xyz[i * 3 + 2] - oz) / step));
            keyOf[k] = key;
            cells.TryGetValue(key, out var cell);
            cells[key] = (cell.Sx + xyz[i * 3], cell.Sy + xyz[i * 3 + 1], cell.Sz + xyz[i * 3 + 2], cell.Count + 1, -1, double.MaxValue);
        }
        for (int k = 0; k < kept; k++)
        {
            int i = valid[k]; var cell = cells[keyOf[k]];
            double cx = cell.Sx / cell.Count - xyz[i * 3], cy = cell.Sy / cell.Count - xyz[i * 3 + 1], cz = cell.Sz / cell.Count - xyz[i * 3 + 2], d = cx * cx + cy * cy + cz * cz;
            if (d < cell.BestD) cells[keyOf[k]] = (cell.Sx, cell.Sy, cell.Sz, cell.Count, i, d);
        }
        var keys = new List<(long, long, long)>(cells.Keys);
        keys.Sort();
        var p = new float[keys.Count * 3]; var n = normals == null ? null : new float[keys.Count * 3];
        for (int k = 0; k < keys.Count; k++)
        {
            int i = cells[keys[k]].Best;
            Array.Copy(xyz, i * 3, p, k * 3, 3); if (n != null) Array.Copy(normals!, i * 3, n, k * 3, 3);
        }
        return (p, n);
    }

    /// <summary>有效点某一轴坐标的中位数（最多等距取 2 万点）；没有点时为 0。</summary>
    private static double Median(float[] xyz, List<int> valid, int axis)
    {
        if (valid.Count == 0) return 0;
        int m = Math.Min(valid.Count, 20_000); var v = new float[m];
        for (int k = 0; k < m; k++) v[k] = xyz[valid[(int)((long)k * valid.Count / m)] * 3 + axis];
        Array.Sort(v);
        return v[m / 2];
    }

    /// <inheritdoc/>
    public SurfaceMatchResult Find(SurfaceModel model, VisionPointCloud scene, SurfaceMatchOptions? options = null, CancellationToken token = default)
    {
        if (model == null) throw new ArgumentNullException(nameof(model));
        if (scene == null) throw new ArgumentNullException(nameof(scene));
        options ??= new SurfaceMatchOptions();
        options.Validate();
        var table = Tables.GetValue(model, m => new PpfTable(m));
        double step = model.SamplingDistance;
        // 场景同样先抽稀到 1/3 采样距离再估法向（有序点云按图像邻域在原分辨率估计）；这一层也正是精修用的密场景。
        var (scenePositions, sceneNormals) = WithNormals(scene, step / 3, null, token);
        var (sp, snN) = Sample(scenePositions, sceneNormals, step); var sn = snN!;
        int ns = sp.Length / 3;
        if (ns < 10) return new SurfaceMatchResult(Array.Empty<SurfaceMatch>(), ns);
        var sceneIndex = new PointCloudIndex(sp, null, token);
        var refs = new List<int>(); for (int i = 0; i < ns; i += options.ReferenceStep) refs.Add(i);
        // 每个参考点：直径内的场景点组成点对查表投票，取峰值（及不低于峰值 90% 的次峰）作候选。
        var candidates = new List<Candidate>[refs.Count];
        int chunks = Math.Max(1, Math.Min(256, refs.Count / 8));
        Parallel.For(0, chunks, VisionParallel.Options(token), chunk =>
        {
            var votes = new int[table.Count * AngleBins]; var near = new List<int>();
            for (int r = (int)((long)refs.Count * chunk / chunks), end = (int)((long)refs.Count * (chunk + 1) / chunks); r < end; r++)
            {
                int s = refs[r];
                var ps = new Vec(sp[s * 3], sp[s * 3 + 1], sp[s * 3 + 2]); var nsr = new Vec(sn[s * 3], sn[s * 3 + 1], sn[s * 3 + 2]);
                var rs = Align(nsr);
                sceneIndex.Radius(ps.X, ps.Y, ps.Z, model.Diameter, near);
                Array.Clear(votes, 0, votes.Length);
                int top = 0;
                foreach (int j in near)
                {
                    if (j == s) continue;
                    var pj = new Vec(sp[j * 3], sp[j * 3 + 1], sp[j * 3 + 2]); var nj = new Vec(sn[j * 3], sn[j * 3 + 1], sn[j * 3 + 2]);
                    long key = table.Key(ps, nsr, pj, nj);
                    if (key < 0 || !table.Range(key, out int from, out int to)) continue;
                    // 角度以“格”为单位：α = αm − αs，落到 [0, 30)。
                    float alphaS = (float)ToBins(AlphaOf(rs, pj - ps));
                    var entries = table.Entries;
                    for (int e = from; e < to; e++)
                    {
                        float d = entries[e].Alpha - alphaS;
                        if (d < 0) d += AngleBins;
                        int bin = (int)d; if (bin >= AngleBins) bin = 0;
                        int at = entries[e].First * AngleBins + bin;
                        if (++votes[at] > top) top = votes[at];
                    }
                }
                var list = new List<Candidate>();
                if (top >= 3)
                {
                    int limit = (int)Math.Ceiling(top * .9);
                    for (int at = 0; at < votes.Length && list.Count < 3; at++)
                        if (votes[at] >= limit) list.Add(new Candidate(table.PoseFor(at / AngleBins, (at % AngleBins + .5) * AngleStep, ps, rs), votes[at]));
                }
                candidates[r] = list;
            }
        });
        var all = new List<Candidate>();
        foreach (var list in candidates) all.AddRange(list);
        var clusters = ClusterPoses(all, model.Diameter / 10, 12);
        // 精修与打分。
        var sceneSampled = VisionPointCloud.Adopt(sp, normals: sn, unit: scene.Unit);
        double scoreDistance = options.ScoreDistance > 0 ? options.ScoreDistance : step;
        double cosLimit = Math.Cos(options.ScoreNormalAngle * Math.PI / 180);
        var modelPts = model.Sampled.ToPositionArray(); var modelNormals = model.Sampled.ToNormalArray()!;
        var modelSrc = new double[modelPts.Length]; for (int i = 0; i < modelPts.Length; i++) modelSrc[i] = modelPts[i];
        // 精修用更密的场景（采样距离的 1/3）：点到面两轮后再做点到点，单视角时平面内的转角靠边界点约束，密的目标让点到点的采样偏差小到可以忽略。
        PointCloudIndex? fineIndex = null; float[]? fineNormals = null;
        if (options.Refine)
        {
            var (fp, fn) = Sample(scenePositions, sceneNormals, step / 3);
            fineIndex = new PointCloudIndex(fp, null, token); fineNormals = fn;
        }
        // 点到面两轮只用法向相符的对应：模型背面、被遮挡的侧面在单视角场景里没有真实对应。
        // 最后的点到点不检查法向：场景边缘处估出的法向不可靠，而平面内的转角恰恰靠边缘点约束。
        double refineCos = Math.Cos(Math.Max(options.ScoreNormalAngle, 45) * Math.PI / 180);
        // 预评分：票数多的聚类常集中在大平面上（对称、易混），先按未精修得分挑出最像的，再精修。
        int preCount = Math.Min(clusters.Count, Math.Max(200, options.MaxMatches * 40));
        var pre = new double[preCount];
        double preDistance = Math.Max(scoreDistance, step * 1.5);
        Parallel.For(0, preCount, VisionParallel.Options(token), c => pre[c] = Score(clusters[c].Pose, modelPts, modelNormals, sceneIndex, sn, preDistance, cosLimit));
        var order = new int[preCount]; for (int i = 0; i < preCount; i++) order[i] = i;
        Array.Sort(order, (a, b) => pre[a] != pre[b] ? pre[b].CompareTo(pre[a]) : a.CompareTo(b));
        int tryCount = Math.Min(preCount, Math.Max(10, options.MaxMatches * 5));
        var scored = new SurfaceMatch[tryCount];
        Parallel.For(0, tryCount, VisionParallel.Options(token), k =>
        {
            int c = order[k];
            var pose = clusters[c].Pose; double rms = double.NaN;
            if (options.Refine)
            {
                try
                {
                    foreach (double factor in new[] { 3.0, 1.5 })
                    {
                        var reg = PointCloudRegistrar.Run(modelSrc, fineIndex!, fineNormals, new RegistrationOptions { InitialPose = pose, MaxCorrespondenceDistance = step * factor, MaxIterations = 30 }, token, modelNormals, refineCos);
                        pose = reg.Pose; rms = reg.Rms;
                    }
                    var fine = PointCloudRegistrar.Run(modelSrc, fineIndex!, fineNormals, new RegistrationOptions { InitialPose = pose, MaxCorrespondenceDistance = step, MaxIterations = 200, Metric = ERegistrationMetric.PointToPoint }, token);
                    pose = fine.Pose; rms = fine.Rms;
                }
                catch (AlgorithmStatusException) { }
            }
            scored[k] = new SurfaceMatch(pose, Score(pose, modelPts, modelNormals, sceneIndex, sn, scoreDistance, cosLimit), clusters[c].Votes, rms);
        });
        Array.Sort(scored, (a, b) => b.Score != a.Score ? b.Score.CompareTo(a.Score) : b.Votes.CompareTo(a.Votes));
        // 去重：按得分依次接受，已接受实例覆盖的场景点不再给后面的候选计分（共用表面的“影子”匹配得分随之下降）。
        var accepted = new List<SurfaceMatch>();
        var claimed = new bool[ns]; var nearby = new List<int>();
        foreach (var m in scored)
        {
            if (accepted.Count >= options.MaxMatches) break;
            if (m.Score < options.MinScore) break;
            double score = accepted.Count == 0 ? m.Score : Score(m.Pose, modelPts, modelNormals, sceneIndex, sn, scoreDistance, cosLimit, claimed);
            if (score < options.MinScore) continue;
            accepted.Add(new SurfaceMatch(m.Pose, score, m.Votes, m.Rms));
            for (int i = 0; i < modelPts.Length / 3; i++)
            {
                var p = m.Pose.Apply(modelPts[i * 3], modelPts[i * 3 + 1], modelPts[i * 3 + 2]);
                sceneIndex.Radius(p.X, p.Y, p.Z, scoreDistance, nearby);
                foreach (int j in nearby) claimed[j] = true;
            }
        }
        accepted.Sort((a, b) => b.Score.CompareTo(a.Score));
        return new SurfaceMatchResult(accepted, ns);
    }

    /// <summary>得分：变换后的模型点在场景采样点中有距离、法向都相符的最近点的比例。</summary>
    internal static double Score(Pose3D pose, float[] modelPts, float[] modelNormals, PointCloudIndex scene, float[] sceneNormals, double distance, double cosLimit, bool[]? claimed = null)
    {
        int n = modelPts.Length / 3, hit = 0; var rank = new int[1]; var d2 = new double[1]; var sp = scene.Ids;
        for (int i = 0; i < n; i++)
        {
            var p = pose.Apply(modelPts[i * 3], modelPts[i * 3 + 1], modelPts[i * 3 + 2]);
            if (scene.KNearestRanks(p.X, p.Y, p.Z, 1, rank, d2, distance * distance) == 0) continue;
            var nm = pose.Rotate(new Point3D(modelNormals[i * 3], modelNormals[i * 3 + 1], modelNormals[i * 3 + 2]));
            int o = sp[rank[0]] * 3;
            if (claimed != null && claimed[sp[rank[0]]]) continue;
            // 模型法向朝外、场景法向朝传感器，可见面上二者同向；反向（例如底面贴到地面上）不算。
            if (nm.X * sceneNormals[o] + nm.Y * sceneNormals[o + 1] + nm.Z * sceneNormals[o + 2] >= cosLimit) hit++;
        }
        return (double)hit / n;
    }

    /// <summary>弧度 → [0, 30) 格。</summary>
    private static double ToBins(double alpha)
    {
        double b = (alpha + Math.PI) / AngleStep;
        return b >= AngleBins ? b - AngleBins : b < 0 ? b + AngleBins : b;
    }

    /// <summary>
    /// 候选位姿聚类：按票数降序贪心，与已有类代表的平移差 ≤ dt 且旋转差 ≤ dr 度即并入；
    /// 类位姿 = 成员按票数加权平均（平移算术平均，旋转四元数同向后平均再单位化）。
    /// </summary>
    internal static List<Candidate> ClusterPoses(List<Candidate> all, double dt, double dr)
    {
        var order = new List<int>(); for (int i = 0; i < all.Count; i++) order.Add(i);
        order.Sort((a, b) => all[b].Votes != all[a].Votes ? all[b].Votes.CompareTo(all[a].Votes) : a.CompareTo(b));
        var q = new (double W, double X, double Y, double Z)[all.Count];
        for (int i = 0; i < all.Count; i++) q[i] = all[i].Pose.ToQuaternion();
        // 旋转差 θ ≤ dr ⇔ |q₁·q₂| ≥ cos(dr/2)。
        double cosHalf = Math.Cos(dr * Math.PI / 360), dt2 = dt * dt;
        var heads = new List<int>(); var members = new List<List<int>>();
        foreach (int i in order)
        {
            var pi = all[i].Pose; int found = -1;
            for (int k = 0; k < heads.Count; k++)
            {
                var ph = all[heads[k]].Pose; double dx = ph.X - pi.X, dy = ph.Y - pi.Y, dz = ph.Z - pi.Z;
                if (dx * dx + dy * dy + dz * dz > dt2) continue;
                var a = q[heads[k]]; var b = q[i];
                if (Math.Abs(a.W * b.W + a.X * b.X + a.Y * b.Y + a.Z * b.Z) < cosHalf) continue;
                found = k; break;
            }
            if (found < 0) { heads.Add(i); members.Add(new List<int> { i }); }
            else members[found].Add(i);
        }
        var result = new List<Candidate>();
        for (int k = 0; k < heads.Count; k++)
        {
            var q0 = q[heads[k]]; double w = 0, x = 0, y = 0, z = 0, tx = 0, ty = 0, tz = 0; int votes = 0;
            foreach (int i in members[k])
            {
                var m = all[i]; var qi = q[i]; double sign = qi.W * q0.W + qi.X * q0.X + qi.Y * q0.Y + qi.Z * q0.Z < 0 ? -1 : 1;
                w += sign * qi.W * m.Votes; x += sign * qi.X * m.Votes; y += sign * qi.Y * m.Votes; z += sign * qi.Z * m.Votes;
                tx += m.Pose.X * m.Votes; ty += m.Pose.Y * m.Votes; tz += m.Pose.Z * m.Votes; votes += m.Votes;
            }
            result.Add(new Candidate(Pose3D.FromQuaternion(tx / votes, ty / votes, tz / votes, w, x, y, z), votes));
        }
        result.Sort((a, b) => b.Votes.CompareTo(a.Votes));
        return result;
    }

    internal readonly struct Candidate
    {
        public Candidate(Pose3D pose, int votes) { Pose = pose; Votes = votes; }
        public Pose3D Pose { get; }
        public int Votes { get; }
    }

    internal readonly struct Vec
    {
        public Vec(double x, double y, double z) { X = x; Y = y; Z = z; }
        public readonly double X, Y, Z;
        public static Vec operator -(Vec a, Vec b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public double Dot(Vec b) => X * b.X + Y * b.Y + Z * b.Z;
        public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);
    }

    /// <summary>把法向 n 转到 +X 的旋转（行优先 3×3）。</summary>
    internal static double[] Align(Vec n)
    {
        double l = n.Length; double nx = n.X / l, ny = n.Y / l, nz = n.Z / l;
        // 轴 = n × x = (0, nz, −ny)，角 = acos(nx)。
        double s = Math.Sqrt(ny * ny + nz * nz);
        if (s < 1e-12) return nx > 0 ? new double[] { 1, 0, 0, 0, 1, 0, 0, 0, 1 } : new double[] { -1, 0, 0, 0, 1, 0, 0, 0, -1 };
        double ax = 0, ay = nz / s, az = -ny / s, c = nx, sn = s, t = 1 - c;
        return new[]
        {
            t * ax * ax + c, t * ax * ay - sn * az, t * ax * az + sn * ay,
            t * ax * ay + sn * az, t * ay * ay + c, t * ay * az - sn * ax,
            t * ax * az - sn * ay, t * ay * az + sn * ax, t * az * az + c
        };
    }

    /// <summary>点对第二点（相对参考点）经对齐旋转后绕 X 轴转到 XY 半平面（Y ≥ 0）所需角度。</summary>
    internal static double AlphaOf(double[] r, Vec d)
    {
        double y = r[3] * d.X + r[4] * d.Y + r[5] * d.Z, z = r[6] * d.X + r[7] * d.Y + r[8] * d.Z;
        return Math.Atan2(-z, y);
    }

    internal readonly struct Entry
    {
        public Entry(int first, float alpha) { First = first; Alpha = alpha; }
        public readonly int First; public readonly float Alpha;
    }

    /// <summary>模型点对哈希表。</summary>
    private sealed class PpfTable
    {
        private readonly double _step;
        private readonly Dictionary<long, (int From, int To)> _ranges = new();
        private readonly float[] _p, _n; private readonly double[][] _align;
        public readonly Entry[] Entries;
        public int Count { get; }

        public PpfTable(SurfaceModel model)
        {
            _step = model.SamplingDistance; _p = model.Sampled.ToPositionArray(); _n = model.Sampled.ToNormalArray()!;
            int n = Count = _p.Length / 3;
            _align = new double[n][];
            for (int i = 0; i < n; i++) _align[i] = Align(new Vec(_n[i * 3], _n[i * 3 + 1], _n[i * 3 + 2]));
            var keys = new long[(long)n * (n - 1)]; var first = new int[keys.Length]; var alpha = new float[keys.Length];
            long at = 0;
            for (int i = 0; i < n; i++)
            {
                var pi = new Vec(_p[i * 3], _p[i * 3 + 1], _p[i * 3 + 2]); var ni = new Vec(_n[i * 3], _n[i * 3 + 1], _n[i * 3 + 2]);
                for (int j = 0; j < n; j++)
                {
                    if (i == j) continue;
                    var pj = new Vec(_p[j * 3], _p[j * 3 + 1], _p[j * 3 + 2]); var nj = new Vec(_n[j * 3], _n[j * 3 + 1], _n[j * 3 + 2]);
                    long key = Key(pi, ni, pj, nj);
                    if (key < 0) continue;
                    keys[at] = key; first[at] = i; alpha[at] = (float)ToBins(AlphaOf(_align[i], pj - pi)); at++;
                }
            }
            Array.Resize(ref keys, (int)at); Array.Resize(ref first, (int)at); Array.Resize(ref alpha, (int)at);
            var order = new int[at]; for (int k = 0; k < at; k++) order[k] = k;
            Array.Sort(keys, order);
            Entries = new Entry[at];
            for (int k = 0; k < at; k++) Entries[k] = new Entry(first[order[k]], alpha[order[k]]);
            for (int k = 0; k < at;)
            {
                int e = k + 1; while (e < at && keys[e] == keys[k]) e++;
                _ranges[keys[k]] = (k, e); k = e;
            }
            // 共面点对（两法向平行且都垂直于连线）在平面多的工件上占绝大多数，同一个键下成千上万条、几乎不含位置信息，
            // 却让投票量暴涨上千倍。超过平均长度 8 倍的键不参与投票（棱边、曲面、跨面点对足够定位）。
            double mean = _ranges.Count == 0 ? 0 : (double)at / _ranges.Count;
            var crowded = new List<long>();
            foreach (var pair in _ranges) if (pair.Value.To - pair.Value.From > Math.Max(64, 8 * mean)) crowded.Add(pair.Key);
            foreach (var key in crowded) _ranges.Remove(key);
            Skipped = crowded.Count;
        }

        /// <summary>因过于拥挤而不参与投票的键数。</summary>
        public int Skipped { get; }

        public bool Range(long key, out int from, out int to)
        {
            if (_ranges.TryGetValue(key, out var r)) { from = r.From; to = r.To; return true; }
            from = to = 0; return false;
        }

        /// <summary>量化点对特征：距离按采样距离分格，三个角按 12° 分格；距离为 0 返回 -1。</summary>
        public long Key(Vec p1, Vec n1, Vec p2, Vec n2)
        {
            var d = p2 - p1; double len = d.Length;
            if (len < 1e-12) return -1;
            double f2 = Angle(n1, d, len), f3 = Angle(n2, d, len), f4 = Angle(n1, n2, n2.Length);
            long a = (long)(len / _step), b = (long)(f2 / AngleStep), c = (long)(f3 / AngleStep), e = (long)(f4 / AngleStep);
            if (a >= 1L << 24) return -1;
            return ((a * 16 + b) * 16 + c) * 16 + e;
        }

        private static double Angle(Vec a, Vec b, double bl)
        {
            double cos = a.Dot(b) / (a.Length * bl);
            return Math.Acos(cos > 1 ? 1 : cos < -1 ? -1 : cos);
        }

        /// <summary>候选位姿 = T_s⁻¹ · Rx(α) · T_m。</summary>
        public Pose3D PoseFor(int i, double alpha, Vec sceneRef, double[] sceneAlign)
        {
            var rm = _align[i];
            var tm = Pose3D.FromMatrix(rm, 0, 0, 0) * Pose3D.FromTranslation(-_p[i * 3], -_p[i * 3 + 1], -_p[i * 3 + 2]);
            var ts = Pose3D.FromMatrix(sceneAlign, 0, 0, 0) * Pose3D.FromTranslation(-sceneRef.X, -sceneRef.Y, -sceneRef.Z);
            return ts.Inverse() * Pose3D.FromAxisAngle(0, 0, 0, 1, 0, 0, alpha * 180 / Math.PI) * tm;
        }
    }
}
