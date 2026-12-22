using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using TidePet.Content;
using TidePet.Settings;
using TidePet.UI.Controls;

namespace TidePet.UI;

/// <summary>设置面板（方案 §4.5 / §F1）：三页签、黑粉深色主题、改动即时生效并自动保存。</summary>
public partial class SettingsWindow : Window
{
    private const string PlaceholderOption = "（使用占位团子）";

    private readonly App _app;

    private bool _loading;

    public SettingsWindow(App app)
    {
        ArgumentNullException.ThrowIfNull(app);

        _app = app;

        InitializeComponent();

        _loading = true;
        LoadControls();
        WireEvents();
        _loading = false;
    }

    private AppSettings Settings => _app.Settings;

    private void WireEvents()
    {
        Bind(HeightSlider, value => Settings.PetHeightPx = (int)Math.Round(value));
        Bind(CropSlider, value => Settings.CrawlBottomCropPercent = (int)Math.Round(value));
        Bind(OpacitySlider, value => Settings.Opacity = value);
        Bind(BrightnessSlider, value => Settings.Brightness = value);
        Bind(SpeedSlider, value => Settings.CrawlSpeedPxPerSec = value);
        Bind(TurnProbabilitySlider, value => Settings.RandomTurnProbability = value);
        Bind(WriggleAmplitudeSlider, value => Settings.WriggleAmplitudePct = value);
        Bind(WriggleFrequencySlider, value => Settings.WriggleFrequencyHz = value);
        Bind(EventMinSlider, value => Settings.EventIntervalMinSec = (int)Math.Round(value));
        Bind(EventMaxSlider, value => Settings.EventIntervalMaxSec = (int)Math.Round(value));
        Bind(Tier2Slider, value => Settings.DrinkTier2At = (int)Math.Round(value));
        Bind(Tier3Slider, value => Settings.DrinkTier3At = (int)Math.Round(value));

        BindCheck(RandomSpeedCheck, value => Settings.RandomSpeedEnabled = value);
        BindCheck(RandomTurnCheck, value => Settings.RandomTurnEnabled = value);
        BindCheck(WriggleCheck, value => Settings.WriggleEnabled = value);
        BindCheck(CornerTuckCheck, value => Settings.CornerTuckEnabled = value);
        BindCheck(MultiMonitorCheck, value => Settings.MultiMonitorCrawlEnabled = value);
        BindCheck(MusicDanceCheck, value => Settings.MusicDanceEnabled = value);
        BindCheck(AudioWhitelistCheck, value => Settings.AudioWhitelistEnabled = value);
        BindCheck(EventsCheck, value => Settings.EventsEnabled = value);
        BindCheck(AlwaysGoodCheck, value => Settings.AlwaysGoodOnDrink = value);
        BindCheck(HideFullscreenCheck, value => Settings.HideOnFullscreen = value);
        BindCheck(ClickThroughCheck, value => Settings.ClickThrough = value);
        BindCheck(AlwaysOnTopCheck, value => Settings.AlwaysOnTop = value);
        BindCheck(AutoStartCheck, value => Settings.AutoStart = value);
        BindCheck(LiveMirrorCheck, value => Settings.LiveMirrorEnabled = value);

        BoundaryModeBox.SelectionChanged += (_, _) =>
        {
            if (_loading)
            {
                return;
            }

            Settings.BoundaryMode = BoundaryModeBox.SelectedIndex == 1
                ? SettingsDefaults.BoundaryModeForeground
                : SettingsDefaults.BoundaryModeOuter;
            Commit();
        };

        Tabs.SelectionChanged += (_, _) =>
        {
            if (_loading)
            {
                return;
            }

            Settings.LastSettingsTab = Math.Clamp(Tabs.SelectedIndex, 0, SettingsDefaults.LastSettingsTabMax);
            Commit();
        };

        CharacterBox.SelectionChanged += (_, _) =>
        {
            if (_loading)
            {
                return;
            }

            Settings.ActiveCharacter = CharacterBox.SelectedIndex <= 0 || CharacterBox.SelectedItem is not string id
                ? string.Empty
                : id;
            Settings.Clamp();
            _app.ApplySettingsChanged();
            _app.ReloadPack();
        };

        WhitelistAddButton.Click += (_, _) => AddWhitelistEntry();
        WhitelistRemoveButton.Click += (_, _) => RemoveWhitelistEntry();

        CheckUpdateButton.Click += (_, _) =>
        {
            CheckUpdateButton.IsEnabled = false;
            UpdateStatusText.Text = "正在检查更新…";
            _app.RequestUpdateCheck(message =>
            {
                UpdateStatusText.Text = message;
                CheckUpdateButton.IsEnabled = true;
            });
        };

        ApplyButton.Click += (_, _) => Commit();
        ResetButton.Click += (_, _) => ResetToDefaults();
        CloseButton.Click += (_, _) => Close();
    }

