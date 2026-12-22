namespace TidePet.Core.Tests;

using TidePet.Content;
using TidePet.Geometry;
using TidePet.Settings;
using TidePet.Simulation;

/// <summary>状态机测试（方案 §6.1 状态机项）。</summary>
public class SimulationTests
{
    private static readonly PixelRect Screen = new(0, 0, 1920, 1080);

    [Fact]
    public void Crawl_MovesAlongContourAfterIntro()
    {
        PetController pet = new(PlaceholderPack.Create(), new Random(1));
        PetEnvironment env = Env();

        for (int i = 0; i < 60; i++)
        {
            pet.Tick(0.05, env);
        }

        Assert.Equal(PetState.Crawl, pet.State);

        double x0 = pet.AnchorX;
        double y0 = pet.AnchorY;
        for (int i = 0; i < 20; i++)
        {
            pet.Tick(0.05, env);
        }

        double moved = Math.Abs(pet.AnchorX - x0) + Math.Abs(pet.AnchorY - y0);
        Assert.True(moved > 1d, $"爬行应产生位移，实际 {moved}。");
    }

    [Fact]
    public void Drag_StartsOnlyAfterSixPixelThreshold()
    {
        PetController pet = new(PackWithoutIntro(), new Random(1));
        PetEnvironment env = Env();

        pet.Tick(0.02, env);
        Assert.Equal(PetState.Crawl, pet.State);

        pet.PointerDown(500, 650);
        pet.PointerMove(504, 650, 10);
        Assert.Equal(PetState.Crawl, pet.State);

        pet.PointerMove(510, 650, 20);
        Assert.Equal(PetState.Drag, pet.State);
    }

    [Fact]
    public void PointerUp_FastReleaseEntersFall()
    {
        PetController pet = new(PackWithoutIntro(), new Random(1));
        pet.PointerDown(500, 500);
        pet.PointerMove(900, 500, 20);
        pet.PointerMove(1400, 500, 40);
        pet.PointerUp(2000, 500, 60);

        Assert.Equal(PetState.Fall, pet.State);
    }

    [Fact]
    public void PointerUp_SlowReleaseSnapsBackToCrawl()
    {
        PetController pet = new(PackWithoutIntro(), new Random(1));
        PetEnvironment env = Env();
        pet.Tick(0.02, env);

        // 窗口下边 y=600；松手点 (509,650) 距轮廓 50px，在吸附半径（160×0.85=136）内。
        pet.PointerDown(500, 650);
        pet.PointerMove(508, 650, 10);
        pet.PointerUp(509, 650, 100);

        Assert.Equal(PetState.Crawl, pet.State);
    }

    [Fact]
    public void Fall_LandsThenDizzyThenBackToCrawl()
    {
        PetController pet = new(PackWithoutIntro(), new Random(1));
        PetEnvironment env = Env();

        pet.PointerDown(500, 400);
        pet.PointerMove(1000, 300, 20);
        pet.PointerUp(1500, 250, 60);
        Assert.Equal(PetState.Fall, pet.State);

        int guard = 0;
        while (pet.State == PetState.Fall && guard++ < 400)
        {
            pet.Tick(0.02, env);
        }

        Assert.Equal(PetState.Dizzy, pet.State);

        guard = 0;
        while (pet.State == PetState.Dizzy && guard++ < 400)
        {
            pet.Tick(0.02, env);
        }

        Assert.Equal(PetState.Crawl, pet.State);
    }

    [Fact]
    public void Dizzy_SquashRecoversOverTime()
    {
        PetController pet = new(PackWithoutIntro(), new Random(1));
        PetEnvironment env = Env();

        pet.PointerDown(500, 400);
        pet.PointerMove(1000, 300, 20);
        pet.PointerUp(1500, 250, 60);

        int guard = 0;
        while (pet.State == PetState.Fall && guard++ < 400)
        {
            pet.Tick(0.01, env);
        }

        Assert.Equal(PetState.Dizzy, pet.State);
        Assert.True(pet.Snapshot.SquashX >= 1.0, "落地瞬间应处于压扁状态。");
        Assert.True(pet.Snapshot.DizzyIntensity > 0, "Dizzy 态应输出眩晕强度。");
    }

