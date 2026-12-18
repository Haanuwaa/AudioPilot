using System.Windows.Threading;
using AudioPilot.Coordinators;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Coordinators;

public sealed class AppHotplugRefreshCoordinatorTests
{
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
