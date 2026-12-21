using AudioPilot.Models;
using AudioPilot.Services.Routines;

namespace AudioPilot.Tests.Services.Routines;

public sealed class RoutineStreamReleaseTests
{
    private static RoutineActivityMonitor.Target Stream(int delay, bool playback) => new(new AudioRoutine
    {
        Id = playback ? "player" : "recorder",
        MasterVolumePercent = 20,
        Triggers = [new()
        {
            Kind = RoutineTriggerKind.Application,
            ApplicationMode = playback ? ApplicationTriggerMode.PlaybackActive : ApplicationTriggerMode.CaptureActive,
            AppPath = @"C:\Apps\Player.exe",
            ReleaseDelaySeconds = delay,
        }]
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyFreshDiscoveryCanEndAnActiveStreamAndShortDropoutsDoNotRepeatActivation(bool playback)
    {
        using var clock = new Helpers.ManualTimeProvider();
        var target = Stream(2, playback);
        var token = TestContext.Current.CancellationToken;
        int starts = 0, stops = 0;
        using var monitor = new RoutineActivityMonitor(
            (_, _, _) => { starts++; return Task.CompletedTask; },
            (_, _) => { stops++; return Task.CompletedTask; },
            (_, _) => true, ex => throw new InvalidOperationException("Unexpected activation failure", ex), timeProvider: clock);
        Dictionary<RoutineActivityMonitor.Key, RoutineActivityMonitor.Observation> playing = new()
        {
            [new(target.Trigger, 12)] = new(target, 15, true)
        };
        await monitor.ReconcileAsync(playing, false, 0, token);
        await monitor.ReconcileAsync([], false, 0, token);
        Assert.Equal(2000, monitor.ReleaseDueInMilliseconds);
        clock.Advance(TimeSpan.FromMilliseconds(1999));
        Assert.Equal(1, monitor.ReleaseDueInMilliseconds);
        await monitor.ReconcileAsync(playing, false, 0, token);
        Assert.Equal(int.MaxValue, monitor.ReleaseDueInMilliseconds);
        await monitor.ReconcileAsync([], false, 0, token);
        clock.Advance(TimeSpan.FromSeconds(2));
        await monitor.ReconcileAsync([], false, 0, token, freshScan: false);
        Assert.Equal(0, monitor.ReleaseDueInMilliseconds);
        await monitor.ReconcileAsync([], false, 0, token, new HashSet<(string, string)> { (target.Trigger, target.Fingerprint) });
        Assert.Equal(int.MaxValue, monitor.ReleaseDueInMilliseconds);
        Assert.Equal(1, starts);
        Assert.Equal(0, stops);
        await monitor.ReconcileAsync([], false, 0, token);
        Assert.Equal(1, stops);
        Assert.False(clock.HasActiveTimer);
    }

    [Fact]
    public async Task NearestReleaseWinsAndPidReuseOrAnEditedTriggerImmediatelyEndsTheOldSession()
    {
        using var clock = new Helpers.ManualTimeProvider();
        var a = Stream(1, false);
        var b = Stream(5, true);
        var token = TestContext.Current.CancellationToken;
        List<int> stops = [];
        using var monitor = new RoutineActivityMonitor((_, _, _) => Task.CompletedTask,
            (_, pid) => { stops.Add(pid); return Task.CompletedTask; },
            (_, _) => true, ex => throw new InvalidOperationException("Unexpected activation failure", ex), timeProvider: clock);
        Dictionary<RoutineActivityMonitor.Key, RoutineActivityMonitor.Observation> playing = new()
        {
            [new(a.Trigger, 1)] = new(a, 11, true),
            [new(b.Trigger, 2)] = new(b, 22, true)
        };
        await monitor.ReconcileAsync(playing, false, 0, token);
        await monitor.ReconcileAsync([], false, 0, token);
        Assert.Equal(1000, monitor.ReleaseDueInMilliseconds);
        clock.Advance(TimeSpan.FromSeconds(1));
        await monitor.ReconcileAsync([], false, 0, token);
        Assert.Equal([1], stops);
        Assert.Equal(4000, monitor.ReleaseDueInMilliseconds);
        playing[new(b.Trigger, 2)] = new(b, 23, true);
        await monitor.ReconcileAsync(playing, false, 0, token);
        Assert.Equal([1, 2], stops);
        playing[new(b.Trigger, 2)] = new(Stream(2, true), 23, true);
        await monitor.ReconcileAsync(playing, false, 0, token);
        Assert.Equal([1, 2, 2], stops);
        await monitor.ReconcileAsync([], true, 1, token);
        Assert.Equal(5, stops.Count);
        Assert.Equal(int.MaxValue, monitor.ReleaseDueInMilliseconds);
    }

    [Fact]
    public async Task AnActiveStreamStillGetsItsReleaseDelayAfterPauseAndResume()
    {
        using var clock = new Helpers.ManualTimeProvider();
        var token = TestContext.Current.CancellationToken;
        var target = Stream(5, true);
        int starts = 0, stops = 0;
        using var monitor = new RoutineActivityMonitor((_, _, _) => { starts++; return Task.CompletedTask; },
            (_, _) => { stops++; return Task.CompletedTask; }, (_, _) => true,
            ex => throw new InvalidOperationException("Unexpected activation failure", ex), timeProvider: clock);
        Dictionary<RoutineActivityMonitor.Key, RoutineActivityMonitor.Observation> playing = new()
        {
            [new(target.Trigger, 1)] = new(target, 123, true)
        };
        await monitor.ReconcileAsync(playing, false, 0, token);
        await monitor.ReconcileAsync(playing, true, 1, token);
        await monitor.ReconcileAsync(playing, false, 1, token);
        await monitor.ReconcileAsync([], false, 1, token);
        Assert.Equal(1, starts);
        Assert.Equal(0, stops);
        Assert.Equal(5000, monitor.ReleaseDueInMilliseconds);
    }

    [Fact]
    public async Task AShortBurstCannotHoldAPendingActivationPastStreamEnd()
    {
        using var clock = new Helpers.ManualTimeProvider();
        var target = Stream(10, true);
        var token = TestContext.Current.CancellationToken;
        using var monitor = new RoutineActivityMonitor((_, _, cancellation) => Task.Delay(Timeout.Infinite, cancellation),
            (_, _) => throw new InvalidOperationException("No session to restore."), (_, _) => false,
            ex => throw new InvalidOperationException("Unexpected activation failure", ex), timeProvider: clock);
        await monitor.ReconcileAsync(new() { [new(target.Trigger, 1)] = new(target, 10, true) }, false, 0, token);
        Assert.True(monitor.IsPending(target.Routine, 1));
        await monitor.ReconcileAsync([], false, 0, token);
        Assert.False(monitor.IsPending(target.Routine, 1));
        Assert.Equal(int.MaxValue, monitor.ReleaseDueInMilliseconds);
    }

    [Fact]
    public async Task PhysicalDeviceRemovalSkipsReleaseDelayButAnIncompleteScanDoesNot()
    {
        using var clock = new Helpers.ManualTimeProvider();
        var token = TestContext.Current.CancellationToken;
        var routine = new AudioRoutine
        {
            Id = "mic",
            MasterVolumePercent = 20,
            Triggers = [new()
            {
                Kind = RoutineTriggerKind.DeviceActivity,
                Activity = new() { Device = new() { Id = "mic", Playback = false } },
                ReleaseDelaySeconds = 10,
            }]
        };
        var target = new RoutineActivityMonitor.Target(Assert.Single(routine.ExpandAutomaticTriggers()));
        int stops = 0;
        using var monitor = new RoutineActivityMonitor((_, _, _) => Task.CompletedTask,
            (_, _) => { stops++; return Task.CompletedTask; }, (_, _) => true,
            ex => throw new InvalidOperationException("Unexpected activation failure", ex), timeProvider: clock);
        var state = new RoutineStateReader.ActivitySnapshot();
        async Task Observe()
        {
            var reader = new RoutineStateReader(_ => state, _ => [], _ => null, null, () => null);
            Dictionary<RoutineActivityMonitor.Key, RoutineActivityMonitor.Observation> matches = [];
            var scan = RoutineRuntimeCoordinator.ObserveDevices([target], reader, matches, new([], null, null));
            await monitor.ReconcileAsync(matches, false, 0, token, scan.Unreadable, removed: scan.Removed);
        }
        state.Devices["mic"] = true;
        await Observe();
        state.Devices["mic"] = false;
        await Observe();
        Assert.Equal(10000, monitor.ReleaseDueInMilliseconds);
        state.Devices.Clear();
        state.EnumerationFailed = true;
        await Observe();
        Assert.Equal(0, stops);
        state.EnumerationFailed = false;
        await Observe();
        Assert.Equal(1, stops);
    }
}
