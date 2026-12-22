namespace TidePet.Geometry;

/// <summary>
/// 空白区轮廓引擎：<c>空白 = 工作区并集 − 可见窗口并集</c>。
/// 流程：坐标压缩网格 → 窗口按 Z 序戳入 → 横/纵窄缝封堵 → 清小空腔 →
/// 发射有向边界边（Ceiling / Floor / LeftWall / RightWall，记录 owner hwnd）→
/// 合并共线段 → 追踪闭环。纯逻辑，不依赖任何平台 API。
/// </summary>
public static class ContourBuilder
{
    /// <summary>构建多显示器轮廓。</summary>
    /// <param name="workAreas">各显示器工作区（物理像素，允许负坐标）。</param>
    /// <param name="windows">可见窗口（ZOrder 越大越靠前）。</param>
    /// <param name="gapThresholdPx">窄缝封堵阈值（物理像素，不随 DPI 缩放）。</param>
    /// <param name="smallPocketAreaPx">小空腔面积阈值（px²），缺省取阈值的平方。</param>
    public static DesktopContourResult BuildMultiMonitor(
        IReadOnlyList<PixelRect> workAreas,
        IReadOnlyList<TrackedWindow> windows,
        double gapThresholdPx,
        long? smallPocketAreaPx = null)
    {
        ArgumentNullException.ThrowIfNull(workAreas);
        ArgumentNullException.ThrowIfNull(windows);

        PixelRect[] areas = [.. workAreas.Where(a => !a.IsEmpty)];
        if (areas.Length == 0)
        {
            return DesktopContourResult.Empty;
        }

        TrackedWindow[] wins = [.. windows.Where(w => !w.Bounds.IsEmpty).OrderBy(w => w.ZOrder)];

        PixelRect bounds = areas[0];
        for (int i = 1; i < areas.Length; i++)
        {
            bounds = bounds.Union(areas[i]);
        }

        // 坐标压缩网格：只保留真实边界坐标，窗口矩形裁剪到总包围盒。
        SortedSet<int> xs = [];
        SortedSet<int> ys = [];
        foreach (PixelRect a in areas)
        {
            xs.Add(a.Left);
            xs.Add(a.Right);
            ys.Add(a.Top);
            ys.Add(a.Bottom);
        }

        PixelRect[] winBounds = new PixelRect[wins.Length];
        for (int i = 0; i < wins.Length; i++)
        {
            PixelRect b = wins[i].Bounds.Intersect(bounds);
            winBounds[i] = b;
            if (!b.IsEmpty)
            {
                xs.Add(b.Left);
                xs.Add(b.Right);
                ys.Add(b.Top);
                ys.Add(b.Bottom);
            }
        }

        int[] xAxis = [.. xs];
        int[] yAxis = [.. ys];
        int cellsX = xAxis.Length - 1;
        int cellsY = yAxis.Length - 1;
        if (cellsX <= 0 || cellsY <= 0)
        {
            return BuildWorkAreaFallback(areas);
        }

        int count = cellsX * cellsY;
        byte[] occupancy = new byte[count];
        int[] owner = new int[count];
        Array.Fill(owner, -1);

        // 网格戳入：先判工作区归属，再按 Z 序（升序）盖窗口，最后写者最靠前。
        for (int j = 0; j < cellsY; j++)
        {
            int cy = (yAxis[j] + yAxis[j + 1]) / 2;
            for (int i = 0; i < cellsX; i++)
            {
                int cx = (xAxis[i] + xAxis[i + 1]) / 2;
                int idx = (j * cellsX) + i;
                if (!InAnyArea(areas, cx, cy))
                {
                    occupancy[idx] = 1;
                    continue;
                }

                for (int k = 0; k < winBounds.Length; k++)
                {
                    if (winBounds[k].Contains(cx, cy))
                    {
                        occupancy[idx] = 1;
                        owner[idx] = k;
                    }
                }
            }
        }

        double gap = Math.Max(1d, gapThresholdPx);
        SealNarrowGaps(occupancy, owner, xAxis, yAxis, cellsX, cellsY, gap, horizontalFirst: true);
        SealNarrowGaps(occupancy, owner, xAxis, yAxis, cellsX, cellsY, gap, horizontalFirst: false);

        long pocketLimit = smallPocketAreaPx ?? (long)Math.Max(1024d, gap * gap);
        ClearSmallPockets(occupancy, owner, xAxis, yAxis, cellsX, cellsY, pocketLimit);

        List<BoundarySegment> raw = EmitEdges(occupancy, owner, xAxis, yAxis, cellsX, cellsY, wins);
        List<BoundarySegment> merged = MergeCollinear(raw);
        List<BoundaryLoop> loops = TraceLoops(merged);

        if (loops.Count == 0)
        {
            return BuildWorkAreaFallback(areas);
        }

        return new DesktopContourResult
        {
            WorkArea = bounds,
            WorkAreas = areas,
            Loops = loops,
            Windows = wins,
            IsMaximizedFallback = false,
        };
    }

