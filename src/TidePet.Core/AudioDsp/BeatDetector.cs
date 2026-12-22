namespace TidePet.Audio.Playback;

/// <summary>
/// 起音检测 + BPM 估计 + PLL 相位追踪（方案 §G2）。
/// 纯 DSP 逻辑：只接受单声道采样块（不触碰 WASAPI），可脱离系统音频独立测试。
/// </summary>
public sealed class BeatDetector
{
    /// <summary>FFT 帧长（方案 §G2：1024 / 2048 点）。</summary>
    public const int FftSize = 2048;

    /// <summary>慢速下限（对应最长起音间隔）。</summary>
    public const double MinBpm = 70d;

    /// <summary>快速上限（对应最短起音间隔）。</summary>
    public const double MaxBpm = 180d;

    /// <summary>能量门限：帧 RMS 低于该值按静音处理，不产生起音。</summary>
    public const double RmsGate = 0.008d;

    // 4 倍重叠：起音时间量化误差更小，BPM 估计更稳。
    private const int HopSize = FftSize / 4;

    private const int HistoryMs = 8000;

    private const double FluxMeanFactor = 1.6d;

    private const double MinOnsetGapMs = 80d;

    private const double PllGain = 0.35d;

    private const double BpmSmoothing = 0.25d;

    private const double BinWidthMs = 20d;

    private const int RecentFluxFrames = 32;

    private const int MaxFluxFrames = 512;

    private const int MaxOnsets = 64;

    private const double MinIbiMs = 60000d / MaxBpm;

    private const double MaxIbiMs = 60000d / MinBpm;

    private readonly List<double> _pending = new(FftSize * 4);

    private readonly double[] _window = new double[FftSize];

    private readonly double[] _real = new double[FftSize];

    private readonly double[] _imag = new double[FftSize];

    private readonly double[] _previousMagnitude = new double[FftSize / 2];

    private readonly List<(double TimeMs, double Value, double Rms)> _flux = new(MaxFluxFrames);

    private readonly List<double> _onsets = new(MaxOnsets);

    private int _pendingOffset;

    private long _nextFrameStartSample;

    private int _sampleRate = 48000;

    private double _bpm;

    private double _phase;

    private double _confidence;

    private long _lastBeatMs = -1;

    private double _lastOnsetMs = double.NegativeInfinity;

    private bool _aboveThreshold;

    public BeatDetector()
    {
        for (int i = 0; i < FftSize; i++)
        {
            _window[i] = 0.5d - (0.5d * Math.Cos(2d * Math.PI * i / (FftSize - 1)));
        }
    }

    /// <summary>当前节拍快照（未检测到音乐时 Bpm 为 0、Confidence 为 0）。</summary>
    public BeatSnapshot Current => new()
    {
        Bpm = _bpm,
        Phase = _phase,
        Confidence = _confidence,
        LastBeatMs = _lastBeatMs,
    };

    /// <summary>喂入一段单声道采样（<paramref name="count"/> 为有效样本数）。</summary>
    public BeatSnapshot Process(float[] samples, int count, int sampleRate)
    {
        ArgumentNullException.ThrowIfNull(samples);

        if (sampleRate <= 0 || count <= 0)
        {
            return Current;
        }

        if (sampleRate != _sampleRate)
        {
            Reset(sampleRate);
        }

        int usable = Math.Min(count, samples.Length);
        for (int i = 0; i < usable; i++)
        {
            _pending.Add(samples[i]);
        }

        while (_pending.Count - _pendingOffset >= FftSize)
        {
            double frameCenterMs = (_nextFrameStartSample + (FftSize / 2)) * 1000d / _sampleRate;
            AnalyseFrame(frameCenterMs);
            _pendingOffset += HopSize;
            _nextFrameStartSample += HopSize;
        }

        if (_pendingOffset >= FftSize * 2)
        {
            _pending.RemoveRange(0, _pendingOffset);
            _pendingOffset = 0;
        }

        return Current;
    }

