using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace TidePet.Native;

/// <summary>
/// WASAPI Loopback 采集（方案 §G2）：按设备混音格式捕获回放流，降混为单声道 float 后交给 DSP。
/// 任何一步失败即静默降级为"无音频"，不影响主循环。
/// </summary>
internal sealed class BeatSyncEngine : IDisposable
{
    private const int BufferDuration100Ns = 1_000_000;

    private const int WaitTimeoutMs = 20;

    private const uint AudclntBufferflagsSilent = 0x2;

    private readonly Action<float[], int, int> _sink;

    private readonly object _sync = new();

    private Thread? _thread;

    private volatile bool _running;

    private bool _disposed;

    private IntPtr _eventHandle;

    private object? _audioClientObject;

    private object? _captureClientObject;

    private WasapiInterop.IAudioClient? _audioClient;

    private WasapiInterop.IAudioCaptureClient? _captureClient;

    private byte[] _byteBuffer = Array.Empty<byte>();

    private float[] _mono = Array.Empty<float>();

    private int _sampleRate = 48000;

    private int _channels = 2;

    private bool _isFloat = true;

    private int _bytesPerSample = 4;

    public BeatSyncEngine(Action<float[], int, int> sink)
    {
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
    }

    /// <summary>设备与采集是否已就绪。</summary>
    public bool IsAvailable { get; private set; }

    /// <summary>最近一次采集到的采样率（供 DSP 使用）。</summary>
    public int SampleRate => _sampleRate;

    public void Start()
    {
        lock (_sync)
        {
            if (_disposed || _running)
            {
                return;
            }

            _running = true;
            _thread = new Thread(CaptureLoop)
            {
                IsBackground = true,
                Name = "TidePet.AudioCapture",
            };
            _thread.Start();
        }
    }

    public void Stop()
    {
        Thread? thread;
        lock (_sync)
        {
            if (!_running)
            {
                return;
            }

            _running = false;
            thread = _thread;
            _thread = null;
        }

        if (_eventHandle != IntPtr.Zero)
        {
            _ = SetEvent(_eventHandle);
        }

        try
        {
            thread?.Join(1500);
        }
        catch (Exception)
        {
            // 忽略。
        }
    }

    private void CaptureLoop()
    {
        try
        {
            if (!Initialize())
            {
                IsAvailable = false;
                return;
            }

            IsAvailable = true;
            while (_running)
            {
                if (_eventHandle == IntPtr.Zero)
                {
                    Thread.Sleep(WaitTimeoutMs);
                    continue;
                }

                _ = WaitForSingleObject(_eventHandle, WaitTimeoutMs);
                Drain();
            }
        }
        catch (Exception)
        {
            IsAvailable = false;
        }
        finally
        {
            Cleanup();
        }
    }

    private bool Initialize()
    {
        IntPtr mixFormat = IntPtr.Zero;
        object? enumeratorObject = null;
        object? deviceObject = null;
        try
        {
            Guid clsid = WasapiInterop.ClsidMMDeviceEnumerator;
            Guid iidEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
            if (WasapiInterop.CoCreateInstance(ref clsid, IntPtr.Zero, WasapiInterop.ClsctxAll, ref iidEnumerator, out enumeratorObject) != 0)
            {
                return false;
            }

            if (WasapiInterop.As<WasapiInterop.IMMDeviceEnumerator>(enumeratorObject) is not { } enumerator)
            {
                return false;
            }

            if (enumerator.GetDefaultAudioEndpoint(WasapiInterop.EdataflowRender, WasapiInterop.EroleConsole, out WasapiInterop.IMMDevice? device) != 0 || device is null)
            {
                return false;
            }

            deviceObject = device;
            Guid iidClient = WasapiInterop.IidIAudioClient;
            if (device.Activate(ref iidClient, WasapiInterop.ClsctxAll, IntPtr.Zero, out object? clientObject) != 0 || clientObject is null)
            {
                return false;
            }

            if (WasapiInterop.As<WasapiInterop.IAudioClient>(clientObject) is not { } client)
            {
                Release(clientObject);
                return false;
            }

            _audioClient = client;
            _audioClientObject = clientObject;

            if (client.GetMixFormat(out mixFormat) != 0 || mixFormat == IntPtr.Zero)
            {
                return false;
            }

            if (!TryParseFormat(mixFormat))
            {
                return false;
            }

            _eventHandle = CreateEvent(IntPtr.Zero, false, false, IntPtr.Zero);
            if (_eventHandle == IntPtr.Zero)
            {
                return false;
            }

            if (client.SetEventHandle(_eventHandle) != 0)
            {
                return false;
            }

            uint flags = WasapiInterop.AudclntStreamflagsLoopback | WasapiInterop.AudclntStreamflagsEventCallback;
            if (client.Initialize(WasapiInterop.AudclntSharemodeShared, flags, BufferDuration100Ns, 0, mixFormat, IntPtr.Zero) != 0)
            {
                return false;
            }

            Guid iidCapture = WasapiInterop.IidIAudioCaptureClient;
            if (client.GetService(ref iidCapture, out object? captureObject) != 0 || captureObject is null)
            {
                return false;
            }

            if (WasapiInterop.As<WasapiInterop.IAudioCaptureClient>(captureObject) is not { } capture)
            {
                Release(captureObject);
                return false;
            }

            _captureClient = capture;
            _captureClientObject = captureObject;
            return _audioClient.Start() == 0;
        }
        catch (Exception)
        {
            return false;
        }
        finally
        {
            if (mixFormat != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(mixFormat);
            }

            Release(deviceObject);
            Release(enumeratorObject);
        }
    }