    /// <summary>全局最近轮廓点查询。preferOwner 命中的边按折扣加权，实现"优先贴当前宿主窗口"。</summary>
    public static ContourHit? FindClosest(
        DesktopContourResult contour,
        double x,
        double y,
        IntPtr preferOwner = default,
        double preferFactor = 0.75)
    {
        ArgumentNullException.ThrowIfNull(contour);

        ContourHit? best = null;
        double bestScore = double.MaxValue;

        foreach (BoundaryLoop loop in contour.Loops)
        {
            double acc = 0;
            foreach (BoundarySegment seg in loop.Segments)
            {
                double len = seg.Length;
                (double px, double py, double t) = ProjectOnSegment(seg, x, y);
                double dx = px - x;
                double dy = py - y;
                double dist = Math.Sqrt((dx * dx) + (dy * dy));
                double score = preferOwner != IntPtr.Zero && seg.OwnerHwnd == preferOwner
                    ? dist * preferFactor
                    : dist;

                if (score < bestScore)
                {
                    bestScore = score;
                    best = new ContourHit(loop, seg, acc + (t * len), px, py, dist);
                }

                acc += len;
            }
        }

        return best;
    }

    /// <summary>向下射线：找最近的可站立面（Floor 边），用于落点判定。</summary>
    public static ContourRayHit? RayDown(DesktopContourResult contour, double x, double y)
    {
        ArgumentNullException.ThrowIfNull(contour);

        ContourRayHit? best = null;
        foreach (BoundaryLoop loop in contour.Loops)
        {
            foreach (BoundarySegment seg in loop.Segments)
            {
                if (!seg.IsHorizontal || seg.Kind != EdgeKind.Floor)
                {
                    continue;
                }

                double x1 = Math.Min(seg.X1, seg.X2);
                double x2 = Math.Max(seg.X1, seg.X2);
                if (x < x1 || x > x2 || seg.Y1 < y)
                {
                    continue;
                }

                double d = seg.Y1 - y;
                if (best is null || d < best.Value.Distance)
                {
                    best = new ContourRayHit(seg, x, seg.Y1, d);
                }
            }
        }

        return best;
    }

    private static bool InAnyArea(PixelRect[] areas, int x, int y)
    {
        foreach (PixelRect a in areas)
        {
            if (a.Contains(x, y))
            {
                return true;
            }
        }

        return false;
    }

    private static void SealNarrowGaps(
        byte[] occupancy,
        int[] owner,
        int[] xAxis,
        int[] yAxis,
        int cellsX,
        int cellsY,
        double gap,
        bool horizontalFirst)
    {
        if (horizontalFirst)
        {
            for (int j = 0; j < cellsY; j++)
            {
                int i = 0;
                while (i < cellsX)
                {
                    int idx = (j * cellsX) + i;
                    if (occupancy[idx] != 0)
                    {
                        i++;
                        continue;
                    }

                    int start = i;
                    double span = 0;
                    while (i < cellsX && occupancy[(j * cellsX) + i] == 0)
                    {
                        span += xAxis[i + 1] - xAxis[i];
                        i++;
                    }

                    int end = i - 1;
                    bool blockedLeft = start == 0 || occupancy[(j * cellsX) + start - 1] != 0;
                    bool blockedRight = end == cellsX - 1 || occupancy[(j * cellsX) + end + 1] != 0;
                    if (span < gap && blockedLeft && blockedRight)
                    {
                        for (int k = start; k <= end; k++)
                        {
                            occupancy[(j * cellsX) + k] = 1;
                            owner[(j * cellsX) + k] = -1;
                        }
                    }
                }
            }
        }
        else
        {
            for (int i = 0; i < cellsX; i++)
            {
                int j = 0;
                while (j < cellsY)
                {
                    int idx = (j * cellsX) + i;
                    if (occupancy[idx] != 0)
                    {
                        j++;
                        continue;
                    }

                    int start = j;
                    double span = 0;
                    while (j < cellsY && occupancy[(j * cellsX) + i] == 0)
                    {
                        span += yAxis[j + 1] - yAxis[j];
                        j++;
                    }

                    int end = j - 1;
                    bool blockedTop = start == 0 || occupancy[((start - 1) * cellsX) + i] != 0;
                    bool blockedBottom = end == cellsY - 1 || occupancy[((end + 1) * cellsX) + i] != 0;
                    if (span < gap && blockedTop && blockedBottom)
                    {
                        for (int k = start; k <= end; k++)
                        {
                            occupancy[(k * cellsX) + i] = 1;
                            owner[(k * cellsX) + i] = -1;
                        }
                    }
                }
            }
        }
    }

