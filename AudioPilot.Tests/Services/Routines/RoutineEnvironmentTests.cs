using AudioPilot.Models;
using AudioPilot.Services.Routines;

namespace AudioPilot.Tests.Services.Routines;

public sealed class RoutineEnvironmentTests
{
    [Theory]
    [InlineData(0, 0, RoutinePowerSource.Battery)]
    [InlineData(0, 2, RoutinePowerSource.Battery)]
    [InlineData(0, 255, RoutinePowerSource.Battery)]
    [InlineData(0, 128, null)]
    [InlineData(1, 128, RoutinePowerSource.PluggedIn)]
    [InlineData(255, 1, null)]
    public void PowerSourceDistinguishesMissingBatteriesFromUnknownCharge(byte line, byte flags, RoutinePowerSource? expected) =>
        Assert.Equal(expected, RoutineStateReader.ResolvePowerSource(line, flags));

    [Fact]
    public void PowerEventsRequireKnownTransitionsAndCoalesceMatchingTriggers()
    {
        var routine = new AudioRoutine
        {
            Id = "travel",
            MasterVolumePercent = 20,
            Triggers = [
                new() { Kind = RoutineTriggerKind.PowerSource, PowerSource = RoutinePowerSource.Any },
                new() { Kind = RoutineTriggerKind.PowerSource, PowerSource = RoutinePowerSource.Battery }
            ]
        };
        var pluggedIn = new AudioRoutine
        {
            Id = "desk",
            MasterVolumePercent = 50,
            Triggers = [new() { Kind = RoutineTriggerKind.PowerSource, PowerSource = RoutinePowerSource.PluggedIn }]
        };
        AudioRoutine[] all = [.. routine.ExpandAutomaticTriggers(), .. pluggedIn.ExpandAutomaticTriggers()];
        Assert.Equal(3, all.Length);
        const RoutinePowerSource ac = RoutinePowerSource.PluggedIn, battery = RoutinePowerSource.Battery;
        Assert.Empty(RoutineRuntimeCoordinator.PowerTransitions(all, null, battery, false));
        Assert.Empty(RoutineRuntimeCoordinator.PowerTransitions(all, ac, null, false));
        Assert.Empty(RoutineRuntimeCoordinator.PowerTransitions(all, ac, ac, false));
        Assert.Empty(RoutineRuntimeCoordinator.PowerTransitions(all, ac, battery, true));
        Assert.Equal("travel", Assert.Single(RoutineRuntimeCoordinator.PowerTransitions(all, ac, battery, false)).Id);
        Assert.Equal(["travel", "desk"], RoutineRuntimeCoordinator.PowerTransitions(all, battery, ac, false).Select(r => r.Id));
    }

