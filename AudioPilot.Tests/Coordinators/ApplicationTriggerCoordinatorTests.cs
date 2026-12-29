using AudioPilot.Coordinators;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Coordinators;

public sealed class ApplicationTriggerCoordinatorTests
{
    [Fact]
    public async Task PackagedFocusUsesKnownIdentityAndKeepsRecoveryWhenIdentityIsMissing()
    {
        var routine = CreateFocusRoutine("packaged");
        routine.TriggerAppPath = "Example.Suite_pub!First";
        var monitor = new FakeWindowFocusMonitor();
        int actions = 0;
        string? identity = "Example.Suite_pub!Second";
        using var coordinator = new ApplicationTriggerCoordinator([routine], (_, _, _) => { actions++; return Task.CompletedTask; },
            Logger.Instance, monitor, getAppUserModelId: _ => identity);
        coordinator.Start();
        const string path = @"C:\Program Files\WindowsApps\Example.Suite_1.0.0.0_x64__pub\App.exe";
        monitor.RaiseFocused(new(42, "App", path, "Wrong app"));
        await WaitForFocusWorkerAsync(coordinator);
        Assert.Equal(0, actions);
        identity = null;
        monitor.RaiseFocused(new(42, "App", path, "Identity unavailable"));
        await WaitForFocusWorkerAsync(coordinator);
        Assert.Equal(1, actions);
    }

    [Fact]
    public async Task PausingPendingFocusWork_AllowsAnAlreadyRunningActivationToFinishAndLaterDeactivate()
    {
        var monitor = new FakeWindowFocusMonitor();
        var entered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool active = false;
        bool paused = false;
        int deactivations = 0;
        using var coordinator = new ApplicationTriggerCoordinator([CreateFocusRoutine("pause")], async (_, _, token) =>
        {
            entered.SetResult(token);
            await release.Task.WaitAsync(TestContext.Current.CancellationToken);
            active = true;
        }, Logger.Instance, monitor, deactivateRoutine: (_, _) => { active = false; deactivations++; return Task.CompletedTask; },
            canActivate: () => !paused, isActive: (_, _) => active);
        coordinator.Start();
        monitor.RaiseFocused(new(42, "Target", @"C:\Apps\Target.exe", "Target"));
        CancellationToken token = await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        paused = true;
        coordinator.InvalidatePendingActivations();
        Assert.False(token.IsCancellationRequested);
        release.SetResult();
        await WaitForFocusWorkerAsync(coordinator);
        Assert.True(active);
        monitor.RaiseFocused(new(84, "Other", @"C:\Apps\Other.exe", "Other"));
        await WaitForFocusWorkerAsync(coordinator);
        Assert.False(active);
        Assert.Equal(1, deactivations);
    }

    [Fact]
    public async Task SkippedActivationDoesNotClaimFocus_AndCanBeReevaluatedAfterResume()
    {
        var monitor = new FakeWindowFocusMonitor();
        int executions = 0;
        int deactivations = 0;
        bool active = false;
        using var coordinator = new ApplicationTriggerCoordinator([CreateFocusRoutine("retry")], (_, _, _) =>
        {
            active = ++executions > 1;
            return Task.CompletedTask;
        }, Logger.Instance, monitor, deactivateRoutine: (_, _) => { deactivations++; return Task.CompletedTask; }, isActive: (_, _) => active);
        coordinator.Start();
        monitor.RaiseFocused(new(42, "Target", @"C:\Apps\Target.exe", "Target"));
        await WaitForFocusWorkerAsync(coordinator);
        coordinator.ReevaluateCurrent();
        monitor.RaiseFocused(new(42, "Target", @"C:\Apps\Target.exe", "Target"));
        await WaitForFocusWorkerAsync(coordinator);
        Assert.Equal(2, executions);
        monitor.RaiseFocused(new(84, "Other", @"C:\Apps\Other.exe", "Other"));
        await WaitForFocusWorkerAsync(coordinator);
        Assert.Equal(1, deactivations);
    }

