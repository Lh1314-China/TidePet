namespace TidePet.Core.Tests;

using TidePet.Content;
using TidePet.Geometry;
using TidePet.Settings;
using TidePet.Simulation;

/// <summary>窗口位移跟随、猛晃检测与脚下窗口失足测试（方案 §D2 / §D3）。</summary>
public class WindowMotionTests
{
    private static readonly PixelRect Screen = new(0, 0, 1920, 1080);

    private static readonly PixelRect BaseWindow = new(300, 200, 800, 1080);

    [Fact]
    public void Advance_ReportsWindowShift()
    {
        WindowMotionTracker tracker = new();

        _ = tracker.Advance([WindowAt(BaseWindow)], 0);

        WindowMotionSnapshot snapshot = tracker.Advance([WindowAt(new PixelRect(340, 210, 840, 1090))], 55);

        Assert.True(snapshot.TryGetDelta((IntPtr)1, out WindowMotionDelta delta));
        Assert.Equal(40, delta.DeltaX);
        Assert.Equal(10, delta.DeltaY);
        Assert.False(delta.Resized);
    }

    [Fact]
    public void Advance_ReportsResize()
    {
        WindowMotionTracker tracker = new();

        _ = tracker.Advance([WindowAt(BaseWindow)], 0);

        WindowMotionSnapshot snapshot = tracker.Advance([WindowAt(new PixelRect(300, 200, 900, 600))], 55);

        Assert.True(snapshot.TryGetDelta((IntPtr)1, out WindowMotionDelta delta));
        Assert.Equal(0, delta.DeltaX);
        Assert.True(delta.Resized);
    }

    [Fact]
    public void Advance_DetectsShakeWithinWindow()
    {
        WindowMotionTracker tracker = new();

        _ = tracker.Advance([WindowAt(BaseWindow)], 0);

        bool shaken = false;
        double nowMs = 40d;
        foreach (int offset in new[] { -20, 20, -20, 20 })
        {
            PixelRect moved = new(BaseWindow.Left + offset, BaseWindow.Top, BaseWindow.Right + offset, BaseWindow.Bottom);
            WindowMotionSnapshot snapshot = tracker.Advance([WindowAt(moved)], nowMs);
            shaken |= snapshot.IsShaken((IntPtr)1);
            nowMs += 40d;
        }

        Assert.True(shaken, "300ms 内位移方向反转 ≥3 次应判定为猛晃。");
    }

    [Fact]
    public void Advance_IgnoresTinyMovementForShake()
    {
        WindowMotionTracker tracker = new();

        _ = tracker.Advance([WindowAt(BaseWindow)], 0);

        bool shaken = false;
        double nowMs = 40d;
        foreach (int offset in new[] { -2, 2, -2, 2 })
        {
            PixelRect moved = new(BaseWindow.Left + offset, BaseWindow.Top, BaseWindow.Right + offset, BaseWindow.Bottom);
            WindowMotionSnapshot snapshot = tracker.Advance([WindowAt(moved)], nowMs);
            shaken |= snapshot.IsShaken((IntPtr)1);
            nowMs += 40d;
        }

        Assert.False(shaken, "2px 级抖动不应判定为猛晃。");
    }

    [Fact]
    public void Advance_TreatsReappearedWindowAsNew()
    {
        WindowMotionTracker tracker = new();

        _ = tracker.Advance([WindowAt(BaseWindow)], 0);
        _ = tracker.Advance([], 55);

        WindowMotionSnapshot snapshot = tracker.Advance([WindowAt(new PixelRect(900, 300, 1400, 700))], 110);

        Assert.False(snapshot.TryGetDelta((IntPtr)1, out _));
    }

    [Fact]
    public void Crawl_FollowsFloorWindowShift()
    {
        PetController pet = new(PackWithoutIntro(), new Random(1));
        AppSettings settings = FastCrawlSettings();

        PixelRect movedWindow = new(0, 200, 600, 1080);
        (WindowMotionSnapshot first, WindowMotionSnapshot second) = TwoFrames(BaseWindow, movedWindow);

        PetEnvironment env = new()
        {
            Contour = Contour(BaseWindow),
            Settings = settings,
            Motion = first,
        };

        int guard = 0;
        while (guard++ < 4000 && !OnWindowTopEdge(pet))
        {
            pet.Tick(0.05, env);
        }

        Assert.True(OnWindowTopEdge(pet), "占位团子应能爬到窗口上边（靠右端）。");

        double before = pet.AnchorX;

        PetEnvironment shifted = new()
        {
            Contour = Contour(movedWindow),
            Settings = settings,
            Motion = second,
        };
        pet.Tick(0.05, shifted);

        Assert.True(pet.AnchorX < before - 60d, $"窗口左移 300px 后锚点应跟随，实际 {before} → {pet.AnchorX}。");
    }