    private void Bind(LabeledSlider slider, Action<double> setter)
    {
        slider.ValueChanged += (_, value) =>
        {
            if (_loading)
            {
                return;
            }

            setter(value);
            Commit();
        };
    }

    private void BindCheck(CheckBox box, Action<bool> setter)
    {
        box.Checked += (_, _) =>
        {
            if (!_loading)
            {
                setter(true);
                Commit();
            }
        };

        box.Unchecked += (_, _) =>
        {
            if (!_loading)
            {
                setter(false);
                Commit();
            }
        };
    }

    private void LoadControls()
    {
        HeightSlider.Value = Settings.PetHeightPx;
        CropSlider.Value = Settings.CrawlBottomCropPercent;
        OpacitySlider.Value = Settings.Opacity;
        BrightnessSlider.Value = Settings.Brightness;
        SpeedSlider.Value = Settings.CrawlSpeedPxPerSec;
        TurnProbabilitySlider.Value = Settings.RandomTurnProbability;
        WriggleAmplitudeSlider.Value = Settings.WriggleAmplitudePct;
        WriggleFrequencySlider.Value = Settings.WriggleFrequencyHz;
        EventMinSlider.Value = Settings.EventIntervalMinSec;
        EventMaxSlider.Value = Settings.EventIntervalMaxSec;
        Tier2Slider.Value = Settings.DrinkTier2At;
        Tier3Slider.Value = Settings.DrinkTier3At;

        RandomSpeedCheck.IsChecked = Settings.RandomSpeedEnabled;
        RandomTurnCheck.IsChecked = Settings.RandomTurnEnabled;
        WriggleCheck.IsChecked = Settings.WriggleEnabled;
        CornerTuckCheck.IsChecked = Settings.CornerTuckEnabled;
        MultiMonitorCheck.IsChecked = Settings.MultiMonitorCrawlEnabled;
        MusicDanceCheck.IsChecked = Settings.MusicDanceEnabled;
        AudioWhitelistCheck.IsChecked = Settings.AudioWhitelistEnabled;
        EventsCheck.IsChecked = Settings.EventsEnabled;
        AlwaysGoodCheck.IsChecked = Settings.AlwaysGoodOnDrink;
        HideFullscreenCheck.IsChecked = Settings.HideOnFullscreen;
        ClickThroughCheck.IsChecked = Settings.ClickThrough;
        AlwaysOnTopCheck.IsChecked = Settings.AlwaysOnTop;
        AutoStartCheck.IsChecked = Settings.AutoStart;
        LiveMirrorCheck.IsChecked = Settings.LiveMirrorEnabled;

        BoundaryModeBox.SelectedIndex = Settings.BoundaryMode == SettingsDefaults.BoundaryModeForeground ? 1 : 0;
        Tabs.SelectedIndex = Math.Clamp(Settings.LastSettingsTab, 0, SettingsDefaults.LastSettingsTabMax);

        RefreshWhitelist();
        LoadCharacters();
    }

    private void RefreshWhitelist()
    {
        WhitelistList.ItemsSource = null;
        WhitelistList.ItemsSource = Settings.AudioWhitelistApps;
    }

