using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.Services.Speech;
using static AudioPilot.Services.Routines.RoutineActivityMonitor;

namespace AudioPilot.Tests.Services.Routines;

[Collection("WpfApplicationIsolation")]
public sealed class SpeechMonitorTests
{
    private const string App = @"C:\Apps\Voice.exe";

    [Fact]
    public void GateUsesFramesHysteresisQuietTimeAndCooldown()
    {
        int changes = 0;
        var gate = new SpeechGate(new() { QuietMilliseconds = 128, CooldownMilliseconds = 320 }, () => changes++);
        Assert.Null(gate.Read(0));
        for (int i = 0; i < 2; i++) gate.Observe(.99f, 32 * i);
        Assert.False(gate.Read(32));
        gate.Observe(.5f, 64);
        Assert.True(gate.Read(64));
        for (int i = 1; i <= 5; i++) gate.Observe(.4f, 64 + 32 * i);
        Assert.True(gate.Read(224));
        for (int i = 1; i <= 3; i++) gate.Observe(.1f, 224 + 32 * i);
        Assert.True(gate.Read(320));
        gate.Observe(.1f, 352);
        Assert.False(gate.Read(352));
        for (int i = 1; i <= 11; i++) gate.Observe(.9f, 352 + 32 * i);
        Assert.False(gate.Read(704));
        gate.Observe(.9f, 736);
        Assert.True(gate.Read(736));
        Assert.Null(gate.Read(1037));
        gate.Observe(.99f, 1050);
        Assert.False(gate.Read(1050));
        gate.Observe(float.NaN, 1060);
        Assert.Null(gate.Read(1060));
        Assert.Equal(4, changes);
    }

    [Fact]
    public void AudioQueueHonorsSilenceDiscontinuityOverflowAndStalls()
    {
        SpeechFrames frames = new();
        float[] output = new float[512];
        short[] chunk = [.. Enumerable.Repeat((short)16384, 256)];
        frames.Push(chunk, false, false, 10);
        Assert.False(frames.Take(output, 10, out _));
        frames.Push(chunk, true, false, 26);
        Assert.True(frames.Take(output, 26, out _));
        Assert.All(output[..256], sample => Assert.Equal(.5f, sample));
        Assert.All(output[256..], sample => Assert.Equal(0, sample));
        frames.Push(chunk, false, false, 44);
        frames.Push(chunk, false, true, 50);
        Assert.False(frames.Take(output, 51, out bool gap));
        Assert.True(gap);
        frames.Push(chunk, false, false, 60);
        Assert.True(frames.Take(output, 60, out gap));
        Assert.False(gap);
        for (int i = 0; i < 13; i++) frames.Push(chunk, false, false, 100);
        Assert.False(frames.Take(output, 100, out _));
        frames.Push(chunk, false, false, 105);
        Assert.False(frames.Take(output, 500, out _));
        frames.Push(chunk, false, false, 510);
        frames.Clear();
        Assert.False(frames.Take(output, 510, out _));
    }

    [Fact]
    public void SmallCapturePacketsWakeOnTheFirstCompleteFrameWithoutExtraLatency()
    {
        SpeechFrames frames = new();
        short[] packet = new short[160]; // 10 ms at 16 kHz
        float[] frame = new float[SpeechDetector.FrameSamples];
        int wakes = 0, processed = 0;
        for (int i = 1; i <= 160; i++)
        {
            long now = i * 10;
            if (frames.Push(packet, i % 2 == 0, false, now))
            {
                wakes++;
                while (frames.Take(frame, now, out bool gap))
                {
                    Assert.False(gap);
                    processed++;
                }
            }
            Assert.Equal(i * packet.Length / frame.Length, processed);
        }
        Assert.Equal(50, wakes);
    }

    [Fact]
    public void BacklogNeedsOneWakeButIncompleteDiscontinuitiesWakeImmediately()
    {
        SpeechFrames frames = new();
        short[] packet = new short[SpeechDetector.FrameSamples];
        float[] frame = new float[SpeechDetector.FrameSamples];
        Assert.True(frames.Push(packet, false, false, 32));
        Assert.False(frames.Push(packet, false, false, 64));
        Assert.True(frames.Take(frame, 64, out _));
        Assert.True(frames.Take(frame, 64, out _));
        Assert.True(frames.Push([1], false, true, 65));
        Assert.False(frames.Take(frame, 65, out bool gap));
        Assert.True(gap);
        Assert.True(frames.Push([2], false, false, 316));
        Assert.False(frames.Take(frame, 316, out gap));
        Assert.True(gap);
        Assert.True(frames.Push(new short[4096], false, false, 317));
        Assert.False(frames.Take(frame, 317, out gap));
        Assert.True(gap);
        frames.Clear(close: true);
        Assert.False(frames.Push(packet, false, true, 318));
    }

