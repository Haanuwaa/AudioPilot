using AudioPilot.Coordinators;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.Tests.TestDoubles;
using NAudio.CoreAudioApi;

namespace AudioPilot.Tests.Services.Routines;

[Collection("RoutineRoleOwnership")]
public sealed class RoutineDefaultTransitionTests
{
    private static AudioRoutine Create(bool playback, params DeviceAvailabilityTransition[] transitions) => new()
    {
        Id = "headphones",
        OutputVolumePercent = 40,
        Triggers = [.. transitions.Select(transition => new RoutineTrigger
        {
            Kind = RoutineTriggerKind.DeviceAvailability,
            Device = new() { Id = "watch", Playback = playback },
            DeviceTransition = transition,
        })],
    };

    [Theory]
    [InlineData(DeviceAvailabilityTransition.BecomesDefault, true, false, true)]
    [InlineData(DeviceAvailabilityTransition.StopsBeingDefault, false, false, false)]
    [InlineData(DeviceAvailabilityTransition.BecomesCommunicationsDefault, false, true, true)]
    [InlineData(DeviceAvailabilityTransition.StopsBeingCommunicationsDefault, true, true, false)]
    public void ObservesKnownTransitionsOnlyAndInvalidatesDelayedOccurrences(
        DeviceAvailabilityTransition transition, bool playback, bool communications, bool entering)
    {
        var routine = Create(playback, transition);
        var observer = RoutineDefaultObserver.Create([.. routine.ExpandAutomaticTriggers()], TimeProvider.System, _ => Role.Console)!;
        var availability = new RoutineDeviceAvailabilityCoordinator(Logger.Instance);
        Assert.Empty(availability.Observe([routine], _ => throw new InvalidOperationException("No availability needed."), false));
        Assert.True(observer.Watches(playback, communications ? Role.Communications : Role.Console));
        Assert.False(observer.Watches(!playback, Role.Console));
        Assert.False(observer.RolesChanged(Role.Console, Role.Console));
        Assert.Equal(!communications, observer.RolesChanged(Role.Multimedia, Role.Multimedia));
        RoutineDefaultObserver.Reading[] Read(string? id) => observer.Read((output, comms) =>
        {
            Assert.Equal(playback, output);
            Assert.Equal(communications, comms);
            return id;
        }, _ => throw new InvalidOperationException("No inventory needed."));
        var initial = Read(entering ? "other" : "watch");
        var final = Read(entering ? "WATCH" : "other");
        Assert.Empty(observer.Observe(Read(null)));
        Assert.Empty(observer.Observe(initial));
        Assert.Empty(observer.Observe(Read(null)));
        AudioRoutine first = Assert.Single(observer.Observe(final));
        Assert.Empty(observer.Observe(final));
        Assert.True(observer.IsCurrent(first, final));
        Assert.False(observer.IsCurrent(first, Read(null)));
        Assert.False(observer.IsCurrent(first, initial));
        Assert.Empty(observer.Observe(initial));
        AudioRoutine second = Assert.Single(observer.Observe(final));
        Assert.False(observer.IsCurrent(first, final));
        Assert.True(observer.IsCurrent(second, final));
        observer.Reset();
        Assert.False(observer.IsCurrent(second, final));
        Assert.Empty(observer.Observe(final));
    }

