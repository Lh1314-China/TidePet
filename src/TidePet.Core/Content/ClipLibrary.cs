namespace TidePet.Content;

/// <summary>单帧播放状态。</summary>
public readonly record struct ClipFrame(int FrameIndex, double FrameElapsedMs, bool Finished);

/// <summary>按 durationsMs 逐帧推进；loop 循环，非 loop 播完后按 holdLast 停在尾帧。</summary>
public static class ClipTimeline
{
    public const int DefaultFrameDurationMs = 120;

    public static int TotalDurationMs(ClipDefinition clip)
    {
        ArgumentNullException.ThrowIfNull(clip);

        int total = 0;
        for (int i = 0; i < clip.DurationsMs.Count; i++)
        {
            total += clip.DurationsMs[i];
        }

        return total;
    }

    public static ClipFrame Evaluate(ClipDefinition clip, double elapsedMs)
    {
        ArgumentNullException.ThrowIfNull(clip);

        if (clip.FrameCount <= 0 || clip.DurationsMs.Count == 0)
        {
            return new ClipFrame(0, 0, true);
        }

        int total = TotalDurationMs(clip);
        if (total <= 0)
        {
            return new ClipFrame(0, 0, true);
        }

        double t = elapsedMs < 0 ? 0 : elapsedMs;

        if (clip.Loop)
        {
            t %= total;
            return new ClipFrame(ResolveFrame(clip, t, out double loopLocal), loopLocal, false);
        }

        if (t >= total)
        {
            double lastStart = total - clip.DurationsMs[^1];
            return new ClipFrame(clip.FrameCount - 1, t - lastStart, true);
        }

        return new ClipFrame(ResolveFrame(clip, t, out double local), local, false);
    }

    private static int ResolveFrame(ClipDefinition clip, double t, out double localMs)
    {
        double acc = 0;
        for (int i = 0; i < clip.FrameCount; i++)
        {
            double duration = clip.DurationsMs[i];
            if (t < acc + duration)
            {
                localMs = t - acc;
                return i;
            }

            acc += duration;
        }

        localMs = 0;
        return clip.FrameCount - 1;
    }
}

/// <summary>帧条布局（单行横向）：第 i 帧像素区 = [i*frameWidth, 0, frameWidth, frameHeight]。</summary>
public readonly record struct FrameStripLayout(int FrameWidth, int FrameHeight, int Cols, int FrameCount)
{
    public int StripWidth => FrameWidth * Cols;

    public int FrameLeft(int index) => FrameWidth * index;
}

/// <summary>
/// 精灵驻留缓存（懒加载 + 闲置淘汰）。纯策略逻辑，解码动作由调用方注入，
/// 淘汰时把被释放的对象交回调用方处置（例如 Dispose 掉位图）。
/// </summary>
public sealed class ClipResidency<TValue>
{
    private sealed class Entry
    {
        public TValue Value = default!;

        public double LastTouchSeconds;
    }

    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly double _idleSeconds;

    public ClipResidency(double idleSeconds) => _idleSeconds = Math.Max(0d, idleSeconds);

    public int Count => _entries.Count;

    public double IdleSeconds => _idleSeconds;

    public TValue GetOrLoad(string clipId, double nowSeconds, Func<TValue> loader)
    {
        ArgumentException.ThrowIfNullOrEmpty(clipId);
        ArgumentNullException.ThrowIfNull(loader);

        if (_entries.TryGetValue(clipId, out Entry? entry))
        {
            entry.LastTouchSeconds = nowSeconds;
            return entry.Value;
        }

        TValue value = loader();
        _entries[clipId] = new Entry { Value = value, LastTouchSeconds = nowSeconds };
        return value;
    }

    public void Touch(string clipId, double nowSeconds)
    {
        if (_entries.TryGetValue(clipId, out Entry? entry))
        {
            entry.LastTouchSeconds = nowSeconds;
        }
    }

    /// <summary>释放闲置超过阈值的条目，返回被释放的对象列表（当前动画占用的 clipId 永不淘汰）。</summary>
    public IReadOnlyList<TValue> EvictIdle(double nowSeconds, string? keepClipId = null)
    {
        List<string> keys = [.. _entries
            .Where(kv => kv.Key != keepClipId && nowSeconds - kv.Value.LastTouchSeconds >= _idleSeconds)
            .Select(kv => kv.Key)];

        List<TValue> evicted = [];
        foreach (string key in keys)
        {
            evicted.Add(_entries[key].Value);
            _entries.Remove(key);
        }

        return evicted;
    }
}
