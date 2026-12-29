using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.Services.Speech;
using AudioPilot.Tests.TestDoubles;
using static AudioPilot.Services.Routines.RoutineActivityMonitor;

namespace AudioPilot.Tests.Services.Routines;

[Collection("WpfApplicationIsolation")]
public sealed class SpeechDuckingIntegrationTests
{
    private const string Chat = @"C:\Apps\Chat.exe";
    private const string Music = @"C:\Apps\Music.exe";

    public enum Release { Quiet, Stall, Pause, ConflictingLauncher, Reopen }

    [Theory]
    [InlineData(SpeechSource.Application, true)]
    [InlineData(SpeechSource.Application, false)]
    [InlineData(SpeechSource.Conversation, true)]
    [InlineData(SpeechSource.Conversation, false)]
    public void PermissionIsScopedToTheChosenRecordingRestriction(SpeechSource source, bool restricted)
    {
        var settings = new SpeechSettings { Source = source, RequireAppCapture = restricted };
        SpeechAnalysis.StopAll();
        try
        {
            SpeechAnalysis.Authorize(Chat, settings);
            Assert.Equal(SpeechAnalysis.CanAuthorize(Chat, settings), SpeechAnalysis.IsAuthorized(Chat, settings));
            Assert.False(SpeechAnalysis.IsAuthorized(Chat, settings with { RequireAppCapture = !restricted }));
            Assert.False(SpeechAnalysis.IsAuthorized(Music, settings));
            Assert.False(SpeechAnalysis.IsAnalyzing);
        }
        finally { SpeechAnalysis.StopAll(); }
    }

    [Fact]
    public void IdleRestrictedTriggersSkipPlaybackDiscoveryUnlessOtherTriggersNeedIt()
    {
        var original = RoutinePreset.Conversation.Create("Call", slot => slot.Index == 1 ? Chat : Music,
            _ => throw new InvalidOperationException());
        var unrestricted = new Target(Assert.Single(original.ExpandAutomaticTriggers()));
        original.Speech = original.Speech! with { RequireAppCapture = true };
        var restricted = new Target(Assert.Single(original.ExpandAutomaticTriggers()));
        int playbackReads = 0;
        HashSet<int> Read(ApplicationTriggerMode mode)
        {
            if (mode == ApplicationTriggerMode.PlaybackActive) playbackReads++;
            return [];
        }
        Scan([restricted], Read);
        Assert.Equal(0, playbackReads);
        Scan([restricted, unrestricted], Read);
        Assert.Equal(1, playbackReads);
    }

    [Theory]
    [InlineData(SpeechSource.Application)]
    [InlineData(SpeechSource.Conversation)]
    public void CaptureRestrictionTracksExactApplicationAndClearsLeasesOnLoss(SpeechSource source)
    {
        var routine = RoutinePreset.Conversation.Create("Call", slot => slot.Index == 1 ? Chat : Music,
            _ => throw new InvalidOperationException());
        routine.Speech = new() { Source = source, RequireAppCapture = true };
        var target = new Target(Assert.Single(routine.ExpandAutomaticTriggers()));
        var processes = new FakeRoutineProcessSnapshotProvider();
        processes.SetTryCaptureResult(new(77, Chat, StartTimeUtcTicks: 1));
        processes.SetTryCaptureResult(new(81, Chat, StartTimeUtcTicks: 2));
        processes.SetTryCaptureResult(new(82, Music, StartTimeUtcTicks: 3));
        processes.SetTryCaptureResult(new(83, Chat, IdentityUnavailable: true));
        Dictionary<int, Lease> leases = [];
        using var speech = new SpeechActivityMonitor(() => { },
            (_, settings, pid, _, _) => leases[pid] = new(settings), processes);
        using var activity = new RoutineActivityMonitor((_, _, _) => Task.CompletedTask,
            (_, _) => Task.CompletedTask, (_, _) => false, ex => throw ex);

        int Discover(HashSet<int> playback, HashSet<int>? recording)
        {
            var scan = Scan([target], mode => mode == ApplicationTriggerMode.PlaybackActive
                ? playback : recording ?? throw new InvalidOperationException());
            Assert.Equal(recording == null, scan.Failure != null);
            HashSet<string> capturing = [];
            var matches = activity.Observe([target], scan.Streams, processes, capturing);
            speech.Discover([target], matches, scan.Unreadable, false, capturing);
            speech.Update(matches);
            return matches.Count;
        }

        Assert.Equal(0, Discover([77], []));
        Assert.Equal(0, Discover([77], [82, 83]));
        Assert.Empty(leases);
        Assert.Equal(0, Discover([77], [81]));
        Assert.False(leases.ContainsKey(81));
        Assert.Equal(source == SpeechSource.Conversation, leases.ContainsKey(0));
        leases[77].Observe(.99f, 3);
        if (leases.TryGetValue(0, out var mic)) mic.Observe(.99f, 3);
        Assert.Equal(1, Discover([77], [77]));
        Assert.Equal(0, Discover([77], []));
        Assert.All(leases.Values, lease => Assert.False(lease.Current));
        Assert.False(speech.Monitoring);
        Assert.Equal(0, Discover([77], [77]));
        leases[77].Observe(.99f, 3);
        Assert.Equal(1, Discover([77], [77]));
        Assert.Equal(0, Discover([77], null));
        Assert.False(speech.Monitoring);
        Assert.All(leases.Values, lease => Assert.False(lease.Current));
        Assert.Equal(0, Discover([77], [77]));
        Assert.True(speech.ReleaseRestricted());
        Assert.False(speech.ReleaseRestricted());
        Assert.All(leases.Values, lease => Assert.False(lease.Current));

        // With no render stream, only the conversation microphone is eligible.
        Assert.Equal(0, Discover([], [81]));
        Assert.Equal(source == SpeechSource.Conversation, speech.Monitoring);
        if (source == SpeechSource.Conversation)
        {
            leases[0].Observe(.99f, 3);
            Assert.Equal(1, Discover([], [81]));
            processes.SetTryCaptureResult(new(81, Music, StartTimeUtcTicks: 100));
            Assert.Equal(0, Discover([], [81]));
            Assert.False(speech.Monitoring);
        }
    }

