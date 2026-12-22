namespace TidePet.Geometry;

/// <summary>物理像素矩形（左、上、右、下；右/下为开区间边界）。</summary>
public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;

    public int Height => Bottom - Top;

    public bool IsEmpty => Width <= 0 || Height <= 0;

    public static PixelRect FromSize(int left, int top, int width, int height) =>
        new(left, top, left + width, top + height);

    public bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;

    public bool Intersects(PixelRect other) =>
        Left < other.Right && other.Left < Right && Top < other.Bottom && other.Top < Bottom;

    public PixelRect Intersect(PixelRect other)
    {
        int l = Math.Max(Left, other.Left);
        int t = Math.Max(Top, other.Top);
        int r = Math.Min(Right, other.Right);
        int b = Math.Min(Bottom, other.Bottom);
        return r <= l || b <= t ? new PixelRect(l, t, l, t) : new PixelRect(l, t, r, b);
    }

    public PixelRect Union(PixelRect other) =>
        new(Math.Min(Left, other.Left), Math.Min(Top, other.Top), Math.Max(Right, other.Right), Math.Max(Bottom, other.Bottom));

    public PixelRect Offset(int dx, int dy) => new(Left + dx, Top + dy, Right + dx, Bottom + dy);

    public override string ToString() => $"[{Left},{Top},{Right},{Bottom}]";
}

/// <summary>边界边的语义类型。LeftWall 表示墙位于角色左侧，RightWall 表示墙位于角色右侧。</summary>
public enum EdgeKind
{
    Ceiling,
    Floor,
    LeftWall,
    RightWall,
}

/// <summary>一段有向边界边（沿行走方向由 (X1,Y1) 指向 (X2,Y2)）。</summary>
public sealed record BoundarySegment(int X1, int Y1, int X2, int Y2, EdgeKind Kind, IntPtr OwnerHwnd)
{
    public bool IsHorizontal => Y1 == Y2;

    public bool IsVertical => X1 == X2;

    public double Length => IsHorizontal ? Math.Abs(X2 - X1) : Math.Abs(Y2 - Y1);

    /// <summary>显示器之间的缝隙边：可参与构环，但不参与吸附。</summary>
    public bool IsSeam { get; init; }

    public double FixedCoordinate => IsHorizontal ? Y1 : X1;

    /// <summary>沿行走方向的起始坐标（水平边取 X1，竖直边取 Y1）。</summary>
    public double StartCoordinate => IsHorizontal ? X1 : Y1;
}

/// <summary>闭合轮廓环。</summary>
public sealed class BoundaryLoop
{
    public BoundaryLoop(int index, IReadOnlyList<BoundarySegment> segments, double totalLength)
    {
        Index = index;
        Segments = segments;
        TotalLength = totalLength;
    }

    public int Index { get; }

    public IReadOnlyList<BoundarySegment> Segments { get; }

    public double TotalLength { get; }

    /// <summary>把里程 s 规整到 [0, TotalLength)。</summary>
    public double Normalize(double s)
    {
        if (TotalLength <= 0)
        {
            return 0;
        }

        double m = s % TotalLength;
        return m < 0 ? m + TotalLength : m;
    }

    /// <summary>按闭环里程取点。</summary>
    public (double X, double Y) PointAtDistance(double s)
    {
        if (Segments.Count == 0)
        {
            return (0, 0);
        }

        s = Normalize(s);
        double acc = 0;
        for (int i = 0; i < Segments.Count; i++)
        {
            BoundarySegment seg = Segments[i];
            double len = seg.Length;
            if (s <= acc + len || i == Segments.Count - 1)
            {
                double t = len <= 0 ? 0 : Math.Clamp((s - acc) / len, 0, 1);
                return (seg.X1 + (seg.X2 - seg.X1) * t, seg.Y1 + (seg.Y2 - seg.Y1) * t);
            }

            acc += len;
        }

        BoundarySegment last = Segments[^1];
        return (last.X2, last.Y2);
    }

    /// <summary>按闭环里程定位到具体边段。</summary>
    public (BoundarySegment Segment, double SegmentDistance, double X, double Y) LocateAt(double s)
    {
        if (Segments.Count == 0)
        {
            throw new InvalidOperationException("空环无法定位。");
        }

        s = Normalize(s);
        double acc = 0;
        for (int i = 0; i < Segments.Count; i++)
        {
            BoundarySegment seg = Segments[i];
            double len = seg.Length;
            if (s <= acc + len || i == Segments.Count - 1)
            {
                double t = len <= 0 ? 0 : Math.Clamp((s - acc) / len, 0, 1);
                return (seg, s - acc, seg.X1 + (seg.X2 - seg.X1) * t, seg.Y1 + (seg.Y2 - seg.Y1) * t);
            }

            acc += len;
        }

        BoundarySegment last = Segments[^1];
        return (last, last.Length, last.X2, last.Y2);
    }
}

/// <summary>参与轮廓计算的窗口（几何只有位置与层级，不含窗口内容）。</summary>
public sealed class TrackedWindow
{
    public IntPtr Hwnd { get; init; }

    public PixelRect Bounds { get; init; }

    /// <summary>Z 序，数值越大越靠前。</summary>
    public int ZOrder { get; init; }

    public string ClassName { get; init; } = string.Empty;

    public bool IsMaximized { get; init; }
}

/// <summary>一次桌面扫描后的轮廓结果集。</summary>
public sealed class DesktopContourResult
{
    public PixelRect WorkArea { get; init; }

    public IReadOnlyList<PixelRect> WorkAreas { get; init; } = [];

    public IReadOnlyList<BoundaryLoop> Loops { get; init; } = [];

    public IReadOnlyList<TrackedWindow> Windows { get; init; } = [];

    /// <summary>没有可用空白区时已回退到工作区外圈。</summary>
    public bool IsMaximizedFallback { get; init; }

    public static DesktopContourResult Empty { get; } = new();
}

/// <summary>最近轮廓查询结果。</summary>
public readonly record struct ContourHit(
    BoundaryLoop Loop,
    BoundarySegment Segment,
    double LoopDistance,
    double X,
    double Y,
    double Distance);

/// <summary>向下射线（用于判断落点）。</summary>
public readonly record struct ContourRayHit(BoundarySegment Segment, double X, double Y, double Distance);