    [Theory]
    [InlineData(true, Role.Console, Role.Multimedia, false)]
    [InlineData(false, Role.Multimedia, Role.Console, false)]
    [InlineData(true, Role.Console, Role.Communications, false)]
    [InlineData(true, Role.Console, Role.Multimedia, true)]
    public void Restore_RecognizesOnlyLinkedDefaultWrites(bool playback, Role first, Role watched, bool manual)
    {
        var routine = Create(playback, watched == Role.Communications
            ? DeviceAvailabilityTransition.BecomesCommunicationsDefault : DeviceAvailabilityTransition.BecomesDefault);
        var observer = RoutineDefaultObserver.Create([.. routine.ExpandAutomaticTriggers()], TimeProvider.System, _ => watched)!;
        var current = new Dictionary<Role, string> { [first] = "watch", [watched] = "watch" };
        AudioRoutine[] Observe() => observer.Observe(observer.Read((_, _) => current[watched], _ => []));
        Action<DataFlow, Role, string?>? notify = null;
        int writes = 0;
        void AssignBoth()
        {
            current[first] = current[watched] = "watch";
            notify?.Invoke(playback ? DataFlow.Render : DataFlow.Capture, watched, "watch");
        }
        using var restoration = new RoutineRoleRestoration(playback, "target", [first, watched],
            role => current[role], (id, role) =>
            {
                writes++;
                AssignBoth();
            }, callback => notify += callback, callback => notify -= callback, Logger.Instance,
            beforeApply: _ => { if (manual) AssignBoth(); },
            roleRestored: (output, role, id) => observer.MarkWrite(output, role, id));
        current[first] = current[watched] = "target";
        restoration.Claim();
        Assert.Empty(Observe());
        var report = new RoutineRestoreReport();
        restoration.Restore(report);
        Assert.Equal(manual ? 0 : 1, writes);
        bool linked = !manual && watched != Role.Communications;
        Assert.Equal(linked ? 0 : 1, Observe().Length);
        Assert.Equal(linked ? 0 : manual ? 2 : 1, report.Changed);
        Assert.Equal(0, report.Failed);
        current[watched] = "other";
        Assert.Empty(Observe());
        current[watched] = "watch";
        Assert.Single(Observe());
    }

    [Fact]
    public void DuplicateRolesAndReplacedEndpointsShareOneInventoryAndOneDispatch()
    {
        var routine = Create(true, DeviceAvailabilityTransition.BecomesDefault, DeviceAvailabilityTransition.BecomesCommunicationsDefault);
        routine.Triggers = [.. routine.Triggers.Select(t => t with { Device = t.Device! with { StableId = "stable" } })];
        var observer = RoutineDefaultObserver.Create([.. routine.ExpandAutomaticTriggers()], TimeProvider.System, _ => Role.Multimedia)!;
        int inventories = 0;
        var replacement = new CycleDevice { Id = "new", StableId = "stable" };
        AudioRoutine[] Observe(string current, IReadOnlyList<CycleDevice> devices) =>
            observer.Observe(observer.Read((_, _) => current, _ => { inventories++; return devices; }));
        Assert.Empty(Observe("different", [replacement]));
        Assert.Empty(Observe("new", new AudioDeviceInventory([], false)));
        Assert.Empty(Observe("new", [replacement, new() { Id = "duplicate", StableId = "stable" }]));
        Assert.Single(Observe("new", [replacement]));
        Assert.Equal(4, inventories);
    }

    [Fact]
    public void DelayedMultiRoleOccurrenceSurvivesWhileAnyOriginalTransitionStillMatches()
    {
        var routine = Create(true, DeviceAvailabilityTransition.BecomesDefault, DeviceAvailabilityTransition.BecomesCommunicationsDefault);
        var observer = RoutineDefaultObserver.Create([.. routine.ExpandAutomaticTriggers()], TimeProvider.System, _ => Role.Multimedia)!;
        RoutineDefaultObserver.Reading[] Read(string? regular, string? communications, AudioRoutine? recheck = null) =>
            observer.Read((_, comms) => comms ? communications : regular, _ => [], recheck);

        Assert.Empty(observer.Observe(Read("other", "other")));
        var both = Assert.Single(observer.Observe(Read("watch", "watch")));
        Assert.True(observer.IsCurrent(both, Read("other", "watch", both)));
        Assert.True(observer.IsCurrent(both, Read("watch", "other", both)));
        Assert.False(observer.IsCurrent(both, Read("other", null, both)));
        Assert.Empty(observer.Observe(Read("other", "watch")));
        Assert.True(observer.IsCurrent(both, Read("other", "watch", both)));

        // A later change to the ordinary role is a separate occurrence.
        var later = Assert.Single(observer.Observe(Read("watch", "watch")));
        Assert.False(observer.IsCurrent(later, Read("other", "watch", later)));
        Assert.Empty(observer.Observe(Read("watch", "other")));
        Assert.False(observer.IsCurrent(both, Read("watch", "other", both)));
        Assert.True(observer.IsCurrent(later, Read("watch", "other", later)));
    }

