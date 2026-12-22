namespace TidePet.Core.Tests;

using TidePet.Geometry;

/// <summary>空白区轮廓引擎测试（方案 §6.1 几何项）。</summary>
public class ContourBuilderTests
{
    private static readonly PixelRect Screen = new(0, 0, 1920, 1080);

    private static TrackedWindow Win(int l, int t, int r, int b, int z, int hwnd, bool maximized = false) => new()
    {
        Bounds = new PixelRect(l, t, r, b),
        ZOrder = z,
        Hwnd = (IntPtr)hwnd,
        IsMaximized = maximized,
    };

    [Fact]
    public void SingleWindow_ExposesFourEdgeKindsOwnedByWindow()
    {
        IntPtr hwnd = (IntPtr)101;
        DesktopContourResult contour = ContourBuilder.BuildMultiMonitor(
            [Screen], [Win(300, 200, 800, 600, 1, 101)], 145);

        Assert.False(contour.IsMaximizedFallback);
        Assert.NotEmpty(contour.Loops);

        List<BoundarySegment> edges = [.. contour.Loops.SelectMany(l => l.Segments).Where(s => s.OwnerHwnd == hwnd)];

        // 窗口顶边 = 上方空白单元的 Floor 边；底边 = Ceiling；左边 = RightWall；右边 = LeftWall。
        Assert.Contains(edges, e => e.Kind == EdgeKind.Floor && e.Y1 == 200);
        Assert.Contains(edges, e => e.Kind == EdgeKind.Ceiling && e.Y1 == 600);
        Assert.Contains(edges, e => e.Kind == EdgeKind.RightWall && e.X1 == 300);
        Assert.Contains(edges, e => e.Kind == EdgeKind.LeftWall && e.X1 == 800);
    }

    [Fact]
    public void OverlappingWindows_HigherZOrderOwnsOverlapRegion()
    {
        TrackedWindow a = Win(100, 100, 500, 500, 0, 201);
        TrackedWindow b = Win(300, 300, 700, 700, 1, 202);

        DesktopContourResult contour = ContourBuilder.BuildMultiMonitor([Screen], [a, b], 145);
        List<BoundarySegment> segs = [.. contour.Loops.SelectMany(l => l.Segments)];

        // A 的底边在 x ≥ 300 的重叠区不应出现 A 的边界段。
        Assert.DoesNotContain(
            segs,
            s => s.OwnerHwnd == a.Hwnd && s.Y1 == 500 && Math.Min(s.X1, s.X2) >= 300);

        Assert.Contains(segs, s => s.OwnerHwnd == b.Hwnd && s.Kind == EdgeKind.Floor && s.Y1 == 300);
        Assert.Contains(segs, s => s.OwnerHwnd == b.Hwnd && s.Kind == EdgeKind.Ceiling && s.Y1 == 700);
        Assert.Contains(segs, s => s.OwnerHwnd == b.Hwnd && s.Kind == EdgeKind.LeftWall && s.X1 == 700);
    }

    [Fact]
    public void NarrowGap_SealedAboveThreshold_OpenBelowThreshold()
    {
        TrackedWindow a = Win(0, 0, 900, 600, 0, 301);
        TrackedWindow b = Win(912, 0, 1920, 600, 1, 302);

        // 阈值 145 > 缝宽 12：缝被封堵，不应留下把下方空白切开的竖直边。
        DesktopContourResult sealedContour = ContourBuilder.BuildMultiMonitor([Screen], [a, b], 145);
        List<BoundarySegment> sealedSegs = [.. sealedContour.Loops.SelectMany(l => l.Segments)];
        Assert.DoesNotContain(
            sealedSegs,
            s => s.IsVertical && s.Y1 >= 600 && s.Y2 >= 600 && (s.X1 == 900 || s.X1 == 912));

        // 阈值 1：不封堵，缝两侧应出现竖直边界。
        DesktopContourResult openContour = ContourBuilder.BuildMultiMonitor([Screen], [a, b], 1);
        List<BoundarySegment> openSegs = [.. openContour.Loops.SelectMany(l => l.Segments)];
        Assert.Contains(openSegs, s => s.IsVertical && (s.X1 == 900 || s.X1 == 912));
    }