    [Fact]
    public void Crawl_DropsWhenFloorWindowVanishes()
    {
        PetController pet = new(PackWithoutIntro(), new Random(1));
        AppSettings settings = FastCrawlSettings();

        PixelRect otherWindow = new(1200, 100, 1700, 500);
        PetEnvironment env = new()
        {
            Contour = Contour(BaseWindow, otherWindow),
            Settings = settings,
            Motion = Tracked(WindowAt(BaseWindow), WindowAt(otherWindow, 2)),
        };

        int guard = 0;
        while (guard++ < 4000 && pet.FloorOwnerHwnd != (IntPtr)1)
        {
            pet.Tick(0.05, env);
        }

        Assert.Equal((IntPtr)1, pet.FloorOwnerHwnd);

        // 脚下窗口被关闭/最小化：本帧窗口列表里不再有它（但仍有其它可见窗口）。
        PetEnvironment vanished = new()
        {
            Contour = Contour(otherWindow),
            Settings = settings,
            Motion = Tracked(WindowAt(otherWindow, 2)),
        };
        pet.Tick(0.05, vanished);

        Assert.Equal(PetState.Fall, pet.State);
    }

    [Fact]
    public void Crawl_DropsWhenFloorWindowShaken()
    {
        PetController pet = new(PackWithoutIntro(), new Random(1));
        AppSettings settings = FastCrawlSettings();

        PixelRect otherWindow = new(1200, 100, 1700, 500);
        PetEnvironment env = new()
        {
            Contour = Contour(BaseWindow, otherWindow),
            Settings = settings,
            Motion = Tracked(WindowAt(BaseWindow), WindowAt(otherWindow, 2)),
        };

        int guard = 0;
        while (guard++ < 4000 && pet.FloorOwnerHwnd != (IntPtr)1)
        {
            pet.Tick(0.05, env);
        }

        Assert.Equal((IntPtr)1, pet.FloorOwnerHwnd);

        // 窗口还在，但本帧被判定为猛晃。
        PetEnvironment shaken = new()
        {
            Contour = Contour(BaseWindow, otherWindow),
            Settings = settings,
            Motion = new WindowMotionSnapshot
            {
                VisibleWindows = Tracked(WindowAt(BaseWindow), WindowAt(otherWindow, 2)).VisibleWindows,
                ShakenWindows = [(IntPtr)1],
            },
        };
        pet.Tick(0.05, shaken);

        Assert.Equal(PetState.Fall, pet.State);
    }

    [Fact]
    public void Crawl_IgnoresFloorTrackingWhenMotionMissing()
    {
        PetController pet = new(PackWithoutIntro(), new Random(1));
        AppSettings settings = FastCrawlSettings();
        PetEnvironment env = new()
        {
            Contour = Contour(BaseWindow),
            Settings = settings,
        };

        int guard = 0;
        while (guard++ < 4000 && pet.FloorOwnerHwnd != (IntPtr)1)
        {
            pet.Tick(0.05, env);
        }

        Assert.Equal((IntPtr)1, pet.FloorOwnerHwnd);
        Assert.Equal(PetState.Crawl, pet.State);
    }

    private static bool OnWindowTopEdge(PetController pet) =>
        pet.FloorOwnerHwnd == (IntPtr)1
        && pet.AnchorY > 195d
        && pet.AnchorY < 205d
        && pet.AnchorX > 700d
        && pet.AnchorX < 800d;

    private static AppSettings FastCrawlSettings() => new()
    {
        EventsEnabled = false,
        RandomTurnEnabled = false,
        CrawlSpeedPxPerSec = 600,
    };

    private static (WindowMotionSnapshot First, WindowMotionSnapshot Second) TwoFrames(PixelRect before, PixelRect after)
    {
        WindowMotionTracker tracker = new();
        WindowMotionSnapshot first = tracker.Advance([WindowAt(before)], 0);
        WindowMotionSnapshot second = tracker.Advance([WindowAt(after)], 55);
        return (first, second);
    }

    private static WindowMotionSnapshot Tracked(params TrackedWindow[] windows)
    {
        Dictionary<IntPtr, PixelRect> visible = new(windows.Length);
        for (int i = 0; i < windows.Length; i++)
        {
            visible[windows[i].Hwnd] = windows[i].Bounds;
        }

        return new WindowMotionSnapshot { VisibleWindows = visible };
    }

    private static TrackedWindow WindowAt(PixelRect bounds, int hwnd = 1) => new()
    {
        Hwnd = (IntPtr)hwnd,
        Bounds = bounds,
        ZOrder = 1,
    };

    private static DesktopContourResult Contour(params PixelRect[] windowBounds) =>
        ContourBuilder.BuildMultiMonitor([Screen], [.. windowBounds.Select((bounds, index) => new TrackedWindow
        {
            Bounds = bounds,
            ZOrder = index + 1,
            Hwnd = (IntPtr)(index + 1),
        })], 145);

    private static CharacterPack PackWithoutIntro()
    {
        CharacterPack basePack = PlaceholderPack.Create();
        return new CharacterPack
        {
            Id = basePack.Id,
            DisplayName = basePack.DisplayName,
            Author = basePack.Author,
            Version = basePack.Version,
            StandingHeightPx = basePack.StandingHeightPx,
            Clips = [.. basePack.Clips.Where(c => c.Category != ClipCategory.Intro)],
            IsPlaceholder = true,
        };
    }
}
