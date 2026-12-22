using System.Text.Json.Serialization;

namespace TidePet.Settings;

/// <summary>应用设置模型（对应 <c>%LocalAppData%\TidePet\settings.json</c>，方案 §4.5）。</summary>
public sealed class AppSettings
{
    public int PetHeightPx { get; set; } = SettingsDefaults.PetHeightPx;

    public int CrawlBottomCropPercent { get; set; } = SettingsDefaults.CrawlBottomCropPercent;

    public double Opacity { get; set; } = SettingsDefaults.Opacity;

    public double Brightness { get; set; } = SettingsDefaults.Brightness;

    public double CrawlSpeedPxPerSec { get; set; } = SettingsDefaults.CrawlSpeedPxPerSec;

    public bool RandomSpeedEnabled { get; set; } = SettingsDefaults.RandomSpeedEnabled;

    public bool RandomTurnEnabled { get; set; } = SettingsDefaults.RandomTurnEnabled;

    public double RandomTurnProbability { get; set; } = SettingsDefaults.RandomTurnProbability;

    public bool WriggleEnabled { get; set; } = SettingsDefaults.WriggleEnabled;

    public double WriggleAmplitudePct { get; set; } = SettingsDefaults.WriggleAmplitudePct;

    public double WriggleFrequencyHz { get; set; } = SettingsDefaults.WriggleFrequencyHz;

    public bool CornerTuckEnabled { get; set; } = SettingsDefaults.CornerTuckEnabled;

    public string BoundaryMode { get; set; } = SettingsDefaults.BoundaryMode;

    public bool MultiMonitorCrawlEnabled { get; set; } = SettingsDefaults.MultiMonitorCrawlEnabled;

    public bool HideOnFullscreen { get; set; } = SettingsDefaults.HideOnFullscreen;

    // 完全穿透只作为本次会话的临时状态：不写入 settings.json，启动永远恢复为 false。
    // 这样在设置面板/托盘误开穿透后，重启一定能把桌宠找回来，不会持久锁死。
    [JsonIgnore]
    public bool ClickThrough { get; set; } = SettingsDefaults.ClickThrough;

    public bool AlwaysOnTop { get; set; } = SettingsDefaults.AlwaysOnTop;

    public bool MusicDanceEnabled { get; set; } = SettingsDefaults.MusicDanceEnabled;

    public bool AudioWhitelistEnabled { get; set; } = SettingsDefaults.AudioWhitelistEnabled;

    public List<string> AudioWhitelistApps { get; set; } = [.. SettingsDefaults.AudioWhitelistApps];

    public bool EventsEnabled { get; set; } = SettingsDefaults.EventsEnabled;

    public int EventIntervalMinSec { get; set; } = SettingsDefaults.EventIntervalMinSec;

    public int EventIntervalMaxSec { get; set; } = SettingsDefaults.EventIntervalMaxSec;

    public int DrinkTier2At { get; set; } = SettingsDefaults.DrinkTier2At;

    public int DrinkTier3At { get; set; } = SettingsDefaults.DrinkTier3At;

    public bool AlwaysGoodOnDrink { get; set; } = SettingsDefaults.AlwaysGoodOnDrink;

    public bool AutoStart { get; set; } = SettingsDefaults.AutoStart;

    public bool LiveMirrorEnabled { get; set; } = SettingsDefaults.LiveMirrorEnabled;

    public int LastSettingsTab { get; set; } = SettingsDefaults.LastSettingsTab;

    public string ActiveCharacter { get; set; } = SettingsDefaults.ActiveCharacter;

