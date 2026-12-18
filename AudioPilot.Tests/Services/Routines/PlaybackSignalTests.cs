using System.Text.Json;
using AudioPilot.Models;
using AudioPilot.Services.Audio.Metering;
using AudioPilot.Services.Routines;
using AudioPilot.Tests.Helpers;
using AudioPilot.Tests.TestDoubles;
using static AudioPilot.Services.Routines.RoutineActivityMonitor;

namespace AudioPilot.Tests.Services.Routines;

public sealed class PlaybackSignalTests
{
    private const string Source = @"C:\Apps\Voice.exe";
    private const string Music = @"C:\Apps\Music.exe";

    private static AudioRoutine Routine() => new()
    {
        Name = "Signal",
        TriggerKind = RoutineTriggerKind.Application,
        TriggerAppPath = Source,
        ApplicationTriggerMode = ApplicationTriggerMode.PlaybackActive,
        PlaybackSignal = new() { ThresholdDb = -28, MinimumActiveMilliseconds = 0, QuietMilliseconds = 200, CooldownMilliseconds = 500 },
        AppAudioRules = [new() { AppPath = Music, Duck = true, VolumePercent = 60 }],
        RestorePreviousAudioOnDeactivate = true,
    };

    [Fact]
    public void GateRequiresSustainedInputAndSustainedQuietBeforeCooldown()
    {
        var gate = new PlaybackSignalGate(new()
        {
            ThresholdDb = -20,
            MinimumActiveMilliseconds = 100,
            QuietMilliseconds = 200,
            CooldownMilliseconds = 500,
        });
        Assert.False(gate.Update(-19, 0));
        Assert.False(gate.Update(-21, 90));
        Assert.False(gate.Update(-20, 100));
        Assert.False(gate.Update(-19, 199));
        Assert.True(gate.Update(-19, 200));
        Assert.True(gate.Update(-40, 250));
        Assert.True(gate.Update(-23, 400)); // Hold within the 3 dB release band.
        Assert.True(gate.Update(-25, 450));
        Assert.True(gate.Update(-25, 649));
        Assert.False(gate.Update(-25, 650));
        Assert.False(gate.Update(-1, 1149));
        Assert.False(gate.Update(-1, 1150));
        Assert.True(gate.Update(-1, 1250));
    }

    [Fact]
    public void CustomReleaseAndPreviewUseTheSameBoundariesAndTimers()
    {
        var settings = new PlaybackSignalSettings
        {
            ThresholdDb = -30,
            ReleaseThresholdDb = -45,
            QuietMilliseconds = 200,
            CooldownMilliseconds = 500,
        };
        var gate = new PlaybackSignalGate(settings);
        Assert.Equal(SignalStage.Unavailable, gate.Stage);
        Assert.False(gate.Update(-30, 0));
        Assert.False(gate.Update(-30, 50));
        Assert.Equal(SignalStage.Attack, gate.Stage);
        Assert.Equal(.5, gate.Progress);
        Assert.True(gate.Update(-30, 100));
        Assert.True(gate.Update(-45, 150));
        Assert.Equal(SignalStage.Active, gate.Stage);
        Assert.Equal(1, gate.Progress);
        Assert.True(gate.Update(-46, 200));
        Assert.True(gate.Update(-46, 300));
        Assert.Equal(SignalStage.Release, gate.Stage);
        Assert.Equal(.5, gate.Progress);
        Assert.False(gate.Update(-46, 400));
        Assert.False(gate.Update(-5, 650));
        Assert.Equal(SignalStage.Cooldown, gate.Stage);
        Assert.Equal(.5, gate.Progress);
        Assert.False(gate.Update(-31, 900));
        Assert.Equal(SignalStage.Below, gate.Stage);
        Assert.Equal(0, gate.Progress);
    }

