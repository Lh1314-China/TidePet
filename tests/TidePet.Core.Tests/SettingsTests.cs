namespace TidePet.Core.Tests;

using TidePet.Settings;

/// <summary>设置项测试（方案 §6.1 设置项：缺省填充、钳制、坏文件回退）。</summary>
public class SettingsTests
{
    [Fact]
    public void Defaults_AreAppliedOnFreshInstance()
    {
        AppSettings settings = new();
        settings.Clamp();

        Assert.Equal(160, settings.PetHeightPx);
        Assert.Equal("outer", settings.BoundaryMode);
        Assert.Equal(135d, settings.CrawlSpeedPxPerSec);
        Assert.Equal(0.35d, settings.RandomTurnProbability);
        Assert.Equal(180, settings.EventIntervalMinSec);
        Assert.Equal(360, settings.EventIntervalMaxSec);
        Assert.Equal(4, settings.DrinkTier2At);
        Assert.Equal(7, settings.DrinkTier3At);
        Assert.Equal(0, settings.LastSettingsTab);
        Assert.Equal(5, settings.AudioWhitelistApps.Count);
    }

    [Fact]
    public void OutOfRangeValues_AreClamped()
    {
        AppSettings settings = new()
        {
            PetHeightPx = 9999,
            CrawlBottomCropPercent = -40,
            Opacity = 0.01,
            Brightness = 99,
            CrawlSpeedPxPerSec = -5,
            RandomTurnProbability = 7,
            WriggleFrequencyHz = 100,
            BoundaryMode = "weird",
            LastSettingsTab = 9,
            DrinkTier2At = 10,
            DrinkTier3At = 3,
            EventIntervalMinSec = 1,
            EventIntervalMaxSec = 0,
        };

        settings.Clamp();

        Assert.Equal(260, settings.PetHeightPx);
        Assert.Equal(0, settings.CrawlBottomCropPercent);
        Assert.Equal(0.15d, settings.Opacity);
        Assert.Equal(1.4d, settings.Brightness);
        Assert.Equal(20d, settings.CrawlSpeedPxPerSec);
        Assert.Equal(1d, settings.RandomTurnProbability);
        Assert.Equal(4d, settings.WriggleFrequencyHz);
        Assert.Equal("outer", settings.BoundaryMode);
        Assert.Equal(2, settings.LastSettingsTab);
        Assert.Equal(10, settings.DrinkTier2At);
        Assert.Equal(11, settings.DrinkTier3At);
        Assert.Equal(30, settings.EventIntervalMinSec);
        Assert.Equal(30, settings.EventIntervalMaxSec);
    }

    [Fact]
    public void ForegroundBoundaryMode_IsAccepted()
    {
        AppSettings settings = new() { BoundaryMode = "  Foreground " };
        settings.Clamp();
        Assert.Equal("foreground", settings.BoundaryMode);
    }

    [Fact]
    public void CorruptFile_RollsBackToDefaultsAndBacksUp()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tidepet-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "settings.json");
        File.WriteAllText(path, "{ this is not json ");

        SettingsLoadResult result = SettingsStore.Load(path);

        Assert.True(result.RolledBackToDefaults);
        Assert.Equal(160, result.Settings.PetHeightPx);
        Assert.True(File.Exists(path + ".bak"), "坏文件应备份为 settings.json.bak。");

        Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public void SaveThenLoad_RoundTripsValues()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tidepet-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "settings.json");

        AppSettings saved = new()
        {
            PetHeightPx = 200,
            BoundaryMode = "foreground",
            AudioWhitelistApps = ["cloudmusic.exe", "Spotify.exe"],
        };

        SettingsStore.Save(path, saved);
        SettingsLoadResult loaded = SettingsStore.Load(path);

        Assert.False(loaded.RolledBackToDefaults);
        Assert.Equal(200, loaded.Settings.PetHeightPx);
        Assert.Equal("foreground", loaded.Settings.BoundaryMode);
        Assert.Equal(2, loaded.Settings.AudioWhitelistApps.Count);

        Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public void MissingFile_ReturnsDefaults()
    {
        string path = Path.Combine(Path.GetTempPath(), "tidepet-none-" + Guid.NewGuid().ToString("N"), "settings.json");

        SettingsLoadResult result = SettingsStore.Load(path);

        Assert.False(result.RolledBackToDefaults);
        Assert.Equal(160, result.Settings.PetHeightPx);
    }

    [Fact]
    public void ClickThrough_IsSessionOnlyAndNeverPersisted()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tidepet-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "settings.json");

        AppSettings saved = new() { ClickThrough = true };
        SettingsStore.Save(path, saved);

        string json = File.ReadAllText(path);
        Assert.DoesNotContain("clickThrough", json, StringComparison.OrdinalIgnoreCase);
        SettingsLoadResult loaded = SettingsStore.Load(path);
        Assert.False(loaded.Settings.ClickThrough);

        Directory.Delete(dir, recursive: true);
    }
}
