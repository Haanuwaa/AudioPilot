using System.Text.Json;
using AudioPilot.Cli;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.Services.Routines;

public sealed class RoutineMuteTests
{
    internal sealed class Endpoint(bool initial) : IRoutineMuteEndpoint
    {
        private bool _muted = initial;
        public int Writes;
        public int Disposals;
        public bool ThrowOnWrite;
        public bool IgnoreWrite;
        public bool CanUnmute { get; set; } = true;
        public bool FailNextRead;
        public Action? AfterWrite;
        public string Id { get; init; } = Guid.NewGuid().ToString();
        public Guid NotificationGuid { get; set; } = Guid.NewGuid();
        public event Action<Guid, bool>? Changed;
        public int Subscribers => Changed?.GetInvocationList().Length ?? 0;
        public bool Mute
        {
            get
            {
                if (!FailNextRead) return _muted;
                FailNextRead = false;
                throw new InvalidOperationException("Mute unavailable");
            }
            set
            {
                if (ThrowOnWrite) throw new InvalidOperationException("Endpoint disconnected");
                if (IgnoreWrite) return;
                _muted = value;
                Writes++;
                Changed?.Invoke(NotificationGuid, value);
                AfterWrite?.Invoke();
            }
        }
        public void ExternalMute(bool muted) { _muted = muted; Changed?.Invoke(Guid.NewGuid(), muted); }
        public void ExternalVolumeChange() => Changed?.Invoke(Guid.NewGuid(), _muted);
        public void Dispose() => Disposals++;
    }

