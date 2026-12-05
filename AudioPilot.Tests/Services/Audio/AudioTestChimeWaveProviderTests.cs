using System.Runtime.InteropServices;
using AudioPilot.Services.Audio.Testing;

namespace AudioPilot.Tests.Services.Audio;

public sealed class AudioTestChimeWaveProviderTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Chime_HasFiniteExpectedDurationAndBoundedSamples(bool stereo)
    {
        var provider = new AudioTestChimeWaveProvider(stereo);
        byte[] audio = ReadAll(provider);
        ReadOnlySpan<float> samples = MemoryMarshal.Cast<byte, float>(audio);

        Assert.InRange(AudioTestChimeWaveProvider.DurationSeconds, 1, 2);
        Assert.Equal((int)(AudioTestChimeWaveProvider.SampleRate * AudioTestChimeWaveProvider.DurationSeconds) * provider.WaveFormat.Channels, samples.Length);
        Assert.All(samples.ToArray(), sample => Assert.InRange(sample, -0.341f, 0.341f));
        Assert.Equal(0, provider.Read(new byte[provider.WaveFormat.BlockAlign]));
    }

    [Fact]
    public void StereoChime_SequencesPreRollLeftRightThenBalancedCenterBloom()
    {
        var provider = new AudioTestChimeWaveProvider(stereo: true);
        byte[] audio = ReadAll(provider);
        ReadOnlySpan<float> samples = MemoryMarshal.Cast<byte, float>(audio);

        (double preRollLeft, double preRollRight) = SegmentEnergy(samples, 0.00, 0.055);
        (double firstLeft, double firstRight) = SegmentEnergy(samples, 0.08, 0.40);
        (double secondLeft, double secondRight) = SegmentEnergy(samples, 0.48, 0.80);
        (double centerStartLeft, double centerStartRight) = SegmentEnergy(samples, 0.88, 0.96);
        (double centerBloomLeft, double centerBloomRight) = SegmentEnergy(samples, 1.00, 1.62);
        (double tailLeft, double tailRight) = SegmentEnergy(samples, 1.66, 1.70);

        Assert.Equal(0, preRollLeft);
        Assert.Equal(0, preRollRight);
        Assert.True(firstLeft > 1 && firstRight == 0);
        Assert.True(secondRight > 1 && secondLeft == 0);
        Assert.True(centerStartLeft > 1 && centerStartRight > 1);
        Assert.InRange(centerStartLeft / centerStartRight, 0.999, 1.001);
        Assert.True(centerBloomLeft > 1 && centerBloomRight > 1);
        Assert.InRange(centerBloomLeft / centerBloomRight, 0.999, 1.001);
        Assert.Equal(0, tailLeft);
        Assert.Equal(0, tailRight);

        // Constant-power center balance: per-channel peak at Center stays below single-ear Left/Right peak.
        float leftPeak = SegmentPeak(samples, 0.06, 0.42);
        float centerPeak = SegmentPeak(samples, 0.86, 1.65);
        Assert.True(centerPeak < leftPeak);
    }

    [Fact]
    public void SegmentBoundaries_AreSilentToPreventClicks()
    {
        var provider = new AudioTestChimeWaveProvider(stereo: true);
        byte[] audio = ReadAll(provider);
        ReadOnlySpan<float> samples = MemoryMarshal.Cast<byte, float>(audio);

        foreach (double time in new[] { 0.0, 0.06, 0.42, 0.46, 0.82, 0.86, 1.65 })
        {
            int sample = (int)(time * AudioTestChimeWaveProvider.SampleRate) * 2;
            Assert.InRange(Math.Abs(samples[sample]), 0, 0.00001f);
            Assert.InRange(Math.Abs(samples[sample + 1]), 0, 0.00001f);
        }

        Assert.InRange(Math.Abs(samples[^1]), 0, 0.00001f);
        Assert.InRange(Math.Abs(samples[^2]), 0, 0.00001f);
    }

    [Fact]
    public void Chime_IsIndependentOfReadBufferSize()
    {
        byte[] normal = ReadAll(new AudioTestChimeWaveProvider(stereo: true));
        byte[] small = ReadAll(new AudioTestChimeWaveProvider(stereo: true), bufferSize: 60);

        Assert.Equal(normal, small);
    }

    [Fact]
    public void Chime_RespectsCustomSampleRateAndSoftwareGain()
    {
        var provider = new AudioTestChimeWaveProvider(stereo: true, sampleRate: 44_100, gain: AudioTestChimeWaveProvider.DefaultPlaybackGain);
        byte[] audio = ReadAll(provider);
        ReadOnlySpan<float> samples = MemoryMarshal.Cast<byte, float>(audio);

        Assert.Equal(44_100, provider.WaveFormat.SampleRate);
        Assert.Equal((int)Math.Round(44_100 * AudioTestChimeWaveProvider.DurationSeconds) * 2, samples.Length);
        float maxAbs = 0;
        foreach (float sample in samples)
        {
            maxAbs = Math.Max(maxAbs, Math.Abs(sample));
        }

        Assert.InRange(maxAbs, 0.11f, 0.16f);
    }

    private static byte[] ReadAll(AudioTestChimeWaveProvider provider, int bufferSize = 4096)
    {
        var result = new List<byte>();
        byte[] buffer = new byte[bufferSize];
        int read;
        while ((read = provider.Read(buffer)) > 0)
        {
            result.AddRange(buffer.AsSpan(0, read).ToArray());
        }

        return [.. result];
    }

    private static (double Left, double Right) SegmentEnergy(
        ReadOnlySpan<float> samples,
        double startSeconds,
        double endSeconds)
    {
        int startFrame = (int)(startSeconds * AudioTestChimeWaveProvider.SampleRate);
        int endFrame = (int)(endSeconds * AudioTestChimeWaveProvider.SampleRate);
        double left = 0;
        double right = 0;
        for (int frame = startFrame; frame < endFrame; frame++)
        {
            left += Math.Abs(samples[frame * 2]);
            right += Math.Abs(samples[(frame * 2) + 1]);
        }

        return (left, right);
    }

    private static float SegmentPeak(
        ReadOnlySpan<float> samples,
        double startSeconds,
        double endSeconds)
    {
        int startFrame = (int)(startSeconds * AudioTestChimeWaveProvider.SampleRate);
        int endFrame = (int)(endSeconds * AudioTestChimeWaveProvider.SampleRate);
        float peak = 0;
        for (int frame = startFrame; frame < endFrame; frame++)
        {
            peak = Math.Max(peak, Math.Max(Math.Abs(samples[frame * 2]), Math.Abs(samples[(frame * 2) + 1])));
        }

        return peak;
    }
}
