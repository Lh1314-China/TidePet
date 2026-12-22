using System.Text.Json;

namespace TidePet.Core.Tests;

using TidePet.Content;

/// <summary>clips 解析、时间线步进、角色包加载与占位回退（方案 §6.1 时间线项）。</summary>
public class ContentTests
{
    private const string SampleClipsJson = """
        {
          "schemaVersion": 1,
          "clips": {
            "crawl": {
              "file": "clips/crawl.png",
              "category": "crawl",
              "frameWidth": 180,
              "frameHeight": 240,
              "cols": 3,
              "frameCount": 3,
              "durationsMs": [120, 120, 120],
              "loop": true,
              "heightRatioToStanding": 1.0
            },
            "toast_2": {
              "category": "toast",
              "tier": 2,
              "file": "clips/toast_2.png",
              "frameWidth": 180,
              "frameHeight": 260,
              "cols": 4,
              "frameCount": 4,
              "durationsMs": [160, 160, 160, 160],
              "loop": false,
              "holdLast": true
            }
          }
        }
        """;

    [Fact]
    public void Parser_ReadsValidClips()
    {
        ClipParseResult result = ClipsJsonParser.Parse(SampleClipsJson);

        Assert.True(result.Success, string.Join(" | ", result.Errors));
        Assert.Equal(2, result.Clips.Count);

        ClipDefinition crawl = result.Clips.Single(c => c.Id == "crawl");
        Assert.Equal(ClipCategory.Crawl, crawl.Category);
        Assert.Equal(3, crawl.FrameCount);
        Assert.True(crawl.Loop);

        ClipDefinition toast = result.Clips.Single(c => c.Id == "toast_2");
        Assert.Equal(ClipCategory.Toast, toast.Category);
        Assert.Equal(2, toast.Tier);
        Assert.True(toast.HoldLast);
    }

    [Fact]
    public void Parser_RejectsOversizedFrame()
    {
        ClipParseResult result = ClipsJsonParser.Parse(
            """{"schemaVersion":1,"clips":{"big":{"file":"a.png","category":"crawl","frameWidth":2000,"frameHeight":240,"cols":1,"frameCount":1}}}""");

        Assert.False(result.Success);
        Assert.Contains(result.Errors, e => e.Contains("1024", StringComparison.Ordinal));
    }

    [Fact]
    public void Parser_RejectsDurationCountMismatch()
    {
        ClipParseResult result = ClipsJsonParser.Parse(
            """{"schemaVersion":1,"clips":{"c":{"file":"a.png","category":"crawl","frameWidth":10,"frameHeight":10,"cols":3,"frameCount":3,"durationsMs":[120,120]}}}""");

        Assert.False(result.Success);
        Assert.Contains(result.Errors, e => e.Contains("durationsMs", StringComparison.Ordinal));
    }

    [Fact]
    public void Parser_RejectsUnknownCategory()
    {
        ClipParseResult result = ClipsJsonParser.Parse(
            """{"schemaVersion":1,"clips":{"x":{"file":"a.png","category":"nope","frameWidth":10,"frameHeight":10,"cols":1,"frameCount":1}}}""");

        Assert.False(result.Success);
        Assert.Contains(result.Errors, e => e.Contains("category", StringComparison.Ordinal));
    }

    [Fact]
    public void Timeline_StepsThroughFrames_AndHonoursHoldLast()
    {
        ClipDefinition clip = new()
        {
            Id = "t",
            File = "t.png",
            Category = ClipCategory.Toast,
            FrameWidth = 10,
            FrameHeight = 10,
            Cols = 3,
            FrameCount = 3,
            DurationsMs = [120, 120, 120],
            Loop = false,
            HoldLast = true,
        };

        Assert.Equal(0, ClipTimeline.Evaluate(clip, 0).FrameIndex);
        Assert.Equal(0, ClipTimeline.Evaluate(clip, 100).FrameIndex);
        Assert.Equal(1, ClipTimeline.Evaluate(clip, 130).FrameIndex);
        Assert.Equal(2, ClipTimeline.Evaluate(clip, 250).FrameIndex);

        ClipFrame finished = ClipTimeline.Evaluate(clip, 360);
        Assert.True(finished.Finished);
        Assert.Equal(2, finished.FrameIndex);
        Assert.Equal(360, ClipTimeline.TotalDurationMs(clip));
    }

    [Fact]
    public void Timeline_LoopsBackToFirstFrame()
    {
        ClipDefinition clip = new()
        {
            Id = "l",
            File = "l.png",
            Category = ClipCategory.Crawl,
            FrameWidth = 10,
            FrameHeight = 10,
            Cols = 3,
            FrameCount = 3,
            DurationsMs = [120, 120, 120],
            Loop = true,
        };

        Assert.Equal(0, ClipTimeline.Evaluate(clip, 360).FrameIndex);
        Assert.False(ClipTimeline.Evaluate(clip, 360).Finished);
        Assert.Equal(1, ClipTimeline.Evaluate(clip, 480).FrameIndex);
    }

    [Fact]
    public void Residency_EvictsIdleEntriesButKeepsActiveClip()
    {
        ClipResidency<string> residency = new(idleSeconds: 5);

        _ = residency.GetOrLoad("a", 0, () => "A");
        _ = residency.GetOrLoad("b", 0, () => "B");
        Assert.Equal(2, residency.Count);

        IReadOnlyList<string> evicted = residency.EvictIdle(6, keepClipId: "a");

        Assert.Single(evicted);
        Assert.Equal("B", evicted[0]);
        Assert.Equal(1, residency.Count);
    }