    private static void ClearSmallPockets(
        byte[] occupancy,
        int[] owner,
        int[] xAxis,
        int[] yAxis,
        int cellsX,
        int cellsY,
        long pocketLimit)
    {
        bool[] visited = new bool[occupancy.Length];
        List<int> component = [];
        Stack<int> stack = [];

        for (int seed = 0; seed < occupancy.Length; seed++)
        {
            if (occupancy[seed] != 0 || visited[seed])
            {
                continue;
            }

            component.Clear();
            stack.Clear();
            stack.Push(seed);
            visited[seed] = true;
            long area = 0;

            while (stack.Count > 0)
            {
                int cur = stack.Pop();
                component.Add(cur);
                int cj = cur / cellsX;
                int ci = cur - (cj * cellsX);
                area += (long)(xAxis[ci + 1] - xAxis[ci]) * (yAxis[cj + 1] - yAxis[cj]);

                if (ci > 0 && occupancy[cur - 1] == 0 && !visited[cur - 1])
                {
                    visited[cur - 1] = true;
                    stack.Push(cur - 1);
                }

                if (ci < cellsX - 1 && occupancy[cur + 1] == 0 && !visited[cur + 1])
                {
                    visited[cur + 1] = true;
                    stack.Push(cur + 1);
                }

                if (cj > 0 && occupancy[cur - cellsX] == 0 && !visited[cur - cellsX])
                {
                    visited[cur - cellsX] = true;
                    stack.Push(cur - cellsX);
                }

                if (cj < cellsY - 1 && occupancy[cur + cellsX] == 0 && !visited[cur + cellsX])
                {
                    visited[cur + cellsX] = true;
                    stack.Push(cur + cellsX);
                }
            }

            if (area < pocketLimit)
            {
                foreach (int cell in component)
                {
                    occupancy[cell] = 1;
                    owner[cell] = -1;
                }
            }
        }
    }

    private static List<BoundarySegment> EmitEdges(
        byte[] occupancy,
        int[] owner,
        int[] xAxis,
        int[] yAxis,
        int cellsX,
        int cellsY,
        TrackedWindow[] wins)
    {
        List<BoundarySegment> result = [];

        (bool Occupied, int Owner) Neighbor(int i, int j)
        {
            if (i < 0 || j < 0 || i >= cellsX || j >= cellsY)
            {
                // 网格外一律视为被占（工作区外），owner 为屏幕（Zero）。
                return (true, -1);
            }

            int idx = (j * cellsX) + i;
            return (occupancy[idx] != 0, owner[idx]);
        }

        IntPtr HwndOf(int o) => o >= 0 && o < wins.Length ? wins[o].Hwnd : IntPtr.Zero;

        // 方向约定：沿边行走时空白区始终在行进方向的右侧。
        // Ceiling → +x，Floor → −x，LeftWall → −y，RightWall → +y。
        for (int j = 0; j < cellsY; j++)
        {
            for (int i = 0; i < cellsX; i++)
            {
                int idx = (j * cellsX) + i;
                if (occupancy[idx] != 0)
                {
                    continue;
                }

                int x0 = xAxis[i];
                int x1 = xAxis[i + 1];
                int y0 = yAxis[j];
                int y1 = yAxis[j + 1];

                (bool up, int upOwner) = Neighbor(i, j - 1);
                if (up)
                {
                    result.Add(new BoundarySegment(x0, y0, x1, y0, EdgeKind.Ceiling, HwndOf(upOwner)));
                }

                (bool down, int downOwner) = Neighbor(i, j + 1);
                if (down)
                {
                    result.Add(new BoundarySegment(x1, y1, x0, y1, EdgeKind.Floor, HwndOf(downOwner)));
                }

                (bool left, int leftOwner) = Neighbor(i - 1, j);
                if (left)
                {
                    result.Add(new BoundarySegment(x0, y1, x0, y0, EdgeKind.LeftWall, HwndOf(leftOwner)));
                }

                (bool right, int rightOwner) = Neighbor(i + 1, j);
                if (right)
                {
                    result.Add(new BoundarySegment(x1, y0, x1, y1, EdgeKind.RightWall, HwndOf(rightOwner)));
                }
            }
        }

        return result;
    }

