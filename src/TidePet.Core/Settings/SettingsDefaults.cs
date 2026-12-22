namespace TidePet.Settings;

/// <summary>设置缺省值与取值范围（方案 §4.5）。</summary>
public static class SettingsDefaults
{
    public const int PetHeightPx = 160;
    public const int PetHeightMinPx = 28;
    public const int PetHeightMaxPx = 260;

    public const int CrawlBottomCropPercent = 0;
    public const int CrawlBottomCropMinPercent = 0;
    public const int CrawlBottomCropMaxPercent = 60;

    public const double Opacity = 1.0;
    public const double OpacityMin = 0.15;
    public const double OpacityMax = 1.0;

    public const double Brightness = 1.0;
    public const double BrightnessMin = 0.3;
    public const double BrightnessMax = 1.4;

    public const double CrawlSpeedPxPerSec = 135;
    public const double CrawlSpeedMinPxPerSec = 20;
    public const double CrawlSpeedMaxPxPerSec = 600;

    public const bool RandomSpeedEnabled = false;
    public const bool RandomTurnEnabled = true;
    public const double RandomTurnProbability = 0.35;

    public const bool WriggleEnabled = false;
    public const double WriggleAmplitudePct = 50;
    public const double WriggleAmplitudeMinPct = 0;
    public const double WriggleAmplitudeMaxPct = 100;
    public const double WriggleFrequencyHz = 1.5;
    public const double WriggleFrequencyMinHz = 0.2;
    public const double WriggleFrequencyMaxHz = 4.0;

    public const bool CornerTuckEnabled = true;

    public const string BoundaryModeOuter = "outer";
    public const string BoundaryModeForeground = "foreground";
    public const string BoundaryMode = BoundaryModeOuter;

    public const bool MultiMonitorCrawlEnabled = false;
    public const bool HideOnFullscreen = true;
    public const bool ClickThrough = false;
    public const bool AlwaysOnTop = true;

    public const bool MusicDanceEnabled = false;
    public const bool AudioWhitelistEnabled = true;

    /// <summary>
    /// 内置常见音乐软件进程名预设（方案 §G1）。作为设置默认值随版本更新。
    /// TODO(M4)：在 Windows 上核对各客户端的可执行文件名后再定稿。
    /// </summary>
    public static readonly string[] AudioWhitelistApps =
    [
        "cloudmusic.exe",
        "QQMusic.exe",
        "Spotify.exe",
        "KuGou.exe",
        "AppleMusic.exe",
    ];

    public const bool EventsEnabled = true;
    public const int EventIntervalMinSec = 180;
    public const int EventIntervalMaxSec = 360;
    public const int EventIntervalFloorSec = 30;
    public const int EventIntervalCeilSec = 3600;

    public const int DrinkTier2At = 4;
    public const int DrinkTier3At = 7;
    public const bool AlwaysGoodOnDrink = false;

    public const bool AutoStart = false;
    public const bool LiveMirrorEnabled = false;
    public const int LastSettingsTab = 0;
    public const int LastSettingsTabMax = 2;
    public const string ActiveCharacter = "";
}
