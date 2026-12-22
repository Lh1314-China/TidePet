using System.Text.Json;

namespace TidePet.Content;

/// <summary>一个角色包（<c>characters/&lt;id&gt;/</c>）；引擎不硬编码任何角色名与尺寸。</summary>
public sealed class CharacterPack
{
    public required string Id { get; init; }

    public required string DisplayName { get; init; }

    public string Author { get; init; } = string.Empty;

    public string Version { get; init; } = string.Empty;

    /// <summary>角色站立身高（美术原始像素），渲染身高由设置项换算。</summary>
    public int StandingHeightPx { get; init; } = Settings.SettingsDefaults.PetHeightPx;

    public string Anchor { get; init; } = "bottom-center";

    public string PackDirectory { get; init; } = string.Empty;

    public IReadOnlyList<ClipDefinition> Clips { get; init; } = [];

    public IReadOnlyList<string> Warnings { get; init; } = [];

    public bool IsPlaceholder { get; init; }

    public ClipDefinition? CrawlClip => Clips.FirstOrDefault(c => c.Category == ClipCategory.Crawl);

    public ClipDefinition? GetFirst(ClipCategory category) => Clips.FirstOrDefault(c => c.Category == category);

    public IReadOnlyList<ClipDefinition> GetByCategory(ClipCategory category) =>
        [.. Clips.Where(c => c.Category == category)];

    public ClipDefinition? GetToast(int tier) =>
        Clips.FirstOrDefault(c => c.Category == ClipCategory.Toast && c.Tier == tier)
        ?? Clips.FirstOrDefault(c => c.Category == ClipCategory.Toast);

    public ClipDefinition? GetResult(int tier, string mood)
    {
        ArgumentException.ThrowIfNullOrEmpty(mood);

        return Clips.FirstOrDefault(c =>
                c.Category == ClipCategory.Result
                && c.Tier == tier
                && string.Equals(c.Mood, mood, StringComparison.OrdinalIgnoreCase))
            ?? Clips.FirstOrDefault(c =>
                c.Category == ClipCategory.Result
                && string.Equals(c.Mood, mood, StringComparison.OrdinalIgnoreCase))
            ?? Clips.FirstOrDefault(c => c.Category == ClipCategory.Result);
    }
}

/// <summary>角色包加载、校验与占位包回退（方案 §4.1 / §E1）。</summary>
public static class CharacterPackLoader
{
    public const string ManifestFileName = "character.json";

    public const string ClipsFileName = "clips.json";

    public const string ActiveMarkerFileName = "active.txt";

    public const int ManifestSchemaVersion = 1;

    public const int MaxPackBytes = 64 * 1024 * 1024;

    public const int RequiredMusicClips = 2;

    public const int RequiredToastClips = 3;

    public const int RequiredResultClips = 6;