    private static List<BoundarySegment> MergeCollinear(List<BoundarySegment> segments)
    {
        List<BoundarySegment> result = [];
        Dictionary<(EdgeKind Kind, IntPtr Owner, int Fixed, int Dir), List<BoundarySegment>> groups = [];

        foreach (BoundarySegment s in segments)
        {
            int dir = s.IsHorizontal ? Math.Sign(s.X2 - s.X1) : Math.Sign(s.Y2 - s.Y1);
            int fixedCoord = (int)s.FixedCoordinate;
            var key = (s.Kind, s.OwnerHwnd, fixedCoord, dir);
            if (!groups.TryGetValue(key, out List<BoundarySegment>? list))
            {
                list = [];
                groups[key] = list;
            }

            list.Add(s);
        }

        foreach (List<BoundarySegment> group in groups.Values)
        {
            var intervals = group
                .Select(s =>
                {
                    int dir = s.IsHorizontal ? Math.Sign(s.X2 - s.X1) : Math.Sign(s.Y2 - s.Y1);
                    double a = s.StartCoordinate;
                    double b = a + (dir * s.Length);
                    return (Lo: Math.Min(a, b), Hi: Math.Max(a, b), Seg: s, Dir: dir);
                })
                .OrderBy(v => v.Lo)
                .ToList();

            double curLo = intervals[0].Lo;
            double curHi = intervals[0].Hi;
            BoundarySegment proto = intervals[0].Seg;
            int protoDir = intervals[0].Dir;

            for (int k = 1; k < intervals.Count; k++)
            {
                if (intervals[k].Lo <= curHi)
                {
                    curHi = Math.Max(curHi, intervals[k].Hi);
                }
                else
                {
                    result.Add(RebuildSegment(proto, protoDir, curLo, curHi));
                    curLo = intervals[k].Lo;
                    curHi = intervals[k].Hi;
                }
            }

            result.Add(RebuildSegment(proto, protoDir, curLo, curHi));
        }

        return result;
    }

    private static BoundarySegment RebuildSegment(BoundarySegment proto, int dir, double lo, double hi)
    {
        int a = (int)lo;
        int b = (int)hi;
        if (proto.IsHorizontal)
        {
            int y = proto.Y1;
            return dir >= 0
                ? new BoundarySegment(a, y, b, y, proto.Kind, proto.OwnerHwnd)
                : new BoundarySegment(b, y, a, y, proto.Kind, proto.OwnerHwnd);
        }

        int x = proto.X1;
        return dir >= 0
            ? new BoundarySegment(x, a, x, b, proto.Kind, proto.OwnerHwnd)
            : new BoundarySegment(x, b, x, a, proto.Kind, proto.OwnerHwnd);
    }

    private static List<BoundaryLoop> TraceLoops(List<BoundarySegment> segments)
    {
        List<BoundaryLoop> loops = [];
        if (segments.Count == 0)
        {
            return loops;
        }

        Dictionary<(int X, int Y), List<int>> outgoing = [];
        for (int i = 0; i < segments.Count; i++)
        {
            var key = (segments[i].X1, segments[i].Y1);
            if (!outgoing.TryGetValue(key, out List<int>? list))
            {
                list = [];
                outgoing[key] = list;
            }

            list.Add(i);
        }

        bool[] used = new bool[segments.Count];
        int loopIndex = 0;

        for (int start = 0; start < segments.Count; start++)
        {
            if (used[start])
            {
                continue;
            }

            List<BoundarySegment> chain = [];
            (int X, int Y) startPoint = (segments[start].X1, segments[start].Y1);
            int cur = start;
            bool closed = false;
            int guard = 0;

            while (guard++ <= segments.Count + 1)
            {
                used[cur] = true;
                chain.Add(segments[cur]);
                (int X, int Y) point = (segments[cur].X2, segments[cur].Y2);

                if (point == startPoint && outgoing.TryGetValue(point, out List<int>? backList) && backList.Contains(start))
                {
                    closed = true;
                    break;
                }

                int next = -1;
                if (outgoing.TryGetValue(point, out List<int>? candidates))
                {
                    next = SelectNext(segments[cur], candidates, segments, used);
                }

                if (next < 0)
                {
                    break;
                }

                cur = next;
            }

            if (closed && chain.Count >= 4)
            {
                double total = 0;
                foreach (BoundarySegment s in chain)
                {
                    total += s.Length;
                }

                loops.Add(new BoundaryLoop(loopIndex++, chain, total));
            }
        }

        return loops;
    }

