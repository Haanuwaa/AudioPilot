using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.Tests.TestDoubles;

namespace AudioPilot.Tests.Services.Routines;

public sealed class RoutineLifetimeServiceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ManualRoutingSupersedesOnlyItsDirectionAndInvalidatesQueuedLeaseSnapshots(bool output)
    {
        var lifetime = new RoutineLifetimeService();
        var routine = CreateRoutine("manual");
        routine.RouteToApplication = true; routine.OutputDeviceId = "out"; routine.InputDeviceId = "in";
        var before = lifetime.RegisterLease(routine, 42, false, false, false, cancellationToken: TestContext.Current.CancellationToken)!.Value.Lease;
        lifetime.MarkManualRouting(42, output, []);
        var after = Assert.Single(lifetime.GetLeases());
        Assert.Equal(output, after.OutputManuallyOverridden);
        Assert.Equal(!output, after.InputManuallyOverridden);
        Assert.False(lifetime.IsLeaseCurrent(before));
        Assert.Equal(output ? (0, 1) : (1, 0), lifetime.PendingLeaseCounts);
        Assert.Equal(RoutineActivity.Waiting, lifetime.CaptureActivity()[routine.Id]);
    }

    [Fact]
    public void LeasesRememberTheActualDeviceForEachProcessAndDirection()
    {
        var lifetime = new RoutineLifetimeService();
        var routine = CreateRoutine("remap");
        routine.RouteToApplication = true;
        routine.OutputDeviceId = "out";
        routine.InputDeviceId = "in";
        var initial = lifetime.RegisterLease(routine, 42, true, false, false, cancellationToken: TestContext.Current.CancellationToken,
            appliedDevices: ("new-out", null))!.Value.Lease;
        Assert.Equal("new-out", initial.AppliedDevice(42, true));
        lifetime.MarkLeaseProcessApplied(initial, 43, true, "child-out");
        lifetime.MarkLeaseProcessApplied(initial, 42, false, "new-in");
        var updated = Assert.Single(lifetime.GetLeases());
        Assert.Equal("new-in", updated.AppliedDevice(42, false));
        Assert.Equal("child-out", updated.AppliedDevice(43, true));
        var refreshed = lifetime.RegisterLease(routine, 42, true, false, false, cancellationToken: TestContext.Current.CancellationToken)!.Value.Lease;
        Assert.Equal("out", refreshed.AppliedDevice(42, true));
        Assert.Equal("child-out", refreshed.AppliedDevice(43, true));
        refreshed.ClearDevices(true);
        Assert.Equal("out", refreshed.AppliedDevice(43, true));
        Assert.Equal("child-out", Assert.Single(lifetime.GetLeases()).AppliedDevice(43, true));
    }

    [Fact]
    public void ManualRoutingAlsoProtectsALeaseAlreadyRemovedForQueuedRestoration()
    {
        var lifetime = new RoutineLifetimeService();
        var routine = CreateRoutine("restore");
        routine.RouteToApplication = true; routine.OutputDeviceId = "out";
        var lease = lifetime.RegisterLease(routine, 42, true, false, false, cancellationToken: TestContext.Current.CancellationToken)!.Value.Lease;
        var restoring = lifetime.RemoveLease(lease.LeaseKey, lease.Generation, retainForRestore: true)!;
        Assert.True(lifetime.HasRoutingOwnership);
        lifetime.MarkManualRouting(42, true, []);
        Assert.True(restoring.OutputManuallyOverridden);
        lifetime.CompleteRoutingRestoration(restoring);
        Assert.False(lifetime.HasRoutingOwnership);
    }

    [Fact]
    public async Task PauseCancelsQueuedAutomaticWorkAcrossResume_WhileManualWorkAndRunningActivationFinish()
    {
        var lifetime = new RoutineLifetimeService();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var routine = new AudioRoutine { Id = "active", MasterVolumePercent = 30 };
        Task<bool> active = lifetime.RunActivationAsync(routine, 0, async token =>
        {
            entered.SetResult();
            await release.Task.WaitAsync(token);
            return true;
        }, cancellationToken: TestContext.Current.CancellationToken);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        var queued = routine.Clone();
        queued.Id = "queued";
        Task<bool> pending = lifetime.RunActivationAsync(queued, 0, _ => Task.FromResult(true), cancellationToken: TestContext.Current.CancellationToken);
        try
        {
            lifetime.SetAutomaticPaused(true);
            Assert.True(lifetime.AutomaticPaused);
            lifetime.SetAutomaticPaused(false);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
            lifetime.SetAutomaticPaused(true);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => lifetime.RunActivationAsync(queued, 0, _ => Task.FromResult(true), cancellationToken: TestContext.Current.CancellationToken));
        }
        finally { release.TrySetResult(); }
        Assert.True(await active);
        Assert.True(await lifetime.RunActivationAsync(queued, 0, _ => Task.FromResult(true), isManual: true, cancellationToken: TestContext.Current.CancellationToken));
        lifetime.Stop();
    }

    [Theory]
    [InlineData(RoutineTriggerKind.Scheduled, false)]
    [InlineData(RoutineTriggerKind.Network, false)]
    [InlineData(RoutineTriggerKind.AudioPilotStartup, false)]
    [InlineData(RoutineTriggerKind.DeviceChange, false)]
    [InlineData(RoutineTriggerKind.DeviceAvailability, false)]
    [InlineData(RoutineTriggerKind.SessionUnlock, false)]
    [InlineData(RoutineTriggerKind.SystemResume, false)]
    [InlineData(RoutineTriggerKind.Scheduled, true)]
    public async Task ConfigurationChange_CancelsQueuedAutomaticWork_ButRetainsManualRequests(RoutineTriggerKind kind, bool manual)
    {
        var lifetime = new RoutineLifetimeService();
        var routine = new AudioRoutine
        {
            Id = "queued",
            MasterVolumePercent = 30,
            Triggers = [new() { Kind = kind, NetworkName = "Office", Device = new() { Id = "required" } }]
        };
        AudioRoutine trigger = Assert.Single(routine.ExpandAutomaticTriggers());
        lifetime.Synchronize([], [], [trigger]);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        AudioRoutine blocker = routine.Clone();
        blocker.Id = "blocker";
        Task<bool> owner = lifetime.RunActivationAsync(blocker, 0, async _ =>
        {
            entered.TrySetResult();
            await release.Task;
            return true;
        }, isManual: true, cancellationToken: TestContext.Current.CancellationToken);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        bool executed = false;
        Task<bool> pending = lifetime.RunActivationAsync(trigger, 0, _ => { executed = true; return Task.FromResult(true); },
            isManual: manual, cancellationToken: TestContext.Current.CancellationToken);
        lifetime.Synchronize([], [], []);
        release.TrySetResult();
        await owner;
        if (manual) Assert.True(await pending);
        else await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await pending);
        Assert.Equal(manual, executed);
        if (!manual)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => lifetime.RunActivationAsync(trigger, 0, _ => Task.FromResult(true), cancellationToken: TestContext.Current.CancellationToken));
        lifetime.Stop();
    }

    [Fact]
    public async Task ChangingOnlyTheAutomaticTriggerOptions_CancelsAnActivation()
    {
        var lifetime = new RoutineLifetimeService();
        var routine = new AudioRoutine { MasterVolumePercent = 30, Triggers = [new() { Kind = RoutineTriggerKind.Scheduled, Time = new(9, 0) }] };
        AudioRoutine trigger = Assert.Single(routine.ExpandAutomaticTriggers());
        lifetime.Synchronize([], [], [trigger]);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> activation = lifetime.RunActivationAsync(trigger, 0, async token =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
            return true;
        }, cancellationToken: TestContext.Current.CancellationToken);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        AudioRoutine changed = trigger.Clone();
        changed.ScheduleTime = new(10, 0);
        lifetime.Synchronize([], [], [changed]);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await activation.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        lifetime.Stop();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Join_RechecksRequirementsBeforeExtendingLifetimeOrRouting(bool unavailable)
    {
        var lifetime = new RoutineLifetimeService();
        AudioRoutine routine = CreateRoutine("requirements");
        routine.RouteToApplication = true;
        routine.TargetAppPath = routine.TriggerAppPath = @"C:\Apps\Player.exe";
        routine.Conditions = new() { ConnectedNetwork = "Office" };
        lifetime.Register(routine, 42, null, cancellationToken: TestContext.Current.CancellationToken);
        var operations = new RoutineReadOperations(_ => []) { GetConnectedNetworks = () => unavailable ? null : [] };
        bool joined = lifetime.TryJoinActiveRoutine(routine, 84, null, true, true, TestContext.Current.CancellationToken,
            isEligible: () => RoutineConditionEvaluator.Evaluate(routine.Conditions, operations, TestContext.Current.CancellationToken) == null);
        Assert.False(joined);
        Assert.Single(lifetime.Sessions);
        Assert.Empty(lifetime.GetLeases());
        bool restored = false;
        await lifetime.DeactivateAsync(Assert.Single(lifetime.CaptureDeactivations(static _ => true)), (_, restore) => { restored = restore; return Task.CompletedTask; });
        Assert.True(restored);
        lifetime.Stop();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeferredRouting_PreservesStableIdentityAcrossRegistrationRefreshAndEndpointChanges(bool playback)
    {
        var lifetime = new RoutineLifetimeService();
        var routine = CreateRoutine("stable");
        routine.RouteToApplication = true;
        routine.TargetAppPath = @"C:\Apps\target.exe";
        routine.OutputDeviceId = "old-output";
        routine.InputDeviceId = "old-input";
        routine.OutputDeviceStableId = "stable-output";
        routine.InputDeviceStableId = "stable-input";
        lifetime.RegisterLease(routine, 84, false, false, false, cancellationToken: TestContext.Current.CancellationToken);
        lifetime.SynchronizeLeases([routine]);
        var lease = Assert.Single(lifetime.GetLeases());
        string stableId = playback ? "stable-output" : "stable-input";
        CycleDevice[] devices = [new() { Id = "replacement", Name = "Renamed device", StableId = stableId },
            new() { Id = "unrelated", Name = "Renamed device", StableId = "different" }];
        Assert.Equal("replacement", lease.ResolveTarget(playback, devices)?.Id);
        Assert.Null(lease.ResolveTarget(playback, [.. devices, new() { Id = "ambiguous", Name = "Other", StableId = stableId }]));

        if (playback) routine.OutputDeviceStableId = "new-stable-output";
        else routine.InputDeviceStableId = "new-stable-input";
        lifetime.SynchronizeLeases([routine]);
        Assert.False(lifetime.IsLeaseCurrent(lease));
        Assert.NotEqual(lease.Generation, Assert.Single(lifetime.GetLeases()).Generation);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EndingTrigger_ReleasesTheSeparateActionTarget_WithoutOverridingOtherOwners(bool anotherOwner)
    {
        var lifetime = new RoutineLifetimeService();
        var routine = CreateRoutine("one");
        routine.TargetAppPath = "target.exe";
        routine.RouteToApplication = true;
        routine.OutputDeviceId = "out";
        routine.InputDeviceId = "in";
        var lease = lifetime.RegisterLease(routine, 84, true, true, true, cancellationToken: TestContext.Current.CancellationToken)!.Value.Lease;
        lifetime.Register(routine, 42, null, routingLease: lease, cancellationToken: TestContext.Current.CancellationToken);
        if (anotherOwner)
        {
            var other = routine.Clone();
            other.Id = "other";
            other.InputDeviceId = "";
            lifetime.RegisterLease(other, 84, true, false, true, cancellationToken: TestContext.Current.CancellationToken);
        }
        await lifetime.DeactivateAsync(Assert.Single(lifetime.CaptureDeactivations(static _ => true)), (session, restore) =>
        {
            var (Lease, ResetOutput, ResetInput, _) = Assert.Single(lifetime.ReleaseSessionRouting(session, restore));
            Assert.Equal(84, Lease.RootProcessId);
            Assert.Equal(!anotherOwner, ResetOutput);
            Assert.True(ResetInput);
            return Task.CompletedTask;
        });
        Assert.Equal(anotherOwner ? 1 : 0, lifetime.LeaseCount);
    }

    [Fact]
    public async Task EndingOldTrigger_DoesNotReleaseRoutingForReusedProcessId()
    {
        var lifetime = new RoutineLifetimeService();
        var routine = CreateRoutine("one");
        routine.TargetAppPath = "target.exe";
        routine.OutputDeviceId = "out";
        var lease = lifetime.RegisterLease(routine, 84, true, false, true, new(84, "target.exe", StartTimeUtcTicks: 1), cancellationToken: TestContext.Current.CancellationToken)!.Value.Lease;
        lifetime.Register(routine, 42, null, routingLease: lease, cancellationToken: TestContext.Current.CancellationToken);
        var replacement = lifetime.RegisterLease(routine, 84, true, false, true, new(84, "target.exe", StartTimeUtcTicks: 2), cancellationToken: TestContext.Current.CancellationToken)!.Value.Lease;
        await lifetime.DeactivateAsync(Assert.Single(lifetime.CaptureDeactivations(static _ => true)), (session, restore) =>
        {
            Assert.Empty(lifetime.ReleaseSessionRouting(session, restore));
            return Task.CompletedTask;
        });
        Assert.Equal(replacement.Generation, Assert.Single(lifetime.GetLeases()).Generation);
    }

    [Fact]
    public void NonApplicationRoutingLease_SurvivesRefreshButNotTargetEdits()
    {
        var lifetime = new RoutineLifetimeService();
        var routine = new AudioRoutine { Id = "scheduled", Enabled = true, TriggerKind = RoutineTriggerKind.Scheduled, RouteToApplication = true, TargetAppPath = @"C:\Apps\target.exe", OutputDeviceId = "out" };
        lifetime.RegisterLease(routine, 84, true, false, true, cancellationToken: TestContext.Current.CancellationToken);
        lifetime.SynchronizeLeases([routine]);
        Assert.Single(lifetime.GetLeases());
        routine.TargetAppPath = "other.exe";
        lifetime.SynchronizeLeases([routine]);
        Assert.Empty(lifetime.GetLeases());
    }

    [Fact]
    public async Task ManualRun_IsIndependentOfAutomaticTriggerDeactivation()
    {
        var lifetime = new RoutineLifetimeService();
        var routine = new AudioRoutine { Id = "steam", TriggerKind = RoutineTriggerKind.SteamBigPicture };
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> manual = lifetime.RunActivationAsync(routine, 0, async token =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(token);
            return true;
        }, isManual: true, cancellationToken: TestContext.Current.CancellationToken);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            lifetime.CancelTrigger(RoutineTriggerKind.SteamBigPicture);
        }
        finally { release.TrySetResult(); }
        Assert.True(await manual);
        Assert.Empty(lifetime.Sessions);
    }

    [Fact]
    public async Task ManualRun_WaitsForAutomaticActivationWithoutCancellingItOrReplacingItsRestoreState()
    {
        var lifetime = new RoutineLifetimeService();
        AudioRoutine routine = CreateRoutine("one");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        RoutineStatefulSession? original = null;
        Task<bool> automatic = lifetime.RunActivationAsync(routine, 42, async token =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(token);
            original = lifetime.Register(routine, 42, new("original", "Speakers", "", ""), cancellationToken: token);
            return true;
        }, cancellationToken: TestContext.Current.CancellationToken);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Task<bool> manual = lifetime.RunActivationAsync(routine, 42, _ =>
        {
            Assert.Same(original, Assert.Single(lifetime.Sessions));
            return Task.FromResult(true);
        }, cancellationToken: TestContext.Current.CancellationToken, isManual: true);
        Assert.False(manual.IsCompleted);
        release.TrySetResult();
        Assert.True(await automatic);
        Assert.True(await manual);
        bool restored = false;
        await lifetime.DeactivateAsync(Assert.Single(lifetime.CaptureDeactivations(static _ => true)), (session, restore) =>
        {
            Assert.Same(original, session);
            restored = restore;
            return Task.CompletedTask;
        });
        Assert.True(restored);
        Assert.Empty(lifetime.Sessions);
    }

    [Fact]
    public void CancelledActivationCannotCommitARoutingLease()
    {
        var lifetime = new RoutineLifetimeService();
        AudioRoutine routine = CreateRoutine("one");
        routine.TargetAppPath = @"C:\Apps\app.exe";
        routine.OutputDeviceId = "speakers";
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            lifetime.RegisterLease(routine, 42, false, false, false, cancellationToken: cancellation.Token));
        Assert.Equal(0, lifetime.LeaseCount);
        Assert.Equal((0, 0), lifetime.PendingLeaseCounts);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StableDeviceIdentityChangeInvalidatesTheActiveRoutine(bool output)
    {
        var lifetime = new RoutineLifetimeService();
        AudioRoutine routine = CreateRoutine("one");
        lifetime.Register(routine, 42, null, cancellationToken: TestContext.Current.CancellationToken);
        AudioRoutine changed = routine.Clone();
        if (output) changed.OutputDeviceStableId = "new-stable-id";
        else changed.InputDeviceStableId = "new-stable-id";
        Assert.Single(lifetime.Synchronize([changed], []));
    }

    [Fact]
    public void ProcessSubscriptions_AreNotDuplicatedAndDetachAtShutdown()
    {
        using var monitor = new FakeProcessLifecycleMonitor();
        var lifetime = new RoutineLifetimeService();
        int starts = 0;
        int stops = 0;
        lifetime.AttachProcessMonitor(monitor, _ => starts++, _ => stops++);
        lifetime.AttachProcessMonitor(monitor, _ => starts++, _ => stops++);
        monitor.FireProcessStarted(42);
        monitor.FireProcessStopped(42);
        Assert.Equal(1, starts);
        Assert.Equal(1, stops);
        lifetime.Stop();
        monitor.FireProcessStarted(42);
        monitor.FireProcessStopped(42);
        Assert.Equal(1, starts);
        Assert.Equal(1, stops);
        Assert.Equal(0, monitor.DisposeCallCount);
    }

    [Fact]
    public void ReleasingObsoleteClaim_DoesNotReleaseReplacementAfterSettingsChange()
    {
        var lifetime = new RoutineLifetimeService();
        AudioRoutine routine = CreateRoutine("one");
        var process = new RoutineProcessSnapshot(42, "app.exe");
        Assert.True(lifetime.TryClaim(routine, process, out var old, out _));
        AudioRoutine changed = routine.Clone();
        changed.OutputDeviceId = "new-target";
        lifetime.Synchronize([changed], []);
        Assert.True(lifetime.TryClaim(changed, process, out var replacement, out _));
        lifetime.ReleaseClaim(old!);
        Assert.False(lifetime.TryClaim(changed, process, out _, out _));
        lifetime.ReleaseClaim(replacement!);
        Assert.True(lifetime.TryClaim(changed, process, out _, out _));
    }

    [Fact]
    public void ExpandedTriggerClaim_UsesRoutineLeaseAndRemovesStaleProcessLease()
    {
        var lifetime = new RoutineLifetimeService();
        AudioRoutine routine = CreateRoutine("one");
        routine.TargetAppPath = @"C:\Apps\app.exe";
        routine.OutputDeviceId = "speakers";
        routine.TriggerAppPath = routine.TargetAppPath;
        AudioRoutine trigger = Assert.Single(routine.ExpandAutomaticTriggers());
        var process = new RoutineProcessSnapshot(42, routine.TargetAppPath);
        lifetime.RegisterLease(trigger, 42, true, false, false, process, cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(lifetime.TryClaim(trigger, process, out _, out string reason));
        Assert.Equal("existing-active-lease", reason);
        Assert.Equal(1, lifetime.LeaseCount);

        var replacement = new RoutineProcessSnapshot(42, @"C:\Other\app.exe");
        Assert.True(lifetime.TryClaim(trigger, replacement, out var claim, out _));
        Assert.Equal(0, lifetime.LeaseCount);
        Assert.False(lifetime.TryClaim(trigger, replacement, out _, out _));
        lifetime.ReleaseClaim(claim!);
        Assert.True(lifetime.TryClaim(trigger, replacement, out _, out _));
        lifetime.Stop();
    }

    [Fact]
    public void ReplacedLease_RejectsOldCompletionEvenWhenTargetsAreIdentical()
    {
        var lifetime = new RoutineLifetimeService();
        AudioRoutine routine = CreateRoutine("one");
        routine.TargetAppPath = @"C:\Apps\app.exe";
        routine.OutputDeviceId = "speakers";
        RoutineAppOutputLease old = lifetime.RegisterLease(routine, 42, false, false, false, cancellationToken: TestContext.Current.CancellationToken)!.Value.Lease;
        RoutineAppOutputLease current = lifetime.RegisterLease(routine, 42, false, false, false, cancellationToken: TestContext.Current.CancellationToken)!.Value.Lease;
        lifetime.MarkLeaseProcessApplied(old, 42, true);
        lifetime.MarkLeaseOverlayShown(old);
        Assert.Null(lifetime.RemoveLease(old.LeaseKey, old.Generation));
        RoutineAppOutputLease remaining = Assert.Single(lifetime.GetLeases());
        Assert.Equal(current.Generation, remaining.Generation);
        Assert.Empty(remaining.AppliedOutputProcessIds);
        Assert.False(remaining.CompletionOverlayShown);
        Assert.Equal(1, lifetime.PendingLeaseCounts.Output);
    }

    [Fact]
    public void GetOwnedRoutingResetProcessIds_ReturnsDescendantPidsAndExcludesOtherActiveLeasePids()
    {
        var lifetime = new RoutineLifetimeService();
        AudioRoutine first = CreateRoutine("first");
        first.TargetAppPath = @"C:\Apps\app.exe";
        first.OutputDeviceId = "speakers";
        first.InputDeviceId = "mic-1";
        RoutineAppOutputLease firstLease = lifetime.RegisterLease(first, 100, true, true, false, cancellationToken: TestContext.Current.CancellationToken)!.Value.Lease;
        lifetime.MarkLeaseProcessApplied(firstLease, 100, output: true);
        lifetime.MarkLeaseProcessApplied(firstLease, 101, output: true);
        lifetime.MarkLeaseProcessApplied(firstLease, 102, output: true);
        lifetime.MarkLeaseProcessApplied(firstLease, 101, output: false);

        AudioRoutine other = CreateRoutine("other");
        other.TargetAppPath = @"C:\Apps\helper.exe";
        other.OutputDeviceId = "headset";
        RoutineAppOutputLease otherLease = lifetime.RegisterLease(other, 102, true, false, false, cancellationToken: TestContext.Current.CancellationToken)!.Value.Lease;
        lifetime.MarkLeaseProcessApplied(otherLease, 102, output: true);

        RoutineAppOutputLease updatedFirst = Assert.Single(lifetime.GetLeases(), l => l.LeaseKey == firstLease.LeaseKey);
        (HashSet<uint> outputPids, HashSet<uint> inputPids) = lifetime.GetOwnedRoutingResetProcessIds(updatedFirst, output: true, input: true);
        Assert.Equal([100u, 101u], outputPids.OrderBy(static id => id));
        Assert.Equal([100u, 101u], inputPids.OrderBy(static id => id));
    }

    [Fact]
    public async Task BatchDeactivation_RestoresOnlyItsNewestSession()
    {
        var lifetime = new RoutineLifetimeService();
        lifetime.Register(CreateRoutine("one"), 42, null, cancellationToken: TestContext.Current.CancellationToken);
        lifetime.Register(CreateRoutine("two"), 43, null, cancellationToken: TestContext.Current.CancellationToken);
        var restored = new List<string>();
        foreach (var pending in lifetime.CaptureDeactivations(static _ => true))
            await lifetime.DeactivateAsync(pending, (session, restore) =>
            {
                if (restore) restored.Add(session.RoutineId);
                return Task.CompletedTask;
            });
        Assert.Equal("two", Assert.Single(restored));
        Assert.Empty(lifetime.Sessions);
    }

    [Fact]
    public async Task Deactivation_DoesNotRemoveReplacementWithSameKey()
    {
        var lifetime = new RoutineLifetimeService();
        AudioRoutine routine = CreateRoutine("one");
        lifetime.Register(routine, 42, null, cancellationToken: TestContext.Current.CancellationToken);
        RoutineLifetimeService.Deactivation old = Assert.Single(lifetime.CaptureDeactivations(static _ => true));
        RoutineStatefulSession replacement = lifetime.Register(routine, 42, null, cancellationToken: TestContext.Current.CancellationToken);
        await lifetime.DeactivateAsync(old, static (_, _) => throw new InvalidOperationException("Stale deactivation ran."));
        Assert.Same(replacement, Assert.Single(lifetime.Sessions));
    }

    [Fact]
    public async Task Deactivation_DoesNotRestoreAcrossNewerActivation()
    {
        var lifetime = new RoutineLifetimeService();
        lifetime.Register(CreateRoutine("one"), 42, null, cancellationToken: TestContext.Current.CancellationToken);
        RoutineLifetimeService.Deactivation old = Assert.Single(lifetime.CaptureDeactivations(static _ => true));
        lifetime.Register(CreateRoutine("two"), 43, null, cancellationToken: TestContext.Current.CancellationToken);
        bool? restored = null;
        await lifetime.DeactivateAsync(old, (_, restore) => { restored = restore; return Task.CompletedTask; });
        Assert.False(restored);
        Assert.Equal("two", Assert.Single(lifetime.Sessions).RoutineId);
    }

    [Fact]
    public async Task Activation_WaitsForRestorationToFinish()
    {
        var lifetime = new RoutineLifetimeService();
        lifetime.Register(CreateRoutine("one"), 42, null, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(RoutineActivity.Temporary, lifetime.CaptureActivity()["ONE"]);
        var restoring = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task deactivation = lifetime.DeactivateAsync(Assert.Single(lifetime.CaptureDeactivations(static _ => true)), async (_, restore) =>
        {
            Assert.True(restore);
            restoring.SetResult();
            await release.Task;
        });
        await restoring.Task;
        bool ran = false;
        Task<bool> activation = lifetime.RunActivationAsync(CreateRoutine("two"), 43,
            _ => { ran = true; return Task.FromResult(true); }, cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(ran);
        var activity = lifetime.CaptureActivity();
        release.SetResult();
        await deactivation;
        Assert.True(await activation);
        Assert.Equal(RoutineActivity.Restoring, activity["one"]);
        Assert.Equal(RoutineActivity.Queued, activity["two"]);
        Assert.Empty(lifetime.CaptureActivity());
    }

    [Theory]
    [InlineData("exit", false)]
    [InlineData("focus", false)]
    [InlineData("settings", false)]
    [InlineData("shutdown", false)]
    [InlineData("exit", true)]
    [InlineData("settings", true)]
    [InlineData("shutdown", true)]
    public async Task PendingActivation_IsCancelledWhenItsLifetimeEnds(string reason, bool isManual)
    {
        var lifetime = new RoutineLifetimeService();
        AudioRoutine routine = CreateRoutine("one");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> activation = lifetime.RunActivationAsync(routine, 42, async token =>
        {
            entered.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            lifetime.Register(routine, 42, null, cancellationToken: TestContext.Current.CancellationToken);
            return true;
        }, isManual: isManual, cancellationToken: TestContext.Current.CancellationToken);
        await entered.Task;
        Assert.Equal(RoutineActivity.Running, lifetime.CaptureActivity()[routine.Id]);
        switch (reason)
        {
            case "exit": lifetime.CancelProcess(42); break;
            case "focus": lifetime.CancelActivation(routine, 42); break;
            case "settings": lifetime.Synchronize([], []); break;
            case "shutdown": lifetime.Stop(); break;
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => activation.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        await lifetime.DrainAsync();
        Assert.Empty(lifetime.Sessions);
    }

    [Fact]
    public async Task ReplacementActivation_RemainsCancellableAfterOlderActivationFinishes()
    {
        var lifetime = new RoutineLifetimeService();
        AudioRoutine routine = CreateRoutine("one");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> first = lifetime.RunActivationAsync(routine, 42, async token =>
        {
            entered.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return true;
        }, cancellationToken: TestContext.Current.CancellationToken);
        await entered.Task;
        var replacementEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> replacement = lifetime.RunActivationAsync(routine, 42, async token =>
        {
            replacementEntered.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return true;
        }, cancellationToken: TestContext.Current.CancellationToken);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        await replacementEntered.Task;
        lifetime.CancelProcess(42);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => replacement);
    }

    [Fact]
    public void CaptureEnded_DetectsReusedProcessIdEvenForSameExecutable()
    {
        var lifetime = new RoutineLifetimeService();
        var original = new RoutineProcessSnapshot(42, "app.exe", StartTimeUtcTicks: 100);
        lifetime.Register(CreateRoutine("one"), 42, null, original, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Empty(lifetime.CaptureEnded([original]));
        Assert.Single(lifetime.CaptureEnded([original with { StartTimeUtcTicks = 200 }]));
    }

    [Fact]
    public async Task Routing_RechecksOwnershipAfterWaitingForActivation()
    {
        var lifetime = new RoutineLifetimeService();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> activation = lifetime.RunActivationAsync(CreateRoutine("one"), 42, async _ =>
        {
            entered.SetResult();
            await release.Task;
            return true;
        }, cancellationToken: TestContext.Current.CancellationToken);
        await entered.Task;
        bool current = true;
        Task<bool> routing = lifetime.ApplyRoutingAsync(() => current, static () => throw new InvalidOperationException("Expired routing ran."), TestContext.Current.CancellationToken);
        current = false;
        release.SetResult();
        await activation;
        Assert.False(await routing);
    }

    [Fact]
    public async Task ManualRun_OfStatefulRoutineSucceedsBeforeConfigurationSync()
    {
        var lifetime = new RoutineLifetimeService();
        lifetime.Synchronize([], []);

        AudioRoutine unsavedStateful = CreateRoutine("unsaved-stateful");
        bool ran = await lifetime.RunActivationAsync(
            unsavedStateful,
            0,
            _ => Task.FromResult(true),
            isManual: true,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(ran);
    }

    [Fact]
    public async Task ConcurrentIndependentSessions_RestoreOwnedChangesAndPerAppLeasesEvenWhenNewerSessionExists()
    {
        var lifetime = new RoutineLifetimeService();
        AudioRoutine first = CreateRoutine("first");
        first.RouteToApplication = true;
        first.TargetAppPath = @"C:\Apps\AppA.exe";
        first.OutputDeviceId = "out-a";

        AudioRoutine second = CreateRoutine("second");
        second.RouteToApplication = true;
        second.TargetAppPath = @"C:\Apps\AppB.exe";
        second.OutputDeviceId = "out-b";

        var firstChange = new RecordingChange();
        var secondChange = new RecordingChange();
        var leaseA = lifetime.RegisterLease(first, 100, true, false, true, cancellationToken: TestContext.Current.CancellationToken)!.Value.Lease;
        var leaseB = lifetime.RegisterLease(second, 200, true, false, true, cancellationToken: TestContext.Current.CancellationToken)!.Value.Lease;
        lifetime.Register(first, 100, new("", "", "", "", AudioRestoration: new([firstChange], AudioPilot.Logging.Logger.Instance)), routingLease: leaseA, cancellationToken: TestContext.Current.CancellationToken);
        lifetime.Register(second, 200, new("", "", "", "", AudioRestoration: new([secondChange], AudioPilot.Logging.Logger.Instance)), routingLease: leaseB, cancellationToken: TestContext.Current.CancellationToken);

        List<int> resetRoots = [];
        foreach (var ending in lifetime.CaptureDeactivations(static _ => true))
        {
            await lifetime.DeactivateAsync(ending, (session, _, shouldRestoreOwned) =>
            {
                Assert.True(shouldRestoreOwned);
                resetRoots.AddRange(lifetime.ReleaseSessionRouting(session, shouldRestoreOwned).Where(static p => p.ResetOutput).Select(static p => p.Lease.RootProcessId));
                return Task.CompletedTask;
            });
        }

        Assert.Equal(1, firstChange.Restores);
        Assert.Equal(1, secondChange.Restores);
        Assert.Equal([100, 200], [.. resetRoots.Order()]);
    }

    [Fact]
    public async Task TryJoinActiveRoutine_SharesAppliedAppAudioRuleSessionKeysAndActivationLivenessAcrossOrTriggers()
    {
        var lifetime = new RoutineLifetimeService();
        AudioRoutine routine = CreateRoutine("or-rules");
        routine.AppAudioRules = [new() { AppPath = @"C:\Apps\Spotify.exe", VolumePercent = 20m }];
        var restoration = new RoutineAudioRestoration([], AudioPilot.Logging.Logger.Instance);
        var snapshot = new RoutineAudioRestoreSnapshot("", "", "", "", AudioRestoration: restoration);

        RoutineStatefulSession first = lifetime.Register(
            routine,
            processId: 100,
            snapshot,
            processIdentity: null,
            routingLease: null,
            appliedAppAudioRuleSessionKeys: ["spotify-1"],
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(lifetime.HasActiveAppAudioRuleSessions);
        Assert.True(lifetime.IsSessionActive(first.SessionKey, first.ActivationSequence));
        Assert.True(lifetime.HasActiveActivation(routine.Id, first.ActivationSequence));

        bool joined = lifetime.TryJoinActiveRoutine(
            routine,
            processId: 200,
            identity: null,
            trackLifetime: true,
            extendApplicationRouting: false,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(joined);
        Assert.Equal(2, lifetime.Sessions.Count);
        RoutineStatefulSession second = Assert.Single(lifetime.Sessions, s => s.RootProcessId == 200);
        Assert.Equal(first.ActivationSequence, second.ActivationSequence);
        Assert.Same(first.AppAudioRuleTracker, second.AppAudioRuleTracker);
        Assert.Contains("spotify-1", second.SnapshotAppliedAppAudioRuleSessionKeys());

        // Recording a newly caught-up session on one sibling immediately prevents re-applying on the other.
        second.RecordAppliedAppAudioRuleSessionKeys(["spotify-2"]);
        Assert.Contains("spotify-2", first.SnapshotAppliedAppAudioRuleSessionKeys());

        // When the first trigger exits, the activation remains active until the last trigger exits.
        await lifetime.DeactivateAsync(
            Assert.Single(lifetime.CaptureDeactivations(s => s.RootProcessId == 100)),
            (_, _) => Task.CompletedTask);
        Assert.False(lifetime.IsSessionActive(first.SessionKey, first.ActivationSequence));
        Assert.True(lifetime.HasActiveActivation(routine.Id, first.ActivationSequence));
        Assert.True(lifetime.HasActiveAppAudioRuleSessions);

        // Exiting the last trigger clears both activation liveness and HasActiveAppAudioRuleSessions.
        await lifetime.DeactivateAsync(
            Assert.Single(lifetime.CaptureDeactivations(s => s.RootProcessId == 200)),
            (_, _) => Task.CompletedTask);
        Assert.False(lifetime.HasActiveActivation(routine.Id, first.ActivationSequence));
        Assert.False(lifetime.HasActiveAppAudioRuleSessions);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    public async Task SpeechRestoresOnlyAfterLastTriggerAndKeepsActivityPrivate(int first, int second)
    {
        var lifetime = new RoutineLifetimeService();
        var routine = RoutinePreset.Conversation.Create("Speech", slot => $@"C:\Apps\App{slot.Index}.exe",
            _ => throw new InvalidOperationException());
        routine.Enabled = true;
        routine.Triggers.Add(new()
        {
            Kind = RoutineTriggerKind.Application,
            ApplicationMode = ApplicationTriggerMode.PlaybackActive,
            Speech = new() { Source = SpeechSource.Microphone },
        });
        var triggers = routine.ExpandAutomaticTriggers().ToArray();
        Assert.Equal(2, triggers.Length);
        var change = new RecordingChange();
        using var logger = AudioPilot.Logging.Logger.CreateInMemoryForTests();
        var restoration = new RoutineAudioRestoration([change], logger);
        var snapshot = new RoutineAudioRestoreSnapshot("", "", "", "", AudioRestoration: restoration);
        var token = TestContext.Current.CancellationToken;
        await lifetime.RunActivationAsync(triggers[first], 0, cancellation =>
        {
            Assert.Empty(lifetime.CaptureActivity());
            lifetime.Register(triggers[first], 0, snapshot, cancellationToken: cancellation);
            return Task.FromResult(true);
        }, cancellationToken: token);
        Assert.True(lifetime.TryJoinActiveRoutine(triggers[second], 0, null, true, false, token));
        Assert.Equal(2, lifetime.Sessions.Count);
        Assert.Empty(lifetime.CaptureActivity());
        Assert.True(lifetime.HasActiveAppAudioRuleSessions);
        Assert.Equal(0, lifetime.ActiveAppAudioRuleSessionCount);
        Assert.False(lifetime.HasPublishableSession(routine.Id));
        foreach (int index in new[] { first, second })
        {
            var ending = Assert.Single(lifetime.CancelActivation(triggers[index], 0).Sessions);
            await lifetime.DeactivateAsync(ending, (_, _, owns) =>
            {
                Assert.Equal(index == second, owns);
                Assert.Empty(lifetime.CaptureActivity());
                return Task.CompletedTask;
            });
            Assert.Equal(index == second ? 1 : 0, change.Restores);
        }
        Assert.Empty(lifetime.Sessions);
    }

    private sealed class RecordingChange : IRoutineAudioChange
    {
        internal int Restores;
        public void Restore(RoutineRestoreReport? report = null) => Restores++;
        public void Dispose() { }
    }

    private static AudioRoutine CreateRoutine(string id) => new()
    {
        Id = id,
        Enabled = true,
        TriggerKind = RoutineTriggerKind.Application,
        TriggerAppPath = "app.exe",
        RestorePreviousAudioOnDeactivate = true,
    };
}
