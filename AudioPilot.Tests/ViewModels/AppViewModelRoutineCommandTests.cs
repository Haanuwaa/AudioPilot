using System.Windows.Threading;
using AudioPilot.Cli;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.Tests.Helpers;
using AudioPilot.Tests.TestDoubles;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.ViewModels;

[Collection("AppDialogServiceIsolation")]
public sealed class AppViewModelRoutineCommandTests : IDisposable
{
    private readonly TestSettingsWorkspace _workspace = new(nameof(AppViewModelRoutineCommandTests));

    [Theory]
    [InlineData("manual", true, 0, 0, 1)]
    [InlineData("manual", false, 1, 0, 0)]
    [InlineData("hotkey", false, 1, 0, 0)]
    [InlineData("tray", false, 1, 0, 0)]
    [InlineData("cli", false, 0, 0, 0)]
    [InlineData("application-launch", true, 0, 1, 0)]
    public void RoutineFailure_UsesFeedbackForItsExecutionSource(string source, bool overlayEnabled, int dialogs, int notifications, int overlays)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(_workspace, Dispatcher.CurrentDispatcher,
                allowBackgroundWork: true);
            var routine = new AudioRoutine
            {
                Id = "routine-failure",
                Name = "Quiet desk",
                OutputVolumePercent = 35,
                Triggers = [new() { Id = "launch", Kind = RoutineTriggerKind.Application, AppPath = @"C:\Apps\Player.exe" }],
            };
            harness.SetCachedSettings(new Settings { Overlay = new() { Enabled = overlayEnabled }, Routines = new() { Items = [routine] } });
            harness.ViewModel.RoutineExecutionOperationsForTests = new(
                _ => [], (_, target) => target,
                (_, _, _, _, _) => throw new InvalidOperationException("Unexpected reconnect"),
                (_, _, _, _, _) => Task.CompletedTask,
                _ => throw new InvalidOperationException("Unexpected switch"),
                _ => throw new InvalidOperationException("Unexpected application routing"),
                _ => new(false))
            {
                GetConnectedNetworks = () => [],
            };
            var shell = TestPrivateAccess.GetField<AppShellService>(harness.ViewModel, "_shell");
            var tray = TestPrivateAccess.GetField<TestAppTrayIconService>(shell, "_trayService");

            CancellationToken token = TestContext.Current.CancellationToken;
            if (source == "application-launch")
            {
                AudioRoutine skipped = routine.Clone();
                skipped.Conditions = new() { ConnectedNetwork = "Office" };
                Task<RoutineExecutionResult> skip = harness.ViewModel.ExecuteRoutineAsync(skipped, showOverlay: true,
                    executionSource: source, cancellationToken: token);
                TestPrivateAccess.RunTaskOnDispatcher(skip, cancellationToken: token);
                Assert.True(skip.GetAwaiter().GetResult().Skipped);
                Assert.Equal(0, tray.BalloonCalls);
                Assert.Empty(harness.OverlayMessages);
            }

