using System.Collections.Concurrent;
using System.Windows.Threading;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.Tests.Helpers;
using AudioPilot.Tests.TestDoubles;

namespace AudioPilot.Tests.Services.Routines;

public sealed class RoutineExecutionServiceTests
{
    [Theory]
    [InlineData(true, true, false, true)]
    [InlineData(false, true, false, false)]
    [InlineData(true, false, false, false)]
    [InlineData(true, true, true, false)]
    public async Task CompletionSound_RequiresAChangeAndFullSuccess(bool changed, bool succeeds, bool deferred, bool canPlay)
    {
        var target = new CycleDevice { Id = "output", Name = "Output" };
        var operations = CreateOperations() with
        {
            GetActiveDevices = _ => [target],
            FindActiveDevice = (_, _) => target,
            ApplyVolume = _ => new(succeeds, Changed: changed),
            SwitchApplicationAsync = _ => ValueTask.FromResult(
                new ProcessAudioDeviceSwitchResult(ProcessAudioRoutingResult.DeferredNoAudio, target.Name, Changed: true)),
        };
        var routine = new AudioRoutine
        {
            PlaySoundAfterApplying = true,
            OutputVolumePercent = deferred ? null : 40,
            OutputDeviceId = deferred ? target.Id : string.Empty,
            RouteToApplication = deferred,
            TargetAppPath = deferred ? @"C:\Apps\Player.exe" : string.Empty,
        };
        var result = await new RoutineExecutionService(operations, Logger.Instance).ExecuteAsync(
            routine, new(AllowDeferredRouting: true), deferred ? 42 : null, TestContext.Current.CancellationToken);
        Assert.Equal(succeeds, result.Success);
        Assert.Equal(deferred, result.AwaitingAppCompletion);
        Assert.Equal(changed, result.AudioChanged);
        Assert.Equal(canPlay, result.CanPlayCompletionSound);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void DeferredSound_LeaseSnapshotsConsumeASingleConfirmedChange(bool initiallyChanged, bool routingChanged)
    {
        var original = new RoutineDeferredSound(initiallyChanged);
        var lease = new RoutineAppOutputLease("lease", "routine", "Routine", 42, @"C:\Apps\Player.exe", "output", "Output")
        {
            PendingSound = original,
        };
        RoutineDeferredSound pending = Assert.IsType<RoutineDeferredSound>(lease.Clone().PendingSound);
        if (routingChanged) pending.RecordChange();
        Assert.Equal(initiallyChanged || routingChanged, original.TryConsume());
        pending.RecordChange();
        Assert.False(pending.TryConsume());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PartialInventory_OnlyAllowsKnownExactTargetsWithoutAttemptingRecovery(bool known)
    {
        var target = new CycleDevice { Id = "target", Name = "Endpoint" };
        int switches = 0;
        var operations = CreateOperations() with
        {
            GetActiveDevices = _ => new AudioDeviceInventory(known ? [target] : [], false),
            FindActiveDevice = (_, _) => target,
            ReconnectAsync = (_, _, _, _, _) => throw new InvalidOperationException("Uncertain discovery must not cause reconnect."),
            SwitchRolesAsync = _ => { switches++; return ValueTask.FromResult(new RoutineRoleSwitchResult(true, target.Name)); },
        };

        var result = await new RoutineExecutionService(operations, Logger.Instance).ExecuteAsync(
            new() { OutputDeviceId = target.Id }, new(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(known, result.Success);
        Assert.Equal(known ? 1 : 0, switches);
        Assert.False(result.IsExpectedAutomaticSkip);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReconnectSucceeded_RequiresEndpointObservationAfterAcceptedRequest(bool becomesReady)
    {
        bool requested = false;
        var target = new CycleDevice { Id = "fixture", Name = "Fixture Headset" };
        var operations = CreateOperations() with
        {
            GetActiveDevices = _ => requested && becomesReady ? [target] : [],
            FindActiveDevice = (_, _) => null,
            ReconnectAsync = (_, _, _, _, _) => { requested = true; return Task.FromResult(new BluetoothReconnectAttemptResult(true, false, 1, 0, true)); },
            SwitchRolesAsync = _ => ValueTask.FromResult(new RoutineRoleSwitchResult(becomesReady, target.Name)),
        };
        RoutineExecutionResult result = await new RoutineExecutionService(operations, Logger.Instance).ExecuteAsync(
            new AudioRoutine { OutputDeviceId = target.Id, OutputDeviceName = target.Name }, new(), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(becomesReady, result.Success);
        Assert.Equal(becomesReady, result.Output.ReconnectSucceeded);
        Assert.True(result.Output.ReconnectAttempted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedSwitch_DistinguishesUnavailableTargetFromAvailableDeviceFailure(bool available)
    {
        var target = new CycleDevice { Id = "output", Name = "Output" };
        var operations = CreateOperations() with
        {
            GetActiveDevices = _ => available ? [target] : [],
            FindActiveDevice = (_, _) => available ? target : null,
            SwitchRolesAsync = _ => ValueTask.FromResult(new RoutineRoleSwitchResult(false, null)),
        };
        var result = await new RoutineExecutionService(operations, Logger.Instance).ExecuteAsync(
            new AudioRoutine { OutputDeviceId = target.Id }, new(), cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(result.Success);
        Assert.Equal(!available, result.IsExpectedAutomaticSkip);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MissingOutputDoesNotHideAnIndependentInputFailure(bool inputSucceeds)
    {
        var input = new CycleDevice { Id = "input", Name = "Input" };
        var operations = CreateOperations() with
        {
            GetActiveDevices = playback => playback ? [] : [input],
            FindActiveDevice = (playback, _) => playback ? null : input,
            SwitchRolesAsync = request => ValueTask.FromResult(new RoutineRoleSwitchResult(!request.Playback && inputSucceeds, null)),
            ApplyVolume = request => new(!request.Playback),
        };

        RoutineExecutionResult result = await new RoutineExecutionService(operations, Logger.Instance).ExecuteAsync(
            new() { OutputDeviceId = "missing", InputDeviceId = input.Id, OutputVolumePercent = 30 },
            new(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.False(result.Output.Succeeded);
        Assert.False(result.Volume.OutputSucceeded);
        Assert.Equal(inputSucceeds, result.Input.Succeeded);
        Assert.Equal(inputSucceeds, result.IsExpectedAutomaticSkip);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MuteSafeguardDoesNotSuppressAnIndependentVolumeFailure(bool volumeSucceeds)
    {
        var operations = CreateOperations() with
        {
            ApplyMute = _ => throw new InvalidOperationException("Deafen should block unmute before accessing the endpoint."),
            ApplyVolume = _ => new(volumeSucceeds),
        };
        var result = await new RoutineExecutionService(operations, Logger.Instance).ExecuteAsync(
            new() { InputMuteAction = RoutineMuteAction.Unmute, OutputVolumePercent = 30 },
            new(Deafen: true), cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.False(result.Mute.InputSucceeded);
        Assert.Equal("Unmute is blocked while deafen is active.", result.Mute.FailureDetail);
        Assert.Equal(volumeSucceeds, result.IsExpectedAutomaticSkip);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_SlowAudioAction_DoesNotBlockCallingDispatcher(bool hasCondition)
    {
        await SharedStaDispatcherHost.RunAsync(async () =>
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var release = new ManualResetEventSlim();
            var operations = CreateOperations() with
            {
                IsApplicationRunning = _ => true,
                ApplyVolume = _ =>
                {
                    entered.TrySetResult();
                    return new(release.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
                },
            };
            Task<bool> responsive = Task.Run(async () =>
            {
                try
                {
                    await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
                    await dispatcher.InvokeAsync(() => { }, DispatcherPriority.Input).Task
                        .WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
                    return true;
                }
                catch (TimeoutException) { return false; }
                finally { release.Set(); }
            }, TestContext.Current.CancellationToken);
            var routine = new AudioRoutine
            {
                OutputVolumePercent = 40,
                Conditions = new() { ApplicationPath = hasCondition ? @"C:\Apps\Player.exe" : string.Empty },
            };
            RoutineExecutionResult result;
            try
            {
                result = await new RoutineExecutionService(operations, Logger.Instance).ExecuteAsync(
                    routine, new(), cancellationToken: TestContext.Current.CancellationToken);
            }
            finally
            {
                release.Set();
                await responsive;
            }
            Assert.True(await responsive, "The routine blocked input dispatch while waiting for an audio operation.");
            Assert.True(result.Success);
        });
    }

    [Fact]
    public async Task TimeCondition_GatesBeforeHardwareQueriesAndAudioWrites()
    {
        int queries = 0, writes = 0;
        var operations = CreateOperations() with
        {
            UtcNow = () => new(2026, 9, 21, 12, 0, 0, TimeSpan.Zero),
            GetActiveDevices = _ => { queries++; return [new() { Id = "out" }]; },
            ApplyVolume = _ => { writes++; return new(true); },
        };
        var routine = new AudioRoutine
        {
            OutputVolumePercent = 50,
            Conditions = new()
            {
                Device = new() { Id = "out" },
                TimeWindow = new() { Start = new(22, 0), End = new(2, 0), TimeZoneId = "UTC" },
            }
        };
        var result = await new RoutineExecutionService(operations, Logger.Instance).ExecuteAsync(routine, new(), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("routine-condition-outside-time-window", result.SkipCode);
        Assert.Equal(0, queries);
        Assert.Equal(0, writes);
        routine.Conditions = routine.Conditions with { TimeWindow = routine.Conditions.TimeWindow with { AllDay = true } };
        result = await new RoutineExecutionService(operations, Logger.Instance).ExecuteAsync(routine, new(), cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success);
        Assert.Equal(1, queries);
        Assert.Equal(1, writes);
    }

    [Theory]
    [InlineData("absent", true)]
    [InlineData("exact", false)]
    [InlineData("stable", false)]
    [InlineData("ambiguous", false)]
    [InlineData("failure", false)]
    public async Task UnavailableDeviceCondition_RequiresConfirmedAbsenceBeforeChangingAudio(string state, bool expected)
    {
        int writes = 0;
        var operations = CreateOperations() with
        {
            GetActiveDevices = playback =>
            {
                Assert.False(playback);
                return state switch
                {
                    "exact" => [new() { Id = "mic" }],
                    "stable" => [new() { Id = "new", StableId = "stable" }],
                    "ambiguous" => [new() { Id = "a", StableId = "stable" }, new() { Id = "b", StableId = "stable" }],
                    "failure" => throw new InvalidOperationException("Device enumeration unavailable"),
                    _ => [],
                };
            },
            ApplyVolume = _ => { writes++; return new(true); },
        };
        var routine = new AudioRoutine
        {
            OutputVolumePercent = 40,
            Conditions = new() { Device = new() { Id = "mic", StableId = "stable", Playback = false }, DeviceAvailable = false },
        };
        var result = await new RoutineExecutionService(operations, Logger.Instance).ExecuteAsync(routine, new(), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(expected, result.Success);
        Assert.Equal(expected ? 1 : 0, writes);
        Assert.Equal(expected ? null : state is "failure" or "ambiguous" ? "routine-condition-unavailable" : "routine-condition-device-available", result.SkipCode);
    }

    [Theory]
    [InlineData("device", "routine-condition-device-unavailable")]
    [InlineData("app", "routine-condition-app-not-running")]
    [InlineData("network", "routine-condition-network-disconnected")]
    [InlineData("unknown", "routine-condition-unavailable")]
    [InlineData("throw", "routine-condition-unavailable")]
    [InlineData("unreadable", "routine-condition-invalid")]
    [InlineData("missing-default-device", "routine-condition-invalid")]
    [InlineData("missing-second-communications-device", "routine-condition-invalid")]
    [InlineData("missing-muted-device", "routine-condition-invalid")]
    [InlineData("missing-unavailable-device", "routine-condition-invalid")]
    public async Task Conditions_FailClosedBeforeAnyAudioAction(string failing, string code)
    {
        int writes = 0;
        var operations = CreateOperations() with
        {
            GetActiveDevices = _ => failing == "device" ? [] : [new() { Id = "out" }],
            IsApplicationRunning = _ => failing == "throw" ? throw new InvalidOperationException("query failed") : failing != "app",
            GetConnectedNetworks = () => failing == "unknown" ? null : failing == "network" ? [] : ["Home"],
            SwitchRolesAsync = _ => { writes++; return ValueTask.FromResult(new RoutineRoleSwitchResult(true, "out")); },
            ReconnectAsync = (_, _, _, _, _) => { writes++; return Task.FromResult(default(BluetoothReconnectAttemptResult)); },
            ApplyVolume = _ => { writes++; return new(true); },
        };
        var routine = new AudioRoutine
        {
            OutputDeviceId = "out",
            OutputVolumePercent = 50,
            Conditions = new()
            { Device = new() { Id = "out" }, ApplicationPath = @"C:\Apps\Game.exe", ConnectedNetwork = "Home" }
        };
        routine.Conditions = failing switch
        {
            "unreadable" => System.Text.Json.JsonSerializer.Deserialize<RoutineConditions>(
                """{"ApplicationPat":"private-value"}""", SettingsJson.Options)!,
            "missing-default-device" => new() { DeviceMustBeDefault = true },
            "missing-second-communications-device" => new() { SecondDeviceMustBeCommunicationsDefault = true },
            "missing-muted-device" => new() { DeviceMuted = false },
            "missing-unavailable-device" => new() { DeviceAvailable = false },
            _ => routine.Conditions,
        };
        var result = await new RoutineExecutionService(operations, Logger.Instance).ExecuteAsync(routine, new(), cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Skipped);
        Assert.False(result.Success);
        Assert.Equal(code, result.SkipCode);
        Assert.NotEmpty(result.SkipReason!);
        Assert.Equal(0, writes);
    }

    [Fact]
    public async Task Conditions_AllPassOrCancelBeforeActions_AndUnusedQueriesStayLazy()
    {
        using var cancellation = new CancellationTokenSource();
        int writes = 0;
        int queries = 0;
        bool cancel = false;
        var operations = CreateOperations() with
        {
            GetActiveDevices = _ => [new() { Id = "new", StableId = "stable" }],
            IsApplicationRunning = _ => { queries++; if (cancel) cancellation.Cancel(); return true; },
            GetConnectedNetworks = () => ["home"],
            ApplyVolume = _ => { writes++; return new(true); },
        };
        var routine = new AudioRoutine { OutputVolumePercent = 40 };
        var executor = new RoutineExecutionService(operations, Logger.Instance);
        Assert.True((await executor.ExecuteAsync(routine, new(), cancellationToken: cancellation.Token)).Success);
        Assert.Equal(0, queries);
        routine.Conditions = new() { Device = new() { Id = "old", StableId = "stable" }, ApplicationPath = @"C:\Apps\Player.exe", ConnectedNetwork = "home" };
        Assert.True((await executor.ExecuteAsync(routine, new(), cancellationToken: cancellation.Token)).Success);
        Assert.Equal(1, queries);
        cancel = true;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => executor.ExecuteAsync(routine, new(), cancellationToken: cancellation.Token));
        Assert.Equal(2, writes);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    public async Task AppRouting_WithoutTargetProcess_HasNoAudioSideEffects(int? processId)
    {
        var operations = CreateOperations() with
        {
            GetActiveDevices = _ => throw new InvalidOperationException("Unexpected endpoint lookup."),
            SwitchRolesAsync = _ => throw new InvalidOperationException("Unexpected system switch."),
            SwitchApplicationAsync = _ => throw new InvalidOperationException("Unexpected app switch."),
            ApplyVolume = _ => throw new InvalidOperationException("Unexpected volume change."),
        };
        var routine = new AudioRoutine { RouteToApplication = true, TargetAppPath = "missing.exe", OutputDeviceId = "out", InputDeviceId = "in", OutputVolumePercent = 50 };
        var result = await new RoutineExecutionService(operations, Logger.Instance).ExecuteAsync(routine, new(), processId, TestContext.Current.CancellationToken);
        Assert.False(result.Success);
        Assert.True(result.Skipped);
        Assert.Equal("Target application is not running.", result.Output.FailureDetail);
        Assert.Equal("Target application is not running.", result.Input.FailureDetail);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_ResolvesStableIdentity_AndAppliesVolumeToResolvedEndpoint(bool playback)
    {
        var requests = new List<RoutineDeviceSwitchRequest>();
        var volumes = new List<(bool Playback, string? Id, decimal Percent)>();
        var operations = CreateOperations() with
        {
            GetActiveDevices = _ => [new CycleDevice { Id = "fresh-id", Name = "Renamed device", StableId = "stable" }],
            SwitchRolesAsync = request => { requests.Add(request); return ValueTask.FromResult(new RoutineRoleSwitchResult(true, request.Target.Name)); },
            ApplyVolume = request => { volumes.Add((request.Playback, request.DeviceId, request.Percent)); return new(true); },
        };
        var routine = new AudioRoutine
        {
            OutputDeviceId = playback ? "old-id" : "",
            InputDeviceId = playback ? "" : "old-id",
            OutputDeviceStableId = playback ? "stable" : null,
            InputDeviceStableId = playback ? null : "stable",
            OutputVolumePercent = playback ? 35 : null,
            InputVolumePercent = playback ? null : 45,
        };
        RoutineExecutionResult result = await new RoutineExecutionService(operations, Logger.Instance).ExecuteAsync(
            routine, new(PreserveAudioLevels: true), cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success);
        RoutineDeviceSwitchRequest request = Assert.Single(requests);
        Assert.Equal("fresh-id", request.Target.Id);
        Assert.True(request.Options.PreserveAudioLevels);
        Assert.False(request.RestoreOutputVolume);
        Assert.False(request.RestoreInputVolume);
        Assert.Equal((playback, "fresh-id", playback ? 35m : 45m), Assert.Single(volumes));
        Assert.Equal("old-id", playback ? routine.OutputDeviceId : routine.InputDeviceId);
    }

    [Fact]
    public async Task ExecuteAsync_ReconnectRefreshesIdentity_BeforeSwitchAndVolume()
    {
        bool reconnected = false;
        string? switchedId = null;
        string? volumeId = null;
        var operations = CreateOperations() with
        {
            GetActiveDevices = _ => reconnected ? [new CycleDevice { Id = "new-id", Name = "Speaker", StableId = "stable" }] : [],
            FindActiveDevice = (_, _) => null,
            ReconnectAsync = (_, _, _, _, _) => { reconnected = true; return Task.FromResult(new BluetoothReconnectAttemptResult(true, true, 1, 0)); },
            SwitchRolesAsync = request => { switchedId = request.Target.Id; return ValueTask.FromResult(new RoutineRoleSwitchResult(true, "Speaker")); },
            ApplyVolume = request => { volumeId = request.DeviceId; return new(true); },
        };
        var result = await new RoutineExecutionService(operations, Logger.Instance).ExecuteAsync(
            new AudioRoutine { OutputDeviceId = "old-id", OutputDeviceStableId = "stable", OutputVolumePercent = 25 },
            new(), cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success);
        Assert.True(result.Output.ReconnectAttempted);
        Assert.True(result.Output.ReconnectSucceeded);
        Assert.Equal("new-id", switchedId);
        Assert.Equal("new-id", volumeId);
    }

    [Fact]
    public async Task ExecuteAsync_OutputException_DoesNotSuppressInputOrExplicitVolumes()
    {
        var volumes = new List<bool>();
        var operations = CreateOperations() with
        {
            SwitchRolesAsync = request => request.Playback ? throw new InvalidOperationException("gone") : ValueTask.FromResult(new RoutineRoleSwitchResult(true, "Mic")),
            ApplyVolume = request => { volumes.Add(request.Playback); return new(true); },
        };
        RoutineExecutionResult result = await new RoutineExecutionService(operations, Logger.Instance).ExecuteAsync(
            new AudioRoutine { OutputDeviceId = "out", InputDeviceId = "in", OutputVolumePercent = 40, InputVolumePercent = 50 },
            new(), cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(result.Success);
        Assert.False(result.Output.Succeeded);
        Assert.True(result.Input.Succeeded);
        Assert.True(result.HasPartialSuccess);
        Assert.Equal("Output switch threw InvalidOperationException.", result.Output.FailureDetail);
        Assert.Equal([true, false], volumes);
    }

    [Fact]
    public async Task ExecuteAsync_VolumeException_IsReported_AndOtherVolumeStillApplies()
    {
        var operations = CreateOperations() with
        {
            ApplyVolume = request => request.Playback ? throw new InvalidOperationException("gone") : new(true),
        };
        var result = await new RoutineExecutionService(operations, Logger.Instance).ExecuteAsync(
            new AudioRoutine { OutputVolumePercent = 40, InputVolumePercent = 50 }, new(), cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(result.Success);
        Assert.False(result.Volume.OutputSucceeded);
        Assert.True(result.Volume.InputSucceeded);
        Assert.Null(result.Output.Succeeded);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_DeferredRouting_RequiresALongLivedHost(bool allowDeferred)
    {
        var operations = CreateOperations() with
        {
            SwitchApplicationAsync = _ => ValueTask.FromResult(new ProcessAudioDeviceSwitchResult(ProcessAudioRoutingResult.DeferredNoAudio, "Speaker")),
            SwitchRolesAsync = _ => throw new InvalidOperationException("Per-app routing must not change defaults"),
        };
        var result = await new RoutineExecutionService(operations, Logger.Instance).ExecuteAsync(
            new AudioRoutine { OutputDeviceId = "out", TriggerKind = RoutineTriggerKind.Application, TriggerAppPath = @"C:\Apps\Player.exe", RouteToApplication = true }, new(AllowDeferredRouting: allowDeferred),
            processId: 42, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(allowDeferred, result.Success);
        Assert.Equal(allowDeferred, result.AwaitingAppCompletion);
        Assert.False(result.Output.AppRouteApplied);
        Assert.Contains("pending", result.Output.FailureDetail!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteAsync_ProcessDisappears_DoesNotFallBackToSystemDeviceSwitch()
    {
        var operations = CreateOperations() with
        {
            SwitchApplicationAsync = _ => ValueTask.FromResult(new ProcessAudioDeviceSwitchResult(ProcessAudioRoutingResult.Failed, null)),
            SwitchRolesAsync = _ => throw new InvalidOperationException("Unexpected default switch"),
        };
        var result = await new RoutineExecutionService(operations, Logger.Instance).ExecuteAsync(
            new AudioRoutine { OutputDeviceId = "out", InputDeviceId = "in", TriggerKind = RoutineTriggerKind.Application, TriggerAppPath = @"C:\Apps\Player.exe", RouteToApplication = true }, new(),
            processId: 42, cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(result.Success);
        Assert.False(result.HasPerAppRoutingContinuation);
        Assert.Equal("Failed to apply per-app output routing.", result.Output.FailureDetail);
        Assert.Equal("Failed to apply per-app input routing.", result.Input.FailureDetail);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_CancellationBeforeOrAfterOutput_PreventsRemainingEffects(bool cancelBefore)
    {
        using var cancellation = new CancellationTokenSource();
        int writes = 0;
        var operations = CreateOperations() with
        {
            SwitchRolesAsync = _ => { writes++; cancellation.Cancel(); return ValueTask.FromResult(new RoutineRoleSwitchResult(true, "Speaker")); },
            ApplyVolume = _ => { writes++; return new(true); },
        };
        if (cancelBefore) cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new RoutineExecutionService(operations, Logger.Instance).ExecuteAsync(
            new AudioRoutine { OutputDeviceId = "out", InputDeviceId = "in", OutputVolumePercent = 40 }, new(), cancellationToken: cancellation.Token));
        Assert.Equal(cancelBefore ? 0 : 1, writes);
    }

    [Fact]
    public async Task ExecuteAsync_OverlappingExecutions_KeepIndependentSnapshotsAndResults()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var volumes = new ConcurrentQueue<(string? Id, decimal Percent)>();
        var operations = CreateOperations() with
        {
            SwitchRolesAsync = async request =>
            {
                if (request.Target.Id == "first")
                {
                    entered.SetResult();
                    await release.Task.WaitAsync(TestContext.Current.CancellationToken);
                }
                return new(true, request.Target.Id);
            },
            ApplyVolume = request => { volumes.Enqueue((request.DeviceId, request.Percent)); return new(true); },
        };
        var service = new RoutineExecutionService(operations, Logger.Instance);
        var first = new AudioRoutine { OutputDeviceId = "first", OutputVolumePercent = 20 };
        Task<RoutineExecutionResult> pending = service.ExecuteAsync(first, new(), cancellationToken: TestContext.Current.CancellationToken);
        await entered.Task.WaitAsync(TestContext.Current.CancellationToken);
        first.OutputDeviceId = "edited";
        first.OutputVolumePercent = 99;
        RoutineExecutionResult second;
        try
        {
            second = await service.ExecuteAsync(new AudioRoutine { OutputDeviceId = "second", OutputVolumePercent = 60 },
                new(), cancellationToken: TestContext.Current.CancellationToken);
        }
        finally { release.TrySetResult(); }
        RoutineExecutionResult completed = await pending;
        Assert.True(completed.Success);
        Assert.Equal("first", completed.Output.DeviceName);
        Assert.Equal("second", second.Output.DeviceName);
        Assert.Equal(new (string?, decimal)[] { ("second", 60), ("first", 20) }, volumes.ToArray());
    }

    [Fact]
    public async Task PerAppOutputRouting_PassesTargetEndpointIdToAppAudio()
    {
        string? observedEndpointId = null;
        var operations = CreateOperations() with
        {
            GetActiveDevices = _ => [new() { Id = "routed-out", Name = "Headphones" }],
            ApplyAppAudio = request =>
            {
                observedEndpointId = request.PreferredOutputDeviceId;
                return new RoutineAppAudioApplicationResult(true, Applied: true);
            },
        };

        var routine = new AudioRoutine
        {
            RouteToApplication = true,
            TargetAppPath = @"C:\Apps\Player.exe",
            OutputDeviceId = "routed-out",
            OutputDeviceName = "Headphones",
            AppVolumePercent = 45,
        };
        RoutineExecutionResult result = await new RoutineExecutionService(operations, Logger.Instance)
            .ExecuteAsync(routine, new(), processId: 42, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.Equal("routed-out", observedEndpointId);
    }

    [Fact]
    public void ProcessSnapshotFilters_AndDescendantPidReuseGuard_PreventFalsePositives()
    {
        Assert.False(RoutineProcessSnapshotProvider.ShouldEmitUnavailableSnapshot(0, 0, 1, false, "Idle"));
        Assert.False(RoutineProcessSnapshotProvider.ShouldEmitUnavailableSnapshot(4, 0, 1, false, "System"));
        Assert.False(RoutineProcessSnapshotProvider.ShouldEmitUnavailableSnapshot(500, null, 1, false, "csrss"));
        Assert.False(RoutineProcessSnapshotProvider.ShouldEmitUnavailableSnapshot(500, 1, 1, false, "csrss"));
        Assert.False(RoutineProcessSnapshotProvider.ShouldEmitUnavailableSnapshot(501, 1, 1, true, "Game"));
        Assert.True(RoutineProcessSnapshotProvider.ShouldEmitUnavailableSnapshot(502, 1, 1, null, "ProtectedGame"));

        var snapshotsByPid = new Dictionary<int, RoutineProcessSnapshot>
        {
            [1234] = new(1234, @"C:\Apps\NewTarget.exe", StartTimeUtcTicks: 2_000),
            [5678] = new(5678, @"C:\Apps\UnrelatedOldChild.exe", ParentProcessId: 1234, StartTimeUtcTicks: 1_000),
            [9012] = new(9012, @"C:\Apps\RealChild.exe", ParentProcessId: 1234, StartTimeUtcTicks: 2_500),
        };

        Assert.False(RoutineApplicationRouting.IsDescendantProcess(5678, 1234, snapshotsByPid));
        Assert.True(RoutineApplicationRouting.IsDescendantProcess(9012, 1234, snapshotsByPid));
    }

    [Fact]
    public async Task PartialAppAudioFailureFailsResult_AndOfflineStableIdCommsMarksExpectedFailure()
    {
        var partialOps = CreateOperations() with
        {
            ApplyAppAudio = _ =>
                new RoutineAppAudioApplicationResult(false, Applied: true, FailureDetail: "Only part of the per-app playback volume or mute change was applied."),
        };
        var partialRoutine = new AudioRoutine
        {
            RouteToApplication = true,
            TargetAppPath = @"C:\Apps\Player.exe",
            AppVolumePercent = 40,
            AppMuteAction = RoutineMuteAction.Unmute,
        };
        RoutineExecutionResult partialResult = await new RoutineExecutionService(partialOps, Logger.Instance)
            .ExecuteAsync(partialRoutine, new(), processId: 42, cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(partialResult.Success);
        Assert.Equal(false, partialResult.AppAudio.Succeeded);
        Assert.Contains("Only part", partialResult.AppAudio.FailureDetail, StringComparison.Ordinal);

        var commsOps = CreateOperations() with
        {
            GetActiveDevices = _ => [],
            SwitchRolesAsync = _ => ValueTask.FromResult(new RoutineRoleSwitchResult(false, null)),
        };
        var commsRoutine = new AudioRoutine
        {
            CommunicationsOutput = new() { Id = string.Empty, StableId = "stable-offline", Name = "Headset", Playback = true },
        };
        RoutineExecutionResult commsResult = await new RoutineExecutionService(commsOps, Logger.Instance)
            .ExecuteAsync(commsRoutine, new(), cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(commsResult.Success);
        Assert.True(commsResult.OnlyExpectedActionsFailed);
    }

    [Fact]
    public async Task ExecuteAsync_OperationCanceledDuringSynchronousStages_PropagatesInsteadOfFailingNormally()
    {
        using var cancellation = new CancellationTokenSource();
        var operations = CreateOperations() with
        {
            ApplyVolume = _ =>
            {
                cancellation.Cancel();
                cancellation.Token.ThrowIfCancellationRequested();
                return new(true);
            },
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new RoutineExecutionService(operations, Logger.Instance)
            .ExecuteAsync(new() { OutputVolumePercent = 50 }, new(), cancellationToken: cancellation.Token));
    }

    [Fact]
    public async Task ExecuteAsync_AppAudioRuleSnapshotCaptureFailure_FallsBackGracefully()
    {
        bool receivedNullSnapshots = false;
        var operations = CreateOperations() with
        {
            CaptureAppAudioRuleSnapshots = _ => throw new InvalidOperationException("Snapshot failed"),
            ApplyAppAudioRule = request =>
            {
                receivedNullSnapshots = request.PreCapturedSnapshots == null && request.PreCapturedSnapshotSet == null;
                return new RoutineAppAudioApplicationResult(true, Applied: true, Changed: true);
            },
        };
        var routine = new AudioRoutine
        {
            AppAudioRules = [new() { AppPath = @"C:\Apps\Spotify.exe", VolumePercent = 25m }],
        };
        RoutineExecutionResult result = await new RoutineExecutionService(operations, Logger.Instance)
            .ExecuteAsync(routine, new(), cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success);
        Assert.True(receivedNullSnapshots);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task CombinedRoutesAreIndependentOfClosedAppsAndMissingEndpoints(bool running, bool available)
    {
        var speakers = new CycleDevice { Id = "speakers", Name = "Speakers" };
        var headset = new CycleDevice { Id = "new-id", Name = "Headset", StableId = "stable" };
        var mic = new CycleDevice { Id = "mic", Name = "Microphone" };
        const string app = @"C:\Apps\Chat.exe";
        List<RoutineProcessSnapshot> snapshots = [new(77, @"C:\Apps\Other.exe", StartTimeUtcTicks: 99)];
        if (running) snapshots.Add(new(42, app, StartTimeUtcTicks: 123));
        List<string> writes = [];
        var operations = CreateOperations() with
        {
            GetActiveDevices = playback => playback ? available ? [speakers, headset] : [speakers] : [mic],
            SwitchRolesAsync = request =>
            {
                writes.Add("default:" + request.Target.Id);
                return ValueTask.FromResult(new RoutineRoleSwitchResult(true, request.Target.Name));
            },
            CaptureAppAudioRuleSnapshots = _ => (snapshots, RoutineApplicationRouting.CreateRoutineAppStartSnapshotSet(snapshots)),
            ApplyAppRoute = (process, playback, device, _) =>
            {
                writes.Add($"{process.ProcessId}:{playback}:{device}");
                return new(true, Applied: true, Changed: true);
            },
        };
        var routine = new AudioRoutine
        {
            OutputDeviceId = speakers.Id,
            AppAudioRules =
            [
                new() { AppPath = @"C:\Apps\Closed.exe", Output = new() { Id = "missing" } },
                new() { AppPath = app, Output = new() { Id = "old", StableId = "stable" }, Input = new() { Id = mic.Id, Playback = false } },
                new() { AppPath = @"C:\Apps\Other.exe", Output = new() { Id = speakers.Id } },
            ],
        };
        var result = await new RoutineExecutionService(operations, Logger.Instance).ExecuteAsync(
            routine, new(), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(!running || available, result.Success);
        Assert.Equal(running && !available, result.HasPartialSuccess);
        Assert.True(result.AppAudio.RulesApplied);
        Assert.False(result.HasPerAppRoutingContinuation);
        List<string> expected = ["default:speakers"];
        if (running && available) expected.Add("42:True:new-id");
        if (running) expected.Add("42:False:mic");
        expected.Add("77:True:speakers");
        Assert.Equal(expected, writes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LaunchRoutingBridgesActivationWithoutReplayingOtherActions(bool openAtActivation)
    {
        var token = TestContext.Current.CancellationToken;
        var lifetime = new RoutineLifetimeService();
        var processes = new FakeRoutineProcessSnapshotProvider();
        const string app = @"C:\Apps\Chat.exe";
        RoutineProcessSnapshot chat = new(42, app, StartTimeUtcTicks: 123);
        var snapshots = processes.CaptureAllSnapshots;
        if (openAtActivation) snapshots.Add(chat);
        List<string> actions = [];
        IReadOnlyList<CycleDevice> Devices(bool playback) => playback
            ? [new() { Id = "speakers" }, new() { Id = "headset" }] : [new() { Id = "mic" }];
        RoutineAppAudioApplicationResult Apply(RoutineProcessSnapshot process, bool playback, string target, bool restore)
        {
            string entry = $"{process.StartTimeUtcTicks}:{target}";
            actions.Add(entry);
            return new(true, Applied: true, Change: restore ? new RecordedRoute(entry, actions) : null);
        }
        var operations = CreateOperations() with
        {
            GetActiveDevices = Devices,
            SwitchRolesAsync = request =>
            {
                actions.Add("default:" + request.Target.Id);
                return ValueTask.FromResult(new RoutineRoleSwitchResult(true, request.Target.Name));
            },
            CaptureAppAudioRuleSnapshots = _ => (snapshots, RoutineApplicationRouting.CreateRoutineAppStartSnapshotSet(snapshots)),
            ApplyAppRoute = Apply,
        };
        var routine = new AudioRoutine
        {
            Id = "studio",
            TriggerKind = RoutineTriggerKind.SteamBigPicture,
            OutputDeviceId = "speakers",
            RestorePreviousAudioOnDeactivate = true,
            AppAudioRules = [new()
            {
                AppPath = app, Output = new() { Id = "headset" }, Input = new() { Id = "mic", Playback = false },
                RouteOnLaunch = true,
            }],
        };
        var result = await new RoutineExecutionService(operations, Logger.Instance).ExecuteAsync(
            routine, new(CaptureAudioRestoration: true, TrackLaunchRoutes: true), cancellationToken: token);
        Assert.True(result.Success);
        Assert.Equal(openAtActivation ? 3 : 1, actions.Count);
        var session = lifetime.Register(routine, null, new("", "", "", "", AudioRestoration: result.AudioRestoration),
            null, null, null, result.LaunchRoutes, token);
        Assert.Equal(RoutineProcessSnapshotCaptureOptions.None, lifetime.LaunchCaptureOptions);
        Task<int> Launch(RoutineProcessSnapshot? signal, long? sequence = null) =>
            lifetime.ApplyLaunchRoutesAsync(signal, sequence, processes, Devices, Apply, () => true, token);
        if (!openAtActivation) snapshots.Add(chat);
        await Launch(null, session.ActivationSequence);
        await Launch(chat);
        Assert.Equal(["default:speakers", "123:headset", "123:mic"], actions);
        int before = processes.CaptureAllCallCount;
        await Launch(new(8, @"C:\Other\Chat.exe", StartTimeUtcTicks: 125));
        Assert.Equal(before, processes.CaptureAllCallCount);
        RoutineProcessSnapshot restart = new(42, app, StartTimeUtcTicks: 222);
        snapshots[0] = restart;
        await Launch(chat);
        Assert.Equal(3, actions.Count);
        await Launch(restart);
        await Launch(restart);
        Assert.Equal(["default:speakers", "123:headset", "123:mic", "dispose:123:headset", "dispose:123:mic",
            "222:headset", "222:mic"], actions);
        await lifetime.DeactivateAsync(Assert.Single(lifetime.CaptureDeactivations(_ => true)), (_, _) => Task.CompletedTask);
        Assert.Equal(2, actions.Count(a => a.StartsWith("restore:222:", StringComparison.Ordinal)));
        Assert.Null(lifetime.LaunchCaptureOptions);
        snapshots[0] = new(54, app, StartTimeUtcTicks: 333);
        await Launch(snapshots[0]);
        Assert.DoesNotContain("333:mic", actions);
    }

    private sealed class RecordedRoute(string entry, List<string> actions) : IRoutineAudioChange
    {
        public void Restore(RoutineRestoreReport? report = null) => actions.Add("restore:" + entry);
        public void Dispose() => actions.Add("dispose:" + entry);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyOptedInAutomaticActivationCanWaitForAnAlreadyRunningSilentApp(bool track)
    {
        const string app = @"C:\Apps\Voice.exe";
        List<RoutineProcessSnapshot> all = [new(45, app, StartTimeUtcTicks: 77)];
        var operations = CreateOperations() with
        {
            GetActiveDevices = _ => [new() { Id = "headset" }],
            CaptureAppAudioRuleSnapshots = _ => (all, RoutineApplicationRouting.CreateRoutineAppStartSnapshotSet(all)),
            ApplyAppRoute = (_, _, _, _) => new(false, DeferredNoAudio: true),
        };
        var routine = new AudioRoutine
        {
            TriggerKind = RoutineTriggerKind.SteamBigPicture,
            AppAudioRules = [new() { AppPath = app, Output = new() { Id = "headset" }, RouteOnLaunch = true }],
        };
        var result = await new RoutineExecutionService(operations, Logger.Instance).ExecuteAsync(
            routine, new(TrackLaunchRoutes: track), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(track, result.Success);
        Assert.False(result.AudioChanged);
        if (track) Assert.True(Assert.Single(result.LaunchRoutes!).PendingOutput);
        else Assert.Null(result.LaunchRoutes);
    }

    [Fact]
    public void UnavailableAfterAWriteNeverSchedulesAnotherAttempt()
    {
        var owners = new RoutineRouteOwnership();
        bool written = false;
        var result = owners.Apply(42, true, "headset", true, () => true,
            () => written ? new() { AwaitingAudio = true } : new(true, false, null), _ => written = true);
        Assert.True(written);
        Assert.False(result.Success);
        Assert.False(result.DeferredNoAudio);
        result = owners.Apply(42, true, "headset", true, () => true,
            () => new() { AwaitingAudio = true }, _ => throw new InvalidOperationException());
        Assert.True(result.DeferredNoAudio);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FailedRouteWriteRetainsRestorationOnlyForVerifiedTarget(bool applied)
    {
        var owners = new RoutineRouteOwnership();
        string? actual = "previous";
        var result = owners.Apply(42, false, "headset", true, () => true,
            () => new(true, false, actual), id => { if (applied) actual = id; return false; });
        using var change = result.Change;
        Assert.False(result.Success);
        Assert.Equal(applied, change != null);
        change?.Restore();
        Assert.Equal("previous", actual);
    }

    [Fact]
    public void FailedReturnToAnOlderRouteKeepsTheVerifiedOwner()
    {
        var owners = new RoutineRouteOwnership();
        string? actual = null;
        bool accept = true;
        IRoutineAudioChange Route(string value) => owners.Apply(42, true, value, true, () => true,
            () => new(true, false, actual), id => { actual = id; return accept; }).Change!;
        using var older = Route("first");
        using var newer = Route("second");
        accept = false;
        var report = new RoutineRestoreReport();
        newer.Restore(report);
        Assert.Equal(1, report.Failed);
        Assert.Equal("first", actual);
        accept = true;
        older.Restore();
        Assert.Null(actual);
    }

    [Theory]
    [InlineData("headset")]
    [InlineData("speakers")]
    public void EndingNewestRuleResumesOnlyStillActiveRoutes(string newest)
    {
        var owners = new RoutineRouteOwnership();
        string? actual = null;
        List<string?> writes = [];
        IRoutineAudioChange Route(string target) =>
            owners.Apply(10, true, target, true, () => true, () => new(true, false, actual),
                id => { writes.Add(id); actual = id; return true; }).Change!;

        using var oldest = Route("headset");
        using var middle = Route("monitor");
        var latest = Route(newest);
        middle.Restore();
        Assert.Equal(newest, actual);
        writes.Clear();
        latest.Restore();
        latest.Dispose();
        Assert.Equal("headset", actual);
        Assert.Equal(newest == "headset" ? 0 : 1, writes.Count);
        oldest.Restore();
        Assert.Null(actual);
    }

    [Fact]
    public void ManualChangeBreaksTheEntireRouteChainEvenWhenAnOlderDeviceMatches()
    {
        var owners = new RoutineRouteOwnership();
        string? actual = null;
        IRoutineAudioChange Route(string target) =>
            owners.Apply(10, true, target, true, () => true, () => new(true, false, actual),
                id => { actual = id; return true; }).Change!;

        using var first = Route("headset");
        using var second = Route("speakers");
        actual = "headset";
        second.Restore();
        first.Restore();
        Assert.Equal("headset", actual);
    }

    [Theory]
    [InlineData("headset")]
    [InlineData("speakers")]
    public void EndingPrimaryRouteCannotClearNewerTemporaryRule(string target)
    {
        var owners = new RoutineRouteOwnership();
        string? actual = "headset";
        using var change = owners.Apply(10, true, target, true, () => true, () => new(true, false, actual),
            id => { actual = id; return true; }).Change!;
        Assert.True(owners.ReleasePrimary(10, true, "headset", new(true, false, actual), () => throw new InvalidOperationException()));
        Assert.Equal(target, actual);
        change.Restore();
        Assert.Null(actual);
    }

    [Fact]
    public void PrimaryReleaseClearsOnlyItsVerifiedPreference()
    {
        var owners = new RoutineRouteOwnership();
        int resets = 0;
        bool Release(ApplicationDevicePreference preference) =>
            owners.ReleasePrimary(10, false, "mic", preference, () => { resets++; return true; });
        Assert.False(Release(default));
        Assert.False(Release(new(true, true, null)));
        Assert.True(Release(new(true, false, "user")));
        Assert.Equal(0, resets);
        Assert.True(Release(new(true, false, "MIC")));
        Assert.Equal(1, resets);
    }

    [Fact]
    public void RuleRestorationHonorsIdentityOwnershipAndManualOverrides()
    {
        var owners = new RoutineRouteOwnership();
        bool running = true;
        string? actual = null;
        IRoutineAudioChange Route(string target)
        {
            var result = owners.Apply(10, true, target, true, () => running, () => new(true, false, actual),
                id => { actual = id; return true; });
            Assert.True(result.Success);
            return Assert.IsType<IRoutineAudioChange>(result.Change, exactMatch: false);
        }

        var original = Route("headset");
        var latest = Route("speakers");
        original.Restore();
        Assert.Equal("speakers", actual);
        latest.Restore();
        Assert.Null(actual);

        var changed = Route("headset");
        actual = "user";
        changed.Restore();
        Assert.Equal("user", actual);
        var manual = Route("headset");
        owners.Forget(10, true);
        manual.Restore();
        Assert.Equal("headset", actual);
        var exited = Route("speakers");
        running = false;
        exited.Restore();
        Assert.Equal("speakers", actual);
        Assert.False(owners.Apply(10, true, "other", true, () => true, () => new(true, true, null),
            _ => throw new InvalidOperationException()).Success);
    }

    private static RoutineExecutionOperations CreateOperations() => new(
        _ => [],
        (_, target) => target,
        (_, _, _, _, _) => Task.FromResult(default(BluetoothReconnectAttemptResult)),
        (_, _, _, _, _) => Task.CompletedTask,
        request => ValueTask.FromResult(new RoutineRoleSwitchResult(true, request.Target.Name)),
        request => ValueTask.FromResult(new ProcessAudioDeviceSwitchResult(ProcessAudioRoutingResult.Applied, request.Target.Name)),
        _ => new(true));
}