    [Fact]
    public void RestrictedSourcesExpireDuringStalledDiscoveryWithoutDroppingOtherConsumers()
    {
        using var clock = new Helpers.ManualTimeProvider();
        var restricted = new Target(new AudioRoutine
        {
            Id = "call",
            TriggerKind = RoutineTriggerKind.Application,
            TriggerAppPath = Chat,
            ApplicationTriggerMode = ApplicationTriggerMode.PlaybackActive,
            Speech = new() { Source = SpeechSource.Conversation, RequireAppCapture = true },
        });
        var other = new Target(new AudioRoutine
        {
            Id = "mic",
            TriggerKind = RoutineTriggerKind.Application,
            ApplicationTriggerMode = ApplicationTriggerMode.PlaybackActive,
            Speech = new() { Source = SpeechSource.Microphone },
        });
        List<Lease> limited = [];
        List<Lease> independent = [];
        int wakes = 0;
        using var monitor = new SpeechActivityMonitor(() => wakes++, (_, settings, _, _, _) =>
        {
            var lease = new Lease(settings);
            (settings.RequireAppCapture ? limited : independent).Add(lease);
            return lease;
        }, timeProvider: clock);
        void Refresh(long? start = null)
        {
            Dictionary<Key, Observation> matches = new() { [new(restricted.Trigger, 45)] = new(restricted, 1, true) };
            monitor.Discover([restricted, other], matches, null, false, new HashSet<string> { restricted.Trigger }, start);
        }

        Refresh();
        Assert.Equal(2, limited.Count);
        clock.Advance(TimeSpan.FromSeconds(1));
        Refresh();
        long stale = clock.GetTimestamp();
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.All(limited, lease => Assert.True(lease.Current));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(1, wakes);
        Assert.All(limited, lease => Assert.False(lease.Current));
        Assert.True(Assert.Single(independent).Current);
        Refresh(stale);
        Assert.Equal(2, limited.Count);
        Refresh();
        Assert.Equal(4, limited.Count);
        Assert.True(monitor.ReleaseRestricted());
        clock.Advance(TimeSpan.FromSeconds(4));
        Assert.Equal(1, wakes);
        Assert.True(Assert.Single(independent).Current);
    }