    [Fact]
    public void LShapedMultiMonitor_SupportsNegativeCoordinates()
    {
        PixelRect left = new(-1920, 0, 0, 1080);
        PixelRect right = new(0, 0, 2560, 1440);

        DesktopContourResult contour = ContourBuilder.BuildMultiMonitor([left, right], [], 145);

        Assert.NotEmpty(contour.Loops);
        Assert.False(contour.IsMaximizedFallback);
        List<BoundarySegment> segs = [.. contour.Loops.SelectMany(l => l.Segments)];
        Assert.Contains(segs, s => Math.Min(s.X1, s.X2) < 0);
    }

    [Fact]
    public void NoEmptyArea_FallsBackToWorkAreaRing()
    {
        DesktopContourResult contour = ContourBuilder.BuildMultiMonitor(
            [Screen], [Win(0, 0, 1920, 1080, 0, 401)], 145);

        Assert.True(contour.IsMaximizedFallback);
        _ = Assert.Single(contour.Loops);
        Assert.All(contour.Loops[0].Segments, s => Assert.Equal(IntPtr.Zero, s.OwnerHwnd));
    }

    [Fact]
    public void FindClosest_ReturnsNearestContourPoint()
    {
        DesktopContourResult contour = ContourBuilder.BuildMultiMonitor(
            [Screen], [Win(300, 200, 800, 600, 1, 501)], 145);

        ContourHit? hit = ContourBuilder.FindClosest(contour, 500, 700);

        Assert.NotNull(hit);
        Assert.Equal(100d, hit!.Value.Distance, 1d);
        Assert.Equal(600d, hit.Value.Y, 0.5);
    }

    [Fact]
    public void RayDown_HitsNearestFloorBelow()
    {
        DesktopContourResult contour = ContourBuilder.BuildMultiMonitor(
            [Screen], [Win(300, 200, 800, 600, 1, 601)], 145);

        ContourRayHit? onWindowTop = ContourBuilder.RayDown(contour, 500, 100);
        Assert.NotNull(onWindowTop);
        Assert.Equal(200d, onWindowTop!.Value.Y, 0.5);

        ContourRayHit? onScreenBottom = ContourBuilder.RayDown(contour, 100, 500);
        Assert.NotNull(onScreenBottom);
        Assert.Equal(1080d, onScreenBottom!.Value.Y, 0.5);
    }

    [Fact]
    public void Loops_AreClosedAndContinuous()
    {
        DesktopContourResult contour = ContourBuilder.BuildMultiMonitor(
            [Screen], [Win(300, 200, 800, 600, 1, 701)], 145);

        Assert.NotEmpty(contour.Loops);
        foreach (BoundaryLoop loop in contour.Loops)
        {
            Assert.True(loop.Segments.Count >= 4, "环至少由 4 段构成。");
            Assert.True(loop.TotalLength > 0, "环里程必须为正。");

            for (int i = 0; i < loop.Segments.Count; i++)
            {
                BoundarySegment cur = loop.Segments[i];
                BoundarySegment next = loop.Segments[(i + 1) % loop.Segments.Count];
                Assert.Equal((cur.X2, cur.Y2), (next.X1, next.Y1));
            }
        }
    }

    [Fact]
    public void PointAtDistance_WrapsAroundLoopLength()
    {
        DesktopContourResult contour = ContourBuilder.BuildMultiMonitor(
            [Screen], [Win(300, 200, 800, 600, 1, 801)], 145);

        BoundaryLoop loop = contour.Loops[0];
        (double X, double Y) atZero = loop.PointAtDistance(0);
        (double X, double Y) atFull = loop.PointAtDistance(loop.TotalLength);
        (double X, double Y) atWrapped = loop.PointAtDistance(loop.TotalLength + 10);

        Assert.Equal(atZero.X, atFull.X, 0.5);
        Assert.Equal(atZero.Y, atFull.Y, 0.5);
        Assert.Equal(loop.PointAtDistance(10).X, atWrapped.X, 0.5);
        Assert.Equal(loop.PointAtDistance(10).Y, atWrapped.Y, 0.5);
    }
}
