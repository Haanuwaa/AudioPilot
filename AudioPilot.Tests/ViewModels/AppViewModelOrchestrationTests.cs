using System.Windows;
using System.Windows.Threading;
using AudioPilot.Constants;
using AudioPilot.Coordinators;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using AudioPilot.Tests.TestDoubles;
using AudioPilot.ViewModels;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace AudioPilot.Tests.ViewModels;

[Collection("DeviceCacheHelperIsolation")]
public sealed class AppViewModelOrchestrationTests
{

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    [InlineData(2, 3)]
    [InlineData(3, 0)]
    public void ResolveNextSettingsTabIndex_CyclesAcrossFourTabs(int current, int expected)
    {
        int next = AppViewModel.ResolveNextSettingsTabIndex(current);

        Assert.Equal(expected, next);
    }

    [Theory]
    [InlineData("0", 0)]
    [InlineData("1", 1)]
    [InlineData("2", 2)]
    [InlineData("3", 3)]
    public void ResolveSettingsTabIndex_AcceptsEveryMainTab(string parameter, int expected)
    {
        int? tabIndex = AppViewModel.ResolveSettingsTabIndex(parameter);

        Assert.Equal(expected, tabIndex);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("-1")]
    [InlineData("4")]
    [InlineData("settings")]
    public void ResolveSettingsTabIndex_RejectsInvalidParameters(string? parameter)
    {
        Assert.Null(AppViewModel.ResolveSettingsTabIndex(parameter));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public void ShouldApplySettingsTabSave_ReturnsExpectedValue(int tabIndex, bool expected)
    {
        bool result = AppViewModel.ShouldApplySettingsTabSave(tabIndex);

        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(3, false)]
    public void ShouldSaveRoutinesTab_ReturnsExpectedValue(int tabIndex, bool expected)
    {
        bool result = AppViewModel.ShouldSaveRoutinesTab(tabIndex);

        Assert.Equal(expected, result);
    }

    [Fact]
    public void ResumeHotkeyRegistrationResult_FailedCount_AndAllSucceeded_AggregateCorrectly()
    {
        var allGood = new ResumeHotkeyRegistrationResult(
            ToggleAppVisibilityRegistered: true,
            MediaHotkeysRegistered: true,
            MuteHotkeysRegistered: true,
            ListenToInputRegistered: true,
            VolumeStepHotkeysRegistered: true,
            OutputSwitchRegistered: true,
            InputSwitchRegistered: true,
            OutputReverseSwitchRegistered: true,
            InputReverseSwitchRegistered: true);

        var partial = new ResumeHotkeyRegistrationResult(
            ToggleAppVisibilityRegistered: false,
            MediaHotkeysRegistered: false,
            MuteHotkeysRegistered: true,
            ListenToInputRegistered: false,
            VolumeStepHotkeysRegistered: true,
            OutputSwitchRegistered: true,
            InputSwitchRegistered: false,
            OutputReverseSwitchRegistered: true,
            InputReverseSwitchRegistered: true);

        Assert.True(allGood.AllSucceeded);
        Assert.Equal(0, allGood.FailedCount);

        Assert.False(partial.AllSucceeded);
        Assert.Equal(4, partial.FailedCount);
    }

    [Fact]
    public async Task CliRefreshWaitsForQueuedFullRefresh()
    {
        using var workspace = new TestSettingsWorkspace(nameof(AppViewModelOrchestrationTests));
        using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
        var vm = harness.ViewModel;
        Assert.True(vm.TryBeginRefreshCycle());
        Task joined = vm.RefreshFromCliAsync();
        Assert.False(joined.IsCompleted);
        var coordinator = TestPrivateAccess.GetField<AppRefreshCoordinator>(vm, "_refreshCoordinator");
        Assert.True(coordinator.TryConsumePendingRefresh(out var origin));
        Assert.Equal(RefreshOrigin.Cli, origin);
        vm.EndRefreshCycle();
        await joined.WaitAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task RefreshDevicesForHotplugAsync_WhenRefreshAlreadyInProgress_LogsSkipAndQueuesSingleRerun()
    {
        using var loggerScope = new TestLoggerScope(nameof(AppViewModelOrchestrationTests), "refresh-coalesce.log", LogLevel.Debug);
        using var viewModelWorkspace = new TestSettingsWorkspace(nameof(AppViewModelOrchestrationTests));
        using var viewModelHarness = AppViewModelHarnessBuilder.CreateInteractionHarness(viewModelWorkspace, Dispatcher.CurrentDispatcher, logger: loggerScope.Logger, allowBackgroundWork: true);
        viewModelHarness.SetCachedSettings(new Settings());
        AppViewModel viewModel = viewModelHarness.ViewModel;

        Assert.True(viewModel.TryBeginRefreshCycle());

        Task joined = viewModel.RefreshDevicesForHotplugAsync(TestContext.Current.CancellationToken);
        Assert.False(joined.IsCompleted);

        Assert.True(TestPrivateAccess.GetField<AppRefreshCoordinator>(viewModel, "_refreshCoordinator").TryConsumePendingRefresh(out _));
        Assert.True(viewModel.IsRefreshing);

        viewModel.EndRefreshCycle();
        await joined.WaitAsync(TestContext.Current.CancellationToken);
        Assert.False(viewModel.IsRefreshing);

        string logText = loggerScope.DisposeAndReadLogText();

        Assert.Contains(AppConstants.Audio.LogEvents.ViewModel.App.RefreshSkip, logText, StringComparison.Ordinal);
        Assert.Contains("reason=in-progress", logText, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HotplugWaiter_CancellationIsIndependentAndOwnerFailureSkipsPostRefresh(bool ownerSucceeds)
    {
        using var workspace = new TestSettingsWorkspace(nameof(AppViewModelOrchestrationTests));
        using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher,
            logger: Logger.Instance, allowBackgroundWork: true);
        harness.SetCachedSettings(new Settings());
        AppViewModel viewModel = harness.ViewModel;
        using var stale = new CancellationTokenSource();
        Assert.True(viewModel.TryBeginRefreshCycle());
        Task previous = viewModel.RefreshDevicesForHotplugAsync(stale.Token);
        Task current = viewModel.RefreshDevicesForHotplugAsync(TestContext.Current.CancellationToken);
        stale.Cancel();
        Assert.False(current.IsCompleted);
        Assert.True(viewModel.IsRefreshing);
        viewModel.EndRefreshCycle(ownerSucceeds);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => previous);
        if (ownerSucceeds) await current;
        else await Assert.ThrowsAnyAsync<OperationCanceledException>(() => current);
        Assert.False(viewModel.IsRefreshing);
    }

    [Fact]
    public void RefreshDevicesForHotplugAsync_FaultWithPendingRequest_ReleasesOwnership()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var viewModelWorkspace = new TestSettingsWorkspace(nameof(AppViewModelOrchestrationTests));
            using var viewModelHarness = AppViewModelHarnessBuilder.CreateInteractionHarness(viewModelWorkspace, Dispatcher.CurrentDispatcher, logger: Logger.Instance, allowBackgroundWork: true);
            viewModelHarness.SetCachedSettings(new Settings());
            AppViewModel viewModel = viewModelHarness.ViewModel;
            var coordinator = TestPrivateAccess.GetField<AppRefreshCoordinator>(viewModel, "_refreshCoordinator");
            viewModel.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(AppViewModel.IsRefreshing) && viewModel.IsRefreshing)
                    coordinator.MarkPendingRefresh();
            };

            var shell = TestPrivateAccess.GetField<AppShellService>(viewModel, "_shell");
            TestPrivateAccess.SetField<AppShellService?>(viewModel, "_shell", null);
            try
            {
                Assert.Throws<NullReferenceException>(() => viewModel.RefreshDevicesForHotplugAsync(TestContext.Current.CancellationToken).GetAwaiter().GetResult());
            }
            finally
            {
                TestPrivateAccess.SetField(viewModel, "_shell", shell);
            }

