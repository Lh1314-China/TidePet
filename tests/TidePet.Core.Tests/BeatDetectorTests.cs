namespace TidePet.Core.Tests;

using TidePet.Audio.Playback;

/// <summary>音频 DSP 测试（方案 §6.1 音频项）：合成 click track 的 BPM 估计误差 ≤2，静音不出拍。</summary>
public class BeatDetectorTests
{
    private const int SampleRate = 48000;

    private const int BlockSize = 1024;

    [Theory]
    [InlineData(90)]
    [InlineData(120)]
    [InlineData(150)]
    public void Process_EstimatesBpmWithinTwo(double expectedBpm)
    {
        BeatDetector detector = new();
        float[] track = ClickTrack(expectedBpm, 12d);

        BeatSnapshot snapshot = default;
        for (int offset = 0; offset + BlockSize <= track.Length; offset += BlockSize)
        {
            float[] block = new float[BlockSize];
            Array.Copy(track, offset, block, 0, BlockSize);
            snapshot = detector.Process(block, BlockSize, SampleRate);
        }

        Assert.Equal(expectedBpm, snapshot.Bpm, 2.0);
        Assert.True(snapshot.Confidence > 0.3d, $"置信度应明显高于 0，实际 {snapshot.Confidence}。");
        Assert.True(snapshot.LastBeatMs > 0, "应记录到最近一次起音时间。");
        Assert.InRange(snapshot.Phase, 0d, 1d);
    }

    [Fact]
    public void Process_SilenceProducesNoBeat()
    {
        BeatDetector detector = new();
        float[] silence = new float[BlockSize];

        for (int i = 0; i < 300; i++)
        {
            detector.Process(silence, silence.Length, SampleRate);
        }

        BeatSnapshot snapshot = detector.Current;
        Assert.Equal(0d, snapshot.Bpm);
        Assert.Equal(0d, snapshot.Confidence);
        Assert.Equal(-1, snapshot.LastBeatMs);
    }

    [Fact]
    public void Reset_ClearsEstimates()
    {
        BeatDetector detector = new();
        float[] track = ClickTrack(120d, 8d);
        for (int offset = 0; offset + BlockSize <= track.Length; offset += BlockSize)
        {
            float[] block = new float[BlockSize];
            Array.Copy(track, offset, block, 0, BlockSize);
            _ = detector.Process(block, BlockSize, SampleRate);
        }

        Assert.True(detector.Current.Bpm > 0d);

        detector.Reset(SampleRate);
        Assert.Equal(0d, detector.Current.Bpm);
        Assert.Equal(-1, detector.Current.LastBeatMs);
    }

    private static float[] ClickTrack(double bpm, double seconds)
    {
        int total = (int)(SampleRate * seconds);
        float[] samples = new float[total];
        double intervalSamples = SampleRate * 60d / bpm;
        int clickLength = (int)(SampleRate * 0.006d);
        Random random = new(7);

        for (double start = 0d; start < total; start += intervalSamples)
        {
            int index = (int)Math.Round(start);
            for (int i = 0; i < clickLength && index + i < total; i++)
            {
                double envelope = 1d - (i / (double)clickLength);
                samples[index + i] = (float)((random.NextDouble() * 2d - 1d) * envelope * 0.6d);
            }
        }

        return samples;
    }
}
