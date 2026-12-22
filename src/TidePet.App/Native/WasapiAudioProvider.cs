using System;
using System.Collections.Generic;
using System.Threading;
using TidePet.Audio.Playback;
using TidePet.Contracts;

namespace TidePet.Native;

/// <summary>
/// 音频能力聚合（方案 §G1 + §G2）：会话白名单轮询（约 4Hz）+ Loopback 采集 + 节拍分析，
/// 以 <see cref="IAudioSnapshotProvider"/> 形式交给 UI 层注入模拟环境。
/// </summary>
internal sealed class WasapiAudioProvider : IAudioSnapshotProvider, IDisposable
{
    private const int SessionPollIntervalMs = 250;

    private readonly AudioSessionFilter _sessionFilter = new();

    private readonly BeatSyncEngine _engine;

    private readonly BeatDetector _detector = new();

    private readonly Func<AudioQuery> _query;

    private Timer? _pollTimer;

    private volatile bool _musicActive;

    // 单次赋值，读取端可能看到上一帧的值（可接受）；不使用 volatile 以兼容值类型快照。
    private BeatSnapshot? _current;

    private bool _disposed;

    public WasapiAudioProvider(Func<AudioQuery> query)
    {
        _query = query ?? throw new ArgumentNullException(nameof(query));
        _engine = new BeatSyncEngine(OnSamples);
    }

    /// <summary>一次轮询所需设置：是否启用白名单、白名单内容。</summary>
    public sealed record AudioQuery(bool WhitelistEnabled, IReadOnlyList<string> WhitelistApps);

    public bool IsMusicActive => _musicActive;

    public BeatSnapshot? Current => _current;

    public void Start()
    {
        _engine.Start();
        _pollTimer ??= new Timer(OnPoll, null, 0, SessionPollIntervalMs);
    }

    public void Stop()
    {
        Timer? timer = _pollTimer;
        _pollTimer = null;
        timer?.Dispose();
        _engine.Stop();
        _musicActive = false;
        _current = null;
    }

    private void OnPoll(object? state)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            AudioQuery query = _query();
            IReadOnlyList<string> whitelist = query.WhitelistEnabled
                ? query.WhitelistApps
                : Array.Empty<string>();

            AudioSessionFilter.Report report = _sessionFilter.Poll(whitelist);
            bool active = report.DeviceAvailable
                && report.DevicePeakAboveThreshold
                && (query.WhitelistEnabled ? report.WhitelistedActive : report.ActiveSessionCount > 0);

            _musicActive = active;
            if (!active)
            {
                _current = null;
            }
        }
        catch (Exception)
        {
            _musicActive = false;
            _current = null;
        }
    }

    private void OnSamples(float[] samples, int count, int sampleRate)
    {
        if (_disposed || !_musicActive)
        {
            return;
        }

        try
        {
            _current = _detector.Process(samples, count, sampleRate);
        }
        catch (Exception)
        {
            _current = null;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
        _sessionFilter.Dispose();
        _engine.Dispose();
    }
}