    /// <summary>清空全部状态（用于设备切换或长时间静音后重新起算）。</summary>
    public void Reset(int sampleRate)
    {
        _sampleRate = sampleRate;
        _pending.Clear();
        _pendingOffset = 0;
        _nextFrameStartSample = 0;
        _flux.Clear();
        _onsets.Clear();
        Array.Clear(_previousMagnitude);
        _bpm = 0d;
        _phase = 0d;
        _confidence = 0d;
        _lastBeatMs = -1;
        _lastOnsetMs = double.NegativeInfinity;
        _aboveThreshold = false;
    }

    private void AnalyseFrame(double frameCenterMs)
    {
        int start = _pendingOffset;
        double rmsSum = 0d;
        for (int i = 0; i < FftSize; i++)
        {
            double sample = _pending[start + i];
            rmsSum += sample * sample;
            _real[i] = sample * _window[i];
            _imag[i] = 0d;
        }

        double rms = Math.Sqrt(rmsSum / FftSize);

        ForwardFft(_real, _imag);

        double flux = 0d;
        int half = FftSize / 2;
        for (int i = 0; i < half; i++)
        {
            double magnitude = Math.Sqrt((_real[i] * _real[i]) + (_imag[i] * _imag[i]));
            double delta = magnitude - _previousMagnitude[i];
            if (delta > 0d)
            {
                flux += delta;
            }

            _previousMagnitude[i] = magnitude;
        }

        _flux.Add((frameCenterMs, flux, rms));
        while (_flux.Count > MaxFluxFrames)
        {
            _flux.RemoveAt(0);
        }

        TrimOnsets(frameCenterMs);

        if (DetectOnset(flux, rms, frameCenterMs))
        {
            _lastOnsetMs = frameCenterMs;
            _onsets.Add(frameCenterMs);
            while (_onsets.Count > MaxOnsets)
            {
                _onsets.RemoveAt(0);
            }

            // 起音时刻把 PLL 相位拉回 0 附近（相位误差限幅，避免乱跳）。
            double error = _phase > 0.5d ? _phase - 1d : _phase;
            _phase = Wrap01(_phase - (error * PllGain));
            _lastBeatMs = (long)Math.Round(frameCenterMs);
        }

        if (_bpm > 0d)
        {
            double frameSeconds = HopSize / (double)_sampleRate;
            _phase = Wrap01(_phase + (frameSeconds / (60d / _bpm)));
        }

        EstimateBpm();
    }

    private bool DetectOnset(double flux, double rms, double frameCenterMs)
    {
        if (_flux.Count < 4 || rms < RmsGate)
        {
            _aboveThreshold = false;
            return false;
        }

        int recent = Math.Min(RecentFluxFrames, _flux.Count);
        double sum = 0d;
        for (int i = _flux.Count - recent; i < _flux.Count - 1; i++)
        {
            sum += _flux[i].Value;
        }

        double mean = sum / Math.Max(1, recent - 1);
        double threshold = mean * FluxMeanFactor;

        bool above = flux > threshold && flux > 0d;

        // 只取"跨过门限的上升沿"，避免峰顶抖动造成起音时间漂移。
        bool rising = above && !_aboveThreshold;
        _aboveThreshold = above;

        if (!rising)
        {
            return false;
        }

        return frameCenterMs - _lastOnsetMs >= MinOnsetGapMs;
    }

