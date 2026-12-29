using System.Runtime.InteropServices;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Services.Audio;

[Trait(TestCategories.Execution, TestCategories.Pure)]
public sealed class RoutineSoundWaveProviderTests
{
    [Fact]
    public void CueHasPreRollThreeWarmNotesAndCleanSilentTail()
    {
        var provider = new RoutineSoundWaveProvider();
        int framesPerMillisecond = provider.WaveFormat.SampleRate / 1_000;
        var samples = new float[framesPerMillisecond * 500];
        int firstCount = provider.Read(MemoryMarshal.AsBytes(samples.AsSpan(0, 113)));
        int restCount = provider.Read(MemoryMarshal.AsBytes(samples.AsSpan(113)));
        int frames = (firstCount + restCount) / sizeof(float);

        Assert.Equal(113 * sizeof(float), firstCount);
        Assert.Equal(framesPerMillisecond * 420, frames);
        Assert.DoesNotContain(samples[..(60 * framesPerMillisecond)], value => value != 0);
        Assert.DoesNotContain(samples[(130 * framesPerMillisecond)..(142 * framesPerMillisecond)], value => value != 0);
        Assert.DoesNotContain(samples[(370 * framesPerMillisecond)..(420 * framesPerMillisecond)], value => value != 0);
        AssertNote(60, 130);
        AssertNote(142, 210);
        AssertNote(210, 370);
        Assert.All(samples[..frames], sample => Assert.InRange(sample, -0.12f, 0.12f));
        Assert.Equal(0, provider.Read(MemoryMarshal.AsBytes(samples.AsSpan())));

        void AssertNote(int startMs, int endMs) =>
            Assert.InRange(samples[(startMs * framesPerMillisecond)..(endMs * framesPerMillisecond)].Max(MathF.Abs), 0.06f, 0.11f);
    }

    [Fact]
    public void CueSupportsCustomDeviceSampleRate()
    {
        var provider = new RoutineSoundWaveProvider(44_100);
        var buffer = new byte[44_100 * sizeof(float)];
        int bytesRead = provider.Read(buffer);
        Assert.Equal(44_100, provider.WaveFormat.SampleRate);
        Assert.Equal((int)Math.Round(44_100 * RoutineSoundWaveProvider.DurationSeconds) * sizeof(float), bytesRead);
    }
}