    private static int SelectNext(
        BoundarySegment current,
        List<int> candidates,
        List<BoundarySegment> all,
        bool[] used)
    {
        int inDx = Math.Sign(current.X2 - current.X1);
        int inDy = Math.Sign(current.Y2 - current.Y1);

        // 偏好序（按行进方向的顺时针偏角）：直行 0° → 右转 90° → 左转 270° → 掉头 180°。
        // 常规顶点出边唯一；夹点（对角接触）处按该序解开，保证单环闭合。
        int[] preference = [0, 90, 270, 180];
        int best = -1;
        int bestRank = int.MaxValue;

        foreach (int ci in candidates)
        {
            if (used[ci])
            {
                continue;
            }

            BoundarySegment s = all[ci];
            int outDx = Math.Sign(s.X2 - s.X1);
            int outDy = Math.Sign(s.Y2 - s.Y1);
            int delta = ClockwiseDelta(inDx, inDy, outDx, outDy);
            int rank = Array.IndexOf(preference, delta);
            if (rank >= 0 && rank < bestRank)
            {
                bestRank = rank;
                best = ci;
            }
        }

        return best;
    }

    private static int ClockwiseDelta(int inDx, int inDy, int outDx, int outDy)
    {
        // 屏幕坐标 y 向下：+x=0°，+y=90°，−x=180°，−y=270°，顺时针为正。
        int ai = AngleOf(inDx, inDy);
        int ao = AngleOf(outDx, outDy);
        int delta = ao - ai;
        if (delta < 0)
        {
            delta += 360;
        }

        return delta;
    }

    private static int AngleOf(int dx, int dy) => dx > 0 ? 0 : dx < 0 ? 180 : dy > 0 ? 90 : 270;

    private static DesktopContourResult BuildWorkAreaFallback(PixelRect[] areas)
    {
        PixelRect bounds = areas[0];
        for (int i = 1; i < areas.Length; i++)
        {
            bounds = bounds.Union(areas[i]);
        }

        List<BoundarySegment> ring =
        [
            new BoundarySegment(bounds.Left, bounds.Top, bounds.Right, bounds.Top, EdgeKind.Ceiling, IntPtr.Zero),
            new BoundarySegment(bounds.Right, bounds.Top, bounds.Right, bounds.Bottom, EdgeKind.RightWall, IntPtr.Zero),
            new BoundarySegment(bounds.Right, bounds.Bottom, bounds.Left, bounds.Bottom, EdgeKind.Floor, IntPtr.Zero),
            new BoundarySegment(bounds.Left, bounds.Bottom, bounds.Left, bounds.Top, EdgeKind.LeftWall, IntPtr.Zero),
        ];

        double total = 0;
        foreach (BoundarySegment s in ring)
        {
            total += s.Length;
        }

        return new DesktopContourResult
        {
            WorkArea = bounds,
            WorkAreas = areas,
            Loops = [new BoundaryLoop(0, ring, total)],
            Windows = [],
            IsMaximizedFallback = true,
        };
    }

    private static (double X, double Y, double T) ProjectOnSegment(BoundarySegment seg, double x, double y)
    {
        double ax = seg.X1;
        double ay = seg.Y1;
        double dx = seg.X2 - seg.X1;
        double dy = seg.Y2 - seg.Y1;
        double lenSq = (dx * dx) + (dy * dy);
        double t = lenSq <= 0 ? 0 : Math.Clamp((((x - ax) * dx) + ((y - ay) * dy)) / lenSq, 0, 1);
        return (ax + (dx * t), ay + (dy * t), t);
    }
}
