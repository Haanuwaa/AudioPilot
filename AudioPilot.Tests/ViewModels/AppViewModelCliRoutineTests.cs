using System.Text.Json.Nodes;
using System.Windows.Threading;
using AudioPilot.Cli;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.Tests.Helpers;
using AudioPilot.Tests.TestDoubles;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.ViewModels;

[Collection("AppDialogServiceIsolation")]
public sealed class AppViewModelCliRoutineTests : IDisposable
{
    private readonly TestSettingsWorkspace _workspace;

    public AppViewModelCliRoutineTests()
    {
        _workspace = new TestSettingsWorkspace(nameof(AppViewModelCliRoutineTests));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task RoutineMutationFailure_RedactsSelector(bool jsonOutput) =>
        TestExecutionGuards.RunOnSharedStaAsync(async () =>
        {
            using var harness = CreateCliFailureHarness();
            harness.SetCachedSettings(new Settings());
            var result = await harness.ViewModel.DeleteRoutineFromCliAsync("Owner's Private Routine", jsonOutput, redactOutput: true);
            Assert.NotEqual(0, result.ExitCode);
            Assert.DoesNotContain("Private", result.Output, StringComparison.Ordinal);
        });

    [Fact]
    public void IndependentApplicationLaunch_QueuesNewRoutesWithoutReapplyingGlobalActions()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var routine = new AudioRoutine
            {
                Id = "instances",
                TriggerKind = RoutineTriggerKind.Application,
                TriggerAppPath = @"C:\Apps\Player.exe",
                TargetAppPath = @"C:\Apps\Player.exe",
                RouteToApplication = true,
                OutputDeviceId = "speakers",
                InputDeviceId = "mic",
                MasterVolumePercent = 30,
            };
            var processes = new FakeRoutineProcessSnapshotProvider();
            int[] launchedProcesses = [100, 200, 201, 200];
            foreach (int pid in launchedProcesses.Distinct())
            {
                var snapshot = new RoutineProcessSnapshot(pid, routine.TargetAppPath, pid == 201 ? 200 : 0, StartTimeUtcTicks: pid);
                processes.CaptureAllSnapshots.Add(snapshot);
                processes.SetTryCaptureResult(snapshot);
            }
            using var harness = CreateCliFailureHarness(processes);
            harness.SetCachedSettings(new Settings { Routines = new RoutinesSettings { Items = [routine] } });
            var lifetime = TestPrivateAccess.GetField<RoutineRuntimeCoordinator>(harness.ViewModel, "_routineRuntime").Lifetime;
            List<uint> routes = [];
            int volumeWrites = 0;
            harness.ViewModel.RoutineExecutionOperationsForTests = new(
                _ => [], (_, target) => target,
                (_, _, _, _, _) => throw new InvalidOperationException("Unexpected reconnect."),
                (_, _, _, _, _) => Task.CompletedTask,
                _ => throw new InvalidOperationException("Unexpected default device change."),
                request => { routes.Add(request.ProcessId); return ValueTask.FromResult(new ProcessAudioDeviceSwitchResult(ProcessAudioRoutingResult.Applied, request.Target.Id)); },
                _ => { volumeWrites++; return new(true); });
            foreach (int pid in launchedProcesses)
                TestPrivateAccess.RunTaskOnDispatcher(TestPrivateAccess.InvokeNonPublicTask(harness.ViewModel,
                    "ExecuteRoutineFromAppStartAsync", new RoutineAppStartMatch(routine, pid), TestContext.Current.CancellationToken, null));
            Assert.Equal([100u, 100u], routes);
            Assert.Equal(1, volumeWrites);
            Assert.Equal(3, lifetime.Sessions.Count);
            Assert.Equal(2, lifetime.LeaseCount);
            var pending = Assert.Single(lifetime.GetLeases(), lease => lease.RootProcessId == 200);
            Assert.Empty(pending.AppliedOutputProcessIds);
            Assert.Empty(pending.AppliedInputProcessIds);
            Assert.Equal((1, 1), lifetime.PendingLeaseCounts);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeviceAvailability_UsesStartupBaselineAndCoalescesAutomaticActions(bool filtered)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var harness = CreateCliFailureHarness();
            var routine = new AudioRoutine
            {
                Id = "devices",
                Name = "Devices",
                MasterVolumePercent = 30,
                Triggers = filtered
                    ? [new() { Id = "outputs", Kind = RoutineTriggerKind.DeviceChange, DeviceChange = new(DeviceChangeScope.Output, DeviceAvailabilityTransition.Connected) },
                        new() { Id = "inputs", Kind = RoutineTriggerKind.DeviceChange, DeviceChange = new(DeviceChangeScope.Input, DeviceAvailabilityTransition.Both) }]
                    : [new() { Id = "first", Kind = RoutineTriggerKind.DeviceAvailability, Device = new() { Id = "out" } },
                        new() { Id = "input", Kind = RoutineTriggerKind.DeviceAvailability, Device = new() { Id = "in", Playback = false } }]
            };
            harness.SetCachedSettings(new Settings { Routines = new RoutinesSettings { Items = [routine] } });
            bool connected = false;
            int writes = 0;
            harness.ViewModel.RoutineExecutionOperationsForTests = new(
                playback => connected ? [new() { Id = playback ? "out" : "in" }] : [], (_, target) => target,
                (_, _, _, _, _) => throw new InvalidOperationException("Unexpected reconnect"),
                (_, _, _, _, _) => Task.CompletedTask,
                _ => throw new InvalidOperationException("Unexpected switch"),
                _ => throw new InvalidOperationException("Unexpected routing"),
                _ => { writes++; return new(true); });
            harness.ViewModel.EnableRoutineAppStartMonitoring();
            Assert.Equal(0, writes);
            connected = true;
            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.ExecuteDeviceChangeTriggeredRoutinesAsync(TestContext.Current.CancellationToken));
            Assert.Equal(1, writes);
            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.ExecuteDeviceChangeTriggeredRoutinesAsync(TestContext.Current.CancellationToken));
            Assert.Equal(1, writes);
        });
    }

    [Fact]
    public void GuiBackedRoutineConditionFailure_MatchesHeadlessPreconditionAndKeepsAudioUntouched()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var harness = CreateCliFailureHarness();
            var routine = new AudioRoutine
            {
                Id = "conditional",
                Name = "Conditional",
                MasterVolumePercent = 30,
                Conditions = new() { Device = new() { Id = "missing", Playback = false } }
            };
            harness.SetCachedSettings(new Settings { Routines = new RoutinesSettings { Items = [routine] } });
            int writes = 0;
            harness.ViewModel.RoutineExecutionOperationsForTests = new(
                playback => { Assert.False(playback); return []; }, (_, target) => target,
                (_, _, _, _, _) => throw new InvalidOperationException("Unexpected reconnect"),
                (_, _, _, _, _) => Task.CompletedTask,
                _ => throw new InvalidOperationException("Unexpected switch"),
                _ => throw new InvalidOperationException("Unexpected routing"),
                _ => { writes++; return new(true); });
            var run = harness.ViewModel.RunRoutineFromCliAsync(routine.Id, true);
            TestPrivateAccess.RunTaskOnDispatcher(run);
            var result = run.GetAwaiter().GetResult();
            Assert.Equal(5, result.ExitCode);
            Assert.Contains("routine-condition-device-unavailable", result.Output);
            Assert.Equal(0, writes);
            Assert.Empty(TestPrivateAccess.GetField<RoutineRuntimeCoordinator>(harness.ViewModel, "_routineRuntime").Lifetime.Sessions);
        });
    }

    [Theory]
    [InlineData("hotkey", false)]
    [InlineData("tray", false)]
    [InlineData("cli", false)]
    [InlineData("manual", false)]
    [InlineData("manual", true)]
    [InlineData("hotkey", true)]
    [InlineData("tray", true)]
    [InlineData("cli", true)]
    [InlineData("automatic", false)]
    [InlineData("scheduled", false)]
    public void ApplicationRouting_TargetsConfiguredProcessAndKeepsAutomaticLifetime(string source, bool alreadyActive)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var routine = new AudioRoutine
            {
                Id = "manual-app",
                Name = "Music",
                Enabled = true,
                TriggerKind = source == "scheduled" ? RoutineTriggerKind.Scheduled : RoutineTriggerKind.Application,
                TriggerAppPath = @"C:\Apps\Trigger.exe",
                TargetAppPath = @"C:\Apps\Player.exe",
                OutputDeviceId = "speakers",
                InputDeviceId = "mic",
                RouteToApplication = true,
                RestorePreviousAudioOnDeactivate = true,
                ShowInTrayMenu = true,
                Hotkey = "Ctrl+Alt+R",
            };
            var settings = new Settings { Routines = new RoutinesSettings { Items = [routine] } };
            var processes = new FakeRoutineProcessSnapshotProvider();
            processes.CaptureAllSnapshots.Add(new(42, @"C:\Apps\Trigger.exe"));
            processes.CaptureAllSnapshots.Add(new(84, @"C:\Apps\Player.exe"));
            processes.SetTryCaptureResult(processes.CaptureAllSnapshots[0]);
            processes.SetTryCaptureResult(processes.CaptureAllSnapshots[1]);
            using var harness = CreateCliFailureHarness(processes);
            harness.SetCachedSettings(settings);
            var lifetime = TestPrivateAccess.GetField<RoutineRuntimeCoordinator>(harness.ViewModel, "_routineRuntime").Lifetime;
            RoutineAppOutputLease? originalLease = alreadyActive
                ? lifetime.RegisterLease(routine, 84, true, true, true, processes.CaptureAllSnapshots[1], cancellationToken: TestContext.Current.CancellationToken)!.Value.Lease : null;
            RoutineStatefulSession? original = alreadyActive
                ? lifetime.Register(routine, 42, new("old-out", "Old speakers", "old-in", "Old microphone"), routingLease: originalLease) : null;
            var writes = new List<(bool Playback, string DeviceId, uint ProcessId)>();
            harness.ViewModel.RoutineExecutionOperationsForTests = new(
                _ => [], (_, target) => target,
                (_, _, _, _, _) => throw new InvalidOperationException("Unexpected reconnect."),
                (_, _, _, _, _) => Task.CompletedTask,
                _ => throw new InvalidOperationException("Manual app routing changed system defaults."),
                request =>
                {
                    writes.Add((request.Playback, request.Target.Id, request.ProcessId));
                    return ValueTask.FromResult(new ProcessAudioDeviceSwitchResult(ProcessAudioRoutingResult.Applied, request.Target.Id));
                }, _ => throw new InvalidOperationException("Unexpected volume change."));

            Task run = source switch
            {
                "hotkey" => TestPrivateAccess.InvokeNonPublicTask(harness.ViewModel, "ExecuteRoutineFromHotkeyAsync", routine),
                "tray" => harness.ViewModel.RunRoutineFromTrayAsync(routine.Id),
                "automatic" or "scheduled" => TestPrivateAccess.InvokeNonPublicTask(harness.ViewModel, "ExecuteRoutineForResolvedProcessAsync", routine, source == "automatic" ? 42 : 0, false, source, null, source == "automatic", TestContext.Current.CancellationToken),
                _ => harness.ViewModel.RunRoutineFromCliAsync(routine.Id, false),
            };
            TestPrivateAccess.RunTaskOnDispatcher(run);
            Assert.Equal([(true, "speakers", 84u), (false, "mic", 84u)], writes);
            if (source == "automatic")
            {
                var session = Assert.Single(lifetime.Sessions);
                Assert.Equal(42, session.RootProcessId);
                Assert.Equal(84, session.RoutingLease!.RootProcessId);
                routine.Triggers = [.. routine.Triggers, new() { Id = "steam", Kind = RoutineTriggerKind.SteamBigPicture },
                    new() { Id = "schedule", Kind = RoutineTriggerKind.Scheduled }];
                AudioRoutine[] triggers = [.. routine.ExpandAutomaticTriggers()];
                foreach (AudioRoutine trigger in triggers.Skip(1))
                    TestPrivateAccess.RunTaskOnDispatcher(TestPrivateAccess.InvokeNonPublicTask(harness.ViewModel,
                        "ExecuteRoutineForResolvedProcessAsync", trigger, 0, false, "automatic", null,
                        trigger.IsStatefulTrigger, TestContext.Current.CancellationToken));
                Assert.Equal(2, writes.Count);
                Assert.Equal(2, lifetime.Sessions.Count);
                var resets = new List<(uint, bool, bool)>();
                harness.ViewModel.ResetRoutineRoutingForTests = (pid, output, input) => { resets.Add((pid, output, input)); return true; };
                var endings = lifetime.CaptureDeactivations(static _ => true);
                TestPrivateAccess.RunTaskOnDispatcher(lifetime.DeactivateAsync(endings[0],
                    (ended, restore) => TestPrivateAccess.InvokeNonPublicTask(harness.ViewModel, "ReleaseRoutineApplicationRoutingAsync", ended, restore, restore ? new RoutineRestoreReport() : null)));
                Assert.Empty(resets);
                Assert.Single(lifetime.GetLeases());
                TestPrivateAccess.RunTaskOnDispatcher(lifetime.DeactivateAsync(endings[1],
                    (ended, restore) => TestPrivateAccess.InvokeNonPublicTask(harness.ViewModel, "ReleaseRoutineApplicationRoutingAsync", ended, restore, restore ? new RoutineRestoreReport() : null)));
                Assert.Equal((84u, true, true), Assert.Single(resets));
                Assert.Empty(lifetime.GetLeases());
            }
            else if (alreadyActive)
            {
                Assert.Same(original, Assert.Single(lifetime.Sessions));
                var manualLease = Assert.Single(lifetime.GetLeases());
                Assert.Null(manualLease.AutomaticActivationSequence);
                harness.ViewModel.ResetRoutineRoutingForTests = (_, _, _) => throw new InvalidOperationException("Automatic cleanup reset a newer manual route.");
                var ending = Assert.Single(lifetime.CaptureDeactivations(static _ => true));
                TestPrivateAccess.RunTaskOnDispatcher(lifetime.DeactivateAsync(ending,
                    (ended, restore) => TestPrivateAccess.InvokeNonPublicTask(harness.ViewModel, "ReleaseRoutineApplicationRoutingAsync", ended, restore, restore ? new RoutineRestoreReport() : null)));
                Assert.Equal(manualLease.Generation, Assert.Single(lifetime.GetLeases()).Generation);
                Assert.Empty(lifetime.Sessions);
            }
            else Assert.Empty(lifetime.Sessions);
        });
    }

    [Fact]
    public void ClearingARemovedRoutineTargetUsesVerifiedOwnershipForEachRoute()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var processes = new FakeRoutineProcessSnapshotProvider();
            using var harness = CreateCliFailureHarness(processes);
            var model = harness.ViewModel;
            var lifetime = TestPrivateAccess.GetField<RoutineRuntimeCoordinator>(model, "_routineRuntime").Lifetime;
            var routine = new AudioRoutine
            {
                Id = "route",
                RouteToApplication = true,
                TargetAppPath = @"C:\Apps\Player.exe",
                OutputDeviceId = "out",
                InputDeviceId = "in",
                Triggers = [new() { Kind = RoutineTriggerKind.Application, AppPath = @"C:\Apps\Player.exe", ApplicationMode = ApplicationTriggerMode.ProcessFocus }],
                RestorePreviousAudioOnDeactivate = true,
            };
            for (int pid = 10; pid <= 13; pid++)
            {
                RoutineProcessSnapshot identity = new(pid, routine.TargetAppPath, StartTimeUtcTicks: 1);
                lifetime.RegisterLease(routine, pid, outputApplied: true, inputApplied: true, overlayShown: true, identity,
                    isManual: pid == 11, cancellationToken: TestContext.Current.CancellationToken);
                processes.SetTryCaptureResult(pid == 12 ? identity with { StartTimeUtcTicks = 2 } : identity);
            }
            lifetime.MarkManualRouting(10, output: true, []);

            List<(uint Pid, bool Output, bool Input)> resets = [];
            model.ResetRoutineRoutingForTests = (pid, output, input) => { resets.Add((pid, output, input)); return true; };
            TestPrivateAccess.RunTaskOnDispatcher(TestPrivateAccess.InvokeNonPublicTask(model,
                "ResetRemovedPerAppRoutingTargetsAsync", new[] { routine }, Array.Empty<AudioRoutine>()));
            Assert.Equal([(10u, false, true), (13u, true, true)], resets.OrderBy(reset => reset.Pid));

            var manual = Assert.Single(lifetime.GetLeases(), lease => lease.RootProcessId == 11);
            TestPrivateAccess.RunTaskOnDispatcher(TestPrivateAccess.InvokeNonPublicTask(model,
                "DeactivateRoutineFromApplicationTrigger", routine, 11, null));
            Assert.True(lifetime.IsLeaseCurrent(manual));
            Assert.DoesNotContain(resets, reset => reset.Pid == 11);
        });
    }

    [Fact]
    public void RemovingRoutesUsesTheSameAncestryBoundAndPidReuseChecksAsApplication()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var processes = new FakeRoutineProcessSnapshotProvider();
            using var harness = CreateCliFailureHarness(processes);
            var model = harness.ViewModel;
            var lifetime = TestPrivateAccess.GetField<RoutineRuntimeCoordinator>(model, "_routineRuntime").Lifetime;
            var routine = new AudioRoutine
            {
                Id = "route",
                RouteToApplication = true,
                TargetAppPath = @"C:\Apps\Player.exe",
                OutputDeviceId = "out",
                Triggers = [new() { Kind = RoutineTriggerKind.Application, AppPath = @"C:\Apps\Player.exe" }],
            };
            var root = new RoutineProcessSnapshot(100, routine.TargetAppPath, StartTimeUtcTicks: 100);
            var lease = lifetime.RegisterLease(routine, 100, outputApplied: true, inputApplied: false, overlayShown: true, root,
                cancellationToken: TestContext.Current.CancellationToken)!.Value.Lease;
            var snapshots = new Dictionary<int, RoutineProcessSnapshot> { [100] = root };
            for (int pid = 101; pid <= 113; pid++)
                snapshots[pid] = new(pid, @"C:\Apps\Helper.exe", pid - 1, StartTimeUtcTicks: pid);
            // The old intermediate parent has since exited and its PID was reused.
            snapshots[200] = new(200, @"C:\Apps\Helper.exe", 100, StartTimeUtcTicks: 250);
            snapshots[201] = new(201, @"C:\Apps\Helper.exe", 200, StartTimeUtcTicks: 201);
            foreach (var snapshot in snapshots.Values) processes.SetTryCaptureResult(snapshot);
            lifetime.MarkLeaseProcessApplied(lease, 112, output: true);
            lifetime.MarkLeaseProcessApplied(lease, 113, output: true);
            lifetime.MarkLeaseProcessApplied(lease, 201, output: true);
            Assert.True(RoutineApplicationRouting.IsDescendantProcess(112, 100, snapshots));
            Assert.False(RoutineApplicationRouting.IsDescendantProcess(113, 100, snapshots));
            Assert.False(RoutineApplicationRouting.IsDescendantProcess(201, 100, snapshots));

            List<uint> resets = [];
            model.ResetRoutineRoutingForTests = (pid, _, _) => { resets.Add(pid); return true; };
            TestPrivateAccess.RunTaskOnDispatcher(TestPrivateAccess.InvokeNonPublicTask(model,
                "ResetRemovedPerAppRoutingTargetsAsync", new[] { routine }, Array.Empty<AudioRoutine>()));
            Assert.Equal([100u, 112u], resets.Order());
        });
    }

    [Fact]
    public async Task RunRoutineFromCliAsync_WithAmbiguousName_ReturnsPreconditionFailure()
    {
        using var harness = CreateHarness(new Settings
        {
            Routines = new RoutinesSettings
            {
                Items =
                [
                    new AudioRoutine
                    {
                        Id = "routine-1",
                        Name = "Desk",
                        Enabled = true,
                        MasterVolumePercent = 35,
                    },
                    new AudioRoutine
                    {
                        Id = "routine-2",
                        Name = "Desk",
                        Enabled = true,
                        MasterVolumePercent = 35,
                    }
                ]
            }
        });
        var viewModel = harness.ViewModel;

        CliExecutionResult result = await viewModel.RunRoutineFromCliAsync("Desk", jsonOutput: false, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(5, result.ExitCode);
        Assert.Equal("[diag-code:routine-selector-ambiguous] Multiple routines match 'Desk'. Use the routine id instead.", result.Output);
    }

    [Fact]
    public async Task RunRoutineFromCliAsync_WithAmbiguousName_JsonOutput_ReturnsErrorEnvelope()
    {
        using var harness = CreateHarness(new Settings
        {
            Routines = new RoutinesSettings
            {
                Items =
                [
                    new AudioRoutine
                    {
                        Id = "routine-1",
                        Name = "Desk",
                        Enabled = true,
                        MasterVolumePercent = 35,
                    },
                    new AudioRoutine
                    {
                        Id = "routine-2",
                        Name = "Desk",
                        Enabled = true,
                        MasterVolumePercent = 35,
                    }
                ]
            }
        });
        var viewModel = harness.ViewModel;

        CliExecutionResult result = await viewModel.RunRoutineFromCliAsync("Desk", jsonOutput: true, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(5, result.ExitCode);
        Assert.NotNull(result.Output);

        JsonObject root = JsonNode.Parse(result.Output!)!.AsObject();
        Assert.Equal(CliOutputFormatter.JsonSchemaVersion, root["schemaVersion"]?.GetValue<string>());
        Assert.False(root["ok"]?.GetValue<bool>());
        Assert.Equal("routine-selector-ambiguous", root["error"]?["code"]?.GetValue<string>());
        Assert.Equal("Multiple routines match 'Desk'. Use the routine id instead.", root["error"]?["message"]?.GetValue<string>());
        Assert.Equal(5, root["error"]?["exitCode"]?.GetValue<int>());
    }

    [Fact]
    public async Task RunRoutineFromCliAsync_WhenRoutineDisabled_ReturnsPreconditionFailure()
    {
        using var harness = CreateHarness(new Settings
        {
            Routines = new RoutinesSettings
            {
                Items =
                [
                    new AudioRoutine
                    {
                        Id = "routine-1",
                        Name = "Desk",
                        Enabled = false,
                        OutputDeviceId = "out-1",
                        OutputDeviceName = "Speakers"
                    }
                ]
            }
        });
        var viewModel = harness.ViewModel;

        CliExecutionResult result = await viewModel.RunRoutineFromCliAsync("Desk", jsonOutput: false, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(5, result.ExitCode);
        Assert.Equal("[diag-code:routine-disabled] Routine 'Desk' is disabled.", result.Output);
    }

    [Fact]
    public async Task RunRoutineFromCliAsync_WhenRoutineDisabled_JsonOutput_ReturnsErrorEnvelope()
    {
        using var harness = CreateHarness(new Settings
        {
            Routines = new RoutinesSettings
            {
                Items =
                [
                    new AudioRoutine
                    {
                        Id = "routine-1",
                        Name = "Desk",
                        Enabled = false,
                        OutputDeviceId = "out-1",
                        OutputDeviceName = "Speakers"
                    }
                ]
            }
        });
        var viewModel = harness.ViewModel;

        CliExecutionResult result = await viewModel.RunRoutineFromCliAsync("Desk", jsonOutput: true, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(5, result.ExitCode);
        Assert.NotNull(result.Output);

        JsonObject root = JsonNode.Parse(result.Output!)!.AsObject();
        Assert.False(root["ok"]?.GetValue<bool>());
        Assert.Equal("routine-disabled", root["error"]?["code"]?.GetValue<string>());
        Assert.Equal("Routine 'Desk' is disabled.", root["error"]?["message"]?.GetValue<string>());
        Assert.Equal(5, root["error"]?["exitCode"]?.GetValue<int>());
    }

    [Fact]
    public async Task RunRoutineFromCliAsync_WhenRoutineHasNoTargets_ReturnsPreconditionFailure()
    {
        using var harness = CreateHarness(new Settings
        {
            Routines = new RoutinesSettings
            {
                Items =
                [
                    new AudioRoutine
                    {
                        Id = "routine-1",
                        Name = "Desk",
                        Enabled = true
                    }
                ]
            }
        });
        var viewModel = harness.ViewModel;

        CliExecutionResult result = await viewModel.RunRoutineFromCliAsync("Desk", jsonOutput: false, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(5, result.ExitCode);
        Assert.Equal("[diag-code:routine-has-no-targets] Routine 'Desk' has no configured targets.", result.Output);
    }

    [Fact]
    public async Task RunRoutineFromCliAsync_WhenRoutineHasNoTargets_JsonOutput_ReturnsErrorEnvelope()
    {
        using var harness = CreateHarness(new Settings
        {
            Routines = new RoutinesSettings
            {
                Items =
                [
                    new AudioRoutine
                    {
                        Id = "routine-1",
                        Name = "Desk",
                        Enabled = true
                    }
                ]
            }
        });
        var viewModel = harness.ViewModel;

        CliExecutionResult result = await viewModel.RunRoutineFromCliAsync("Desk", jsonOutput: true, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(5, result.ExitCode);
        Assert.NotNull(result.Output);

        JsonObject root = JsonNode.Parse(result.Output!)!.AsObject();
        Assert.False(root["ok"]?.GetValue<bool>());
        Assert.Equal("routine-has-no-targets", root["error"]?["code"]?.GetValue<string>());
        Assert.Equal("Routine 'Desk' has no configured targets.", root["error"]?["message"]?.GetValue<string>());
        Assert.Equal(5, root["error"]?["exitCode"]?.GetValue<int>());
    }

    [Fact]
    public async Task RunRoutineFromCliAsync_WhenAppStartRoutineTargetNotRunning_ReturnsPreconditionFailure()
    {
        using var harness = CreateHarness(new Settings
        {
            Routines = new RoutinesSettings
            {
                Items =
                [
                    new AudioRoutine
                    {
                        Id = "routine-1",
                        Name = "Spotify",
                        Enabled = true,
                        OutputDeviceId = "out-1",
                        OutputDeviceName = "Speakers",
                        UsesApplicationTrigger = true,
                        TriggerAppPath = @"C:\DefinitelyMissing\MissingApp.exe",
                        RouteToApplication = true,
                    }
                ]
            }
        });
        var viewModel = harness.ViewModel;

        CliExecutionResult result = await viewModel.RunRoutineFromCliAsync("Spotify", jsonOutput: false, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(5, result.ExitCode);
        Assert.Equal("[diag-code:routine-target-app-not-running] Routine 'Spotify' requires the target application 'MissingApp' to be running.", result.Output);
    }

    [Fact]
    public async Task RunRoutineFromCliAsync_WhenAppStartRoutineTargetNotRunning_JsonOutputReturnsErrorEnvelope()
    {
        using var harness = CreateHarness(new Settings
        {
            Routines = new RoutinesSettings
            {
                Items =
                [
                    new AudioRoutine
                    {
                        Id = "routine-1",
                        Name = "Spotify",
                        Enabled = true,
                        OutputDeviceId = "out-1",
                        OutputDeviceName = "Speakers",
                        UsesApplicationTrigger = true,
                        TriggerAppPath = @"C:\DefinitelyMissing\MissingApp.exe",
                        RouteToApplication = true,
                    }
                ]
            }
        });
        var viewModel = harness.ViewModel;

        CliExecutionResult result = await viewModel.RunRoutineFromCliAsync("Spotify", jsonOutput: true, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(5, result.ExitCode);
        Assert.NotNull(result.Output);

        JsonObject root = JsonNode.Parse(result.Output!)!.AsObject();
        Assert.False(root["ok"]?.GetValue<bool>());
        Assert.Equal("routine-target-app-not-running", root["error"]?["code"]?.GetValue<string>());
        Assert.Equal("Routine 'Spotify' requires the target application 'MissingApp' to be running.", root["error"]?["message"]?.GetValue<string>());
        Assert.Equal(5, root["error"]?["exitCode"]?.GetValue<int>());
        JsonObject data = Assert.IsType<JsonObject>(root["data"]);
        Assert.Equal("routine-1", data["routineId"]?.GetValue<string>());
        Assert.Equal("Spotify", data["routineName"]?.GetValue<string>());
        Assert.Equal("Application launch", data["triggerMode"]?.GetValue<string>());
        Assert.True(data["usesApplicationTrigger"]?.GetValue<bool>());
        Assert.Equal(@"C:\DefinitelyMissing\MissingApp.exe", data["triggerAppPath"]?.GetValue<string>());
        Assert.Equal("MissingApp", data["targetApplicationName"]?.GetValue<string>());
        Assert.True(data["requiresRunningTargetApplication"]?.GetValue<bool>());
        Assert.True(data["routeToApplication"]?.GetValue<bool>());
        Assert.Equal("out-1", data["outputDeviceId"]?.GetValue<string>());
    }

    [Fact]
    public void RunRoutineFromCliAsync_WhenPackagedAppTargetNotRunning_ReturnsPreconditionFailure()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var harness = CreateCliFailureHarness(new FakeRoutineProcessSnapshotProvider());
            harness.SetCachedSettings(new Settings
            {
                Routines = new()
                {
                    Items = [new()
                    {
                        Id = "routine-1", Name = "Spotify", OutputDeviceId = "out-1", OutputDeviceName = "Speakers",
                        UsesApplicationTrigger = true, TriggerAppPath = "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", RouteToApplication = true,
                    }],
                },
            });
            Task<CliExecutionResult> run = harness.ViewModel.RunRoutineFromCliAsync("Spotify", jsonOutput: false);
            TestPrivateAccess.RunTaskOnDispatcher(run, cancellationToken: TestContext.Current.CancellationToken);
            CliExecutionResult result = run.GetAwaiter().GetResult();
            Assert.Equal(5, result.ExitCode);
            Assert.Equal("[diag-code:routine-target-app-not-running] Routine 'Spotify' requires the target application 'SpotifyAB SpotifyMusic' to be running.", result.Output);
        });
    }

    [Fact]
    public void RunRoutineFromCliAsync_WhenRoutineSwitchFails_IncludesFailureDetailsInTextOutput()
    {
        TestExecutionGuards.RunSta(() =>
        {
            using var harness = CreateCliFailureHarness();
            Settings settings = new()
            {
                Routines = new RoutinesSettings
                {
                    Items =
                    [
                        new AudioRoutine
                        {
                            Id = "routine-1",
                            Name = "Desk",
                            Enabled = true,
                            OutputDeviceId = "missing-output-device",
                            OutputDeviceName = "Headset",
                            InputDeviceId = "missing-input-device",
                            InputDeviceName = "Microphone",
                        }
                    ]
                }
            };

            harness.SettingsService.SaveSettings(settings);
            harness.SetCachedSettings(settings);

            Task<CliExecutionResult> runRoutineTask = harness.ViewModel.RunRoutineFromCliAsync("Desk", jsonOutput: false);
            TestPrivateAccess.RunTaskOnDispatcher(runRoutineTask);
            CliExecutionResult result = runRoutineTask.GetAwaiter().GetResult();

            Assert.Equal(3, result.ExitCode);
            Assert.NotNull(result.Output);
            Assert.Contains("[diag-code:routine-run-failed] Failed to run routine 'Desk'.", result.Output, StringComparison.Ordinal);
            Assert.Contains("Output failure:", result.Output, StringComparison.Ordinal);
            Assert.Contains("Input failure:", result.Output, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void RunRoutineFromCliAsync_WhenRoutineSwitchFails_IncludesFailureDetailsInJsonOutput()
    {
        TestExecutionGuards.RunSta(() =>
        {
            using var harness = CreateCliFailureHarness();
            Settings settings = new()
            {
                Routines = new RoutinesSettings
                {
                    Items =
                    [
                        new AudioRoutine
                        {
                            Id = "routine-1",
                            Name = "Desk",
                            Enabled = true,
                            OutputDeviceId = "missing-output-device",
                            OutputDeviceName = "Headset",
                            InputDeviceId = "missing-input-device",
                            InputDeviceName = "Microphone",
                        }
                    ]
                }
            };

            harness.SettingsService.SaveSettings(settings);
            harness.SetCachedSettings(settings);

            Task<CliExecutionResult> runRoutineTask = harness.ViewModel.RunRoutineFromCliAsync("Desk", jsonOutput: true);
            TestPrivateAccess.RunTaskOnDispatcher(runRoutineTask);
            CliExecutionResult result = runRoutineTask.GetAwaiter().GetResult();

            Assert.Equal(3, result.ExitCode);
            Assert.NotNull(result.Output);

            JsonObject root = JsonNode.Parse(result.Output!)!.AsObject();
            Assert.False(root["ok"]?.GetValue<bool>());
            Assert.Equal("routine-run-failed", root["error"]?["code"]?.GetValue<string>());
            JsonObject? details = root["data"] as JsonObject;
            Assert.NotNull(details);
            Assert.False(string.IsNullOrWhiteSpace(details!["outputFailureDetail"]?.GetValue<string>()));
            Assert.False(string.IsNullOrWhiteSpace(details["inputFailureDetail"]?.GetValue<string>()));
            Assert.False(details["outputSucceeded"]?.GetValue<bool?>());
            Assert.False(details["inputSucceeded"]?.GetValue<bool?>());
        });
    }

    [Theory]
    [InlineData(RoutineTriggerKind.Hotkey)]
    [InlineData(RoutineTriggerKind.SteamBigPicture)]
    public void RunRoutineFromCliAsync_WhenRoutineHasOnlyVolumeTargets_DoesNotFailPrecondition(RoutineTriggerKind trigger)
    {
        TestExecutionGuards.RunSta(() =>
        {
            bool invoked = false;
            AppViewModel.ApplyRoutineAbsoluteVolumeOverrideForTests = (playback, targetDeviceId, targetPercent, _) =>
            {
                invoked = true;
                Assert.True(playback);
                Assert.Null(targetDeviceId);
                Assert.Equal(35, targetPercent);
                return true;
            };

            using var harness = CreateCliFailureHarness();
            Settings settings = new()
            {
                Routines = new RoutinesSettings
                {
                    Items =
                    [
                        new AudioRoutine
                        {
                            Id = "routine-1",
                            Name = "Desk",
                            Enabled = true,
                            MasterVolumePercent = 35,
                            TriggerKind = trigger,
                        }
                    ]
                }
            };

            harness.SettingsService.SaveSettings(settings);
            harness.SetCachedSettings(settings);

            typeof(AppViewModel).GetMethod("RefreshRoutineRuntimeTriggers", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(harness.ViewModel, null);

            Task<CliExecutionResult> runRoutineTask = harness.ViewModel.RunRoutineFromCliAsync("Desk", jsonOutput: false);
            TestPrivateAccess.RunTaskOnDispatcher(runRoutineTask);
            CliExecutionResult result = runRoutineTask.GetAwaiter().GetResult();

            Assert.NotEqual(5, result.ExitCode);
            Assert.DoesNotContain("routine-has-no-targets", result.Output ?? string.Empty, StringComparison.Ordinal);
            Assert.True(invoked);
        });
    }

    [Fact]
    public Task CliRoutineCrud_CreateUpdateEnableDisableDelete() =>
        TestExecutionGuards.RunOnSharedStaAsync(async () =>
        {
            using var harness = CreateCliFailureHarness();
            Settings initial = new();
            harness.SettingsService.SaveSettings(initial);
            harness.SetCachedSettings(initial);

            string settingsDir = Path.GetDirectoryName(harness.SettingsService.GetSettingsPath())!;
            string draftPath = Path.Combine(settingsDir, "desk-routine.json");
            File.WriteAllText(draftPath, """
                {
                  "Name": "Desk Routine",
                  "Enabled": true,
                  "MasterVolumePercent": 40
                }
                """);

            CliExecutionResult created = await harness.ViewModel.CreateRoutineFromCliAsync(draftPath, allowAnyPath: false, jsonOutput: true);
            Assert.Equal(0, created.ExitCode);
            Assert.Single(harness.ViewModel.GetRoutinesSnapshotForCli());

            CliExecutionResult disabled = await harness.ViewModel.SetRoutineEnabledFromCliAsync("Desk Routine", enabled: false, jsonOutput: true);
            Assert.Equal(0, disabled.ExitCode);
            Assert.False(Assert.Single(harness.ViewModel.GetRoutinesSnapshotForCli()).Enabled);

            Assert.Equal(0, (await harness.ViewModel.SetRoutineEnabledFromCliAsync("Desk Routine", enabled: true, jsonOutput: true)).ExitCode);
            Assert.True(Assert.Single(harness.ViewModel.GetRoutinesSnapshotForCli()).Enabled);

            Assert.Equal(5, (await harness.ViewModel.SetRoutineEnabledFromCliAsync("Missing Routine", enabled: true, jsonOutput: false)).ExitCode);

            string updatePath = Path.Combine(settingsDir, "desk-routine-updated.json");
            File.WriteAllText(updatePath, """
                {
                  "Name": "Desk Routine",
                  "Enabled": true,
                  "MasterVolumePercent": 55
                }
                """);

            CliExecutionResult updated = await harness.ViewModel.UpdateRoutineFromCliAsync("Desk Routine", updatePath, allowAnyPath: false, jsonOutput: false);
            Assert.Equal(0, updated.ExitCode);
            Assert.Equal(55, Assert.Single(harness.ViewModel.GetRoutinesSnapshotForCli()).MasterVolumePercent);

            File.WriteAllText(updatePath, """
                {
                  "Name": "Desk Routine",
                  "Enabled": true,
                  "MasterVolumePercent": 65
                }
                """);
            Assert.Equal(0, (await harness.ViewModel.UpdateRoutineFromCliAsync("Desk Routine", updatePath, allowAnyPath: false, jsonOutput: true)).ExitCode);
            Assert.Equal(65, Assert.Single(harness.ViewModel.GetRoutinesSnapshotForCli()).MasterVolumePercent);

            CliExecutionResult missingCreate = await harness.ViewModel.CreateRoutineFromCliAsync(Path.Combine(settingsDir, "does-not-exist.json"), allowAnyPath: false, jsonOutput: false);
            Assert.Equal(5, missingCreate.ExitCode);

            string secondPath = Path.Combine(settingsDir, "meeting-routine.json");
            File.WriteAllText(secondPath, """
                {
                  "Name": "Meeting Routine",
                  "Enabled": true,
                  "MasterVolumePercent": 25
                }
                """);
            Assert.Equal(0, (await harness.ViewModel.CreateRoutineFromCliAsync(secondPath, allowAnyPath: false, jsonOutput: true)).ExitCode);
            Assert.Equal(2, harness.ViewModel.GetRoutinesSnapshotForCli().Count);

            Assert.Equal(0, (await harness.ViewModel.DeleteRoutineFromCliAsync("Desk Routine", jsonOutput: false)).ExitCode);
            Assert.Single(harness.ViewModel.GetRoutinesSnapshotForCli());

            Assert.Equal(0, (await harness.ViewModel.DeleteRoutineFromCliAsync("Meeting Routine", jsonOutput: true)).ExitCode);
            Assert.Empty(harness.ViewModel.GetRoutinesSnapshotForCli());
        });

    [Fact]
    public Task CliRoutineImportExport_RoundTripAndPathValidation() =>
        TestExecutionGuards.RunOnSharedStaAsync(async () =>
        {
            using var harness = CreateCliFailureHarness();
            Settings settings = new()
            {
                Routines = new RoutinesSettings
                {
                    Items =
                    [
                        new AudioRoutine
                        {
                            Id = "routine-export-1",
                            Name = "Studio",
                            Enabled = true,
                            MasterVolumePercent = 45,
                        }
                    ]
                }
            };
            harness.SettingsService.SaveSettings(settings);
            harness.SetCachedSettings(settings);

            string settingsPath = harness.SettingsService.GetSettingsPath();
            string settingsDir = Path.GetDirectoryName(settingsPath)!;
            string badExtPath = Path.Combine(settingsDir, "routines.txt");
            string exportPath = Path.Combine(settingsDir, "routines.json");

            Assert.False((await harness.ViewModel.ExportRoutinesFromCliAsync(badExtPath, allowAnyPath: false, jsonOutput: false)).Success);

            Assert.False((await harness.ViewModel.ExportRoutinesFromCliAsync(settingsPath, allowAnyPath: false, jsonOutput: true)).Success);

            Assert.True((await harness.ViewModel.ExportRoutinesFromCliAsync(exportPath, allowAnyPath: false, jsonOutput: true)).Success);
            Assert.True(File.Exists(exportPath));

            string nestedExportPath = Path.Combine(settingsDir, "nested-exports", "routines-async.json");
            Assert.True((await harness.ViewModel.ExportRoutinesFromCliAsync(nestedExportPath, allowAnyPath: false, jsonOutput: true)).Success);
            Assert.True(File.Exists(nestedExportPath));

            Assert.Equal(5, (await harness.ViewModel.ImportRoutinesFromCliAsync(Path.Combine(settingsDir, "missing.json"), replaceImport: false, allowAnyPath: false, jsonOutput: false)).ExitCode);

            // Start the import with a clean profile and no unrelated unsaved editor changes.
            var empty = new Settings();
            harness.SettingsService.SaveSettings(empty);
            harness.SetCachedSettings(empty);
            Assert.Empty(harness.ViewModel.GetRoutinesSnapshotForCli());
            Assert.Equal(0, (await harness.ViewModel.ImportRoutinesFromCliAsync(exportPath, replaceImport: true, allowAnyPath: false, jsonOutput: false)).ExitCode);
            Assert.Equal("Studio", Assert.Single(harness.ViewModel.GetRoutinesSnapshotForCli()).Name);
        });

    public void Dispose()
    {
        AppViewModel.ResetTestHooks();
        _workspace.Dispose();
    }

    private AppViewModelHarnessBuilder.AppViewModelInteractionHarness CreateHarness(Settings settings)
    {
        var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(_workspace, Dispatcher.CurrentDispatcher);
        harness.SetCachedSettings(settings);
        return harness;
    }

    [Theory]
    [InlineData("automatic", true, true, false)]
    [InlineData("automatic", true, true, true)]
    [InlineData("automatic", false, false, false)]
    [InlineData("cli", true, false, false)]
    public void OnlyOptedInAutomaticRunsRouteClosedAppsThroughTheProcessHandler(string source, bool enabled, bool expected, bool idle)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            const string app = @"C:\Apps\Voice.exe";
            var routine = new AudioRoutine
            {
                Id = "studio",
                Name = "Studio",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.SteamBigPicture,
                AppAudioRules = [new() { AppPath = app, Output = new() { Id = "headset" }, RouteOnLaunch = enabled }],
            };
            var provider = new FakeRoutineProcessSnapshotProvider();
            using var harness = CreateCliFailureHarness(provider);
            harness.SetCachedSettings(new Settings { Routines = new RoutinesSettings { Items = [routine] } });
            var model = harness.ViewModel;
            var runtime = TestPrivateAccess.GetField<RoutineRuntimeCoordinator>(model, "_routineRuntime");
            var token = TestContext.Current.CancellationToken;
            List<string> writes = [];
            model.RoutineExecutionOperationsForTests = new(
                _ => [new() { Id = "headset" }], (_, target) => target,
                (_, _, _, _, _) => throw new InvalidOperationException("Unexpected reconnect."),
                (_, _, _, _, _) => Task.CompletedTask,
                _ => throw new InvalidOperationException("Unexpected system switch."),
                _ => throw new InvalidOperationException("Unexpected primary app route."),
                _ => throw new InvalidOperationException("Unexpected volume change."))
            {
                CaptureAppAudioRuleSnapshots = _ => ([], RoutineApplicationRouting.CreateRoutineAppStartSnapshotSet([])),
                ApplyAppRoute = (process, playback, device, _) =>
                {
                    if (idle) return new(false, DeferredNoAudio: true);
                    writes.Add($"{process.ProcessId}:{playback}:{device}");
                    return new(true, Applied: true);
                },
            };
            Task run = TestPrivateAccess.InvokeNonPublicTask(model, "ExecuteRoutineForResolvedProcessAsync",
                routine, 0, false, source, null, source == "automatic", token);
            TestPrivateAccess.RunTaskOnDispatcher(run, cancellationToken: token);
            TestPrivateAccess.RunTaskOnDispatcher(model.WaitForQueuedBackgroundTasksForTestsAsync(), cancellationToken: token);
            Assert.Empty(writes);
            Assert.Equal(expected, runtime.Lifetime.LaunchCaptureOptions != null);
            // Enable callbacks only after registration so no real process watcher is started.
            runtime.EnableMonitoring();
            provider.CaptureAllSnapshots.Add(new(72, app, StartTimeUtcTicks: 243));
            provider.SetTryCaptureResult(provider.CaptureAllSnapshots[0]);
            TestPrivateAccess.InvokeNonPublic(model, "OnRoutineAppProcessStarted", 72);
            TestPrivateAccess.RunTaskOnDispatcher(model.WaitForQueuedBackgroundTasksForTestsAsync(), cancellationToken: token);
            if (idle)
            {
                Assert.Empty(writes);
                Assert.Equal((true, false), runtime.Lifetime.PendingLaunchDirections());
                idle = false;
                TestPrivateAccess.InvokeNonPublic(model, "OnAudioSessionCreated", AudioMixerMode.Input);
                TestPrivateAccess.RunTaskOnDispatcher(model.WaitForQueuedBackgroundTasksForTestsAsync(), cancellationToken: token);
                Assert.Empty(writes);
                TestPrivateAccess.InvokeNonPublic(model, "OnAudioSessionCreated", AudioMixerMode.Output);
                TestPrivateAccess.RunTaskOnDispatcher(model.WaitForQueuedBackgroundTasksForTestsAsync(), cancellationToken: token);
                Assert.Equal((false, false), runtime.Lifetime.PendingLaunchDirections());
            }
            if (expected) Assert.Equal("72:True:headset", Assert.Single(writes));
            else Assert.Empty(writes);
        });
    }

    private AppViewModelHarnessBuilder.AppViewModelInteractionHarness CreateCliFailureHarness(IRoutineProcessSnapshotProvider? processes = null)
    {
        var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(_workspace, Dispatcher.CurrentDispatcher, allowBackgroundWork: true, routineProcessSnapshotProvider: processes);
        var reconnectService = new FakeBluetoothReconnectService { NextResult = false };
        var reconnectCoordinator = new BluetoothReconnectCoordinator(reconnectService, Logger.Instance);
        TestPrivateAccess.SetField(harness.ViewModel, "_routineBluetoothReconnectCoordinator", reconnectCoordinator);
        return harness;
    }
}
