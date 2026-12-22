using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using TidePet.Audio.Playback;
using TidePet.Content;
using TidePet.Native;
using TidePet.Settings;
using TidePet.UI;
using TidePet.Update;

namespace TidePet;

/// <summary>应用入口：单实例互斥、设置与角色包加载、托盘命令编排、退出仪式（方案 §App.xaml.cs）。</summary>
public partial class App : Application
{
    private Mutex? _instanceMutex;

    private PetWindow? _petWindow;

    private SettingsWindow? _settingsWindow;

    private AppUpdater? _updater;

    private WasapiAudioProvider? _audio;

    private bool _isPaused;

    private bool _isHidden;

    private bool _shutdownRequested;

    internal AppSettings Settings { get; private set; } = new();

    internal CharacterPack Pack { get; private set; } = PlaceholderPack.Create();

    internal string SettingsPath { get; private set; } = string.Empty;

    internal string CharactersRoot { get; private set; } = string.Empty;

    /// <summary>用户暂停（暂停时停止模拟但保留托盘）。</summary>
    internal bool IsPaused => _isPaused;

    /// <summary>用户手动隐藏。</summary>
    internal bool IsHidden => _isHidden;

    /// <summary>当前是否有音乐在播放（WASAPI 会话白名单 + 设备峰值判定）。</summary>
    internal bool IsMusicActive => _audio?.IsMusicActive ?? false;

    /// <summary>当前节拍快照（无音频或采集失败时为 null）。</summary>
    internal BeatSnapshot? CurrentBeat => _audio?.Current;

    internal PetWindow? PetWindow => _petWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        _instanceMutex = new Mutex(initiallyOwned: true, name: @"Local\TidePet.SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            Shutdown();
            return;
        }

        base.OnStartup(e);

        // 配置固定在 %LocalAppData%\TidePet\settings.json（不写死任何其它本机路径）。
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string root = Path.Combine(appData, "TidePet");
        SettingsPath = Path.Combine(root, "settings.json");
        CharactersRoot = Path.Combine(AppContext.BaseDirectory, "characters");

        SettingsLoadResult loaded = SettingsStore.Load(SettingsPath);
        Settings = loaded.Settings;

        Pack = CharacterPackLoader.ResolveActivePack(CharactersRoot, Settings.ActiveCharacter)
            ?? PlaceholderPack.Create();

        _petWindow = new PetWindow(this);
        _petWindow.CommandRequested += OnPetCommand;
        _petWindow.Show();

        // 音频监听：会话白名单约 4Hz 轮询 + Loopback 采集；所有失败静默降级。
        _audio = new WasapiAudioProvider(
            () => new WasapiAudioProvider.AudioQuery(Settings.AudioWhitelistEnabled, Settings.AudioWhitelistApps));
        _audio.Start();

        ApplyAutoStart();
    }

    internal void SaveSettings()
    {
        if (SettingsPath.Length > 0)
        {
            SettingsStore.Save(SettingsPath, Settings);
        }
    }

    /// <summary>设置变更统一入口：保存、应用自启、刷新窗口样式。</summary>
    internal void ApplySettingsChanged()
    {
        SaveSettings();
        ApplyAutoStart();
        _petWindow?.ApplyCurrentSettings();
    }

    internal void ReloadPack()
    {
        Pack = CharacterPackLoader.ResolveActivePack(CharactersRoot, Settings.ActiveCharacter)
            ?? PlaceholderPack.Create();

        _petWindow?.ApplyPack(Pack);
    }

    internal void TogglePause()
    {
        _isPaused = !_isPaused;
        _petWindow?.ApplyCurrentSettings();
    }

    internal void ToggleHidden()
    {
        _isHidden = !_isHidden;
        _petWindow?.ApplyCurrentSettings();
    }

    internal void OpenSettings()
    {
        if (_settingsWindow is not null)
        {
            _ = _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(this);
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
    }

    /// <summary>退出请求：先播 Outro；若已在退出流程中则立即退出（菜单点第二次即退）。</summary>
    internal void RequestShutdown()
    {
        if (_shutdownRequested || _petWindow is null)
        {
            CompleteShutdown();
            return;
        }

        _shutdownRequested = true;
        _petWindow.RequestExitRitual();
    }

    /// <summary>Outro 播完（或立即退出）时真正关闭进程。无残留托盘图标。</summary>
    internal void CompleteShutdown()
    {
        _settingsWindow?.Close();
        _settingsWindow = null;
        _petWindow?.Close();
        _petWindow = null;
        Shutdown();
    }

    /// <summary>手动检查更新（唯一联网入口，方案 §J1）。</summary>
    internal void RequestUpdateCheck(Action<string> report)
    {
        Version current = typeof(App).Assembly.GetName().Version ?? new Version(0, 1, 0);
        AppUpdater updater = _updater ??= new AppUpdater(AppUpdater.DefaultOwner, AppUpdater.DefaultRepository);

        _ = Task.Run(async () =>
        {
            UpdateCheckResult result = await updater.CheckAsync(current, CancellationToken.None).ConfigureAwait(false);
            if (result.Status != UpdateStatus.Available)
            {
                ReportTo(report, result.Message);
                return;
            }

            string message;
            try
            {
                string updatesDirectory = Path.Combine(
                    Path.GetDirectoryName(SettingsPath) ?? AppContext.BaseDirectory,
                    "updates");
                string archive = await updater
                    .DownloadAsync(result, updatesDirectory, CancellationToken.None)
                    .ConfigureAwait(false);

                string executable = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "TidePet.exe");
                AppUpdater.LaunchReplacement(archive, AppContext.BaseDirectory, executable);
                message = $"{result.Message} 更新包已通过校验，退出程序后会自动替换并重启。";
            }
            catch (Exception ex)
            {
                message = $"更新失败：{ex.Message}";
            }

            ReportTo(report, message);
        });
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _audio?.Dispose();
        _audio = null;
        _instanceMutex?.Dispose();
        _instanceMutex = null;
        base.OnExit(e);
    }

    private void OnPetCommand(TrayManager.TrayCommand command)
    {
        switch (command)
        {
            case TrayManager.TrayCommand.TogglePause:
                TogglePause();
                break;
            case TrayManager.TrayCommand.ToggleHidden:
                ToggleHidden();
                break;
            case TrayManager.TrayCommand.OpenSettings:
                OpenSettings();
                break;
            case TrayManager.TrayCommand.Exit:
                RequestShutdown();
                break;
        }
    }

    private void ApplyAutoStart()
    {
        string executable = Environment.ProcessPath ?? string.Empty;
        if (executable.Length == 0)
        {
            return;
        }

        AutoStartManager.Apply(Settings.AutoStart, executable);
    }

    private static void ReportTo(Action<string> report, string message)
    {
        Dispatcher dispatcher = Current.Dispatcher;
        if (dispatcher.CheckAccess())
        {
            report(message);
            return;
        }

        _ = dispatcher.BeginInvoke(() => report(message));
    }
}
