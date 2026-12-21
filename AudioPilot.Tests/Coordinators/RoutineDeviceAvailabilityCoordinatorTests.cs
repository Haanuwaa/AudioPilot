using AudioPilot.Coordinators;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Coordinators;

public sealed class RoutineDeviceAvailabilityCoordinatorTests
{
    [Theory]
    [InlineData(DeviceAvailabilityTransition.Disconnected)]
    [InlineData(DeviceAvailabilityTransition.Connected)]
    [InlineData(DeviceAvailabilityTransition.Both)]
    public async Task SlowWakeReturnDoesNotSimulateAnUnplugAndReplug(DeviceAvailabilityTransition transition)
    {
        using var clock = new ManualTimeProvider();
        var coordinator = new RoutineDeviceAvailabilityCoordinator(Logger.Instance, clock);
        AudioRoutine[] routines = [Routine(transition), new()
        {
            MasterVolumePercent = 40,
            Triggers = [new() { Kind = RoutineTriggerKind.DeviceChange, DeviceChange = new(DeviceChangeScope.Output, transition) }]
        }];
        bool present = true;
        IReadOnlyList<CycleDevice> Read(bool playback) => present ? [new() { Id = "out", StableId = "stable" }] : [];
        coordinator.Observe(routines, Read, false);
        coordinator.BeginWake();
        present = false;
        clock.Advance(TimeSpan.FromSeconds(2));
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var first = coordinator.ObserveChangesAsync(routines, Read, pending.Token).AsTask();
        Assert.False(first.IsCompleted);
        clock.Advance(TimeSpan.FromSeconds(2));
        present = true;
        pending.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.Empty(await coordinator.ObserveChangesAsync(routines, Read, TestContext.Current.CancellationToken));
        Assert.False(clock.HasActiveTimer);
        // Once the inventory has returned, a real unplug in the same second is immediate.
        present = false;
        var unplug = coordinator.ObserveChangesAsync(routines, Read, TestContext.Current.CancellationToken);
        Assert.True(unplug.IsCompletedSuccessfully);
        Assert.Equal(transition == DeviceAvailabilityTransition.Connected ? 0 : 2, (await unplug).Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WakeChecksMissingDevicesOnceMoreWithoutNeedingANotification(bool returned)
    {
        using var clock = new ManualTimeProvider();
        var coordinator = new RoutineDeviceAvailabilityCoordinator(Logger.Instance, clock);
        AudioRoutine[] routines = [Routine(DeviceAvailabilityTransition.Disconnected)];
        int reads = 0;
        IReadOnlyList<CycleDevice> Read(bool playback) =>
            ++reads == 1 || (reads == 3 && returned) ? [new() { Id = "out" }] : [];
        coordinator.Observe(routines, Read, false);
        coordinator.BeginWake();
        clock.Advance(TimeSpan.FromSeconds(2));
        var check = coordinator.ObserveChangesAsync(routines, Read, TestContext.Current.CancellationToken);
        clock.Advance(TimeSpan.FromMilliseconds(2999));
        Assert.False(check.IsCompleted);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(returned ? 0 : 1, (await check).Count);
        Assert.Equal(3, reads);
        Assert.False(clock.HasActiveTimer);
    }

    [Fact]
    public void SpecificDeviceAndUnfilteredNotificationsKeepFastTiming()
    {
        var coordinator = new RoutineDeviceAvailabilityCoordinator(Logger.Instance);
        AudioRoutine unfiltered = new()
        {
            MasterVolumePercent = 30,
            Triggers = [new() { Kind = RoutineTriggerKind.DeviceChange,
                DeviceChange = new(DeviceChangeScope.Any, DeviceAvailabilityTransition.Both) }]
        };
        coordinator.Observe([unfiltered, Routine(DeviceAvailabilityTransition.Both)], _ => [], false);
        Assert.False(coordinator.HasInventoryFilters);
    }

    [Fact]
    public async Task LaterNotificationsKeepTheWakeDeadlineAndIncompleteScansDoNotProveLoss()
    {
        using var clock = new ManualTimeProvider();
        var coordinator = new RoutineDeviceAvailabilityCoordinator(Logger.Instance, clock);
        AudioRoutine[] routines = [Routine(DeviceAvailabilityTransition.Both), new()
        {
            MasterVolumePercent = 40,
            Triggers = [new() { Kind = RoutineTriggerKind.DeviceChange,
                DeviceChange = new(DeviceChangeScope.Input, DeviceAvailabilityTransition.Disconnected) }]
        }];
        coordinator.Observe(routines, playback => [new() { Id = playback ? "out" : "mic" }], false);
        coordinator.BeginWake();
        clock.Advance(TimeSpan.FromSeconds(2));
        using var first = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var interrupted = coordinator.ObserveChangesAsync(routines, _ => [], first.Token).AsTask();
        clock.Advance(TimeSpan.FromMilliseconds(2750));
        first.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => interrupted);

        var check = coordinator.ObserveChangesAsync(routines, playback => playback ? new AudioDeviceInventory([], false) : [],
            TestContext.Current.CancellationToken);
        Assert.False(check.IsCompleted);
        clock.Advance(TimeSpan.FromMilliseconds(250));
        var loss = Assert.Single(await check);
        Assert.Equal(DeviceChangeScope.Input, loss.RuntimeTrigger.DeviceChange!.Scope);
        coordinator.Complete(loss);
        Assert.False(clock.HasActiveTimer);
        Assert.Empty(await coordinator.ObserveChangesAsync(routines, playback => playback ? [new() { Id = "out" }] : [],
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task WakeDoesNotHoldANewConnectionWithAStableIdMatch()
    {
        using var clock = new ManualTimeProvider();
        var coordinator = new RoutineDeviceAvailabilityCoordinator(Logger.Instance, clock);
        AudioRoutine[] routines = [Routine(DeviceAvailabilityTransition.Both)];
        coordinator.Observe(routines, _ => [], false);
        coordinator.BeginWake();
        clock.Advance(TimeSpan.FromSeconds(2));
        var result = coordinator.ObserveChangesAsync(routines, _ => [new() { Id = "replacement", StableId = "stable" }],
            TestContext.Current.CancellationToken);
        Assert.True(result.IsCompletedSuccessfully);
        Assert.Single(await result);
        Assert.False(clock.HasActiveTimer);
    }

    [Fact]
    public async Task SecondSuspendPreservesTheUnconfirmedChangeUntilTheNextWake()
    {
        using var clock = new ManualTimeProvider();
        var coordinator = new RoutineDeviceAvailabilityCoordinator(Logger.Instance, clock);
        AudioRoutine[] routines = [Routine(DeviceAvailabilityTransition.Disconnected)];
        coordinator.Observe(routines, _ => [new() { Id = "out" }], false);
        Assert.False(coordinator.BeginWake());
        clock.Advance(TimeSpan.FromSeconds(2));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var first = coordinator.ObserveChangesAsync(routines, _ => [], stop.Token).AsTask();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(coordinator.BeginWake());
        clock.Advance(TimeSpan.FromSeconds(2));
        var retry = coordinator.ObserveChangesAsync(routines, _ => [], TestContext.Current.CancellationToken);
        Assert.False(retry.IsCompleted);
        clock.Advance(TimeSpan.FromSeconds(3));
        Assert.Single(await retry);
        Assert.False(coordinator.BeginWake());
    }

    [Theory]
    [InlineData(DeviceAvailabilityTransition.Both)]
    [InlineData(DeviceAvailabilityTransition.Connected)]
    [InlineData(DeviceAvailabilityTransition.Disconnected)]
    public void NewMatchingChangeGetsItsOwnDelayEvenWhenTheInventoryReturnsToBaseline(DeviceAvailabilityTransition transition)
    {
        var coordinator = new RoutineDeviceAvailabilityCoordinator(Logger.Instance);
        var routine = new AudioRoutine
        {
            MasterVolumePercent = 40,
            TriggerDelaySeconds = 2,
            Triggers = [new() { Kind = RoutineTriggerKind.DeviceChange,
                DeviceChange = new(DeviceChangeScope.Output, transition) }]
        };
        IReadOnlyList<AudioRoutine> Observe(string id, bool evaluate = true) =>
            coordinator.Observe([routine], _ => [new() { Id = id }], evaluate);

        Assert.Empty(Observe("A", false));
        var first = Assert.Single(Observe("B"));
        Assert.True(coordinator.TryBeginDelayed([first]));
        Assert.Same(first, Assert.Single(Observe("B")));
        var second = Assert.Single(Observe("A"));
        Assert.NotSame(first, second);
        Assert.False(coordinator.IsPending(first));
        Assert.True(coordinator.TryBeginDelayed([second]));
        coordinator.Complete(first);
        Assert.True(coordinator.IsPending(second));
        coordinator.Complete(second);
        Assert.Empty(Observe("A"));
    }

    [Theory]
    [InlineData(DeviceAvailabilityTransition.Connected)]
    [InlineData(DeviceAvailabilityTransition.Both)]
    public void RapidPlugAndUnplugKeepsOnlyTheApplicableEvent(DeviceAvailabilityTransition transition)
    {
        var coordinator = new RoutineDeviceAvailabilityCoordinator(Logger.Instance);
        var routine = new AudioRoutine
        {
            MasterVolumePercent = 40,
            TriggerDelaySeconds = 2,
            Triggers = [new() { Kind = RoutineTriggerKind.DeviceChange,
                DeviceChange = new(DeviceChangeScope.Input, transition) }]
        };
        coordinator.Observe([routine], _ => [], false);
        var first = Assert.Single(coordinator.Observe([routine], _ => [new() { Id = "mic" }], true));
        Assert.True(coordinator.TryBeginDelayed([first]));
        var unplug = coordinator.Observe([routine], _ => [], true);
        Assert.False(coordinator.IsPending(first));
        if (transition == DeviceAvailabilityTransition.Both)
            Assert.NotSame(first, Assert.Single(unplug));
        else
            Assert.Empty(unplug);
    }

    [Fact]
    public void SecondConnectionLeavingDoesNotDiscardTheFirstConnection()
    {
        var coordinator = new RoutineDeviceAvailabilityCoordinator(Logger.Instance);
        var routine = new AudioRoutine
        {
            MasterVolumePercent = 40,
            TriggerDelaySeconds = 2,
            Triggers = [new() { Kind = RoutineTriggerKind.DeviceChange,
                DeviceChange = new(DeviceChangeScope.Output, DeviceAvailabilityTransition.Connected) }]
        };
        coordinator.Observe([routine], _ => [], false);
        var first = Assert.Single(coordinator.Observe([routine], _ => [new() { Id = "A" }], true));
        Assert.True(coordinator.TryBeginDelayed([first]));
        var second = Assert.Single(coordinator.Observe([routine], _ => [new() { Id = "A" }, new() { Id = "B" }], true));
        coordinator.Complete(first);
        Assert.Same(second, Assert.Single(coordinator.Observe([routine], _ => [new() { Id = "A" }], true)));
        Assert.Empty(coordinator.Observe([routine], _ => [], true));
    }

    [Fact]
    public void DelayedConnectionSurvivesUnrelatedRemovalButCannotConsumeALaterReconnection()
    {
        var coordinator = new RoutineDeviceAvailabilityCoordinator(Logger.Instance);
        var routine = new AudioRoutine
        {
            MasterVolumePercent = 40,
            TriggerDelaySeconds = 2,
            Triggers = [new() { Kind = RoutineTriggerKind.DeviceChange,
                DeviceChange = new(DeviceChangeScope.Output, DeviceAvailabilityTransition.Connected) }]
        };
        coordinator.Observe([routine], _ => [new() { Id = "A" }], false);
        var first = Assert.Single(coordinator.Observe([routine], _ => [new() { Id = "A" }, new() { Id = "B" }], true));
        Assert.True(coordinator.TryBeginDelayed([first]));
        Assert.Same(first, Assert.Single(coordinator.Observe([routine], _ => [new() { Id = "B" }], true)));
        Assert.Empty(coordinator.Observe([routine], _ => [], true));
        var reconnected = Assert.Single(coordinator.Observe([routine], _ => [new() { Id = "B" }], true));
        Assert.False(coordinator.IsPending(first));
        coordinator.Complete(first);
        Assert.True(coordinator.IsPending(reconnected));
    }

    [Theory]
    [InlineData(DeviceChangeScope.Output, true)]
    [InlineData(DeviceChangeScope.Input, false)]
    public void FilteredChangesRequireCompleteInventoriesAndIgnoreOtherDirections(DeviceChangeScope scope, bool output)
    {
        var coordinator = new RoutineDeviceAvailabilityCoordinator(Logger.Instance);
        var routine = new AudioRoutine
        {
            MasterVolumePercent = 40,
            Triggers = [.. new[] { DeviceAvailabilityTransition.Both, DeviceAvailabilityTransition.Connected,
                DeviceAvailabilityTransition.Disconnected }.Select(t => new RoutineTrigger
                { Kind = RoutineTriggerKind.DeviceChange, DeviceChange = new(scope, t) })]
        };
        IReadOnlyList<AudioRoutine> Observe(IReadOnlyList<CycleDevice> devices, bool evaluate = true) =>
            coordinator.Observe([routine], playback => { Assert.Equal(output, playback); return devices; }, evaluate);
        Assert.Empty(Observe([new() { Id = "A" }], false));
        Assert.Empty(Observe(new AudioDeviceInventory([], false)));
        Assert.Empty(Observe([new() { Id = "" }]));
        Assert.Empty(Observe([new() { Id = "a", Name = "Renamed" }, new() { Id = "A" }]));
        var swapped = Observe([new() { Id = "B" }]);
        Assert.Equal(3, swapped.Count);
        foreach (var match in swapped) coordinator.Complete(match);
        Assert.Empty(Observe([new() { Id = "B" }]));
        var removed = Observe([]);
        Assert.Equal(2, removed.Count);
        Assert.DoesNotContain(removed, r => r.RuntimeTrigger.DeviceChange!.Transition == DeviceAvailabilityTransition.Connected);
        foreach (var match in removed) coordinator.Complete(match);
        var added = Observe([new() { Id = "C" }, new() { Id = "D" }]);
        Assert.Equal(2, added.Count);
        Assert.DoesNotContain(added, r => r.RuntimeTrigger.DeviceChange!.Transition == DeviceAvailabilityTransition.Disconnected);
    }

    [Fact]
    public void EitherDirectionEstablishesIndependentBaselinesAndCoalescesSimultaneousChanges()
    {
        var coordinator = new RoutineDeviceAvailabilityCoordinator(Logger.Instance);
        var routine = new AudioRoutine
        {
            MasterVolumePercent = 40,
            Triggers = [new() { Kind = RoutineTriggerKind.DeviceChange,
                DeviceChange = new(DeviceChangeScope.Any, DeviceAvailabilityTransition.Connected) }]
        };
        Assert.Empty(coordinator.Observe([routine], playback => playback ? [] : new AudioDeviceInventory([], false), false));
        Assert.Empty(coordinator.Observe([routine], playback => playback ? [] : [new() { Id = "mic" }], true));
        var match = Assert.Single(coordinator.Observe([routine], playback => [new() { Id = playback ? "out" : "in" }], true));
        coordinator.Complete(match);
        Assert.Empty(coordinator.Observe([routine], _ => [], true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PartialInventory_KeepsUncertainTransitionsPendingAndPreservesTheHealthyDirection(bool incompletePlayback)
    {
        var coordinator = new RoutineDeviceAvailabilityCoordinator(Logger.Instance);
        var routine = new AudioRoutine
        {
            Id = "inventory",
            MasterVolumePercent = 40,
            Triggers = [new() { Id = "out", Kind = RoutineTriggerKind.DeviceAvailability, Device = new() { Id = "out", Playback = true }, DeviceTransition = DeviceAvailabilityTransition.Both },
                new() { Id = "in", Kind = RoutineTriggerKind.DeviceAvailability, Device = new() { Id = "in", Playback = false }, DeviceTransition = DeviceAvailabilityTransition.Both }],
        };
        coordinator.Observe([routine], playback => [new() { Id = playback ? "out" : "in" }], false);
        IReadOnlyList<CycleDevice> Partial(bool playback) => playback == incompletePlayback ? new AudioDeviceInventory([], false) : [];

        AudioRoutine healthy = Assert.Single(coordinator.Observe([routine], Partial, true));
        Assert.Equal(!incompletePlayback, healthy.TriggerDevice!.Playback);
        coordinator.Complete(healthy);
        AudioRoutine recovered = Assert.Single(coordinator.Observe([routine], _ => [], true));
        Assert.Equal(incompletePlayback, recovered.TriggerDevice!.Playback);
        Assert.Empty(coordinator.Observe([routine], Partial, true));
        Assert.Same(recovered, Assert.Single(coordinator.Observe([routine], _ => [], true)));
        coordinator.Complete(recovered);
        Assert.Empty(coordinator.Observe([routine], _ => [], true));
    }

    [Theory]
    [InlineData(DeviceAvailabilityTransition.Connected, 1, 0)]
    [InlineData(DeviceAvailabilityTransition.Disconnected, 0, 1)]
    [InlineData(DeviceAvailabilityTransition.Both, 1, 1)]
    public void Availability_UsesTransitionsAndIgnoresRepeatedSnapshots(DeviceAvailabilityTransition transition, int connected, int disconnected)
    {
        var coordinator = new RoutineDeviceAvailabilityCoordinator(Logger.Instance);
        var routine = Routine(transition);
        IReadOnlyList<CycleDevice> devices = [];
        IReadOnlyList<CycleDevice> Read(bool playback) { Assert.True(playback); return devices; }
        Assert.Empty(coordinator.Observe([routine], Read, false));
        devices = [new() { Id = "new-id", StableId = "stable", Name = "renamed" }];
        var connection = coordinator.Observe([routine], Read, true);
        Assert.Equal(connected, connection.Count);
        foreach (var trigger in connection) coordinator.Complete(trigger);
        Assert.Empty(coordinator.Observe([routine], Read, true));
        devices = [];
        var disconnection = coordinator.Observe([routine], Read, true);
        Assert.Equal(disconnected, disconnection.Count);
        foreach (var trigger in disconnection) coordinator.Complete(trigger);
        Assert.Empty(coordinator.Observe([routine], Read, true));
    }

    [Fact]
    public void Baselines_DoNotInventConnectionsOnStartupEditsOrFailedSnapshots()
    {
        var coordinator = new RoutineDeviceAvailabilityCoordinator(Logger.Instance);
        var routine = Routine(DeviceAvailabilityTransition.Both);
        CycleDevice[] present = [new() { Id = "out", StableId = "stable", Name = "Speaker" }];
        Assert.Empty(coordinator.Observe([routine], _ => present, false));
        Assert.Empty(coordinator.Observe([routine], _ => throw new InvalidOperationException("Unavailable snapshot"), true));
        Assert.Empty(coordinator.Observe([routine], _ => present, true));
        routine.TriggerDevice = new() { Id = "other", Playback = false };
        Assert.Empty(coordinator.Observe([routine], _ => [], false));
        Assert.Single(coordinator.Observe([routine], playback => playback ? [] : [new() { Id = "other" }], true));
        coordinator.Observe([], _ => throw new InvalidOperationException("No watched devices"), false);
        Assert.Empty(coordinator.Observe([routine], _ => present, true));
    }

    [Fact]
    public void Identity_DoesNotMatchNamesOrAmbiguousStableIds()
    {
        var reference = new RoutineDeviceReference { Id = "original", Name = "Same name", StableId = "stable" };
        Assert.False(reference.GetAvailability([new() { Id = "other", Name = "Same name" }]));
        Assert.Null(reference.GetAvailability([new() { Id = "a", StableId = "stable" }, new() { Id = "b", StableId = "stable" }]));
        Assert.True(reference.GetAvailability([new() { Id = "original" }, new() { Id = "b", StableId = "stable" }]));
    }

    [Fact]
    public void Triggers_KeepIndependentPendingTransitions()
    {
        var coordinator = new RoutineDeviceAvailabilityCoordinator(Logger.Instance);
        var routine = Routine(DeviceAvailabilityTransition.Connected);
        routine.Triggers = [.. routine.Triggers, new() { Id = "mic", Kind = RoutineTriggerKind.DeviceAvailability,
            Device = new() { Id = "mic", Playback = false } }];
        coordinator.Observe([routine], _ => [], false);
        int reads = 0;
        var result = coordinator.Observe([routine], playback => { reads++; return [new() { Id = playback ? "out" : "mic" }]; }, true);
        Assert.Equal(2, result.Count);
        Assert.Equal(2, reads);
        foreach (var trigger in result) coordinator.Complete(trigger);
        Assert.Empty(coordinator.Observe([routine], playback => [new() { Id = playback ? "out" : "mic" }], true));
    }

    [Fact]
    public void InterruptedExecution_RemainsPendingUntilCompleted_WithoutClearingANewerTransition()
    {
        var coordinator = new RoutineDeviceAvailabilityCoordinator(Logger.Instance);
        var routine = Routine(DeviceAvailabilityTransition.Both);
        coordinator.Observe([routine], _ => [], false);
        var connected = Assert.Single(coordinator.Observe([routine], _ => [new() { Id = "out" }], true));
        Assert.Same(connected, Assert.Single(coordinator.Observe([routine], _ => [new() { Id = "out" }], true)));
        var disconnected = Assert.Single(coordinator.Observe([routine], _ => [], true));
        coordinator.Complete(connected);
        Assert.Same(disconnected, Assert.Single(coordinator.Observe([routine], _ => [], true)));
        coordinator.Complete(disconnected);
        Assert.Empty(coordinator.Observe([routine], _ => [], true));
    }

    [Fact]
    public void OlderConfiguration_CannotRevertAnEditOrRunItsPendingActions()
    {
        var coordinator = new RoutineDeviceAvailabilityCoordinator(Logger.Instance);
        var old = Routine(DeviceAvailabilityTransition.Connected);
        coordinator.Observe([old], _ => [], false);
        var pending = Assert.Single(coordinator.Observe([old], _ => [new() { Id = "out" }], true));
        var edited = old.Clone();
        edited.MasterVolumePercent = 60;
        coordinator.Observe([edited], _ => [new() { Id = "out" }], false);
        Assert.False(coordinator.IsCurrentConfiguration(pending));
        Assert.Empty(coordinator.Observe([old], _ => [], true));
        Assert.Empty(coordinator.Observe([edited], _ => [new() { Id = "out" }], true));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DirectionFailure_DoesNotBlockHealthyTransitionsOrInventRecoveryEvents(bool failingPlayback)
    {
        var coordinator = new RoutineDeviceAvailabilityCoordinator(Logger.Instance);
        var routine = Routine(DeviceAvailabilityTransition.Connected);
        routine.Triggers = [.. routine.Triggers, new() { Id = "input", Kind = RoutineTriggerKind.DeviceAvailability, Device = new() { Id = "mic", Playback = false } }];
        coordinator.Observe([routine], _ => [], false);
        var healthy = Assert.Single(coordinator.Observe([routine], direction => direction == failingPlayback ? throw new IOException("Unavailable inventory")
            : [new() { Id = direction ? "out" : "mic" }], true));
        Assert.Equal(!failingPlayback, healthy.TriggerDevice!.Playback);
        coordinator.Complete(healthy);
        var recovered = Assert.Single(coordinator.Observe([routine], direction => [new() { Id = direction ? "out" : "mic" }], true));
        Assert.Equal(failingPlayback, recovered.TriggerDevice!.Playback);
    }

    [Fact]
    public async Task BlockedDiscovery_DoesNotHoldStateLockOrPublishAnObsoleteConfiguration()
    {
        var coordinator = new RoutineDeviceAvailabilityCoordinator(Logger.Instance);
        var routine = Routine(DeviceAvailabilityTransition.Connected);
        coordinator.Observe([routine], _ => [], false);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observation = Task.Run(() => coordinator.Observe([routine], _ =>
        {
            entered.TrySetResult();
            release.Task.GetAwaiter().GetResult();
            return [new() { Id = "out" }];
        }, true), TestContext.Current.CancellationToken);
        await entered.Task.WaitAsync(TestContext.Current.CancellationToken);
        var removed = Task.Run(() => coordinator.Observe([], _ => [], false), TestContext.Current.CancellationToken);
        bool removalCompleted = false;
        try { await removed.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken); removalCompleted = true; }
        finally { release.TrySetResult(); }
        Assert.Empty(await observation);
        Assert.True(removalCompleted);
    }

    [Fact]
    public async Task OlderDiscovery_CannotUndoANewerSnapshot()
    {
        var coordinator = new RoutineDeviceAvailabilityCoordinator(Logger.Instance);
        var routine = Routine(DeviceAvailabilityTransition.Both);
        coordinator.Observe([routine], _ => [], false);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var older = Task.Run(() => coordinator.Observe([routine], _ =>
        {
            entered.TrySetResult(); release.Task.GetAwaiter().GetResult(); return [];
        }, true), TestContext.Current.CancellationToken);
        await entered.Task.WaitAsync(TestContext.Current.CancellationToken);
        try { foreach (var pending in coordinator.Observe([routine], _ => [new() { Id = "out" }], true)) coordinator.Complete(pending); }
        finally { release.TrySetResult(); }
        Assert.Empty(await older);
        Assert.Empty(coordinator.Observe([routine], _ => [new() { Id = "out" }], true));
    }

    [Fact]
    public void TryBeginDelayed_PreventsDuplicateDispatchAndClearPendingResetsState()
    {
        var coordinator = new RoutineDeviceAvailabilityCoordinator(Logger.Instance);
        var routine = Routine(DeviceAvailabilityTransition.Connected);
        coordinator.Observe([routine], _ => [], false);

        AudioRoutine first = Assert.Single(coordinator.Observe([routine], _ => [new() { Id = "out" }], true));
        Assert.True(coordinator.TryBeginDelayed([first]));

        // A second hotplug event while the delayed run is still sleeping returns the same pending instance;
        // TryBeginDelayed must return false so the running delay is not cancelled and self-cleared.
        AudioRoutine repeated = Assert.Single(coordinator.Observe([routine], _ => [new() { Id = "out" }], true));
        Assert.Same(first, repeated);
        Assert.False(coordinator.TryBeginDelayed([repeated]));
        Assert.True(coordinator.IsPending(first));

        coordinator.ClearPending();
        Assert.False(coordinator.IsPending(first));
        Assert.Empty(coordinator.Observe([routine], _ => [new() { Id = "out" }], true));
    }

    [Fact]
    public void DelayedTriggersShareOneRunAndReleaseEventsThatJoinedDuringTheDelay()
    {
        var coordinator = new RoutineDeviceAvailabilityCoordinator(Logger.Instance);
        AudioRoutine multi = new()
        {
            Id = "multi",
            Name = "Headset",
            MasterVolumePercent = 30,
            TriggerDelaySeconds = 5,
            Triggers =
            [
                new() { Id = "t1", Kind = RoutineTriggerKind.DeviceAvailability, DeviceTransition = DeviceAvailabilityTransition.Connected, Device = new() { Id = "out", Playback = true, Name = "Out" } },
                new() { Id = "t2", Kind = RoutineTriggerKind.DeviceAvailability, DeviceTransition = DeviceAvailabilityTransition.Connected, Device = new() { Id = "in", Playback = false, Name = "In" } },
            ],
        };

        coordinator.Observe([multi], _ => [], false);
        IReadOnlyList<AudioRoutine> firstWave = coordinator.Observe([multi], playback => playback ? [new() { Id = "out" }] : [], true);
        AudioRoutine pendingTrigger = Assert.Single(firstWave);
        Assert.True(coordinator.TryBeginDelayed(firstWave));

        // Trigger #2 fires while Trigger #1 is sleeping -> TryBeginDelayed must return false so Work #1 isn't self-cancelled.
        IReadOnlyList<AudioRoutine> secondWave = coordinator.Observe([multi], playback => playback ? [new() { Id = "out" }] : [new() { Id = "in" }], true);
        Assert.Equal(2, secondWave.Count);
        Assert.False(coordinator.TryBeginDelayed(secondWave));

        // The second device still qualifies even after the first one leaves.
        Assert.Single(coordinator.Observe([multi], playback => playback ? [] : [new() { Id = "in" }], true));
        Assert.True(coordinator.IsPending(pendingTrigger));
        coordinator.Complete(pendingTrigger);
        Assert.All(secondWave, trigger => Assert.False(coordinator.IsPending(trigger)));
        var next = coordinator.Observe([multi], playback => [new() { Id = playback ? "out" : "in" }], true);
        Assert.Single(next);
        Assert.True(coordinator.TryBeginDelayed(next));
    }

    [Fact]
    public void Complete_IdentityAwareDelayedCompletion_PreservesNewerPendingTriggerForSameRoutine()
    {
        var coordinator = new RoutineDeviceAvailabilityCoordinator(Logger.Instance);
        AudioRoutine multi = new()
        {
            Id = "multi-supersede",
            Name = "Headset",
            MasterVolumePercent = 30,
            TriggerDelaySeconds = 5,
            Triggers =
            [
                new() { Id = "t1", Kind = RoutineTriggerKind.DeviceAvailability, DeviceTransition = DeviceAvailabilityTransition.Connected, Device = new() { Id = "out", Playback = true, Name = "Out" } },
                new() { Id = "t2", Kind = RoutineTriggerKind.DeviceAvailability, DeviceTransition = DeviceAvailabilityTransition.Connected, Device = new() { Id = "in", Playback = false, Name = "In" } },
            ],
        };

        coordinator.Observe([multi], _ => [], false);
        IReadOnlyList<AudioRoutine> firstWave = coordinator.Observe([multi], playback => playback ? [new() { Id = "out" }] : [], true);
        AudioRoutine firstTrigger = Assert.Single(firstWave);
        Assert.True(coordinator.TryBeginDelayed(firstWave));

        IReadOnlyList<AudioRoutine> secondWave = coordinator.Observe([multi], playback => playback ? [new() { Id = "out" }] : [new() { Id = "in" }], true);
        AudioRoutine newerTrigger = Assert.Single(secondWave, trigger => !ReferenceEquals(trigger, firstTrigger));

        foreach (AudioRoutine completed in firstWave)
        {
            coordinator.Complete(completed);
        }

        Assert.False(coordinator.IsPending(firstTrigger));
        Assert.True(coordinator.IsPending(newerTrigger));
        Assert.Same(newerTrigger, Assert.Single(coordinator.Observe([multi], playback => playback ? [new() { Id = "out" }] : [new() { Id = "in" }], true)));
    }

    private static AudioRoutine Routine(DeviceAvailabilityTransition transition) => new()
    {
        Id = "routine",
        Name = "Desk",
        MasterVolumePercent = 30,
        TriggerKind = RoutineTriggerKind.DeviceAvailability,
        DeviceTransition = transition,
        TriggerDevice = new() { Id = "out", StableId = "stable", Name = "Speaker" },
    };
}
