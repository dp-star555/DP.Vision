using System;
using System.Collections.Generic;
using System.Threading;

namespace DP.Vision;

/// <summary>把几何转换为按像素中心采样的精确Region，不依赖编辑器或UI。</summary>
public static class RegionRasterizer
{
    /// <summary>
    /// 根据原图像素中心的成员关系创建Region：矩形采用半开边界，椭圆及填充多边形包含边界。
    /// 拒绝越界形状及开放/未填充轮廓，不静默裁剪或填充。
    /// </summary>
    /// <param name = "shape">矩形、椭圆、显式填充的闭合轮廓或已有Region快照。</param>
    /// <param name = "imageWidth">原图宽度，必须大于0，单位为像素。</param>
    /// <param name = "imageHeight">原图高度，必须大于0，单位为像素。</param>
    /// <param name = "maximumWork">工作量上限：采样像素数乘轮廓顶点数，或复制的Region游程数；必须大于0。</param>
    /// <param name = "token">协作式取消标记，取消时不返回部分区域。</param>
    /// <returns>独立不可变的Region；不包含任何像素中心的微小形状可得到空Region。</returns>
    public static RegionGeometry Rasterize(
        Geometry shape,
        int imageWidth,
        int imageHeight,
        long maximumWork = 16777216,
        CancellationToken token = default
    )
    {
        if (shape == null)
        {
            throw new ArgumentNullException(nameof(shape));
        }

        if (imageWidth < 1 || imageHeight < 1 || maximumWork < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(imageWidth));
        }

        token.ThrowIfCancellationRequested();
        var bounds = shape.Bounds;
        if (bounds.X < 0 || bounds.Y < 0 || bounds.Right > imageWidth || bounds.Bottom > imageHeight)
        {
            throw new ArgumentException(
                "形状超出原图范围；如需裁去越界部分，请在转换前显式处理。",
                nameof(shape)
            );
        }

        // 游程排他右端最大为MaxDimension；最底行行号最大为MaxDimension，所以下边界可达MaxDimension+1。
        if (bounds.Right > ImageInfo.MaxDimension || bounds.Bottom > ImageInfo.MaxDimension + 1)
        {
            throw new ArgumentException("形状超出像素区域游程支持的坐标范围。", nameof(shape));
        }

        var runs = new List<RegionRun>();
        if (shape is RegionGeometry existing)
        {
            if (existing.Runs.Count > maximumWork)
            {
                throw new ArgumentException("像素区域的游程数量超过转换工作量上限。", nameof(maximumWork));
            }

            foreach (var run in existing.Runs)
            {
                token.ThrowIfCancellationRequested();
                runs.Add(run);
            }

            return new RegionGeometry(runs);
        }

        int cost = 1;
        if (shape is ContourGeometry contour)
        {
            if (!contour.Closed || !contour.Filled || contour.Points.Count < 3)
            {
                throw new ArgumentException(
                    "只有明确填充、已闭合且至少包含三个顶点的轮廓才能转换为像素区域。",
                    nameof(shape)
                );
            }

            cost = contour.Points.Count;
        }
        else if (!(shape is RectangleGeometry) && !(shape is EllipseGeometry))
        {
            throw new NotSupportedException("不支持将此几何类型转换为像素区域。");
        }

        int left = (int)Math.Floor(bounds.X),
            top = (int)Math.Floor(bounds.Y),
            right = (int)Math.Ceiling(bounds.Right),
            bottom = (int)Math.Ceiling(bounds.Bottom);
        long pixels = (long)(right - left) * (bottom - top);
        if (pixels > maximumWork / cost)
        {
            throw new ArgumentException("形状的采样计算量超过转换工作量上限。", nameof(maximumWork));
        }

