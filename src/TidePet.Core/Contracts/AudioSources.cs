namespace TidePet.Contracts;

using TidePet.Audio.Playback;

/// <summary>
/// 音频活动 / 节拍快照来源（方案 §7 疑点 7：宿主层通过接口注入，逻辑层只消费）。
/// </summary>
public interface IAudioSnapshotProvider
{
    /// <summary>是否有应用正在出声（按白名单开关决定范围）。</summary>
    bool IsMusicActive { get; }

    /// <summary>最近一次节拍快照；无音频时为 null。</summary>
    BeatSnapshot? Current { get; }
}
