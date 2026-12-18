using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using AudioPilot.Constants;
using AudioPilot.Coordinators;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.Tests.Helpers;
using AudioPilot.Tests.TestDoubles;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.ViewModels;

[Collection("AppDialogServiceIsolation")]
public sealed partial class AppViewModelInteractionTests : IDisposable
{
    private readonly TestSettingsWorkspace _workspace;

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, true)]
    public void SwitchMuteOverride_RespectsMicrophoneControlAndDeafen(bool playback, bool holding, bool deafen)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);
            harness.ViewModel.IsMicrophoneHoldControlling = () => holding;
            TestPrivateAccess.SetField(harness.ViewModel, "_deafenBackingField", deafen);
            bool? resolved = harness.Audio.ResolveSwitchMuteOverride!(playback, false);
            Assert.Equal(deafen ? true : !playback && holding ? null : (bool?)false, resolved);
        });
    }

    [Theory]
    [InlineData("reminder")]
    [InlineData("time")]
    [InlineData("days")]
    [InlineData("time-zone")]
    public void HasRoutineEdits_TracksScheduleOnlyChangesAndRevertedEdits(string field)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);
            Settings cached = BuildCachedSettings();
            var routine = new AudioRoutine
            {
                Id = "schedule-edits",
                TriggerKind = RoutineTriggerKind.Scheduled,
                OutputDeviceId = "out-1",
                ScheduleTimeZoneId = "UTC",
            };
            cached.Routines.Items = [routine];
            harness.SetCachedSettings(cached);
            AudioRoutine edited = routine.Clone();
            harness.ViewModel.Routines.Add(edited);
            Assert.False(harness.ViewModel.HasUnsavedRoutineChanges);
            Assert.False(harness.ViewModel.HasRoutineEdits());

            switch (field)
            {
                case "reminder": edited.NotifyBeforeScheduledRun = true; break;
                case "time": edited.ScheduleTime = new TimeOnly(22, 0); break;
                case "days": edited.ScheduleDays = [DayOfWeek.Friday]; break;
                case "time-zone": edited.ScheduleTimeZoneId = "Eastern Standard Time"; break;
            }
            Assert.True(harness.ViewModel.HasUnsavedRoutineChanges);
            Assert.True(harness.ViewModel.HasRoutineEdits());
            harness.ViewModel.Routines[0] = routine.Clone();
            Assert.False(harness.ViewModel.HasUnsavedRoutineChanges);
            Assert.False(harness.ViewModel.HasRoutineEdits());
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AutomaticSaveFailure_NotifiesWithoutDialogUnlessShuttingDown(bool shuttingDown)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
            Settings cached = BuildCachedSettings();
            harness.SetCachedSettings(cached);
            var shell = TestPrivateAccess.GetField<AppShellService>(harness.ViewModel, "_shell");
            var tray = Assert.IsType<TestAppTrayIconService>(TestPrivateAccess.GetField(shell, "_trayService"));
            harness.SettingsService.OverrideWriteTargetsForTests(
                Path.Combine(_workspace.Root, "<>blocked-primary", "settings.json"),
                Path.Combine(_workspace.Root, "<>blocked-fallback", "settings.json"));
            if (shuttingDown)
            {
                TestPrivateAccess.GetField<CancellationTokenSource>(harness.ViewModel, "_backgroundWorkCts").Cancel();
            }

            TestPrivateAccess.RunTaskOnDispatcher(TestPrivateAccess.InvokeNonPublicTask(
                harness.ViewModel, "SaveSettingsAsync", true));
            TestPrivateAccess.RunTaskOnDispatcher(TestPrivateAccess.InvokeNonPublicTask(
                harness.ViewModel, "SaveSettingsAsync", true));

            Assert.Equal(shuttingDown ? 0 : 1, tray.BalloonCalls);
            Assert.Empty(harness.Messages.ErrorMessages);
            Assert.False(harness.ViewModel.IsSaving);
        });
    }

    [Theory]
    [InlineData("save")]
    [InlineData("apply")]
    [InlineData("cli")]
    public void SettingsWrite_ExplainsNewerSchemaAndPreservesCurrentState(string action)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
            Settings cached = BuildCachedSettings();
            harness.SetCachedSettings(cached);
            string settingsPath = harness.SettingsService.GetSettingsPath();
            const string newerJson = """{"SchemaVersion":"99.0.0","DeviceSwitching":{"FutureOption":true}}""";
            File.WriteAllText(settingsPath, newerJson);
            string? error;
            if (action == "cli")
            {
                var task = harness.ViewModel.SetConfigFromCliAsync("theme", "Dark");
                TestPrivateAccess.RunTaskOnDispatcher(task);
                (bool updated, error) = task.GetAwaiter().GetResult();
                Assert.False(updated);
            }
            else
            {
                TestPrivateAccess.RunTaskOnDispatcher(action == "save"
                    ? harness.ViewModel.SaveSettingsForTestsAsync()
                    : harness.ViewModel.ApplySettingsForTestsAsync());
                error = Assert.Single(harness.Messages.ErrorMessages).message;
            }

            Assert.Contains("Update AudioPilot", error, StringComparison.Ordinal);
            Assert.Equal(newerJson, File.ReadAllText(settingsPath));
            Assert.Equal(cached.App.Theme, harness.ViewModel.CurrentSettings!.App.Theme);
            Assert.False(harness.ViewModel.IsSaving);
            Assert.False(harness.ViewModel.IsApplyingSettings);
        });
    }

    public AppViewModelInteractionTests()
    {
        _workspace = new TestSettingsWorkspace(nameof(AppViewModelInteractionTests));
    }

    [Theory]
    [InlineData("Ctrl+Alt+S")]
    [InlineData("Pause")]
    public void SaveSettingsAsync_UpdatesPersistedCachedSettings_AndSwitchHotkeys(string outputHotkey)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);

            Settings cached = BuildCachedSettings();
            harness.SetCachedSettings(cached);

            ReplaceCollection(
                harness.ViewModel.OutputCycleDevices,
                new CycleDevice { Id = "out-1", Name = "Speakers", DisplayOrder = 1 },
                new CycleDevice { Id = "out-2", Name = "Headset", DisplayOrder = 2 });

            harness.ViewModel.Hotkey.SetEditing(true);
            harness.ViewModel.Hotkey.LoadFromString(outputHotkey);
            harness.ViewModel.OutputReverseHotkey.LoadFromString("Ctrl+Alt+Shift+S");
            harness.ViewModel.OverlayDurationSecondsText = "2.5";

            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.SaveSettingsForTestsAsync());

            Settings current = Assert.IsType<Settings>(harness.ViewModel.CurrentSettings);
            Assert.Equal(outputHotkey, current.DeviceSwitching.Output.SwitchHotkey);
            Assert.Equal(cached.DeviceSwitching.Output.ReverseSwitchHotkey, current.DeviceSwitching.Output.ReverseSwitchHotkey);
            Assert.Equal("Ctrl+Alt+Shift+S", harness.ViewModel.OutputReverseHotkey.ToHotkeyString());
            Assert.Collection(
                current.DeviceSwitching.Output.CycleDevices,
                first => Assert.Equal("out-1", first.Id),
                second => Assert.Equal("out-2", second.Id));
            Assert.Equal(cached.DeviceSwitching.Input.SwitchHotkey, current.DeviceSwitching.Input.SwitchHotkey);

            Settings persisted = harness.SettingsService.LoadSettings();
            Assert.Equal(outputHotkey, persisted.DeviceSwitching.Output.SwitchHotkey);
            Assert.Equal(cached.DeviceSwitching.Output.ReverseSwitchHotkey, persisted.DeviceSwitching.Output.ReverseSwitchHotkey);
            Assert.Collection(
                persisted.DeviceSwitching.Output.CycleDevices,
                first => Assert.Equal("out-1", first.Id),
                second => Assert.Equal("out-2", second.Id));

            List<(int Id, string Description)> registrations = TestPrivateAccess.GetRegisteredHotkeys(harness.Hotkeys);
            Assert.Contains(registrations, entry => entry.Id == AppConstants.Hotkeys.OutputSwitchHotkeyId && entry.Description.Contains(outputHotkey, StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(registrations, entry => entry.Id == AppConstants.Hotkeys.OutputReverseSwitchHotkeyId);
            Assert.False(harness.ViewModel.Hotkey.HasWarning);
            Assert.False(harness.ViewModel.IsSaving);
            Assert.True(harness.ViewModel.ShowBalloonAfterSave);
            Assert.True(harness.Messages.SuccessMessages.Count + harness.Messages.WarningMessages.Count > 0);
        });
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    public void SaveSettingsAsync_PersistsPickerDevicesWithoutCyclingHotkeys(bool autoSave, int count)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);
            harness.SetCachedSettings(new Settings());
            CycleDevice[] output = [.. Enumerable.Range(0, count).Select(index =>
                new CycleDevice { Id = $"out-{index}", Name = $"Output {index}", DisplayOrder = index + 1 })];
            CycleDevice[] input = [.. Enumerable.Range(0, count).Select(index =>
                new CycleDevice { Id = $"in-{index}", Name = $"Input {index}", DisplayOrder = index + 1 })];
            ReplaceCollection(harness.ViewModel.OutputCycleDevices, output);
            ReplaceCollection(harness.ViewModel.InputCycleDevices, input);

            TestPrivateAccess.RunTaskOnDispatcher(TestPrivateAccess.InvokeNonPublicTask(
                harness.ViewModel, "SaveSettingsAsync", autoSave));

            Settings current = Assert.IsType<Settings>(harness.ViewModel.CurrentSettings);
            Settings persisted = harness.SettingsService.LoadSettings();
            foreach (Settings settings in new[] { current, persisted })
            {
                Assert.Equal(output.Select(device => device.Id), settings.DeviceSwitching.Output.CycleDevices.Select(device => device.Id));
                Assert.Equal(input.Select(device => device.Id), settings.DeviceSwitching.Input.CycleDevices.Select(device => device.Id));
                Assert.Empty(settings.DeviceSwitching.Output.SwitchHotkey);
                Assert.Empty(settings.DeviceSwitching.Input.SwitchHotkey);
            }
        });
    }

    [Fact]
    public void SaveSettingsAsync_PreservesExistingRoutines()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);

            Settings cached = BuildCachedSettings();
            cached.Routines = new RoutinesSettings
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
                        UsesApplicationTrigger = true,
                        TriggerAppPath = @"C:\Apps\Spotify\Spotify.exe",
                        ShowInTrayMenu = true,
                    }
                ]
            };
            harness.SetCachedSettings(cached);

            harness.ViewModel.Hotkey.LoadFromString("Ctrl+Alt+S");

            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.SaveSettingsForTestsAsync());

            Settings current = Assert.IsType<Settings>(harness.ViewModel.CurrentSettings);
            AudioRoutine preserved = Assert.Single(current.Routines.Items);
            Assert.Equal("routine-1", preserved.Id);
            Assert.True(preserved.UsesApplicationTrigger);
            Assert.Equal(@"C:\Apps\Spotify\Spotify.exe", preserved.TriggerAppPath);
            Assert.True(preserved.ShowInTrayMenu);
        });
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void SwitchHotkeyEnableToggle_AppliesRepeatedlyWithoutSavingAndSurvivesRecovery(bool output, bool initiallyEnabled)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
            Settings cached = BuildCachedSettings();
            cached.DeviceSwitching.Output.HotkeysEnabled = initiallyEnabled;
            cached.DeviceSwitching.Input.HotkeysEnabled = initiallyEnabled;
            harness.SetCachedSettings(cached);
            harness.SettingsService.SaveSettings(cached);
            Assert.True(harness.Hotkeys.RegisterOutputSwitchHotkey(initiallyEnabled ? cached.DeviceSwitching.Output.SwitchHotkey : ""));
            Assert.True(harness.Hotkeys.RegisterOutputReverseSwitchHotkey(initiallyEnabled ? cached.DeviceSwitching.Output.ReverseSwitchHotkey : ""));
            Assert.True(harness.Hotkeys.RegisterInputSwitchHotkey(initiallyEnabled ? cached.DeviceSwitching.Input.SwitchHotkey : ""));
            Assert.True(harness.Hotkeys.RegisterInputReverseSwitchHotkey(initiallyEnabled ? cached.DeviceSwitching.Input.ReverseSwitchHotkey : ""));

            foreach (bool enabled in new[] { !initiallyEnabled, initiallyEnabled, !initiallyEnabled })
            {
                if (output) harness.ViewModel.OutputHotkeysEnabled = enabled;
                else harness.ViewModel.InputHotkeysEnabled = enabled;
                List<(int Id, string Description)> registered = TestPrivateAccess.GetRegisteredHotkeys(harness.Hotkeys);
                Assert.Equal(enabled, registered.Any(entry => entry.Id == (output ? AppConstants.Hotkeys.OutputSwitchHotkeyId : AppConstants.Hotkeys.InputSwitchHotkeyId)));
                Assert.Equal(enabled, registered.Any(entry => entry.Id == (output ? AppConstants.Hotkeys.OutputReverseSwitchHotkeyId : AppConstants.Hotkeys.InputReverseSwitchHotkeyId)));
                Assert.Equal(initiallyEnabled, registered.Any(entry => entry.Id == (output ? AppConstants.Hotkeys.InputSwitchHotkeyId : AppConstants.Hotkeys.OutputSwitchHotkeyId)));
            }
            TestPrivateAccess.RunTaskOnDispatcher(TestPrivateAccess.InvokeNonPublicTask(
                harness.ViewModel, "ReRegisterHotkeysAfterResumeAsync", "test-resume-switch-hotkeys", CancellationToken.None));
            List<(int Id, string Description)> recovered = TestPrivateAccess.GetRegisteredHotkeys(harness.Hotkeys);
            Assert.Equal(!initiallyEnabled, recovered.Any(entry => entry.Id == (output ? AppConstants.Hotkeys.OutputSwitchHotkeyId : AppConstants.Hotkeys.InputSwitchHotkeyId)));
            Assert.Equal(!initiallyEnabled, recovered.Any(entry => entry.Id == (output ? AppConstants.Hotkeys.OutputReverseSwitchHotkeyId : AppConstants.Hotkeys.InputReverseSwitchHotkeyId)));
            Assert.Equal(initiallyEnabled, recovered.Any(entry => entry.Id == (output ? AppConstants.Hotkeys.InputSwitchHotkeyId : AppConstants.Hotkeys.OutputSwitchHotkeyId)));
            Settings persisted = harness.SettingsService.LoadSettings();
            Assert.Equal(initiallyEnabled, persisted.DeviceSwitching.Output.HotkeysEnabled);
            Assert.Equal(initiallyEnabled, persisted.DeviceSwitching.Input.HotkeysEnabled);
        });
    }

    [Fact]
    public void SaveSettingsAsync_AllowsRepeatedSave_WhenInputCycleIsDisabledAndCleared()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);

            Settings cached = BuildCachedSettings();
            harness.SetCachedSettings(cached);
            harness.SettingsService.SaveSettings(cached);

            harness.ViewModel.InputHotkeysEnabled = false;
            harness.ViewModel.InputCycleDevices.Clear();

            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.SaveSettingsForTestsAsync());
            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.SaveSettingsForTestsAsync());

            Settings persisted = harness.SettingsService.LoadSettings();
            Assert.Empty(persisted.DeviceSwitching.Input.CycleDevices);
            Assert.Equal(cached.DeviceSwitching.Input.SwitchHotkey, persisted.DeviceSwitching.Input.SwitchHotkey);
            Assert.DoesNotContain(
                harness.Messages.WarningMessages,
                entry => entry.message.Contains("Please add at least one input device before saving.", StringComparison.Ordinal));
            Assert.True(harness.Messages.SuccessMessages.Count + harness.Messages.WarningMessages.Count > 0);
            Assert.False(harness.ViewModel.IsSaving);
        });
    }

    [Fact]
    public void SaveSettingsAsync_AllowsRepeatedSave_WhenOutputCycleIsDisabledAndCleared()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);

            Settings cached = BuildCachedSettings();
            harness.SetCachedSettings(cached);
            harness.SettingsService.SaveSettings(cached);

            harness.ViewModel.OutputHotkeysEnabled = false;
            harness.ViewModel.OutputCycleDevices.Clear();

            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.SaveSettingsForTestsAsync());
            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.SaveSettingsForTestsAsync());

            Settings persisted = harness.SettingsService.LoadSettings();
            Assert.Empty(persisted.DeviceSwitching.Output.CycleDevices);
            Assert.Equal(cached.DeviceSwitching.Output.SwitchHotkey, persisted.DeviceSwitching.Output.SwitchHotkey);
            Assert.DoesNotContain(
                harness.Messages.WarningMessages,
                entry => entry.message.Contains("Please add at least one output device before saving.", StringComparison.Ordinal));
            Assert.True(harness.Messages.SuccessMessages.Count + harness.Messages.WarningMessages.Count > 0);
            Assert.False(harness.ViewModel.IsSaving);
        });
    }

    [Fact]
    public void CleanupAsync_FlushesPendingAutoSaveChanges_BeforeShutdown()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, allowBackgroundWork: true);

            Settings cached = BuildCachedSettings();
            cached.App.AutoSaveEnabled = true;
            harness.SetCachedSettings(cached);
            harness.SettingsService.SaveSettings(cached);

            harness.ViewModel.Theme = AppTheme.Dark;
            harness.ViewModel.OutputCycleDevices.Move(0, 1);
            harness.ViewModel.InputCycleDevices.Add(new CycleDevice { Id = "in-new", Name = "New microphone" });
            harness.ViewModel.Routines.Add(new AudioRoutine { Id = "pending-routine", Name = "Pending routine", Enabled = false, MasterVolumePercent = 50 });

            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.CleanupAsync());

            Settings persisted = harness.SettingsService.LoadSettings();
            Assert.Equal(AppTheme.Dark, persisted.App.Theme);
            Assert.Equal("out-old-2", persisted.DeviceSwitching.Output.CycleDevices[0].Id);
            Assert.Equal("in-new", persisted.DeviceSwitching.Input.CycleDevices[^1].Id);
            Assert.Equal("pending-routine", Assert.Single(persisted.Routines.Items).Id);
        });
    }

    [Fact]
    public void SessionEndingPreparationFlushesPendingAutoSaveWithoutFullViewModelCleanup()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
            Settings cached = BuildCachedSettings();
            cached.App.AutoSaveEnabled = true;
            harness.SetCachedSettings(cached);
            harness.SettingsService.SaveSettings(cached);
            harness.ViewModel.Theme = AppTheme.Dark;
            harness.ViewModel.OutputCycleDevices.Move(0, 1);
            harness.ViewModel.BeginRuntimeShutdown();

            bool prepared = AppSessionEndingCoordinator.Prepare(false,
                Dispatcher.CurrentDispatcher, () => harness.ViewModel.FlushPendingAutoSaveForShutdownAsync("test-session-ending"),
                TimeSpan.FromSeconds(10), ex => Assert.Fail(ex.ToString()));

            Assert.True(prepared);
            Assert.False(harness.ViewModel.IsCleaningUpForTests());
            Assert.Equal(AppTheme.Dark, harness.SettingsService.LoadSettings().App.Theme);
            Assert.Equal("out-old-2", harness.SettingsService.LoadSettings().DeviceSwitching.Output.CycleDevices[0].Id);
        });
    }

    [Fact]
    public void ShutdownAutoSaveJoinsAnAcceptedSettingsWriteBeforeSavingTheFinalEdit()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
            Settings cached = BuildCachedSettings();
            cached.App.AutoSaveEnabled = true;
            harness.SetCachedSettings(cached);
            harness.SettingsService.SaveSettings(cached);
            harness.ViewModel.Theme = AppTheme.Dark;
            SemaphoreSlim writeGate = TestPrivateAccess.GetField<SemaphoreSlim>(harness.ViewModel, "_settingsWriteSemaphore");
            writeGate.Wait(TestContext.Current.CancellationToken);
            Task preparation;
            try
            {
                harness.ViewModel.BeginRuntimeShutdown();
                Assert.True(harness.ViewModel.ShutdownToken.IsCancellationRequested);
                preparation = harness.ViewModel.FlushPendingAutoSaveForShutdownAsync("test-accepted-write");
                Assert.False(preparation.IsCompleted);
                Assert.Same(preparation, harness.ViewModel.FlushPendingAutoSaveForShutdownAsync("test-repeat"));
            }
            finally { writeGate.Release(); }
            TestPrivateAccess.RunTaskOnDispatcher(preparation);
            Assert.Equal(AppTheme.Dark, harness.SettingsService.LoadSettings().App.Theme);
        });
    }

    [Fact]
    public void AutoSave_QueuesTrailingPass_WhenAnEditArrivesDuringAnActiveSave()
    {
        using var autoSaveClock = new ManualTimeProvider();
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, allowBackgroundWork: true, autoSaveTimeProvider: autoSaveClock);

            Settings cached = BuildCachedSettings();
            cached.App.AutoSaveEnabled = true;
            harness.SetCachedSettings(cached);
            harness.SettingsService.SaveSettings(cached);
            harness.ViewModel.SetIsInitializingForTests(false);

            long revisionAtSaveStart = harness.ViewModel.GetAutoSaveDirtyRevisionForTests();
            harness.ViewModel.SetIsSavingForTests(true);
            harness.ViewModel.Theme = AppTheme.Dark;
            harness.ViewModel.SetIsSavingForTests(false);

            Assert.True(harness.ViewModel.GetAutoSaveDirtyRevisionForTests() > revisionAtSaveStart);
            harness.ViewModel.TryQueueTrailingAutoSaveForTests(revisionAtSaveStart, "test-active-save");
            CompleteAutoSave(harness.ViewModel, autoSaveClock);

            Settings persisted = harness.SettingsService.LoadSettings();
            Assert.Equal(AppTheme.Dark, persisted.App.Theme);
        });
    }

    [Fact]
    public void DeviceSaveLeavesThemePreviewForApply_WhenCyclesAreUnconfiguredButUnchanged()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);

            Settings cached = BuildCachedSettings();
            cached.DeviceSwitching.Output.CycleDevices = [];
            cached.DeviceSwitching.Input.CycleDevices = [];
            cached.DeviceSwitching.Output.HotkeysEnabled = true;
            cached.DeviceSwitching.Input.HotkeysEnabled = true;
            harness.SetCachedSettings(cached);
            harness.SettingsService.SaveSettings(cached);

            harness.ViewModel.Theme = AppTheme.Dark;

            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.SaveSettingsForTestsAsync());

            Settings persisted = harness.SettingsService.LoadSettings();
            Assert.Equal(cached.App.Theme, persisted.App.Theme);
            Assert.Equal(AppTheme.Dark, harness.ViewModel.Theme);
            Assert.Equal(AppTheme.Dark, harness.ViewModel.SettingsThemeDraft);
            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.ApplySettingsForTestsAsync());
            Assert.Equal(AppTheme.Dark, harness.SettingsService.LoadSettings().App.Theme);
        });
    }

    [Fact]
    public void CleanupAsync_FlushesThemeAutoSave_WhenCyclesAreUnconfiguredButUnchanged()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, allowBackgroundWork: true);

            Settings cached = BuildCachedSettings();
            cached.App.AutoSaveEnabled = true;
            cached.DeviceSwitching.Output.CycleDevices = [];
            cached.DeviceSwitching.Input.CycleDevices = [];
            cached.DeviceSwitching.Output.HotkeysEnabled = true;
            cached.DeviceSwitching.Input.HotkeysEnabled = true;
            harness.SetCachedSettings(cached);
            harness.SettingsService.SaveSettings(cached);

            harness.ViewModel.Theme = AppTheme.Dark;

            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.CleanupAsync());

            Settings persisted = harness.SettingsService.LoadSettings();
            Assert.Equal(AppTheme.Dark, persisted.App.Theme);
        });
    }

    [Fact]
    public void Theme_UpdatesSettingsThemeDraft_WhenChangedFromLiveToolbarControl()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);

            Settings cached = BuildCachedSettings();
            harness.SetCachedSettings(cached);

            harness.ViewModel.SettingsThemeDraft = AppTheme.System;

            harness.ViewModel.Theme = AppTheme.Dark;

            Assert.Equal(AppTheme.Dark, harness.ViewModel.SettingsThemeDraft);
        });
    }

    [Fact]
    public void RunAtStartup_UpdatesSettingsRunAtStartupDraft_WhenChangedFromLiveToolbarControl()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);

            Settings cached = BuildCachedSettings();
            cached.Startup.Enabled = false;
            harness.SetCachedSettings(cached);

            harness.ViewModel.SettingsRunAtStartupDraft = false;

            harness.ViewModel.RunAtStartup = true;

            Assert.True(harness.ViewModel.SettingsRunAtStartupDraft);
        });
    }

    [Fact]
    public void SetStartupEnabledFromCliAsync_PersistsSettingsRegistryAndLiveState()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();

            string registryPath = $"SOFTWARE\\AudioPilot.Tests\\{Guid.NewGuid():N}";
            string registryValueName = $"AudioPilotCliToggle_{Guid.NewGuid():N}";
            var registry = new InMemoryUserRegistryAccessor();
            var startupService = new StartupService(registryPath, registryValueName, Logger.Instance, registry, taskStore: new InMemoryStartupTaskStore());
            using var harness = CreateHarness(
                Dispatcher.CurrentDispatcher,
                startupService: startupService, allowBackgroundWork: true);

            Settings cached = BuildCachedSettings();
            cached.Startup.Enabled = false;
            harness.SetCachedSettings(cached);
            harness.SettingsService.SaveSettings(cached);

            Task<bool> pending = harness.ViewModel.SetStartupEnabledFromCliAsync(enabled: true);
            TestPrivateAccess.RunTaskOnDispatcher(pending);
            bool succeeded = pending.GetAwaiter().GetResult();

            Assert.True(succeeded);
            Assert.True(harness.ViewModel.RunAtStartup);
            Assert.True(harness.ViewModel.SettingsRunAtStartupDraft);
            Assert.True(harness.SettingsService.LoadSettings().Startup.Enabled);
            Assert.NotNull(registry.GetValue(registryPath, registryValueName));

            registry.DeleteValue(registryPath, registryValueName);
            pending = harness.ViewModel.SetStartupEnabledFromCliAsync(enabled: true);
            TestPrivateAccess.RunTaskOnDispatcher(pending);
            Assert.True(pending.GetAwaiter().GetResult());
            Assert.NotNull(registry.GetValue(registryPath, registryValueName));
        });
    }

    [Fact]
    public void SaveSettingsAsync_PersistsRunAtStartup_WhenSavingImmediatelyAfterLiveToggle()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();

            string registryPath = $"SOFTWARE\\AudioPilot.Tests\\{Guid.NewGuid():N}";
            string registryValueName = $"AudioPilotToggle_{Guid.NewGuid():N}";
            using var loggerScope = new TestLoggerScope(nameof(AppViewModelInteractionTests), "startup-save-sync.log", LogLevel.Trace);
            var registry = new InMemoryUserRegistryAccessor();
            var startupService = new StartupService(registryPath, registryValueName, loggerScope.Logger, registry, taskStore: new InMemoryStartupTaskStore());
            using var harness = CreateHarness(
                Dispatcher.CurrentDispatcher,
                logger: loggerScope.Logger,
                startupService: startupService,
                allowBackgroundWork: true);

            Settings cached = BuildCachedSettings();
            cached.Startup.Enabled = false;
            harness.SetCachedSettings(cached);
            harness.SettingsService.SaveSettings(cached);
            harness.ViewModel.SetIsInitializingForTests(false);

            harness.ViewModel.RunAtStartup = true;

            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.SaveSettingsForTestsAsync());
            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.WaitForQueuedBackgroundTasksForTestsAsync());

            Settings persisted = harness.SettingsService.LoadSettings();
            string? startupEntry = registry.GetValue(registryPath, registryValueName)?.ToString();

            Assert.True(harness.ViewModel.RunAtStartup);
            Assert.True(persisted.Startup.Enabled);
            Assert.False(string.IsNullOrWhiteSpace(startupEntry));
            Assert.Contains("-startup", startupEntry, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public void SaveSettingsAsync_Blocks_WhenOutputCycleIsClearedButHotkeysRemainEnabled()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);

            Settings cached = BuildCachedSettings();
            harness.SetCachedSettings(cached);
            harness.SettingsService.SaveSettings(cached);

            harness.ViewModel.OutputHotkeysEnabled = true;
            harness.ViewModel.Hotkey.LoadFromString("Ctrl+Alt+O");
            harness.ViewModel.OutputCycleDevices.Clear();

            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.SaveSettingsForTestsAsync());

            Settings persisted = harness.SettingsService.LoadSettings();
            Assert.Equal(2, persisted.DeviceSwitching.Output.CycleDevices.Count);
            Assert.Contains(
                harness.Messages.WarningMessages,
                entry => entry.message.Contains("Please add at least one output device before saving.", StringComparison.Ordinal));
            Assert.False(harness.ViewModel.IsSaving);
        });
    }

    [Fact]
    public void SaveSettingsAsync_Blocks_WhenInputCycleIsClearedButHotkeysRemainEnabled()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);

            Settings cached = BuildCachedSettings();
            harness.SetCachedSettings(cached);
            harness.SettingsService.SaveSettings(cached);

            harness.ViewModel.InputHotkeysEnabled = true;
            harness.ViewModel.InputHotkey.LoadFromString("Ctrl+Alt+I");
            harness.ViewModel.InputCycleDevices.Clear();

            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.SaveSettingsForTestsAsync());

            Settings persisted = harness.SettingsService.LoadSettings();
            Assert.Equal(2, persisted.DeviceSwitching.Input.CycleDevices.Count);
            Assert.Contains(
                harness.Messages.WarningMessages,
                entry => entry.message.Contains("Please add at least one input device before saving.", StringComparison.Ordinal));
            Assert.False(harness.ViewModel.IsSaving);
        });
    }

    [Fact]
    public void SaveSettingsAsync_AllowsClearedOutputCycle_WhenNoSwitchHotkeysRemainEvenIfEnabledStaysTrue()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);

            Settings cached = BuildCachedSettings();
            cached.DeviceSwitching.Output.ReverseSwitchHotkey = string.Empty;
            harness.SetCachedSettings(cached);
            harness.SettingsService.SaveSettings(cached);

            harness.ViewModel.OutputHotkeysEnabled = true;
            harness.ViewModel.Hotkey.LoadFromString(string.Empty);
            harness.ViewModel.OutputReverseHotkey.LoadFromString(string.Empty);
            harness.ViewModel.OutputCycleDevices.Clear();

            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.SaveSettingsForTestsAsync());

            Settings persisted = harness.SettingsService.LoadSettings();
            Assert.Empty(persisted.DeviceSwitching.Output.CycleDevices);
            Assert.Equal(string.Empty, persisted.DeviceSwitching.Output.SwitchHotkey);
            Assert.Equal(string.Empty, persisted.DeviceSwitching.Output.ReverseSwitchHotkey);
            Assert.DoesNotContain(
                harness.Messages.WarningMessages,
                entry => entry.message.Contains("Please add at least one output device before saving.", StringComparison.Ordinal));
        });
    }

    [Fact]
    public void SaveSettingsAsync_PreservesDisabledOutputHotkeyText_WhenCycleIsCleared()
    {
        using var autoSaveClock = new ManualTimeProvider();
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, allowBackgroundWork: true, autoSaveTimeProvider: autoSaveClock);

            Settings cached = BuildCachedSettings();
            cached.App.AutoSaveEnabled = true;
            harness.SetCachedSettings(cached);
            harness.SettingsService.SaveSettings(cached);

            harness.ViewModel.OutputHotkeysEnabled = false;
            harness.ViewModel.Hotkey.LoadFromString("Ctrl+Alt+O");
            harness.ViewModel.OutputReverseHotkey.LoadFromString(string.Empty);
            harness.ViewModel.OutputCycleDevices.Clear();

            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.SaveSettingsForTestsAsync());
            CompleteAutoSave(harness.ViewModel, autoSaveClock);

            Settings persisted = harness.SettingsService.LoadSettings();
            Assert.Empty(persisted.DeviceSwitching.Output.CycleDevices);
            Assert.False(persisted.DeviceSwitching.Output.HotkeysEnabled);
            Assert.Equal("Ctrl+Alt+O", persisted.DeviceSwitching.Output.SwitchHotkey);
            Assert.False(harness.ViewModel.IsSaving);
        });
    }

    [Fact]
    public void SaveSettingsAsync_PersistsOutputCycle_WhenOnlyReverseSwitchHotkeyIsConfigured()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);

            Settings cached = BuildCachedSettings();
            harness.SetCachedSettings(cached);
            harness.SettingsService.SaveSettings(cached);

            harness.ViewModel.OutputHotkeysEnabled = true;
            harness.ViewModel.Hotkey.LoadFromString(string.Empty);
            harness.ViewModel.OutputReverseHotkey.LoadFromString("Ctrl+Alt+Shift+O");
            harness.ViewModel.OutputCycleDevices.Clear();
            harness.ViewModel.OutputCycleDevices.Add(new CycleDevice { Id = "out-new-1", Name = "Desk Speakers" });
            harness.ViewModel.OutputCycleDevices.Add(new CycleDevice { Id = "out-new-2", Name = "Headset" });

            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.SaveSettingsForTestsAsync());

            Settings persisted = harness.SettingsService.LoadSettings();
            Assert.Equal(["out-new-1", "out-new-2"], [.. persisted.DeviceSwitching.Output.CycleDevices.Select(static device => device.Id)]);
            Assert.Equal(string.Empty, persisted.DeviceSwitching.Output.SwitchHotkey);
            Assert.Equal("Ctrl+Alt+Shift+O", persisted.DeviceSwitching.Output.ReverseSwitchHotkey);
        });
    }

    [Fact]
    public void SaveRoutinesCommand_IsDisabled_WhenNoRoutinesAndNoUnsavedChanges()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);

            Assert.False(harness.ViewModel.HasRoutines);
            Assert.False(harness.ViewModel.HasUnsavedRoutineChanges);
            Assert.False(harness.ViewModel.SaveRoutinesCommand.CanExecute(null));
        });
    }

    [Fact]
    public void SaveCurrentContextAsync_DoesNotSaveRoutines_WhenSaveRoutinesCommandIsDisabled()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);

            Settings cached = BuildCachedSettings();
            cached.Routines = new RoutinesSettings { Items = [] };
            harness.SetCachedSettings(cached);

            harness.ViewModel.SelectedSettingsTabIndex = 2;

            Assert.False(harness.ViewModel.HasRoutines);
            Assert.False(harness.ViewModel.HasUnsavedRoutineChanges);
            Assert.False(harness.ViewModel.SaveRoutinesCommand.CanExecute(null));

            TestPrivateAccess.RunTaskOnDispatcher(
                TestPrivateAccess.InvokeNonPublicTask(harness.ViewModel, "SaveCurrentContextAsync"));

            Settings persisted = harness.SettingsService.LoadSettings();
            Assert.Empty(persisted.Routines.Items);
            Assert.False(harness.ViewModel.IsSavingRoutines);
        });
    }

    [Fact]
    public void RemoveOutputCycleDeviceCommand_RemovesAllSelectedDevices()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);

            Settings cached = BuildCachedSettings();
            harness.SetCachedSettings(cached);

            harness.ViewModel.SelectedOutputCycleDevices.Add(harness.ViewModel.OutputCycleDevices[0]);
            harness.ViewModel.SelectedOutputCycleDevices.Add(harness.ViewModel.OutputCycleDevices[1]);
            harness.ViewModel.SelectedOutputCycleIndex = 1;

            Assert.True(harness.ViewModel.RemoveOutputCycleDeviceCommand.CanExecute(null));

            harness.ViewModel.RemoveOutputCycleDeviceCommand.Execute(null);

            Assert.Empty(harness.ViewModel.OutputCycleDevices);
            Assert.Equal(-1, harness.ViewModel.SelectedOutputCycleIndex);
        });
    }

    [Fact]
    public void RemoveInputCycleDeviceCommand_RemovesAllSelectedDevices()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);

            Settings cached = BuildCachedSettings();
            harness.SetCachedSettings(cached);

            harness.ViewModel.SelectedInputCycleDevices.Add(harness.ViewModel.InputCycleDevices[0]);
            harness.ViewModel.SelectedInputCycleDevices.Add(harness.ViewModel.InputCycleDevices[1]);
            harness.ViewModel.SelectedInputCycleIndex = 1;

            Assert.True(harness.ViewModel.RemoveInputCycleDeviceCommand.CanExecute(null));

            harness.ViewModel.RemoveInputCycleDeviceCommand.Execute(null);

            Assert.Empty(harness.ViewModel.InputCycleDevices);
            Assert.Equal(-1, harness.ViewModel.SelectedInputCycleIndex);
        });
    }

    [Fact]
    public void RemoveRoutineCommand_RemovesAllSelectedRoutines()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);
            harness.SetCachedSettings(BuildCachedSettings());

            ReplaceCollection(
                harness.ViewModel.Routines,
                new AudioRoutine { Id = "routine-1", Name = "Desk", Enabled = true },
                new AudioRoutine { Id = "routine-2", Name = "Meeting", Enabled = true },
                new AudioRoutine { Id = "routine-3", Name = "Stream", Enabled = false });

            harness.ViewModel.SelectedRoutines.Add(harness.ViewModel.Routines[0]);
            harness.ViewModel.SelectedRoutines.Add(harness.ViewModel.Routines[2]);
            harness.ViewModel.SelectedRoutineIndex = 2;

            Assert.True(harness.ViewModel.RemoveRoutineCommand.CanExecute(null));

            var removed = harness.ViewModel.Routines[0];
            long revision = harness.ViewModel.GetAutoSaveDirtyRevisionForTests();
            int refreshes = 0;
            harness.ViewModel.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(AppViewModel.HasRoutines)) refreshes++; };
            harness.ViewModel.RemoveRoutineCommand.Execute(null);

            AudioRoutine remaining = Assert.Single(harness.ViewModel.Routines);
            Assert.Equal("routine-2", remaining.Id);
            Assert.True(harness.ViewModel.HasUnsavedRoutineChanges);
            Assert.Equal(1, remaining.DisplayOrder);
            Assert.Equal(1, refreshes);
            Assert.Equal(revision + 1, harness.ViewModel.GetAutoSaveDirtyRevisionForTests());
            removed.Name = "Removed routine changed";
            Assert.Equal(revision + 1, harness.ViewModel.GetAutoSaveDirtyRevisionForTests());
        });
    }

    [Fact]
    public void EnableDisableSelectedRoutinesCommands_UpdateAllSelectedRoutines()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);

            ReplaceCollection(
                harness.ViewModel.Routines,
                new AudioRoutine { Id = "routine-1", Name = "Desk", Enabled = true },
                new AudioRoutine { Id = "routine-2", Name = "Meeting", Enabled = true },
                new AudioRoutine { Id = "routine-3", Name = "Stream", Enabled = false });

            harness.ViewModel.SelectedRoutines.Add(harness.ViewModel.Routines[0]);
            harness.ViewModel.SelectedRoutines.Add(harness.ViewModel.Routines[2]);
            harness.ViewModel.SelectedRoutineIndex = 0;

            Assert.True(harness.ViewModel.DisableSelectedRoutinesCommand.CanExecute(null));

            harness.ViewModel.DisableSelectedRoutinesCommand.Execute(null);

            Assert.False(harness.ViewModel.Routines[0].Enabled);
            Assert.False(harness.ViewModel.Routines[2].Enabled);
            Assert.True(harness.ViewModel.EnableSelectedRoutinesCommand.CanExecute(null));

            harness.ViewModel.EnableSelectedRoutinesCommand.Execute(null);

            Assert.True(harness.ViewModel.Routines[0].Enabled);
            Assert.True(harness.ViewModel.Routines[2].Enabled);
        });
    }

    [Fact]
    public void SwitchInputDevicesAsync_ShowsWarning_WhenCycleIsEmpty()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);

            harness.ViewModel.InputCycleDevices.Clear();

            Task<bool> switchTask = harness.ViewModel.SwitchInputDevicesAsync().AsTask();
            TestPrivateAccess.RunTaskOnDispatcher(switchTask);
            bool switched = switchTask.GetAwaiter().GetResult();

            Assert.False(switched);
            var (message, caption) = Assert.Single(harness.Messages.WarningMessages);
            Assert.Equal("Please configure input cycle devices before switching.", message);
            Assert.Equal(DialogText.Captions.InputDevicesMissing, caption);
            Assert.Empty(harness.OverlayMessages);
        });
    }

    [Fact]
    public void ExportSettingsAsync_DoesNothing_WhenDialogIsCancelled()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);
            harness.SetCachedSettings(new Settings());

            AppViewModel.ExportSettingsDialogForTests = _ => (false, string.Empty);

            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.ExportSettingsForTestsAsync());

            Assert.Empty(harness.Messages.SuccessMessages);
            Assert.Empty(harness.Messages.ErrorMessages);
        });
    }

    [Fact]
    public void ExportSettingsAsync_ExportsCurrentSettings_AndShowsSuccess()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);

            Settings cached = BuildCachedSettings();
            cached.Hotkeys.Volume.MasterVolumeStepPercent = VolumePercent.DefaultStep;
            cached.Hotkeys.Volume.MicVolumeStepPercent = VolumePercent.DefaultStep;
            cached.DeviceSwitching.Output.CycleDevices =
            [
                new CycleDevice { Id = "export-current", Name = "Desk Speakers" }
            ];
            harness.SetCachedSettings(cached);

            string exportPath = Path.Combine(_workspace.Root, "ui-export-settings.json");
            AppViewModel.ExportSettingsDialogForTests = _ => (true, exportPath);

            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.ExportSettingsForTestsAsync());

            Assert.True(File.Exists(exportPath));
            string text = File.ReadAllText(exportPath);
            Assert.Contains("export-current", text, StringComparison.Ordinal);
            Assert.Contains(
                harness.Messages.SuccessMessages,
                entry => entry.caption == DialogText.Captions.ExportSettings && entry.message.Contains("ui-export-settings.json", StringComparison.Ordinal));
            Assert.Empty(harness.Messages.ErrorMessages);
        });
    }

    [Fact]
    public void ExportSettingsAsync_ShowsError_WhenExportFails()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);
            harness.SetCachedSettings(new Settings());

            string exportPath = Path.Combine(_workspace.Root, "ui-export-settings.txt");
            AppViewModel.ExportSettingsDialogForTests = _ => (true, exportPath);

            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.ExportSettingsForTestsAsync());

            Assert.Empty(harness.Messages.SuccessMessages);
            Assert.Contains(
                harness.Messages.ErrorMessages,
                entry => entry.caption == DialogText.Captions.ExportSettings && entry.message.Contains("ui-export-settings.txt", StringComparison.Ordinal));
        });
    }

    [Fact]
    public void ImportSettingsAsync_DoesNothing_WhenDialogIsCancelled()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);

            AppViewModel.ImportSettingsDialogForTests = _ => (false, string.Empty);

            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.ImportSettingsForTestsAsync());

            Assert.False(harness.ViewModel.IsApplyingSettings);
            Assert.Empty(harness.Messages.SuccessMessages);
            Assert.Empty(harness.Messages.ErrorMessages);
        });
    }

    [Fact]
    public void ImportSettingsAsync_DoesNotImport_WhenConfirmationIsDeclined()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, allowBackgroundWork: true);

            Settings cached = BuildCachedSettings();
            harness.SetCachedSettings(cached);
            string importPath = Path.Combine(_workspace.Root, "declined-import.json");
            SettingsTransferService.ExportSettings(new Settings
            {
                DeviceSwitching = new DeviceSwitchingSettings
                {
                    Output = new DeviceSwitchingOutputSettings
                    {
                        CycleDevices =
                        [
                            new CycleDevice { Id = "import-declined", Name = "Imported Speakers" }
                        ]
                    }
                }
            }, importPath);

            AppViewModel.ImportSettingsDialogForTests = _ => (true, importPath);
            harness.Messages.YesNoResponse = AppDialogResult.Declined;

            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.ImportSettingsForTestsAsync());

            Settings current = Assert.IsType<Settings>(harness.ViewModel.CurrentSettings);
            Assert.NotEqual("import-declined", current.DeviceSwitching.Output.CycleDevices[0].Id);
            Assert.False(harness.ViewModel.IsApplyingSettings);
            Assert.Empty(harness.Messages.SuccessMessages);
            Assert.Empty(harness.Messages.ErrorMessages);
        });
    }

    [Fact]
    public void ImportSettingsAsync_NoSelectableChangesLeavesDraftAndLocalExtensionDataUntouched()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
            var incoming = new Settings();
            string path = Path.Combine(_workspace.Root, "unchanged.json");
            SettingsTransferService.ExportSettings(incoming, path);
            var saved = incoming.Clone();
            saved.ExtensionData = new() { ["LocalExtension"] = System.Text.Json.JsonSerializer.SerializeToElement(42) };
            harness.SetCachedSettings(saved);
            harness.SettingsService.SaveSettings(saved);
            string savedPath = harness.SettingsService.GetSettingsPath();
            string original = File.ReadAllText(savedPath);
            Assert.Contains("LocalExtension", original, StringComparison.Ordinal);
            harness.ViewModel.SettingsAutoSaveEnabledDraft = true;
            AppViewModel.ImportSettingsDialogForTests = _ => (true, path);
            harness.Messages.YesNoResponse = AppDialogResult.Confirmed;

            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.ImportSettingsForTestsAsync());

            Assert.Empty(harness.Messages.YesNoMessages);
            Assert.Equal("No saved settings will change.", Assert.Single(harness.Messages.InformationMessages).message);
            Assert.True(harness.ViewModel.SettingsAutoSaveEnabledDraft);
            Assert.Equal(original, File.ReadAllText(savedPath));
        });
    }

    [Fact]
    public void ImportSettingsAsync_RechecksSelectedGroupsAfterConcurrentSaveWithoutChangingStartup()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
            var saved = new Settings();
            harness.SetCachedSettings(saved);
            harness.SettingsService.SaveSettings(saved);
            var incoming = saved.Clone();
            incoming.Updates.CheckAutomatically = true;
            incoming.Startup.Enabled = true;
            incoming.Overlay.DurationSeconds = 6;
            string path = Path.Combine(_workspace.Root, "selected.json");
            SettingsTransferService.ExportSettings(incoming, path);
            AppViewModel.ImportSettingsDialogForTests = _ => (true, path);
            int startupCalls = 0;
            AppViewModel.TryApplyStartupChangeOverrideForTests = (_, _) => { startupCalls++; return true; };
            harness.Messages.YesNoResponse = AppDialogResult.Confirmed;
            var selections = new List<bool>();
            harness.Messages.OnConfirmation = request =>
            {
                var overlay = request.Choices.Single(choice => choice.Label.Key == "Import_Group_Overlay");
                selections.Add(overlay.InitiallySelected);
                if (selections.Count != 1) return;
                overlay.SetSelected(false);
                request.Choices.Single(choice => choice.Label.Key == "Import_Group_Startup").SetSelected(false);
                var latest = saved.Clone();
                latest.Overlay.DurationSeconds = 4;
                latest.Startup.Enabled = true;
                latest.Diagnostics.RedactLogContent = false;
                harness.SettingsService.SaveSettings(latest);
                File.WriteAllText(path, "replaced after the first preview");
            };

            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.ImportSettingsForTestsAsync());

            Assert.Equal([true, false], selections);
            Assert.Equal(0, startupCalls);
            var persisted = harness.SettingsService.LoadSettings();
            Assert.Equal(4, persisted.Overlay.DurationSeconds);
            Assert.False(persisted.Diagnostics.RedactLogContent);
            Assert.True(persisted.Startup.Enabled);
            Assert.True(persisted.Updates.CheckAutomatically);
            Assert.Single(harness.Messages.SuccessMessages);
            Assert.Empty(harness.Messages.ErrorMessages);
        });
    }

    [Fact]
    public void ImportSettingsAsync_ImportsSettings_AndShowsSuccess()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, allowBackgroundWork: true);

            Settings cached = BuildCachedSettings();
            harness.SetCachedSettings(cached);
            harness.SettingsService.SaveSettings(cached);

            string importPath = Path.Combine(_workspace.Root, "success-import.json");
            SettingsTransferService.ExportSettings(new Settings
            {
                DeviceSwitching = new DeviceSwitchingSettings
                {
                    Output = new DeviceSwitchingOutputSettings
                    {
                        CycleDevices =
                        [
                            new CycleDevice { Id = "import-success", Name = "Imported Speakers" }
                        ],
                        SwitchHotkey = "Ctrl+Alt+9"
                    },
                    Input = new DeviceSwitchingInputSettings
                    {
                        CycleDevices =
                        [
                            new CycleDevice { Id = "import-mic", Name = "Imported Mic" }
                        ],
                        SwitchHotkey = "Ctrl+Alt+8"
                    }
                },
                Updates = new() { CheckAutomatically = true }
            }, importPath);

            AppViewModel.ImportSettingsDialogForTests = _ => (true, importPath);
            harness.Messages.YesNoResponse = AppDialogResult.Confirmed;

            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.ImportSettingsForTestsAsync());

            Settings current = Assert.IsType<Settings>(harness.ViewModel.CurrentSettings);
            Settings persisted = harness.SettingsService.LoadSettings();

            Assert.Equal("import-success", current.DeviceSwitching.Output.CycleDevices[0].Id);
            Assert.Equal("import-success", persisted.DeviceSwitching.Output.CycleDevices[0].Id);
            Assert.True(current.Updates.CheckAutomatically);
            Assert.True(persisted.Updates.CheckAutomatically);
            Assert.True(harness.ViewModel.SettingsCheckForUpdatesDraft);
            Assert.Equal("Ctrl+Alt+9", current.DeviceSwitching.Output.SwitchHotkey);
            Assert.Equal("Ctrl+Alt+9", persisted.DeviceSwitching.Output.SwitchHotkey);
            Assert.False(harness.ViewModel.IsApplyingSettings);
            Assert.Contains(
                harness.Messages.SuccessMessages,
                entry => entry.caption == DialogText.Captions.ImportSettings && entry.message.Contains("success-import.json", StringComparison.Ordinal));
            Assert.Empty(harness.Messages.ErrorMessages);
        });
    }

    [Fact]
    public void ImportSettingsAsync_ShowsError_WhenImportFormatIsUnsupported()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, allowBackgroundWork: true);

            string importPath = Path.Combine(_workspace.Root, "bad-import.txt");
            File.WriteAllText(importPath, "not-a-supported-import");

            AppViewModel.ImportSettingsDialogForTests = _ => (true, importPath);
            harness.Messages.YesNoResponse = AppDialogResult.Confirmed;

            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.ImportSettingsForTestsAsync());

            Assert.False(harness.ViewModel.IsApplyingSettings);
            Assert.Contains(
                harness.Messages.ErrorMessages,
                entry => entry.caption == DialogText.Captions.ImportSettings && entry.message.Contains("Only .json and .zip settings files are supported.", StringComparison.Ordinal));
        });
    }

    [Fact]
    public void ApplySettingsAsync_UpdatesCachedSettings_AndRegistersRuntimeHotkeys()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            StartupService startup = InMemoryStartupTaskStore.CreateStartupService();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, startupService: startup);
            string deviceReferencePath = Path.Combine(_workspace.PrimaryDir, "DEVICES.txt");

            Settings cached = BuildCachedSettings();
            harness.SetCachedSettings(cached);
            TestPrivateAccess.GetField<AppHotkeyRegistrationCoordinator>(harness.ViewModel, "_hotkeyRegistrationCoordinator").RegisterAll(cached);
            harness.ViewModel.SetKnownActiveDeviceInfosForTests([new CycleDevice { Id = "out-1", Name = "Speakers", StableId = "stable-output", DisplayOrder = 1 }], [new CycleDevice { Id = "in-1", Name = "Microphone", StableId = "stable-input", DisplayOrder = 1 }]);

            harness.ViewModel.SettingsRunAtStartupDraft = true;
            harness.ViewModel.SettingsUseScheduledStartupDraft = true;
            harness.ViewModel.SettingsCheckForUpdatesDraft = true;
            harness.ViewModel.OutputReverseHotkey.LoadFromString("Ctrl+Alt+Shift+O");
            harness.ViewModel.InputReverseHotkey.LoadFromString("Ctrl+Alt+Shift+I");
            harness.ViewModel.SettingsToggleAppVisibilityHotkeyDraft = "Ctrl+Alt+H";
            harness.ViewModel.SettingsShowCurrentTrackHotkeyDraft = "Ctrl+Alt+Y";
            harness.ViewModel.SettingsPlayPauseHotkeyDraft = "Ctrl+Alt+P";
            harness.ViewModel.SettingsNextTrackHotkeyDraft = "Ctrl+Alt+.";
            harness.ViewModel.SettingsPreviousTrackHotkeyDraft = "Ctrl+Alt+,";
            harness.ViewModel.SettingsMuteMicHotkeyDraft = "Ctrl+Alt+M";
            harness.ViewModel.SettingsMuteSoundHotkeyDraft = "Ctrl+Alt+Shift+M";
            harness.ViewModel.SettingsDeafenHotkeyDraft = "Ctrl+Alt+D";
            harness.ViewModel.SettingsListenToInputHotkeyDraft = "Ctrl+Alt+L";
            harness.ViewModel.SettingsThemeDraft = AppTheme.Dark;
            harness.ViewModel.SettingsPreserveAudioLevelsDraft = false;
            harness.ViewModel.SettingsKeepMuteStateWhenSwitchingDraft = false;
            harness.ViewModel.SettingsBluetoothReconnectEnabledDraft = false;
            harness.ViewModel.SettingsDeviceReferenceFileModeDraft = DeviceReferenceFileMode.Plaintext;
            harness.ViewModel.SettingsOverlayEnabledDraft = false;
            harness.ViewModel.SettingsOverlayPositionDraft = OverlayPosition.TopLeft;
            harness.ViewModel.SettingsOverlayDurationSecondsDraft = "1.5";
            harness.ViewModel.SettingsLogLevelDraft = LogLevel.Debug;
            harness.ViewModel.SettingsPlayAppSoundsDraft = false;
            Assert.True(harness.Messages.SoundsEnabled);
            harness.ViewModel.SettingsOutputRoleMultimediaDraft = true;
            harness.ViewModel.SettingsOutputRoleCommunicationsDraft = false;
            harness.ViewModel.SettingsOutputRoleConsoleDraft = true;
            harness.ViewModel.SettingsInputRoleMultimediaDraft = true;
            harness.ViewModel.SettingsInputRoleCommunicationsDraft = false;
            harness.ViewModel.SettingsInputRoleConsoleDraft = false;
            harness.ViewModel.SettingsListenMonitorOutputDeviceIdDraft = "monitor-1";

            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.ApplySettingsForTestsAsync());
            Assert.False(harness.Messages.SoundsEnabled);

            Assert.False(File.Exists(deviceReferencePath));

            harness.ViewModel.SettingsDeviceReferenceFileModeDraft = DeviceReferenceFileMode.Hashed;

            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.ApplySettingsForTestsAsync());

            Settings current = Assert.IsType<Settings>(harness.ViewModel.CurrentSettings);
            Assert.Equal(AppTheme.Dark, current.App.Theme);
            Assert.True(current.Updates.CheckAutomatically);
            Assert.False(current.DeviceSwitching.PreserveAudioLevels);
            Assert.False(current.DeviceSwitching.KeepMuteStateWhenSwitching);
            Assert.False(harness.ViewModel.KeepMuteStateWhenSwitching);
            Assert.False(current.DeviceSwitching.BluetoothReconnectEnabled);
            Assert.True(current.Startup.Enabled);
            Assert.True(current.Startup.UseTaskScheduler);
            Assert.True(startup.IsInStartupWithValidPath(useScheduledTask: true));
            Assert.True(harness.SettingsService.LoadSettings().Startup.UseTaskScheduler);
            Assert.Equal(DeviceReferenceFileMode.Hashed, current.Diagnostics.DeviceReferenceFileMode);
            Assert.False(current.Overlay.Enabled);
            Assert.Equal(OverlayPosition.TopLeft, current.Overlay.Position);
            Assert.Equal(1.5, current.Overlay.DurationSeconds);
            Assert.Equal("Debug", current.Diagnostics.LogLevel);
            Assert.False(current.App.PlayAppSounds);
            Assert.Equal("Ctrl+Alt+Y", current.Hotkeys.Media.ShowCurrentTrack);
            Assert.Equal("Ctrl+Alt+M", current.Hotkeys.Mute.Mic);
            Assert.Equal("Ctrl+Alt+Shift+M", current.Hotkeys.Mute.Sound);
            Assert.Equal("Ctrl+Alt+D", current.Hotkeys.Mute.Deafen);
            Assert.Equal("Ctrl+Alt+L", current.Hotkeys.Listen.ListenToInput);
            Assert.Equal("monitor-1", current.Hotkeys.Listen.MonitorOutputDeviceId);
            Assert.Equal(["Multimedia", "Console"], current.DeviceSwitching.Output.SwitchRoles);
            Assert.Equal(["Multimedia"], current.DeviceSwitching.Input.SwitchRoles);
            Assert.Equal(AppTheme.Dark, harness.ViewModel.Theme);

            Assert.False(File.Exists(deviceReferencePath));

            List<(int Id, string Description)> registrations = TestPrivateAccess.GetRegisteredHotkeys(harness.Hotkeys);
            Assert.Contains(registrations, entry => entry.Description.Contains("Ctrl+Alt+H", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(registrations, entry => entry.Description.Contains("Ctrl+Alt+Y", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(registrations, entry => entry.Description.Contains("Ctrl+Alt+M", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(registrations, entry => entry.Description.Contains("Ctrl+Alt+L", StringComparison.OrdinalIgnoreCase));
            Assert.False(harness.ViewModel.IsApplyingSettings);
            Assert.Empty(harness.Messages.ErrorMessages);
            Assert.Equal(TabSaveState.Saved, harness.ViewModel.SettingsTabSaveState);
            Assert.Contains("Settings applied successfully", harness.ViewModel.SettingsTabFeedbackText, StringComparison.Ordinal);
            Assert.Empty(harness.Messages.SuccessMessages);
        });
    }

    [Fact]
    public void ApplySettingsAsync_ShowsWarning_AndSkipsApply_WhenOverlayDurationIsInvalid()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);

            Settings cached = BuildCachedSettings();
            harness.SetCachedSettings(cached);

            harness.ViewModel.SettingsRunAtStartupDraft = cached.Startup.Enabled;
            harness.ViewModel.SettingsThemeDraft = AppTheme.Dark;
            harness.ViewModel.SettingsOverlayDurationSecondsDraft = "bogus";

            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.ApplySettingsForTestsAsync());

            Settings current = Assert.IsType<Settings>(harness.ViewModel.CurrentSettings);
            Assert.Equal(AppTheme.System, current.App.Theme);
            Assert.False(harness.ViewModel.IsApplyingSettings);
            Assert.Contains(
                harness.Messages.WarningMessages,
                entry => entry.caption == DialogText.Captions.InvalidOverlayDuration &&
                         entry.message == DialogText.Messages.InvalidOverlayDuration);
        });
    }

    [Fact]
    public void ApplySettingsAsync_ConvertsSeekMinutesWithoutRewritingInputWhileTyping()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);
            Settings cached = BuildCachedSettings();
            harness.SetCachedSettings(cached);
            harness.SettingsService.SaveSettings(cached);
            harness.ViewModel.SettingsRunAtStartupDraft = cached.Startup.Enabled;
            harness.ViewModel.SettingsThemeDraft = AppTheme.Dark;
            harness.ViewModel.SettingsOverlayDurationSecondsDraft = "1.5";

            harness.ViewModel.SettingsSeekStepSecondsDraft = "1m ";
            Assert.Equal("1m ", harness.ViewModel.SettingsSeekStepSecondsDraft);
            harness.ViewModel.SettingsSeekStepSecondsDraft = "1m 30s";
            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.ApplySettingsForTestsAsync());

            Settings current = Assert.IsType<Settings>(harness.ViewModel.CurrentSettings);
            Assert.Equal(90, current.Hotkeys.Media.SeekStepSeconds);
            Assert.Equal(90, harness.SettingsService.LoadSettings().Hotkeys.Media.SeekStepSeconds);
            Assert.Equal("1m 30s", harness.ViewModel.SettingsSeekStepSecondsDraft);
        });
    }

    [Fact]
    public void ApplySettingsAsync_AllowsBlankVolumeStep_WhenCorrespondingHotkeysAreCleared()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);

            Settings cached = BuildCachedSettings();
            cached.Hotkeys.Volume.MasterUp = "Alt+WheelUp";
            cached.Hotkeys.Volume.MasterDown = "Alt+WheelDown";
            cached.Hotkeys.Volume.MicUp = "Alt+Home";
            cached.Hotkeys.Volume.MicDown = "Alt+End";
            cached.Hotkeys.Volume.MasterVolumeStepPercent = 7;
            cached.Hotkeys.Volume.MicVolumeStepPercent = 9;
            harness.SetCachedSettings(cached);
            harness.SettingsService.SaveSettings(cached);

            harness.ViewModel.SettingsRunAtStartupDraft = cached.Startup.Enabled;
            harness.ViewModel.SettingsThemeDraft = AppTheme.Dark;
            harness.ViewModel.SettingsOverlayDurationSecondsDraft = "1.5";
            harness.ViewModel.SettingsMasterVolumeUpHotkeyDraft = string.Empty;
            harness.ViewModel.SettingsMasterVolumeDownHotkeyDraft = string.Empty;
            harness.ViewModel.SettingsMicVolumeUpHotkeyDraft = string.Empty;
            harness.ViewModel.SettingsMicVolumeDownHotkeyDraft = string.Empty;
            harness.ViewModel.SettingsMasterVolumeStepPercentDraft = string.Empty;
            harness.ViewModel.SettingsMicVolumeStepPercentDraft = string.Empty;

            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.ApplySettingsForTestsAsync());

            Settings current = Assert.IsType<Settings>(harness.ViewModel.CurrentSettings);
            Assert.Equal(string.Empty, current.Hotkeys.Volume.MasterUp);
            Assert.Equal(string.Empty, current.Hotkeys.Volume.MasterDown);
            Assert.Equal(string.Empty, current.Hotkeys.Volume.MicUp);
            Assert.Equal(string.Empty, current.Hotkeys.Volume.MicDown);
            Assert.Equal(7, current.Hotkeys.Volume.MasterVolumeStepPercent);
            Assert.Equal(9, current.Hotkeys.Volume.MicVolumeStepPercent);
            Assert.DoesNotContain(
                harness.Messages.WarningMessages,
                entry => entry.message.Contains("Volume step values must be whole numbers between 1 and 100.", StringComparison.Ordinal));
        });
    }

    [Fact]
    public void ApplySettingsAsync_Aborts_WhenStartupRegistryUpdateFails()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);

            Settings cached = BuildCachedSettings();
            cached.Startup.Enabled = false;
            harness.SetCachedSettings(cached);
            harness.SettingsService.SaveSettings(cached);
            AppViewModel.TryApplyStartupChangeOverrideForTests = static (_, _) => false;

            harness.ViewModel.SettingsShowAudioStatusHotkeyDraftCapture.LoadFromString("Scroll");

            harness.ViewModel.SettingsRunAtStartupDraft = true;
            harness.ViewModel.SettingsThemeDraft = AppTheme.Dark;
            harness.ViewModel.SettingsOverlayDurationSecondsDraft = "1.5";

            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.ApplySettingsForTestsAsync());

            Settings current = Assert.IsType<Settings>(harness.ViewModel.CurrentSettings);
            Assert.False(current.Startup.Enabled);
            Assert.Equal(AppTheme.System, current.App.Theme);

            Settings persisted = harness.SettingsService.LoadSettings();
            Assert.False(persisted.Startup.Enabled);
            Assert.Equal(AppTheme.System, persisted.App.Theme);

            Assert.False(harness.ViewModel.IsApplyingSettings);
            Assert.False(harness.ViewModel.RunAtStartup);
            Assert.Equal(HotkeyWarningKind.Standalone, harness.ViewModel.SettingsShowAudioStatusHotkeyDraftCapture.WarningKind);
            Assert.Contains(
                harness.Messages.ErrorMessages,
                entry => string.Equals(entry.message,
                    "Failed to apply settings.\n\nFailed to update startup registration.", StringComparison.Ordinal));
        });
    }

    [Fact]
    public void RunRoutineFromTrayAsync_ReportsMissingConfiguredApplication()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(_workspace, Dispatcher.CurrentDispatcher, allowBackgroundWork: true);

            Settings cached = BuildCachedSettings();
            cached.Routines = new RoutinesSettings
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
                        TriggerAppPath = @"C:\Apps\DefinitelyMissing\Missing.exe",
                        ShowInTrayMenu = true,
                        RouteToApplication = true
                    }
                ]
            };
            harness.SetCachedSettings(cached);

            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.RunRoutineFromTrayAsync("routine-1"));

            Assert.Contains(harness.OverlayMessages, message => message.header == "Application not running");
        });
    }

    [Fact]
    public void ResetPerAppAudioRoutingAsync_ResetsAssignmentsAndShowsSuccess()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            var resetter = new FakePerAppAudioRoutingResetter
            {
                Result = new PerAppAudioRoutingResetResult(Success: true, HadAssignments: true)
            };
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, resetter, allowBackgroundWork: true);
            harness.Messages.YesNoResponse = AppDialogResult.Confirmed;

            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.ResetPerAppAudioRoutingForTestsAsync());

            Assert.Equal(1, resetter.ResetAllCalls);
            AppDialogRequest confirmation = Assert.Single(harness.Messages.Requests, request => !request.IsAcknowledgement);
            Assert.Equal(AppDialogResult.Declined, Assert.Single(confirmation.Actions, action => action.IsDefault).Result);
            Assert.Contains(
                harness.Messages.SuccessMessages,
                entry => entry.caption == DialogText.Captions.ResetPerAppAudio &&
                         entry.message.Contains("Per-application audio assignments were reset.", StringComparison.Ordinal));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResetPerAppAudioRouting_DoesNotRunWhenAdmissionClosesDuringConfirmation(bool preparingUpdate)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            var resetter = new FakePerAppAudioRoutingResetter();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, resetter, allowBackgroundWork: true);
            var confirmation = new TaskCompletionSource<AppDialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            harness.Messages.PendingConfirmation = confirmation.Task;
            Task reset = harness.ViewModel.ResetPerAppAudioRoutingForTestsAsync();
            Assert.Single(harness.Messages.YesNoMessages);
            if (preparingUpdate) harness.ViewModel.SetUpdatePreparationBlocked(true);
            else harness.ViewModel.BeginRuntimeShutdown();
            confirmation.SetResult(AppDialogResult.Confirmed);
            TestPrivateAccess.RunTaskOnDispatcher(reset);
            Assert.Equal(0, resetter.ResetAllCalls);
            Assert.Empty(harness.Messages.SuccessMessages);
            Assert.Empty(harness.Messages.ErrorMessages);
        });
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void ResetPerAppAudioRouting_WaitsForRoutingAndOverridesExistingLeasesOnlyOnSuccess(bool cli, bool succeeds)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            var resetter = new FakePerAppAudioRoutingResetter { Result = new(succeeds, succeeds) };
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, resetter, allowBackgroundWork: true);
            var model = harness.ViewModel;
            var lifetime = TestPrivateAccess.GetField<RoutineRuntimeCoordinator>(model, "_routineRuntime").Lifetime;
            var routine = new AudioRoutine
            {
                Id = "audio-reset",
                RouteToApplication = true,
                TargetAppPath = @"C:\Tools\Player.exe",
                OutputDeviceId = "out",
                InputDeviceId = "in",
            };
            var lease = lifetime.RegisterLease(routine, 42, false, false, false)!.Value.Lease;
            var restoringLease = lifetime.RegisterLease(routine, 43, true, true, false)!.Value.Lease;
            restoringLease = lifetime.RemoveLease(restoringLease.LeaseKey, retainForRestore: true)!;
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task activeRouting = lifetime.ApplyRoutingAsync(() => true, () => release.Task);
            harness.Messages.YesNoResponse = AppDialogResult.Confirmed;
            try
            {
                Task reset = cli ? model.ResetPerAppAudioRoutingFromCliAsync(true, TestContext.Current.CancellationToken)
                    : model.ResetPerAppAudioRoutingForTestsAsync();
                Assert.False(reset.IsCompleted);
                Assert.Equal(0, resetter.ResetAllCalls);
                Task<bool> queuedRouting = lifetime.ApplyRoutingAsync(() => lifetime.IsLeaseCurrent(lease), () => Task.FromResult(true));
                release.SetResult(true);
                TestPrivateAccess.RunTaskOnDispatcher(Task.WhenAll(activeRouting, reset, queuedRouting));

                Assert.Equal(1, resetter.ResetAllCalls);
                var current = Assert.Single(lifetime.GetLeases());
                Assert.Equal(succeeds, current.OutputManuallyOverridden);
                Assert.Equal(succeeds, current.InputManuallyOverridden);
                Assert.Equal(!succeeds, queuedRouting.GetAwaiter().GetResult());
                Assert.Equal(succeeds ? (0, 0) : (1, 1), lifetime.PendingLeaseCounts);
                Assert.Equal((!succeeds, !succeeds), lifetime.GetOwnedRoutingResetFlows(restoringLease, true, true));
            }
            finally { release.TrySetResult(true); }
        });
    }

    [Fact]
    public void StartupConfigurationWarnings_UseAvailabilityOnlyForCompleteInventories()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);
            var model = harness.ViewModel;
            var settings = new Settings();
            settings.Hotkeys.App.ToggleAppVisibility = "BadKey";
            settings.DeviceSwitching.Output.CycleDevices.Add(new CycleDevice { Id = "out", Name = "Headphones" });
            settings.DeviceSwitching.Input.CycleDevices.Add(new CycleDevice { Id = "in", Name = "Microphone" });
            TestPrivateAccess.InvokeNonPublic(model, "ApplyAvailableDeviceInventory",
                new AudioDeviceInventory([], isComplete: false), new AudioDeviceInventory([]));

            harness.SetCachedSettings(settings);
            var warnings = model.GetStartupConfigurationWarnings(settings, includeDeviceAvailability: true);
            Assert.Contains(warnings, warning => warning.Code == "input-cycle-disconnected-devices");
            Assert.DoesNotContain(warnings, warning => warning.Code == "output-cycle-disconnected-devices");
            var (_, output) = model.GetConfigValidationFromCli(jsonOutput: false);
            Assert.Contains("Microphone", output, StringComparison.Ordinal);
            Assert.DoesNotContain("Headphones", output, StringComparison.Ordinal);
            var remaining = Assert.Single(model.GetStartupConfigurationWarnings(settings, includeDeviceAvailability: false));
            Assert.StartsWith("invalid-hotkey-", remaining.Code, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void ApplySettingsAsync_PreservesExistingRoutines()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);

            Settings cached = BuildCachedSettings();
            cached.Routines = new RoutinesSettings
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
                        UsesApplicationTrigger = true,
                        TriggerAppPath = @"C:\Apps\Spotify\Spotify.exe",
                        ShowInTrayMenu = true,
                    }
                ]
            };
            harness.SetCachedSettings(cached);

            harness.ViewModel.SettingsRunAtStartupDraft = cached.Startup.Enabled;
            harness.ViewModel.SettingsThemeDraft = AppTheme.Dark;
            harness.ViewModel.SettingsOverlayDurationSecondsDraft = "1.5";

            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.ApplySettingsForTestsAsync());

            Settings current = Assert.IsType<Settings>(harness.ViewModel.CurrentSettings);
            AudioRoutine preserved = Assert.Single(current.Routines.Items);
            Assert.Equal("routine-1", preserved.Id);
            Assert.True(preserved.UsesApplicationTrigger);
            Assert.Equal(@"C:\Apps\Spotify\Spotify.exe", preserved.TriggerAppPath);
            Assert.True(preserved.ShowInTrayMenu);
        });
    }

    [Fact]
    public void SaveSettingsAsync_LogsPostSaveFailure_ButStillCompletesSaveFlow()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var loggerScope = new TestLoggerScope(nameof(AppViewModelInteractionTests), "save-post-failed.log", LogLevel.Error);
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, logger: loggerScope.Logger, allowBackgroundWork: true);

            Settings cached = BuildCachedSettings();
            harness.SetCachedSettings(cached);
            harness.SettingsService.SaveSettings(cached);
            AudioDeviceService.SetMicrophoneMuteOverrideForTests = static _ => throw new InvalidOperationException("simulated-post-save-mute-failure");

            harness.ViewModel.Hotkey.LoadFromString("Ctrl+Alt+S");
            harness.ViewModel.OverlayDurationSecondsText = "2.5";

            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.SaveSettingsForTestsAsync());
            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.WaitForQueuedBackgroundTasksForTestsAsync());

            Settings current = Assert.IsType<Settings>(harness.ViewModel.CurrentSettings);
            Settings persisted = harness.SettingsService.LoadSettings();

            Assert.Equal("Ctrl+Alt+S", current.DeviceSwitching.Output.SwitchHotkey);
            Assert.Equal("Ctrl+Alt+S", persisted.DeviceSwitching.Output.SwitchHotkey);
            Assert.True(harness.ViewModel.ShowBalloonAfterSave);
            Assert.False(harness.ViewModel.IsSaving);
            Assert.True(harness.Messages.SuccessMessages.Count + harness.Messages.WarningMessages.Count > 0);

            string logText = loggerScope.DisposeAndReadLogText();
            Assert.Contains("save-post-failed", logText, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void SaveSettingsAsync_AppliesEndpointMuteStateAwayFromDispatcher()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, allowBackgroundWork: true);

            Settings cached = BuildCachedSettings();
            harness.SetCachedSettings(cached);
            harness.SettingsService.SaveSettings(cached);

            int dispatcherThreadId = Environment.CurrentManagedThreadId;
            int microphoneThreadId = 0;
            int playbackThreadId = 0;
            AudioDeviceService.SetMicrophoneMuteOverrideForTests = _ =>
                Volatile.Write(ref microphoneThreadId, Environment.CurrentManagedThreadId);
            AudioDeviceService.SetPlaybackMuteOverrideForTests = _ =>
                Volatile.Write(ref playbackThreadId, Environment.CurrentManagedThreadId);

            harness.ViewModel.Hotkey.LoadFromString("Ctrl+Alt+S");
            harness.ViewModel.OverlayDurationSecondsText = "2.5";

            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.SaveSettingsForTestsAsync());
            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.WaitForQueuedBackgroundTasksForTestsAsync());

            Assert.NotEqual(0, Volatile.Read(ref microphoneThreadId));
            Assert.NotEqual(0, Volatile.Read(ref playbackThreadId));
            Assert.NotEqual(dispatcherThreadId, Volatile.Read(ref microphoneThreadId));
            Assert.NotEqual(dispatcherThreadId, Volatile.Read(ref playbackThreadId));
        });
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public void RunAtStartup_RestoresRegistration_WhenSettingsPersistenceFails(bool useScheduledTask, bool initiallyEnabled, bool saveImmediately)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var loggerScope = TestLoggerScope.CreateFileBacked(nameof(AppViewModelInteractionTests), "startup-rollback.log", LogLevel.Trace);
            const string registryPath = "SOFTWARE\\AudioPilot.Tests\\StartupRollback";
            const string registryValueName = "AudioPilotTest";
            var registry = new InMemoryUserRegistryAccessor();
            var taskStore = new InMemoryStartupTaskStore();
            var startup = new StartupService(registryPath, registryValueName, loggerScope.Logger, registry, taskStore: taskStore);
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, logger: loggerScope.Logger,
                startupService: startup, allowBackgroundWork: true);

            Settings cached = BuildCachedSettings();
            cached.Startup.Enabled = initiallyEnabled;
            cached.Startup.UseTaskScheduler = useScheduledTask;
            harness.SetCachedSettings(cached);
            harness.SettingsService.SaveSettings(cached);
            harness.ViewModel.RunAtStartup = initiallyEnabled;
            if (initiallyEnabled) startup.AddToStartup(useScheduledTask: useScheduledTask);
            string? originalTask = taskStore.Xml;
            object? originalRun = registry.GetValue(registryPath, registryValueName);
            string settingsPath = harness.SettingsService.GetSettingsPath();
            harness.SettingsService.OverrideWriteTargetsForTests(settingsPath, Path.Combine(_workspace.Root, "<>invalid-fallback", "settings.json"));
            using var lockedSettings = File.Open(settingsPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            harness.ViewModel.SetIsInitializingForTests(false);

            harness.ViewModel.RunAtStartup = !initiallyEnabled;
            if (saveImmediately) TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.SaveSettingsForTestsAsync());
            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.WaitForQueuedBackgroundTasksForTestsAsync());

            Assert.Equal(originalRun, registry.GetValue(registryPath, registryValueName));
            Assert.Equal(originalTask, taskStore.Xml);
            Assert.Equal(saveImmediately ? !initiallyEnabled : initiallyEnabled, harness.ViewModel.RunAtStartup);
            Assert.Equal(saveImmediately ? !initiallyEnabled : initiallyEnabled, harness.ViewModel.SettingsRunAtStartupDraft);
            Assert.Equal(initiallyEnabled, harness.SettingsService.LoadSettings().Startup.Enabled);
            Assert.NotEmpty(harness.Messages.ErrorMessages);

            string logText = loggerScope.DisposeAndReadLogText();
            Match opIdMatch = MyRegex().Match(logText);
            Assert.True(opIdMatch.Success, logText);
            string opId = opIdMatch.Groups[1].Value;
            Assert.Contains($"startup-registration-failed | opId={opId} rollbackSucceeded=True", logText, StringComparison.Ordinal);
            if (!saveImmediately) Assert.Contains($"startup-toggle-failed | opId={opId}", logText, StringComparison.Ordinal);
            Assert.DoesNotContain("startup-toggle-applied", logText, StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void RunAtStartup_CommitsRegistration_WithOrWithoutAnExistingSettingsFile(bool useScheduledTask, bool settingsExist)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            var registry = new InMemoryUserRegistryAccessor();
            var startup = new StartupService("SOFTWARE\\AudioPilot.Tests\\FirstRunStartup", "AudioPilotTest", Logger.Instance,
                registry, taskStore: new InMemoryStartupTaskStore());
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, startupService: startup, allowBackgroundWork: true);
            Settings cached = BuildCachedSettings();
            cached.Startup.Enabled = false;
            cached.Startup.UseTaskScheduler = useScheduledTask;
            harness.SetCachedSettings(cached);
            if (settingsExist) harness.SettingsService.SaveSettings(cached);
            harness.ViewModel.SetIsInitializingForTests(false);

            harness.ViewModel.RunAtStartup = true;
            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.WaitForQueuedBackgroundTasksForTestsAsync());

            Assert.True(startup.IsInStartupWithValidPath(useScheduledTask: useScheduledTask));
            Assert.True(harness.ViewModel.RunAtStartup);
            Assert.Equal(settingsExist, harness.SettingsService.SettingsFileExists());
            if (settingsExist) Assert.True(harness.SettingsService.LoadSettings().Startup.Enabled);
            Assert.Empty(harness.Messages.ErrorMessages);

            if (!settingsExist)
            {
                registry.ThrowOnAccess = true;
                harness.ViewModel.RunAtStartup = false;
                TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.WaitForQueuedBackgroundTasksForTestsAsync());
                registry.ThrowOnAccess = false;

                Assert.True(harness.ViewModel.RunAtStartup);
                Assert.True(harness.ViewModel.SettingsRunAtStartupDraft);
                Assert.True(startup.IsInStartupWithValidPath(useScheduledTask: useScheduledTask));
                Assert.False(harness.SettingsService.SettingsFileExists());
                Assert.NotEmpty(harness.Messages.ErrorMessages);
            }
        });
    }

    [Fact]
    public void RunAtStartup_SkipsSupersededToggle_AfterWaitingForSettingsWriteLock()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            var taskStore = new InMemoryStartupTaskStore();
            var startup = new StartupService("SOFTWARE\\AudioPilot.Tests\\StaleStartup", "AudioPilotTest", Logger.Instance,
                new InMemoryUserRegistryAccessor(), taskStore: taskStore);
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, startupService: startup, allowBackgroundWork: true);
            Settings cached = BuildCachedSettings();
            cached.Startup.Enabled = false;
            cached.Startup.UseTaskScheduler = true;
            harness.SetCachedSettings(cached);
            harness.SettingsService.SaveSettings(cached);
            harness.ViewModel.SetIsInitializingForTests(false);
            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.EnterSettingsWriteLockForTestsAsync());
            var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            harness.ViewModel.StartupToggleSettingsWriteWaitingForTests = waiting;
            try
            {
                harness.ViewModel.RunAtStartup = true;
                TestPrivateAccess.RunTaskOnDispatcher(waiting.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
                harness.ViewModel.RunAtStartup = false;
            }
            finally
            {
                harness.ViewModel.StartupToggleSettingsWriteWaitingForTests = null;
                harness.ViewModel.ReleaseSettingsWriteLockForTests();
            }
            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.WaitForQueuedBackgroundTasksForTestsAsync());

            Assert.Equal(0, taskStore.WriteCount);
            Assert.False(harness.SettingsService.LoadSettings().Startup.Enabled);
            Assert.False(harness.ViewModel.RunAtStartup);
            Assert.Empty(harness.Messages.ErrorMessages);
        });
    }

    [Fact]
    public void SaveSettingsAsync_ShowsWarning_AndSkipsSave_WhenOverlayDurationIsInvalid()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);

            Settings cached = BuildCachedSettings();
            harness.SetCachedSettings(cached);
            harness.SettingsService.SaveSettings(cached);

            harness.ViewModel.Hotkey.LoadFromString("Ctrl+Alt+S");
            harness.ViewModel.OverlayDurationSecondsText = "999";

            TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.SaveSettingsForTestsAsync());

            Settings current = Assert.IsType<Settings>(harness.ViewModel.CurrentSettings);
            Assert.Equal(cached.Overlay.DurationSeconds, current.Overlay.DurationSeconds);

            Settings persisted = harness.SettingsService.LoadSettings();
            Assert.Equal(cached.Overlay.DurationSeconds, persisted.Overlay.DurationSeconds);
            Assert.False(harness.ViewModel.IsSaving);
            Assert.Contains(
                harness.Messages.WarningMessages,
                entry => entry.caption == DialogText.Captions.InvalidOverlayDuration &&
                         entry.message == DialogText.Messages.InvalidOverlayDuration);
        });
    }

    private AppViewModelHarnessBuilder.AppViewModelInteractionHarness CreateHarness(
        Dispatcher dispatcher,
        IPerAppAudioRoutingResetter? perAppAudioRoutingResetter = null,
        Logger? logger = null,
        StartupService? startupService = null,
        bool allowBackgroundWork = false,
        TimeProvider? settingsFeedbackTimeProvider = null,
        TimeProvider? autoSaveTimeProvider = null)
    {
        return AppViewModelHarnessBuilder.CreateInteractionHarness(
            _workspace,
            dispatcher,
            perAppAudioRoutingResetter,
            logger,
            startupService,
            allowBackgroundWork,
            settingsFeedbackTimeProvider: settingsFeedbackTimeProvider,
            autoSaveTimeProvider: autoSaveTimeProvider);
    }

    private static void CompleteAutoSave(AppViewModel model, ManualTimeProvider clock, bool assertDeadline = false)
    {
        Task pending = model.WaitForQueuedBackgroundTasksForTestsAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!pending.IsCompleted)
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
            Task timer = clock.WaitForActiveTimerAsync(wait.Token);
            TestPrivateAccess.RunTaskOnDispatcher(Task.WhenAny(pending, timer).WaitAsync(deadline.Token));
            if (pending.IsCompleted)
            {
                wait.Cancel();
                try { timer.GetAwaiter().GetResult(); } catch (OperationCanceledException) when (wait.IsCancellationRequested) { }
                break;
            }
            timer.GetAwaiter().GetResult();
            int milliseconds = RuntimeTuningConfig.AutoSaveDebounceMs;
            if (assertDeadline)
            {
                clock.Advance(TimeSpan.FromMilliseconds(milliseconds - 1));
                Assert.False(pending.IsCompleted);
                clock.Advance(TimeSpan.FromMilliseconds(1));
            }
            else clock.Advance(TimeSpan.FromMilliseconds(milliseconds));
        }
        pending.GetAwaiter().GetResult();
    }

    private static void EnsureApplication()
    {
        TestExecutionGuards.EnsureSharedWpfApplication();
    }

    private static Settings BuildCachedSettings()
    {
        return new Settings
        {
            SchemaVersion = Settings.CurrentSchemaVersion,
            DeviceSwitching = new DeviceSwitchingSettings
            {
                Output = new DeviceSwitchingOutputSettings
                {
                    CycleDevices =
                    [
                        new CycleDevice { Id = "out-old-1", Name = "Old Speakers", DisplayOrder = 1 },
                        new CycleDevice { Id = "out-old-2", Name = "Old Headset", DisplayOrder = 2 }
                    ],
                    SwitchRoles = ["Multimedia", "Communications"],
                    HotkeysEnabled = true,
                    SwitchHotkey = "Ctrl+Alt+O",
                    ReverseSwitchHotkey = "Ctrl+Alt+Shift+O"
                },
                Input = new DeviceSwitchingInputSettings
                {
                    CycleDevices =
                    [
                        new CycleDevice { Id = "in-old-1", Name = "Old Mic", DisplayOrder = 1 },
                        new CycleDevice { Id = "in-old-2", Name = "Backup Mic", DisplayOrder = 2 }
                    ],
                    SwitchRoles = ["Multimedia", "Communications"],
                    HotkeysEnabled = true,
                    SwitchHotkey = "Ctrl+Alt+I",
                    ReverseSwitchHotkey = "Ctrl+Alt+Shift+I"
                }
            },
            Hotkeys = new HotkeysSettings
            {
                App = new HotkeysAppSettings
                {
                    ToggleAppVisibility = "Ctrl+Alt+H"
                },
                Media = new HotkeysMediaSettings
                {
                    PlayPause = "Ctrl+Alt+P",
                    NextTrack = "Ctrl+Alt+.",
                    PreviousTrack = "Ctrl+Alt+,"
                },
                Mute = new HotkeysMuteSettings
                {
                    Mic = string.Empty,
                    Sound = string.Empty,
                    Deafen = string.Empty
                },
                Listen = new HotkeysListenSettings
                {
                    ListenToInput = string.Empty,
                    MonitorOutputDeviceId = string.Empty
                },
                Volume = new HotkeysVolumeSettings
                {
                    MasterVolumeStepPercent = 0,
                    MicVolumeStepPercent = 101
                }
            },
            Overlay = new OverlaySettings
            {
                Enabled = true,
                Position = OverlayPosition.BottomRight,
                DurationSeconds = 2.0
            },
            App = new() { Theme = AppTheme.System, AutoScrollToMixerOnRestore = true },
            Startup = new() { Enabled = false },
            Diagnostics = new() { DeviceReferenceFileMode = DeviceReferenceFileMode.Off, LogLevel = "Info" }
        };
    }

    private static void ReplaceCollection<T>(ObservableCollection<T> collection, params T[] items)
    {
        collection.Clear();
        foreach (T item in items)
        {
            collection.Add(item);
        }
    }

    private static void WaitForQueuedBackgroundTasks(AppViewModel viewModel)
    {
        TestPrivateAccess.RunTaskOnDispatcher(viewModel.WaitForQueuedBackgroundTasksForTestsAsync());
    }

    public void Dispose()
    {
        AppViewModel.ResetTestHooks();
        AudioDeviceService.ResetTestHooks();
        _workspace.Dispose();
    }

    [GeneratedRegex(@"opId=(startup-registry:[0-9a-f]{32})", RegexOptions.CultureInvariant)]
    private static partial Regex MyRegex();
}