    public static IReadOnlyList<string> ListPackDirectories(string charactersRoot)
    {
        if (string.IsNullOrWhiteSpace(charactersRoot) || !Directory.Exists(charactersRoot))
        {
            return [];
        }

        try
        {
            return [.. Directory
                .EnumerateDirectories(charactersRoot)
                .Where(d => !string.Equals(Path.GetFileName(d), PlaceholderPack.DirectoryName, StringComparison.Ordinal))
                .OrderBy(d => d, StringComparer.OrdinalIgnoreCase)];
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>依次尝试：设置项指定的包 → <c>active.txt</c> → 目录下第一个包；全部失败返回 null（调用方用占位包）。</summary>
    public static CharacterPack? ResolveActivePack(string charactersRoot, string? preferredId)
    {
        IReadOnlyList<string> packs = ListPackDirectories(charactersRoot);
        if (packs.Count == 0)
        {
            return null;
        }

        List<string> candidates = [];
        if (!string.IsNullOrWhiteSpace(preferredId))
        {
            string preferred = Path.Combine(charactersRoot, preferredId.Trim());
            if (Directory.Exists(preferred))
            {
                candidates.Add(preferred);
            }
        }

        string markerPath = Path.Combine(charactersRoot, ActiveMarkerFileName);
        if (File.Exists(markerPath))
        {
            try
            {
                foreach (string line in File.ReadAllLines(markerPath))
                {
                    string trimmed = line.Trim();
                    if (trimmed.Length == 0 || trimmed.StartsWith('#'))
                    {
                        continue;
                    }

                    string marked = Path.Combine(charactersRoot, trimmed);
                    if (Directory.Exists(marked) && !candidates.Contains(marked))
                    {
                        candidates.Add(marked);
                    }
                }
            }
            catch (IOException)
            {
                // active.txt 读取失败不致命，继续按目录顺序回退。
            }
            catch (UnauthorizedAccessException)
            {
                // 同上。
            }
        }

        foreach (string pack in packs)
        {
            if (!candidates.Contains(pack))
            {
                candidates.Add(pack);
            }
        }

        foreach (string candidate in candidates)
        {
            (CharacterPack? pack, IReadOnlyList<string> errors) = LoadFromDirectory(candidate);
            if (pack is not null && errors.Count == 0)
            {
                return pack;
            }
        }

        return null;
    }

    public static (CharacterPack? Pack, IReadOnlyList<string> Errors) LoadFromDirectory(string directory)
    {
        List<string> errors = [];
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return (null, ["角色包目录不存在。"]);
        }

        string manifestPath = Path.Combine(directory, ManifestFileName);
        string clipsPath = Path.Combine(directory, ClipsFileName);
        if (!File.Exists(manifestPath))
        {
            return (null, [$"缺少 {ManifestFileName}。"]);
        }

        if (!File.Exists(clipsPath))
        {
            return (null, [$"缺少 {ClipsFileName}。"]);
        }

        string id = Path.GetFileName(directory);
        string displayName = string.Empty;
        string author = string.Empty;
        string version = string.Empty;
        int standingHeight = Settings.SettingsDefaults.PetHeightPx;
        string anchor = "bottom-center";

        try
        {
            using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
            JsonElement root = manifest.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                errors.Add("character.json 根节点必须是对象。");
            }
            else
            {
                int schema = ReadInt(root, "schemaVersion", ManifestSchemaVersion);
                if (schema != ManifestSchemaVersion)
                {
                    errors.Add($"不支持的 schemaVersion：{schema}。");
                }

                id = ReadString(root, "id", id);
                displayName = ReadString(root, "displayName", id);
                author = ReadString(root, "author", string.Empty);
                version = ReadString(root, "version", string.Empty);
                standingHeight = ReadInt(root, "standingHeightPx", standingHeight);
                anchor = ReadString(root, "anchor", anchor);
            }
        }
        catch (JsonException ex)
        {
            errors.Add($"character.json 解析失败：{ex.Message}");
        }
        catch (IOException ex)
        {
            errors.Add($"character.json 读取失败：{ex.Message}");
        }

        if (string.IsNullOrWhiteSpace(id))
        {
            errors.Add("角色包 id 不能为空。");
        }

        if (standingHeight is < 16 or > 2048)
        {
            errors.Add($"standingHeightPx 超出合理范围：{standingHeight}。");
        }

        List<ClipDefinition> clips = [];
        try
        {
            ClipParseResult parsed = ClipsJsonParser.Parse(File.ReadAllText(clipsPath));
            errors.AddRange(parsed.Errors);
            clips.AddRange(parsed.Clips);
        }
        catch (IOException ex)
        {
            errors.Add($"clips.json 读取失败：{ex.Message}");
        }

        ValidateRequiredClips(clips, errors);

        long packBytes = DirectorySize(directory);
        if (packBytes > MaxPackBytes)
        {
            errors.Add($"角色包体积 {(packBytes / (1024 * 1024))}MB 超过 {MaxPackBytes / (1024 * 1024)}MB 上限。");
        }

        if (errors.Count > 0)
        {
            return (null, errors);
        }

        List<string> warnings = [];
        EnsureResultCoverage(clips, warnings);

        return (new CharacterPack
        {
            Id = id,
            DisplayName = displayName,
            Author = author,
            Version = version,
            StandingHeightPx = standingHeight,
            Anchor = anchor,
            PackDirectory = directory,
            Clips = clips,
            Warnings = warnings,
            IsPlaceholder = false,
        }, errors);
    }

    private static void ValidateRequiredClips(IReadOnlyList<ClipDefinition> clips, List<string> errors)
    {
        if (!clips.Any(c => c.Category == ClipCategory.Crawl))
        {
            errors.Add("缺少必填动画：crawl。");
        }

        if (clips.Count(c => c.Category == ClipCategory.Music) < RequiredMusicClips)
        {
            errors.Add($"必填动画 music 少于 {RequiredMusicClips} 条。");
        }

        if (clips.Count(c => c.Category == ClipCategory.Toast) < RequiredToastClips)
        {
            errors.Add($"必填动画 toast 少于 {RequiredToastClips} 条。");
        }

        if (clips.Count(c => c.Category == ClipCategory.Result) < RequiredResultClips)
        {
            errors.Add($"必填动画 result 少于 {RequiredResultClips} 条。");
        }
    }

    private static void EnsureResultCoverage(IReadOnlyList<ClipDefinition> clips, List<string> warnings)
    {
        for (int tier = 1; tier <= 3; tier++)
        {
            foreach (string mood in new[] { "good", "bad" })
            {
                bool covered = clips.Any(c =>
                    c.Category == ClipCategory.Result
                    && c.Tier == tier
                    && string.Equals(c.Mood, mood, StringComparison.OrdinalIgnoreCase));
                if (!covered)
                {
                    warnings.Add($"缺少 result tier={tier} mood={mood}，将回退到同类其它动画。");
                }
            }
        }
    }

