using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace TidePet.Native;

/// <summary>
/// WASAPI 进程级音频会话过滤（方案 §G1）：枚举渲染会话、读取设备混音峰值，
/// 按进程名白名单判定"是否正在出声"。约 4Hz 轮询，全部异常吞掉不崩主循环。
/// </summary>
internal sealed class AudioSessionFilter : IDisposable
{
    private const float PeakThreshold = 0.008f;

    private const int AudioSessionStateActive = 1;

    private const long ProcessNameCacheMs = 4000;

    private readonly Dictionary<uint, (string Name, long Stamp)> _processNames = new();

    private object? _enumeratorObject;

    private bool _disposed;

    /// <summary>一轮会话轮询结果。</summary>
    public sealed class Report
    {
        public bool DevicePeakAboveThreshold { get; init; }

        public float DevicePeak { get; init; }

        public int ActiveSessionCount { get; init; }

        public IReadOnlyList<string> ActiveProcessNames { get; init; } = Array.Empty<string>();

        public bool WhitelistedActive { get; init; }

        public bool DeviceAvailable { get; init; }

        public bool AnyActive => DevicePeakAboveThreshold && ActiveSessionCount > 0;
    }

    /// <summary>
    /// 轮询一轮。whitelist 为空表示"全部程序"模式。
    /// </summary>
    public Report Poll(IReadOnlyList<string> whitelist)
    {
        if (_disposed)
        {
            return new Report { DeviceAvailable = false };
        }

        try
        {
            object? enumerator = EnsureEnumerator();
            if (enumerator is not WasapiInterop.IMMDeviceEnumerator deviceEnumerator)
            {
                return new Report { DeviceAvailable = false };
            }

            WasapiInterop.IMMDevice? device = null;
            try
            {
                int hr = deviceEnumerator.GetDefaultAudioEndpoint(WasapiInterop.EdataflowRender, WasapiInterop.EroleConsole, out device);
                if (hr != 0 || device is null)
                {
                    return new Report { DeviceAvailable = false };
                }

                float peak = ReadDevicePeak(device);
                List<string> active = ReadActiveSessions(device);

                bool whitelisted = false;
                if (whitelist.Count == 0)
                {
                    whitelisted = active.Count > 0;
                }
                else
                {
                    foreach (string name in active)
                    {
                        if (MatchesWhitelist(name, whitelist))
                        {
                            whitelisted = true;
                            break;
                        }
                    }
                }

                return new Report
                {
                    DeviceAvailable = true,
                    DevicePeak = peak,
                    DevicePeakAboveThreshold = peak > PeakThreshold,
                    ActiveSessionCount = active.Count,
                    ActiveProcessNames = active,
                    WhitelistedActive = whitelisted,
                };
            }
            finally
            {
                Release(device);
            }
        }
        catch (Exception)
        {
            return new Report { DeviceAvailable = false };
        }
    }

    /// <summary>进程名匹配：忽略扩展名与大小写，允许"部分包含"以便适配不同发行名。</summary>
    public static bool MatchesWhitelist(string processName, IReadOnlyList<string> whitelist)
    {
        string normalized = Normalize(processName);
        foreach (string candidate in whitelist)
        {
            string target = Normalize(candidate);
            if (target.Length == 0)
            {
                continue;
            }

            if (string.Equals(normalized, target, StringComparison.OrdinalIgnoreCase)
                || normalized.Contains(target, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string Normalize(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        string trimmed = value.Trim();
        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^4];
        }

        return trimmed;
    }

    private object? EnsureEnumerator()
    {
        if (_enumeratorObject is not null)
        {
            return _enumeratorObject;
        }

        Guid clsid = WasapiInterop.ClsidMMDeviceEnumerator;
        Guid iid = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
        int hr = WasapiInterop.CoCreateInstance(
            ref clsid,
            IntPtr.Zero,
            WasapiInterop.ClsctxAll,
            ref iid,
            out object instance);
        if (hr != 0)
        {
            return null;
        }

        _enumeratorObject = instance;
        return _enumeratorObject;
    }

    private float ReadDevicePeak(WasapiInterop.IMMDevice device)
    {
        object? meter = null;
        try
        {
            Guid iid = WasapiInterop.IidIAudioMeterInformation;
            int hr = device.Activate(ref iid, WasapiInterop.ClsctxAll, IntPtr.Zero, out meter);
            if (hr != 0 || meter is null)
            {
                return 0f;
            }

            if (WasapiInterop.As<WasapiInterop.IAudioMeterInformation>(meter) is not { } meterInfo)
            {
                return 0f;
            }

            if (meterInfo.GetPeakValue(out float peak) != 0)
            {
                return 0f;
            }

            return peak;
        }
        catch (Exception)
        {
            return 0f;
        }
        finally
        {
            Release(meter);
        }
    }

    private List<string> ReadActiveSessions(WasapiInterop.IMMDevice device)
    {
        List<string> names = new();
        object? managerObject = null;
        try
        {
            Guid iid = WasapiInterop.IidIAudioSessionManager2;
            int hr = device.Activate(ref iid, WasapiInterop.ClsctxAll, IntPtr.Zero, out managerObject);
            if (hr != 0 || managerObject is null)
            {
                return names;
            }

            if (WasapiInterop.As<WasapiInterop.IAudioSessionManager2>(managerObject) is not { } manager)
            {
                return names;
            }

            if (manager.GetSessionEnumerator(out WasapiInterop.IAudioSessionEnumerator? enumerator) != 0 || enumerator is null)
            {
                return names;
            }

            if (enumerator.GetCount(out int count) != 0)
            {
                return names;
            }

            for (int i = 0; i < count; i++)
            {
                WasapiInterop.IAudioSessionControl2? session = null;
                try
                {
                    if (enumerator.GetSession(i, out session) != 0 || session is null)
                    {
                        continue;
                    }

                    if (session.GetState(out int state) != 0 || state != AudioSessionStateActive)
                    {
                        continue;
                    }

                    // 系统提示音会话（pid 0）不计入"音乐"。
                    if (session.GetProcessId(out uint pid) != 0 || pid == 0)
                    {
                        continue;
                    }

                    string name = ResolveProcessName(pid);
                    if (name.Length > 0 && !names.Contains(name))
                    {
                        names.Add(name);
                    }
                }
                catch (Exception)
                {
                    // 单个会话失败不影响整体。
                }
                finally
                {
                    Release(session);
                }
            }

            Release(enumerator);
        }
        catch (Exception)
        {
            return names;
        }
        finally
        {
            Release(managerObject);
        }

        return names;
    }

    private string ResolveProcessName(uint pid)
    {
        long now = Environment.TickCount64;
        if (_processNames.TryGetValue(pid, out var cached) && now - cached.Stamp < ProcessNameCacheMs)
        {
            return cached.Name;
        }

        string name = string.Empty;
        try
        {
            using Process process = Process.GetProcessById((int)pid);
            name = process.ProcessName;
        }
        catch (Exception)
        {
            name = string.Empty;
        }

        if (name.Length > 0)
        {
            _processNames[pid] = (name, now);
        }
        else if (_processNames.Count > 256)
        {
            _processNames.Clear();
        }

        return name;
    }

    private static void Release(object? comObject)
    {
        if (comObject is null)
        {
            return;
        }

        if (Marshal.IsComObject(comObject))
        {
            try
            {
                _ = Marshal.FinalReleaseComObject(comObject);
            }
            catch (Exception)
            {
                // 忽略。
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        object? enumerator = Interlocked.Exchange(ref _enumeratorObject, null);
        Release(enumerator);
        _processNames.Clear();
    }
}
