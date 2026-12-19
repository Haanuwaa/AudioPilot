using System.Windows.Threading;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.ViewModels;

public sealed partial class AppViewModelInteractionTests
{
    [Fact]
    public void IdleRoutineMonitorAllowsUpdatesButShutdownWaitsForIt()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
            var model = harness.ViewModel;
            var runtime = TestPrivateAccess.GetField<RoutineRuntimeCoordinator>(model, "_routineRuntime");
            TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                Assert.True(runtime.QueueDebounced(RoutineRuntimeWork.SteamMaintenance, 0, _ =>
                {
                    entered.TrySetResult();
                    return release.Task;
                }, "test-monitor", replace: false));
                TestPrivateAccess.RunTaskOnDispatcher(entered.Task.WaitAsync(TimeSpan.FromSeconds(5)));
                Assert.Null(model.GetUpdateBusyReason());
                runtime.BeginShutdown();
                Task drain = runtime.DrainWorkAsync();
                Assert.False(drain.IsCompleted);
                release.TrySetResult();
                TestPrivateAccess.RunTaskOnDispatcher(drain.WaitAsync(TimeSpan.FromSeconds(5)));
            }
            finally { release.TrySetResult(); }
        });
    }

    [Fact]
    public void UpdateWaitsForRoutineRestorationEvenAfterSessionRemoval()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);
            var model = harness.ViewModel;
            var lifetime = TestPrivateAccess.GetField<RoutineRuntimeCoordinator>(model, "_routineRuntime").Lifetime;
            lifetime.Register(new AudioRoutine { TriggerKind = RoutineTriggerKind.Application }, 123, null);
            var ending = Assert.Single(lifetime.CaptureDeactivations(static _ => true));
            Assert.Equal("routine-work-active", model.GetUpdateBusyReason());
            string? busyDuringRestore = null;
            Task restore = lifetime.DeactivateAsync(ending, (_, _) =>
            {
                Assert.Empty(lifetime.Sessions);
                busyDuringRestore = model.GetUpdateBusyReason();
                return Task.CompletedTask;
            });
            TestPrivateAccess.RunTaskOnDispatcher(restore);
            Assert.Equal("routine-work-active", busyDuringRestore);
            Assert.Null(model.GetUpdateBusyReason());
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UpdatePreparation_FlushesAutosaveButPreservesManualUnsavedEdits(bool autoSave)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);
            var settings = new Settings { App = new() { Theme = AppTheme.Dark } };
            settings.DeviceSwitching.Output.HotkeysEnabled = false;
            settings.DeviceSwitching.Input.HotkeysEnabled = false;
            settings.App.AutoSaveEnabled = autoSave;
            harness.SetCachedSettings(settings);
            harness.SettingsService.SaveSettings(settings);
            harness.ViewModel.Theme = AppTheme.Light;
            harness.ViewModel.SetUpdatePreparationBlocked(true);
            try
            {
                Task<bool> flush = harness.ViewModel.FlushForUpdateAsync(TestContext.Current.CancellationToken);
                TestPrivateAccess.RunTaskOnDispatcher(flush);
                bool saved = flush.GetAwaiter().GetResult();
                Assert.Equal(autoSave, saved);
                Assert.Equal(autoSave ? AppTheme.Light : AppTheme.Dark, harness.SettingsService.LoadSettings().App.Theme);
                Assert.Equal(!autoSave, harness.ViewModel.HasPendingUpdateEdits);
            }
            finally { harness.ViewModel.SetUpdatePreparationBlocked(false); }
        });
    }

    [Fact]
    public void UpdatePreparation_FailedSaveKeepsTheDraftAndDoesNotAuthorizeRestart()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);
            var settings = new Settings { App = new() { Theme = AppTheme.Dark } };
            settings.DeviceSwitching.Output.HotkeysEnabled = false;
            settings.DeviceSwitching.Input.HotkeysEnabled = false;
            settings.App.AutoSaveEnabled = true;
            harness.SetCachedSettings(settings);
            harness.SettingsService.SaveSettings(settings);
            string primary = harness.SettingsService.GetSettingsPath();
            harness.SettingsService.OverrideWriteTargetsForTests(_workspace.PrimaryDir, _workspace.FallbackDir);
            harness.ViewModel.Theme = AppTheme.Light;
            harness.ViewModel.SetUpdatePreparationBlocked(true);
            try
            {
                Task<bool> flush = harness.ViewModel.FlushForUpdateAsync(TestContext.Current.CancellationToken);
                TestPrivateAccess.RunTaskOnDispatcher(flush);
                Assert.False(flush.GetAwaiter().GetResult());
                Assert.True(harness.ViewModel.HasPendingUpdateEdits);
                Assert.Equal(AppTheme.Light, harness.ViewModel.Theme);
            }
            finally
            {
                harness.ViewModel.SetUpdatePreparationBlocked(false);
                harness.SettingsService.OverrideWriteTargetsForTests(primary, System.IO.Path.Combine(_workspace.FallbackDir, "settings.json"));
            }
        });
    }
}