    [Fact]
    public void PreviewKeepsSeparateProcessesAndResetsOnEdits()
    {
        static AudioMeterSnapshot Sample(uint pid, float peak) => new(1, 0, new([
            AudioMeterReading.FromPeak(new(AudioMixerMode.Output, "device", "session", pid), peak),
        ], AudioMeterModes.Output), TimeSpan.Zero, 0, true);
        AudioMeterSnapshot ended = new(1, 0, new([], AudioMeterModes.Output), TimeSpan.Zero, 0, true);
        var preview = new SignalPreviewState();
        var settings = new PlaybackSignalSettings { QuietMilliseconds = 200 };
        var first = Sample(1, .1f);
        var second = Sample(2, .1f);
        Assert.Equal(SignalStage.Attack, preview.Observe(first, settings, 0).Stage);
        Assert.Equal(SignalStage.Attack, preview.Observe(second, settings, 100).Stage);
        Assert.Equal(SignalStage.Active, preview.Observe(second, settings, 200).Stage);
        Assert.Equal(SignalStage.Unavailable, preview.Observe(Sample(2, float.NaN), settings, 250).Stage);
        Assert.Equal(SignalStage.Release, preview.Observe(ended, settings, 300).Stage);
        Assert.Equal(SignalStage.Unavailable, preview.Observe(ended, settings, 500).Stage);
        settings = settings with { MinimumActiveMilliseconds = 0 };
        Assert.Equal(SignalStage.Active, preview.Observe(first, settings, 600).Stage);
        Assert.Equal(SignalStage.Below, preview.Observe(first, settings with { ThresholdDb = -10 }, 650).Stage);
        Assert.Equal(SignalStage.Invalid, preview.Observe(first, settings with { QuietMilliseconds = -1 }, 700).Stage);
    }

    [Fact]
    public void ReleaseThresholdDefaultsToTrackingAndRejectsInvalidOverrides()
    {
        var routine = Routine();
        var original = routine.PlaybackSignal!;
        Assert.Equal(-31, original.EffectiveReleaseThresholdDb);
        Assert.DoesNotContain("ReleaseThresholdDb", JsonSerializer.Serialize(routine, SettingsJson.Options), StringComparison.Ordinal);
        var fingerprint = routine.TriggerFingerprint;
        routine.PlaybackSignal = original with { ReleaseThresholdDb = -63 };
        Assert.Null(routine.ValidateTriggers());
        Assert.NotEqual(fingerprint, routine.TriggerFingerprint);
        foreach (int invalid in new[] { -64, -28, -27 })
        {
            routine.PlaybackSignal = original with { ReleaseThresholdDb = invalid };
            Assert.Contains("at least 1 dB below", routine.ValidateTriggers(), StringComparison.Ordinal);
            Assert.Empty(routine.ExpandAutomaticTriggers());
            Assert.Throws<InvalidDataException>(() => RoutinePreset.From(routine).Validate());
        }
    }

    [Fact]
    public void MissingOrStalledSamplesNeverOpenTheGateOrHoldItIndefinitely()
    {
        var gate = new PlaybackSignalGate(new());
        Assert.False(gate.Update(-15, 0));
        Assert.False(gate.Update(-15, 10000));
        Assert.False(gate.Update(null, 10050));
        Assert.False(gate.Update(-15, 10100));
        Assert.True(gate.Update(-15, 10200));
        Assert.True(gate.Update(float.NaN, 10300));
        Assert.True(gate.Update(null, 12299));
        Assert.False(gate.Update(null, 12300));
        Assert.False(gate.Update(-15, 12400));
        Assert.True(gate.Update(-15, 12500));
        Assert.True(gate.Update(-80, 12600));
        Assert.True(gate.Update(null, 13000));
        Assert.False(gate.Update(-80, 13350));
    }