        // 矩形和椭圆是凸形状，每行至多一段：先解析求出该行的交段，再用 Contains 校正两端像素，
        // 结果与逐像素判断完全一致，代价从“面积”降到“行数”。
        if (shape is RectangleGeometry or EllipseGeometry)
        {
            for (int y = top; y < bottom; y++)
            {
                token.ThrowIfCancellationRequested();
                if (ConvexRowSpan(shape, y, left, right, out int start, out int end))
                {
                    runs.Add(new RegionRun(y, start, end));
                }
            }

            token.ThrowIfCancellationRequested();
            return new RegionGeometry(runs);
        }

        var contourRows = shape is ContourGeometry filled ? new ContourScanline(filled, left, right) : null;
        for (int y = top; y < bottom; y++)
        {
            token.ThrowIfCancellationRequested();
            contourRows?.BeginRow(y);
            int start = -1;
            for (int x = left; x < right; x++)
            {
                bool inside = contourRows?.Contains(x) ?? shape.Contains(new PointD(x + .5, y + .5));
                if (inside && start < 0)
                {
                    start = x;
                }

                if (!inside && start >= 0)
                {
                    runs.Add(new RegionRun(y, start, x));
                    start = -1;
                }
            }

            if (start >= 0)
            {
                runs.Add(new RegionRun(y, start, right));
            }
        }

