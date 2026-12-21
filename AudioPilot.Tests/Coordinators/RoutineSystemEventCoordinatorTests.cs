using AudioPilot.Coordinators;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using AudioPilot.Tests.TestDoubles;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.Coordinators;

public sealed class RoutineSystemEventCoordinatorTests
{
    [Fact]
    public async Task ResumeRefreshesEachRequiredDirectionOncePerProbe()
    {
        var routine = Routine(RoutineTriggerKind.SystemResume);
        routine.OutputDeviceId = "speaker";
        routine.CommunicationsOutput = new() { Id = "headset" };
        routine.InputDeviceId = "mic";
        int outputs = 0, inputs = 0, actions = 0;
        using var coordinator = new RoutineSystemEventCoordinator(() => [routine], playback =>
        {
            if (!playback) return ++inputs == 1 ? [] : [new() { Id = "mic" }];
            outputs++;
            return [new() { Id = "speaker" }, new() { Id = "headset" }];
        }, (_, _) => { actions++; return Task.CompletedTask; }, Logger.Instance,
            TestContext.Current.CancellationToken, (_, _) => Task.CompletedTask);
        coordinator.BeginResume(1);
        coordinator.CompleteRecovery(1);
        await coordinator.DrainAsync();
        Assert.Equal((2, 2, 1), (outputs, inputs, actions));
    }

    [Fact]
    public async Task RepeatedLockNotificationDoesNotRunTwiceBeforeUnlock()
    {
        int calls = 0;
        var routine = Routine(RoutineTriggerKind.SessionLock);
        using var coordinator = new RoutineSystemEventCoordinator(() => [routine], _ => [],
            (_, _) => { calls++; return Task.CompletedTask; }, Logger.Instance,
            TestContext.Current.CancellationToken, (_, _) => Task.CompletedTask);
        coordinator.LockSession(triggerRoutines: true);
        await coordinator.DrainAsync();
        coordinator.LockSession(triggerRoutines: true);
        await coordinator.DrainAsync();
        Assert.Equal(1, calls);
        coordinator.Unlock();
        await coordinator.DrainAsync();
        coordinator.LockSession(triggerRoutines: true);
        await coordinator.DrainAsync();
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData("snapshot")]
    [InlineData("recheck")]
    [InlineData("device")]
    public async Task TransientDiscoveryFailuresRecoverWithoutConsumingOrDuplicatingTheWake(string phase)
    {
        int snapshots = 0, failures = 0, actions = 0;
        var routine = Routine(RoutineTriggerKind.SessionUnlock, RoutineTriggerKind.SystemResume);
        routine.OutputDeviceId = "out";
        using var coordinator = new RoutineSystemEventCoordinator(() =>
        {
            snapshots++;
            if (failures < 2 && (phase == "snapshot" || phase == "recheck" && snapshots > 1))
            { failures++; throw new IOException("Temporary settings discovery failure."); }
            return [routine];
        }, _ =>
        {
            if (phase == "device" && failures++ < 2) throw new IOException("Audio is recovering.");
            return [new() { Id = "out" }];
        }, (_, _) => { actions++; return Task.CompletedTask; }, Logger.Instance, TestContext.Current.CancellationToken,
            (_, token) => { token.ThrowIfCancellationRequested(); return Task.CompletedTask; });
        coordinator.Suspend(); coordinator.BeginResume(1); coordinator.Unlock(); coordinator.CompleteRecovery(1);
        await coordinator.DrainAsync();
        coordinator.Unlock();
        await coordinator.DrainAsync();
        Assert.Equal(1, actions);
        Assert.True(snapshots >= 2);
    }