    [Fact]
    public void LateRecordingTimerCannotReopenOrRenewAnExpiredSpeechGate()
    {
        using var timers = new Helpers.ManualTimeProvider();
        var clock = new DelayedTimerClock(timers);
        var target = new Target(new AudioRoutine
        {
            Id = "call",
            TriggerKind = RoutineTriggerKind.Application,
            TriggerAppPath = Chat,
            ApplicationTriggerMode = ApplicationTriggerMode.PlaybackActive,
            Speech = new() { Source = SpeechSource.Conversation, RequireAppCapture = true },
        });
        List<Lease> leases = [];
        using var monitor = new SpeechActivityMonitor(() => { }, (_, settings, _, _, _) =>
        {
            var lease = new Lease(settings);
            leases.Add(lease);
            return lease;
        }, timeProvider: clock);
        Dictionary<Key, Observation> matches = [];
        void Refresh() => monitor.Discover([target], matches, null, false, new HashSet<string> { target.Trigger });

        Refresh();
        var original = Assert.Single(leases);
        original.Observe(.9f, 3);
        Assert.True(monitor.Update(matches));
        Assert.True(monitor.HasSource(target, speaking: true));
        Assert.True(monitor.IsOpen(target.Routine, 0, null));

        // Simulate a delayed ThreadPool callback. Capture itself can keep producing fresh scores.
        clock.Timestamp = SpeechAnalysis.RecordingLifetime.Ticks;
        Assert.False(monitor.HasSource(target, speaking: true));
        Assert.False(monitor.IsOpen(target.Routine, 0, null));
        matches.Clear();
        Refresh();
        Assert.False(original.Current);
        Assert.Equal(2, leases.Count);
        Assert.False(monitor.Update(matches));
        Assert.Empty(matches);
        leases[1].Observe(.9f, 3);
        Assert.True(monitor.Update(matches));
        clock.Timestamp += SpeechAnalysis.RecordingLifetime.Ticks;
        Assert.True(monitor.Update(matches));
        Assert.Empty(matches);
        Assert.False(leases[1].Current);
    }

    private sealed class DelayedTimerClock(Helpers.ManualTimeProvider timers) : TimeProvider
    {
        internal long Timestamp { get; set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Timestamp;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            timers.CreateTimer(callback, state, dueTime, period);
    }

    [Fact]
    public void CombinedSourcePrefersMicrophoneBeforePlaybackHelpersAndRetriesFreedSlots()
    {
        var target = new Target(new AudioRoutine
        {
            Id = "call",
            TriggerKind = RoutineTriggerKind.Application,
            TriggerAppPath = Chat,
            ApplicationTriggerMode = ApplicationTriggerMode.PlaybackActive,
            Speech = new() { Source = SpeechSource.Conversation },
        });
        List<(int Pid, Lease Lease)> subscriptions = [];
        using var monitor = new SpeechActivityMonitor(() => { }, (_, settings, pid, _, _) =>
        {
            if (subscriptions.Count(s => s.Lease.Current) >= 8) return null;
            var lease = new Lease(settings);
            subscriptions.Add((pid, lease));
            return lease;
        });
        void Refresh(int first)
        {
            Dictionary<Key, Observation> matches = [];
            for (int pid = first; pid <= 8; pid++)
                matches[new(target.Trigger, pid)] = new(target, pid, true);
            monitor.Discover([target], matches, null, false);
        }

        Refresh(1);
        Assert.Equal(0, subscriptions[0].Pid);
        Assert.Equal(7, monitor.PlaybackSources(target.Trigger, false).Length);
        Refresh(2);
        Assert.Contains(8, monitor.PlaybackSources(target.Trigger, false));
        Assert.True(subscriptions[0].Lease.Current);
    }

