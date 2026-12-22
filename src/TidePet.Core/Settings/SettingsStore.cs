using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace TidePet.Settings;

/// <summary>设置读取结果。</summary>
public sealed class SettingsLoadResult
{
    public AppSettings Settings { get; init; } = new();

    /// <summary>文件缺失或损坏时是否已回退到默认值。</summary>
    public bool RolledBackToDefaults { get; init; }

    public string? DiagnosticMessage { get; init; }
}

/// <summary>
/// settings.json 读写：缺省填充、越界钳制、坏文件整体回退默认并备份为 <c>.bak</c>。
/// 全部异常就地吞掉，绝不抛给主循环（异常自愈，方案 §1.1 与 §P2）。
/// </summary>
public static class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static SettingsLoadResult Load(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        if (!File.Exists(path))
        {
            return new SettingsLoadResult();
        }

        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            AppSettings parsed = JsonSerializer.Deserialize<AppSettings>(json, Options)
                ?? throw new JsonException("设置文件内容为空。");
            parsed.Clamp();
            return new SettingsLoadResult { Settings = parsed };
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            BackupCorruptFile(path);
            return new SettingsLoadResult { RolledBackToDefaults = true, DiagnosticMessage = ex.Message };
        }
    }

    /// <summary>原子保存（先写 .tmp 再替换），UTF-8 无 BOM。</summary>
    public static void Save(string path, AppSettings settings)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(settings);

        settings.Clamp();

        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string json = JsonSerializer.Serialize(settings, Options);
        string tempPath = path + ".tmp";
        File.WriteAllText(tempPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(tempPath, path, overwrite: true);
    }

    private static void BackupCorruptFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Copy(path, path + ".bak", overwrite: true);
            }
        }
        catch (IOException)
        {
            // 备份失败不影响回退默认值，忽略。
        }
        catch (UnauthorizedAccessException)
        {
            // 同上。
        }
    }
}