    /// <summary>越界钳制、枚举白名单校验、列表清理；就地修改。</summary>
    public void Clamp()
    {
        PetHeightPx = Math.Clamp(PetHeightPx, SettingsDefaults.PetHeightMinPx, SettingsDefaults.PetHeightMaxPx);
        CrawlBottomCropPercent = Math.Clamp(
            CrawlBottomCropPercent,
            SettingsDefaults.CrawlBottomCropMinPercent,
            SettingsDefaults.CrawlBottomCropMaxPercent);
        Opacity = ClampFinite(Opacity, SettingsDefaults.OpacityMin, SettingsDefaults.OpacityMax, SettingsDefaults.Opacity);
        Brightness = ClampFinite(Brightness, SettingsDefaults.BrightnessMin, SettingsDefaults.BrightnessMax, SettingsDefaults.Brightness);
        CrawlSpeedPxPerSec = ClampFinite(
            CrawlSpeedPxPerSec,
            SettingsDefaults.CrawlSpeedMinPxPerSec,
            SettingsDefaults.CrawlSpeedMaxPxPerSec,
            SettingsDefaults.CrawlSpeedPxPerSec);
        RandomTurnProbability = ClampFinite(RandomTurnProbability, 0d, 1d, SettingsDefaults.RandomTurnProbability);
        WriggleAmplitudePct = ClampFinite(
            WriggleAmplitudePct,
            SettingsDefaults.WriggleAmplitudeMinPct,
            SettingsDefaults.WriggleAmplitudeMaxPct,
            SettingsDefaults.WriggleAmplitudePct);
        WriggleFrequencyHz = ClampFinite(
            WriggleFrequencyHz,
            SettingsDefaults.WriggleFrequencyMinHz,
            SettingsDefaults.WriggleFrequencyMaxHz,
            SettingsDefaults.WriggleFrequencyHz);

        BoundaryMode = NormalizeBoundaryMode(BoundaryMode);

        EventIntervalMinSec = Math.Clamp(
            EventIntervalMinSec,
            SettingsDefaults.EventIntervalFloorSec,
            SettingsDefaults.EventIntervalCeilSec);
        EventIntervalMaxSec = Math.Clamp(
            EventIntervalMaxSec,
            EventIntervalMinSec,
            SettingsDefaults.EventIntervalCeilSec * 2);
        DrinkTier2At = Math.Clamp(DrinkTier2At, 1, 99);
        DrinkTier3At = Math.Clamp(DrinkTier3At, DrinkTier2At + 1, 100);
        LastSettingsTab = Math.Clamp(LastSettingsTab, 0, SettingsDefaults.LastSettingsTabMax);

        AudioWhitelistApps = NormalizeWhitelist(AudioWhitelistApps);
        ActiveCharacter = TrimOrEmpty(ActiveCharacter);
    }

    public AppSettings Clone() => new()
    {
        PetHeightPx = PetHeightPx,
        CrawlBottomCropPercent = CrawlBottomCropPercent,
        Opacity = Opacity,
        Brightness = Brightness,
        CrawlSpeedPxPerSec = CrawlSpeedPxPerSec,
        RandomSpeedEnabled = RandomSpeedEnabled,
        RandomTurnEnabled = RandomTurnEnabled,
        RandomTurnProbability = RandomTurnProbability,
        WriggleEnabled = WriggleEnabled,
        WriggleAmplitudePct = WriggleAmplitudePct,
        WriggleFrequencyHz = WriggleFrequencyHz,
        CornerTuckEnabled = CornerTuckEnabled,
        BoundaryMode = BoundaryMode,
        MultiMonitorCrawlEnabled = MultiMonitorCrawlEnabled,
        HideOnFullscreen = HideOnFullscreen,
        ClickThrough = ClickThrough,
        AlwaysOnTop = AlwaysOnTop,
        MusicDanceEnabled = MusicDanceEnabled,
        AudioWhitelistEnabled = AudioWhitelistEnabled,
        AudioWhitelistApps = [.. AudioWhitelistApps],
        EventsEnabled = EventsEnabled,
        EventIntervalMinSec = EventIntervalMinSec,
        EventIntervalMaxSec = EventIntervalMaxSec,
        DrinkTier2At = DrinkTier2At,
        DrinkTier3At = DrinkTier3At,
        AlwaysGoodOnDrink = AlwaysGoodOnDrink,
        AutoStart = AutoStart,
        LiveMirrorEnabled = LiveMirrorEnabled,
        LastSettingsTab = LastSettingsTab,
        ActiveCharacter = ActiveCharacter,
    };

    /// <summary>把外部传入的字符串规整为 <c>outer</c> / <c>foreground</c>；其它值一律回退 <c>outer</c>。</summary>
    public static string NormalizeBoundaryMode(string? value) =>
        value is not null && value.Trim().Equals(SettingsDefaults.BoundaryModeForeground, StringComparison.OrdinalIgnoreCase)
            ? SettingsDefaults.BoundaryModeForeground
            : SettingsDefaults.BoundaryModeOuter;

    private static List<string> NormalizeWhitelist(List<string>? list)
    {
        if (list is null)
        {
            return [.. SettingsDefaults.AudioWhitelistApps];
        }

        return [.. list
            .Where(a => !string.IsNullOrWhiteSpace(a))
            .Select(a => a.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    private static string TrimOrEmpty(string? value) => (value ?? string.Empty).Trim();

    private static double ClampFinite(double value, double min, double max, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
}