    private bool TryParseFormat(IntPtr format)
    {
        WasapiInterop.WaveFormatEx wf = Marshal.PtrToStructure<WasapiInterop.WaveFormatEx>(format);
        _sampleRate = (int)wf.SamplesPerSec;
        _channels = wf.Channels;
        _bytesPerSample = wf.BitsPerSample / 8;

        if (_sampleRate <= 0 || _channels <= 0 || _bytesPerSample <= 0)
        {
            return false;
        }

        if (wf.FormatTag == 3)
        {
            _isFloat = true;
        }
        else if (wf.FormatTag == WasapiInterop.WaveFormatExtensible)
        {
            WasapiInterop.WaveFormatExtensibleLayout ext = Marshal.PtrToStructure<WasapiInterop.WaveFormatExtensibleLayout>(format);
            _isFloat = ext.SubFormat == WasapiInterop.KsdataformatSubtypeIeeeFloatGuid;
        }
        else if (wf.FormatTag == 1)
        {
            _isFloat = false;
        }
        else
        {
            return false;
        }

        if (_isFloat && _bytesPerSample != 4)
        {
            return false;
        }

        if (!_isFloat && _bytesPerSample != 2)
        {
            return false;
        }

        return true;
    }

    private void Drain()
    {
        WasapiInterop.IAudioCaptureClient? client = _captureClient;
        if (client is null)
        {
            return;
        }

        for (int guard = 0; guard < 64; guard++)
        {
            if (client.GetNextPacketSize(out uint packetFrames) != 0)
            {
                return;
            }

            if (packetFrames == 0)
            {
                return;
            }

            int hr = client.GetBuffer(out IntPtr data, out uint frames, out uint bufferFlags, out _, out _);
            if (hr != 0)
            {
                return;
            }

            int totalSamples = (int)frames * _channels;
            int byteCount = totalSamples * _bytesPerSample;
            if (byteCount <= 0)
            {
                _ = client.ReleaseBuffer(frames);
                continue;
            }

            if (_byteBuffer.Length < byteCount)
            {
                _byteBuffer = new byte[byteCount];
            }

            bool silent = (bufferFlags & AudclntBufferflagsSilent) != 0;
            if (silent || data == IntPtr.Zero)
            {
                Array.Clear(_byteBuffer, 0, byteCount);
            }
            else
            {
                Marshal.Copy(data, _byteBuffer, 0, byteCount);
            }

            _ = client.ReleaseBuffer(frames);
            EmitMono(totalSamples);
        }
    }

    private void EmitMono(int totalSamples)
    {
        int frames = totalSamples / _channels;
        if (frames <= 0)
        {
            return;
        }

        if (_mono.Length < frames)
        {
            _mono = new float[frames];
        }

        if (_isFloat)
        {
            var source = MemoryMarshal.Cast<byte, float>(_byteBuffer.AsSpan(0, totalSamples * 4));
            for (int f = 0; f < frames; f++)
            {
                float sum = 0f;
                int offset = f * _channels;
                for (int c = 0; c < _channels; c++)
                {
                    sum += source[offset + c];
                }

                _mono[f] = sum / _channels;
            }
        }
        else
        {
            var source = MemoryMarshal.Cast<byte, short>(_byteBuffer.AsSpan(0, totalSamples * 2));
            for (int f = 0; f < frames; f++)
            {
                float sum = 0f;
                int offset = f * _channels;
                for (int c = 0; c < _channels; c++)
                {
                    sum += source[offset + c];
                }

                _mono[f] = sum / _channels / 32768f;
            }
        }

        _sink(_mono, frames, _sampleRate);
    }

    private void Cleanup()
    {
        if (_audioClient is not null)
        {
            try
            {
                _ = _audioClient.Stop();
            }
            catch (Exception)
            {
                // 忽略。
            }
        }

        _captureClient = null;
        _audioClient = null;
        Release(_captureClientObject);
        Release(_audioClientObject);
        _captureClientObject = null;
        _audioClientObject = null;

        if (_eventHandle != IntPtr.Zero)
        {
            _ = CloseHandle(_eventHandle);
            _eventHandle = IntPtr.Zero;
        }
    }

    private static void Release(object? comObject)
    {
        if (comObject is null || !Marshal.IsComObject(comObject))
        {
            return;
        }

        try
        {
            _ = Marshal.FinalReleaseComObject(comObject);
        }
        catch (Exception)
        {
            // 忽略。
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
        Cleanup();
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr handle, int milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetEvent(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateEvent(IntPtr attributes, [MarshalAs(UnmanagedType.Bool)] bool manualReset, [MarshalAs(UnmanagedType.Bool)] bool initialState, IntPtr name);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
