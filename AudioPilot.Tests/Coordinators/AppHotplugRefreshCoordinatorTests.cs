using System.Windows.Threading;
using AudioPilot.Constants;
using AudioPilot.Coordinators;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Coordinators;

public sealed class AppHotplugRefreshCoordinatorTests
{
    [Theory]
    [InlineData(false, 328)]
    [InlineData(true, 329)]
    public void InventoryFiltersIgnoreTransientEndpointsWithoutDelayingTheOverlay(bool playback, int transientMs)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var clock = new ManualTimeProvider();
            using var log = TestLoggerScope.CreateInMemory("hotplug-transient.log");
            var availability = new RoutineDeviceAvailabilityCoordinator(log.Logger, clock);
            var scope = playback ? DeviceChangeScope.Output : DeviceChangeScope.Input;
            AudioRoutine[] routines = [new()
            {
                MasterVolumePercent = 30,
                Triggers = [new() { Kind = RoutineTriggerKind.DeviceChange,
                    DeviceChange = new(scope, DeviceAvailabilityTransition.Both) }]
            }];
            IReadOnlyList<CycleDevice> devices = [];
            availability.Observe(routines, _ => devices, false);
            Assert.True(availability.HasInventoryFilters);
            var overlay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int checks = 0, matches = 0;
            var coordinator = new AppHotplugRefreshCoordinator(Dispatcher.CurrentDispatcher, log.Logger,
                static () => false, static _ => Task.CompletedTask, static _ => Task.CompletedTask,
                () => overlay.TrySetResult(), async token =>
                {
                    checks++;
                    matches += (await availability.ObserveChangesAsync(routines, _ => devices, token)).Count;
                }, clock, TestContext.Current.CancellationToken, () => availability.HasInventoryFilters);

            devices = [new() { Id = "temporary-usb" }];
            Task first = coordinator.RequestAsync(false);
            clock.Advance(TimeSpan.FromMilliseconds(AppConstants.Timing.HotplugRefreshFastPathDebounceMs));
            TestPrivateAccess.RunTaskOnDispatcher(overlay.Task);
            Assert.Equal(0, checks);
            clock.Advance(TimeSpan.FromMilliseconds(transientMs - AppConstants.Timing.HotplugRefreshFastPathDebounceMs));
            devices = [];
            overlay = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task removed = coordinator.RequestAsync(false);
            // The first deadline has passed, but removal starts a fresh quiet interval.
            clock.Advance(TimeSpan.FromMilliseconds(AppConstants.Timing.HotplugRefreshDebounceMs - 1));
            TestPrivateAccess.RunTaskOnDispatcher(overlay.Task);
            Assert.Equal(0, checks);
            Assert.True(clock.HasActiveTimer);
            clock.Advance(TimeSpan.FromMilliseconds(1));
            TestPrivateAccess.RunTaskOnDispatcher(Task.WhenAll(first, removed));
            Assert.Equal((1, 0), (checks, matches));

