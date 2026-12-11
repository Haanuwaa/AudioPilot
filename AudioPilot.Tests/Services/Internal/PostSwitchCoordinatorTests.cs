using AudioPilot.Tests.Helpers;
using NRole = NAudio.CoreAudioApi.Role;

namespace AudioPilot.Tests.Services.Internal;

[Collection("CoreAudioWorkerIsolation")]
public sealed class PostSwitchCoordinatorTests
{
    [Fact]
    public async Task LiveMutePolicyCannotReintroducePreservationAfterANewerIntent()
    {
        using var logger = TestLoggerScope.CreateInMemory("mute-intent-ownership.log");
        bool? playbackMute = true;
        await PostSwitchCoordinator.ExecuteAsync(
            new PostSwitchExecutionRequest
            {
                IsDisposed = () => false,
                Logger = logger.Logger,
                VolumeService = null!,
                OpId = "regression",
                TargetDeviceId = "target",
                InputDetectionRole = NRole.Console,
                Mute = new PostSwitchMuteOptions
                {
                    MuteSound = true,
                    RunMuteApplyWorkAsync = (_, muted, _, _) => { playbackMute = muted; return Task.CompletedTask; },
                    ResolveMuteOverride = static (_, _) => true,
                    CanRestorePlaybackMute = static () => false,
                    IsPlaybackMuteIntentCurrent = static () => false,
                },
            },
            TestContext.Current.CancellationToken);
        Assert.Null(playbackMute);
    }

