namespace TidePet.Audio.Playback;

/// <summary>音乐律动快照（方案 §4.4）。</summary>
public readonly record struct BeatSnapshot
{
    public double Bpm { get; init; }

    /// <summary>当前相位（0..1 表示一个拍内的位置）。</summary>
    public double Phase { get; init; }

    /// <summary>置信度（低于门限时 Dance 按 durationsMs 自播，不对齐相位）。</summary>
    public double Confidence { get; init; }

    public long LastBeatMs { get; init; }
}