    [Fact]
    public void DeafenReleasesOnlyUnchangedEndpointsAndDetachesNotifications()
    {
        var devices = new Dictionary<string, Endpoint>
        {
            ["headset"] = new(true),
            ["main"] = new(false),
            ["manual"] = new(false)
        };
        using var session = new DeafenSession();
        RoutineMuteApplicationResult Mute(string id) => RoutineEndpointMuteService.Apply(
            () => devices[id], Logger.Instance, true, true, true, "deafen-test");
        bool IsMuted(string id) => devices[id].Mute;
        Assert.True(session.Apply(true, true, devices.Keys, Mute, IsMuted).FullySucceeded);
        devices["manual"].ExternalMute(false);
        devices["manual"].ExternalMute(true);
        devices["main"].ExternalVolumeChange();
        Assert.True(session.Apply(true, false, devices.Keys, Mute, IsMuted).FullySucceeded);
        Assert.True(devices["headset"].Mute);
        Assert.Equal(0, devices["headset"].Writes);
        Assert.True(devices["manual"].Mute);
        Assert.False(devices["main"].Mute);
        Assert.All(devices.Values, device => Assert.Equal(0, device.Subscribers));
        Assert.False(session.Active);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Endpoint_RestoresOnlyItsChangeAndReleasesSubscription(bool capture)
    {
        var endpoint = new Endpoint(false);
        Guid originalContext = endpoint.NotificationGuid;
        var result = RoutineEndpointMuteService.Apply(() => endpoint, Logger.Instance, true, true, capture, "test");
        Assert.True(result.Success);
        Assert.True(endpoint.Mute);
        if (capture)
        {
            Assert.Equal(1, endpoint.Subscribers);
            using var restoration = new RoutineAudioRestoration([result.Change!], Logger.Instance);
            restoration.Complete(true);
            restoration.Complete(true);
            Assert.False(endpoint.Mute);
            Assert.Equal(2, endpoint.Writes);
        }
        else Assert.Null(result.Change);
        Assert.Equal(originalContext, endpoint.NotificationGuid);
        Assert.Equal(0, endpoint.Subscribers);
        Assert.Equal(1, endpoint.Disposals);
    }

    [Theory]
    [InlineData("manual")]
    [InlineData("hold")]
    [InlineData("deafen")]
    public void Restore_PreservesNewerChangesEvenWhenMuteReturnsToAppliedValue(string newer)
    {
        var endpoint = new Endpoint(true);
        string? blocked = null;
        var result = RoutineEndpointMuteService.Apply(() => endpoint, Logger.Instance, false, false, true, "test", (_, _) => blocked);
        if (newer == "manual") { endpoint.ExternalMute(true); endpoint.ExternalMute(false); }
        else blocked = newer;
        using var restoration = new RoutineAudioRestoration([result.Change!], Logger.Instance);
        restoration.Complete(true);
        Assert.False(endpoint.Mute);
        Assert.Equal(1, endpoint.Writes);
        Assert.Equal(0, endpoint.Subscribers);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Restore_AfterVolumeOnlyNotification_RestoresOriginalMute(bool original)
    {
        var endpoint = new Endpoint(original);
        var result = RoutineEndpointMuteService.Apply(() => endpoint, Logger.Instance, true, !original, true, "volume-only");
        using var restoration = new RoutineAudioRestoration([result.Change!], Logger.Instance);

        endpoint.ExternalVolumeChange();
        restoration.Complete(true);

        Assert.Equal(original, endpoint.Mute);
        Assert.Equal(2, endpoint.Writes);
        Assert.Equal(0, endpoint.Subscribers);
        Assert.Equal(1, endpoint.Disposals);
    }

    [Fact]
    public void NewerRoutineNoOpStillSupersedesOlderRestoration()
    {
        var original = new Endpoint(false);
        var first = RoutineEndpointMuteService.Apply(() => original, Logger.Instance, true, true, true, "first");
        var newer = new Endpoint(true) { Id = original.Id };
        Assert.True(RoutineEndpointMuteService.Apply(() => newer, Logger.Instance, true, true, false, "manual").Success);
        using var restoration = new RoutineAudioRestoration([first.Change!], Logger.Instance);
        restoration.Complete(true);
        Assert.True(original.Mute);
        Assert.Equal(1, original.Writes);
        Assert.Equal(1, original.Disposals);
    }

    [Fact]
    public void OverlappingRestoringNoOpMuteAction_PreservesEarlierOwner()
    {
        var original = new Endpoint(false);
        var first = RoutineEndpointMuteService.Apply(() => original, Logger.Instance, true, true, captureRestore: true, "first");
        var overlap = new Endpoint(true) { Id = original.Id };
        var second = RoutineEndpointMuteService.Apply(() => overlap, Logger.Instance, true, true, captureRestore: true, "overlap");
        Assert.True(second.Success);
        Assert.False(second.Changed);
        Assert.Null(second.Change);
        using var restoration = new RoutineAudioRestoration([first.Change!], Logger.Instance);
        restoration.Complete(true);
        Assert.False(original.Mute);
        Assert.Equal(2, original.Writes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FailedPermanentMutePreventsUnmuteButPreservesPendingRemute(bool originalMute)
    {
        var endpoint = new Endpoint(originalMute);
        using var restore = RoutineEndpointMuteService.Apply(() => endpoint, Logger.Instance, false,
            !originalMute, true, "temporary").Change;
        Assert.NotNull(restore);
        // A second handle observes an unmuted input and rejects the mute. The
        // original handle still reads the value written by the routine.
        var second = new Endpoint(false) { Id = endpoint.Id, ThrowOnWrite = true };
        Assert.Throws<InvalidOperationException>(() => RoutineEndpointMuteService.Apply(
            () => second, Logger.Instance, false, true, false, "permanent"));
        restore.Restore();
        Assert.True(endpoint.Mute);
        Assert.Equal(originalMute ? 2 : 1, endpoint.Writes);
        Assert.Equal(0, second.Subscribers);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void SameMuteChoiceAdvancesIntentWithoutWritingOrTakingRestorationOwnership(bool muted, bool restore)
    {
        int intents = 0;
        var endpoint = new Endpoint(muted) { ThrowOnWrite = true };
        var result = RoutineEndpointMuteService.Apply(() => endpoint, Logger.Instance, true, muted, restore,
            "same-state", recordMuteIntent: () => intents++);
        Assert.True(result.Success);
        Assert.False(result.Changed);
        Assert.Null(result.Change);
        Assert.Equal(1, intents);
    }

    [Fact]
    public void Endpoint_BlockedNoOpAndFailedWritesDoNotRetainResources()
    {
        var blocked = RoutineEndpointMuteService.Apply(() => throw new InvalidOperationException("Must not open hardware"),
            Logger.Instance, false, false, true, "blocked", (_, _) => "Push-to-talk owns microphone");
        Assert.False(blocked.Success);
        var unchanged = new Endpoint(true);
        Assert.Null(RoutineEndpointMuteService.Apply(() => unchanged, Logger.Instance, true, true, true, "noop").Change);
        Assert.Equal(0, unchanged.Writes);
        Assert.Equal(1, unchanged.Disposals);
        var failing = new Endpoint(false) { ThrowOnWrite = true };
        Assert.Throws<InvalidOperationException>(() => RoutineEndpointMuteService.Apply(() => failing, Logger.Instance, true, true, true, "failed"));
        Assert.Equal(0, failing.Subscribers);
        Assert.Equal(1, failing.Disposals);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void FailedRoutineWriteClosesOnlyAnUnmuteItStillOwns(bool original, bool manual)
    {
        var endpoint = new Endpoint(original);
        endpoint.AfterWrite = () =>
        {
            endpoint.AfterWrite = null;
            if (manual) { endpoint.ExternalMute(true); endpoint.ExternalMute(false); }
            throw new InvalidOperationException("Write failed after changing mute");
        };
        Assert.Throws<InvalidOperationException>(() =>
            RoutineEndpointMuteService.Apply(() => endpoint, Logger.Instance, false, !original, true, "failed"));
        Assert.Equal(!manual, endpoint.Mute);
        Assert.Equal(0, endpoint.Subscribers);
        Assert.Equal(1, endpoint.Disposals);
    }

    [Fact]
    public void PlaybackCapBlocksBothDirectUnmuteAndRestoreWithoutChangingVolume()
    {
        var endpoint = new Endpoint(false);
        var muted = RoutineEndpointMuteService.Apply(() => endpoint, Logger.Instance, true, true, true, "mute");
        using var change = muted.Change!;
        endpoint.CanUnmute = false;
        change.Restore();
        Assert.True(endpoint.Mute);
        var blocked = RoutineEndpointMuteService.Apply(() => endpoint, Logger.Instance, true, false, false, "unmute");
        Assert.True(blocked.BlockedByMuteSafeguard);
        Assert.False(blocked.Success);
        Assert.True(endpoint.Mute);
        Assert.Equal(1, endpoint.Writes);
    }

    [Fact]
    public void IgnoredMuteDoesNotAuthorizeUnmutingALaterManualChoice()
    {
        var endpoint = new Endpoint(false) { IgnoreWrite = true };
        var result = RoutineEndpointMuteService.Apply(() => endpoint, Logger.Instance, false, true, true, "ignored");
        using var change = result.Change;
        endpoint.IgnoreWrite = false;
        endpoint.ExternalMute(true);
        change?.Restore();
        Assert.True(endpoint.Mute);
        Assert.False(result.Success);
        Assert.False(result.Changed);
        Assert.Null(change);
        Assert.Equal(0, endpoint.Subscribers);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task UnverifiedWriteFailsWithoutLeavingAnUnmuteOrAuthorizingOne(bool initial, bool capture)
    {
        var endpoint = new Endpoint(initial);
        endpoint.AfterWrite = () => endpoint.FailNextRead = endpoint.Writes == 1;
        var operations = Operations() with
        {
            ApplyMute = request => RoutineEndpointMuteService.Apply(() => endpoint, Logger.Instance,
                request.Playback, request.Muted, request.CaptureRestoration, request.OperationId),
        };
        var result = await new RoutineExecutionService(operations, Logger.Instance).ExecuteAsync(
            new() { InputMuteAction = initial ? RoutineMuteAction.Unmute : RoutineMuteAction.Mute },
            new(CaptureAudioRestoration: capture), cancellationToken: TestContext.Current.CancellationToken);
        using var restoration = result.AudioRestoration;
        Assert.False(result.Success);
        Assert.False(result.Mute.InputSucceeded);
        Assert.False(result.CanPlayCompletionSound);
        Assert.True(endpoint.Mute);
        restoration?.Complete(true);
        Assert.True(endpoint.Mute);
        Assert.Equal(0, endpoint.Subscribers);
        Assert.Equal(1, endpoint.Disposals);
    }

    [Fact]
    public void IgnoredRemuteIsCountedAsARestorationFailure()
    {
        var endpoint = new Endpoint(true);
        var result = RoutineEndpointMuteService.Apply(() => endpoint, Logger.Instance, false, false, true, "restore");
        using var restoration = new RoutineAudioRestoration([result.Change!], Logger.Instance);
        endpoint.IgnoreWrite = true;
        restoration.Complete(true);
        Assert.False(endpoint.Mute);
        Assert.Equal(1, restoration.Report!.Failed);
        Assert.Equal(0, endpoint.Subscribers);
    }

    [Fact]
    public async Task Executor_UsesResolvedEndpointAndAppliesMuteAfterLevels()
    {
        var calls = new List<string>();
        var operations = Operations() with
        {
            GetActiveDevices = _ => [new() { Id = "fresh", StableId = "stable", Name = "Speaker" }],
            ApplyVolume = request => { calls.Add($"volume:{request.DeviceId}"); return new(true); },
            ApplyMute = request =>
            {
                Assert.True(request.Playback); Assert.True(request.Muted); Assert.False(request.CaptureRestoration);
                calls.Add($"mute:{request.DeviceId}"); return new(true);
            },
        };
        var routine = new AudioRoutine { OutputDeviceId = "old", OutputDeviceStableId = "stable", OutputVolumePercent = 35, OutputMuteAction = RoutineMuteAction.Mute };
        var result = await new RoutineExecutionService(operations, Logger.Instance).ExecuteAsync(routine, new(), cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success);
        Assert.True(result.Mute.OutputSucceeded);
        Assert.Null(result.Mute.InputSucceeded);
        Assert.Equal(["volume:fresh", "mute:fresh"], calls);
    }

    [Theory]
    [InlineData("unchanged")]
    [InlineData("deafen")]
    [InlineData("failed-switch")]
    [InlineData("invalid")]
    public async Task Executor_SkipsUnrequestedOrUnsafeMuteWrites(string mode)
    {
        var routine = new AudioRoutine { OutputMuteAction = mode == "invalid" ? (RoutineMuteAction)999 : mode == "unchanged" ? RoutineMuteAction.Unchanged : RoutineMuteAction.Unmute };
        if (mode == "failed-switch") routine.OutputDeviceId = "out";
        int writes = 0;
        var operations = Operations() with
        {
            SwitchRolesAsync = _ => ValueTask.FromResult(new RoutineRoleSwitchResult(false, null)),
            ApplyMute = _ => { writes++; return new(true); },
        };
        var result = await new RoutineExecutionService(operations, Logger.Instance).ExecuteAsync(routine, new(Deafen: mode == "deafen"), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(0, writes);
        Assert.Equal(mode == "unchanged", result.Success);
        if (mode != "unchanged") Assert.NotNull(result.Mute.FailureDetail);
    }

    [Fact]
    public async Task PartialMuteFailure_RetainsSuccessfulRestorationAndReportsReason()
    {
        var endpoint = new Endpoint(false);
        var operations = Operations() with
        {
            ApplyMute = request => request.Playback
                ? RoutineEndpointMuteService.Apply(() => endpoint, Logger.Instance, true, true, request.CaptureRestoration, "partial")
                : new(false, FailureDetail: "Push-to-talk owns microphone"),
        };
        var result = await new RoutineExecutionService(operations, Logger.Instance).ExecuteAsync(
            new() { OutputMuteAction = RoutineMuteAction.Mute, InputMuteAction = RoutineMuteAction.Unmute },
            new(CaptureAudioRestoration: true), cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(result.Success);
        Assert.True(result.HasPartialSuccess);
        Assert.True(result.Mute.OutputSucceeded);
        Assert.False(result.Mute.InputSucceeded);
        Assert.Contains("Push-to-talk", result.Mute.FailureDetail!);
        Assert.True(endpoint.Mute);
        Assert.NotNull(result.AudioRestoration);
        result.AudioRestoration.Complete(true);
        Assert.False(endpoint.Mute);
        Assert.Equal(1, endpoint.Disposals);
    }

    [Fact]
    public async Task ExplicitMuteOwnership_StopsLegacyVolumeRestorationFromWritingMute()
    {
        var routine = new AudioRoutine
        {
            TriggerKind = RoutineTriggerKind.Application,
            RestorePreviousAudioOnDeactivate = true,
            OutputVolumePercent = 35,
            InputVolumePercent = 45,
            OutputMuteAction = RoutineMuteAction.Mute,
            InputMuteAction = RoutineMuteAction.Unmute,
        };
        var snapshot = AudioPilot.Coordinators.AppRoutineRestoreSnapshotCoordinator.CaptureSnapshot(routine,
            () => new("output", "Speaker", 70, false), () => new("input", "Mic", 80, true), Logger.Instance);
        Assert.NotNull(snapshot);
        Assert.Null(snapshot.Value.PreviousOutputMuted);
        Assert.Null(snapshot.Value.PreviousInputMuted);
        var restored = new List<float>();
        var session = new RoutineStatefulSession("session", routine.Id, routine.Name, routine.TriggerKind, 1, true, snapshot);
        await AudioPilot.Coordinators.AppRoutineRestoreCoordinator.ExecuteRestoreAsync(session,
            new((_, _) => null, () => null, (_, _, _) => Task.CompletedTask, (_, _) => null, (_, _, _) => Task.CompletedTask,
                RestoreOutputVolumeAsync: (level, mute, _) => { Assert.Null(mute); restored.Add(level); return Task.CompletedTask; },
                RestoreInputVolumeAsync: (level, mute, _) => { Assert.Null(mute); restored.Add(level); return Task.CompletedTask; }), Logger.Instance);
        Assert.Equal([70f, 80f], restored);
    }

    [Fact]
    public async Task Executor_CancellationRestoresOwnedChangeAndReleasesSubscription()
    {
        using var cancellation = new CancellationTokenSource();
        var endpoint = new Endpoint(false);
        var operations = Operations() with
        {
            ApplyMute = request =>
            {
                var result = RoutineEndpointMuteService.Apply(() => endpoint, Logger.Instance, true, true, request.CaptureRestoration, "cancel");
                cancellation.Cancel();
                return result;
            },
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new RoutineExecutionService(operations, Logger.Instance).ExecuteAsync(
            new() { OutputMuteAction = RoutineMuteAction.Mute, InputMuteAction = RoutineMuteAction.Unmute }, new(CaptureAudioRestoration: true), cancellationToken: cancellation.Token));
        Assert.False(endpoint.Mute);
        Assert.Equal(2, endpoint.Writes);
        Assert.Equal(1, endpoint.Disposals);
        Assert.Equal(0, endpoint.Subscribers);
    }

    [Fact]
    public async Task Lifetime_OrTriggersShareMuteOwnershipUntilLastDeactivation()
    {
        var endpoint = new Endpoint(false);
        var mute = RoutineEndpointMuteService.Apply(() => endpoint, Logger.Instance, true, true, true, "or");
        var restoration = new RoutineAudioRestoration([mute.Change!], Logger.Instance);
        var routine = new AudioRoutine { Id = "or", TriggerKind = RoutineTriggerKind.Application, TriggerAppPath = "game.exe", RestorePreviousAudioOnDeactivate = true, OutputMuteAction = RoutineMuteAction.Mute };
        var lifetime = new RoutineLifetimeService();
        lifetime.Register(routine, 42, new("", "", "", "", AudioRestoration: restoration), cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(lifetime.TryJoinActiveRoutine(routine, 43, null, true, false, TestContext.Current.CancellationToken));
        foreach (var ending in lifetime.CaptureDeactivations(_ => true))
        {
            await lifetime.DeactivateAsync(ending, (_, _) => Task.CompletedTask);
            Assert.Equal(lifetime.Sessions.Count != 0, endpoint.Mute);
        }
        Assert.Equal(2, endpoint.Writes);
        Assert.Equal(1, endpoint.Disposals);
    }

    [Fact]
    public async Task Lifetime_ReplacedAndSupersededChangesReleaseWithoutRestoring()
    {
        var endpoint = new Endpoint(false);
        var mute = RoutineEndpointMuteService.Apply(() => endpoint, Logger.Instance, true, true, true, "old");
        var routine = new AudioRoutine { Id = "old", TriggerKind = RoutineTriggerKind.Application, RestorePreviousAudioOnDeactivate = true };
        var lifetime = new RoutineLifetimeService();
        lifetime.Register(routine, 42, new("", "", "", "", AudioRestoration: new([mute.Change!], Logger.Instance)), cancellationToken: TestContext.Current.CancellationToken);
        lifetime.Register(routine, 42, null, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(1, endpoint.Disposals);
        await lifetime.DeactivateAsync(Assert.Single(lifetime.CaptureDeactivations(_ => true)), (_, _) => Task.CompletedTask);
        Assert.True(endpoint.Mute);
        Assert.Equal(1, endpoint.Writes);
    }

    [Fact]
    public void Editor_CloneJsonNormalizationAndCliPreserveMuteOnlyRoutine()
    {
        using var editor = new RoutineEditorViewModel([], [])
        {
            Name = "Quiet",
            ShowInTrayMenu = true,
            OutputMuteAction = RoutineMuteAction.Mute,
            InputMuteAction = RoutineMuteAction.Unmute,
        };
        Assert.Null(editor.Validate());
        AudioRoutine routine = editor.BuildRoutine().Clone();
        Assert.True(routine.HasExecutionTarget);
        Assert.False(routine.HasVolumeTarget);
        var imported = RoutineTransferService.ParseSingleRoutine(JsonSerializer.Serialize(routine, SettingsJson.Options));
        var settings = new Settings { Routines = new() { Items = [imported] } };
        SettingsValidationService.Normalize(settings);
        using var reopened = new RoutineEditorViewModel([], [], Assert.Single(settings.Routines.Items));
        Assert.True(reopened.IsVolumeTargetsExpanded);
        Assert.Equal(RoutineMuteAction.Mute, reopened.OutputMuteAction);
        Assert.Equal(RoutineMuteAction.Unmute, reopened.InputMuteAction);
        Assert.Contains("Output mute: Mute", CliOutputFormatter.FormatRoutineDetails(imported, false));
        Assert.Contains("Input: Unmute", CliOutputFormatter.FormatRoutineRunResult(imported, null, null, false));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<AudioRoutine>("{\"InputMuteAction\":999}", SettingsJson.Options));
    }

    private static RoutineExecutionOperations Operations() => new(
        _ => [], (_, target) => target,
        (_, _, _, _, _) => Task.FromResult(default(BluetoothReconnectAttemptResult)),
        (_, _, _, _, _) => Task.CompletedTask,
        request => ValueTask.FromResult(new RoutineRoleSwitchResult(true, request.Target.Name)),
        request => ValueTask.FromResult(new ProcessAudioDeviceSwitchResult(ProcessAudioRoutingResult.Applied, request.Target.Name)),
        _ => new(true));
}