    [Theory]
    [InlineData(9)]
    [InlineData(10)]
    public void OverlappingOrAdjacentRangesKeepTheOwnerUntilTheLastEndAndDistinguishTheNextDay(int secondStart)
    {
        var routine = new AudioRoutine
        {
            Id = "morning",
            MasterVolumePercent = 20,
            Triggers = [
                new() { Kind = RoutineTriggerKind.Scheduled, TimeZoneId = "UTC", Time = new(8, 0), EndTime = new(10, 0) },
                new() { Kind = RoutineTriggerKind.Scheduled, TimeZoneId = "UTC", Time = new(secondStart, 0), EndTime = new(11, 0) }
            ]
        };
        RoutineActivityMonitor.Target[] targets = [.. routine.ExpandAutomaticTriggers().Select(r => new RoutineActivityMonitor.Target(r))];
        var observer = new RoutineRangeObserver();
        DateTime start = new(2026, 10, 19, 8, 0, 0, DateTimeKind.Utc);
        var initial = Assert.Single(observer.Observe(targets, start, (_, _) => false));
        Assert.Equal(start.Ticks, initial.Value.Started);
        Assert.True(observer.IsCurrent(targets[0].Routine, targets, start.AddHours(2)));
        Assert.False(observer.IsCurrent(targets[0].Routine, targets, start.AddDays(1)));
        var continued = Assert.Single(observer.Observe(targets, start.AddHours(2), (_, _) => true));
        Assert.Equal(initial, continued);
        var next = Assert.Single(observer.Observe(targets, start.AddDays(1), (_, _) => true));
        Assert.Equal(start.AddDays(1).Ticks, next.Value.Started);
        Assert.Empty(observer.Observe(targets, start.AddDays(1).AddHours(3), (_, _) => true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SkippedRangeRetriesOnlyAtAnotherStartRegardlessOfTriggerOrder(bool reverse)
    {
        var routine = new AudioRoutine
        {
            Id = "studio",
            MasterVolumePercent = 20,
            Triggers = [
                new() { Kind = RoutineTriggerKind.Scheduled, TimeZoneId = "UTC", Time = new(8, 0), EndTime = new(12, 0) },
                new() { Kind = RoutineTriggerKind.Scheduled, TimeZoneId = "UTC", Time = new(9, 0), EndTime = new(10, 0) }
            ]
        };
        if (reverse) routine.Triggers.Reverse();
        RoutineActivityMonitor.Target[] targets = [.. routine.ExpandAutomaticTriggers().Select(r => new RoutineActivityMonitor.Target(r))];
        var observer = new RoutineRangeObserver();
        List<TimeOnly> attempts = [];
        using var monitor = new RoutineActivityMonitor(
            (r, _, _) => { attempts.Add(r.ScheduleTime); return Task.CompletedTask; },
            (_, _) => Task.CompletedTask, (_, _) => false, ex => throw new InvalidOperationException("Unexpected monitor failure", ex));
        foreach (int hour in new[] { 8, 9, 10, 11, 12 })
        {
            var now = new DateTime(2026, 10, 19, hour, 0, 0, DateTimeKind.Utc);
            var observations = observer.Observe(targets, now, (_, _) => false);
            await monitor.ReconcileAsync(observations, false, 0, TestContext.Current.CancellationToken);
        }
        Assert.Equal([new TimeOnly(8, 0), new TimeOnly(9, 0)], attempts);
    }

    [Fact]
    public async Task DelayedActivationSurvivesAnAdjacentRangeButIsCancelledAtTheFinalBoundary()
    {
        var routine = new AudioRoutine
        {
            Id = "handoff",
            MasterVolumePercent = 20,
            Triggers = [
                new() { Kind = RoutineTriggerKind.Scheduled, TimeZoneId = "UTC", Time = new(8, 0), EndTime = new(8, 1) },
                new() { Kind = RoutineTriggerKind.Scheduled, TimeZoneId = "UTC", Time = new(8, 1), EndTime = new(8, 2) }
            ]
        };
        RoutineActivityMonitor.Target[] targets = [.. routine.ExpandAutomaticTriggers().Select(r => new RoutineActivityMonitor.Target(r))];
        var observer = new RoutineRangeObserver();
        DateTime start = new(2026, 10, 19, 8, 0, 0, DateTimeKind.Utc);
        int starts = 0;
        using var monitor = new RoutineActivityMonitor(
            (_, _, token) => { starts++; return Task.Delay(Timeout.Infinite, token); },
            (_, _) => Task.CompletedTask, (_, _) => false, ex => throw new InvalidOperationException("Unexpected monitor failure", ex));
        Task Reconcile(int minute) => monitor.ReconcileAsync(
            observer.Observe(targets, start.AddMinutes(minute), monitor.IsPending), false, 0, TestContext.Current.CancellationToken);
        await Reconcile(0);
        await Reconcile(1);
        Assert.True(monitor.IsPending(targets[0].Routine, 0));
        Assert.True(observer.IsCurrent(targets[0].Routine, targets, start.AddMinutes(1)));
        Assert.False(observer.IsCurrent(targets[0].Routine, [targets[0]], start.AddMinutes(1)));
        await Reconcile(2);
        Assert.False(monitor.IsPending(targets[0].Routine, 0));
        Assert.Equal(1, starts);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeviceSessionsShareOneScanKeepUnknownStateAndRearmAfterTheLastStream(bool accepted)
    {
        var routine = new AudioRoutine
        {
            Id = "mic",
            MasterVolumePercent = 20,
            Triggers = [new() { Kind = RoutineTriggerKind.DeviceActivity, Activity = new() { DefaultOnly = true } }]
        };
        RoutineActivityMonitor.Target[] targets = [new(Assert.Single(routine.ExpandAutomaticTriggers()))];
        var token = TestContext.Current.CancellationToken;
        bool running = false;
        int starts = 0, stops = 0, scans = 0;
        using var monitor = new RoutineActivityMonitor(
            (_, _, _) => { starts++; running = accepted; return Task.CompletedTask; },
            (_, _) => { stops++; running = false; return Task.CompletedTask; },
            (_, _) => running, ex => throw new InvalidOperationException("Unexpected monitor failure", ex));

        async Task Observe(bool? active, params int[] pids)
        {
            var state = new RoutineStateReader.ActivitySnapshot();
            state.Devices["default"] = active;
            state.Pids.UnionWith(pids);
            var reader = new RoutineStateReader(playback => { scans++; return playback ? null : state; }, _ => [], _ => "default", null, () => null);
            Assert.Same(state.Pids, reader.MonitoredProcessIds(false));
            Dictionary<RoutineActivityMonitor.Key, RoutineActivityMonitor.Observation> matches = [];
            var scan = RoutineRuntimeCoordinator.ObserveDevices(targets, reader, matches, new([], null, null));
            await monitor.ReconcileAsync(matches, false, 0, token, scan.Unreadable);
        }

        await Observe(true, 1, 2);
        await Observe(true, 2);
        await Observe(null);
        await Observe(true, 2);
        Assert.Equal(1, starts);
        Assert.Equal(0, stops);
        await Observe(false);
        Assert.Equal(accepted ? 1 : 0, stops);
        await Observe(true, 3);
        Assert.Equal(2, starts);
        Assert.Equal(6, scans);
    }
}