    [Fact]
    public void PeakUsesOnlyMatchingPlaybackSessionsAndDistinguishesSilenceFromNoRead()
    {
        AudioMeterSnapshot snapshot = new(1, 0, new([
            AudioMeterReading.FromPeak(new(AudioMixerMode.Output, "endpoint"), 1),
            AudioMeterReading.FromPeak(new(AudioMixerMode.Input, "mic", "record", 42), 1),
            AudioMeterReading.FromPeak(new(AudioMixerMode.Output, "endpoint", "loud", 42), .1f),
            AudioMeterReading.FromPeak(new(AudioMixerMode.Output, "endpoint2", "soft", 42), .01f),
            AudioMeterReading.FromPeak(new(AudioMixerMode.Output, "endpoint", "silent", 43), 0),
            AudioMeterReading.FromPeak(new(AudioMixerMode.Output, "endpoint", "unknown", 44), float.NaN),
        ], AudioMeterModes.Output), TimeSpan.Zero, 0, true);
        Assert.Equal(-20f, PlaybackSignalLevels.PeakDb(snapshot, 42));
        Assert.Equal(-20f, PlaybackSignalLevels.PeakDb(snapshot));
        Assert.Equal(-96f, PlaybackSignalLevels.PeakDb(snapshot, 43));
        Assert.Null(PlaybackSignalLevels.PeakDb(snapshot, 44));
        Assert.Null(PlaybackSignalLevels.PeakDb(snapshot, 45));
        Assert.Null(PlaybackSignalLevels.PeakDb(null));
        Dictionary<int, float> levels = [];
        PlaybackSignalLevels.GroupByProcess(snapshot, levels);
        Assert.Equal(2, levels.Count);
        Assert.Equal(-20f, levels[42]);
        Assert.Equal(-96f, levels[43]);
        PlaybackSignalLevels.GroupByProcess(null, levels);
        Assert.Empty(levels);
    }