            Task<RoutineExecutionResult> run = harness.ViewModel.ExecuteRoutineAsync(routine, showOverlay: true,
                executionSource: source, cancellationToken: token);
            TestPrivateAccess.RunTaskOnDispatcher(run, cancellationToken: token);
            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.WaitForQueuedBackgroundTasksForTestsAsync(), cancellationToken: token);

            Assert.False(run.GetAwaiter().GetResult().Success);
            Assert.Equal(overlays, harness.OverlayMessages.Count);
            Assert.Equal(notifications, tray.BalloonCalls);
            Assert.Equal(dialogs, harness.Messages.ErrorMessages.Count);
            if (dialogs > 0)
                Assert.Contains(routine.Name, Assert.Single(harness.Messages.ErrorMessages).message, StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnavailableHotkeyGroupRecordsOneSkippedInvocationForAllCandidates(bool unknown)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            var provider = new FakeRoutineProcessSnapshotProvider();
            if (unknown) provider.CaptureAllSnapshots.Add(new(42, string.Empty, ProcessName: "Player", IdentityUnavailable: true));
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(_workspace, Dispatcher.CurrentDispatcher,
                allowBackgroundWork: true, routineProcessSnapshotProvider: provider);
            harness.SetCachedSettings(new Settings
            {
                Routines = new()
                {
                    Items =
            [
                new() { Id = "first", HotkeyCycleGroup = "group", TargetAppPath = @"C:\Apps\Player.exe", RouteToApplication = true, OutputDeviceId = "out" },
                new() { Id = "second", HotkeyCycleGroup = "group", TargetAppPath = @"C:\Apps\Player.exe", RouteToApplication = true, OutputDeviceId = "out" },
            ]
                }
            });
            Task run = TestPrivateAccess.InvokeNonPublicTask(harness.ViewModel, "CycleRoutineHotkeyGroupAsync", "group");
            TestPrivateAccess.RunTaskOnDispatcher(run, cancellationToken: TestContext.Current.CancellationToken);
            var history = TestPrivateAccess.GetField<Lazy<AudioPilot.Services.Diagnostics.ExecutionHistoryService>>(harness.ViewModel, "_executionHistory");
            var entry = Assert.Single(history.Value.GetEntries(kind: ExecutionHistoryKind.Routine));
            Assert.True(entry.Skipped);
            Assert.False(entry.Success);
            Assert.Equal("routine-cycle", entry.Action);
            Assert.Equal(unknown ? CliRoutineExecutionPolicy.TargetAppUnavailableCode : "routine-target-app-not-running", entry.Details!["skipCodes"]);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UncertainApplicationStateHasAccurateEngineAndManualFeedback(bool manual)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            var provider = new FakeRoutineProcessSnapshotProvider();
            provider.CaptureAllSnapshots.Add(new(42, string.Empty, ProcessName: "Player", IdentityUnavailable: true));
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(_workspace, Dispatcher.CurrentDispatcher,
                allowBackgroundWork: true, routineProcessSnapshotProvider: provider);
            var routine = new AudioRoutine { Id = "uncertain", TargetAppPath = @"C:\Apps\Player.exe", RouteToApplication = true, OutputDeviceId = "out" };
            harness.SetCachedSettings(new Settings { Routines = new() { Items = [routine] } });
            if (manual)
            {
                Task run = TestPrivateAccess.InvokeNonPublicTask(harness.ViewModel, "RunRoutineManuallyAsync", routine, "manual");
                TestPrivateAccess.RunTaskOnDispatcher(run, cancellationToken: TestContext.Current.CancellationToken);
            }
            else
            {
                Task<RoutineExecutionResult> run = harness.ViewModel.ExecuteRoutineAsync(routine, showOverlay: true);
                TestPrivateAccess.RunTaskOnDispatcher(run, cancellationToken: TestContext.Current.CancellationToken);
                Assert.Equal(CliRoutineExecutionPolicy.TargetAppUnavailableCode, run.GetAwaiter().GetResult().SkipCode);
            }
            Assert.Contains(harness.OverlayMessages, static message => message.header == "Application state unavailable");
            Assert.DoesNotContain(harness.OverlayMessages, static message => message.header == "Application not running");
            var history = TestPrivateAccess.GetField<Lazy<AudioPilot.Services.Diagnostics.ExecutionHistoryService>>(harness.ViewModel, "_executionHistory");
            var entry = Assert.Single(history.Value.GetEntries(kind: ExecutionHistoryKind.Routine));
            Assert.True(entry.Skipped);
            Assert.False(entry.Success);
            Assert.Equal(CliRoutineExecutionPolicy.TargetAppUnavailableCode, entry.DiagCode);
        });
    }

    [Theory]
    [InlineData("connected")]
    [InlineData("disconnected")]
    [InlineData("unavailable")]
    public void AutomaticJoin_RechecksLiveRequirementsWithoutWritingAudio(string network)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(_workspace, dispatcher, allowBackgroundWork: true);
            var routine = new AudioRoutine
            {
                Id = "shared",
                OutputVolumePercent = 35,
                Conditions = new() { ConnectedNetwork = "Office" },
                Triggers = [new() { Id = "first", Kind = RoutineTriggerKind.Application, AppPath = @"C:\Apps\First.exe" },
                    new() { Id = "second", Kind = RoutineTriggerKind.Application, AppPath = @"C:\Apps\Second.exe" }],
            };
            harness.SetCachedSettings(new Settings { Routines = new() { Items = [routine] } });
            AudioRoutine[] triggers = [.. routine.ExpandAutomaticTriggers()];
            RoutineRuntimeCoordinator runtime = TestPrivateAccess.GetField<RoutineRuntimeCoordinator>(harness.ViewModel, "_routineRuntime");
            runtime.Lifetime.Register(triggers[0], 0, null, cancellationToken: TestContext.Current.CancellationToken);
            int writes = 0;
            harness.ViewModel.RoutineExecutionOperationsForTests = new(
                _ => [], (_, target) => target,
                (_, _, _, _, _) => throw new InvalidOperationException("Unexpected reconnect"),
                (_, _, _, _, _) => Task.CompletedTask,
                _ => throw new InvalidOperationException("Unexpected switch"),
                _ => throw new InvalidOperationException("Unexpected application routing"),
                _ => { Interlocked.Increment(ref writes); return new(true); })
            {
                GetConnectedNetworks = () =>
                {
                    Assert.False(dispatcher.CheckAccess());
                    return network switch { "connected" => ["Office"], "disconnected" => [], _ => throw new InvalidOperationException("Network unavailable") };
                },
            };
            Task<RoutineExecutionResult> activation = TestPrivateAccess.InvokeNonPublicTask<RoutineExecutionResult>(harness.ViewModel,
                "ExecuteRoutineActivationAsync", triggers[1], triggers[1].Clone(), 0, false, "application-focus", null, true, TestContext.Current.CancellationToken);
            TestPrivateAccess.RunTaskOnDispatcher(activation, cancellationToken: TestContext.Current.CancellationToken);
            RoutineExecutionResult result = activation.GetAwaiter().GetResult();
            Assert.True(result.Skipped);
            Assert.Equal(network switch { "connected" => null, "disconnected" => "routine-condition-network-disconnected", _ => "routine-condition-unavailable" }, result.SkipCode);
            Assert.Equal(network == "connected" ? 2 : 1, runtime.Lifetime.Sessions.Count);
            Assert.Equal(0, writes);
        });
    }

    [Fact]
    public void DuplicateRoutineCommand_InsertsDisabledCopyAfterSelectedRoutine()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(_workspace, Dispatcher.CurrentDispatcher);
            AppViewModel viewModel = harness.ViewModel;

            viewModel.Routines.Add(new AudioRoutine
            {
                Id = "routine-1",
                Name = "Desk",
                Enabled = true,
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
                Hotkey = "Ctrl+Alt+D",
                TriggerKind = RoutineTriggerKind.Application,
                TriggerAppPath = @"C:\Apps\Discord\Discord.exe",
                RouteToApplication = true,
                ShowInTrayMenu = true,
            });
            viewModel.Routines.Add(new AudioRoutine
            {
                Id = "routine-2",
                Name = "Headset",
                Enabled = true,
            });
            viewModel.SelectedRoutineIndex = 0;
            viewModel.SelectedRoutines.Add(viewModel.Routines[0]);

            viewModel.DuplicateRoutineCommand.Execute(null);

            Assert.Equal(3, viewModel.Routines.Count);
            AudioRoutine duplicate = viewModel.Routines[1];
            Assert.Equal(1, viewModel.SelectedRoutineIndex);
            Assert.Equal("Desk (Copy)", duplicate.Name);
            Assert.NotEqual("routine-1", duplicate.Id);
            Assert.False(duplicate.Enabled);
            Assert.Equal(string.Empty, duplicate.Hotkey);
            Assert.Equal("out-1", duplicate.OutputDeviceId);
            Assert.Equal(@"C:\Apps\Discord\Discord.exe", duplicate.TriggerAppPath);
            Assert.True(duplicate.RouteToApplication);
            Assert.True(duplicate.ShowInTrayMenu);
            Assert.Equal(2, duplicate.DisplayOrder);
            Assert.Equal(3, viewModel.Routines[2].DisplayOrder);
            Assert.True(viewModel.HasUnsavedRoutineChanges);
        });
    }

    [Fact]
    public void RoutineNamesUseTheActiveLanguageOnlyWhenCreated()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(_workspace, Dispatcher.CurrentDispatcher);
            var model = harness.ViewModel;
            model.SettingsLanguageDraft = "es";
            model.Routines.Add(new AudioRoutine { Id = "desk", Name = "Rutina 1" });
            model.Routines.Add(new AudioRoutine { Id = "copy", Name = "Rutina 1 (copia)" });
            Assert.Equal("Rutina 2", model.BuildNextRoutineName());
            model.SelectedRoutineIndex = 0;
            model.DuplicateRoutineCommand.Execute(null);
            model.SettingsLanguageDraft = "en";
            Assert.Equal("Routine 1", model.BuildNextRoutineName());
            Assert.Equal("Rutina 1 (copia 2)", model.Routines[1].Name);
        });
    }

    [Fact]
    public void DuplicateNameDoesNotSplitAnEmojiAtTheLengthLimit()
    {
        string prefix = new('a', AudioRoutine.MaxNameLength - " (Copy)".Length - 1);
        Assert.Equal(prefix + " (Copy)", AppViewModel.BuildDuplicateRoutineName(prefix + "🎧", [], () => "Fallback"));
        string shorter = prefix[..^3];
        Assert.Equal(shorter + " (Copy)", AppViewModel.BuildDuplicateRoutineName(shorter + "👩🏽‍💻", [], () => "Fallback"));
        Assert.Equal(shorter + "🇨🇦 (Copy)", AppViewModel.BuildDuplicateRoutineName(shorter + "🇨🇦!", [], () => "Fallback"));
    }

    [Fact]
    public void DuplicateRoutineCommand_UsesIncrementedDuplicateSuffix_WhenPreferredNameAlreadyExists()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(_workspace, Dispatcher.CurrentDispatcher);
            AppViewModel viewModel = harness.ViewModel;

            viewModel.Routines.Add(new AudioRoutine { Id = "routine-1", Name = "Desk" });
            viewModel.Routines.Add(new AudioRoutine { Id = "routine-2", Name = "Desk (Copy)" });
            viewModel.SelectedRoutineIndex = 0;

            viewModel.DuplicateRoutineCommand.Execute(null);

            Assert.Equal("Desk (Copy 2)", viewModel.Routines[1].Name);
        });
    }

    [Fact]
    public void DuplicateRoutineCommand_TruncatesSourceName_ToPreserveDuplicateSuffixWithinLimit()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(_workspace, Dispatcher.CurrentDispatcher);
            AppViewModel viewModel = harness.ViewModel;

            viewModel.Routines.Add(new AudioRoutine
            {
                Id = "routine-1",
                Name = "VeryLongRoutineNameIndeed",
            });
            viewModel.SelectedRoutineIndex = 0;

            viewModel.DuplicateRoutineCommand.Execute(null);

            string duplicateName = viewModel.Routines[1].Name;
            Assert.Equal("VeryLongRoutineNameIndeed (Copy)", duplicateName);
        });
    }

    [Fact]
    public void DuplicateRoutineCommand_TruncatesFurther_WhenIncrementedSuffixIsNeeded()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(_workspace, Dispatcher.CurrentDispatcher);
            AppViewModel viewModel = harness.ViewModel;

            viewModel.Routines.Add(new AudioRoutine { Id = "routine-1", Name = "VeryLongRoutineNameIndeed" });
            viewModel.Routines.Add(new AudioRoutine { Id = "routine-2", Name = "VeryLongRoutineNameIndeed (Copy)" });
            viewModel.SelectedRoutineIndex = 0;

            viewModel.DuplicateRoutineCommand.Execute(null);

            string duplicateName = viewModel.Routines[1].Name;
            Assert.Equal("VeryLongRoutineNameIndeed (Copy 2)", duplicateName);
        });
    }

    [Fact]
    public void CopyRoutineCommand_WritesStructuredSummaryToClipboardWriter()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(_workspace, Dispatcher.CurrentDispatcher);
            AppViewModel viewModel = harness.ViewModel;
            viewModel.Routines.Add(new AudioRoutine
            {
                Id = "routine-1",
                Name = "Desk",
                Enabled = false,
                OutputDeviceId = "out",
                OutputDeviceName = "Speakers",
                InputDeviceId = "in",
                InputDeviceName = "USB Mic",
                CommunicationsOutput = new() { Id = "calls", Name = "Headset" },
                OutputMuteAction = RoutineMuteAction.Mute,
                OutputVolumePercent = 35,
                Conditions = new() { ConnectedNetwork = "Home" },
                Hotkey = "Ctrl+Alt+D",
                ShowInTrayMenu = true,
            });
            viewModel.SelectedRoutineIndex = 0;
            viewModel.SelectedRoutines.Add(viewModel.Routines[0]);

            string? copiedText = null;
            Func<string, bool> originalWriter = AppViewModel.RoutineClipboardTextWriter;
            AppViewModel.RoutineClipboardTextWriter = text =>
            {
                copiedText = text;
                return true;
            };

            try
            {
                viewModel.CopyRoutineCommand.Execute(null);
                TestPrivateAccess.RunTaskOnDispatcher(
                    Assert.IsType<RelayCommand>(viewModel.CopyRoutineCommand).LastExecutionTaskForTests);
            }
            finally
            {
                AppViewModel.RoutineClipboardTextWriter = originalWriter;
            }

            Assert.NotNull(copiedText);
            Assert.Contains("Routine: Desk", copiedText, StringComparison.Ordinal);
            Assert.Contains("Status: Disabled", copiedText, StringComparison.Ordinal);
            Assert.Contains("Output: Speakers", copiedText, StringComparison.Ordinal);
            Assert.Contains("Input: USB Mic", copiedText, StringComparison.Ordinal);
            Assert.Contains("Triggers: Shortcut: Ctrl+Alt+D | Tray menu", copiedText, StringComparison.Ordinal);
            Assert.Contains("Communications output: Headset", copiedText, StringComparison.Ordinal);
            Assert.Contains("Output: Mute", copiedText, StringComparison.Ordinal);
            Assert.Contains("Output volume: 35%", copiedText, StringComparison.Ordinal);
            Assert.Contains("Conditions:", copiedText, StringComparison.Ordinal);
            Assert.Contains("Home", copiedText, StringComparison.Ordinal);
            Assert.DoesNotContain("Timing:", copiedText, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void CopyRoutineCommand_ShowsError_WhenClipboardWriterFails()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(_workspace, Dispatcher.CurrentDispatcher);
            AppViewModel viewModel = harness.ViewModel;
            viewModel.Routines.Add(new AudioRoutine { Id = "routine-1", Name = "Desk" });
            viewModel.SelectedRoutineIndex = 0;
            viewModel.SelectedRoutines.Add(viewModel.Routines[0]);

            Func<string, bool> originalWriter = AppViewModel.RoutineClipboardTextWriter;
            AppViewModel.RoutineClipboardTextWriter = static _ => false;

            try
            {
                viewModel.CopyRoutineCommand.Execute(null);
                TestPrivateAccess.RunTaskOnDispatcher(
                    Assert.IsType<RelayCommand>(viewModel.CopyRoutineCommand).LastExecutionTaskForTests);
            }
            finally
            {
                AppViewModel.RoutineClipboardTextWriter = originalWriter;
            }

            Assert.Contains(
                harness.Messages.ErrorMessages,
                entry => entry.message.Contains("clipboard", StringComparison.OrdinalIgnoreCase));
        });
    }

    [Fact]
    public void RunSelectedRoutineCommand_RequiresOneEnabledSelection()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(_workspace, Dispatcher.CurrentDispatcher);
            AppViewModel viewModel = harness.ViewModel;
            var routine = new AudioRoutine { Id = "first", Name = "First", OutputVolumePercent = 35 };
            viewModel.Routines.Add(routine);
            var command = Assert.IsType<RelayCommand>(viewModel.RunSelectedRoutineCommand);
            Assert.False(command.CanExecute(null));
            viewModel.SelectedRoutineIndex = 0;
            viewModel.SelectedRoutines.Add(routine);
            Assert.True(command.CanExecute(null));
            int notifications = 0;
            command.CanExecuteChanged += (_, _) => notifications++;
            routine.Enabled = false;
            Assert.False(command.CanExecute(null));
            Assert.True(notifications > 0);
            routine.Enabled = true;
            var other = new AudioRoutine { Id = "second", Name = "Second", OutputVolumePercent = 50 };
            viewModel.Routines.Add(other);
            viewModel.SelectedRoutines.Add(other);
            Assert.False(command.CanExecute(null));
            viewModel.SelectedRoutines.Remove(other);
            Assert.True(command.CanExecute(null));
            viewModel.Cleanup();
            Assert.False(command.CanExecute(null));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RunSelectedRoutineCommand_UsesDraftWithoutSaving_AndRespectsConditions(bool deviceAvailable)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(_workspace, Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
            AppViewModel viewModel = harness.ViewModel;
            var saved = new AudioRoutine
            {
                Id = "draft",
                Name = "Draft",
                OutputVolumePercent = 35,
                Conditions = new() { Device = new() { Id = "required", Playback = false } }
            };
            harness.SetCachedSettings(new Settings { Routines = new RoutinesSettings { Items = [saved] } });
            var draft = saved.Clone();
            viewModel.Routines.Add(draft);
            draft.OutputVolumePercent = 55;
            viewModel.SelectedRoutineIndex = 0;
            viewModel.SelectedRoutines.Add(draft);
            List<decimal> volumes = [];
            viewModel.RoutineExecutionOperationsForTests = new(
                _ => deviceAvailable ? [new() { Id = "required" }] : [], (_, target) => target,
                (_, _, _, _, _) => throw new InvalidOperationException("Unexpected reconnect."),
                (_, _, _, _, _) => Task.CompletedTask,
                _ => throw new InvalidOperationException("Unexpected device switch."),
                _ => throw new InvalidOperationException("Unexpected application routing."),
                request => { volumes.Add(request.Percent); return new(true); });
            var command = Assert.IsType<RelayCommand>(viewModel.RunSelectedRoutineCommand);
            command.Execute(null);
            TestPrivateAccess.RunTaskOnDispatcher(command.LastExecutionTaskForTests);
            Assert.Equal(deviceAvailable ? [55m] : Array.Empty<decimal>(), volumes);
            Assert.Equal(deviceAvailable ? RoutineLastRunState.Succeeded : RoutineLastRunState.Skipped, draft.LastRunState);
            Assert.Equal(35, saved.OutputVolumePercent);
            Assert.True(viewModel.HasUnsavedRoutineChanges);
            Assert.False(File.Exists(Path.Combine(_workspace.PrimaryDir, "settings.json")));
        });
    }

    [Fact]
    public void QueuedExit_RechecksTheRecipientAfterWaitingForAudioOwnership()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(_workspace, Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
            var routine = new AudioRoutine
            {
                Id = "exit",
                OutputVolumePercent = 35,
                TriggerKind = RoutineTriggerKind.Application,
                ApplicationTriggerMode = ApplicationTriggerMode.AppExit,
                TriggerAppPath = @"C:\Apps\Player.exe"
            };
            harness.SetCachedSettings(new Settings { Routines = new() { Items = [routine] } });
            AudioRoutine configured = Assert.Single(routine.ExpandAutomaticTriggers());
            var runtime = TestPrivateAccess.GetField<RoutineRuntimeCoordinator>(harness.ViewModel, "_routineRuntime");
            runtime.Lifetime.Synchronize([configured], [], [configured]);
            runtime.ApplicationExits.Configure([configured]);
            runtime.ApplicationExits.Seed([new(1, routine.TriggerAppPath)], runtime.ApplicationExits.Generation);
            AudioRoutine pending = Assert.Single(runtime.ApplicationExits.ObserveStop(1, []).Routines);
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<bool> blocker = runtime.Lifetime.RunActivationAsync(new() { Id = "blocker", OutputVolumePercent = 20 }, 0,
                token => release.Task.WaitAsync(token), isManual: true, cancellationToken: TestContext.Current.CancellationToken);
            int writes = 0;
            harness.ViewModel.RoutineExecutionOperationsForTests = new(
                _ => [], (_, target) => target,
                (_, _, _, _, _) => throw new InvalidOperationException("Unexpected reconnect"),
                (_, _, _, _, _) => Task.CompletedTask,
                _ => throw new InvalidOperationException("Unexpected device switch"),
                _ => throw new InvalidOperationException("Unexpected routing"),
                _ => { writes++; return new(true); });
            Task<RoutineExecutionResult> activation = TestPrivateAccess.InvokeNonPublicTask<RoutineExecutionResult>(harness.ViewModel,
                "ExecuteRoutineForResolvedProcessAsync", pending, 0, false, "application-exit", null, true, TestContext.Current.CancellationToken);
            try
            {
                Assert.False(activation.IsCompleted);
                runtime.ApplicationExits.CompleteStart(runtime.ApplicationExits.BeginStart(2), new(2, routine.TriggerAppPath));
            }
            finally { release.TrySetResult(true); }
            TestPrivateAccess.RunTaskOnDispatcher(Task.WhenAll(blocker, activation), cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(activation.GetAwaiter().GetResult().Skipped);
            Assert.Equal(0, writes);
        });
    }

    public void Dispose()
    {
        _workspace.Dispose();
    }

    private static void EnsureApplication()
    {
        TestExecutionGuards.EnsureSharedWpfApplication();
    }
}