    [Fact]
    public void EmptyQueueSignalsStalledDetectorOnceAndRejectsCallbacksAfterRevocation()
    {
        SpeechFrames frames = new();
        float[] output = new float[512];
        short[] chunk = new short[512];
        frames.Push(chunk, false, false, 0);
        Assert.True(frames.Take(output, 0, out _));
        Assert.False(frames.Take(output, 251, out bool gap));
        Assert.True(gap);
        Assert.False(frames.Take(output, 500, out gap));
        Assert.False(gap);
        frames.Push(chunk, false, false, 501);
        frames.Clear(close: true);
        frames.Push(chunk, false, false, 502);
        Assert.False(frames.Take(output, 503, out _));
    }

    [Fact]
    public void ExpiredPreviewDoesNotDependOnDiscoveryOrStopSharedRoutine()
    {
        Assert.SkipUnless(OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348), "Process loopback requires Windows build 20348 or later.");
        Assert.SkipUnless(SpeechDetector.IsAvailable, "The speech model is unavailable.");
        // Unresolvable identity. The worker cannot open any device.
        const int pid = int.MaxValue;
        SpeechSettings settings = new();
        using var timeout = new CancellationTokenSource();
        SpeechAnalysis.StopAll();
        try
        {
            SpeechAnalysis.Authorize(App, settings);
            int generation = SpeechAnalysis.Generation;
            using var routine = SpeechAnalysis.Subscribe(App, settings, pid, 1);
            using var preview = SpeechAnalysis.Subscribe(App, settings, pid, 1, null, generation, timeout.Token);
            Assert.NotNull(routine);
            Assert.NotNull(preview);
            timeout.Cancel();
            Assert.False(preview.Current);
            Assert.True(routine.Current);
            Assert.Null(SpeechAnalysis.Subscribe(App, settings, pid, 1, null, generation, timeout.Token));
            SpeechAnalysis.StopAll();
            SpeechAnalysis.Authorize(App, settings);
            Assert.False(routine.Current);
            Assert.Null(SpeechAnalysis.Subscribe(App, settings, pid, 1, null, generation, CancellationToken.None));
        }
        finally { SpeechAnalysis.StopAll(); }
    }

    [Fact]
    public void FullSpeechWorkerPoolReportsPartialAvailabilityAndRecovers()
    {
        Assert.SkipUnless(OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348), "Process loopback requires Windows build 20348 or later.");
        Assert.SkipUnless(SpeechDetector.IsAvailable, "The speech model is unavailable.");
        SpeechSettings settings = new();
        var target = new Target(new AudioRoutine
        {
            TriggerKind = RoutineTriggerKind.Application,
            TriggerAppPath = App,
            ApplicationTriggerMode = ApplicationTriggerMode.PlaybackActive,
            Speech = settings,
        });
        SpeechAnalysis.StopAll();
        try
        {
            SpeechAnalysis.Authorize(App, settings);
            using var monitor = new SpeechActivityMonitor(() => { });
            void Refresh(int count)
            {
                Dictionary<Key, Observation> matches = [];
                // Impossible PIDs, so the workers can never open audio capture.
                for (int i = 0; i < count; i++)
                    matches[new(target.Trigger, int.MaxValue - i)] = new(target, 1, true);
                monitor.Discover([target], matches, null, false);
            }
            Refresh(9);
            Assert.Equal(8, monitor.PlaybackSources(target.Trigger, false).Length);
            Assert.Equal(SpeechNotice.SourceLimit, SpeechAnalysis.RoutineNotices);
            Refresh(7);
            Assert.Equal(SpeechNotice.None, SpeechAnalysis.RoutineNotices);
        }
        finally { SpeechAnalysis.StopAll(); }
    }

    [Fact]
    public void DiagnosticsOnlyOffersAuthorizationForSupportedTriggers()
    {
        SpeechAnalysis.StopAll();
        var settings = new SpeechSettings { Source = SpeechSource.Microphone, MicrophoneId = "test-only" };
        var microphone = new Target(new AudioRoutine
        {
            TriggerKind = RoutineTriggerKind.Application,
            ApplicationTriggerMode = ApplicationTriggerMode.PlaybackActive,
            Speech = settings,
        });
        var invalid = new Target(new AudioRoutine
        {
            TriggerKind = RoutineTriggerKind.Application,
            ApplicationTriggerMode = ApplicationTriggerMode.PlaybackActive,
            Speech = new(),
            TriggerAppPath = "relative.exe",
        });
        using (var monitor = new SpeechActivityMonitor(() => { }, (_, _, _, _, _) => null))
        {
            monitor.Discover([invalid], [], null, false);
            Assert.Equal(SpeechNotice.Unavailable, SpeechAnalysis.RoutineNotices);
            monitor.Discover([invalid, microphone], [], null, false);
            var expected = SpeechNotice.Unavailable;
            if (SpeechDetector.IsAvailable) expected |= SpeechNotice.PermissionRequired;
            Assert.Equal(expected, SpeechAnalysis.RoutineNotices);
        }
        Assert.Equal(SpeechNotice.None, SpeechAnalysis.RoutineNotices);
    }

    [Fact]
    public void PermissionIsScopedToSourceAndNeverInferredFromConfiguration()
    {
        SpeechSettings mic = new() { Source = SpeechSource.Microphone, MicrophoneId = "one" };
        SpeechAnalysis.StopAll();
        try
        {
            Assert.Null(SpeechAnalysis.Subscribe(null, mic, 0, null));
            SpeechAnalysis.Authorize(null, mic);
            Assert.Equal(SpeechDetector.IsAvailable, SpeechAnalysis.IsAuthorized(null, mic));
            Assert.False(SpeechAnalysis.IsAuthorized(null, mic with { MicrophoneId = "two" }));
            Assert.False(SpeechAnalysis.IsAuthorized(App, mic with { Source = SpeechSource.Conversation }));
            Assert.False(SpeechAnalysis.IsAuthorized(null, mic with { MicrophoneId = null }));
            Assert.False(SpeechAnalysis.IsAnalyzing);
            Assert.False(SpeechAnalysis.CanAuthorize("relative.exe", new()));
            Assert.False(SpeechAnalysis.CanAuthorize(App, new() { QuietMilliseconds = -1 }));
            Assert.Null(SpeechAnalysis.Subscribe(null, mic, 22, 42));
            Assert.Null(SpeechInput.Resolve(App, Environment.ProcessId));
        }
        finally { SpeechAnalysis.StopAll(); }
        Assert.False(SpeechAnalysis.IsAuthorized(null, mic));
    }

    [Fact]
    public async Task SwitchingSpeakersInOneUpdateDoesNotRestoreOrStackTheReduction()
    {
        var routine = new AudioRoutine
        {
            Name = "Conversation",
            TriggerKind = RoutineTriggerKind.Application,
            TriggerAppPath = App,
            ApplicationTriggerMode = ApplicationTriggerMode.PlaybackActive,
            Speech = new() { Source = SpeechSource.Conversation },
            RestorePreviousAudioOnDeactivate = true,
            AppAudioRules = [new() { AppPath = @"C:\Apps\Music.exe", Duck = true, VolumePercent = 65 }],
        };
        var target = new Target(routine);
        Dictionary<Key, Observation> matches = new() { [new(target.Trigger, 77)] = new(target, 10, true) };
        Dictionary<int, TestLease> leases = [];
        using var speech = new SpeechActivityMonitor(() => { }, (_, _, pid, _, _) => leases[pid] = new());
        int activations = 0, releases = 0;
        using var activity = new RoutineActivityMonitor(
            (_, _, _) => { activations++; return Task.CompletedTask; },
            (_, _) => { releases++; return Task.CompletedTask; }, (_, _) => activations != releases, ex => throw ex);
        async Task Tick()
        {
            speech.Update(matches);
            await activity.ReconcileAsync(matches, false, 1, TestContext.Current.CancellationToken);
        }

        speech.Discover([target], matches, null, false);
        Assert.Empty(matches);
        leases[77].State = true;
        await Tick();
        Assert.True(speech.IsOpen(routine, 77, 10));
        Assert.False(speech.IsOpen(routine, 77, 11));
        leases[77].State = false;
        leases[0].State = true;
        await Tick();
        Assert.True(speech.IsOpen(routine, 0, null));
        leases[77].State = true;
        await Tick();
        Assert.Single(matches);
        Assert.Equal(1, activations);
        Assert.Equal(0, releases);
        leases[0].State = false;
        leases[77].State = null;
        await Tick();
        Assert.Equal(1, releases);
        speech.Discover([target], matches, null, true);
        Assert.All(leases.Values, lease => Assert.False(lease.Current));
        Assert.Empty(matches);
    }

    private sealed class TestLease : ISpeechLease
    {
        public bool Current { get; private set; } = true;
        public bool? State { get; set; }
        public void Dispose() => Current = false;
    }
}