    [Fact]
    public void IntermittentMeterFailuresCancelAttackWithoutReallocatingThePreviewGate()
    {
        static AudioMeterSnapshot Sample(float peak) => new(1, 0, new([
            AudioMeterReading.FromPeak(new(AudioMixerMode.Output, "device", "session", 7), peak),
        ], AudioMeterModes.Output), TimeSpan.Zero, 0, true);
        var good = Sample(.1f);
        var failed = Sample(float.NaN);
        var settings = new PlaybackSignalSettings();
        var preview = new SignalPreviewState();
        preview.Observe(good, settings, 0);
        preview.Observe(failed, settings, 50);
        long before = GC.GetAllocatedBytesForCurrentThread();
        bool activated = false;
        for (int i = 1; i <= 1000; i++)
        {
            activated |= preview.Observe(good, settings, i * 100).Stage == SignalStage.Active;
            activated |= preview.Observe(failed, settings, i * 100 + 50).Stage == SignalStage.Active;
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.False(activated);
        Assert.True(allocated < 8192, $"Alternating meter availability allocated {allocated} bytes.");
    }

    [Fact]
    public void RepeatedLevelGroupingAndGateChecksReuseStorage()
    {
        AudioMeterSnapshot snapshot = new(1, 0, new([.. Enumerable.Range(1, 256).Select(id =>
            AudioMeterReading.FromPeak(new(AudioMixerMode.Output, "endpoint", $"session-{id}", (uint)id), .25f))],
            AudioMeterModes.Output), TimeSpan.Zero, 0, true);
        Dictionary<int, float> levels = [];
        var settings = new PlaybackSignalSettings();
        var preview = new SignalPreviewState();
        preview.Observe(snapshot, settings, 0);
        var gate = new PlaybackSignalGate(settings);
        PlaybackSignalLevels.GroupByProcess(snapshot, levels);
        Assert.False(gate.Update(levels[1], 0));
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int index = 1; index <= 1000; index++)
        {
            PlaybackSignalLevels.GroupByProcess(snapshot, levels);
            gate.Update(levels[1], index * 50);
            preview.Observe(snapshot, settings, index * 50);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(gate.Open);
        Assert.Equal(256, levels.Count);
        Assert.True(allocated < 8192, $"Processing 1,000 existing peak snapshots allocated {allocated} bytes.");
    }

    [Fact]
    public void SignalRoundTripsThroughSettingsRuntimeAndAnonymousPresets()
    {
        var original = Routine();
        original.PlaybackSignal = original.PlaybackSignal! with { ReleaseThresholdDb = -47 };
        string json = JsonSerializer.Serialize(original, SettingsJson.Options);
        var restored = JsonSerializer.Deserialize<AudioRoutine>(json, SettingsJson.Options)!;
        Assert.Null(restored.ValidateTriggers());
        Assert.Equal(original.PlaybackSignal, Assert.Single(restored.Clone().ExpandAutomaticTriggers()).PlaybackSignal);
        Assert.Equal(original.TriggerFingerprint, restored.TriggerFingerprint);
        var preset = SharedPreset.Parse(new SharedPreset(1, RoutinePreset.From(restored)).Export(), midi: false);
        var mapped = preset.Routine!.Create("Mapped", slot => slot.Index == 1 ? Source : Music, _ => throw new InvalidOperationException());
        Assert.Equal(original.PlaybackSignal, mapped.PlaybackSignal);
        Assert.Throws<InvalidDataException>(() => preset.Routine.Create("Mapped", _ => Music, _ => throw new InvalidOperationException()));
        restored.PlaybackSignal = original.PlaybackSignal! with { QuietMilliseconds = 900 };
        Assert.NotEqual(original.TriggerFingerprint, restored.TriggerFingerprint);
        restored.ApplicationTriggerMode = ApplicationTriggerMode.CaptureActive;
        Assert.Null(restored.PlaybackSignal);
        Assert.DoesNotContain("PlaybackSignal", JsonSerializer.Serialize(restored, SettingsJson.Options), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(-61, 100, 0, 0)]
    [InlineData(0, 100, 0, 0)]
    [InlineData(-60, 99, 0, 0)]
    [InlineData(-60, 10001, 0, 0)]
    [InlineData(-1, 100, -1, 0)]
    [InlineData(-1, 100, 5001, 0)]
    [InlineData(-1, 100, 0, -1)]
    [InlineData(-1, 100, 0, 30001)]
    public void InvalidBoundsCannotSilentlyBecomeOrdinaryPlayback(int threshold, int quiet, int hold, int cooldown)
    {
        var routine = Routine();
        routine.PlaybackSignal = new()
        {
            ThresholdDb = threshold,
            QuietMilliseconds = quiet,
            MinimumActiveMilliseconds = hold,
            CooldownMilliseconds = cooldown,
        };
        Assert.NotNull(routine.ValidateTriggers());
        Assert.Empty(routine.ExpandAutomaticTriggers());
        Assert.Throws<InvalidDataException>(() => RoutinePreset.From(routine).Validate());
    }

    [Fact]
    public void FeedbackAndPermanentReductionsAreBlockedOnlyForSignalTriggers()
    {
        var routine = Routine();
        routine.RestorePreviousAudioOnDeactivate = false;
        Assert.NotNull(routine.ValidateTriggers());
        Assert.Empty(routine.ExpandAutomaticTriggers());
        routine.AppAudioRules![0].Duck = false;
        Assert.Null(routine.ValidateTriggers());
        routine.AppAudioRules[0].AppPath = Source.ToUpperInvariant();
        Assert.NotNull(routine.ValidateTriggers());
        routine.AppAudioRules = null;
        routine.RouteToApplication = true;
        routine.AppVolumePercent = 30;
        Assert.NotNull(routine.ValidateTriggers());
        routine.PlaybackSignal = null;
        Assert.Null(routine.ValidateTriggers());
        routine.Triggers[0] = routine.Triggers[0] with { ApplicationMode = ApplicationTriggerMode.CaptureActive, PlaybackSignal = new() };
        Assert.NotNull(routine.ValidateTriggers());
        Assert.Empty(routine.ExpandAutomaticTriggers());
    }

    [Fact]
    public void FeedbackIncludesKnownLauncherChildrenAndPackagedAliases()
    {
        var routine = Routine();
        routine.TriggerAppPath = @"C:\Apps\Steam\Steam.exe";
        routine.AppAudioRules![0].AppPath = @"C:\Apps\Steam\bin\steamwebhelper.exe";
        Assert.NotNull(routine.ValidateTriggers());
        routine.AppAudioRules[0].AppPath = @"C:\Other\steamwebhelper.exe";
        Assert.Null(routine.ValidateTriggers());
        routine.TriggerAppPath = "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App";
        routine.AppAudioRules[0].AppPath = @"C:\Program Files\WindowsApps\Microsoft.WindowsNotepad_11.2512.29.0_x64__8wekyb3d8bbwe\Notepad\Notepad.exe";
        Assert.NotNull(routine.ValidateTriggers());
    }

    [Fact]
    public void FeedbackGuardFollowsLiveAncestorsButRejectsReusedParentsAndCycles()
    {
        var routine = Routine();
        var provider = new FakeRoutineProcessSnapshotProvider();
        var source = new RoutineProcessSnapshot(10, Source, 20, StartTimeUtcTicks: 100);
        provider.SetTryCaptureResult(new(20, @"C:\Apps\Helper.exe", 30, StartTimeUtcTicks: 90));
        provider.SetTryCaptureResult(new(30, Music, StartTimeUtcTicks: 80));
        Assert.True(PlaybackSignalMonitor.WouldModifySource(routine, source, provider));
        provider.SetTryCaptureResult(new(30, Music, StartTimeUtcTicks: 95));
        Assert.False(PlaybackSignalMonitor.WouldModifySource(routine, source, provider));
        provider.SetTryCaptureResult(new(30, @"C:\Apps\Other.exe", 10, StartTimeUtcTicks: 80));
        Assert.False(PlaybackSignalMonitor.WouldModifySource(routine, source, provider));
        Assert.Equal(6, provider.TryCaptureCallCount);
        Assert.Equal(0, provider.CaptureAllCallCount);
    }

    [Fact]
    public async Task QuietDuringDelayedRecheckRetriesOnlyAfterLevelReturns()
    {
        int attempts = 0;
        using var activity = new RoutineActivityMonitor(
            (_, _, _) => ++attempts == 1 ? throw new SignalBelowThresholdException() : Task.CompletedTask,
            (_, _) => Task.CompletedTask, (_, _) => false, _ => Assert.Fail("Silence isn't a monitor error."));
        var target = new Target(Routine());
        var key = new Key(target.Trigger, 42);
        var token = TestContext.Current.CancellationToken;
        Dictionary<Key, Observation> matches = new() { [key] = new(target, 123, true) };
        await activity.ReconcileAsync(matches, false, 1, token);
        matches[key] = new(target, 123, false);
        await activity.ReconcileAsync(matches, false, 1, token);
        Assert.Equal(1, attempts);
        matches[key] = new(target, 123, true);
        await activity.ReconcileAsync(matches, false, 1, token);
        await activity.ReconcileAsync(matches, false, 1, token);
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task PausedTriggerCannotAccumulateSignalFromAnotherTriggerOnTheSameProcess()
    {
        using var clock = new ManualTimeProvider();
        var posted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var monitor = new PlaybackSignalMonitor(clock, () => posted.TrySetResult(), static () => new PeakBackend());
        var delayed = Routine();
        delayed.PlaybackSignal = delayed.PlaybackSignal! with { MinimumActiveMilliseconds = 100 };
        Target[] targets = [new(Routine()), new(delayed)];
        Dictionary<Key, Observation> Matches() => targets.ToDictionary(t => new Key(t.Trigger, 42), t => new Observation(t, 123, true));
        var matches = Matches();
        monitor.Discover(targets, matches, null, false);
        await posted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        monitor.Update(matches);
        Assert.Equal(targets[0].Trigger, Assert.Single(matches).Key.Trigger);

        matches = Matches();
        monitor.Discover(targets, matches, null, true);
        posted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        clock.Advance(TimeSpan.FromMilliseconds(120));
        monitor.Discover(targets, Matches(), null, true);
        await posted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        monitor.Update(matches);
        Assert.Equal(targets[0].Trigger, Assert.Single(matches).Key.Trigger);
    }

    [Fact]
    public async Task OneSamplerServesMatchingTriggersAndReleasesReadersDuringQuietTail()
    {
        using var clock = new ManualTimeProvider();
        var backend = new PeakBackend();
        var posted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int created = 0;
        using var monitor = new PlaybackSignalMonitor(clock, () => posted.TrySetResult(),
            () => { Interlocked.Increment(ref created); return backend; });
        var quiet = Routine();
        quiet.PlaybackSignal = quiet.PlaybackSignal! with { ThresholdDb = -10 };
        var ordinary = Routine();
        ordinary.PlaybackSignal = null;
        Target[] targets = [new(Routine()), new(quiet), new(ordinary)];
        Dictionary<Key, Observation> Matches() => targets.ToDictionary(t => new Key(t.Trigger, 42), t => new Observation(t, 123, true));
        monitor.Discover(targets, [], null, false);
        monitor.Discover(targets, Matches(), null, true);
        Assert.False(monitor.NeedsWatchdog);
        Assert.Equal(0, created);
        var observations = Matches();
        monitor.Discover(targets, observations, null, false);
        Assert.Equal(targets[2].Trigger, Assert.Single(observations).Key.Trigger);
        await posted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(1, created);
        Assert.True(monitor.Update(observations));
        Assert.False(monitor.Update(observations));
        Assert.Equal(2, observations.Count);
        Assert.True(monitor.IsAboveReleaseLevel(42, targets[0].Routine.PlaybackSignal!));
        Assert.False(monitor.IsAboveReleaseLevel(42, targets[0].Routine.PlaybackSignal!, started: 124));
        Assert.False(monitor.IsAboveReleaseLevel(42, targets[1].Routine.PlaybackSignal!));
        observations.Clear();
        monitor.Discover(targets, observations, null, false);
        await backend.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(monitor.Update(observations));
        Assert.False(Assert.Single(observations).Value.Known);
        clock.Advance(TimeSpan.FromMilliseconds(200));
        Assert.True(monitor.Update(observations));
        Assert.Empty(observations);
        Assert.False(monitor.NeedsWatchdog);
        monitor.Dispose();
        await monitor.Completion.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ReturnFadeUsesFreshSamplesAndHonorsCooldownAndMinimumDuration()
    {
        using var clock = new ManualTimeProvider();
        var backend = new PeakBackend();
        var posted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var monitor = new PlaybackSignalMonitor(clock, () => posted.TrySetResult(), () => backend);
        var routine = Routine();
        routine.PlaybackSignal = routine.PlaybackSignal! with { MinimumActiveMilliseconds = 100 };
        var target = new Target(routine);
        Key key = new(target.Trigger, 42);
        Target[] targets = [target];
        Dictionary<Key, Observation> matches = new() { [key] = new(target, 123, true) };
        monitor.Discover(targets, matches, null, false);
        var token = TestContext.Current.CancellationToken;
        await posted.Task.WaitAsync(TimeSpan.FromSeconds(5), token);

        async Task Sample(int milliseconds, float peak)
        {
            // Advance to one deadline at a time. A larger jump can wake the worker
            // before the clock reaches its final timestamp, shortening the attack.
            var interval = PlaybackSignalMonitor.SampleInterval;
            for (var remaining = TimeSpan.FromMilliseconds(milliseconds); remaining > TimeSpan.Zero; remaining -= interval)
            {
                await clock.WaitForActiveTimerAsync(token);
                backend.Peak = peak;
                posted = new(TaskCreationOptions.RunContinuationsAsynchronously);
                clock.Advance(interval);
                await posted.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            }
        }

        Assert.False(monitor.Update(matches));
        await Sample(100, .1f);
        Assert.True(monitor.Update(matches));
        Assert.True(matches[key].Known);
        await Sample(50, 0);
        monitor.Update(matches);
        await Sample(200, 0);
        Assert.True(monitor.Update(matches));
        Assert.Empty(matches);

        await Sample(400, .1f);
        Assert.False(monitor.TryReopen(key));
        await Sample(100, .1f);
        Assert.False(monitor.TryReopen(key));
        Assert.False(monitor.TryReopen(key));
        await Sample(100, .1f);
        Assert.True(monitor.TryReopen(key));
        Assert.True(monitor.Update(matches));
        Assert.Equal(123, matches[key].Started);
        monitor.Discover(targets, [], null, false);
        Assert.False(monitor.TryReopen(key));
    }

    private sealed class PeakBackend : IAudioMeterBackend
    {
        internal volatile float Peak = .1f;
        internal TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public AudioMeterBatch Read(AudioMeterModes modes, bool refresh, CancellationToken cancellationToken) =>
            new([AudioMeterReading.FromPeak(new(AudioMixerMode.Output, "endpoint", "session", 42), Peak)], modes);

        public void Dispose() => Disposed.TrySetResult();
    }
}