    [Fact]
    public void PlaybackDiscoveryRequiresAnApprovedSourceWithoutBlockingOtherTriggers()
    {
        var voice = new Target(new AudioRoutine
        {
            TriggerKind = RoutineTriggerKind.Application,
            ApplicationTriggerMode = ApplicationTriggerMode.PlaybackActive,
            TriggerAppPath = Chat,
            Speech = new(),
        });
        var ordinary = new Target(new AudioRoutine
        {
            TriggerKind = RoutineTriggerKind.Application,
            ApplicationTriggerMode = ApplicationTriggerMode.PlaybackActive,
            TriggerAppPath = Chat,
        });
        var microphone = new Target(new AudioRoutine
        {
            TriggerKind = RoutineTriggerKind.Application,
            ApplicationTriggerMode = ApplicationTriggerMode.PlaybackActive,
            Speech = new() { Source = SpeechSource.Microphone },
        });
        Target[] targets = [voice, ordinary, microphone];
        SpeechAnalysis.StopAll();
        try
        {
            Assert.Empty(SpeechActivityMonitor.StreamTargets([voice, microphone], false));
            Assert.Same(ordinary, Assert.Single(SpeechActivityMonitor.StreamTargets(targets, false)));
            SpeechAnalysis.Authorize(null, microphone.Routine.Speech!);
            Assert.Empty(SpeechActivityMonitor.StreamTargets([microphone], false));
            SpeechAnalysis.Authorize(Chat, voice.Routine.Speech!);
            if (SpeechAnalysis.CanAuthorize(Chat, voice.Routine.Speech!))
            {
                // Both triggers may watch the same PID. Discovery must leave the
                // ordinary edge untouched while the speech gates remain closed.
                var selected = SpeechActivityMonitor.StreamTargets(targets, false);
                Assert.Equal(targets[..2], selected);
                var processes = new FakeRoutineProcessSnapshotProvider();
                processes.SetTryCaptureResult(new(77, Chat, StartTimeUtcTicks: 42));
                using var activity = new RoutineActivityMonitor((_, _, _) => Task.CompletedTask,
                    (_, _) => Task.CompletedTask, (_, _) => false, ex => throw ex);
                using var monitor = new SpeechActivityMonitor(() => { }, (_, settings, _, _, _) => new Lease(settings));
                var matches = activity.Observe(selected, [(ApplicationTriggerMode.PlaybackActive, 77)], processes);
                Assert.Equal(2, matches.Count);
                monitor.Discover(targets, matches, null, false);
                Assert.Same(ordinary, Assert.Single(matches).Value.Target);
            }
            Assert.Same(ordinary, Assert.Single(SpeechActivityMonitor.StreamTargets(targets, true)));
            Assert.False(SpeechAnalysis.IsAnalyzing);
        }
        finally { SpeechAnalysis.StopAll(); }
    }