            devices = [new() { Id = "bluetooth" }];
            overlay = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task connected = coordinator.RequestAsync(false);
            clock.Advance(TimeSpan.FromMilliseconds(200));
            TestPrivateAccess.RunTaskOnDispatcher(overlay.Task);
            Assert.Equal(1, checks);
            clock.Advance(TimeSpan.FromMilliseconds(AppConstants.Timing.HotplugRefreshDebounceMs - 200));
            TestPrivateAccess.RunTaskOnDispatcher(connected);
            Assert.Equal((2, 1), (checks, matches));
            coordinator.Stop();
            Assert.False(clock.HasActiveTimer);
            availability.Observe([], _ => devices, false);
            Assert.False(availability.HasInventoryFilters);
        });
    }

    [Fact]
    public void SuspendDuringInventoryDelayCarriesOneSignalWithoutExtendingWakeSettlement()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var clock = new ManualTimeProvider();
            using var log = TestLoggerScope.CreateInMemory("hotplug-settle-wake.log");
            var overlay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int runs = 0;
            var coordinator = new AppHotplugRefreshCoordinator(Dispatcher.CurrentDispatcher, log.Logger,
                static () => false, static _ => Task.CompletedTask, static _ => Task.CompletedTask,
                () => overlay.TrySetResult(), _ => { runs++; return Task.CompletedTask; },
                clock, TestContext.Current.CancellationToken, static () => true);
            Task first = coordinator.RequestAsync(false);
            clock.Advance(TimeSpan.FromMilliseconds(AppConstants.Timing.HotplugRefreshFastPathDebounceMs));
            TestPrivateAccess.RunTaskOnDispatcher(overlay.Task);
            coordinator.Suspend();
            TestPrivateAccess.RunTaskOnDispatcher(first);
            Assert.Equal(0, runs);
            Assert.False(clock.HasActiveTimer);
            Task wake = coordinator.ResumeAsync(false);
            clock.Advance(AppHotplugRefreshCoordinator.WakeSettlement);
            TestPrivateAccess.RunTaskOnDispatcher(wake);
            Assert.Equal(1, runs);
            coordinator.Stop();
        });
    }

    [Fact]
    public void SuspendDuringRead_RechecksTheChangeEvenWithoutAnotherNotification()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var clock = new ManualTimeProvider();
            using var log = TestLoggerScope.CreateInMemory("hotplug-interrupted.log");
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int reads = 0, runs = 0;
            var coordinator = new AppHotplugRefreshCoordinator(Dispatcher.CurrentDispatcher, log.Logger,
                static () => false, _ => { reads++; started.TrySetResult(); return release.Task; },
                static _ => Task.CompletedTask, static () => { },
                _ => { runs++; return Task.CompletedTask; }, clock, TestContext.Current.CancellationToken);
            Task first = coordinator.RequestAsync(true);
            clock.Advance(TimeSpan.FromSeconds(1));
            TestPrivateAccess.RunTaskOnDispatcher(started.Task);
            coordinator.Suspend();
            release.SetResult();
            TestPrivateAccess.RunTaskOnDispatcher(first);
            Assert.Equal((1, 0), (reads, runs));
            Task wake = coordinator.ResumeAsync(true);
            clock.Advance(TimeSpan.FromSeconds(10));
            TestPrivateAccess.RunTaskOnDispatcher(wake);
            Assert.Equal((2, 1), (reads, runs));
            coordinator.Suspend();
            Assert.True(coordinator.ResumeAsync(true).IsCompletedSuccessfully);
            coordinator.Suspend();
            Task confirmation = coordinator.ResumeAsync(true, pendingConfirmation: true);
            Assert.False(confirmation.IsCompleted);
            clock.Advance(TimeSpan.FromSeconds(2));
            TestPrivateAccess.RunTaskOnDispatcher(confirmation);
            Assert.Equal((3, 2), (reads, runs));
            coordinator.Stop();
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Suspend_DefersRealChangesUntilWakeSettlesAndNeverInventsOne(bool deviceSignals)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var clock = new ManualTimeProvider();
            using var log = TestLoggerScope.CreateInMemory("hotplug-sleep.log");
            int reads = 0, runs = 0;
            var coordinator = new AppHotplugRefreshCoordinator(Dispatcher.CurrentDispatcher, log.Logger,
                static () => false, _ => { reads++; return Task.CompletedTask; }, static _ => Task.CompletedTask,
                static () => { }, _ => { runs++; return Task.CompletedTask; }, clock, TestContext.Current.CancellationToken);

            Task first = deviceSignals ? coordinator.RequestAsync(true) : Task.CompletedTask;
            coordinator.Suspend();
            if (deviceSignals) Assert.True(coordinator.RequestAsync(false).IsCompletedSuccessfully);
            clock.Advance(TimeSpan.FromMinutes(1));
            TestPrivateAccess.RunTaskOnDispatcher(first);
            Assert.Equal((0, 0), (reads, runs));
            Assert.False(clock.HasActiveTimer);

            Task wake = coordinator.ResumeAsync(false);
            if (!deviceSignals) Assert.False(clock.HasActiveTimer);
            clock.Advance(TimeSpan.FromMilliseconds(500));
            Task returning = deviceSignals ? coordinator.RequestAsync(false) : Task.CompletedTask;
            clock.Advance(TimeSpan.FromMilliseconds(700));
            Assert.Equal(deviceSignals, clock.HasActiveTimer);
            clock.Advance(TimeSpan.FromSeconds(1));
            TestPrivateAccess.RunTaskOnDispatcher(Task.WhenAll(wake, returning));
            Assert.Equal(deviceSignals ? (1, 1) : (0, 0), (reads, runs));

            Task next = coordinator.RequestAsync(true);
            clock.Advance(TimeSpan.FromMinutes(1));
            TestPrivateAccess.RunTaskOnDispatcher(next);
            Assert.Equal(deviceSignals ? (2, 2) : (1, 1), (reads, runs));
            coordinator.Stop();
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Burst_OnlyLatestRefreshRunsAndStopClosesAdmission(bool stopBeforeDelay)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var clock = new ManualTimeProvider();
            using var log = TestLoggerScope.CreateInMemory("hotplug-burst.log");
            var dispatcher = Dispatcher.CurrentDispatcher;
            List<string> phases = [];
            var coordinator = new AppHotplugRefreshCoordinator(dispatcher, log.Logger,
                static () => false,
                _ => { dispatcher.VerifyAccess(); phases.Add("refresh"); return Task.CompletedTask; },
                _ => { phases.Add("settle"); return Task.CompletedTask; },
                () => phases.Add("overlay"),
                _ => { phases.Add("routine"); return Task.CompletedTask; }, clock, TestContext.Current.CancellationToken);

            List<Task> tasks = [];
            for (int i = 0; i < 150; i++) tasks.Add(coordinator.RequestAsync(isWindowVisible: true));
            Assert.Empty(phases);
            if (stopBeforeDelay) coordinator.Stop();
            clock.Advance(TimeSpan.FromMinutes(1));
            TestPrivateAccess.RunTaskOnDispatcher(Task.WhenAll(tasks));

            coordinator.Stop();
            Assert.True(coordinator.RequestAsync(isWindowVisible: false).IsCompletedSuccessfully);
            Assert.False(clock.HasActiveTimer);
            string text = log.DisposeAndReadLogText();
            if (stopBeforeDelay) Assert.Empty(phases);
            else
            {
                Assert.Equal(["refresh", "settle", "overlay", "routine"], phases);
                Assert.Contains("lastBatchSignals=150", text, StringComparison.Ordinal);
                Assert.Contains("suppressedRefreshes=149", text, StringComparison.Ordinal);
            }
        });
    }

    [Fact]
    public void Suspend_CancelsAnInFlightReadAndShutdownDiscardsDeferredSignals()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var clock = new ManualTimeProvider();
            using var log = TestLoggerScope.CreateInMemory("hotplug-suspend.log");
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int reads = 0, runs = 0;
            var coordinator = new AppHotplugRefreshCoordinator(Dispatcher.CurrentDispatcher, log.Logger,
                static () => false, _ => { reads++; started.TrySetResult(); return release.Task; },
                static _ => Task.CompletedTask, static () => { },
                _ => { runs++; return Task.CompletedTask; }, clock, TestContext.Current.CancellationToken);
            Task first = coordinator.RequestAsync(true);
            clock.Advance(TimeSpan.FromMinutes(1));
            TestPrivateAccess.RunTaskOnDispatcher(started.Task);
            coordinator.Suspend();
            Assert.True(coordinator.RequestAsync(true).IsCompletedSuccessfully);
            release.SetResult();
            TestPrivateAccess.RunTaskOnDispatcher(first);
            Assert.Equal((1, 0), (reads, runs));
            Task wake = coordinator.ResumeAsync(true);
            Assert.True(clock.HasActiveTimer);
            coordinator.Stop();
            TestPrivateAccess.RunTaskOnDispatcher(wake);
            Assert.False(clock.HasActiveTimer);
            Assert.Equal((1, 0), (reads, runs));
        });
    }

    [Fact]
    public void Stop_WaitsForSupersededDeviceReadAndSkipsRemainingPhases()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var clock = new ManualTimeProvider();
            using var log = TestLoggerScope.CreateInMemory("hotplug-drain.log");
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int reads = 0, laterPhases = 0;
            var coordinator = new AppHotplugRefreshCoordinator(Dispatcher.CurrentDispatcher, log.Logger,
                static () => false,
                _ => { reads++; started.TrySetResult(); return release.Task; },
                _ => { laterPhases++; return Task.CompletedTask; },
                () => laterPhases++, _ => { laterPhases++; return Task.CompletedTask; }, clock, TestContext.Current.CancellationToken);

            Task first = coordinator.RequestAsync(isWindowVisible: true);
            clock.Advance(TimeSpan.FromMinutes(1));
            TestPrivateAccess.RunTaskOnDispatcher(started.Task);
            Task replacement = coordinator.RequestAsync(isWindowVisible: true);
            coordinator.Stop();
            Task drain = coordinator.DrainAsync();
            Assert.False(drain.IsCompleted);
            release.SetResult();
            TestPrivateAccess.RunTaskOnDispatcher(Task.WhenAll(first, replacement, drain));
            Assert.Equal(1, reads);
            Assert.Equal(0, laterPhases);
            Assert.True(coordinator.DrainAsync().IsCompletedSuccessfully);
        });
    }

    [Fact]
    public void StopDuringOverlay_DoesNotStartRoutines()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var clock = new ManualTimeProvider();
            using var log = TestLoggerScope.CreateInMemory("hotplug-stop.log");
            int overlays = 0, routines = 0;
            AppHotplugRefreshCoordinator? coordinator = null;
            coordinator = new(Dispatcher.CurrentDispatcher, log.Logger,
                static () => false, static _ => Task.CompletedTask, static _ => Task.CompletedTask,
                () => { overlays++; coordinator!.Stop(); },
                _ => { routines++; return Task.CompletedTask; }, clock, TestContext.Current.CancellationToken);

            Task pending = coordinator.RequestAsync(isWindowVisible: false);
            clock.Advance(TimeSpan.FromMinutes(1));
            TestPrivateAccess.RunTaskOnDispatcher(pending);
            Assert.Equal(1, overlays);
            Assert.Equal(0, routines);
        });
    }
}