    private void EstimateBpm()
    {
        int count = _onsets.Count;
        if (count < 4)
        {
            _confidence = 0d;
            return;
        }

        List<double> intervals = new(count - 1);
        for (int i = 1; i < count; i++)
        {
            double ibi = _onsets[i] - _onsets[i - 1];
            if (ibi >= MinIbiMs && ibi <= MaxIbiMs)
            {
                intervals.Add(ibi);
            }
        }

        if (intervals.Count < 3)
        {
            _confidence = 0d;
            return;
        }

        int binCount = (int)((MaxIbiMs - MinIbiMs) / BinWidthMs) + 1;
        double[] weights = new double[binCount];
        for (int i = 0; i < intervals.Count; i++)
        {
            int bin = (int)Math.Round((intervals[i] - MinIbiMs) / BinWidthMs);
            if (bin < 0)
            {
                bin = 0;
            }
            else if (bin >= binCount)
            {
                bin = binCount - 1;
            }

            weights[bin] += 1d;
        }

        double bestWeight = -1d;
        int bestBin = 0;
        for (int b = 1; b < binCount - 1; b++)
        {
            double windowWeight = weights[b - 1] + weights[b] + weights[b + 1];
            if (windowWeight > bestWeight)
            {
                bestWeight = windowWeight;
                bestBin = b;
            }
        }

        double weighted = 0d;
        double total = 0d;
        for (int b = Math.Max(0, bestBin - 1); b <= Math.Min(binCount - 1, bestBin + 1); b++)
        {
            weighted += (MinIbiMs + (b * BinWidthMs)) * weights[b];
            total += weights[b];
        }

        double coarseIbi = total > 0d ? weighted / total : MinIbiMs + (bestBin * BinWidthMs);

        // 细化：只取贴近粗估间隔的样本求均值，摊薄起音定位抖动。
        double closeSum = 0d;
        int closeCount = 0;
        for (int i = 0; i < intervals.Count; i++)
        {
            if (Math.Abs(intervals[i] - coarseIbi) <= coarseIbi * 0.25d)
            {
                closeSum += intervals[i];
                closeCount++;
            }
        }

        // 跨两个起音的间隔并入统计（跨距更长，量化抖动被摊薄一半）。
        for (int i = 0; i + 2 < count; i++)
        {
            double doubleIbi = (_onsets[i + 2] - _onsets[i]) / 2d;
            if (doubleIbi >= MinIbiMs && doubleIbi <= MaxIbiMs && Math.Abs(doubleIbi - coarseIbi) <= coarseIbi * 0.25d)
            {
                closeSum += doubleIbi;
                closeCount++;
            }
        }

        double refinedIbi = closeCount > 0 ? closeSum / closeCount : coarseIbi;
        double estimated = Math.Clamp(60000d / refinedIbi, MinBpm, MaxBpm);

        _bpm = _bpm <= 0d ? estimated : _bpm + (BpmSmoothing * (estimated - _bpm));

        double ratio = bestWeight / intervals.Count;
        _confidence = Math.Clamp(ratio, 0d, 1d);
    }

    private void TrimOnsets(double frameCenterMs)
    {
        double limit = frameCenterMs - HistoryMs;
        while (_onsets.Count > 0 && _onsets[0] < limit)
        {
            _onsets.RemoveAt(0);
        }

        double fluxLimit = frameCenterMs - HistoryMs;
        while (_flux.Count > 0 && _flux[0].TimeMs < fluxLimit)
        {
            _flux.RemoveAt(0);
        }
    }

    private static double Wrap01(double value)
    {
        double wrapped = value % 1d;
        return wrapped < 0d ? wrapped + 1d : wrapped;
    }

    /// <summary>就地迭代 radix-2 FFT（长度须为 2 的幂）。</summary>
    private static void ForwardFft(double[] real, double[] imag)
    {
        int n = real.Length;
        int j = 0;
        for (int i = 1; i < n; i++)
        {
            int bit = n >> 1;
            for (; j >= bit; bit >>= 1)
            {
                j -= bit;
            }

            j += bit;
            if (i < j)
            {
                (real[i], real[j]) = (real[j], real[i]);
                (imag[i], imag[j]) = (imag[j], imag[i]);
            }
        }

        for (int length = 2; length <= n; length <<= 1)
        {
            double angle = -2d * Math.PI / length;
            double unitReal = Math.Cos(angle);
            double unitImag = Math.Sin(angle);
            int half = length / 2;
            for (int start = 0; start < n; start += length)
            {
                double currentReal = 1d;
                double currentImag = 0d;
                for (int k = 0; k < half; k++)
                {
                    int even = start + k;
                    int odd = even + half;
                    double evenReal = real[even];
                    double evenImag = imag[even];
                    double oddReal = (real[odd] * currentReal) - (imag[odd] * currentImag);
                    double oddImag = (real[odd] * currentImag) + (imag[odd] * currentReal);

                    real[even] = evenReal + oddReal;
                    imag[even] = evenImag + oddImag;
                    real[odd] = evenReal - oddReal;
                    imag[odd] = evenImag - oddImag;

                    double nextReal = (currentReal * unitReal) - (currentImag * unitImag);
                    currentImag = (currentReal * unitImag) + (currentImag * unitReal);
                    currentReal = nextReal;
                }
            }
        }
    }
}