    [Fact]
    public void PlaceholderPack_SatisfiesRequiredMinimums()
    {
        CharacterPack pack = PlaceholderPack.Create();

        Assert.True(pack.IsPlaceholder);
        Assert.NotNull(pack.CrawlClip);
        Assert.Equal(PlaceholderPack.PlaceholderStandingHeightPx, pack.StandingHeightPx);
        Assert.True(pack.GetByCategory(ClipCategory.Music).Count >= CharacterPackLoader.RequiredMusicClips);
        Assert.True(pack.GetByCategory(ClipCategory.Toast).Count >= CharacterPackLoader.RequiredToastClips);
        Assert.True(pack.GetByCategory(ClipCategory.Result).Count >= CharacterPackLoader.RequiredResultClips);
        Assert.All(pack.Clips.Where(c => c.Category == ClipCategory.Toast), c => Assert.InRange(c.Tier, 1, 3));
    }

    [Fact]
    public void Loader_LoadsValidPackFromDisk()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tidepet-pack-" + Guid.NewGuid().ToString("N"));
        string packDir = Path.Combine(dir, "original_01");
        Directory.CreateDirectory(Path.Combine(packDir, "clips"));
        File.WriteAllText(Path.Combine(packDir, CharacterPackLoader.ManifestFileName), """
            {"schemaVersion":1,"id":"original_01","displayName":"测试角色·甲","author":"tester","version":"1.0.0","standingHeightPx":160,"anchor":"bottom-center"}
            """);
        File.WriteAllText(Path.Combine(packDir, CharacterPackLoader.ClipsFileName), BuildValidClipsJson());

        (CharacterPack? pack, IReadOnlyList<string> errors) = CharacterPackLoader.LoadFromDirectory(packDir);

        Assert.Empty(errors);
        Assert.NotNull(pack);
        Assert.Equal("original_01", pack!.Id);
        Assert.Equal("测试角色·甲", pack.DisplayName);
        Assert.False(pack.IsPlaceholder);
        Assert.Equal(160, pack.StandingHeightPx);

        Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public void Loader_RejectsPackMissingCrawl()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tidepet-badpack-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, CharacterPackLoader.ManifestFileName), """{"id":"broken","displayName":"坏包"}""");
        File.WriteAllText(Path.Combine(dir, CharacterPackLoader.ClipsFileName),
            """{"schemaVersion":1,"clips":{"dance":{"file":"a.png","category":"music","frameWidth":10,"frameHeight":10,"cols":1,"frameCount":1}}}""");

        (CharacterPack? pack, IReadOnlyList<string> errors) = CharacterPackLoader.LoadFromDirectory(dir);

        Assert.Null(pack);
        Assert.Contains(errors, e => e.Contains("crawl", StringComparison.Ordinal));

        Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public void Resolver_ReturnsNullWhenNoPackPresent()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tidepet-emptypack-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);

        CharacterPack? pack = CharacterPackLoader.ResolveActivePack(dir, null);

        Assert.Null(pack);
        Directory.Delete(dir, recursive: true);
    }

    private static string BuildValidClipsJson()
    {
        Dictionary<string, object> clips = new(StringComparer.Ordinal)
        {
            ["crawl"] = ClipEntry("clips/crawl.png", "crawl", frameCount: 3, durationMs: 120, loop: true),
        };

        for (int i = 1; i <= 2; i++)
        {
            clips[$"dance_{i}"] = ClipEntry($"clips/dance_{i}.png", "music", frameCount: 2, durationMs: 220, loop: true, beatsPerCycle: 1);
        }

        for (int tier = 1; tier <= 3; tier++)
        {
            clips[$"toast_{tier}"] = ClipEntry($"clips/toast_{tier}.png", "toast", frameCount: 3, durationMs: 160, loop: false, holdLast: true, tier: tier);
            clips[$"result_{tier}_good"] = ClipEntry($"clips/r_{tier}_good.png", "result", frameCount: 3, durationMs: 180, loop: false, holdLast: true, tier: tier, mood: "good");
            clips[$"result_{tier}_bad"] = ClipEntry($"clips/r_{tier}_bad.png", "result", frameCount: 3, durationMs: 180, loop: false, holdLast: true, tier: tier, mood: "bad");
        }

        Dictionary<string, object> root = new(StringComparer.Ordinal)
        {
            ["schemaVersion"] = 1,
            ["clips"] = clips,
        };

        return JsonSerializer.Serialize(root);
    }

    private static Dictionary<string, object> ClipEntry(
        string file,
        string category,
        int frameCount,
        int durationMs,
        bool loop,
        bool holdLast = false,
        int tier = 0,
        string? mood = null,
        int beatsPerCycle = 0)
    {
        Dictionary<string, object> entry = new(StringComparer.Ordinal)
        {
            ["file"] = file,
            ["category"] = category,
            ["frameWidth"] = 180,
            ["frameHeight"] = 240,
            ["cols"] = frameCount,
            ["frameCount"] = frameCount,
            ["durationsMs"] = Enumerable.Repeat(durationMs, frameCount).ToArray(),
            ["loop"] = loop,
        };

        if (holdLast)
        {
            entry["holdLast"] = true;
        }

        if (tier > 0)
        {
            entry["tier"] = tier;
        }

        if (mood is not null)
        {
            entry["mood"] = mood;
        }

        if (beatsPerCycle > 0)
        {
            entry["beatsPerCycle"] = beatsPerCycle;
        }

        return entry;
    }
}
