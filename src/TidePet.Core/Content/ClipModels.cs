using System.Text.Json;

namespace TidePet.Content;

/// <summary>动画类别，与引擎状态映射（方案 §4.1）。</summary>
public enum ClipCategory
{
    Crawl,
    Intro,
    Outro,
    Drag,
    Fall,
    Dizzy,
    Call,
    Toast,
    Result,
    Music,
}

/// <summary>一条动画定义（对应 clips.json 中的一项）。</summary>
public sealed record ClipDefinition
{
    public required string Id { get; init; }

    public required string File { get; init; }

    public required ClipCategory Category { get; init; }

    public int FrameWidth { get; init; }

    public int FrameHeight { get; init; }

    /// <summary>帧条列数（约定等于 frameCount，单行）。</summary>
    public int Cols { get; init; }

    public int FrameCount { get; init; }

    public IReadOnlyList<int> DurationsMs { get; init; } = [];

    public bool Loop { get; init; }

    public bool HoldLast { get; init; }

    public double HeightRatioToStanding { get; init; } = 1.0;

    public int Tier { get; init; }

    public string? Mood { get; init; }

    public int BeatsPerCycle { get; init; }

    public int AccentFrameIndex { get; init; } = -1;

    /// <summary>无素材回退：由引擎代码绘制，不读 PNG。</summary>
    public bool IsProcedural { get; init; }
}

/// <summary>clips.json 解析结果（宽容解析：逐条报错，不抛异常）。</summary>
public sealed class ClipParseResult
{
    public IReadOnlyList<ClipDefinition> Clips { get; init; } = [];

    public IReadOnlyList<string> Errors { get; init; } = [];

    public bool Success => Errors.Count == 0;
}

/// <summary>clips.json 解析与越界校验（方案 §4.1 / §6.1 时间线项）。</summary>
public static class ClipsJsonParser
{
    public const int MaxFrameDimension = 1024;

    public const int SupportedSchemaVersion = 1;

    public static ClipParseResult Parse(string json)
    {
        ArgumentException.ThrowIfNullOrEmpty(json);

        List<string> errors = [];
        List<ClipDefinition> clips = [];

        try
        {
            using JsonDocument doc = JsonDocument.Parse(
                json,
                new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true,
                });

            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new ClipParseResult { Errors = ["clips.json 根节点必须是对象。"] };
            }

            int schema = ReadInt(root, "schemaVersion", SupportedSchemaVersion);
            if (schema != SupportedSchemaVersion)
            {
                errors.Add($"不支持的 schemaVersion：{schema}（仅支持 {SupportedSchemaVersion}）。");
            }

            if (!root.TryGetProperty("clips", out JsonElement clipsElement) || clipsElement.ValueKind != JsonValueKind.Object)
            {
                errors.Add("缺少 clips 对象。");
                return new ClipParseResult { Errors = errors };
            }