    [Fact]
    public void Call_TimesOutAfterFiftyFiveSeconds()
    {
        PetController pet = new(PackWithoutIntro(), new Random(1));
        PetEnvironment env = new()
        {
            Contour = Contour(),
            Settings = new AppSettings { EventsEnabled = true, EventIntervalMinSec = 0, EventIntervalMaxSec = 0 },
        };

        pet.Tick(0.02, env);
        pet.RandomRelocate();
        pet.Tick(0.02, env);
        Assert.Equal(PetState.Call, pet.State);

        int guard = 0;
        while (pet.State == PetState.Call && guard++ < 2000)
        {
            pet.Tick(0.1, env);
        }

        Assert.Equal(PetState.Crawl, pet.State);
    }

    [Fact]
    public void DrinkTier_UsesThresholdsAndResetsDaily()
    {
        PetController pet = new(PackWithoutIntro(), new Random(1));
        AppSettings settings = new() { DrinkTier2At = 4, DrinkTier3At = 7, EventsEnabled = false };
        PetEnvironment day1 = new()
        {
            Contour = Contour(),
            Settings = settings,
            LocalNow = new DateTime(2026, 12, 22, 20, 0, 0),
        };

        pet.Tick(0.02, day1);
        for (int i = 0; i < 4; i++)
        {
            pet.InteractFromMenu();
            pet.Tick(0.02, day1);
        }

        Assert.Equal(4, pet.DrinksToday);
        Assert.Equal(2, pet.CurrentToastTier);

        for (int i = 0; i < 3; i++)
        {
            pet.InteractFromMenu();
            pet.Tick(0.02, day1);
        }

        Assert.Equal(7, pet.DrinksToday);
        Assert.Equal(3, pet.CurrentToastTier);

        PetEnvironment day2 = new()
        {
            Contour = Contour(),
            Settings = settings,
            LocalNow = new DateTime(2026, 12, 23, 0, 5, 0),
        };
        pet.Tick(0.02, day2);

        Assert.Equal(0, pet.DrinksToday);
    }

    [Fact]
    public void Snapshot_ReflectsSettingsAndCrop()
    {
        PetController pet = new(PackWithoutIntro(), new Random(1));
        PetEnvironment env = new()
        {
            Contour = Contour(),
            Settings = new AppSettings
            {
                PetHeightPx = 200,
                Opacity = 0.5,
                Brightness = 1.2,
                CrawlBottomCropPercent = 30,
            },
        };

        pet.Tick(0.02, env);
        PetRenderSnapshot snapshot = pet.Snapshot;

        Assert.Equal(0.5d, snapshot.Opacity);
        Assert.Equal(1.2d, snapshot.Brightness);
        Assert.Equal(0.3d, snapshot.BottomCropRatio, 0.001);
        Assert.Equal(200d, snapshot.RenderHeight, 0.5);
        Assert.Equal(PetState.Crawl, snapshot.State);
    }

    [Fact]
    public void RequestExit_CompletesAfterOutro()
    {
        PetController pet = new(PlaceholderPack.Create(), new Random(1));
        PetEnvironment env = Env();

        for (int i = 0; i < 60; i++)
        {
            pet.Tick(0.05, env);
        }

        pet.RequestExit();
        Assert.Equal(PetState.Outro, pet.State);

        int guard = 0;
        while (!pet.ExitCompleted && guard++ < 400)
        {
            pet.Tick(0.02, env);
        }

        Assert.True(pet.ExitCompleted);
    }

    [Fact]
    public void TurnAround_FlipsDirection()
    {
        PetController pet = new(PackWithoutIntro(), new Random(1));
        PetEnvironment env = Env();

        pet.Tick(0.02, env);
        Assert.False(pet.Snapshot.FlipHorizontal);

        pet.TurnAround();
        pet.Tick(0.02, env);
        Assert.True(pet.Snapshot.FlipHorizontal);
    }