    // Only the process list, detector probabilities and audio endpoints are simulated.
    // Exercise the real gate, discovery, logical activation, executor, ramps and ownership.
    [Theory]
    [InlineData(Release.Quiet)]
    [InlineData(Release.Stall)]
    [InlineData(Release.Pause)]
    [InlineData(Release.ConflictingLauncher)]
    [InlineData(Release.Reopen)]
    public async Task ConversationDucksOnceAcrossHandoffAndRestoresOnlyOwnedVolumes(Release release)
    {
        var token = TestContext.Current.CancellationToken;
        using var logger = Logger.CreateInMemoryForTests();
        logger.MinimumLevel = LogLevel.Trace;
        var original = RoutinePreset.Conversation.Create("Voice", slot => slot.Index == 1 ? Chat : Music,
            _ => throw new InvalidOperationException());
        original.Enabled = true;
        var routine = Assert.Single(original.ExpandAutomaticTriggers());
        var rule = Assert.Single(routine.AppAudioRules!);
        rule.FadeMilliseconds = 32;
        rule.ReturnFadeMilliseconds = release == Release.Reopen ? 450 : 32;
        var target = new Target(routine);
        var music = new Session(8711, .8f);
        var edited = new Session(8712, .4f) { Mute = true };
        int writes = 0;
        var operations = new RoutineExecutionOperations(
            _ => [], (_, id) => id,
            (_, _, _, _, _) => throw new InvalidOperationException(),
            (_, _, _, _, _) => throw new InvalidOperationException(),
            _ => throw new InvalidOperationException(),
            _ => throw new InvalidOperationException(),
            _ => throw new InvalidOperationException())
        {
            ApplyAppAudioRule = request =>
            {
                writes++;
                return RoutineAppSessionAudioService.ApplyToSessions(() => [music, edited], request.ActivityLogger,
                    request.VolumePercent, request.MuteAction, request.CaptureRestoration, request.OperationId,
                    duck: request.Duck, fadeMilliseconds: request.FadeMilliseconds, ramps: request.Ramps,
                    returnFadeMilliseconds: request.ReturnFadeMilliseconds);
            },
        };
        var executor = new RoutineExecutionService(operations, logger);
        var lifetime = new RoutineLifetimeService();
        var processes = new FakeRoutineProcessSnapshotProvider();
        processes.SetTryCaptureResult(new(77, Chat, StartTimeUtcTicks: 42));
        Dictionary<int, Lease> leases = [];
        using var speech = new SpeechActivityMonitor(() => { },
            (_, settings, pid, _, _) => leases[pid] = new(settings), processes);
        Task activation = Task.CompletedTask;
        using var activity = new RoutineActivityMonitor(
            (r, pid, cancellation) => activation = lifetime.RunActivationAsync(r, pid, async ct =>
            {
                var result = await executor.ExecuteAsync(r, new(CaptureAudioRestoration: true), pid, ct);
                Assert.True(result.Success);
                Assert.NotNull(result.AudioRestoration);
                lifetime.Register(r, pid, new RoutineAudioRestoreSnapshot("", "", "", "",
                    AudioRestoration: result.AudioRestoration), cancellationToken: ct);
                return true;
            }, cancellationToken: cancellation),
            async (r, pid) =>
            {
                var ending = Assert.Single(lifetime.CancelActivation(r, pid).Sessions);
                await lifetime.DeactivateAsync(ending, (_, _, _) => Task.CompletedTask);
            }, lifetime.IsApplicationTriggerActive, ex => throw ex,
            (key, observed, ct) => speech.HasSource(observed, false)
                ? lifetime.TryResumeDuckingAsync(observed.Routine, key.Pid, () => speech.HasSource(observed, true), ct)
                : Task.FromResult(false));
        var matches = activity.Observe([target], [(ApplicationTriggerMode.PlaybackActive, 77)], processes);
        speech.Discover([target], matches, null, false);
        async Task Tick(bool paused = false)
        {
            speech.Update(matches);
            await activity.ReconcileAsync(matches, paused, 1, token);
            await activation;
        }

        leases[77].Observe(.99f, 2);
        await Tick();
        Assert.Equal(.8f, music.Volume);
        leases[77].Observe(.99f, 1);
        await Tick();
        Assert.Equal(.28f, music.Volume, 4);
        Assert.Equal(.14f, edited.Volume, 4);
        Assert.True(edited.Mute);
        Assert.Empty(lifetime.CaptureActivity());
        Assert.Equal(0, lifetime.ProcessTrackedSessionCount);
        Assert.Single(lifetime.Sessions);

        leases[77].Observe(.01f, 32);
        leases[0].Observe(.99f, 3);
        await Tick();
        Assert.Equal(.28f, music.Volume, 4);
        Assert.Equal(1, writes);
        edited.Volume = .55f;
        switch (release)
        {
            case Release.Reopen:
                leases[0].Observe(.01f, 32);
                float highest = 0;
                music.Written = level =>
                {
                    if (highest == 0) leases[77].Observe(.99f, 3);
                    highest = Math.Max(highest, level);
                };
                await Tick();
                music.Written = null;
                Assert.InRange(highest, .281f, .799f);
                Assert.Equal(.28f, music.Volume, 4);
                Assert.Equal(.55f, edited.Volume, 4);
                Assert.Single(lifetime.Sessions);
                Assert.Equal(1, writes);
                leases[77].Observe(.01f, 32);
                break;
            case Release.Quiet:
                leases[0].Observe(.01f, 32);
                break;
            case Release.Stall:
                leases[0].Stall();
                break;
            case Release.Pause:
                matches = activity.Observe([target], [(ApplicationTriggerMode.PlaybackActive, 77)], processes);
                speech.Discover([target], matches, null, true);
                break;
            case Release.ConflictingLauncher:
                processes.SetTryCaptureResult(new(88, Chat, ParentProcessId: 8711, StartTimeUtcTicks: 200));
                processes.SetTryCaptureResult(new(8711, Music, StartTimeUtcTicks: 100));
                matches = activity.Observe([target], [(ApplicationTriggerMode.PlaybackActive, 77),
                    (ApplicationTriggerMode.PlaybackActive, 88)], processes);
                speech.Discover([target], matches, null, false);
                Assert.False(speech.Monitoring);
                break;
        }
        int finalWrites = 0;
        music.Written = level => { if (level == .8f) finalWrites++; };
        await Tick(release == Release.Pause);
        Assert.Equal(1, finalWrites);
        Assert.Empty(lifetime.Sessions);
        Assert.Equal(.8f, music.Volume, 4);
        Assert.Equal(.55f, edited.Volume, 4);
        Assert.True(edited.Mute);
        Assert.Equal(1, writes);
        Assert.True(string.IsNullOrWhiteSpace(logger.DisposeAndReadLogTextForTests()),
            "Even debug logs can expose speech timing through app volume writes and restoration.");
    }