        token.ThrowIfCancellationRequested();
        return new RegionGeometry(runs);
    }

    // 凸形状在第 y 行（像素中心 y+0.5）上的像素段 [start, end)；没有像素时返回 false。
    private static bool ConvexRowSpan(Geometry shape, int y, int left, int right, out int start, out int end)
    {
        start = end = 0;
        double low, high;
        if (shape is EllipseGeometry e)
        {
            double c = Math.Cos(e.Angle), s = Math.Sin(e.Angle), a2 = e.RadiusX * e.RadiusX, b2 = e.RadiusY * e.RadiusY, dy = y + .5 - e.Center.Y;
            // ((c·dx + s·dy)/a)² + ((−s·dx + c·dy)/b)² ≤ 1 → A·dx² + B·dx + C ≤ 0
            double qa = c * c / a2 + s * s / b2, qb = 2 * dy * c * s * (1 / a2 - 1 / b2), qc = dy * dy * (s * s / a2 + c * c / b2) - 1;
            double disc = qb * qb - 4 * qa * qc, mid = -qb / (2 * qa);
            double half = disc > 0 ? Math.Sqrt(disc) / (2 * qa) : 0;
            low = e.Center.X + mid - half; high = e.Center.X + mid + half;
        }
        else
        {
            var r = (RectangleGeometry)shape;
            double c = Math.Cos(r.Angle), s = Math.Sin(r.Angle), dy = y + .5 - r.Center.Y;
            // −W/2 ≤ c·dx + s·dy < W/2，−H/2 ≤ −s·dx + c·dy < H/2
            low = double.NegativeInfinity; high = double.PositiveInfinity;
            if (!Slab(c, s * dy, r.Width / 2, ref low, ref high) || !Slab(-s, c * dy, r.Height / 2, ref low, ref high))
            {
                low = high = double.NaN;
            }
            else
            {
                low += r.Center.X; high += r.Center.X;
            }
        }

        // 像素中心 x+0.5 落在 [low, high] 的列为估计段；两端用 Contains 校正浮点误差和半开边界。
        bool Inside(int x) => shape.Contains(new PointD(x + .5, y + .5));
        int first, last;
        if (double.IsNaN(low) || double.IsNaN(high))
        {
            return false;
        }

        first = (int)Math.Max(left, Math.Min(right, Math.Ceiling(low - .5)));
        last = (int)Math.Max(left - 1, Math.Min(right - 1, Math.Floor(high - .5)));
        if (first > last)
        {
            // 估计为空：只可能在切线附近差一两个像素，检查估计中点附近。
            int center = (int)Math.Max(left, Math.Min(right - 1, Math.Floor((low + high) / 2)));
            first = -1;
            for (int x = Math.Max(left, center - 2); x <= Math.Min(right - 1, center + 2); x++)
            {
                if (Inside(x)) { first = last = x; break; }
            }

            if (first < 0)
            {
                return false;
            }
        }

        while (first <= last && !Inside(first)) first++;
        if (first > last)
        {
            return false;
        }

        while (first > left && Inside(first - 1)) first--;
        while (last >= first && !Inside(last)) last--;
        while (last < right - 1 && Inside(last + 1)) last++;
        start = first; end = last + 1;
        return true;

        // lo ≤ k·x + m < hi，hi = −lo = h；把 x 的可行区间并入 [low, high]。
        static bool Slab(double k, double m, double h, ref double low, ref double high)
        {
            // 系数接近 0（轴对齐）时 Contains 里该项只剩舍入量级，按略放宽的条件保留整行，交给两端校正。
            if (Math.Abs(k) < 1e-9)
            {
                return m >= -h - 1e-6 && m < h + 1e-6;
            }

            double x1 = (-h - m) / k, x2 = (h - m) / k;
            low = Math.Max(low, Math.Min(x1, x2));
            high = Math.Min(high, Math.Max(x1, x2));
            return low <= high + 1e-6;
        }
    }

    /// <summary>
    /// 包含/排除合成：全部包含形状的并集减去全部排除形状的并集，结果与形状顺序无关，排除始终优先。
    /// 没有包含形状时以整幅图为基底。每个形状按<see cref="Rasterize"/>的规则转换，越界或开放轮廓直接拒绝。
    /// </summary>
    /// <param name="imageWidth">原图宽度，单位为像素。</param>
    /// <param name="imageHeight">原图高度，单位为像素。</param>
    /// <param name="include">包含形状。</param>
    /// <param name="exclude">排除形状。</param>
    /// <param name="maximumWork">单个形状的转换工作量上限，含义同<see cref="Rasterize"/>。</param>
    /// <param name="token">协作式取消标记。</param>
    /// <returns>独立Region，可为空。</returns>
    public static RegionGeometry Compose(
        int imageWidth,
        int imageHeight,
        IEnumerable<Geometry> include,
        IEnumerable<Geometry> exclude,
        long maximumWork = 16777216,
        CancellationToken token = default
    )
    {
        if (include == null)
        {
            throw new ArgumentNullException(nameof(include), "包含形状集合不能为空。");
        }

        if (exclude == null)
        {
            throw new ArgumentNullException(nameof(exclude), "排除形状集合不能为空。");
        }

        if (imageWidth < 1 || imageHeight < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(imageWidth), "原图尺寸必须大于0。");
        }

        // 先求包含并集再逐个扣除排除形状；直接在游程上运算，不分配整幅图大小的临时掩码。
        RegionGeometry? result = null;
        foreach (var shape in include)
        {
            var region = Rasterize(shape, imageWidth, imageHeight, maximumWork, token);
            result = result == null ? region : result.Union(region, token);
        }

        result ??= new RegionGeometry(Array.Empty<RegionRun>()).Complement(imageWidth, imageHeight, token);
        foreach (var shape in exclude)
        {
            result = result.Subtract(Rasterize(shape, imageWidth, imageHeight, maximumWork, token), token);
        }

        return result;
    }

    /// <summary>
    /// 圆形笔刷沿折线扫过的像素：像素中心到任一线段的距离不超过半径即属于结果（含边界）。
    /// 与<see cref="Rasterize"/>不同，笔画是交互涂抹，超出原图的部分按原图范围裁去。
    /// </summary>
    /// <param name="points">笔画轨迹的原图坐标，1～4096点；单点得到一个圆。</param>
    /// <param name="radius">笔刷半径，单位为原图像素，0.5～1000。</param>
    /// <param name="imageWidth">原图宽度，单位为像素。</param>
    /// <param name="imageHeight">原图高度，单位为像素。</param>
    /// <param name="token">协作式取消标记。</param>
    /// <returns>裁剪到原图内的独立Region，可为空。</returns>
    public static RegionGeometry Stroke(
        IReadOnlyList<PointD> points,
        double radius,
        int imageWidth,
        int imageHeight,
        CancellationToken token = default
    )
    {
        if (points == null)
        {
            throw new ArgumentNullException(nameof(points), "笔画轨迹不能为空。");
        }

        if (points.Count < 1 || points.Count > 4096)
        {
            throw new ArgumentException("笔画轨迹点数必须在1～4096之间。", nameof(points));
        }

        if (double.IsNaN(radius) || radius < .5 || radius > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(radius), "笔刷半径必须在0.5～1000像素之间。");
        }

        if (imageWidth < 1 || imageHeight < 1 || imageWidth > ImageInfo.MaxDimension || imageHeight > ImageInfo.MaxDimension)
        {
            throw new ArgumentOutOfRangeException(nameof(imageWidth), "原图尺寸超出范围。");
        }

        double minY = double.MaxValue,
            maxY = double.MinValue;
        foreach (var p in points)
        {
            if (double.IsNaN(p.X) || double.IsNaN(p.Y) || double.IsInfinity(p.X) || double.IsInfinity(p.Y))
            {
                throw new ArgumentException("笔画轨迹必须是有限坐标。", nameof(points));
            }

            minY = Math.Min(minY, p.Y);
            maxY = Math.Max(maxY, p.Y);
        }

        // 像素中心y+0.5落在[minY-r, maxY+r]内的行才可能被覆盖。
        int top = (int)Math.Max(0, Math.Ceiling(minY - radius - .5)),
            bottom = (int)Math.Min(imageHeight - 1, Math.Floor(maxY + radius - .5));
        var runs = new List<RegionRun>();
        var spans = new List<(double Low, double High)>();
        int segments = Math.Max(1, points.Count - 1);
        for (int y = top; y <= bottom; y++)
        {
            token.ThrowIfCancellationRequested();
            double cy = y + .5;
            spans.Clear();
            for (int i = 0; i < segments; i++)
            {
                var a = points[i];
                var b = points[Math.Min(i + 1, points.Count - 1)];
                if (CapsuleSpan(a, b, radius, cy, out double low, out double high))
                {
                    spans.Add((low, high));
                }
            }

            spans.Sort((u, v) => u.Low.CompareTo(v.Low));
            int lastEnd = int.MinValue;
            foreach (var (low, high) in spans)
            {
                // 中心x+0.5∈[low, high]的整数列，裁剪到原图。
                int start = (int)Math.Max(0, Math.Ceiling(low - .5)),
                    end = (int)Math.Min(imageWidth, Math.Floor(high - .5) + 1);
                if (end <= start)
                {
                    continue;
                }

                int last = runs.Count - 1;
                if (last >= 0 && runs[last].Row == y && start <= lastEnd)
                {
                    if (end > lastEnd)
                    {
                        runs[last] = new RegionRun(y, runs[last].Start, end);
                        lastEnd = end;
                    }

                    continue;
                }

                runs.Add(new RegionRun(y, start, end));
                lastEnd = end;
            }
        }

        return new RegionGeometry(runs);
    }

    // 胶囊（线段按半径外扩）与水平线y=cy的交集区间；胶囊是凸集，等于两端圆盘与中间矩形带各自区间的并。
    private static bool CapsuleSpan(PointD a, PointD b, double r, double cy, out double low, out double high)
    {
        low = double.MaxValue;
        high = double.MinValue;
        Disk(a, r, cy, ref low, ref high);
        Disk(b, r, cy, ref low, ref high);
        double dx = b.X - a.X,
            dy = b.Y - a.Y,
            length = Math.Sqrt(dx * dx + dy * dy);
        if (length > 1e-12)
        {
            // 投影参数t=((x-ax)dx+(cy-ay)dy)/L²∈[0,1]，有符号距离s=((cy-ay)dx-(x-ax)dy)/L∈[-r,r]，两者都是x的线性函数。
            double from = double.MinValue,
                to = double.MaxValue;
            Linear(dx / (length * length), (cy - a.Y) * dy / (length * length) - a.X * dx / (length * length), 0, 1, ref from, ref to);
            Linear(-dy / length, ((cy - a.Y) * dx + a.X * dy) / length, -r, r, ref from, ref to);
            if (from <= to)
            {
                low = Math.Min(low, from);
                high = Math.Max(high, to);
            }
        }

        return low <= high;
    }

    private static void Disk(PointD c, double r, double cy, ref double low, ref double high)
    {
        double h = r * r - (cy - c.Y) * (cy - c.Y);
        if (h < 0)
        {
            return;
        }

        double w = Math.Sqrt(h);
        low = Math.Min(low, c.X - w);
        high = Math.Max(high, c.X + w);
    }

    // 把 min ≤ k·x + m ≤ max 解成x区间并与[from,to]求交。
    private static void Linear(double k, double m, double min, double max, ref double from, ref double to)
    {
        if (Math.Abs(k) < 1e-15)
        {
            if (m < min || m > max)
            {
                from = double.MaxValue;
                to = double.MinValue;
            }

            return;
        }

        double p = (min - m) / k,
            q = (max - m) / k;
        from = Math.Max(from, Math.Min(p, q));
        to = Math.Min(to, Math.Max(p, q));
    }

    /// <summary>
    /// 填充轮廓的逐行扫描：每行只求一次各边与像素中心线的交点，再按与
    /// <see cref="ContourGeometry.Contains"/>相同的奇偶规则判定整行，代价从“像素数×顶点数”降为“行数×顶点数+像素数”。
    /// Contains把恰好落在边上的点算作内部；这类点只可能出现在交点、中心线上的顶点及位于中心线上的水平边附近，
    /// 这些列标为“临界列”并直接调用Contains判定，因此结果与逐像素调用Contains完全一致。
    /// </summary>
    private sealed class ContourScanline
    {
        private readonly ContourGeometry _contour;
        private readonly int _left;
        private readonly bool[] _critical;
        private readonly List<double> _crossings = new List<double>();
        private int _row;
        private int _passed;

        internal ContourScanline(ContourGeometry contour, int left, int right)
        {
            _contour = contour;
            _left = left;
            _critical = new bool[right - left];
        }

        internal void BeginRow(int row)
        {
            _row = row;
            _passed = 0;
            _crossings.Clear();
            Array.Clear(_critical, 0, _critical.Length);
            double y = row + .5;
            var points = _contour.Points;
            for (int i = 0; i < points.Count; i++)
            {
                var a = points[i];
                var b = points[(i + 1) % points.Count];
                if ((a.Y > y) != (b.Y > y))
                {
                    // 与ContourGeometry.Contains逐字相同的交点表达式，保证浮点结果一致。
                    double crossing = (b.X - a.X) * (y - a.Y) / (b.Y - a.Y) + a.X;
                    _crossings.Add(crossing);
                    MarkCritical(crossing, crossing);
                }

                if (a.Y == y)
                {
                    MarkCritical(a.X, b.Y == y ? b.X : a.X);
                }
            }

            _crossings.Sort();
        }

        /// <summary>列必须从左到右依次查询。</summary>
        internal bool Contains(int x)
        {
            double center = x + .5;
            while (_passed < _crossings.Count && _crossings[_passed] <= center)
            {
                _passed++;
            }

            return _critical[x - _left]
                ? _contour.Contains(new PointD(center, _row + .5))
                : ((_crossings.Count - _passed) & 1) == 1;
        }

        private void MarkCritical(double from, double to)
        {
            double low = Math.Min(from, to),
                high = Math.Max(from, to);
            long first = Math.Max((long)Math.Floor(low) - 2, _left),
                last = Math.Min((long)Math.Floor(high) + 2, _left + _critical.Length - 1L);
            for (long x = first; x <= last; x++)
            {
                _critical[x - _left] = true;
            }
        }
    }
}