    [Theory]
    [InlineData(false, 3)]
    [InlineData(true, 21)]
    public async Task PersistentDiscoveryFailureHasABoundedRetryBudgetAndDoesNotExecute(bool devicesFail, int maximumReads)
    {
        int reads = 0, actions = 0;
        var routine = Routine(RoutineTriggerKind.SessionUnlock);
        routine.OutputDeviceId = "out";
        using var coordinator = new RoutineSystemEventCoordinator(() =>
        {
            if (!devicesFail) { reads++; throw new IOException("Settings unavailable."); }
            return [routine];
        }, _ => { reads++; throw new IOException("Devices unavailable."); },
            (_, _) => { actions++; return Task.CompletedTask; }, Logger.Instance, TestContext.Current.CancellationToken, (_, _) => Task.CompletedTask);
        coordinator.Unlock();
        await coordinator.DrainAsync();
        Assert.InRange(reads, 2, maximumReads);
        Assert.Equal(0, actions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SnapshotRetryDoesNotSurvivePauseOrShutdown(bool shutdown)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var retrying = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var routine = Routine(RoutineTriggerKind.SessionUnlock);
        int reads = 0, actions = 0;
        using var coordinator = new RoutineSystemEventCoordinator(() =>
        {
            if (++reads == 1) throw new IOException("Temporary snapshot failure.");
            return [routine];
        }, _ => [], (_, _) => { actions++; return Task.CompletedTask; }, Logger.Instance, lifetime.Token,
            async (ms, token) => { if (ms == 500) { retrying.SetResult(); await release.Task.WaitAsync(token); } });
        coordinator.Unlock();
        try
        {
            await retrying.Task.WaitAsync(TestContext.Current.CancellationToken);
            if (shutdown) lifetime.Cancel();
            else { coordinator.SetAutomaticPaused(true); coordinator.SetAutomaticPaused(false); }
        }
        finally { release.TrySetResult(); }
        await coordinator.DrainAsync();
        Assert.Equal(1, reads);
        Assert.Equal(0, actions);
    }

    [Fact]
    public async Task PauseDiscardsPendingWakeEvents_AndLaterWakeStillWorks()
    {
        int calls = 0;
        var routine = Routine(RoutineTriggerKind.SystemResume);
        using var coordinator = new RoutineSystemEventCoordinator(() => [routine], _ => [], (_, _) => { calls++; return Task.CompletedTask; },
            Logger.Instance, TestContext.Current.CancellationToken, (_, _) => Task.CompletedTask);
        coordinator.Suspend();
        coordinator.BeginResume(1);
        coordinator.SetAutomaticPaused(true);
        coordinator.CompleteRecovery(1);
        coordinator.SetAutomaticPaused(false);
        await coordinator.DrainAsync();
        Assert.Equal(0, calls);
        coordinator.Suspend();
        coordinator.BeginResume(2);
        coordinator.CompleteRecovery(2);
        await coordinator.DrainAsync();
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task LockDuringRecovery_DiscardsPendingUnlockAndResume()
    {
        int calls = 0;
        var routine = Routine(RoutineTriggerKind.SessionUnlock, RoutineTriggerKind.SystemResume);
        using var coordinator = new RoutineSystemEventCoordinator(() => [routine], _ => [], (_, _) => { calls++; return Task.CompletedTask; },
            Logger.Instance, TestContext.Current.CancellationToken, (_, _) => Task.CompletedTask);
        coordinator.Suspend(); coordinator.BeginResume(1); coordinator.Unlock(); coordinator.LockSession();
        coordinator.CompleteRecovery(1); await coordinator.DrainAsync();
        Assert.Equal(0, calls);
        coordinator.Unlock(); await coordinator.DrainAsync();
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task LockDuringRecoveryBeforeUnlock_PreservesPendingSystemResume()
    {
        int calls = 0;
        var routine = Routine(RoutineTriggerKind.SystemResume);
        using var coordinator = new RoutineSystemEventCoordinator(() => [routine], _ => [], (_, _) => { calls++; return Task.CompletedTask; },
            Logger.Instance, TestContext.Current.CancellationToken, (_, _) => Task.CompletedTask);
        coordinator.Suspend();
        coordinator.BeginResume(1);
        coordinator.LockSession();
        coordinator.CompleteRecovery(1);
        await coordinator.DrainAsync();
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task NewResumeCycle_IgnoresOldRecoveryCompletion()
    {
        int calls = 0;
        var routine = Routine(RoutineTriggerKind.SystemResume);
        using var coordinator = new RoutineSystemEventCoordinator(() => [routine], _ => [], (_, _) => { calls++; return Task.CompletedTask; },
            Logger.Instance, TestContext.Current.CancellationToken, (_, _) => Task.CompletedTask);
        coordinator.Suspend(); coordinator.BeginResume(1);
        coordinator.Suspend(); coordinator.BeginResume(2);
        coordinator.CompleteRecovery(1);
        await coordinator.DrainAsync();
        Assert.Equal(0, calls);
        coordinator.CompleteRecovery(2);
        await coordinator.DrainAsync();
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WakeCycle_CoalescesUnlockAndResumeAfterRecovery(bool unlockFirst)
    {
        var routine = Routine(RoutineTriggerKind.SessionUnlock, RoutineTriggerKind.SystemResume);
        int calls = 0;
        using var coordinator = new RoutineSystemEventCoordinator(() => [routine], _ => [], (_, _) => { calls++; return Task.CompletedTask; },
            Logger.Instance, TestContext.Current.CancellationToken, (_, token) => Task.CompletedTask);
        coordinator.Suspend();
        if (unlockFirst) coordinator.Unlock();
        coordinator.BeginResume(1);
        if (!unlockFirst) coordinator.Unlock();
        await coordinator.DrainAsync();
        Assert.Equal(0, calls);
        coordinator.CompleteRecovery(1);
        await coordinator.DrainAsync();
        Assert.Equal(1, calls);
        coordinator.BeginResume(1); coordinator.CompleteRecovery(1); coordinator.Unlock();
        await coordinator.DrainAsync();
        Assert.Equal(1, calls);
        coordinator.Suspend(); coordinator.BeginResume(2); coordinator.CompleteRecovery(2);
        await coordinator.DrainAsync();
        coordinator.Unlock();
        await coordinator.DrainAsync();
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Unlock_ExecutesAgainOnlyAfterAnotherLock()
    {
        int calls = 0;
        var routine = Routine(RoutineTriggerKind.SessionUnlock);
        using var coordinator = new RoutineSystemEventCoordinator(() => [routine], _ => [], (_, _) => { calls++; return Task.CompletedTask; },
            Logger.Instance, TestContext.Current.CancellationToken, (_, _) => Task.CompletedTask);
        coordinator.Unlock(); await coordinator.DrainAsync();
        coordinator.Unlock(); await coordinator.DrainAsync();
        Assert.Equal(1, calls);
        coordinator.LockSession(); coordinator.Unlock(); await coordinator.DrainAsync();
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData("ready")]
    [InlineData("edited")]
    [InlineData("disabled")]
    [InlineData("shutdown")]
    [InlineData("suspend")]
    public async Task WaitingForTargets_RechecksConfigurationAndCancellation(string outcome)
    {
        using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool present = false;
        int calls = 0;
        var routine = Routine(RoutineTriggerKind.SessionUnlock);
        routine.CommunicationsInput = new() { Id = "old", StableId = "stable", Playback = false };
        using var coordinator = new RoutineSystemEventCoordinator(() => [routine], playback =>
            !playback && present ? [new() { Id = "new", StableId = "stable" }] : [], (_, _) => { calls++; return Task.CompletedTask; },
            Logger.Instance, shutdown.Token, async (milliseconds, token) =>
            {
                if (milliseconds != 500) return;
                waiting.TrySetResult();
                await release.Task.WaitAsync(token);
            });
        coordinator.Unlock();
        await waiting.Task.WaitAsync(TestContext.Current.CancellationToken);
        switch (outcome)
        {
            case "edited": routine.InputMuteAction = RoutineMuteAction.Mute; break;
            case "disabled": routine.Enabled = false; break;
            case "shutdown": shutdown.Cancel(); break;
            case "suspend": coordinator.Suspend(); break;
        }
        present = true;
        release.SetResult();
        await coordinator.DrainAsync();
        Assert.Equal(outcome == "ready" ? 1 : 0, calls);
    }

    [Fact]
    public async Task ReadinessIsBounded_AndOneFailureDoesNotBlockOtherRoutines()
    {
        var first = Routine(RoutineTriggerKind.SystemResume);
        first.OutputDeviceId = "missing";
        var second = Routine(RoutineTriggerKind.SystemResume);
        int polls = 0;
        int calls = 0;
        using var coordinator = new RoutineSystemEventCoordinator(() => [first, second], _ => [], (routine, _) =>
        {
            calls++;
            if (routine.Id == first.Id) throw new InvalidOperationException("Disconnected");
            return Task.CompletedTask;
        }, Logger.Instance, TestContext.Current.CancellationToken, (ms, _) => { if (ms == 500) polls++; return Task.CompletedTask; });
        coordinator.BeginResume(1); coordinator.CompleteRecovery(1);
        await coordinator.DrainAsync();
        Assert.Equal(20, polls);
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeviceReadinessWakesOnNotificationOrFallback_AndPreservesWakeOrder(bool notify)
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        using var clock = new ManualTimeProvider();
        var first = Routine(RoutineTriggerKind.SystemResume, RoutineTriggerKind.SessionUnlock);
        first.OutputDeviceId = "headset";
        var second = Routine(RoutineTriggerKind.SystemResume);
        int ready = 0;
        List<string> runs = [];
        CancellationToken token = TestContext.Current.CancellationToken;
        using var coordinator = new RoutineSystemEventCoordinator(() => [first, second], _ =>
            Volatile.Read(ref ready) != 0 ? [new() { Id = "headset" }] : [], (routine, _) =>
            {
                runs.Add(routine.Id);
                return Task.CompletedTask;
            }, Logger.Instance, token, (_, _) => Task.CompletedTask, audio, clock);

        coordinator.BeginResume(1);
        coordinator.Unlock();
        coordinator.CompleteRecovery(1);
        await clock.WaitForTimerAsync();
        Assert.Empty(runs);
        Volatile.Write(ref ready, 1);
        if (notify) audio.RaiseDeviceStateChangedForTests();
        else clock.Advance(TimeSpan.FromMilliseconds(500));
        await coordinator.DrainAsync().WaitAsync(TimeSpan.FromSeconds(5), token);

        coordinator.BeginResume(1);
        coordinator.Unlock();
        coordinator.CompleteRecovery(1);
        await coordinator.DrainAsync().WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.Equal([first.Id, second.Id], runs);
        Assert.Equal(notify ? TimeSpan.Zero : TimeSpan.FromMilliseconds(500), clock.GetElapsedTime(0));
        Assert.False(clock.HasActiveTimer);
    }

    [Theory]
    [InlineData(RoutineTriggerKind.SessionUnlock, "Windows unlock")]
    [InlineData(RoutineTriggerKind.SessionLock, "Windows lock")]
    [InlineData(RoutineTriggerKind.SystemResume, "Resume from sleep")]
    public void Editor_PreservesSystemEventAndDoesNotOfferStatefulRestoration(RoutineTriggerKind kind, string label)
    {
        var routine = Routine(kind);
        using var editor = new RoutineEditorViewModel([], [], routine, preloadNetworks: false);
        Assert.Equal(label, editor.SelectedTriggerMode);
        Assert.True(editor.IsSystemEventTriggerSelected);
        Assert.False(editor.IsStatefulTriggerSelected);
        Assert.Null(editor.Validate());
        Assert.Equal(kind, Assert.Single(editor.BuildRoutine().Triggers).Kind);
        Assert.Contains(label, routine.TriggerSummary);
    }

    [Fact]
    public async Task ConsecutiveBeginResumeWithoutSuspend_ReExecutesSystemResumeRoutine()
    {
        int calls = 0;
        var routine = Routine(RoutineTriggerKind.SystemResume);
        using var coordinator = new RoutineSystemEventCoordinator(() => [routine], _ => [], (_, _) => { calls++; return Task.CompletedTask; },
            Logger.Instance, TestContext.Current.CancellationToken, (_, _) => Task.CompletedTask);

        coordinator.BeginResume(1);
        coordinator.CompleteRecovery(1);
        await coordinator.DrainAsync();
        Assert.Equal(1, calls);

        coordinator.BeginResume(2);
        coordinator.CompleteRecovery(2);
        await coordinator.DrainAsync();
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task LockSession_FiresSessionLockOnlyWhenRequestedAndNotRecovering()
    {
        int executions = 0;
        var lockRoutine = Routine(RoutineTriggerKind.SessionLock);

        using var coordinator = new RoutineSystemEventCoordinator(
            () => [lockRoutine],
            _ => [],
            (_, _) => { executions++; return Task.CompletedTask; },
            Logger.Instance,
            TestContext.Current.CancellationToken,
            (_, _) => Task.CompletedTask);

        coordinator.LockSession(triggerRoutines: false);
        await coordinator.DrainAsync();
        Assert.Equal(0, executions);

        coordinator.LockSession(triggerRoutines: true);
        await coordinator.DrainAsync();
        Assert.Equal(1, executions);

        coordinator.BeginResume(1);
        coordinator.LockSession(triggerRoutines: true);
        await coordinator.DrainAsync();
        Assert.Equal(1, executions);
    }

    [Fact]
    public async Task QuickUnlock_CancelsPendingSessionLock()
    {
        var lockStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowWait = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int lockExecuted = 0;
        int unlockExecuted = 0;

        var lockRoutine = Routine(RoutineTriggerKind.SessionLock);
        lockRoutine.Name = "Lock";
        var unlockRoutine = Routine(RoutineTriggerKind.SessionUnlock);
        unlockRoutine.Name = "Unlock";

        using var coordinator = new RoutineSystemEventCoordinator(
            () => [lockRoutine, unlockRoutine],
            _ => [],
            (routine, _) =>
            {
                if (routine.Name == "Lock") lockExecuted++;
                if (routine.Name == "Unlock") unlockExecuted++;
                return Task.CompletedTask;
            },
            Logger.Instance,
            TestContext.Current.CancellationToken,
            async (_, token) =>
            {
                lockStarted.TrySetResult();
                await allowWait.Task.WaitAsync(token);
            });

        coordinator.LockSession(triggerRoutines: true);
        await lockStarted.Task.WaitAsync(TestContext.Current.CancellationToken);
        coordinator.Unlock();
        allowWait.TrySetResult();
        await coordinator.DrainAsync();

        Assert.Equal(0, lockExecuted);
        Assert.Equal(1, unlockExecuted);
    }

    [Fact]
    public async Task ModernStandbyLockThenResumeThenUnlock_DoesNotDropSystemResume()
    {
        int lockExecuted = 0;
        int resumeExecuted = 0;
        int unlockExecuted = 0;

        var lockRoutine = Routine(RoutineTriggerKind.SessionLock);
        lockRoutine.Name = "Lock";
        var resumeRoutine = Routine(RoutineTriggerKind.SystemResume);
        resumeRoutine.Name = "Resume";
        var unlockRoutine = Routine(RoutineTriggerKind.SessionUnlock);
        unlockRoutine.Name = "Unlock";

        using var coordinator = new RoutineSystemEventCoordinator(
            () => [lockRoutine, resumeRoutine, unlockRoutine],
            _ => [],
            (routine, _) =>
            {
                if (routine.Name == "Lock") lockExecuted++;
                if (routine.Name == "Resume") resumeExecuted++;
                if (routine.Name == "Unlock") unlockExecuted++;
                return Task.CompletedTask;
            },
            Logger.Instance,
            TestContext.Current.CancellationToken,
            (_, _) => Task.CompletedTask);

        coordinator.LockSession(triggerRoutines: true);
        await coordinator.DrainAsync();
        Assert.Equal(1, lockExecuted);

        coordinator.BeginResume(wakeId: 1);
        coordinator.Unlock();
        coordinator.CompleteRecovery(wakeId: 1);
        await coordinator.DrainAsync();

        Assert.Equal(1, resumeExecuted);
        Assert.Equal(1, unlockExecuted);
    }

    private static AudioRoutine Routine(params RoutineTriggerKind[] kinds) => new()
    {
        Name = "System event",
        MasterVolumePercent = 50,
        Triggers = [.. kinds.Select(kind => new RoutineTrigger { Kind = kind })],
    };
}