            foreach (JsonProperty property in clipsElement.EnumerateObject())
            {
                ClipDefinition? clip = ParseClip(property.Name, property.Value, errors);
                if (clip is not null)
                {
                    clips.Add(clip);
                }
            }
        }
        catch (JsonException ex)
        {
            errors.Add($"JSON 解析失败：{ex.Message}");
        }

        return new ClipParseResult { Clips = clips, Errors = errors };
    }

    private static ClipDefinition? ParseClip(string id, JsonElement element, List<string> errors)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            errors.Add($"动画 {id} 不是对象。");
            return null;
        }

        string file = ReadString(element, "file");
        if (string.IsNullOrWhiteSpace(file))
        {
            errors.Add($"动画 {id} 缺少 file。");
        }

        string categoryText = ReadString(element, "category");
        if (!TryParseCategory(categoryText, out ClipCategory category))
        {
            errors.Add($"动画 {id} 的 category 非法：{categoryText}");
            return null;
        }

        int frameWidth = ReadInt(element, "frameWidth", 0);
        int frameHeight = ReadInt(element, "frameHeight", 0);
        int frameCount = ReadInt(element, "frameCount", 0);
        int cols = ReadInt(element, "cols", frameCount);

        if (frameWidth <= 0 || frameHeight <= 0 || frameCount <= 0)
        {
            errors.Add($"动画 {id} 的 frameWidth/frameHeight/frameCount 必须为正。");
            return null;
        }

        if (frameWidth > MaxFrameDimension || frameHeight > MaxFrameDimension)
        {
            errors.Add($"动画 {id} 单帧尺寸超过 {MaxFrameDimension}×{MaxFrameDimension} 上限。");
            return null;
        }

        if (cols < frameCount)
        {
            errors.Add($"动画 {id} 的 cols({cols}) 小于 frameCount({frameCount})。");
            return null;
        }

        List<int> durations = ReadIntList(element, "durationsMs");
        if (durations.Count == 0)
        {
            durations = [.. Enumerable.Repeat(ClipTimeline.DefaultFrameDurationMs, frameCount)];
        }

        if (durations.Count != frameCount)
        {
            errors.Add($"动画 {id} 的 durationsMs 数量（{durations.Count}）与 frameCount（{frameCount}）不一致。");
            return null;
        }

        if (durations.Exists(d => d <= 0))
        {
            errors.Add($"动画 {id} 的 durationsMs 存在非正值。");
            return null;
        }

        double ratio = ReadDouble(element, "heightRatioToStanding", 1.0);
        if (!double.IsFinite(ratio) || ratio <= 0)
        {
            errors.Add($"动画 {id} 的 heightRatioToStanding 必须为正。");
            return null;
        }

        int tier = ReadInt(element, "tier", 0);
        if (category is ClipCategory.Toast or ClipCategory.Result && tier is < 1 or > 3)
        {
            errors.Add($"动画 {id} 的 tier 必须为 1..3。");
            return null;
        }

        string? mood = ReadStringOrNull(element, "mood");
        if (category == ClipCategory.Result && mood is not ("good" or "bad"))
        {
            errors.Add($"动画 {id} 的 mood 必须为 good 或 bad。");
            return null;
        }

        int beatsPerCycle = ReadInt(element, "beatsPerCycle", 0);
        if (beatsPerCycle < 0)
        {
            errors.Add($"动画 {id} 的 beatsPerCycle 不能为负。");
            return null;
        }

        return new ClipDefinition
        {
            Id = id,
            File = file,
            Category = category,
            FrameWidth = frameWidth,
            FrameHeight = frameHeight,
            Cols = cols,
            FrameCount = frameCount,
            DurationsMs = durations,
            Loop = ReadBool(element, "loop", false),
            HoldLast = ReadBool(element, "holdLast", false),
            HeightRatioToStanding = ratio,
            Tier = tier,
            Mood = mood,
            BeatsPerCycle = beatsPerCycle,
            AccentFrameIndex = ReadInt(element, "accentFrameIndex", -1),
        };
    }

    public static bool TryParseCategory(string? text, out ClipCategory category)
    {
        category = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        switch (text.Trim().ToLowerInvariant())
        {
            case "crawl": category = ClipCategory.Crawl; return true;
            case "intro": category = ClipCategory.Intro; return true;
            case "outro": category = ClipCategory.Outro; return true;
            case "drag": category = ClipCategory.Drag; return true;
            case "fall": category = ClipCategory.Fall; return true;
            case "dizzy": category = ClipCategory.Dizzy; return true;
            case "call": category = ClipCategory.Call; return true;
            case "toast": category = ClipCategory.Toast; return true;
            case "result": category = ClipCategory.Result; return true;
            case "music": category = ClipCategory.Music; return true;
            default: return false;
        }
    }

    private static int ReadInt(JsonElement element, string name, int fallback)
    {
        if (!element.TryGetProperty(name, out JsonElement value))
        {
            return fallback;
        }

        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int parsed) ? parsed : fallback;
    }

    private static double ReadDouble(JsonElement element, string name, double fallback)
    {
        if (!element.TryGetProperty(name, out JsonElement value))
        {
            return fallback;
        }

        return value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double parsed) ? parsed : fallback;
    }

    private static bool ReadBool(JsonElement element, string name, bool fallback)
    {
        if (!element.TryGetProperty(name, out JsonElement value))
        {
            return fallback;
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => fallback,
        };
    }

    private static string ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static string? ReadStringOrNull(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static List<int> ReadIntList(JsonElement element, string name)
    {
        List<int> result = [];
        if (!element.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (JsonElement item in value.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out int parsed))
            {
                result.Add(parsed);
            }
        }

        return result;
    }
}