    [Fact]
    public void SuppressesMatchingRoutineWritesOnlyUntilObservedOrExpired()
    {
        using var clock = new Helpers.ManualTimeProvider();
        var routine = Create(false, DeviceAvailabilityTransition.BecomesDefault, DeviceAvailabilityTransition.StopsBeingDefault);
        var observer = RoutineDefaultObserver.Create([.. routine.ExpandAutomaticTriggers()], clock, _ => Role.Console)!;
        AudioRoutine[] Observe(string id) => observer.Observe(observer.Read((_, _) => id, _ => []));
        Assert.Empty(Observe("other"));
        observer.MarkWrite(false, Role.Console, "watch", pending: true);
        observer.FinishWrite(false, Role.Console, "watch", true);
        Assert.Empty(Observe("watch"));
        Assert.Single(Observe("other"));
        Assert.Single(Observe("watch"));
        observer.MarkWrite(false, Role.Console, "other");
        Assert.Single(Observe("manual"));
        observer.MarkWrite(false, Role.Console, "watch", pending: true);
        observer.FinishWrite(false, Role.Console, "watch", false);
        Assert.Single(Observe("watch"));
        observer.MarkWrite(false, Role.Console, "other");
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Single(Observe("other"));
    }

    [Theory]
    [InlineData(true, 329)]
    [InlineData(false, 328)]
    public async Task DefaultChecksIgnoreTheBriefUsbProfileButKeepTheLongerBluetoothTransition(bool playback, int transientMs)
    {
        using var clock = new Helpers.ManualTimeProvider();
        string current = "watch";
        List<AudioRoutine> runs = [];
        var routine = Create(playback, DeviceAvailabilityTransition.BecomesDefault, DeviceAvailabilityTransition.StopsBeingDefault);
        await using var runtime = CreateRuntime(clock, routine, () => current, runs);
        var token = TestContext.Current.CancellationToken;
        Task Drain() => runtime.DrainWorkAsync().WaitAsync(TimeSpan.FromSeconds(5), token);
        runtime.ApplyConfiguration();
        runtime.EnableMonitoring();
        await Drain();
        async Task Change(string id, int milliseconds)
        {
            current = id;
            runtime.SignalDefaultChange(playback ? DataFlow.Render : DataFlow.Capture, playback ? Role.Multimedia : Role.Console);
            await clock.WaitForTimerAsync();
            clock.Advance(TimeSpan.FromMilliseconds(milliseconds));
        }

        await Change("usb", transientMs);
        await Change("watch", 560);
        await Drain();
        Assert.Empty(runs);
        await Change("fallback", 1305);
        await Drain();
        Assert.Equal(DeviceAvailabilityTransition.StopsBeingDefault, Assert.Single(runs).DeviceTransition);
        await Change("watch", 450);
        await Drain();
        Assert.Equal(2, runs.Count);
        Assert.Equal(DeviceAvailabilityTransition.BecomesDefault, runs[1].DeviceTransition);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task TemporaryWakeFallbackDoesNotChangeTheDefaultBaseline(bool playback, bool communications)
    {
        using var clock = new Helpers.ManualTimeProvider();
        string current = "watch";
        List<AudioRoutine> runs = [];
        var leaving = communications ? DeviceAvailabilityTransition.StopsBeingCommunicationsDefault : DeviceAvailabilityTransition.StopsBeingDefault;
        var entering = communications ? DeviceAvailabilityTransition.BecomesCommunicationsDefault : DeviceAvailabilityTransition.BecomesDefault;
        var routine = Create(playback, leaving, entering);
        var flow = playback ? DataFlow.Render : DataFlow.Capture;
        var role = communications ? Role.Communications : playback ? Role.Multimedia : Role.Console;
        await using var runtime = CreateRuntime(clock, routine, () => current, runs);
        var token = TestContext.Current.CancellationToken;
        Task Drain() => runtime.DrainWorkAsync().WaitAsync(TimeSpan.FromSeconds(5), token);
        runtime.ApplyConfiguration();
        runtime.EnableMonitoring();
        await Drain();

        runtime.SystemEvents.Suspend();
        runtime.SystemEvents.BeginResume(1);
        current = "fallback";
        runtime.SignalDefaultChange(flow, role);
        await clock.WaitForTimerAsync();
        clock.Advance(TimeSpan.FromMilliseconds(2700));
        Assert.True(clock.HasActiveTimer);
        Assert.Empty(runs);
        current = "watch";
        runtime.SignalDefaultChange(flow, role);
        await clock.WaitForTimerAsync();
        clock.Advance(TimeSpan.FromMilliseconds(2300));
        await Drain();
        Assert.Empty(runs);

        // A real change just after the window gets the usual delay.
        current = "fallback";
        runtime.SignalDefaultChange(flow, role);
        await clock.WaitForTimerAsync();
        clock.Advance(TimeSpan.FromMilliseconds(450));
        await Drain();
        Assert.Equal(leaving, Assert.Single(runs).DeviceTransition);
    }

    [Fact]
    public async Task RecoveryConfirmsALastingChangeWithoutAnotherRoleNotification()
    {
        using var clock = new Helpers.ManualTimeProvider();
        string current = "watch";
        List<AudioRoutine> runs = [];
        var routine = Create(true, DeviceAvailabilityTransition.StopsBeingDefault);
        await using var runtime = CreateRuntime(clock, routine, () => current, runs);
        var token = TestContext.Current.CancellationToken;
        Task Drain() => runtime.DrainWorkAsync().WaitAsync(TimeSpan.FromSeconds(5), token);
        runtime.ApplyConfiguration();
        runtime.EnableMonitoring();
        await Drain();
        runtime.SignalDefaultChange(DataFlow.Render, Role.Multimedia);
        await clock.WaitForTimerAsync();
        runtime.SystemEvents.Suspend();
        current = "fallback";
        runtime.SignalDefaultChange(DataFlow.Render, Role.Multimedia);
        Assert.False(runtime.HasPendingWork(RoutineRuntimeWork.DefaultDevice));
        clock.Advance(TimeSpan.FromMinutes(1));
        await Drain();
        Assert.Empty(runs);
        runtime.SystemEvents.BeginResume(1);
        runtime.SystemEvents.CompleteRecovery(1);
        // System-resume work and the default-role check each arm one timer.
        await clock.WaitForTimerAsync();
        await clock.WaitForTimerAsync();
        clock.Advance(TimeSpan.FromMilliseconds(4999));
        Assert.Empty(runs);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        await Drain();
        var change = Assert.Single(runs);
        Assert.True(await runtime.RecheckDefaultAsync(change, token));
        runtime.SystemEvents.Suspend();
        Assert.False(await runtime.RecheckDefaultAsync(change, token));
        runtime.SystemEvents.BeginResume(2);
        Assert.False(await runtime.RecheckDefaultAsync(change, token));
    }

    [Fact]
    public void RecoveryStillSuppressesAnOwnedWriteUntilTheDeferredReading()
    {
        using var clock = new Helpers.ManualTimeProvider();
        var routine = Create(true, DeviceAvailabilityTransition.BecomesDefault, DeviceAvailabilityTransition.StopsBeingDefault);
        var observer = RoutineDefaultObserver.Create([.. routine.ExpandAutomaticTriggers()], clock, _ => Role.Multimedia)!;
        AudioRoutine[] Observe(string id) => observer.Observe(observer.Read((_, _) => id, _ => []));
        Assert.Empty(Observe("other"));
        observer.PowerChanged(false);
        observer.MarkWrite(true, Role.Multimedia, "watch");
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Empty(Observe("watch"));
        Assert.Single(Observe("other"));
        observer.MarkWrite(true, Role.Multimedia, "watch");
        clock.Advance(TimeSpan.FromSeconds(4));
        Assert.Single(Observe("watch"));
    }

    private static RoutineRuntimeCoordinator CreateRuntime(Helpers.ManualTimeProvider clock, AudioRoutine routine,
        Func<string> read, List<AudioRoutine> runs) => new([], new(
            () => [routine], _ => [], (trigger, _) => runs.Add(trigger), (_, _) => { },
            (_, _, _) => Task.CompletedTask, (_, _) => Task.CompletedTask,
            _ => { }, _ => false, _ => { }, _ => { }, _ => { }, (_, _) => Task.CompletedTask,
            GetDefaultId: (_, _) => read()), Logger.Instance, processMonitor: new FakeProcessLifecycleMonitor(), timeProvider: clock);

    [Fact]
    public async Task RuntimeDebouncesRechecksAndDiscardsChangesDuringPauseReconfigurationAndShutdown()
    {
        using var clock = new Helpers.ManualTimeProvider();
        var routine = Create(true, DeviceAvailabilityTransition.BecomesDefault);
        var token = TestContext.Current.CancellationToken;
        string current = "other";
        List<AudioRoutine> runs = [];
        await using var runtime = CreateRuntime(clock, routine, () => current, runs);
        Task Drain() => runtime.DrainWorkAsync().WaitAsync(TimeSpan.FromSeconds(5), token);
        runtime.ApplyConfiguration();
        runtime.EnableMonitoring();
        await Drain();
        current = "watch";
        runtime.SignalDefaultChange(DataFlow.Render, Role.Communications);
        Assert.False(runtime.HasPendingWork(RoutineRuntimeWork.DefaultDevice));
        runtime.SignalDefaultChange(DataFlow.Render, Role.Multimedia);
        await clock.WaitForTimerAsync();
        clock.Advance(TimeSpan.FromMilliseconds(250));
        runtime.SignalDefaultChange(DataFlow.Render, Role.Multimedia);
        await clock.WaitForTimerAsync();
        clock.Advance(TimeSpan.FromMilliseconds(449));
        Assert.Empty(runs);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        await Drain();
        var occurrence = Assert.Single(runs);
        Assert.True(await runtime.RecheckDefaultAsync(occurrence, token));
        current = "other";
        Assert.False(await runtime.RecheckDefaultAsync(occurrence, token));
        runtime.SignalDefaultChange(DataFlow.Render, Role.Multimedia);
        runtime.PauseAutomatic(null);
        current = "watch";
        runtime.ResumeAutomatic();
        await Drain();
        Assert.False(await runtime.RecheckDefaultAsync(occurrence, token));
        runtime.SignalDefaultChange(DataFlow.Render, Role.Multimedia);
        routine.Enabled = false;
        runtime.ApplyConfiguration();
        Assert.False(runtime.HasPendingWork(RoutineRuntimeWork.DefaultDevice));
        routine.Enabled = true;
        runtime.ApplyConfiguration();
        await Drain();
        runtime.SignalDefaultChange(DataFlow.Render, Role.Multimedia);
        runtime.BeginShutdown();
        clock.Advance(TimeSpan.FromSeconds(1));
        await Drain();
        Assert.Single(runs);
        Assert.False(runtime.HasPendingWork(RoutineRuntimeWork.DefaultDevice));
    }
}