    [Fact]
    public async Task ForegroundBurst_CancelsSupersededWorkAndDeactivatesCompletedAudioBeforeLatestFocus()
    {
        var monitor = new FakeWindowFocusMonitor();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transitions = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var coordinator = new ApplicationTriggerCoordinator([CreateFocusRoutine("focus")], async (_, pid, token) =>
        {
            transitions.Enqueue($"start:{pid}");
            if (pid == 100)
            {
                using var registration = token.Register(() => canceled.TrySetResult());
                entered.TrySetResult();
                await release.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            }
            if (pid == 120) complete.TrySetResult();
        }, Logger.Instance, monitor, deactivateRoutine: (_, pid) => { transitions.Enqueue($"end:{pid}"); return Task.CompletedTask; });
        coordinator.Start();
        monitor.RaiseFocused(new(100, "Target", @"C:\Apps\Target.exe", "Target"));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            for (int pid = 101; pid <= 120; pid++) monitor.RaiseFocused(new(pid, "Target", @"C:\Apps\Target.exe", "Target"));
            await canceled.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }
        finally { release.TrySetResult(); }
        await complete.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await WaitForFocusWorkerAsync(coordinator);
        Assert.Equal(["start:100", "start:120", "end:100"], [.. transitions]);
    }

    [Fact]
    public async Task FailedMonitorStart_RetriesOnItsDispatcherAndStopsAfterRecovery()
    {
        await SharedStaDispatcherHost.RunAsync(async () =>
        {
            var monitor = new FakeWindowFocusMonitor { StartResult = new(false, false, "synthetic-unavailable") };
            using var coordinator = new ApplicationTriggerCoordinator([CreateFocusRoutine("retry")], (_, _, _) => Task.CompletedTask,
                Logger.Instance, monitor, monitorRetryDelay: TimeSpan.FromMilliseconds(10));
            coordinator.Start();
            Assert.False(TestPrivateAccess.GetField<bool>(coordinator, "_started"));
            monitor.StartResult = new(true, false, "synthetic-title-unavailable");
            await TestExecutionGuards.WaitUntilAsync(() => monitor.StartCallCount == 2, "Focus monitor was not retried.");
            Assert.True(TestPrivateAccess.GetField<bool>(coordinator, "_started"));
            Assert.Equal(2, monitor.StartCallCount);
            coordinator.Stop();
        });
    }

    [Fact]
    public async Task UnavailableMonitor_RetryBudgetIsBoundedAndDisposeStopsIt()
    {
        await SharedStaDispatcherHost.RunAsync(async () =>
        {
            var monitor = new FakeWindowFocusMonitor { StartResult = new(false, false, "synthetic-unavailable") };
            using var coordinator = new ApplicationTriggerCoordinator([CreateFocusRoutine("retry")], (_, _, _) => Task.CompletedTask,
                Logger.Instance, monitor, monitorRetryDelay: TimeSpan.FromMilliseconds(10));
            coordinator.Start();
            await TestExecutionGuards.WaitUntilAsync(() => monitor.StartCallCount == 4, "Focus retry budget was not exhausted.");
            Assert.False(TestPrivateAccess.GetField<bool>(coordinator, "_started"));
            Assert.False(TestPrivateAccess.GetField<System.Windows.Threading.DispatcherTimer>(coordinator, "_monitorRetryTimer").IsEnabled);
            coordinator.Dispose();
            Assert.False(TestPrivateAccess.GetField<bool>(coordinator, "_monitorRequested"));
        });
    }
    [Fact]
    public async Task PickerFocus_DoesNotDeactivateRoutine_ButAnotherWindowDoes()
    {
        var monitor = new FakeWindowFocusMonitor();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var coordinator = new ApplicationTriggerCoordinator([CreateFocusRoutine("active")], (_, _, _) =>
        {
            started.TrySetResult();
            return Task.CompletedTask;
        }, Logger.Instance, monitor, deactivateRoutine: (_, _) => { ended.TrySetResult(); return Task.CompletedTask; },
            ignoreFocusWindow: handle => handle == 123);
        coordinator.Start();
        monitor.RaiseFocused(new(42, "Target", @"C:\Apps\Target.exe", "Target", windowHandle: 100));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await WaitForFocusWorkerAsync(coordinator);
        monitor.RaiseFocused(new(50, "AudioPilot", @"C:\AudioPilot.exe", "Picker", windowHandle: 123));
        Assert.False(TestPrivateAccess.GetField<bool>(coordinator, "_focusWorkerRunning"));
        Assert.False(ended.Task.IsCompleted);
        monitor.RaiseFocused(new(60, "Other", @"C:\Other.exe", "Other", windowHandle: 456));
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefreshUnchangedRoutines_PreservesDeactivationAfterFocusLeaves(bool refreshDuringActivation)
    {
        var monitor = new FakeWindowFocusMonitor();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int executions = 0;
        using var coordinator = new ApplicationTriggerCoordinator([CreateFocusRoutine("active")], async (_, _, _) =>
        {
            Interlocked.Increment(ref executions);
            entered.TrySetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }, Logger.Instance, monitor, deactivateRoutine: (_, _) =>
        {
            ended.TrySetResult();
            return Task.CompletedTask;
        });
        coordinator.Start();
        monitor.RaiseFocused(new(42, "Target", @"C:\Apps\Target.exe", "Target"));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            if (!refreshDuringActivation)
            {
                release.TrySetResult();
                await TestExecutionGuards.WaitUntilAsync(
                    () => !TestPrivateAccess.GetField<bool>(coordinator, "_focusWorkerRunning"), "Focus activation did not finish.");
            }
            coordinator.RefreshRoutines();
            monitor.RaiseFocused(new(50, "Other", @"C:\Apps\Other.exe", "Other"));
        }
        finally { release.TrySetResult(); }
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(1, Volatile.Read(ref executions));
    }

    [Fact]
    public async Task OverlappingFocusMatches_StayRegisteredOnceAcrossTitleAndWindowChanges()
    {
        var monitor = new FakeWindowFocusMonitor();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var events = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var routine = CreateFocusRoutine("multi");
        routine.Triggers = [.. routine.Triggers, new() { Id = "video", Kind = RoutineTriggerKind.Application, AppPath = routine.TriggerAppPath,
            ApplicationMode = ApplicationTriggerMode.ProcessFocus, TitlePattern = "Video" }];
        int ended = 0;
        using var coordinator = new ApplicationTriggerCoordinator([routine], (trigger, _, _) =>
        {
            events.Enqueue("start:" + trigger.RuntimeTriggerKey);
            if (trigger.TriggerIdentity == "video") ready.TrySetResult();
            return Task.CompletedTask;
        }, Logger.Instance, monitor, deactivateRoutine: (trigger, _) =>
        {
            events.Enqueue("end:" + trigger.RuntimeTriggerKey);
            if (++ended == 2) complete.TrySetResult();
            return Task.CompletedTask;
        });
        coordinator.Start();
        monitor.RaiseFocused(new WindowFocusEventArgs(42, "Target", routine.TriggerAppPath, "Video 1"));
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        monitor.RaiseFocused(new WindowFocusEventArgs(42, "Target", routine.TriggerAppPath, "Video 2", isTitleChange: true));
        monitor.RaiseFocused(new WindowFocusEventArgs(42, "Target", routine.TriggerAppPath, "Video 3"));
        monitor.RaiseFocused(new WindowFocusEventArgs(50, "Other", @"C:\Apps\Other.exe", "Other"));
        await complete.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal([$"start:multi/{routine.Triggers[0].Id}", "start:multi/video", "end:multi/video", $"end:multi/{routine.Triggers[0].Id}"], [.. events]);
    }

    [Fact]
    public async Task FocusHandoff_JoinsNewTriggerBeforeEndingOldTriggerOfSameRoutine()
    {
        var monitor = new FakeWindowFocusMonitor();
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var events = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var routine = CreateFocusRoutine("multi");
        routine.ApplicationTriggerTitlePattern = "Music";
        routine.ApplicationTriggerTitleMatchMode = ApplicationTriggerTitleMatchMode.Contains;
        routine.Triggers = [.. routine.Triggers, new() { Id = "video", Kind = RoutineTriggerKind.Application, AppPath = routine.TriggerAppPath, ApplicationMode = ApplicationTriggerMode.ProcessFocus, TitlePattern = "Video", TitleMatchMode = ApplicationTriggerTitleMatchMode.Contains }];
        using var coordinator = new ApplicationTriggerCoordinator([routine], (trigger, _, _) =>
        {
            events.Enqueue("start:" + trigger.RuntimeTriggerKey);
            first.TrySetResult();
            return Task.CompletedTask;
        }, Logger.Instance, monitor, deactivateRoutine: (trigger, _) =>
        {
            events.Enqueue("end:" + trigger.RuntimeTriggerKey);
            ended.TrySetResult();
            return Task.CompletedTask;
        });
        coordinator.Start();
        monitor.RaiseFocused(new WindowFocusEventArgs(42, "Target", routine.TriggerAppPath, "Music"));
        await first.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        monitor.RaiseFocused(new WindowFocusEventArgs(42, "Target", routine.TriggerAppPath, "Video", isTitleChange: true));
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal([$"start:multi/{routine.Triggers[0].Id}", "start:multi/video", $"end:multi/{routine.Triggers[0].Id}"], [.. events]);
    }

    [Theory]
    [InlineData(@"C:\Apps\Target.exe", true)]
    [InlineData(@"C:\Other\Target.exe", false)]
    [InlineData("", true)]
    public async Task WindowFocus_UsesNameFallbackOnlyWhenExecutablePathIsUnavailable(string executablePath, bool matchesExactTarget)
    {
        var monitor = new FakeWindowFocusMonitor();
        var executions = new System.Collections.Concurrent.ConcurrentQueue<string>();
        AudioRoutine nameOnly = CreateFocusRoutine("name-only");
        nameOnly.TriggerAppPath = @"C:\Apps\Target.exe";
        using var coordinator = new ApplicationTriggerCoordinator(
            [CreateFocusRoutine("exact-path"), nameOnly],
            (routine, _, _) =>
            {
                executions.Enqueue(routine.Id);
                return Task.CompletedTask;
            }, Logger.Instance, monitor);

        coordinator.Start();
        monitor.RaiseFocused(new WindowFocusEventArgs(42, "Target", executablePath, "Window"));
        await WaitForFocusWorkerAsync(coordinator);

        Assert.Equal(matchesExactTarget ? ["exact-path", "name-only"] : [], executions.ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WindowFocus_WhenMonitoringChangesDuringExecution_DrainsNewGenerationAndSkipsStaleRoutines(bool restart)
    {
        var monitor = new FakeWindowFocusMonitor();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var executions = new System.Collections.Concurrent.ConcurrentQueue<string>();
        AudioRoutine[] routines = [CreateFocusRoutine("first"), CreateFocusRoutine("stale")];
        using var coordinator = new ApplicationTriggerCoordinator(
            routines,
            async (routine, _, _) =>
            {
                executions.Enqueue(routine.Id);
                if (routine.Id == "first")
                {
                    entered.TrySetResult();
                    await release.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
                }
                else if (routine.Id == "current")
                {
                    completed.TrySetResult();
                }
            },
            Logger.Instance, monitor, routineSnapshotProvider: () => Volatile.Read(ref routines));

        coordinator.Start();
        monitor.RaiseFocused(new WindowFocusEventArgs(42, "Target", @"C:\Apps\Target.exe", "Initial"));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Volatile.Write(ref routines, [CreateFocusRoutine("current")]);
            if (restart)
            {
                coordinator.Stop();
                coordinator.Start();
            }
            else
            {
                coordinator.RefreshRoutines();
            }

            monitor.RaiseFocused(new WindowFocusEventArgs(42, "Target", @"C:\Apps\Target.exe", "Current"));
        }
        finally
        {
            release.TrySetResult();
        }

        await completed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(["first", "current"], [.. executions]);
    }

    [Theory]
    [InlineData("Music", "Music Video", "Music News", 1)]
    [InlineData("Music", "Music Video", "Stopped", 1)]
    [InlineData("Music News 1", "Music News 2", "Music News 2", 2)]
    public async Task DelayedFocus_IgnoresUnrelatedAppsAndCancelsOnMatchOrWindowChanges(
        string initial, string unchanged, string changed, int window)
    {
        var monitor = new FakeWindowFocusMonitor();
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delayed = CreateFocusRoutine("delayed");
        delayed.ApplicationTriggerTitlePattern = "Music";
        delayed.TriggerDelaySeconds = 3;
        var otherApp = CreateFocusRoutine("unrelated");
        otherApp.TriggerAppPath = @"C:\Apps\Other.exe";
        otherApp.ApplicationTriggerTitlePattern = "Video";
        var peer = CreateFocusRoutine("peer");
        peer.ApplicationTriggerTitlePattern = "News";
        using var coordinator = new ApplicationTriggerCoordinator([delayed, otherApp, peer], async (routine, _, token) =>
        {
            if (routine.Id != delayed.Id) return;
            started.TrySetResult(token);
            await release.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            token.ThrowIfCancellationRequested();
        }, Logger.Instance, monitor);
        coordinator.Start();
        monitor.RaiseFocused(new(42, "Target", delayed.TriggerAppPath, initial, windowHandle: 1));
        try
        {
            var token = await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            // Native title events are delivered before resolving the process name.
            monitor.RaiseFocused(new(42, "", "", unchanged, isTitleChange: true, windowHandle: 1));
            Assert.False(token.IsCancellationRequested);
            monitor.RaiseFocused(new(42, "Target", delayed.TriggerAppPath, changed, isTitleChange: true, windowHandle: window));
            Assert.True(token.IsCancellationRequested);
        }
        finally { release.TrySetResult(); }
    }

    [Fact]
    public async Task TitleChanges_RetainMatchingActivationAndReevaluateChangedTitle()
    {
        var monitor = new FakeWindowFocusMonitor();
        var initial = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var events = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var reevaluated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int snapshots = 0;
        AudioRoutine music = CreateFocusRoutine("music");
        music.ApplicationTriggerTitlePattern = "Music";
        music.ApplicationTriggerTitleMatchMode = ApplicationTriggerTitleMatchMode.Contains;
        AudioRoutine other = CreateFocusRoutine("other");
        other.ApplicationTriggerTitlePattern = "Other";
        other.ApplicationTriggerTitleMatchMode = ApplicationTriggerTitleMatchMode.Contains;
        using var coordinator = new ApplicationTriggerCoordinator([music, other], (routine, _, _) =>
        {
            events.Enqueue("start:" + routine.Id);
            if (routine.Id == "music") initial.TrySetResult();
            else completed.TrySetResult();
            return Task.CompletedTask;
        }, Logger.Instance, monitor, routineSnapshotProvider: () =>
        {
            if (Interlocked.Increment(ref snapshots) >= 3) reevaluated.TrySetResult();
            return [music, other];
        }, deactivateRoutine: (routine, _) =>
        {
            events.Enqueue("end:" + routine.Id);
            return Task.CompletedTask;
        });
        coordinator.Start();
        monitor.RaiseFocused(new(42, "Target", @"C:\Apps\Target.exe", "Music - One", windowHandle: 1));
        await initial.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        monitor.RaiseFocused(new(42, "Target", @"C:\Apps\Target.exe", "Music - Two", isTitleChange: true, windowHandle: 1));
        await reevaluated.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        monitor.RaiseFocused(new(42, "Target", @"C:\Apps\Target.exe", "Other", isTitleChange: true, windowHandle: 1));
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(["start:music", "end:music", "start:other"], [.. events]);
    }

    [Fact]
    public async Task TitleChangeBurst_CoalescesWhileActivationIsBusy()
    {
        var monitor = new FakeWindowFocusMonitor();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var events = new System.Collections.Concurrent.ConcurrentQueue<string>();
        AudioRoutine first = CreateFocusRoutine("first");
        first.ApplicationTriggerTitlePattern = "Initial";
        first.ApplicationTriggerTitleMatchMode = ApplicationTriggerTitleMatchMode.Exact;
        AudioRoutine stale = first.Clone();
        stale.Id = "stale";
        stale.ApplicationTriggerTitlePattern = "Intermediate";
        AudioRoutine final = first.Clone();
        final.Id = "final";
        final.ApplicationTriggerTitlePattern = "Final";
        CancellationToken initialToken = default;
        using var coordinator = new ApplicationTriggerCoordinator([first, stale, final], async (routine, _, token) =>
        {
            events.Enqueue(routine.Id);
            if (routine.Id == "first")
            {
                initialToken = token;
                entered.TrySetResult();
                await release.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            }
            if (routine.Id == "final") completed.TrySetResult();
        }, Logger.Instance, monitor);
        coordinator.Start();
        monitor.RaiseFocused(new(42, "Target", @"C:\Apps\Target.exe", "Initial", windowHandle: 1));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            for (int i = 0; i < 100; i++)
                monitor.RaiseFocused(new(42, "Target", @"C:\Apps\Target.exe", "Intermediate" + i, isTitleChange: true, windowHandle: 1));
            monitor.RaiseFocused(new(42, "Target", @"C:\Apps\Target.exe", "Intermediate", isTitleChange: true, windowHandle: 1));
            monitor.RaiseFocused(new(42, "Target", @"C:\Apps\Target.exe", "Final", isTitleChange: true, windowHandle: 1));
            Assert.False(initialToken.IsCancellationRequested);
        }
        finally { release.TrySetResult(); }
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(["first", "final"], [.. events]);
    }

    [Fact]
    public async Task Dispose_DuringFocusExecution_PreventsRemainingActionsAndMonitorRestart()
    {
        var monitor = new FakeWindowFocusMonitor();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int executions = 0;
        using var coordinator = new ApplicationTriggerCoordinator(
            [CreateFocusRoutine("first"), CreateFocusRoutine("stale")],
            async (_, _, _) =>
            {
                Interlocked.Increment(ref executions);
                entered.TrySetResult();
                await release.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            }, Logger.Instance, monitor);

        coordinator.Start();
        monitor.RaiseFocused(new WindowFocusEventArgs(42, "Target", @"C:\Apps\Target.exe", "Initial"));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            coordinator.Dispose();
            coordinator.RefreshRoutines();
        }
        finally
        {
            release.TrySetResult();
        }

        await TestExecutionGuards.WaitUntilAsync(
            () => !TestPrivateAccess.GetField<bool>(coordinator, "_focusWorkerRunning"),
            "Focus worker did not finish after disposal.");
        Assert.Equal(1, Volatile.Read(ref executions));
        Assert.Equal(1, monitor.StartCallCount);
    }

    [Theory]
    [InlineData(@"^\d+$", @"^\D+$", "123")]
    [InlineData(@"^\w+$", @"^\W+$", "word")]
    [InlineData(@"^\s+$", @"^\S+$", " ")]
    public void MatchesTitlePattern_RegexCache_PreservesCaseSensitiveEscapeSyntax(string matchingPattern, string oppositePattern, string title)
    {
        using var coordinator = new ApplicationTriggerCoordinator([], (_, _, _) => Task.CompletedTask, Logger.Instance, new FakeWindowFocusMonitor());
        AudioRoutine routine = CreateFocusRoutine("regex");
        routine.ApplicationTriggerTitleMatchMode = ApplicationTriggerTitleMatchMode.Regex;
        routine.ApplicationTriggerTitlePattern = matchingPattern;
        Assert.True(coordinator.MatchesTitlePatternForTests(routine, title));
        routine.ApplicationTriggerTitlePattern = oppositePattern;
        Assert.False(coordinator.MatchesTitlePatternForTests(routine, title));
        routine.ApplicationTriggerTitlePattern = matchingPattern;
        Assert.True(coordinator.MatchesTitlePatternForTests(routine, title));
    }

    private static AudioRoutine CreateFocusRoutine(string id) => new()
    {
        Id = id,
        Enabled = true,
        TriggerKind = RoutineTriggerKind.Application,
        ApplicationTriggerMode = ApplicationTriggerMode.ProcessFocus,
        TriggerAppPath = @"C:\Apps\Target.exe",
        OutputDeviceId = "output",
    };

    [Fact]
    public void Start_DoesNotStartWithoutProcessFocusRoutines()
    {
        var monitor = new FakeWindowFocusMonitor();
        List<AudioRoutine> routines =
        [
            new()
            {
                Id = "routine-1",
                Name = "Spotify Launch",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.Application,
                ApplicationTriggerMode = ApplicationTriggerMode.AppLaunch,
                TriggerAppPath = @"C:\Apps\Spotify\Spotify.exe",
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers"
            }
        ];

        using var coordinator = new ApplicationTriggerCoordinator(routines, (_, _, _) => Task.CompletedTask, Logger.Instance, monitor);

        coordinator.Start();

        Assert.Equal(0, monitor.StartCallCount);
    }

    [Fact]
    public async Task WindowFocus_MatchesExecutablePath_AndSkipsDuplicateSameFocusEvent()
    {
        var monitor = new FakeWindowFocusMonitor();
        var executions = new List<(string RoutineId, int ProcessId)>();
        var executed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        List<AudioRoutine> routines =
        [
            new()
            {
                Id = "routine-1",
                Name = "Spotify Focus",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.Application,
                ApplicationTriggerMode = ApplicationTriggerMode.ProcessFocus,
                TriggerAppPath = @"C:\Users\ExampleUser\AppData\Roaming\Spotify\Spotify.exe",
                ApplicationTriggerTitlePattern = "playlist",
                ApplicationTriggerTitleMatchMode = ApplicationTriggerTitleMatchMode.Contains,
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers"
            }
        ];

        using var coordinator = new ApplicationTriggerCoordinator(
            routines,
            (routine, processId, _) =>
            {
                lock (executions)
                {
                    executions.Add((routine.Id, processId));
                }

                executed.TrySetResult();
                return Task.CompletedTask;
            },
            Logger.Instance,
            monitor);

        coordinator.Start();
        Assert.Equal(1, monitor.StartCallCount);

        monitor.RaiseFocused(new WindowFocusEventArgs(
            4242,
            string.Empty,
            @"C:\Users\ExampleUser\AppData\Roaming\Spotify\Spotify.exe",
            "Spotify Premium - playlist"));

        await executed.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        monitor.RaiseFocused(new WindowFocusEventArgs(
            4242,
            "Spotify",
            @"C:\Users\ExampleUser\AppData\Roaming\Spotify\Spotify.exe",
            "Spotify Premium - playlist"));

        lock (executions)
        {
            Assert.Equal(("routine-1", 4242), Assert.Single(executions));
        }
    }

    [Fact]
    public async Task WindowFocus_WhenProcessFocusReturnsToSameProcess_TriggersAgain()
    {
        var monitor = new FakeWindowFocusMonitor();
        var executions = new List<(string RoutineId, int ProcessId)>();
        var executedTwice = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        List<AudioRoutine> routines =
        [
            new()
            {
                Id = "routine-1",
                Name = "Discord Focus",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.Application,
                ApplicationTriggerMode = ApplicationTriggerMode.ProcessFocus,
                TriggerAppPath = @"C:\Users\ExampleUser\AppData\Local\Discord\app-1.0.9235\Discord.exe",
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
                RouteToApplication = true,
            }
        ];

        using var coordinator = new ApplicationTriggerCoordinator(
            routines,
            (routine, processId, _) =>
            {
                lock (executions)
                {
                    executions.Add((routine.Id, processId));
                    if (executions.Count == 2)
                    {
                        executedTwice.TrySetResult();
                    }
                }

                return Task.CompletedTask;
            },
            Logger.Instance,
            monitor);

        coordinator.Start();

        monitor.RaiseFocused(new WindowFocusEventArgs(
            28776,
            "Discord",
            @"C:\Users\ExampleUser\AppData\Local\Discord\app-1.0.9235\Discord.exe",
            "Friends - Discord"));

        await WaitForExecutionCountAsync(executions, 1);
        await WaitForFocusWorkerAsync(coordinator);
        monitor.RaiseFocused(new WindowFocusEventArgs(
            23136,
            "explorer",
            @"C:\Windows\explorer.exe",
            string.Empty));

        await WaitForFocusWorkerAsync(coordinator);
        monitor.RaiseFocused(new WindowFocusEventArgs(
            28776,
            "Discord",
            @"C:\Users\ExampleUser\AppData\Local\Discord\app-1.0.9235\Discord.exe",
            "Friends - Discord"));

        await executedTwice.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        lock (executions)
        {
            Assert.Equal([("routine-1", 28776), ("routine-1", 28776)], executions);
        }
    }

    [Fact]
    public async Task WindowFocus_WhenFocusLeavesMatchedWindow_DeactivatesBeforeNextActivation()
    {
        var monitor = new FakeWindowFocusMonitor();
        var transitions = new List<string>();
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        AudioRoutine routine = new()
        {
            Id = "routine-1",
            Name = "Focused app",
            Enabled = true,
            TriggerKind = RoutineTriggerKind.Application,
            ApplicationTriggerMode = ApplicationTriggerMode.ProcessFocus,
            TriggerAppPath = @"C:\Apps\Target.exe",
            OutputDeviceId = "out-1",
        };

        using var coordinator = new ApplicationTriggerCoordinator(
            [routine],
            (matchedRoutine, processId, _) =>
            {
                lock (transitions)
                {
                    transitions.Add($"activate:{matchedRoutine.Id}:{processId}");
                }

                return Task.CompletedTask;
            },
            Logger.Instance,
            monitor,
            (matchedRoutine, processId) =>
            {
                lock (transitions)
                {
                    transitions.Add($"deactivate:{matchedRoutine.Id}:{processId}");
                }

                completed.TrySetResult();
                return Task.CompletedTask;
            });
        coordinator.Start();

        monitor.RaiseFocused(new WindowFocusEventArgs(42, "Target", @"C:\Apps\Target.exe", "Target"));
        await WaitForFocusWorkerAsync(coordinator);
        monitor.RaiseFocused(new WindowFocusEventArgs(84, "explorer", @"C:\Windows\explorer.exe", string.Empty));

        await completed.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        lock (transitions)
        {
            Assert.Equal(["activate:routine-1:42", "deactivate:routine-1:42"], transitions);
        }
    }

    [Fact]
    public async Task WindowFocus_MatchesPackagedAppByExecutablePath()
    {
        var monitor = new FakeWindowFocusMonitor();
        var executed = new TaskCompletionSource<(string RoutineId, int ProcessId)>(TaskCreationOptions.RunContinuationsAsynchronously);
        List<AudioRoutine> routines =
        [
            new()
            {
                Id = "routine-1",
                Name = "Spotify Store",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.Application,
                ApplicationTriggerMode = ApplicationTriggerMode.ProcessFocus,
                TriggerAppPath = "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify",
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers"
            }
        ];

        using var coordinator = new ApplicationTriggerCoordinator(
            routines,
            (routine, processId, _) =>
            {
                executed.TrySetResult((routine.Id, processId));
                return Task.CompletedTask;
            },
            Logger.Instance,
            monitor, getAppUserModelId: _ => null);

        coordinator.Start();

        monitor.RaiseFocused(new WindowFocusEventArgs(
            3131,
            "Spotify",
            @"C:\Program Files\WindowsApps\SpotifyAB.SpotifyMusic_1.0.0.0_x64__zpdnekdrzrea0\Spotify.exe",
            "Spotify"));

        (string RoutineId, int ProcessId) result = await executed.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        Assert.Equal(("routine-1", 3131), result);
    }

    [Fact]
    public async Task WindowFocus_MatchesSteamWebHelper_WhenTargetIsSteamExe()
    {
        var monitor = new FakeWindowFocusMonitor();
        var executed = new TaskCompletionSource<(string RoutineId, int ProcessId)>(TaskCreationOptions.RunContinuationsAsynchronously);
        List<AudioRoutine> routines =
        [
            new()
            {
                Id = "routine-1",
                Name = "Steam Focus",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.Application,
                ApplicationTriggerMode = ApplicationTriggerMode.ProcessFocus,
                TriggerAppPath = @"C:\Program Files (x86)\Steam\steam.exe",
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers"
            }
        ];

        using var coordinator = new ApplicationTriggerCoordinator(
            routines,
            (routine, processId, _) =>
            {
                executed.TrySetResult((routine.Id, processId));
                return Task.CompletedTask;
            },
            Logger.Instance,
            monitor);

        coordinator.Start();

        monitor.RaiseFocused(new WindowFocusEventArgs(
            6672,
            "steamwebhelper",
            @"C:\Program Files (x86)\Steam\bin\cef\cef.win7x64\steamwebhelper.exe",
            "Steam"));

        (string RoutineId, int ProcessId) result = await executed.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        Assert.Equal(("routine-1", 6672), result);
    }

    [Fact]
    public async Task WindowFocus_MatchesSquirrelAppExe_WhenTargetIsUpdateExe()
    {
        var monitor = new FakeWindowFocusMonitor();
        var executed = new TaskCompletionSource<(string RoutineId, int ProcessId)>(TaskCreationOptions.RunContinuationsAsynchronously);
        List<AudioRoutine> routines =
        [
            new()
            {
                Id = "routine-1",
                Name = "Discord Focus",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.Application,
                ApplicationTriggerMode = ApplicationTriggerMode.ProcessFocus,
                TriggerAppPath = @"C:\Users\ExampleUser\AppData\Local\Discord\Update.exe",
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers"
            }
        ];

        using var coordinator = new ApplicationTriggerCoordinator(
            routines,
            (routine, processId, _) =>
            {
                executed.TrySetResult((routine.Id, processId));
                return Task.CompletedTask;
            },
            Logger.Instance,
            monitor);

        coordinator.Start();

        monitor.RaiseFocused(new WindowFocusEventArgs(
            3528,
            "Discord",
            @"C:\Users\ExampleUser\AppData\Local\Discord\app-1.0.9236\Discord.exe",
            "@ExampleUser - Discord"));

        (string RoutineId, int ProcessId) result = await executed.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        Assert.Equal(("routine-1", 3528), result);
    }

    [Fact]
    public void MatchesTitlePattern_LongWildcardTreatsPastedTitleAsLiteralText()
    {
        using var coordinator = new ApplicationTriggerCoordinator(
            [],
            (_, _, _) => Task.CompletedTask,
            Logger.Instance,
            new FakeWindowFocusMonitor());
        string prefix = new string('a', 5000) + " [1].";
        var routine = new AudioRoutine
        {
            TriggerKind = RoutineTriggerKind.Application,
            ApplicationTriggerMode = ApplicationTriggerMode.ProcessFocus,
            ApplicationTriggerTitlePattern = prefix + "*",
            ApplicationTriggerTitleMatchMode = ApplicationTriggerTitleMatchMode.Wildcard,
        };

        Assert.True(coordinator.MatchesTitlePatternForTests(routine, prefix + "Browser"));
        Assert.False(coordinator.MatchesTitlePatternForTests(routine, prefix[..^4] + "1xBrowser"));
    }

    [Fact]
    public void MatchesTitlePattern_PathologicalRegex_ReturnsFalse()
    {
        using var coordinator = new ApplicationTriggerCoordinator(
            [],
            (_, _, _) => Task.CompletedTask,
            Logger.Instance,
            new FakeWindowFocusMonitor());
        var routine = new AudioRoutine
        {
            TriggerKind = RoutineTriggerKind.Application,
            ApplicationTriggerMode = ApplicationTriggerMode.ProcessFocus,
            ApplicationTriggerTitlePattern = "(a+)+$",
            ApplicationTriggerTitleMatchMode = ApplicationTriggerTitleMatchMode.Regex,
        };
        string windowTitle = new string('a', 20_000) + "!";

        bool matched = coordinator.MatchesTitlePatternForTests(routine, windowTitle);

        Assert.False(matched);
    }

    [Fact]
    public void WindowFocus_RacingWithDispose_DoesNotReadDisposedShutdownTokenSource()
    {
        for (int iteration = 0; iteration < 100; iteration++)
        {
            var monitor = new FakeWindowFocusMonitor();
            var routine = new AudioRoutine
            {
                Id = $"routine-{iteration}",
                Name = "Focus race",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.Application,
                ApplicationTriggerMode = ApplicationTriggerMode.ProcessFocus,
                TriggerAppPath = @"C:\Apps\Target.exe",
            };
            var coordinator = new ApplicationTriggerCoordinator(
                [routine],
                (_, _, _) => Task.CompletedTask,
                Logger.Instance,
                monitor);
            coordinator.Start();
            Exception? focusException = null;

            Parallel.Invoke(
                () =>
                {
                    try
                    {
                        monitor.RaiseFocused(new WindowFocusEventArgs(
                            Environment.ProcessId,
                            "Target",
                            @"C:\Apps\Target.exe",
                            $"Target {iteration}"));
                    }
                    catch (Exception ex)
                    {
                        focusException = ex;
                    }
                },
                coordinator.Dispose);

            Assert.Null(focusException);
        }
    }

    [Theory]
    [InlineData("Spotify - Daily Mix", "Spotify*", true)]
    [InlineData("Discord", "Spot?fy", false)]
    public void MatchesTitlePattern_Wildcard_UsesExpectedMatching(
        string windowTitle,
        string pattern,
        bool expected)
    {
        using var coordinator = new ApplicationTriggerCoordinator(
            [],
            (_, _, _) => Task.CompletedTask,
            Logger.Instance,
            new FakeWindowFocusMonitor());
        var routine = new AudioRoutine
        {
            TriggerKind = RoutineTriggerKind.Application,
            ApplicationTriggerMode = ApplicationTriggerMode.ProcessFocus,
            ApplicationTriggerTitlePattern = pattern,
            ApplicationTriggerTitleMatchMode = ApplicationTriggerTitleMatchMode.Wildcard,
        };

        bool matched = coordinator.MatchesTitlePatternForTests(routine, windowTitle);

        Assert.Equal(expected, matched);
    }

    private static Task WaitForFocusWorkerAsync(ApplicationTriggerCoordinator coordinator)
    {
        Lock sync = TestPrivateAccess.GetField<Lock>(coordinator, "_lock");
        return TestExecutionGuards.WaitUntilAsync(() =>
        {
            lock (sync) return !TestPrivateAccess.GetField<bool>(coordinator, "_focusWorkerRunning");
        }, "Focus worker did not finish.", TimeSpan.FromSeconds(10));
    }

    private sealed class FakeWindowFocusMonitor : IWindowFocusMonitor
    {
        public event EventHandler<WindowFocusEventArgs>? WindowFocused;

        public int StartCallCount { get; private set; }

        public int StopCallCount { get; private set; }
        public WindowFocusMonitorStartResult StartResult { get; set; } = new(true);

        public WindowFocusMonitorStartResult Start()
        {
            StartCallCount++;
            return StartResult;
        }

        public void Stop()
        {
            StopCallCount++;
        }

        public void RaiseFocused(WindowFocusEventArgs args)
        {
            WindowFocused?.Invoke(this, args);
        }

        public void Dispose()
        {
        }
    }

    private static async Task WaitForExecutionCountAsync(List<(string RoutineId, int ProcessId)> executions, int expectedCount)
    {
        await TestExecutionGuards.WaitUntilAsync(
            () =>
            {
                lock (executions)
                {
                    return executions.Count >= expectedCount;
                }
            },
            $"Timed out waiting for {expectedCount} execution(s).",
            timeout: TimeSpan.FromSeconds(10));
    }

}