            Assert.False(viewModel.IsRefreshing);
            Assert.False(coordinator.TryConsumePendingRefresh(out _));
            Assert.True(viewModel.TryBeginRefreshCycle());
            viewModel.EndRefreshCycle();
        });
    }

    [Fact]
    public async Task SettingsChangeCheck_DoesNotAcknowledgeAnUnappliedFile()
    {
        using var workspace = new TestSettingsWorkspace(nameof(AppViewModelOrchestrationTests));
        string path = Path.Combine(workspace.PrimaryDir, "settings.json");
        await File.WriteAllTextAsync(path, "{}", TestContext.Current.CancellationToken);
        using var viewModelHarness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace.PrimaryDir, workspace.FallbackDir, Dispatcher.CurrentDispatcher, logger: Logger.Instance, allowBackgroundWork: true);
        viewModelHarness.SetCachedSettings(new Settings());
        AppViewModel viewModel = viewModelHarness.ViewModel;

        Assert.True(await TestPrivateAccess.InvokeNonPublicTask<bool>(viewModel, "HasSettingsFileChangedAsync"));
        Assert.True(await TestPrivateAccess.InvokeNonPublicTask<bool>(viewModel, "HasSettingsFileChangedAsync"));
        Assert.Equal(default, TestPrivateAccess.GetField<DateTime>(viewModel, "_lastSettingsWriteTime"));
    }

    [Fact]
    public async Task SettingsRefreshRead_DoesNotReplaceCurrentSettingsWithRecoveryDefaults()
    {
        using var workspace = new TestSettingsWorkspace(nameof(AppViewModelOrchestrationTests));
        string path = Path.Combine(workspace.PrimaryDir, "settings.json");
        await File.WriteAllTextAsync(path, "{", TestContext.Current.CancellationToken);
        var settings = new Settings { App = new() { Theme = AppTheme.Dark } };
        using var viewModelHarness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace.PrimaryDir, workspace.FallbackDir, Dispatcher.CurrentDispatcher, logger: Logger.Instance, allowBackgroundWork: true);
        viewModelHarness.SetCachedSettings(settings);
        AppViewModel viewModel = viewModelHarness.ViewModel;

        await Assert.ThrowsAsync<System.Text.Json.JsonException>(() => TestPrivateAccess.InvokeNonPublicTask<(Settings, DateTime)>(viewModel, "LoadSettingsForRefreshAsync"));

        Assert.Same(settings, TestPrivateAccess.GetField<Settings>(viewModel, "_cachedSettings"));
        Assert.Equal(default, TestPrivateAccess.GetField<DateTime>(viewModel, "_lastSettingsWriteTime"));
        await File.WriteAllTextAsync(path, "{\"SchemaVersion\":\"1.0.0\",\"App\":{\"Theme\":\"Light\"}}", TestContext.Current.CancellationToken);
        var reloaded = await TestPrivateAccess.InvokeNonPublicTask<(Settings Settings, DateTime WriteTime)>(viewModel, "LoadSettingsForRefreshAsync");
        Assert.Equal(AppTheme.Light, reloaded.Settings.App.Theme);
    }

    [Fact]
    public async Task RefreshDevicesForHotplugAsync_CollapsesMultipleOverlappingRequestsIntoSingleRerun()
    {
        using var viewModelWorkspace = new TestSettingsWorkspace(nameof(AppViewModelOrchestrationTests));
        using var viewModelHarness = AppViewModelHarnessBuilder.CreateInteractionHarness(viewModelWorkspace, Dispatcher.CurrentDispatcher, logger: Logger.Instance, allowBackgroundWork: true);
        viewModelHarness.SetCachedSettings(new Settings());
        AppViewModel viewModel = viewModelHarness.ViewModel;

        Assert.False(viewModel.IsRefreshing);
        Assert.True(viewModel.TryBeginRefreshCycle());
        Assert.True(viewModel.IsRefreshing);

        Task first = viewModel.RefreshDevicesForHotplugAsync(TestContext.Current.CancellationToken);
        Task second = viewModel.RefreshDevicesForHotplugAsync(TestContext.Current.CancellationToken);
        Assert.False(first.IsCompleted);
        Assert.False(second.IsCompleted);

        Assert.True(TestPrivateAccess.GetField<AppRefreshCoordinator>(viewModel, "_refreshCoordinator").TryConsumePendingRefresh(out _));
        Assert.True(viewModel.IsRefreshing);

        Assert.False(TestPrivateAccess.GetField<AppRefreshCoordinator>(viewModel, "_refreshCoordinator").TryConsumePendingRefresh(out _));
        viewModel.EndRefreshCycle();
        await Task.WhenAll(first, second).WaitAsync(TestContext.Current.CancellationToken);
        Assert.False(viewModel.IsRefreshing);
    }

    [Fact]
    public void RefreshDevicesForHotplugAsync_WhenCalledFromWorkerThread_RaisesRefreshStateOnDispatcher()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var workspace = new TestSettingsWorkspace(nameof(AppViewModelOrchestrationTests));
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
            AppViewModel viewModel = harness.ViewModel;
            AppShellService shell = TestPrivateAccess.GetField<AppShellService>(viewModel, "_shell");
            TestAppMainWindowManager shellManager = TestPrivateAccess.GetField<TestAppMainWindowManager>(shell, "_windowManager");
            shellManager.VisibilityWindow = TestWindowFactory.CreateOffscreenWindow();

            int dispatcherThreadId = Environment.CurrentManagedThreadId;
            int isRefreshingNotificationThreadId = 0;

            viewModel.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(AppViewModel.IsRefreshing) && isRefreshingNotificationThreadId == 0)
                {
                    isRefreshingNotificationThreadId = Environment.CurrentManagedThreadId;
                }
            };

            Task refreshTask = Task.Run(() => viewModel.RefreshDevicesForHotplugAsync(TestContext.Current.CancellationToken));

            TestPrivateAccess.RunTaskOnDispatcher(refreshTask);

            Assert.Equal(dispatcherThreadId, isRefreshingNotificationThreadId);
            Assert.False(viewModel.IsRefreshing);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RefreshAvailableDevices_PreservesEditsDuringEnumerationAndHonorsCleanup(bool cleanup)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var workspace = new TestSettingsWorkspace(nameof(AppViewModelOrchestrationTests));
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
            AppViewModel viewModel = harness.ViewModel;
            var outputDevice = new CycleDevice { Id = "edited-output", Name = "Edited output" };
            var inputDevice = new CycleDevice { Id = "edited-input", Name = "Edited input" };
            using var releaseEnumeration = new ManualResetEventSlim();
            var workerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Task worker = ComThreadingHelper.RunOnCoreAudioThreadAsync(() =>
            {
                workerStarted.SetResult();
                Assert.True(releaseEnumeration.Wait(TimeSpan.FromSeconds(5)));
            });

            Task? refresh = null;
            int collectionChangeCount = 0;
            bool allChangesOnDispatcher = true;
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            viewModel.AvailableOutputDeviceNames.CollectionChanged += (_, _) =>
            {
                collectionChangeCount++;
                allChangesOnDispatcher &= dispatcher.CheckAccess();
            };

            try
            {
                TestPrivateAccess.RunTaskOnDispatcher(workerStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)));
                refresh = viewModel.RefreshAvailableDeviceCollectionsAsync(viewModel.ShutdownToken);
                Assert.False(refresh.IsCompleted);

                viewModel.OutputCycleDevices.Add(outputDevice);
                viewModel.InputCycleDevices.Add(inputDevice);
                viewModel.SelectedOutputCycleDevices.Add(outputDevice);
                viewModel.SelectedInputCycleDevices.Add(inputDevice);
                viewModel.SetIsCleaningUpForTests(cleanup);
            }
            finally
            {
                releaseEnumeration.Set();
                TestPrivateAccess.RunTaskOnDispatcher(worker.WaitAsync(TimeSpan.FromSeconds(5)));
                if (refresh != null)
                {
                    TestPrivateAccess.RunTaskOnDispatcher(refresh.WaitAsync(TimeSpan.FromSeconds(5)));
                }
                viewModel.SetIsCleaningUpForTests(false);
            }

            Assert.Contains(outputDevice, viewModel.OutputCycleDevices);
            Assert.Contains(inputDevice, viewModel.InputCycleDevices);
            Assert.Contains(outputDevice, viewModel.SelectedOutputCycleDevices);
            Assert.Contains(inputDevice, viewModel.SelectedInputCycleDevices);
            Assert.Equal(cleanup, collectionChangeCount == 0);
            Assert.True(allChangesOnDispatcher);
        });
    }

    [Fact]
    public void InitializeAsync_DoesNotBlockDispatcherOnDeviceEnumerationAndHonorsCleanup()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var workspace = new TestSettingsWorkspace(nameof(AppViewModelOrchestrationTests));
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
            AppViewModel viewModel = harness.ViewModel;
            using var releaseEnumeration = new ManualResetEventSlim();
            var workerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Task worker = ComThreadingHelper.RunOnCoreAudioThreadAsync(() =>
            {
                workerStarted.SetResult();
                Assert.True(releaseEnumeration.Wait(TimeSpan.FromSeconds(5)));
            });
            Task? initialization = null;
            try
            {
                TestPrivateAccess.RunTaskOnDispatcher(workerStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)));
                initialization = viewModel.InitializeAsync(noSettingsFileExists: false);
                Assert.False(initialization.IsCompleted);
                Assert.Empty(viewModel.AvailableOutputDeviceNames);
                Assert.Empty(viewModel.AvailableInputDeviceNames);
                viewModel.SetIsCleaningUpForTests(true);
            }
            finally
            {
                releaseEnumeration.Set();
                TestPrivateAccess.RunTaskOnDispatcher(worker.WaitAsync(TimeSpan.FromSeconds(5)));
                if (initialization != null)
                    TestPrivateAccess.RunTaskOnDispatcher(initialization.WaitAsync(TimeSpan.FromSeconds(5)));
                viewModel.SetIsCleaningUpForTests(false);
            }
            Assert.Empty(viewModel.AvailableOutputDeviceNames);
            Assert.Empty(viewModel.AvailableInputDeviceNames);
        });
    }

    [Fact]
    public void HandleWindowVisibilityChanged_WhenCleaningUp_SkipsQueuedRefresh()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var viewModelWorkspace = new TestSettingsWorkspace(nameof(AppViewModelOrchestrationTests));
            using var viewModelHarness = CreateOrchestrationHarness(viewModelWorkspace, logger: Logger.Instance);
            AppViewModel viewModel = viewModelHarness.ViewModel;

            viewModel.SetIsCleaningUpForTests(true);

            viewModel.HandleWindowVisibilityChanged(true);

            Assert.Equal(0, viewModel.GetBackgroundTaskCountForTests());
            viewModel.SetIsCleaningUpForTests(false);
        });
    }

    [Fact]
    public void HandleWindowVisibilityChanged_WhenVisibleOnSettingsTab_DoesNotAcquireSessionMonitoring()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var workspace = new TestSettingsWorkspace(nameof(AppViewModelOrchestrationTests));
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher);
            harness.ViewModel.MarkStartupVisibilityResolved();
            harness.ViewModel.SelectedSettingsTabIndex = 3;

            harness.ViewModel.HandleWindowVisibilityChanged(true);

            Assert.Equal(0, harness.Audio.GetSessionMonitoringConsumerCountForTests(AudioMixerMode.Output));
            Assert.Equal(0, harness.Audio.GetSessionMonitoringConsumerCountForTests(AudioMixerMode.Input));
        });
    }

    [Fact]
    public void HandleWindowVisibilityChanged_FirstVisibleAfterStartupInit_SkipsDuplicateRestoreRefresh_ThenRefreshesOnLaterRestore()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var workspace = new TestSettingsWorkspace(nameof(AppViewModelOrchestrationTests));
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
            AppViewModel viewModel = harness.ViewModel;

            TestPrivateAccess.RunTaskOnDispatcher(viewModel.InitializeAsync(noSettingsFileExists: false).WaitAsync(TimeSpan.FromSeconds(5)));
            viewModel.MarkStartupVisibilityResolved();
            viewModel.SelectedSettingsTabIndex = 3;

            viewModel.HandleWindowVisibilityChanged(true);
            Assert.Null(TestPrivateAccess.GetField<CancellationTokenSource?>(viewModel, "_windowRestoreRefreshCts"));

            viewModel.HandleWindowVisibilityChanged(false);
            viewModel.HandleWindowVisibilityChanged(true);
            Assert.NotNull(TestPrivateAccess.GetField<CancellationTokenSource?>(viewModel, "_windowRestoreRefreshCts"));
        });
    }

    [Fact]
    public void ShowWindow_WhenStartupVisibilityIsPending_DoesNotAcquireHiddenSessionMonitoring()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var workspace = new TestSettingsWorkspace(nameof(AppViewModelOrchestrationTests));
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher);
            harness.ViewModel.SelectedSettingsTabIndex = 0;

            harness.ViewModel.ShowWindow();

            Assert.True(harness.ViewModel.HasInteractiveShowRequest);
            Assert.Equal(0, harness.Audio.GetSessionMonitoringConsumerCountForTests(AudioMixerMode.Output));
            Assert.Equal(0, harness.Audio.GetSessionMonitoringConsumerCountForTests(AudioMixerMode.Input));
        });
    }

    [Fact]
    public void HandleWindowVisibilityChanged_WhenStateDoesNotChange_SkipsDuplicateHiddenWork()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var loggerScope = new TestLoggerScope(nameof(AppViewModelOrchestrationTests), "visibility-dedupe.log", LogLevel.Debug);
            using var workspace = new TestSettingsWorkspace(nameof(AppViewModelOrchestrationTests));
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher, logger: loggerScope.Logger);

            harness.ViewModel.MarkStartupVisibilityResolved();
            harness.ViewModel.HandleWindowVisibilityChanged(false);
            harness.ViewModel.HandleWindowVisibilityChanged(false);

            string logText = loggerScope.DisposeAndReadLogText();
            Assert.Equal(1, CountOccurrences(logText, "mixer-idle-trim | context=window-hidden"));
        });
    }

    [Fact]
    public void SelectedSettingsTabIndex_WhenWindowVisibleEnteringEditorTab_AcquiresSessionMonitoring()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var workspace = new TestSettingsWorkspace(nameof(AppViewModelOrchestrationTests));
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher);
            harness.ViewModel.MarkStartupVisibilityResolved();
            harness.ViewModel.SelectedSettingsTabIndex = 3;
            harness.ViewModel.HandleWindowVisibilityChanged(true);

            harness.ViewModel.SelectedSettingsTabIndex = 0;

            Assert.Equal(1, harness.Audio.GetSessionMonitoringConsumerCountForTests(AudioMixerMode.Output));
            Assert.Equal(1, harness.Audio.GetSessionMonitoringConsumerCountForTests(AudioMixerMode.Input));
        });
    }

    [Fact]
    public void SelectedSettingsTabIndex_WhenWindowVisibleLeavingEditorTab_ReleasesSessionMonitoring()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var workspace = new TestSettingsWorkspace(nameof(AppViewModelOrchestrationTests));
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher);
            harness.ViewModel.MarkStartupVisibilityResolved();
            harness.ViewModel.SelectedSettingsTabIndex = 0;
            harness.ViewModel.HandleWindowVisibilityChanged(true);

            harness.ViewModel.SelectedSettingsTabIndex = 3;

            Assert.Equal(0, harness.Audio.GetSessionMonitoringConsumerCountForTests(AudioMixerMode.Output));
            Assert.Equal(0, harness.Audio.GetSessionMonitoringConsumerCountForTests(AudioMixerMode.Input));
        });
    }

    [Fact]
    public void SelectedSettingsTabIndex_WhenWindowVisibleSwitchingMixerTabs_SwapsSessionMonitoringMode()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var workspace = new TestSettingsWorkspace(nameof(AppViewModelOrchestrationTests));
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher);
            harness.ViewModel.MarkStartupVisibilityResolved();
            harness.ViewModel.SelectedSettingsTabIndex = 0;
            harness.ViewModel.HandleWindowVisibilityChanged(true);

            harness.ViewModel.SelectedSettingsTabIndex = 1;

            Assert.Equal(1, harness.Audio.GetSessionMonitoringConsumerCountForTests(AudioMixerMode.Output));
            Assert.Equal(1, harness.Audio.GetSessionMonitoringConsumerCountForTests(AudioMixerMode.Input));
        });
    }

    [Fact]
    public void SelectedSettingsTabIndex_WhenLeavingVisibleOutputTabWithSessions_MarksOutputMixerStale()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var workspace = new TestSettingsWorkspace(nameof(AppViewModelOrchestrationTests));
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
            _ = harness.ViewModel.Mixer;
            _ = harness.ViewModel.InputMixer;
            harness.ViewModel.MarkStartupVisibilityResolved();
            MixerViewModel outputMixer = harness.ViewModel.Mixer;
            outputMixer.Sessions.Add(new AudioSessionItem("Spotify", 40f, isOutputEndpoint: false, isInputEndpoint: false, processId: 321));
            harness.ViewModel.SelectedSettingsTabIndex = 0;
            harness.ViewModel.HandleWindowVisibilityChanged(true);

            harness.ViewModel.SelectedSettingsTabIndex = 3;

            Assert.True(outputMixer.RequiresActivationRefresh);
        });
    }

    [Fact]
    public void SelectedSettingsTabIndex_WhenReturningToStaleMixerWithSessions_QueuesActivationRefresh()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var workspace = new TestSettingsWorkspace(nameof(AppViewModelOrchestrationTests));
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
            _ = harness.ViewModel.Mixer;
            _ = harness.ViewModel.InputMixer;
            harness.ViewModel.MarkStartupVisibilityResolved();
            MixerViewModel outputMixer = harness.ViewModel.Mixer;
            outputMixer.Sessions.Add(new AudioSessionItem("Spotify", 40f, isOutputEndpoint: false, isInputEndpoint: false, processId: 321));
            harness.ViewModel.SelectedSettingsTabIndex = 0;
            harness.ViewModel.HandleWindowVisibilityChanged(true);
            harness.ViewModel.SelectedSettingsTabIndex = 3;

            harness.ViewModel.SelectedSettingsTabIndex = 0;

            Assert.True(harness.ViewModel.GetBackgroundTaskCountForTests() > 0);
        });
    }

    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(1, 1, false)]
    [InlineData(2, 0, false)]
    [InlineData(2, 1, false)]
    [InlineData(3, 0, false)]
    [InlineData(3, 1, false)]
    [InlineData(0, 0, true)]
    [InlineData(1, 1, true)]
    public void RestoreWindow_BeforeShellPresentationCompletes_RefreshesSelectedMixer(int restoredTab, int mixerTab, bool pendingSessionSignal)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var workspace = new TestSettingsWorkspace(nameof(AppViewModelOrchestrationTests));
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
            _ = harness.ViewModel.Mixer;
            _ = harness.ViewModel.InputMixer;
            harness.ViewModel.MarkStartupVisibilityResolved();
            harness.ViewModel.HandleWindowVisibilityChanged(false);
            harness.ViewModel.SelectedSettingsTabIndex = restoredTab;
            AudioMixerMode mode = mixerTab == 1 ? AudioMixerMode.Input : AudioMixerMode.Output;
            if (pendingSessionSignal)
            {
                harness.ViewModel.SetPendingSessionCreatedSignalsForTests(mode, 1);
            }
            AudioSessionService sessions = TestPrivateAccess.GetField<AudioSessionService>(harness.Audio, "_sessionService");
            sessions.SeedRecentSnapshotForTests(mode,
                [new AudioSessionSnapshot("Restore regression", 42f, "Test endpoint", "restore-test", null, 4321, SessionInstanceId: "restore-session", EndpointId: "test-endpoint")],
                DateTime.UtcNow);

            Assert.False(TestPrivateAccess.GetField<AppShellService>(harness.ViewModel, "_shell").IsWindowVisible);
            harness.ViewModel.HandleWindowVisibilityChanged(true);
            harness.ViewModel.SelectedSettingsTabIndex = mixerTab;
            WaitForQueuedBackgroundTasks(harness.ViewModel);

            Assert.Contains(harness.ViewModel.ActiveMixerSessions, item => item.ProcessId == 4321);
        });
    }

    [Fact]
    public void SelectedSettingsTabIndex_WhenVisibleActivationRefreshCompletes_ReleasesActivationDebounce()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            int originalDebounceMs = RuntimeTuningConfig.VisibleMixerActivationRefreshDebounceMs;
            RuntimeTuningConfig.VisibleMixerActivationRefreshDebounceMs = 25;

            try
            {
                using var workspace = new TestSettingsWorkspace(nameof(AppViewModelOrchestrationTests));
                using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
                _ = harness.ViewModel.Mixer;
                _ = harness.ViewModel.InputMixer;
                harness.ViewModel.MarkStartupVisibilityResolved();
                MixerViewModel outputMixer = harness.ViewModel.Mixer;
                outputMixer.Sessions.Add(new AudioSessionItem("Spotify", 40f, isOutputEndpoint: false, isInputEndpoint: false, processId: 321));
                harness.ViewModel.SelectedSettingsTabIndex = 0;
                harness.ViewModel.HandleWindowVisibilityChanged(true);
                harness.ViewModel.SelectedSettingsTabIndex = 3;

                harness.ViewModel.SelectedSettingsTabIndex = 0;
                harness.ViewModel.HandleWindowVisibilityChanged(false);

                WaitForQueuedBackgroundTasks(harness.ViewModel);

                Assert.Null(TestPrivateAccess.GetField<CancellationTokenSource?>(harness.ViewModel, "_visibleMixerActivationRefreshDebounceCts"));
            }
            finally
            {
                RuntimeTuningConfig.VisibleMixerActivationRefreshDebounceMs = originalDebounceMs;
            }
        });
    }

    [Fact]
    public void SelectedSettingsTabIndex_WhenSwitchingFromOutputToInput_MarksOutputMixerStale()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var workspace = new TestSettingsWorkspace(nameof(AppViewModelOrchestrationTests));
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
            _ = harness.ViewModel.Mixer;
            _ = harness.ViewModel.InputMixer;
            harness.ViewModel.MarkStartupVisibilityResolved();
            MixerViewModel outputMixer = harness.ViewModel.Mixer;
            outputMixer.Sessions.Add(new AudioSessionItem("Spotify", 40f, isOutputEndpoint: false, isInputEndpoint: false, processId: 321));
            harness.ViewModel.SelectedSettingsTabIndex = 0;
            harness.ViewModel.HandleWindowVisibilityChanged(true);

            harness.ViewModel.SelectedSettingsTabIndex = 1;

            Assert.True(outputMixer.RequiresActivationRefresh);
        });
    }

    [Fact]
    public void SelectedSettingsTabIndex_WhenReturningToNonStaleMixerWithSessions_DoesNotQueueActivationRefresh()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var workspace = new TestSettingsWorkspace(nameof(AppViewModelOrchestrationTests));
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
            _ = harness.ViewModel.Mixer;
            _ = harness.ViewModel.InputMixer;
            harness.ViewModel.MarkStartupVisibilityResolved();
            MixerViewModel outputMixer = harness.ViewModel.Mixer;
            outputMixer.Sessions.Add(new AudioSessionItem("Spotify", 40f, isOutputEndpoint: false, isInputEndpoint: false, processId: 321));
            harness.ViewModel.SelectedSettingsTabIndex = 3;
            harness.ViewModel.HandleWindowVisibilityChanged(true);
            WaitForQueuedBackgroundTasks(harness.ViewModel);

            harness.ViewModel.SelectedSettingsTabIndex = 0;

            Assert.False(outputMixer.RequiresActivationRefresh);
            Assert.Equal(0, harness.ViewModel.GetBackgroundTaskCountForTests());
        });
    }

    [Theory]
    [InlineData(1, 0, 0, true)]
    [InlineData(0, 1, 0, true)]
    [InlineData(0, 0, 1, true)]
    [InlineData(0, 0, 0, false)]
    public void HasPendingMixerRefreshSignals_ReturnsExpectedValue(
        int pendingSessionCreatedSignals,
        int pendingSessionLifecycleSignals,
        int pendingShowWindowMixerRefreshSignals,
        bool expected)
    {
        bool actual = AppViewModel.HasPendingMixerRefreshSignals(
            pendingSessionCreatedSignals,
            pendingSessionLifecycleSignals,
            pendingShowWindowMixerRefreshSignals);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void QueueSteamBigPictureSignalEvaluation_WhenFallbackRevalidationActive_QueuesDebouncedWork()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var viewModelWorkspace = new TestSettingsWorkspace(nameof(AppViewModelOrchestrationTests));
            using var viewModelHarness = CreateOrchestrationHarness(viewModelWorkspace, logger: Logger.Instance);
            AppViewModel viewModel = viewModelHarness.ViewModel;
            viewModel.ConfigureSteamBigPictureFallbackForTests(
            [
                new AudioRoutine
                {
                    Id = "routine-steam",
                    Name = "Steam",
                    Enabled = true,
                    TriggerKind = RoutineTriggerKind.SteamBigPicture,
                    OutputDeviceId = "out-1",
                    OutputDeviceName = "Speakers",
                }
            ]);

            TestPrivateAccess.InvokeNonPublic(viewModel, "QueueSteamBigPictureSignalEvaluation");

            Assert.True(viewModel.GetPendingSteamBigPictureSignalCountForTests() > 0);
            Assert.True(viewModel.HasSteamBigPictureDebounceForTests());
        });
    }

    [Fact]
    public void OnAudioSessionLifecycleChanged_WhenFallbackRevalidationActive_QueuesSteamRevalidation()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var loggerScope = new TestLoggerScope(nameof(AppViewModelOrchestrationTests), "steam-fallback-session.log", LogLevel.Trace);
            var window = TestWindowFactory.CreateOffscreenWindow();

            using var viewModelWorkspace = new TestSettingsWorkspace(nameof(AppViewModelOrchestrationTests));
            using var viewModelHarness = CreateOrchestrationHarness(viewModelWorkspace, logger: loggerScope.Logger, window: window);
            AppViewModel viewModel = viewModelHarness.ViewModel;
            viewModel.ConfigureSteamBigPictureFallbackForTests(
            [
                new AudioRoutine
                {
                    Id = "routine-steam",
                    Name = "Steam",
                    Enabled = true,
                    TriggerKind = RoutineTriggerKind.SteamBigPicture,
                    OutputDeviceId = "out-1",
                }
            ]);

            TestPrivateAccess.InvokeNonPublic(
                viewModel,
                "OnAudioSessionLifecycleChanged",
                new AudioSessionLifecycleSignal(
                    AudioMixerMode.Output,
                    AudioSessionLifecycleSignalKind.Disconnected,
                    "session-1",
                    DisconnectReason: AudioSessionDisconnectReason.DisconnectReasonDeviceRemoval));

            Assert.True(viewModel.GetPendingSteamBigPictureSignalCountForTests() > 0);
            WaitForQueuedBackgroundTasks(viewModel);
        });
    }

    [Fact]
    public void HandleWindowVisibilityChanged_WhenFallbackRevalidationActive_QueuesSteamRevalidation()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var viewModelWorkspace = new TestSettingsWorkspace(nameof(AppViewModelOrchestrationTests));
            using var viewModelHarness = CreateOrchestrationHarness(viewModelWorkspace, logger: Logger.Instance);
            AppViewModel viewModel = viewModelHarness.ViewModel;
            viewModel.ConfigureSteamBigPictureFallbackForTests(
            [
                new AudioRoutine
                {
                    Id = "routine-steam",
                    Name = "Steam",
                    Enabled = true,
                    TriggerKind = RoutineTriggerKind.SteamBigPicture,
                    OutputDeviceId = "out-1",
                }
            ]);

            viewModel.HandleWindowVisibilityChanged(true);

            Assert.True(viewModel.GetPendingSteamBigPictureSignalCountForTests() > 0);
        });
    }

    [Fact]
    public void HandleWindowVisibilityChanged_WhenPendingHiddenSessionSignals_QueuesCoalescedMixerRefresh()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var viewModelWorkspace = new TestSettingsWorkspace(nameof(AppViewModelOrchestrationTests));
            using var viewModelHarness = CreateOrchestrationHarness(viewModelWorkspace, logger: Logger.Instance);
            AppViewModel viewModel = viewModelHarness.ViewModel;

            viewModel.SetPendingSessionCreatedSignalsForTests(1);

            viewModel.HandleWindowVisibilityChanged(true);

            AppViewModel.PendingMixerRefreshSignalsForTests pendingSignals = viewModel.GetPendingMixerRefreshSignalsForTests();

            Assert.Equal(1, pendingSignals.PendingShowWindowMixerRefreshSignals);
            Assert.True(pendingSignals.HasSessionRefreshDebounce);

            WaitForQueuedBackgroundTasks(viewModel);

            pendingSignals = viewModel.GetPendingMixerRefreshSignalsForTests();

            Assert.Equal(0, pendingSignals.PendingSessionCreatedSignals);
            Assert.Equal(0, pendingSignals.PendingShowWindowMixerRefreshSignals);
            Assert.False(pendingSignals.HasSessionRefreshDebounce);
        });
    }

    [Theory]
    [InlineData(AudioMixerMode.Output)]
    [InlineData(AudioMixerMode.Input)]
    public void OnAudioSessionLifecycleChanged_WhenPrimaryEndpointStateIsKnown_ProjectsWithoutSessionRefresh(AudioMixerMode mode)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var window = TestWindowFactory.CreateOffscreenWindow();
            using var viewModelWorkspace = new TestSettingsWorkspace(nameof(AppViewModelOrchestrationTests));
            using var viewModelHarness = CreateOrchestrationHarness(viewModelWorkspace, logger: Logger.Instance, window: window);
            AppViewModel viewModel = viewModelHarness.ViewModel;
            TestPrivateAccess.SetField(viewModel, "_dispatcher", Dispatcher.CurrentDispatcher);
            var audio = viewModelHarness.Audio;
            TestPrivateAccess.SetField(audio, "_roleConfigurationHelper",
                new AudioDeviceRoleConfigurationHelper(new AudioRoleConfiguration([Role.Multimedia], [Role.Console]), Logger.Instance));
            TestPrivateAccess.InvokeNonPublic(viewModel, "OnPrimaryEndpointIdentityChanged",
                mode == AudioMixerMode.Input ? DataFlow.Capture : DataFlow.Render,
                mode == AudioMixerMode.Input ? Role.Console : Role.Multimedia, "primary");
            TestPrivateAccess.InvokeNonPublic(viewModel, "OnAudioSessionLifecycleChanged",
                new AudioSessionLifecycleSignal(mode, AudioSessionLifecycleSignalKind.EndpointVolumeChanged,
                    string.Empty, EndpointId: "primary", VolumePercent: 65f, IsMuted: true));

            var pending = viewModel.GetPendingMixerRefreshSignalsForTests();
            Assert.Equal(0, pending.PendingSessionLifecycleSignals);
            Assert.False(pending.HasSessionRefreshDebounce);
            Assert.Equal(0, viewModel.GetBackgroundTaskCountForTests());
            Assert.True(mode == AudioMixerMode.Output ? viewModel.MuteOutput : viewModel.MuteInput);
        });
    }

    [Fact]
    public void OnAudioSessionLifecycleChanged_WhenSharedRowSignalArrivesFromOtherMixer_QueuesVisibleMixerRefresh()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var window = TestWindowFactory.CreateOffscreenWindow();
            using var viewModelWorkspace = new TestSettingsWorkspace(nameof(AppViewModelOrchestrationTests));
            using var viewModelHarness = CreateOrchestrationHarness(viewModelWorkspace, logger: Logger.Instance, window: window);
            AppViewModel viewModel = viewModelHarness.ViewModel;

            TestPrivateAccess.InvokeNonPublic(
                viewModel,
                "OnAudioSessionLifecycleChanged",
                new AudioSessionLifecycleSignal(
                    AudioMixerMode.Input,
                    AudioSessionLifecycleSignalKind.VolumeChanged,
                    "SystemSoundsSession-1",
                    AffectsSharedRows: true));

            AppViewModel.PendingMixerRefreshSignalsForTests pendingSignals = viewModel.GetPendingMixerRefreshSignalsForTests();
            Assert.False(pendingSignals.HasSessionRefreshDebounce);
            Assert.Equal(1, pendingSignals.PendingInputSessionLifecycleSignals);
        });
    }

    [Fact]
    public void QueueShowWindowMixerRefresh_WhenWindowHidden_DrainsSharedPendingSignals_AndSkipsMixerRefresh()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var loggerScope = new TestLoggerScope(nameof(AppViewModelOrchestrationTests), "show-window-hidden.log", LogLevel.Trace);
            var window = TestWindowFactory.CreateOffscreenWindow();

            using var viewModelWorkspace = new TestSettingsWorkspace(nameof(AppViewModelOrchestrationTests));
            using var viewModelHarness = CreateOrchestrationHarness(viewModelWorkspace, logger: loggerScope.Logger, window: window);
            AppViewModel viewModel = viewModelHarness.ViewModel;

            TestPrivateAccess.InvokeNonPublic(viewModel, "QueueShowWindowMixerRefresh", MixerRefreshTarget.Output);

            AppViewModel.PendingMixerRefreshSignalsForTests pendingSignals = viewModel.GetPendingMixerRefreshSignalsForTests();

            Assert.Equal(1, pendingSignals.PendingShowWindowMixerRefreshSignals);
            Assert.True(pendingSignals.HasSessionRefreshDebounce);

            WaitForQueuedBackgroundTasks(viewModel);

            pendingSignals = viewModel.GetPendingMixerRefreshSignalsForTests();

            Assert.Equal(0, pendingSignals.PendingShowWindowMixerRefreshSignals);
            Assert.False(pendingSignals.HasSessionRefreshDebounce);

            string logText = loggerScope.DisposeAndReadLogText();
            Assert.Contains("Show-window events coalesced=1", logText, StringComparison.Ordinal);
            Assert.DoesNotContain(AppConstants.Audio.LogEvents.Diagnostics.MixerRefreshCoordination, logText, StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void MixerRestoreWaitsForQueuedWorkOnTheSelectedTab(int tab)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var viewModelWorkspace = new TestSettingsWorkspace(nameof(AppViewModelOrchestrationTests));
            using var viewModelHarness = CreateOrchestrationHarness(viewModelWorkspace, logger: Logger.Instance);
            AppViewModel viewModel = viewModelHarness.ViewModel;

            viewModel.SelectedSettingsTabIndex = tab;
            MixerRefreshTarget active = tab == 0 ? MixerRefreshTarget.Output : MixerRefreshTarget.Input;
            MixerRefreshTarget other = tab == 0 ? MixerRefreshTarget.Input : MixerRefreshTarget.Output;
            var settleOther = TestPrivateAccess.InvokeNonPublic<Action>(viewModel, "TrackQueuedMixerRefresh", other);
            try
            {
                Assert.True(viewModel.WaitForActiveMixerRestoreRefreshAsync(TestContext.Current.CancellationToken).IsCompletedSuccessfully);
                var settleFirst = TestPrivateAccess.InvokeNonPublic<Action>(viewModel, "TrackQueuedMixerRefresh", active);
                var settleSecond = TestPrivateAccess.InvokeNonPublic<Action>(viewModel, "TrackQueuedMixerRefresh", active);
                Task refresh = viewModel.WaitForActiveMixerRestoreRefreshAsync(TestContext.Current.CancellationToken);
                bool waitedForQueuedWork = !refresh.IsCompleted;
                settleFirst();
                bool waitedForRemainingWork = !refresh.IsCompleted;
                settleSecond();
                TestPrivateAccess.RunTaskOnDispatcher(refresh);
                Assert.True(waitedForQueuedWork);
                Assert.True(waitedForRemainingWork);
            }
            finally { settleOther(); }
        });
    }

    [Fact]
    public void DrainPendingMixerRefreshSignals_ResetsAllSources_AndReturnsCombinedCount()
    {
        int pendingSessionCreatedSignals = 2;
        int pendingSessionLifecycleSignals = 3;
        int pendingShowWindowMixerRefreshSignals = 1;

        int totalSignals = AppViewModel.DrainPendingMixerRefreshSignals(
            ref pendingSessionCreatedSignals,
            ref pendingSessionLifecycleSignals,
            ref pendingShowWindowMixerRefreshSignals);

        Assert.Equal(6, totalSignals);
        Assert.Equal(0, pendingSessionCreatedSignals);
        Assert.Equal(0, pendingSessionLifecycleSignals);
        Assert.Equal(0, pendingShowWindowMixerRefreshSignals);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnRoutineAppProcessStarted_WhenFallbackRevalidationActive_QueuesSteamRevalidation(bool volumeOnly)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var processMonitor = new FakeProcessLifecycleMonitor();
            var steamMonitor = new FakeSteamBigPictureSignalMonitor
            {
                StartResult = new SteamBigPictureSignalMonitorStartResult(false, "inactive", "win-event-unavailable")
            };
            using var harness = AppViewModelHarnessBuilder.CreateRoutineStatefulHarness(
                Dispatcher.CurrentDispatcher,
                Logger.Instance,
                processMonitor,
                steamMonitor);
            AppViewModel viewModel = harness.ViewModel;
            var settings = new Settings
            {
                Routines = new RoutinesSettings
                {
                    Items =
                    [
                        new AudioRoutine
                        {
                            Id = "routine-steam",
                            Name = "Steam",
                            Enabled = true,
                            TriggerKind = RoutineTriggerKind.SteamBigPicture,
                            OutputDeviceId = volumeOnly ? string.Empty : "out-1",
                            OutputVolumePercent = volumeOnly ? 35 : null,
                            OutputDeviceName = "Speakers",
                        }
                    ]
                }
            };

            viewModel.SetCachedSettingsForTests(settings);
            TestPrivateAccess.InvokeNonPublic(viewModel, "RefreshRoutineRuntimeTriggers");
            viewModel.EnableRoutineAppStartMonitoring();
            processMonitor.FireProcessStarted(4242);

            Assert.True(viewModel.GetPendingSteamBigPictureSignalCountForTests() > 0);
        });
    }

    [Fact]
    public void SteamBigPictureFallbackRetry_WhenHookRecovers_LeavesFallbackMode()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var steamMonitor = new FakeSteamBigPictureSignalMonitor();
            using var harness = AppViewModelHarnessBuilder.CreateRoutineStatefulHarness(
                Dispatcher.CurrentDispatcher,
                Logger.Instance,
                new FakeProcessLifecycleMonitor(),
                steamMonitor);
            AppViewModel viewModel = harness.ViewModel;
            viewModel.ConfigureSteamBigPictureFallbackForTests(
            [
                new AudioRoutine
                {
                    Id = "routine-steam",
                    Name = "Steam",
                    Enabled = true,
                    TriggerKind = RoutineTriggerKind.SteamBigPicture,
                    OutputDeviceId = "out-1",
                }
            ]);

            bool recovered = viewModel.TryRecoverSteamBigPictureMonitorFromFallbackForTests();

            Assert.True(recovered);
            Assert.Equal(1, steamMonitor.StartCallCount);
            Assert.True(steamMonitor.IsRunning);
            Assert.False(viewModel.IsUsingSteamBigPictureFallbackForTests());
        });
    }

    [Fact]
    public void SteamBigPictureFallbackRetry_WhenHookStillFails_RemainsInFallbackMode()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var steamMonitor = new FakeSteamBigPictureSignalMonitor
            {
                StartResult = new SteamBigPictureSignalMonitorStartResult(false, "inactive", "win-event-unavailable")
            };
            using var harness = AppViewModelHarnessBuilder.CreateRoutineStatefulHarness(
                Dispatcher.CurrentDispatcher,
                Logger.Instance,
                new FakeProcessLifecycleMonitor(),
                steamMonitor);
            AppViewModel viewModel = harness.ViewModel;
            viewModel.ConfigureSteamBigPictureFallbackForTests(
            [
                new AudioRoutine
                {
                    Id = "routine-steam",
                    Name = "Steam",
                    Enabled = true,
                    TriggerKind = RoutineTriggerKind.SteamBigPicture,
                    OutputDeviceId = "out-1",
                }
            ]);

            bool recovered = viewModel.TryRecoverSteamBigPictureMonitorFromFallbackForTests();

            Assert.False(recovered);
            Assert.Equal(1, steamMonitor.StartCallCount);
            Assert.False(steamMonitor.IsRunning);
            Assert.True(viewModel.IsUsingSteamBigPictureFallbackForTests());
        });
    }

    [Fact]
    public void OnAudioSessionLifecycleChanged_WhenWindowHidden_PreservesPendingSignals_AndSkipsScheduling()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var window = TestWindowFactory.CreateOffscreenWindow();

            using var viewModelWorkspace = new TestSettingsWorkspace(nameof(AppViewModelOrchestrationTests));
            using var viewModelHarness = CreateOrchestrationHarness(viewModelWorkspace, logger: Logger.Instance, window: window);
            AppViewModel viewModel = viewModelHarness.ViewModel;
            TestPrivateAccess.InvokeNonPublic(
                viewModel,
                "OnAudioSessionLifecycleChanged",
                new AudioSessionLifecycleSignal(
                    AudioMixerMode.Output,
                    AudioSessionLifecycleSignalKind.Disconnected,
                    "session-1",
                    DisconnectReason: AudioSessionDisconnectReason.DisconnectReasonDeviceRemoval));

            AppViewModel.PendingMixerRefreshSignalsForTests pendingSignals = viewModel.GetPendingMixerRefreshSignalsForTests();

            Assert.Equal(1, pendingSignals.PendingSessionLifecycleSignals);
            Assert.Equal(0, viewModel.GetBackgroundTaskCountForTests());
            Assert.Equal(1, pendingSignals.PendingSessionLifecycleSignals);
            Assert.False(pendingSignals.HasSessionRefreshDebounce);
        });
    }

    [Fact]
    public void OnAudioSessionCreated_WhenWindowHidden_PreservesPendingSignals_AndSkipsScheduling()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var window = TestWindowFactory.CreateOffscreenWindow();

            using var viewModelWorkspace = new TestSettingsWorkspace(nameof(AppViewModelOrchestrationTests));
            using var viewModelHarness = CreateOrchestrationHarness(viewModelWorkspace, logger: Logger.Instance, window: window);
            AppViewModel viewModel = viewModelHarness.ViewModel;

            TestPrivateAccess.InvokeNonPublic(viewModel, "OnAudioSessionCreated", AudioMixerMode.Input);

            AppViewModel.PendingMixerRefreshSignalsForTests pendingSignals = viewModel.GetPendingMixerRefreshSignalsForTests();

            Assert.Equal(1, pendingSignals.PendingSessionCreatedSignals);
            Assert.Equal(0, pendingSignals.PendingOutputSessionCreatedSignals);
            Assert.Equal(1, pendingSignals.PendingInputSessionCreatedSignals);
            Assert.Equal(0, viewModel.GetBackgroundTaskCountForTests());
            Assert.Equal(1, pendingSignals.PendingSessionCreatedSignals);
            Assert.False(pendingSignals.HasSessionRefreshDebounce);
        });
    }

    [Fact]
    public void OnAudioSessionLifecycleChanged_WhenRecordingSignalQueuedWhileWindowHidden_PreservesInputPendingSignalsOnly()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var window = TestWindowFactory.CreateOffscreenWindow();

            using var viewModelWorkspace = new TestSettingsWorkspace(nameof(AppViewModelOrchestrationTests));
            using var viewModelHarness = CreateOrchestrationHarness(viewModelWorkspace, logger: Logger.Instance, window: window);
            AppViewModel viewModel = viewModelHarness.ViewModel;
            TestPrivateAccess.InvokeNonPublic(
                viewModel,
                "OnAudioSessionLifecycleChanged",
                new AudioSessionLifecycleSignal(
                    AudioMixerMode.Input,
                    AudioSessionLifecycleSignalKind.VolumeChanged,
                    "capture-session-1"));

            AppViewModel.PendingMixerRefreshSignalsForTests pendingSignals = viewModel.GetPendingMixerRefreshSignalsForTests();

            Assert.Equal(1, pendingSignals.PendingSessionLifecycleSignals);
            Assert.Equal(0, pendingSignals.PendingOutputSessionLifecycleSignals);
            Assert.Equal(1, pendingSignals.PendingInputSessionLifecycleSignals);
            Assert.Equal(0, viewModel.GetBackgroundTaskCountForTests());
            Assert.False(pendingSignals.HasSessionRefreshDebounce);
        });
    }

    [Fact]
    public void OnAudioSessionLifecycleChanged_WhenNonDefaultPlaybackEndpointChangesWhileWindowHidden_PreservesOutputPendingSignalsOnly()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var window = TestWindowFactory.CreateOffscreenWindow();

            using var viewModelWorkspace = new TestSettingsWorkspace(nameof(AppViewModelOrchestrationTests));
            using var viewModelHarness = CreateOrchestrationHarness(viewModelWorkspace, logger: Logger.Instance, window: window);
            AppViewModel viewModel = viewModelHarness.ViewModel;
            TestPrivateAccess.InvokeNonPublic(
                viewModel,
                "OnAudioSessionLifecycleChanged",
                new AudioSessionLifecycleSignal(
                    AudioMixerMode.Output,
                    AudioSessionLifecycleSignalKind.VolumeChanged,
                    "render-session-2",
                    EndpointId: "render-secondary"));

            AppViewModel.PendingMixerRefreshSignalsForTests pendingSignals = viewModel.GetPendingMixerRefreshSignalsForTests();

            Assert.Equal(1, pendingSignals.PendingSessionLifecycleSignals);
            Assert.Equal(1, pendingSignals.PendingOutputSessionLifecycleSignals);
            Assert.Equal(0, pendingSignals.PendingInputSessionLifecycleSignals);
            Assert.Equal(0, viewModel.GetBackgroundTaskCountForTests());
            Assert.False(pendingSignals.HasSessionRefreshDebounce);
        });
    }

    [Fact]
    public void BuildDuplicateHotkeyConflicts_ReturnsConflict_WhenSameComboUsedByTwoActions()
    {
        var settings = new Settings
        {
            DeviceSwitching = new DeviceSwitchingSettings
            {
                Output = new DeviceSwitchingOutputSettings
                {
                    HotkeysEnabled = true,
                    SwitchHotkey = "Ctrl+Alt+O"
                },
                Input = new DeviceSwitchingInputSettings
                {
                    HotkeysEnabled = true,
                    SwitchHotkey = "Ctrl+Alt+I"
                }
            },
            Hotkeys = new HotkeysSettings
            {
                App = new HotkeysAppSettings
                {
                    ToggleAppVisibility = "Ctrl+Alt+O"
                }
            }
        };

        List<string> conflicts = AppViewModel.BuildDuplicateHotkeyConflicts(settings);

        string conflict = Assert.Single(conflicts);
        Assert.Contains("Ctrl+Alt+O", conflict, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Output switch", conflict, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Show/hide app", conflict, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildDuplicateHotkeyConflicts_IncludesAudioStatusAndExistingActions()
    {
        var settings = new Settings();
        settings.Hotkeys.App.ShowAudioStatus = "Ctrl+Alt+M";
        settings.Hotkeys.Mute.Input = "Ctrl+Alt+M";

        string conflict = Assert.Single(AppViewModel.BuildDuplicateHotkeyConflicts(settings));

        Assert.Contains("Show audio status", conflict, StringComparison.Ordinal);
        Assert.Contains("Mute input", conflict, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildDuplicateHotkeyKeySet_ReturnsNormalizedDuplicateHotkey()
    {
        var settings = new Settings
        {
            DeviceSwitching = new DeviceSwitchingSettings
            {
                Output = new DeviceSwitchingOutputSettings
                {
                    HotkeysEnabled = true,
                    SwitchHotkey = "Ctrl+Alt+O"
                }
            },
            Hotkeys = new HotkeysSettings
            {
                App = new HotkeysAppSettings
                {
                    ToggleAppVisibility = "Control+Alt+O"
                }
            }
        };

        HashSet<string> duplicateKeys = AppViewModel.BuildDuplicateHotkeyKeySet(settings);

        Assert.Single(duplicateKeys);
        Assert.Contains("Ctrl+Alt+O", duplicateKeys, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildDuplicateHotkeyKeySet_IncludesShowCurrentTrackConflicts()
    {
        var settings = new Settings
        {
            Hotkeys = new HotkeysSettings
            {
                App = new HotkeysAppSettings
                {
                    ToggleAppVisibility = string.Empty
                },
                Media = new HotkeysMediaSettings
                {
                    ShowCurrentTrack = "Ctrl+Alt+Y",
                    PlayPause = "Control+Alt+Y",
                    NextTrack = "Ctrl+Alt+J",
                    PreviousTrack = "Ctrl+Alt+K"
                }
            }
        };

        HashSet<string> duplicateKeys = AppViewModel.BuildDuplicateHotkeyKeySet(settings);

        Assert.Single(duplicateKeys);
        Assert.Contains("Ctrl+Alt+Y", duplicateKeys, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildDuplicateHotkeyKeySet_IncludesStopMediaConflicts()
    {
        var settings = new Settings
        {
            Hotkeys = new HotkeysSettings
            {
                Media = new HotkeysMediaSettings
                {
                    PlayPause = "Ctrl+Alt+P",
                    NextTrack = "Ctrl+Alt+J",
                    PreviousTrack = "Control+Alt+J",
                }
            }
        };

        HashSet<string> duplicateKeys = AppViewModel.BuildDuplicateHotkeyKeySet(settings);

        Assert.Single(duplicateKeys);
        Assert.Contains("Ctrl+Alt+J", duplicateKeys, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void ValidateSettingsForCommit_Blocks_WhenDuplicateHotkeysExist()
    {
        var settings = new Settings
        {
            DeviceSwitching = new DeviceSwitchingSettings
            {
                Output = new DeviceSwitchingOutputSettings
                {
                    HotkeysEnabled = true,
                    SwitchHotkey = "Ctrl+Alt+O",
                    ReverseSwitchHotkey = "Ctrl+Alt+Shift+O"
                },
                Input = new DeviceSwitchingInputSettings
                {
                    HotkeysEnabled = true,
                    SwitchHotkey = "Ctrl+Alt+I",
                    ReverseSwitchHotkey = "Ctrl+Alt+Shift+I"
                }
            },
            Hotkeys = new HotkeysSettings
            {
                App = new HotkeysAppSettings
                {
                    ToggleAppVisibility = "Ctrl+Alt+O"
                },
                Media = new HotkeysMediaSettings
                {
                    PlayPause = "Ctrl+Alt+P"
                }
            }
        };

        SettingsCommitValidationResult result = AppViewModel.ValidateSettingsForCommit(settings);

        Assert.True(result.HasBlockingIssues);
        Assert.Contains(result.BlockingMessages, message => message.Contains("Duplicate hotkey", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void BuildDuplicateHotkeyConflicts_BlocksRoutineToRoutineSharing_AndBuiltInToRoutineConflicts()
    {
        var settings = new Settings
        {
            DeviceSwitching = new DeviceSwitchingSettings
            {
                Output = new DeviceSwitchingOutputSettings
                {
                    HotkeysEnabled = true,
                    SwitchHotkey = "Ctrl+Alt+O"
                }
            },
            Routines = new RoutinesSettings
            {
                Items =
                [
                    new AudioRoutine
                    {
                        Id = "routine-1",
                        Name = "Desk",
                        Enabled = true,
                        OutputDeviceId = "out-1",
                        OutputDeviceName = "Speakers",
                        Hotkey = "Ctrl+Alt+R"
                    },
                    new AudioRoutine
                    {
                        Id = "routine-2",
                        Name = "Headset",
                        Enabled = true,
                        OutputDeviceId = "out-2",
                        OutputDeviceName = "Headset",
                        Hotkey = "Ctrl+Alt+R"
                    },
                    new AudioRoutine
                    {
                        Id = "routine-3",
                        Name = "Conflict",
                        Enabled = true,
                        OutputDeviceId = "out-3",
                        OutputDeviceName = "TV",
                        Hotkey = "Ctrl+Alt+O"
                    }
                ]
            }
        };

        List<string> conflicts = AppViewModel.BuildDuplicateHotkeyConflicts(settings);

        Assert.Equal(2, conflicts.Count);
        Assert.Contains(conflicts, entry => entry.Contains("Ctrl+Alt+O", StringComparison.OrdinalIgnoreCase)
            && entry.Contains("Output switch", StringComparison.OrdinalIgnoreCase)
            && entry.Contains("Routine: Conflict", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(conflicts, entry => entry.Contains("Ctrl+Alt+R", StringComparison.OrdinalIgnoreCase)
            && entry.Contains("Routine: Desk", StringComparison.OrdinalIgnoreCase)
            && entry.Contains("Routine: Headset", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ValidateSettingsForCommit_Blocks_InvalidRoutineDefinitions()
    {
        var settings = new Settings
        {
            Routines = new RoutinesSettings
            {
                Items =
                [
                    new AudioRoutine
                    {
                        Id = "routine-1",
                        Name = string.Empty,
                        Enabled = true,
                        Hotkey = "Ctrl+Alt+R"
                    }
                ]
            }
        };

        SettingsCommitValidationResult result = AppViewModel.ValidateSettingsForCommit(settings);

        Assert.True(result.HasBlockingIssues);
        Assert.Contains(result.BlockingMessages, message => message.Contains("must have a name", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ValidateSettingsForCommit_AllowsRoutineRunOnlyFromGuiOrCli()
    {
        var settings = new Settings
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
                        OutputDeviceId = "out-1",
                        OutputDeviceName = "Speakers",
                        Hotkey = string.Empty
                    }
                ]
            }
        };

        SettingsCommitValidationResult result = AppViewModel.ValidateSettingsForCommit(settings);

        Assert.False(result.HasBlockingIssues);
    }

    [Fact]
    public void ValidateSettingsForCommit_AllowsTrayOnlyRoutine()
    {
        var settings = new Settings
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
                        OutputDeviceId = "out-1",
                        OutputDeviceName = "Speakers",
                        Hotkey = string.Empty,
                        ShowInTrayMenu = true,
                    }
                ]
            }
        };

        SettingsCommitValidationResult result = AppViewModel.ValidateSettingsForCommit(settings);

        Assert.False(result.HasBlockingIssues);
    }

    [Fact]
    public void ValidateSettingsForCommit_Allows_EnabledRoutineWithoutHotkey_WhenStartupTriggerConfigured()
    {
        var settings = new Settings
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
                        OutputDeviceId = "out-1",
                        OutputDeviceName = "Speakers",
                        Hotkey = string.Empty,
                        UsesApplicationTrigger = true,
                        TriggerAppPath = @"C:\Apps\Spotify\Spotify.exe",
                        ShowInTrayMenu = true,
                    }
                ]
            }
        };

        SettingsCommitValidationResult result = AppViewModel.ValidateSettingsForCommit(settings);

        Assert.False(result.HasBlockingIssues);
    }

    [Theory]
    [InlineData("Ctrl+Alt+H", "Control+Alt+H", true)]
    [InlineData("Alt+Ctrl+H", "Ctrl+Alt+H", true)]
    [InlineData("Ctrl+Alt+.", "Ctrl+Alt+period", true)]
    [InlineData("Ctrl+Alt+H", "Ctrl+Shift+H", false)]
    [InlineData("Ctrl+Alt+H", "CTRL+ALT+H", true)]
    [InlineData("invalid shortcut", "INVALID SHORTCUT", true)]
    [InlineData(null, null, true)]
    [InlineData(null, "", true)]
    [InlineData(null, "Ctrl+Alt+H", false)]
    public void AreHotkeyStringsEquivalent_NormalizesAliases(string? left, string? right, bool expected)
    {
        bool equivalent = AppViewModel.AreHotkeyStringsEquivalent(left, right);

        Assert.Equal(expected, equivalent);
    }

    private static void WaitForQueuedBackgroundTasks(AppViewModel viewModel)
    {
        TestPrivateAccess.RunTaskOnDispatcher(viewModel.WaitForQueuedBackgroundTasksForTestsAsync());
    }

    private static int CountOccurrences(string text, string value)
    {
        int count = 0;
        int index = 0;

        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }

    private static AppViewModelHarnessBuilder.AppViewModelInteractionHarness CreateOrchestrationHarness(
        TestSettingsWorkspace workspace, Logger? logger = null, Window? window = null)
    {
        var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher,
            logger: logger, allowBackgroundWork: true,
            processLifecycleMonitor: new FakeProcessLifecycleMonitor(),
            steamBigPictureSignalMonitor: new FakeSteamBigPictureSignalMonitor(),
            window: window ?? TestWindowFactory.CreateOffscreenWindow());
        harness.SetCachedSettings(new Settings());
        harness.ViewModel.MarkStartupVisibilityResolved();
        _ = harness.ViewModel.Mixer;
        _ = harness.ViewModel.InputMixer;
        return harness;
    }
}