    [Theory]
    [InlineData("success")]
    [InlineData("failure")]
    [InlineData("rejected")]
    [InlineData("canceled")]
    public async Task TrackedRestorationReleasesOwnedGuardOnEveryExit(string outcome)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var owned = new OwnedResource();
        Func<CancellationToken, Task>? queued = null;
        Task completion = PostSwitchCoordinator.RunTrackedAsync(
            _ => outcome == "failure" ? throw new InvalidOperationException("Failed") : Task.CompletedTask,
            work => { queued = work; return outcome != "rejected"; }, cancellation.Token, owned);
        if (outcome == "canceled") cancellation.Cancel();
        else if (outcome != "rejected") await queued!(TestContext.Current.CancellationToken);
        if (outcome == "success") await completion;
        else if (outcome == "canceled") await Assert.ThrowsAnyAsync<OperationCanceledException>(() => completion);
        else await Assert.ThrowsAsync<InvalidOperationException>(() => completion);
        Assert.Equal(1, owned.Disposals);
    }

    [Fact]
    public async Task TrackedRestoration_TransitionsToCanceled_WhenWorkerShutdownCancelsOperation()
    {
        using var workerShutdown = new CancellationTokenSource();
        Func<CancellationToken, Task>? queued = null;
        Task completion = PostSwitchCoordinator.RunTrackedAsync(
            _ => throw new OperationCanceledException(),
            work => { queued = work; return true; },
            CancellationToken.None);

        workerShutdown.Cancel();
        await queued!(workerShutdown.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => completion);
        Assert.True(completion.IsCanceled);
        Assert.False(completion.IsFaulted);
    }

    private sealed class OwnedResource : IDisposable
    {
        internal int Disposals { get; private set; }
        public void Dispose() => Disposals++;
    }

    [Theory]
    [InlineData(true, true, false, true)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, null)]
    [InlineData(false, false, false, null)]
    [InlineData(true, null, false, null)]
    [InlineData(false, null, true, true)]
    public async Task OutputMute_IsIndependentOfVolumePreservation_AndDoesNotTouchOtherEndpoints(
        bool keepMuteState, bool? sourceMuted, bool forceMute, bool? expectedMute)
    {
        using var logger = new TestLoggerScope(nameof(PostSwitchCoordinatorTests), "switch-mute-policy.log");
        var writes = new List<bool>();
        await PostSwitchCoordinator.ExecuteAsync(
            new PostSwitchExecutionRequest
            {
                IsDisposed = () => false,
                Logger = logger.Logger,
                VolumeService = null!,
                OpId = "switch",
                TargetDeviceId = "selected-output",
                InputDetectionRole = NRole.Console,
                Mute = new PostSwitchMuteOptions
                {
                    MuteSound = PostSwitchCoordinator.ResolveSwitchMuteState(keepMuteState, sourceMuted, forceMute),
                    RunMuteApplyWorkAsync = (microphone, playback, deafen, _) =>
                    {
                        Assert.Null(microphone);
                        Assert.False(deafen);
                        writes.Add(playback!.Value);
                        return Task.CompletedTask;
                    },
                },
            },
            TestContext.Current.CancellationToken);
        if (expectedMute.HasValue) Assert.Equal(expectedMute.Value, Assert.Single(writes));
        else Assert.Empty(writes);
    }

    [Theory]
    [InlineData(false, true, true)]
    [InlineData(false, false, false)]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, null, null)]
    [InlineData(false, null, null)]
    public async Task InputState_RestoresMuteAndVolumeIndependently(bool preserveVolume, bool? sourceMuted, bool? expectedMute)
    {
        var writes = new List<(string Id, float? Volume, bool? Muted)>();
        await PostSwitchCoordinator.RestoreInputStateAsync(
            preserveVolume ? Task.FromResult(new SessionVolumeSnapshot { MicVolumePercent = 23 }) : null,
            "selected-input", (id, volume, muted) => writes.Add((id, volume, muted)),
            () => true, TestContext.Current.CancellationToken, sourceMuted);
        if (preserveVolume || sourceMuted.HasValue)
            Assert.Equal(("selected-input", preserveVolume ? (float?)23 : null, expectedMute), Assert.Single(writes));
        else Assert.Empty(writes);
    }

    [Fact]
    public async Task InputState_MuteStillApplies_WhenVolumeCaptureFails()
    {
        var writes = new List<(float? Volume, bool? Muted)>();
        await Assert.ThrowsAsync<InvalidOperationException>(() => PostSwitchCoordinator.RestoreInputStateAsync(
            Task.FromException<SessionVolumeSnapshot>(new InvalidOperationException("Volume capture failed")),
            "selected-input", (_, volume, muted) => writes.Add((volume, muted)),
            () => true, TestContext.Current.CancellationToken, muted: true));
        Assert.Equal(((float?)null, (bool?)true), Assert.Single(writes));
    }

    [Fact]
    public async Task PendingInputCaptureDoesNotDelayMuteAndCancellationStopsItsWait()
    {
        using var cancellation = new CancellationTokenSource();
        var snapshot = new TaskCompletionSource<SessionVolumeSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var writes = new List<(float? Volume, bool? Muted)>();
        Task restore = PostSwitchCoordinator.RestoreInputStateAsync(snapshot.Task, "input",
            (_, volume, muted) => writes.Add((volume, muted)), () => true, cancellation.Token, muted: true);
        Assert.Equal(((float?)null, (bool?)true), Assert.Single(writes));

        cancellation.Cancel();
        await restore.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.False(snapshot.Task.IsCompleted);
        snapshot.SetResult(new SessionVolumeSnapshot { MicVolumePercent = 80 });
        Assert.Single(writes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PendingOutputCaptureDoesNotDelayMuteOrSurviveShutdown(bool captureFails)
    {
        using var logger = TestLoggerScope.CreateInMemory("pending-output-preservation.log");
        using var cancellation = new CancellationTokenSource();
        var snapshot = new TaskCompletionSource<SessionVolumeSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        int mutes = 0;
        int registrations = 0;
        Task restore = PostSwitchCoordinator.ExecuteAsync(
            new PostSwitchExecutionRequest
            {
                IsDisposed = () => false,
                Logger = logger.Logger,
                VolumeService = null!,
                OpId = "pending",
                TargetDeviceId = "output",
                InputDetectionRole = NRole.Console,
                Mute = new PostSwitchMuteOptions
                {
                    MuteSound = true,
                    RunMuteApplyWorkAsync = (_, muted, _, _) => { Assert.True(muted); mutes++; return Task.CompletedTask; },
                },
                Volume = new PostSwitchVolumeOptions
                {
                    PreserveAudioLevels = true,
                    SnapshotTask = snapshot.Task,
                    RegisterSnapshot = _ => registrations++,
                },
            },
            cancellation.Token);
        Assert.Equal(1, mutes);

        if (captureFails) snapshot.SetException(new InvalidOperationException("Capture failed")); else cancellation.Cancel();
        await restore.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal(0, registrations);
        if (!captureFails)
        {
            Assert.False(snapshot.Task.IsCompleted);
            snapshot.SetResult(new SessionVolumeSnapshot { MasterVolumePercent = 80 });
        }
        Assert.Equal(1, mutes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RoutineSwitch_PreservesEndpointMuteUnlessDeafened(bool deafen)
    {
        using var logger = new TestLoggerScope(nameof(PostSwitchCoordinatorTests), "routine-mute.log");
        int writes = 0;
        await PostSwitchCoordinator.ExecuteAsync(
            new PostSwitchExecutionRequest
            {
                IsDisposed = () => false,
                Logger = logger.Logger,
                VolumeService = null!,
                OpId = "routine",
                TargetDeviceId = "out",
                InputDetectionRole = NRole.Console,
                Mute = new PostSwitchMuteOptions
                {
                    MuteMic = false,
                    MuteSound = false,
                    Deafen = deafen,
                    PreserveEndpointMute = true,
                    RunMuteApplyWorkAsync = (_, _, _, _) => { writes++; return Task.CompletedTask; },
                },
            },
            TestContext.Current.CancellationToken);
        Assert.Equal(deafen ? 1 : 0, writes);
    }

    [Theory]
    [InlineData("switch-request")]
    [InlineData(null)]
    public async Task DetachedRestorationRetainsRequestTrace(string? requestTrace)
    {
        Func<CancellationToken, Task>? queued = null;
        Task completion;
        string? restoredTrace = null;
        using (AudioPilot.Logging.OperationTrace.Attach(requestTrace))
            completion = PostSwitchCoordinator.RunTrackedAsync(_ =>
            {
                restoredTrace = AudioPilot.Logging.OperationTrace.CurrentId;
                return Task.CompletedTask;
            }, work => { queued = work; return true; }, TestContext.Current.CancellationToken);
        Assert.Null(AudioPilot.Logging.OperationTrace.CurrentId);
        using (AudioPilot.Logging.OperationTrace.Attach("unrelated-worker-request"))
        {
            await queued!(TestContext.Current.CancellationToken);
            Assert.Equal("unrelated-worker-request", AudioPilot.Logging.OperationTrace.CurrentId);
        }
        await completion;
        Assert.NotNull(restoredTrace);
        Assert.NotEqual("unrelated-worker-request", restoredTrace);
        if (requestTrace != null)
            Assert.Equal(requestTrace, restoredTrace);
        Assert.Null(AudioPilot.Logging.OperationTrace.CurrentId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OutputRestore_SkipsSupersededWork_BeforeOrAfterMutePass(bool supersededBeforeMute)
    {
        using var logger = new TestLoggerScope(nameof(PostSwitchCoordinatorTests), "superseded-output.log");
        bool current = !supersededBeforeMute;
        int muteCalls = 0;
        await PostSwitchCoordinator.ExecuteAsync(
            new PostSwitchExecutionRequest
            {
                IsDisposed = () => false,
                Logger = logger.Logger,
                VolumeService = null!,
                OpId = "superseded",
                TargetDeviceId = "intended-output",
                InputDetectionRole = NRole.Console,
                ShouldContinue = () => current,
                Mute = new PostSwitchMuteOptions
                {
                    MuteMic = false,
                    MuteSound = false,
                    RunMuteApplyWorkAsync = (_, _, _, _) => { muteCalls++; current = false; return Task.CompletedTask; },
                },
                Volume = new PostSwitchVolumeOptions
                {
                    PreserveAudioLevels = true,
                    RestoreMasterVolume = true,
                    Snapshot = new SessionVolumeSnapshot { MasterVolumePercent = 40 },
                },
            },
            TestContext.Current.CancellationToken);
        Assert.Equal(supersededBeforeMute ? 0 : 1, muteCalls);
    }

    [Fact]
    public async Task TrackedCompletion_WaitsForQueuedRestoration_BeforeCallerCanDispose()
    {
        Func<CancellationToken, Task>? queued = null;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool restored = false;
        Task completion = PostSwitchCoordinator.RunTrackedAsync(async _ => { await release.Task; restored = true; }, work => { queued = work; return true; }, TestContext.Current.CancellationToken);
        Assert.False(completion.IsCompleted);
        Task worker = queued!(TestContext.Current.CancellationToken);
        Assert.False(completion.IsCompleted);
        release.SetResult();
        await completion.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        await worker;
        Assert.True(restored);
    }

    [Fact]
    public async Task TrackedCompletion_PropagatesFailureAndQueueRejection()
    {
        Func<CancellationToken, Task>? queued = null;
        Task completion = PostSwitchCoordinator.RunTrackedAsync(_ => throw new InvalidOperationException("Restore failed"), work => { queued = work; return true; }, TestContext.Current.CancellationToken);
        await queued!(TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<InvalidOperationException>(() => completion);
        await Assert.ThrowsAsync<InvalidOperationException>(() => PostSwitchCoordinator.RunTrackedAsync(_ => Task.CompletedTask, _ => false, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task TrackedCompletion_DoesNotHang_WhenShutdownCancelsWorkBeforeItStarts()
    {
        using var cancellation = new CancellationTokenSource();
        Task completion = PostSwitchCoordinator.RunTrackedAsync(_ => Task.CompletedTask, _ => true, cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => completion.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RestoreInputStateAsync_ObservesSnapshotFailure_EvenWhenSuperseded()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => PostSwitchCoordinator.RestoreInputStateAsync(
            Task.FromException<SessionVolumeSnapshot>(new InvalidOperationException("Capture failed")),
            "old-target", (_, _, _) => Assert.Fail("A superseded request must not restore volume"),
            () => false, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RestoreInputStateAsync_UsesSelectedInput_WithoutPlaybackDependencies()
    {
        var applied = new List<(string Id, float Volume)>();
        await PostSwitchCoordinator.RestoreInputStateAsync(
            Task.FromResult(new SessionVolumeSnapshot { MicVolumePercent = 37f }),
            "selected-microphone", (id, volume, muted) => { Assert.Null(muted); applied.Add((id, volume!.Value)); },
            () => true, TestContext.Current.CancellationToken);

        Assert.Equal(("selected-microphone", 37f), Assert.Single(applied));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestoreInputStateAsync_SkipsDelayedSnapshot_AfterSupersessionOrShutdown(bool shutdown)
    {
        using var cts = new CancellationTokenSource();
        var snapshot = new TaskCompletionSource<SessionVolumeSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool current = true;
        int volumeWrites = 0;
        int muteWrites = 0;
        Task restore = PostSwitchCoordinator.RestoreInputStateAsync(
            snapshot.Task, "old-target", (_, volume, muted) =>
            {
                if (volume.HasValue) volumeWrites++;
                if (muted.HasValue) muteWrites++;
            }, () => current, cts.Token, muted: true);
        if (shutdown) cts.Cancel();
        else current = false;
        snapshot.SetResult(new SessionVolumeSnapshot { MicVolumePercent = 80f });
        await restore.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        Assert.Equal(0, volumeWrites);
        Assert.Equal(1, muteWrites);
    }

    [Fact]
    public async Task ExecuteAsync_ReturnsImmediately_WhenShutdownAlreadyCancelled()
    {
        using var loggerScope = new TestLoggerScope(nameof(PostSwitchCoordinatorTests), "post-switch-cancelled.log");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await PostSwitchCoordinator.ExecuteAsync(
            new PostSwitchExecutionRequest
            {
                IsDisposed = () => false,
                Logger = loggerScope.Logger,
                VolumeService = null!,
                OpId = "testop",
                TargetDeviceId = "unused",
                InputDetectionRole = NRole.Console,
                Mute = new PostSwitchMuteOptions { MuteMic = false, MuteSound = false },
                Volume = new PostSwitchVolumeOptions { RestoreMasterVolume = true, RestoreMicVolume = true },
            },
            cts.Token);
    }

    [Fact]
    public async Task ExecuteAsync_ReturnsImmediately_WhenServiceIsDisposed()
    {
        using var loggerScope = new TestLoggerScope(nameof(PostSwitchCoordinatorTests), "post-switch-disposed.log");

        await PostSwitchCoordinator.ExecuteAsync(
            new PostSwitchExecutionRequest
            {
                IsDisposed = () => true,
                Logger = loggerScope.Logger,
                VolumeService = null!,
                OpId = "testop",
                TargetDeviceId = "unused",
                InputDetectionRole = NRole.Console,
                Mute = new PostSwitchMuteOptions { MuteMic = false, MuteSound = false },
                Volume = new PostSwitchVolumeOptions
                {
                    PreserveAudioLevels = true,
                    RestoreMasterVolume = true,
                    RestoreMicVolume = true,
                    Snapshot = new SessionVolumeSnapshot(),
                },
            },
            CancellationToken.None);
    }

    [Fact]
    public async Task ExecuteAsync_WhenMuteApplyBlocks_RemainsStableAcrossRepeatedRuns()
    {
        for (int iteration = 0; iteration < 3; iteration++)
        {
            await RunBlockedMuteApplyScenarioAsync($"post-switch-coreaudio-isolation-{iteration}.log");
        }
    }

    private static async Task RunBlockedMuteApplyScenarioAsync(string logFileName)
    {
        await ComThreadingHelper.WaitForCoreAudioWorkerReadyForTestsAsync();

        using var loggerScope = new TestLoggerScope(nameof(PostSwitchCoordinatorTests), logFileName);
        using var muteApplyStarted = new ManualResetEventSlim(false);
        using var allowMuteApplyToFinish = new ManualResetEventSlim(false);

        Task postSwitchTask = Task.Run(() => PostSwitchCoordinator.ExecuteAsync(
            new PostSwitchExecutionRequest
            {
                IsDisposed = () => false,
                Logger = loggerScope.Logger,
                VolumeService = null!,
                OpId = "testop",
                TargetDeviceId = "unused",
                InputDetectionRole = NRole.Console,
                Mute = new PostSwitchMuteOptions
                {
                    MuteMic = false,
                    MuteSound = false,
                    RunMuteApplyWorkAsync = (_, _, _, cancellationToken) =>
                    {
                        muteApplyStarted.Set();
                        Assert.True(allowMuteApplyToFinish.Wait(TimeSpan.FromSeconds(5), cancellationToken));
                        return Task.CompletedTask;
                    },
                },
                Volume = new PostSwitchVolumeOptions { RestoreMasterVolume = true, RestoreMicVolume = true },
            },
            CancellationToken.None));

        Assert.True(muteApplyStarted.Wait(TimeSpan.FromSeconds(5)));

        await ComThreadingHelper.RunOnCoreAudioThreadAsync(() => { })
            .WaitAsync(TimeSpan.FromSeconds(1));

        allowMuteApplyToFinish.Set();
        await postSwitchTask.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task ExecuteAsync_MidSwitchDeafenOverride_StillRunsMuteWorkWhenEndpointMutePreserved()
    {
        using var loggerScope = new TestLoggerScope(nameof(PostSwitchCoordinatorTests), "post-switch-deafen-override.log");
        bool? appliedRecording = null;
        bool? appliedPlayback = null;
        int calls = 0;

        await PostSwitchCoordinator.ExecuteAsync(
            new PostSwitchExecutionRequest
            {
                IsDisposed = () => false,
                Logger = loggerScope.Logger,
                VolumeService = null!,
                OpId = "testop",
                TargetDeviceId = "target-out",
                InputDetectionRole = NRole.Console,
                Mute = new PostSwitchMuteOptions
                {
                    PreserveEndpointMute = true,
                    ResolveMuteOverride = (_, _) => true,
                    IsPlaybackMuteIntentCurrent = () => true,
                    RunMuteApplyWorkAsync = (recordingMute, playbackMute, _, _) =>
                    {
                        calls++;
                        appliedRecording = recordingMute;
                        appliedPlayback = playbackMute;
                        return Task.CompletedTask;
                    },
                },
            },
            CancellationToken.None);

        Assert.Equal(1, calls);
        Assert.True(appliedRecording);
        Assert.True(appliedPlayback);
    }

    [Fact]
    public async Task RestoreInputStateAsync_MidSwitchDeafenOverride_AppliesEvenWhenSavedMuteStale()
    {
        bool? appliedMute = null;
        await PostSwitchCoordinator.RestoreInputStateAsync(
            snapshotTask: null,
            targetDeviceId: "target-in",
            applyState: (_, _, muted) => appliedMute = muted,
            shouldContinue: () => true,
            shutdownToken: CancellationToken.None,
            muted: null,
            canRestoreMute: () => false,
            resolveMuteOverride: (_, _) => true);

        Assert.True(appliedMute);
    }

    [Fact]
    public async Task ExecuteAsync_Deafen_AppliesPlaybackMuteEvenWhenStateGuardRejectsRestore()
    {
        using var loggerScope = new TestLoggerScope(nameof(PostSwitchCoordinatorTests), "post-switch-deafen-guard.log");
        bool? appliedRecording = null;
        bool? appliedPlayback = null;
        int calls = 0;

        await PostSwitchCoordinator.ExecuteAsync(
            new PostSwitchExecutionRequest
            {
                IsDisposed = () => false,
                Logger = loggerScope.Logger,
                VolumeService = null!,
                OpId = "deafen-guard",
                TargetDeviceId = "target-out",
                InputDetectionRole = NRole.Console,
                Mute = new PostSwitchMuteOptions
                {
                    Deafen = true,
                    CanRestorePlaybackMute = () => false,
                    RunMuteApplyWorkAsync = (recordingMute, playbackMute, _, _) =>
                    {
                        calls++;
                        appliedRecording = recordingMute;
                        appliedPlayback = playbackMute;
                        return Task.CompletedTask;
                    },
                },
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(1, calls);
        Assert.True(appliedRecording);
        Assert.True(appliedPlayback);
    }

    [Fact]
    public async Task ExecuteAsync_PreserveEndpointMuteWithMicOnlyOverride_DoesNotLeakPlaybackMute()
    {
        using var loggerScope = new TestLoggerScope(nameof(PostSwitchCoordinatorTests), "post-switch-preserve-override.log");
        bool? appliedRecording = null;
        bool? appliedPlayback = null;
        int calls = 0;

        await PostSwitchCoordinator.ExecuteAsync(
            new PostSwitchExecutionRequest
            {
                IsDisposed = () => false,
                Logger = loggerScope.Logger,
                VolumeService = null!,
                OpId = "preserve-override",
                TargetDeviceId = "target-out",
                InputDetectionRole = NRole.Console,
                Mute = new PostSwitchMuteOptions
                {
                    MuteSound = true,
                    PreserveEndpointMute = true,
                    ResolveMuteOverride = (playback, current) => playback ? current : true,
                    RunMuteApplyWorkAsync = (recordingMute, playbackMute, _, _) =>
                    {
                        calls++;
                        appliedRecording = recordingMute;
                        appliedPlayback = playbackMute;
                        return Task.CompletedTask;
                    },
                },
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(1, calls);
        Assert.True(appliedRecording);
        Assert.Null(appliedPlayback);
    }
}