    private void LoadCharacters()
    {
        List<string> ids = [];
        foreach (string directory in CharacterPackLoader.ListPackDirectories(_app.CharactersRoot))
        {
            string id = Path.GetFileName(
                directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (id.Length > 0)
            {
                ids.Add(id);
            }
        }

        CharacterBox.Items.Clear();
        CharacterBox.Items.Add(PlaceholderOption);
        foreach (string id in ids)
        {
            CharacterBox.Items.Add(id);
        }

        int selected = 0;
        for (int i = 0; i < ids.Count; i++)
        {
            if (string.Equals(ids[i], Settings.ActiveCharacter, StringComparison.OrdinalIgnoreCase))
            {
                selected = i + 1;
            }
        }

        CharacterBox.SelectedIndex = selected;
    }

    private void AddWhitelistEntry()
    {
        string candidate = WhitelistInput.Text.Trim();
        if (candidate.Length == 0)
        {
            return;
        }

        if (!Settings.AudioWhitelistApps.Contains(candidate, StringComparer.OrdinalIgnoreCase))
        {
            Settings.AudioWhitelistApps.Add(candidate);
        }

        WhitelistInput.Clear();
        Commit();
    }

    private void RemoveWhitelistEntry()
    {
        if (WhitelistList.SelectedItem is not string selected)
        {
            return;
        }

        Settings.AudioWhitelistApps.RemoveAll(entry => string.Equals(entry, selected, StringComparison.OrdinalIgnoreCase));
        Commit();
    }

    private void ResetToDefaults()
    {
        AppSettings defaults = new();

        Settings.PetHeightPx = defaults.PetHeightPx;
        Settings.CrawlBottomCropPercent = defaults.CrawlBottomCropPercent;
        Settings.Opacity = defaults.Opacity;
        Settings.Brightness = defaults.Brightness;
        Settings.CrawlSpeedPxPerSec = defaults.CrawlSpeedPxPerSec;
        Settings.RandomSpeedEnabled = defaults.RandomSpeedEnabled;
        Settings.RandomTurnEnabled = defaults.RandomTurnEnabled;
        Settings.RandomTurnProbability = defaults.RandomTurnProbability;
        Settings.WriggleEnabled = defaults.WriggleEnabled;
        Settings.WriggleAmplitudePct = defaults.WriggleAmplitudePct;
        Settings.WriggleFrequencyHz = defaults.WriggleFrequencyHz;
        Settings.CornerTuckEnabled = defaults.CornerTuckEnabled;
        Settings.BoundaryMode = defaults.BoundaryMode;
        Settings.MultiMonitorCrawlEnabled = defaults.MultiMonitorCrawlEnabled;
        Settings.HideOnFullscreen = defaults.HideOnFullscreen;
        Settings.ClickThrough = defaults.ClickThrough;
        Settings.AlwaysOnTop = defaults.AlwaysOnTop;
        Settings.MusicDanceEnabled = defaults.MusicDanceEnabled;
        Settings.AudioWhitelistEnabled = defaults.AudioWhitelistEnabled;
        Settings.AudioWhitelistApps = [.. defaults.AudioWhitelistApps];
        Settings.EventsEnabled = defaults.EventsEnabled;
        Settings.EventIntervalMinSec = defaults.EventIntervalMinSec;
        Settings.EventIntervalMaxSec = defaults.EventIntervalMaxSec;
        Settings.DrinkTier2At = defaults.DrinkTier2At;
        Settings.DrinkTier3At = defaults.DrinkTier3At;
        Settings.AlwaysGoodOnDrink = defaults.AlwaysGoodOnDrink;
        Settings.AutoStart = defaults.AutoStart;
        Settings.LiveMirrorEnabled = defaults.LiveMirrorEnabled;

        Commit();
    }

    private void Commit()
    {
        Settings.Clamp();
        _app.ApplySettingsChanged();

        bool previous = _loading;
        _loading = true;
        try
        {
            LoadControls();
        }
        finally
        {
            _loading = previous;
        }
    }
}