    [Fact]
    public async Task OnlyPureLevelDuckingCanResumeOnTheSamePlaybackProcess()
    {
        var token = TestContext.Current.CancellationToken;
        using var logger = Logger.CreateInMemoryForTests();
        var routine = new AudioRoutine
        {
            TriggerKind = RoutineTriggerKind.Application,
            TriggerAppPath = Chat,
            ApplicationTriggerMode = ApplicationTriggerMode.PlaybackActive,
            PlaybackSignal = new(),
            RestorePreviousAudioOnDeactivate = true,
            AppAudioRules = [new() { AppPath = Music, Duck = true, VolumePercent = 50, ReturnFadeMilliseconds = 450 }],
        };
        var music = new Session(8910, .8f);
        var result = RoutineAppSessionAudioService.ApplyToSessions(() => [music], logger, 50,
            RoutineMuteAction.Unchanged, true, "test", duck: true, returnFadeMilliseconds: 450);
        using var restoration = new RoutineAudioRestoration([result.Change!], logger);
        var lifetime = new RoutineLifetimeService();
        lifetime.Register(routine, 77, new RoutineAudioRestoreSnapshot("", "", "", "", AudioRestoration: restoration), cancellationToken: token);
        Assert.False(await lifetime.TryResumeDuckingAsync(routine, 78, () => true, token));
        routine.TriggerDelaySeconds = 2;
        Assert.False(await lifetime.TryResumeDuckingAsync(routine, 77, () => true, token));
        routine.TriggerDelaySeconds = 0;
        routine.OutputVolumePercent = 35;
        Assert.False(await lifetime.TryResumeDuckingAsync(routine, 77, () => true, token));
        routine.OutputVolumePercent = null;
        Assert.True(await lifetime.TryResumeDuckingAsync(routine, 77, () => music.Volume > .4f, token));
        Assert.Equal(.4f, music.Volume);
        await lifetime.DeactivateAsync(Assert.Single(lifetime.CancelActivation(routine, 77).Sessions),
            (_, _, _) => Task.CompletedTask);
        Assert.Equal(.8f, music.Volume);
    }

    [Fact]
    public void OneFailedWriteDoesNotBlockReversalOrOverwriteAManualChangeDuringTheFade()
    {
        using var logger = Logger.CreateInMemoryForTests();
        var unavailable = new Session(8911, .6f);
        var music = new Session(8912, .8f);
        var edited = new Session(8913, .4f);
        var result = RoutineAppSessionAudioService.ApplyToSessions(() => [unavailable, music, edited],
            logger, 50, RoutineMuteAction.Unchanged, true, "test", duck: true, returnFadeMilliseconds: 450);
        using var restoration = new RoutineAudioRestoration([result.Change!], logger);

        unavailable.RejectWrite = true;
        bool resumed = restoration.TryResumeDucking(() =>
        {
            if (music.Volume <= .4f) return false;
            edited.Volume = .77f;
            return true;
        });

        Assert.True(resumed);
        Assert.Equal(.4f, music.Volume);
        Assert.Equal(.77f, edited.Volume);
        unavailable.RejectWrite = false;
        Assert.False(restoration.TryResumeDucking(() => false));
        restoration.Complete(true);
        Assert.Equal(.6f, unavailable.Volume);
        Assert.Equal(.8f, music.Volume);
        Assert.Equal(.77f, edited.Volume);
    }

    private sealed class Lease(SpeechSettings settings) : ISpeechLease
    {
        private readonly SpeechGate _gate = new(settings, null);
        private long _now;
        public bool Current { get; private set; } = true;
        public bool? State => Current ? _gate.Read(_now) : null;
        internal void Observe(float score, int frames)
        {
            for (int i = 0; i < frames; i++) _gate.Observe(score, _now += 32);
        }
        internal void Stall() => _now += 301;
        public void Dispose() => Current = false;
    }

    private sealed class Session(uint pid, float volume) : IRoutineAppAudioSession
    {
        public uint ProcessId => pid;
        public string InstanceId => $"music-{pid}";
        public bool IsExpired => false;
        internal Action<float>? Written { get; set; }
        internal bool RejectWrite { get; set; }
        public float Volume
        {
            get;
            set
            {
                if (RejectWrite) throw new InvalidOperationException();
                field = value;
                Written?.Invoke(value);
            }
        } = volume;
        public bool Mute { get; set; }
        public void Dispose() { }
    }
}
