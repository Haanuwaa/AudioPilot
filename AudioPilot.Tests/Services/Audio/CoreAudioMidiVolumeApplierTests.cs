using AudioPilot.Logging;

namespace AudioPilot.Tests.Services.Audio;

public sealed class CoreAudioMidiVolumeApplierTests
{
    [Fact]
    public void BalanceMapsFullTravelAndPreservesEncoderDirection()
    {
        Assert.Equal(-100f, CoreAudioMidiVolumeApplier.BalanceValue(false, 0));
        Assert.Equal(100f, CoreAudioMidiVolumeApplier.BalanceValue(false, 100));
        Assert.Equal(0f, CoreAudioMidiVolumeApplier.BalanceValue(false, 50));
        Assert.Equal(-2f, CoreAudioMidiVolumeApplier.BalanceValue(true, -2));
        Assert.Equal(2f, CoreAudioMidiVolumeApplier.BalanceValue(true, 2));
    }

    [Fact]
    public void ProcessNameCacheAndScalarHelpers_WorkDeterministically()
    {
        Assert.Equal(0.75f, CoreAudioMidiVolumeApplier.ComputeNextSessionScalar(0.50f, isRelative: true, 0.25f, 0.1f, 0.9f), 3);
        Assert.Equal(0.90f, CoreAudioMidiVolumeApplier.ComputeNextSessionScalar(0.85f, isRelative: true, 0.25f, 0.1f, 0.9f), 3);
        Assert.Equal(0.40f, CoreAudioMidiVolumeApplier.ComputeNextSessionScalar(0.85f, isRelative: false, 0.40f, 0.1f, 0.9f), 3);
        Assert.False(CoreAudioMidiVolumeApplier.ShouldWriteSessionScalar(0.5f, 0.5005f));
        Assert.True(CoreAudioMidiVolumeApplier.ShouldWriteSessionScalar(0.0005f, 0f));

        int calls = 0;
        using var audio = new AudioDeviceService();
        using var logger = Logger.CreateInMemoryForTests();
        var applier = new CoreAudioMidiVolumeApplier(
            audio,
            logger,
            isDeafened: () => false,
            resolveProcessName: pid => { calls++; return $"App{pid}.exe"; });

        Assert.Equal("App10", applier.GetCachedNormalizedProcessName(10, nowTick64: 1000));
        Assert.Equal("App10", applier.GetCachedNormalizedProcessName(10, nowTick64: 2500));
        Assert.Equal(1, calls);

        // Expires after 2000ms TTL.
        Assert.Equal("App10", applier.GetCachedNormalizedProcessName(10, nowTick64: 3500));
        Assert.Equal(2, calls);

        // Bounded at 128 entries: inserting >128 distinct PIDs clears and refreshes without growing unboundedly.
        for (int pid = 100; pid < 240; pid++)
        {
            Assert.Equal($"App{pid}", applier.GetCachedNormalizedProcessName(pid, nowTick64: 4000));
        }

        int callsBeforeRecheck = calls;
        Assert.Equal("App100", applier.GetCachedNormalizedProcessName(100, nowTick64: 4000));
        Assert.Equal(callsBeforeRecheck + 1, calls);
    }
}