    [Fact]
    public void Crawl_StartAtBottom_BeginsOnFloorInsteadOfOrigin()
    {
        PetController pet = new(PlaceholderPack.Create(), new Random(1), startAtBottom: true);
        PetEnvironment env = Env();

        for (int i = 0; i < 60; i++)
        {
            pet.Tick(0.05, env);
        }

        Assert.Equal(PetState.Crawl, pet.State);
        Assert.True(pet.AnchorX > 0d, $"不应贴在屏幕左上角原点，实际 x={pet.AnchorX}。");
        Assert.True(pet.AnchorY > 0d, $"不应贴在屏幕左上角原点，实际 y={pet.AnchorY}。");
    }

    [Fact]
    public void TurnAround_OnFloor_KeepsUprightRotation()
    {
        PetController pet = new(PackWithoutIntro(), new Random(1), startAtBottom: true);
        PetEnvironment env = Env();

        pet.Tick(0.02, env);
        Assert.Equal(PetState.Crawl, pet.State);
        Assert.Equal(0d, pet.Snapshot.RotationDeg);

        pet.TurnAround();
        pet.Tick(0.02, env);
        Assert.True(pet.Snapshot.FlipHorizontal);
        // 掉头只镜像，不应把地面上的角色转成头朝下。
        Assert.Equal(0d, pet.Snapshot.RotationDeg);
    }

    [Fact]
    public void Crawl_OnScreenBorders_RotatesBodyIntoWorkArea()
    {
        PetEnvironment env = new()
        {
            Contour = ContourBuilder.BuildMultiMonitor([Screen], [], 145),
            Settings = new AppSettings { EventsEnabled = false },
        };

        int checkedBorders = 0;
        for (int seed = 0; seed < 300; seed++)
        {
            PetController pet = new(PackWithoutIntro(), new Random(seed));
            pet.Tick(0.02, env);
            pet.RandomRelocate();
            pet.Tick(0.02, env);
            PetRenderSnapshot s = pet.Snapshot;
            Assert.Equal(PetState.Crawl, s.State);

            double left = s.AnchorX - Screen.Left;
            double right = Screen.Right - s.AnchorX;
            double top = s.AnchorY - Screen.Top;
            double bottom = Screen.Bottom - s.AnchorY;
            double[] d = [left, right, top, bottom];
            int nearest = 0;
            for (int k = 1; k < 4; k++)
            {
                if (d[k] < d[nearest])
                {
                    nearest = k;
                }
            }

            if (d[nearest] > 12d)
            {
                continue;
            }

            double second = double.MaxValue;
            for (int k = 0; k < 4; k++)
            {
                if (k != nearest && d[k] < second)
                {
                    second = d[k];
                }
            }

            if (second < 12d)
            {
                continue; // 角落处两条边都在容差内，归属不确定，跳过
            }

            double expected = nearest switch
            {
                0 => 90d,   // 屏幕左边界（LeftWall）：身体朝右伸进屏幕
                1 => -90d,  // 屏幕右边界（RightWall）：身体朝左伸进屏幕
                2 => 180d,  // 屏幕上边界（Ceiling）：身体朝下
                _ => 0d,    // 屏幕下边界（Floor）：身体朝上
            };
            Assert.Equal(expected, s.RotationDeg);
            checkedBorders++;
        }

        Assert.True(checkedBorders > 50, $"应抽样覆盖到屏幕四条边界，实际 {checkedBorders} 次。");
    }

    private static PetEnvironment Env(AppSettings? settings = null) => new()
    {
        Contour = Contour(),
        Settings = settings ?? new AppSettings { EventsEnabled = false },
    };

    private static DesktopContourResult Contour()
    {
        TrackedWindow window = new()
        {
            Bounds = new PixelRect(300, 200, 800, 600),
            ZOrder = 1,
            Hwnd = (IntPtr)1,
        };

        return ContourBuilder.BuildMultiMonitor([Screen], [window], 145);
    }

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