    private static long DirectorySize(string directory)
    {
        long total = 0;
        try
        {
            foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                try
                {
                    total += new FileInfo(file).Length;
                }
                catch (IOException)
                {
                    // 单个文件取不到就跳过，不阻断整体校验。
                }
            }
        }
        catch (IOException)
        {
            // 目录枚举失败按 0 处理。
        }
        catch (UnauthorizedAccessException)
        {
            // 同上。
        }

        return total;
    }

    private static int ReadInt(JsonElement element, string name, int fallback) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int parsed)
            ? parsed
            : fallback;

    private static string ReadString(JsonElement element, string name, string fallback) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? fallback
            : fallback;
}

/// <summary>
/// 无角色素材时的代码绘制占位团子（方案 §E1 / §1）。
/// 这里只产出动画清单（程序化绘制，不读 PNG），实际绘制在 UI 层完成，保证底座独立运行。
/// </summary>
public static class PlaceholderPack
{
    public const string DirectoryName = "_placeholder";

    public const int PlaceholderStandingHeightPx = 160;

    public const int FrameWidth = 180;

    public const int FrameHeight = 240;

    public static CharacterPack Create()
    {
        List<ClipDefinition> clips =
        [
            Procedural("crawl", ClipCategory.Crawl, frames: 3, ms: 120, loop: true),
            Procedural("intro", ClipCategory.Intro, frames: 6, ms: 110, loop: false, holdLast: true, ratio: 1.1),
            Procedural("outro", ClipCategory.Outro, frames: 8, ms: 120, loop: false, holdLast: true, ratio: 1.1),
            Procedural("drag", ClipCategory.Drag, frames: 2, ms: 150, loop: true),
            Procedural("fall", ClipCategory.Fall, frames: 1, ms: 200, loop: true),
            Procedural("dizzy", ClipCategory.Dizzy, frames: 2, ms: 140, loop: true),
            Procedural("call", ClipCategory.Call, frames: 4, ms: 200, loop: true, ratio: 1.05),
        ];

        for (int tier = 1; tier <= 3; tier++)
        {
            clips.Add(Procedural($"toast_{tier}", ClipCategory.Toast, frames: 3, ms: 160, loop: false, holdLast: true, tier: tier));
        }

        for (int tier = 1; tier <= 3; tier++)
        {
            clips.Add(Procedural($"result_{tier}_good", ClipCategory.Result, frames: 3, ms: 180, loop: false, holdLast: true, tier: tier, mood: "good"));
            clips.Add(Procedural($"result_{tier}_bad", ClipCategory.Result, frames: 3, ms: 180, loop: false, holdLast: true, tier: tier, mood: "bad"));
        }

        clips.Add(Procedural("dance_jump_1", ClipCategory.Music, frames: 2, ms: 220, loop: true, beatsPerCycle: 1, accentFrameIndex: 1));
        clips.Add(Procedural("dance_jump_2", ClipCategory.Music, frames: 2, ms: 220, loop: true, beatsPerCycle: 1, accentFrameIndex: 0));
        clips.Add(Procedural("dance_shake_1", ClipCategory.Music, frames: 3, ms: 160, loop: true, beatsPerCycle: 2, accentFrameIndex: 1));
        clips.Add(Procedural("dance_shake_2", ClipCategory.Music, frames: 3, ms: 160, loop: true, beatsPerCycle: 2, accentFrameIndex: 2));

        return new CharacterPack
        {
            Id = DirectoryName,
            DisplayName = "占位团子",
            Author = "TidePet 内置",
            Version = "1.0.0",
            StandingHeightPx = PlaceholderStandingHeightPx,
            Anchor = "bottom-center",
            PackDirectory = string.Empty,
            Clips = clips,
            IsPlaceholder = true,
        };
    }

    private static ClipDefinition Procedural(
        string id,
        ClipCategory category,
        int frames,
        int ms,
        bool loop,
        bool holdLast = false,
        double ratio = 1.0,
        int tier = 0,
        string? mood = null,
        int beatsPerCycle = 0,
        int accentFrameIndex = -1) => new()
        {
            Id = id,
            File = string.Empty,
            Category = category,
            FrameWidth = FrameWidth,
            FrameHeight = FrameHeight,
            Cols = frames,
            FrameCount = frames,
            DurationsMs = [.. Enumerable.Repeat(ms, frames)],
            Loop = loop,
            HoldLast = holdLast,
            HeightRatioToStanding = ratio,
            Tier = tier,
            Mood = mood,
            BeatsPerCycle = beatsPerCycle,
            AccentFrameIndex = accentFrameIndex,
            IsProcedural = true,
        };
}
