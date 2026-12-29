using System.Collections.Specialized;
using System.Reflection;
using System.Text.Json;
using System.Windows.Threading;
using AudioPilot.Constants;
using AudioPilot.Models;
using AudioPilot.Services.Speech;
using AudioPilot.Tests.Helpers;
using AudioPilot.Tests.TestDoubles;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.ViewModels;

public sealed partial class AppViewModelInteractionTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void QueuedSettingsAutoSaveSurvivesManualSaveOnAnotherTab(bool routines)
    {
        using var clock = new ManualTimeProvider();
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, allowBackgroundWork: true, autoSaveTimeProvider: clock);
            var model = harness.ViewModel;
            var cached = new Settings();
            cached.App.AutoSaveEnabled = true;
            cached.Hotkeys.App.ToggleAppVisibility = string.Empty;
            harness.SetCachedSettings(cached);
            harness.SettingsService.SaveSettings(cached);
            model.SettingsOverlayDurationSecondsDraft = "3.5";

            TestPrivateAccess.RunTaskOnDispatcher(model.EnterSettingsWriteLockForTestsAsync());
            Task save;
            try
            {
                save = routines ? model.SaveRoutinesAsync() : model.SaveSettingsForTestsAsync();
                Assert.False(save.IsCompleted);
                CompleteAutoSave(model, clock);
            }
            finally { model.ReleaseSettingsWriteLockForTests(); }

            TestPrivateAccess.RunTaskOnDispatcher(save.WaitAsync(TimeSpan.FromSeconds(10)));
            CompleteAutoSave(model, clock);
            Assert.Equal(3.5, harness.SettingsService.LoadSettings().Overlay.DurationSeconds);
            Assert.Empty(harness.Messages.ErrorMessages);
        });
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void ApplyPreservesNewerSwitchEnableEditsAndRegistration(bool output, bool initiallyEnabled)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);
            var model = harness.ViewModel;
            Settings saved = BuildCachedSettings();
            saved.DeviceSwitching.Output.HotkeysEnabled = initiallyEnabled;
            saved.DeviceSwitching.Input.HotkeysEnabled = initiallyEnabled;
            harness.SetCachedSettings(saved);
            harness.SettingsService.SaveSettings(saved);
            Assert.True(harness.Hotkeys.RegisterOutputSwitchHotkey(initiallyEnabled ? saved.DeviceSwitching.Output.SwitchHotkey : ""));
            Assert.True(harness.Hotkeys.RegisterInputSwitchHotkey(initiallyEnabled ? saved.DeviceSwitching.Input.SwitchHotkey : ""));
            TestPrivateAccess.RunTaskOnDispatcher(model.EnterSettingsWriteLockForTestsAsync());
            Task apply;
            try
            {
                apply = model.ApplySettingsForTestsAsync();
                Assert.True(model.IsApplyingSettings);
                if (output) model.OutputHotkeysEnabled = !initiallyEnabled;
                else model.InputHotkeysEnabled = !initiallyEnabled;
            }
            finally { model.ReleaseSettingsWriteLockForTests(); }
            TestPrivateAccess.RunTaskOnDispatcher(apply);
            Assert.Equal(!initiallyEnabled, output ? model.OutputHotkeysEnabled : model.InputHotkeysEnabled);
            Settings committed = harness.SettingsService.LoadSettings();
            Assert.Equal(initiallyEnabled, output ? committed.DeviceSwitching.Output.HotkeysEnabled : committed.DeviceSwitching.Input.HotkeysEnabled);
            Assert.Equal(TabSaveState.Unsaved, output ? model.OutputTabSaveState : model.InputTabSaveState);
            var registered = TestPrivateAccess.GetRegisteredHotkeys(harness.Hotkeys);
            Assert.Equal(!initiallyEnabled, registered.Any(entry => entry.Id == (output ? AppConstants.Hotkeys.OutputSwitchHotkeyId : AppConstants.Hotkeys.InputSwitchHotkeyId)));
            TestPrivateAccess.RunTaskOnDispatcher(model.SaveSettingsForTestsAsync());
            committed = harness.SettingsService.LoadSettings();
            Assert.Equal(!initiallyEnabled, output ? committed.DeviceSwitching.Output.HotkeysEnabled : committed.DeviceSwitching.Input.HotkeysEnabled);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SavingUnchangedRoutinesPreservesRowsAndSelection(bool multipleSelection)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);
            var model = harness.ViewModel;
            var saved = new Settings();
            saved.Hotkeys.App.ToggleAppVisibility = string.Empty;
            saved.Routines.Items.Add(new AudioRoutine { Id = "one", Name = "One", Enabled = false, OutputVolumePercent = 35, DisplayOrder = 1 });
            saved.Routines.Items.Add(new AudioRoutine { Id = "two", Name = "Two", Enabled = false, OutputVolumePercent = 45, DisplayOrder = 2 });
            harness.SetCachedSettings(saved);
            harness.SettingsService.SaveSettings(saved);
            model.ApplyRoutinesFromSettings(saved.Routines.Items);
            model.SelectedRoutineIndex = multipleSelection ? 0 : -1;
            var first = model.Routines[0];
            var second = model.Routines[1];
            if (multipleSelection)
            {
                model.SelectedRoutines.Add(first);
                model.SelectedRoutines.Add(second);
            }
            int resets = 0;
            model.Routines.CollectionChanged += (_, args) => { if (args.Action == NotifyCollectionChangedAction.Reset) resets++; };
            TestPrivateAccess.RunTaskOnDispatcher(model.SaveRoutinesAsync());
            Assert.Equal(0, resets);
            Assert.Same(first, model.Routines[0]);
            Assert.Same(second, model.Routines[1]);
            Assert.Equal(multipleSelection ? 2 : 0, model.SelectedRoutines.Count);
            Assert.Equal(multipleSelection ? 0 : -1, model.SelectedRoutineIndex);
            Assert.Equal(2, harness.SettingsService.LoadSettings().Routines.Items.Count);
            first.RestorePreviousAudioOnDeactivate = true;
            model.ApplyRoutinesFromSettings(saved.Routines.Items);
            Assert.Same(first, model.Routines[0]);
            Assert.False(first.RestorePreviousAudioOnDeactivate);
            Assert.Equal(multipleSelection ? 2 : 0, model.SelectedRoutines.Count);
        });
    }

    [Theory]
    [InlineData(false, "Ctrl + Alt + O", false)]
    [InlineData(true, "Ctrl + Alt + O", false)]
    [InlineData(false, "Alt+Ctrl+O", false)]
    [InlineData(true, "Alt+Ctrl+O", false)]
    [InlineData(false, "Ctrl+Alt+P", true)]
    [InlineData(true, "Ctrl+Alt+P", true)]
    public void SavedSwitchHotkeys_OnlySemanticChangesMarkTheCorrespondingTab(bool input, string displayed, bool changed)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);
            var saved = new Settings();
            if (input) saved.DeviceSwitching.Input.SwitchHotkey = "Ctrl + Alt + O";
            else saved.DeviceSwitching.Output.SwitchHotkey = "Ctrl + Alt + O";
            harness.SettingsService.SaveSettings(saved);
            harness.SetCachedSettings(harness.SettingsService.LoadSettings());
            var model = harness.ViewModel;
            (input ? model.InputHotkey : model.Hotkey).LoadFromString(displayed);
            typeof(AppViewModel).GetMethod("QueueSettingsFeedbackRefresh", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(model, null);
            TestPrivateAccess.RunTaskOnDispatcher(Dispatcher.CurrentDispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle).Task);
            Assert.Equal(changed ? TabSaveState.Unsaved : TabSaveState.None, input ? model.InputTabSaveState : model.OutputTabSaveState);
            Assert.Equal(TabSaveState.None, input ? model.OutputTabSaveState : model.InputTabSaveState);
        });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void PendingStartupAction_DoesNotShowManualSaveFeedbackOrHideDeviceEdits(bool enabled, bool deviceEdit)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);
            var saved = new Settings { Startup = new() { Enabled = !enabled } };
            harness.SetCachedSettings(saved);
            var model = harness.ViewModel;
            if (deviceEdit) model.InputCycleDevices.Add(new() { Id = "new-input", Name = "Example microphone" });
            model.RunAtStartup = enabled;
            TestPrivateAccess.RunTaskOnDispatcher(Dispatcher.CurrentDispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle).Task);
            Assert.Equal(enabled, model.SettingsRunAtStartupDraft);
            Assert.Equal(!enabled, TestPrivateAccess.GetField<Settings>(model, "_cachedSettings").Startup.Enabled);
            Assert.Equal(TabSaveState.None, model.OutputTabSaveState);
            Assert.Equal(deviceEdit ? TabSaveState.Unsaved : TabSaveState.None, model.InputTabSaveState);
            Assert.Equal(TabSaveState.None, model.SettingsTabSaveState);
            Assert.DoesNotContain("Run at startup", model.InputTabFeedbackText, StringComparison.Ordinal);
            if (deviceEdit) Assert.Contains("Device order", model.InputTabFeedbackText, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void RunAtStartupToggle_FlushesDuringShutdownEvenAfterBeginRuntimeShutdownWhenAutoSaveIsOff()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
            var saved = new Settings
            {
                App = new() { AutoSaveEnabled = false },
                Startup = new() { Enabled = false },
            };
            harness.SettingsService.SaveSettings(saved);
            harness.SetCachedSettings(harness.SettingsService.LoadSettings());

            var model = harness.ViewModel;
            model.RunAtStartup = true;
            model.BeginRuntimeShutdown();

            TestPrivateAccess.RunTaskOnDispatcher(model.FlushPendingAutoSaveForShutdownAsync("test-shutdown"));

            Settings persisted = harness.SettingsService.LoadSettings();
            Assert.True(persisted.Startup.Enabled);
            Assert.True(TestPrivateAccess.GetField<StartupService>(model, "_startup").IsInStartup());
        });
    }

    [Theory]
    [InlineData("device", false)]
    [InlineData("setting", false)]
    [InlineData("hotkey", false)]
    [InlineData("routine", false)]
    [InlineData("device", true)]
    [InlineData("setting", true)]
    [InlineData("hotkey", true)]
    [InlineData("routine", true)]
    public void ManualSavesConfirmInEitherAutoSaveMode_WhileOnlyManualModeMarksEdits(string edit, bool autoSave)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);
            var model = harness.ViewModel;
            var saved = new Settings();
            saved.App.AutoSaveEnabled = autoSave;
            saved.Hotkeys.App.ToggleAppVisibility = string.Empty;
            harness.SetCachedSettings(saved);
            harness.SettingsService.SaveSettings(saved);
            TestPrivateAccess.RunTaskOnDispatcher(model.SaveSettingsForTestsAsync());
            Assert.Equal(TabSaveState.Saved, model.OutputTabSaveState);
            if (edit == "device") model.InputCycleDevices.Add(new CycleDevice { Id = "new-input", Name = "New microphone" });
            else if (edit == "setting") model.SettingsOverlayDurationSecondsDraft = "3.5";
            else if (edit == "hotkey") model.SettingsShowCurrentTrackHotkeyDraft = "Ctrl+Alt+Shift+F11";
            else model.Routines.Add(new AudioRoutine { Id = "new", Name = "New routine", Enabled = false, OutputVolumePercent = 50 });
            TestPrivateAccess.RunTaskOnDispatcher(Dispatcher.CurrentDispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle).Task);
            Assert.Equal(TabSaveState.Saved, model.OutputTabSaveState);
            Assert.Equal(!autoSave && edit == "device" ? TabSaveState.Unsaved : TabSaveState.None, model.InputTabSaveState);
            Assert.Equal(!autoSave && edit is "setting" or "hotkey" ? TabSaveState.Unsaved : TabSaveState.None, model.SettingsTabSaveState);
            Assert.Equal(!autoSave && edit == "routine" ? TabSaveState.Unsaved : TabSaveState.None, model.RoutinesTabSaveState);
            if (!autoSave)
            {
                string tooltip = edit == "device" ? model.InputTabFeedbackText : edit == "routine" ? model.RoutinesTabFeedbackText : model.SettingsTabFeedbackText;
                Assert.Contains(edit switch { "device" => "Device order", "setting" => "Overlay duration", "hotkey" => "Current track hotkey", _ => "Added routines" }, tooltip, StringComparison.Ordinal);
            }
            TestPrivateAccess.RunTaskOnDispatcher(edit switch
            {
                "setting" or "hotkey" => model.ApplySettingsForTestsAsync(),
                "routine" => model.SaveRoutinesAsync(),
                _ => model.SaveSettingsForTestsAsync(),
            });
            TestPrivateAccess.RunTaskOnDispatcher(Dispatcher.CurrentDispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle).Task);
            Assert.All([model.OutputTabSaveState, model.InputTabSaveState, model.RoutinesTabSaveState, model.SettingsTabSaveState], state => Assert.NotEqual(TabSaveState.Unsaved, state));
            Assert.Equal(TabSaveState.Saved, edit switch
            {
                "setting" or "hotkey" => model.SettingsTabSaveState,
                "routine" => model.RoutinesTabSaveState,
                _ => model.InputTabSaveState,
            });
            Assert.True(TestPrivateAccess.GetField<DispatcherTimer>(model, "_settingsFeedbackTimer").IsEnabled);
            if (edit == "device") Assert.Contains("with warnings", model.InputTabFeedbackText, StringComparison.Ordinal);
            Assert.Empty(harness.Messages.ErrorMessages);
        });
    }

    [Fact]
    public void PendingSummaryTracksFurtherEdits_TruncatesAtThree_AndDropsRevertedChanges()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);
            var model = harness.ViewModel;
            var saved = new Settings();
            harness.SetCachedSettings(saved);
            string originalSeek = model.SettingsSeekStepSecondsDraft;
            model.SettingsOverlayDurationSecondsDraft = "3.5";
            TestPrivateAccess.RunTaskOnDispatcher(Dispatcher.CurrentDispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle).Task);
            Assert.Equal("Unsaved: Overlay duration.\nClick Apply settings to save.", model.SettingsTabFeedbackText);
            int tooltipChanges = 0;
            model.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(AppViewModel.SettingsTabFeedbackText)) tooltipChanges++; };
            model.SettingsMuteInputHotkeyDraft = "Ctrl+Alt+Shift+F11";
            TestPrivateAccess.RunTaskOnDispatcher(Dispatcher.CurrentDispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle).Task);
            Assert.Contains("Overlay duration, Input mute hotkey", model.SettingsTabFeedbackText, StringComparison.Ordinal);
            model.SettingsPlayAppSoundsDraft = false;
            model.SettingsOverlayEnabledDraft = false;
            model.SettingsSeekStepSecondsDraft = "invalid";
            TestPrivateAccess.RunTaskOnDispatcher(Dispatcher.CurrentDispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle).Task);
            Assert.Equal("Unsaved: Overlay enabled, App sounds, Overlay duration, and 2 more.\nClick Apply settings to save.", model.SettingsTabFeedbackText);
            model.SettingsOverlayDurationSecondsDraft = saved.Overlay.DurationSeconds.ToString("G");
            model.SettingsOverlayEnabledDraft = saved.Overlay.Enabled;
            model.SettingsPlayAppSoundsDraft = saved.App.PlayAppSounds;
            model.SettingsSeekStepSecondsDraft = originalSeek;
            TestPrivateAccess.RunTaskOnDispatcher(Dispatcher.CurrentDispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle).Task);
            Assert.Equal("Unsaved: Input mute hotkey.\nClick Apply settings to save.", model.SettingsTabFeedbackText);
            Assert.True(tooltipChanges >= 3);
            model.SettingsMuteInputHotkeyDraft = saved.Hotkeys.Mute.Input;
            TestPrivateAccess.RunTaskOnDispatcher(Dispatcher.CurrentDispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle).Task);
            Assert.Empty(model.SettingsTabFeedbackText);
            Assert.All([model.OutputTabSaveState, model.InputTabSaveState, model.RoutinesTabSaveState, model.SettingsTabSaveState], state => Assert.NotEqual(TabSaveState.Unsaved, state));
        });
    }

    [Fact]
    public void PendingSummariesScopeSwitchEnablementAndReverseHotkeysToTheirEditors()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);
            var model = harness.ViewModel;
            var saved = new Settings();
            saved.Hotkeys.App.ToggleAppVisibility = string.Empty;
            harness.SetCachedSettings(saved);
            harness.SettingsService.SaveSettings(saved);
            model.OutputHotkeysEnabled = false;
            TestPrivateAccess.RunTaskOnDispatcher(Dispatcher.CurrentDispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle).Task);
            Assert.Contains("Hotkeys enabled", model.OutputTabFeedbackText, StringComparison.Ordinal);
            Assert.Empty(model.InputTabFeedbackText);
            model.OutputHotkeysEnabled = true;
            model.OutputReverseHotkey.LoadFromString("Ctrl+Alt+Shift+F11");
            TestPrivateAccess.RunTaskOnDispatcher(Dispatcher.CurrentDispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle).Task);
            Assert.Equal("Unsaved: Reverse output hotkey.\nClick Apply settings to save.", model.SettingsTabFeedbackText);
            Assert.Empty(model.OutputTabFeedbackText);
            TestPrivateAccess.RunTaskOnDispatcher(model.ApplySettingsForTestsAsync());
            Assert.Equal("Ctrl+Alt+Shift+F11", harness.SettingsService.LoadSettings().DeviceSwitching.Output.ReverseSwitchHotkey);
            Assert.All([model.OutputTabSaveState, model.InputTabSaveState, model.RoutinesTabSaveState, model.SettingsTabSaveState], state => Assert.NotEqual(TabSaveState.Unsaved, state));
        });
    }

    [Fact]
    public void PendingRoutineSummaryDistinguishesListAndOptionChanges()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);
            var model = harness.ViewModel;
            var saved = new Settings();
            saved.DeviceSwitching.Output.SwitchHotkey = null!;
            saved.Routines.Items = [new AudioRoutine { Id = "a", Name = "A", Enabled = false, OutputVolumePercent = 10 },
                new AudioRoutine { Id = "b", Name = "B", Enabled = false, OutputVolumePercent = 20 },
                new AudioRoutine { Id = "c", Name = "C", Enabled = false, OutputVolumePercent = 30 }];
            harness.SetCachedSettings(saved);
            model.ApplyRoutinesFromSettings(saved.Routines.Items);
            model.Routines[0].Name = "Edited";
            model.Routines.RemoveAt(1);
            model.Routines.Move(1, 0);
            model.Routines.Add(new AudioRoutine { Id = "d", Name = "D", Enabled = false, OutputVolumePercent = 40 });
            TestPrivateAccess.RunTaskOnDispatcher(Dispatcher.CurrentDispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle).Task);
            Assert.Equal("Unsaved: Added routines, Removed routines, Routine order, and 1 more.\nClick Save routines to save.", model.RoutinesTabFeedbackText);
            Assert.Empty(model.OutputTabFeedbackText);
            model.Routines.Clear();
            foreach (AudioRoutine routine in saved.Routines.Items) model.Routines.Add(routine.Clone());
            TestPrivateAccess.RunTaskOnDispatcher(Dispatcher.CurrentDispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle).Task);
            Assert.Empty(model.RoutinesTabFeedbackText);
        });
    }

    [Fact]
    public void SaveConfirmationExpires_RepeatedMessagesRestart_AndUnsavedEditsSurviveExpiry()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var clock = new ManualTimeProvider();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, settingsFeedbackTimeProvider: clock);
            var model = harness.ViewModel;
            var saved = new Settings();
            saved.Hotkeys.App.ToggleAppVisibility = string.Empty;
            harness.SetCachedSettings(saved);
            harness.SettingsService.SaveSettings(saved);
            var reportMethod = typeof(AppViewModel).GetMethod("CaptureDiagnosticsReport", BindingFlags.Instance | BindingFlags.NonPublic)!;
            TestPrivateAccess.SetField(model, "_lastSettingsWriteTime", DateTime.FromFileTime(0));
            Assert.Null(Assert.IsType<DiagnosticsReport>(reportMethod.Invoke(model, null)).SettingsLastWritten);
            TestPrivateAccess.RunTaskOnDispatcher(model.SaveSettingsForTestsAsync());
            var timer = TestPrivateAccess.GetField<DispatcherTimer>(model, "_settingsFeedbackTimer");
            Assert.Equal(TimeSpan.FromSeconds(4), timer.Interval);
            Assert.True(timer.IsEnabled);
            var report = Assert.IsType<DiagnosticsReport>(reportMethod.Invoke(model, null));
            DateTime written = File.GetLastWriteTime(harness.SettingsService.GetSettingsPath());
            Assert.Equal(written, report.SettingsLastWritten);
            var expire = typeof(AppViewModel).GetMethod("SaveConfirmationTimer_Tick", BindingFlags.Instance | BindingFlags.NonPublic)!;
            clock.Advance(TimeSpan.FromSeconds(4));
            expire.Invoke(model, [timer, EventArgs.Empty]);
            Assert.All([model.OutputTabSaveState, model.InputTabSaveState, model.RoutinesTabSaveState, model.SettingsTabSaveState], state => Assert.NotEqual(TabSaveState.Saved, state));
            Assert.False(timer.IsEnabled);
            Assert.Equal(written, Assert.IsType<DiagnosticsReport>(reportMethod.Invoke(model, null)).SettingsLastWritten);
            TestPrivateAccess.RunTaskOnDispatcher(TestPrivateAccess.InvokeNonPublicTask(model, "ShowSettingsSaveFeedbackAsync", "Saved.", SettingsFeedbackTabs.Output | SettingsFeedbackTabs.Input));
            timer.Stop();
            TestPrivateAccess.RunTaskOnDispatcher(TestPrivateAccess.InvokeNonPublicTask(model, "ShowSettingsSaveFeedbackAsync", "Saved.", SettingsFeedbackTabs.Output | SettingsFeedbackTabs.Input));
            Assert.True(timer.IsEnabled);
            model.SettingsOverlayDurationSecondsDraft = "3.5";
            TestPrivateAccess.RunTaskOnDispatcher(Dispatcher.CurrentDispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle).Task);
            Assert.Equal(TabSaveState.Unsaved, model.SettingsTabSaveState);
            Assert.True(timer.IsEnabled);
            clock.Advance(TimeSpan.FromSeconds(4));
            expire.Invoke(model, [timer, EventArgs.Empty]);
            Assert.Equal(TabSaveState.Unsaved, model.SettingsTabSaveState);
            Assert.Equal(TabSaveState.None, model.OutputTabSaveState);
            Assert.False(timer.IsEnabled);
            model.SettingsOverlayDurationSecondsDraft = saved.Overlay.DurationSeconds.ToString("G");
            TestPrivateAccess.RunTaskOnDispatcher(Dispatcher.CurrentDispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle).Task);
            TestPrivateAccess.RunTaskOnDispatcher(TestPrivateAccess.InvokeNonPublicTask(model, "ShowSettingsSaveFeedbackAsync", "Saved.", SettingsFeedbackTabs.Output | SettingsFeedbackTabs.Input));
            Assert.True(timer.IsEnabled);
            TestPrivateAccess.RunTaskOnDispatcher(model.CleanupAsync());
            Assert.False(timer.IsEnabled);
        });
    }

    [Fact]
    public void AutoSaveKeepsTabFeedbackNeutralBeforeAndAfterItsCommit()
    {
        using var autoSaveClock = new ManualTimeProvider();
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, allowBackgroundWork: true, autoSaveTimeProvider: autoSaveClock);
            var model = harness.ViewModel;
            var saved = new Settings();
            saved.App.AutoSaveEnabled = true;
            saved.Hotkeys.App.ToggleAppVisibility = string.Empty;
            harness.SetCachedSettings(saved);
            harness.SettingsService.SaveSettings(saved);
            model.SettingsOverlayDurationSecondsDraft = "3.5";
            TestPrivateAccess.RunTaskOnDispatcher(Dispatcher.CurrentDispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle).Task);
            Assert.All([model.OutputTabSaveState, model.InputTabSaveState, model.RoutinesTabSaveState, model.SettingsTabSaveState], state => Assert.Equal(TabSaveState.None, state));
            TestPrivateAccess.RunTaskOnDispatcher(TestPrivateAccess.InvokeNonPublicTask(model, "RunAutoSaveAsync", "feedback"));
            CompleteAutoSave(model, autoSaveClock);
            TestPrivateAccess.RunTaskOnDispatcher(Dispatcher.CurrentDispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle).Task);
            Assert.All([model.OutputTabSaveState, model.InputTabSaveState, model.RoutinesTabSaveState, model.SettingsTabSaveState], state => Assert.Equal(TabSaveState.None, state));
            Assert.Equal(3.5, harness.SettingsService.LoadSettings().Overlay.DurationSeconds);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SaveConfirmationsKeepIndependentDeadlinesAndMessagesAcrossEditsAndRepeatedSaves(bool autoSave)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var clock = new ManualTimeProvider();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, settingsFeedbackTimeProvider: clock);
            var model = harness.ViewModel;
            var saved = new Settings();
            saved.App.AutoSaveEnabled = autoSave;
            saved.Hotkeys.App.ToggleAppVisibility = string.Empty;
            harness.SetCachedSettings(saved);
            harness.SettingsService.SaveSettings(saved);
            var tick = typeof(AppViewModel).GetMethod("SaveConfirmationTimer_Tick", BindingFlags.Instance | BindingFlags.NonPublic)!;

            TestPrivateAccess.RunTaskOnDispatcher(model.SaveSettingsForTestsAsync());
            string deviceMessage = model.OutputTabFeedbackText;
            var timer = TestPrivateAccess.GetField<DispatcherTimer>(model, "_settingsFeedbackTimer");
            clock.Advance(TimeSpan.FromSeconds(1));
            model.SettingsPlayAppSoundsDraft = !saved.App.PlayAppSounds;
            TestPrivateAccess.RunTaskOnDispatcher(Dispatcher.CurrentDispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle).Task);
            Assert.Equal(TimeSpan.FromSeconds(4), timer.Interval);
            Assert.Equal(0L, TestPrivateAccess.GetField<long?>(model, "_settingsFeedbackTimerSavedAt"));

            clock.Advance(TimeSpan.FromSeconds(1));
            TestPrivateAccess.RunTaskOnDispatcher(model.ApplySettingsForTestsAsync());
            string settingsMessage = model.SettingsTabFeedbackText;
            Assert.Equal(deviceMessage, model.OutputTabFeedbackText);
            Assert.Contains("applied", settingsMessage, StringComparison.Ordinal);
            clock.Advance(TimeSpan.FromSeconds(1));
            TestPrivateAccess.RunTaskOnDispatcher(model.SaveRoutinesAsync());
            Assert.Equal(settingsMessage, model.SettingsTabFeedbackText);
            Assert.Empty(model.InputTabFeedbackText);

            clock.Advance(TimeSpan.FromSeconds(1));
            tick.Invoke(model, [timer, EventArgs.Empty]);
            Assert.Equal(TabSaveState.None, model.OutputTabSaveState);
            Assert.Equal(TabSaveState.None, model.InputTabSaveState);
            Assert.Equal(TabSaveState.Saved, model.SettingsTabSaveState);
            Assert.Equal(TabSaveState.Saved, model.RoutinesTabSaveState);
            Assert.Equal(TimeSpan.FromSeconds(2), timer.Interval);

            clock.Advance(TimeSpan.FromSeconds(1));
            TestPrivateAccess.RunTaskOnDispatcher(model.ApplySettingsForTestsAsync());
            Assert.Equal(TimeSpan.FromSeconds(2), timer.Interval);
            clock.Advance(TimeSpan.FromSeconds(2));
            tick.Invoke(model, [timer, EventArgs.Empty]);
            Assert.Equal(TabSaveState.None, model.RoutinesTabSaveState);
            Assert.Equal(TabSaveState.Saved, model.SettingsTabSaveState);
            Assert.Equal(TimeSpan.FromSeconds(2), timer.Interval);

            clock.Advance(TimeSpan.FromSeconds(1));
            model.InputCycleDevices.Add(new() { Id = "pending-input", Name = "Example microphone" });
            TestPrivateAccess.RunTaskOnDispatcher(Dispatcher.CurrentDispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle).Task);
            clock.Advance(TimeSpan.FromSeconds(1));
            tick.Invoke(model, [timer, EventArgs.Empty]);
            Assert.Equal(TabSaveState.None, model.SettingsTabSaveState);
            Assert.Equal(autoSave ? TabSaveState.None : TabSaveState.Unsaved, model.InputTabSaveState);
            Assert.False(timer.IsEnabled);
            TestPrivateAccess.RunTaskOnDispatcher(model.CleanupAsync().WaitAsync(TimeSpan.FromSeconds(10)));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ApplyConfirmsTabsItSaves_AndExplicitSavesConfirmAgain(bool enableAutoSave)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var clock = new ManualTimeProvider();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, settingsFeedbackTimeProvider: clock);
            var model = harness.ViewModel;
            var saved = new Settings();
            saved.Hotkeys.App.ToggleAppVisibility = string.Empty;
            saved.DeviceSwitching.Output.CycleDevices.Add(new() { Id = "old-output", Name = "Example output" });
            saved.DeviceSwitching.Input.CycleDevices.Add(new() { Id = "old-input", Name = "Example input" });
            harness.SetCachedSettings(saved);
            harness.SettingsService.SaveSettings(saved);
            model.OutputCycleDevices.Clear();
            model.InputCycleDevices.Clear();
            model.Routines.Add(new AudioRoutine { Id = "pending-routine", Name = "Pending routine", Enabled = false, OutputVolumePercent = 50 });
            model.SettingsAutoSaveEnabledDraft = enableAutoSave;
            model.SettingsPlayAppSoundsDraft = !saved.App.PlayAppSounds;
            TestPrivateAccess.RunTaskOnDispatcher(Dispatcher.CurrentDispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle).Task);
            var transitions = new List<TabSaveState[]>();
            void OnFeedbackChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
            {
                if ((e.PropertyName == nameof(AppViewModel.IsSaving) && model.IsSaving)
                    || (e.PropertyName == nameof(AppViewModel.IsSavingRoutines) && model.IsSavingRoutines))
                    TestPrivateAccess.RunTaskOnDispatcher(Dispatcher.CurrentDispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle).Task);
                if (e.PropertyName is nameof(AppViewModel.OutputTabSaveState) or nameof(AppViewModel.InputTabSaveState)
                    or nameof(AppViewModel.RoutinesTabSaveState) or nameof(AppViewModel.SettingsTabSaveState))
                    transitions.Add([model.OutputTabSaveState, model.InputTabSaveState, model.RoutinesTabSaveState, model.SettingsTabSaveState]);
            }
            model.PropertyChanged += OnFeedbackChanged;
            try { TestPrivateAccess.RunTaskOnDispatcher(model.ApplySettingsForTestsAsync()); }
            finally { model.PropertyChanged -= OnFeedbackChanged; }
            Assert.NotEmpty(transitions);
            Assert.All(transitions, states => Assert.DoesNotContain(TabSaveState.None, states));
            TestPrivateAccess.RunTaskOnDispatcher(Dispatcher.CurrentDispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle).Task);
            Assert.Equal(TabSaveState.Saved, model.SettingsTabSaveState);
            Assert.Equal(enableAutoSave ? TabSaveState.Saved : TabSaveState.Unsaved, model.OutputTabSaveState);
            Assert.Equal(enableAutoSave ? TabSaveState.Saved : TabSaveState.Unsaved, model.InputTabSaveState);
            Assert.Equal(enableAutoSave ? TabSaveState.Saved : TabSaveState.Unsaved, model.RoutinesTabSaveState);
            Settings committed = harness.SettingsService.LoadSettings();
            Assert.Equal(enableAutoSave ? 0 : 1, committed.DeviceSwitching.Output.CycleDevices.Count);
            Assert.Equal(enableAutoSave ? 0 : 1, committed.DeviceSwitching.Input.CycleDevices.Count);
            Assert.Equal(enableAutoSave ? 1 : 0, committed.Routines.Items.Count);

            var expire = typeof(AppViewModel).GetMethod("SaveConfirmationTimer_Tick", BindingFlags.Instance | BindingFlags.NonPublic)!;
            for (int repeat = 0; repeat < 2; repeat++)
            {
                clock.Advance(TimeSpan.FromSeconds(4));
                expire.Invoke(model, [null, EventArgs.Empty]);
                TestPrivateAccess.RunTaskOnDispatcher(model.SaveSettingsForTestsAsync());
                TestPrivateAccess.RunTaskOnDispatcher(Dispatcher.CurrentDispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle).Task);
                Assert.Equal(TabSaveState.Saved, model.OutputTabSaveState);
                Assert.Equal(!enableAutoSave && repeat == 0 ? TabSaveState.Saved : TabSaveState.None, model.InputTabSaveState);
                clock.Advance(TimeSpan.FromSeconds(4));
                expire.Invoke(model, [null, EventArgs.Empty]);
                TestPrivateAccess.RunTaskOnDispatcher(model.ApplySettingsForTestsAsync());
                Assert.Equal(TabSaveState.Saved, model.SettingsTabSaveState);
                clock.Advance(TimeSpan.FromSeconds(4));
                expire.Invoke(model, [null, EventArgs.Empty]);
                TestPrivateAccess.RunTaskOnDispatcher(model.SaveRoutinesAsync());
                Assert.Equal(TabSaveState.Saved, model.RoutinesTabSaveState);
            }
            Assert.Empty(harness.Messages.ErrorMessages);
        });
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    public void DeviceSaveConfirmsEditedTabs_AndNoEditSaveAcknowledgesOnlyItsOwnTab(bool autoSave, int tab)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var clock = new ManualTimeProvider();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, settingsFeedbackTimeProvider: clock);
            var model = harness.ViewModel;
            var saved = new Settings();
            saved.App.AutoSaveEnabled = autoSave;
            saved.Hotkeys.App.ToggleAppVisibility = string.Empty;
            harness.SetCachedSettings(saved);
            harness.SettingsService.SaveSettings(saved);
            model.SelectedSettingsTabIndex = tab;
            var devices = tab == 0 ? model.OutputCycleDevices : model.InputCycleDevices;
            devices.Add(new() { Id = "first", Name = "First device" });
            devices.Add(new() { Id = "second", Name = "Second device" });
            (tab == 0 ? model.Hotkey : model.InputHotkey).LoadFromString("Ctrl+Alt+Shift+F11");

            TestPrivateAccess.RunTaskOnDispatcher(model.SaveSettingsForTestsAsync());
            Assert.Equal(tab == 0 ? TabSaveState.Saved : TabSaveState.None, model.OutputTabSaveState);
            Assert.Equal(tab == 1 ? TabSaveState.Saved : TabSaveState.None, model.InputTabSaveState);
            Settings committed = harness.SettingsService.LoadSettings();
            Assert.Equal(tab == 0 ? 2 : 0, committed.DeviceSwitching.Output.CycleDevices.Count);
            Assert.Equal(tab == 1 ? 2 : 0, committed.DeviceSwitching.Input.CycleDevices.Count);

            clock.Advance(TimeSpan.FromSeconds(4));
            typeof(AppViewModel).GetMethod("SaveConfirmationTimer_Tick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(model, [null, EventArgs.Empty]);
            model.SelectedSettingsTabIndex = 1 - tab;
            TestPrivateAccess.RunTaskOnDispatcher(model.SaveSettingsForTestsAsync());
            Assert.Equal(tab == 1 ? TabSaveState.Saved : TabSaveState.None, model.OutputTabSaveState);
            Assert.Equal(tab == 0 ? TabSaveState.Saved : TabSaveState.None, model.InputTabSaveState);
            Assert.Equal(TabSaveState.None, model.SettingsTabSaveState);
            Assert.Empty(harness.Messages.ErrorMessages);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ApplyOnlyConfirmsDeviceChangesItActuallyPersists(bool revert)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var clock = new ManualTimeProvider();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, settingsFeedbackTimeProvider: clock);
            var model = harness.ViewModel;
            var saved = new Settings();
            saved.Hotkeys.App.ToggleAppVisibility = string.Empty;
            harness.SetCachedSettings(saved);
            harness.SettingsService.SaveSettings(saved);
            model.SelectedSettingsTabIndex = 3;
            model.SettingsAutoSaveEnabledDraft = true;
            if (revert) model.OutputCycleDevices.Add(new() { Id = "pending", Name = "Pending output" });
            else model.OutputHotkeysEnabled = false;
            TestPrivateAccess.RunTaskOnDispatcher(model.EnterSettingsWriteLockForTestsAsync());
            Task apply;
            try
            {
                apply = model.ApplySettingsForTestsAsync();
                if (revert) model.OutputCycleDevices.Clear();
            }
            finally { model.ReleaseSettingsWriteLockForTests(); }
            TestPrivateAccess.RunTaskOnDispatcher(apply);
            Assert.Equal(revert ? TabSaveState.None : TabSaveState.Saved, model.OutputTabSaveState);
            Assert.Equal(TabSaveState.None, model.InputTabSaveState);
            Assert.Equal(TabSaveState.Saved, model.SettingsTabSaveState);
            Assert.Empty(harness.SettingsService.LoadSettings().DeviceSwitching.Output.CycleDevices);
            Assert.Empty(harness.Messages.ErrorMessages);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ApplyDoesNotConfirmCleanTabsOrFailedAndSupersededAutoSaves(bool failWrites)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var clock = new ManualTimeProvider();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, settingsFeedbackTimeProvider: clock);
            var model = harness.ViewModel;
            var saved = new Settings();
            saved.Hotkeys.App.ToggleAppVisibility = string.Empty;
            harness.SetCachedSettings(saved);
            harness.SettingsService.SaveSettings(saved);
            string primary = harness.SettingsService.GetSettingsPath();
            model.OutputCycleDevices.Add(new() { Id = "first-output", Name = "First output" });
            model.Routines.Add(new AudioRoutine { Id = "pending-routine", Name = "First name", Enabled = false, OutputVolumePercent = 50 });
            model.SettingsAutoSaveEnabledDraft = true;
            bool deviceSaveStarted = false;
            bool routineSaveStarted = false;
            void OnSaving(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
            {
                if (e.PropertyName == nameof(AppViewModel.IsSaving) && model.IsSaving)
                {
                    deviceSaveStarted = true;
                    if (failWrites)
                        harness.SettingsService.OverrideWriteTargetsForTests(
                            Path.Combine(_workspace.Root, "<>blocked-primary", "settings.json"),
                            Path.Combine(_workspace.Root, "<>blocked-fallback", "settings.json"));
                    else model.OutputCycleDevices.Add(new() { Id = "newer-output", Name = "Newer output" });
                }
                if (e.PropertyName == nameof(AppViewModel.IsSavingRoutines) && model.IsSavingRoutines)
                {
                    routineSaveStarted = true;
                    if (!failWrites) model.Routines[0].Name = "Newer name";
                }
            }
            model.PropertyChanged += OnSaving;
            try { TestPrivateAccess.RunTaskOnDispatcher(model.ApplySettingsForTestsAsync()); }
            finally { model.PropertyChanged -= OnSaving; }

            Assert.True(deviceSaveStarted);
            Assert.True(routineSaveStarted);
            Assert.Equal(TabSaveState.Saved, model.SettingsTabSaveState);
            Assert.Equal(TabSaveState.None, model.InputTabSaveState);
            Assert.Equal(failWrites ? TabSaveState.NotSaved : TabSaveState.None, model.OutputTabSaveState);
            Assert.Equal(failWrites ? TabSaveState.NotSaved : TabSaveState.None, model.RoutinesTabSaveState);
            Assert.Empty(harness.Messages.ErrorMessages);
            if (!failWrites)
            {
                Settings committed = harness.SettingsService.LoadSettings();
                Assert.Equal("first-output", Assert.Single(committed.DeviceSwitching.Output.CycleDevices).Id);
                Assert.Equal("First name", Assert.Single(committed.Routines.Items).Name);
            }

            harness.SettingsService.OverrideWriteTargetsForTests(primary, Path.Combine(_workspace.FallbackDir, "settings.json"));
            TestPrivateAccess.RunTaskOnDispatcher(TestPrivateAccess.InvokeNonPublicTask(model, "RunAutoSaveAsync", "retry-without-explicit-save"));
            Assert.Equal(TabSaveState.None, model.OutputTabSaveState);
            Assert.Equal(TabSaveState.None, model.RoutinesTabSaveState);
            Assert.Equal(TabSaveState.Saved, model.SettingsTabSaveState);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AutoSave_ToggleStaysManual_AndImportWarnsAboutItsUnsavedDraft(bool enabled)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
            var model = harness.ViewModel;
            var cached = new Settings();
            cached.App.AutoSaveEnabled = enabled;
            cached.Hotkeys.App.ToggleAppVisibility = string.Empty;
            harness.SetCachedSettings(cached);
            harness.SettingsService.SaveSettings(cached);
            model.SettingsAutoSaveEnabledDraft = !enabled;
            TestPrivateAccess.RunTaskOnDispatcher(Dispatcher.CurrentDispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle).Task);
            Assert.Equal(TabSaveState.Unsaved, model.SettingsTabSaveState);
            TestPrivateAccess.RunTaskOnDispatcher(TestPrivateAccess.InvokeNonPublicTask(model, "RunAutoSaveAsync", "toggle"));
            string importPath = Path.Combine(_workspace.Root, "declined.json");
            Settings incoming = cached.Clone();
            incoming.Updates.CheckAutomatically = !cached.Updates.CheckAutomatically;
            SettingsTransferService.ExportSettings(incoming, importPath);
            AppViewModel.ImportSettingsDialogForTests = _ => (true, importPath);
            TestPrivateAccess.RunTaskOnDispatcher(model.ImportSettingsForTestsAsync());

            Assert.Equal(enabled, harness.SettingsService.LoadSettings().App.AutoSaveEnabled);
            Assert.Equal(!enabled, model.SettingsAutoSaveEnabledDraft);
            string confirmation = Assert.Single(harness.Messages.YesNoMessages).message;
            Assert.Contains(harness.Messages.Requests, request => request.SummaryResource?.Key == "Import_SelectGroups");
            Assert.Contains("You also have unsaved local edits.", confirmation);
            TestPrivateAccess.RunTaskOnDispatcher(model.ApplySettingsForTestsAsync());
            Assert.Equal(!enabled, harness.SettingsService.LoadSettings().App.AutoSaveEnabled);
            TestPrivateAccess.RunTaskOnDispatcher(Dispatcher.CurrentDispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle).Task);
            Assert.All([model.OutputTabSaveState, model.InputTabSaveState, model.RoutinesTabSaveState, model.SettingsTabSaveState], state => Assert.NotEqual(TabSaveState.Unsaved, state));
            Assert.Equal(TabSaveState.Saved, model.SettingsTabSaveState);
        });
    }

    [Fact]
    public void ImportSettings_CancelledFileSelection_ResumesPendingAutoSave()
    {
        using var autoSaveClock = new ManualTimeProvider();
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, allowBackgroundWork: true, autoSaveTimeProvider: autoSaveClock);
            var model = harness.ViewModel;
            var cached = new Settings();
            cached.App.AutoSaveEnabled = true;
            cached.Hotkeys.App.ToggleAppVisibility = string.Empty;
            harness.SetCachedSettings(cached);
            harness.SettingsService.SaveSettings(cached);
            model.SettingsOverlayDurationSecondsDraft = "3.5";
            AppViewModel.ImportSettingsDialogForTests = _ =>
            {
                Assert.True(model.IsApplyingSettings);
                TestPrivateAccess.RunTaskOnDispatcher(TestPrivateAccess.InvokeNonPublicTask(model, "RunAutoSaveAsync", "file-dialog"));
                Assert.Equal(cached.Overlay.DurationSeconds, harness.SettingsService.LoadSettings().Overlay.DurationSeconds);
                return (false, string.Empty);
            };

            TestPrivateAccess.RunTaskOnDispatcher(model.ImportSettingsForTestsAsync());
            CompleteAutoSave(model, autoSaveClock);
            Assert.Equal(3.5, harness.SettingsService.LoadSettings().Overlay.DurationSeconds);
            Assert.Empty(harness.Messages.Requests);
            Assert.False(model.IsApplyingSettings);
        });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ImportSettings_PausesAutoSaveDuringConfirmation_AndResumesRetainedEdits(bool confirm, bool invalidFile)
    {
        using var autoSaveClock = new ManualTimeProvider();
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, allowBackgroundWork: true, autoSaveTimeProvider: autoSaveClock);
            var model = harness.ViewModel;
            var cached = new Settings();
            cached.App.AutoSaveEnabled = true;
            cached.Hotkeys.App.ToggleAppVisibility = string.Empty;
            harness.SetCachedSettings(cached);
            harness.SettingsService.SaveSettings(cached);
            string importPath = Path.Combine(_workspace.Root, "pending-import.json");
            var imported = cached.Clone();
            imported.Overlay.DurationSeconds = 5;
            if (invalidFile) File.WriteAllText(importPath, "{");
            else SettingsTransferService.ExportSettings(imported, importPath);
            AppViewModel.ImportSettingsDialogForTests = _ => (true, importPath);
            var confirmation = new TaskCompletionSource<AppDialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            harness.Messages.PendingConfirmation = confirmation.Task;
            model.SettingsOverlayDurationSecondsDraft = "3.5";
            Task import = model.ImportSettingsForTestsAsync();
            bool applyingDuringConfirmation = model.IsApplyingSettings;
            double durationDuringConfirmation;
            try
            {
                TestPrivateAccess.RunTaskOnDispatcher(TestPrivateAccess.InvokeNonPublicTask(model, "RunAutoSaveAsync", "during-import"));
                durationDuringConfirmation = harness.SettingsService.LoadSettings().Overlay.DurationSeconds;
            }
            finally
            {
                confirmation.TrySetResult(confirm ? AppDialogResult.Confirmed : AppDialogResult.Declined);
            }
            TestPrivateAccess.RunTaskOnDispatcher(import.WaitAsync(TimeSpan.FromSeconds(10)));
            CompleteAutoSave(model, autoSaveClock);

            Assert.True(applyingDuringConfirmation);
            Assert.Equal(cached.Overlay.DurationSeconds, durationDuringConfirmation);
            Assert.Equal(confirm && !invalidFile ? 5 : 3.5, harness.SettingsService.LoadSettings().Overlay.DurationSeconds);
            Assert.False(model.IsApplyingSettings);
            Assert.Equal(invalidFile && confirm ? 1 : 0, harness.Messages.ErrorMessages.Count);
        });
    }

    [Theory]
    [InlineData(nameof(AppViewModel.SettingsRunAtStartupDraft), true)]
    [InlineData(nameof(AppViewModel.SettingsStartInTrayDraft), StartupTrayBehavior.Always)]
    [InlineData(nameof(AppViewModel.SettingsCloseButtonBehaviorDraft), CloseButtonBehavior.HideToTray)]
    [InlineData(nameof(AppViewModel.SettingsMinimizeButtonBehaviorDraft), MinimizeButtonBehavior.MinimizeToTaskbar)]
    [InlineData(nameof(AppViewModel.SettingsTrayLeftClickActionDraft), TrayLeftClickAction.None)]
    [InlineData(nameof(AppViewModel.SettingsTrayDoubleClickActionDraft), TrayLeftClickAction.ToggleWindow)]
    [InlineData(nameof(AppViewModel.SettingsTrayMiddleClickActionDraft), TrayLeftClickAction.MuteInput)]
    [InlineData(nameof(AppViewModel.SettingsShowTrayInputStatusDraft), true)]
    [InlineData(nameof(AppViewModel.SettingsThemeDraft), AppTheme.Light)]
    [InlineData(nameof(AppViewModel.SettingsLanguageDraft), "es")]
    [InlineData(nameof(AppViewModel.SettingsPreserveAudioLevelsDraft), false)]
    [InlineData(nameof(AppViewModel.SettingsAutoScrollToMixerOnRestoreDraft), false)]
    [InlineData(nameof(AppViewModel.SettingsSuppressDeviceStartupWarningsDraft), true)]
    [InlineData(nameof(AppViewModel.SettingsOverlayEnabledDraft), false)]
    [InlineData(nameof(AppViewModel.SettingsOverlayHotplugEnabledDraft), false)]
    [InlineData(nameof(AppViewModel.SettingsCheckRoutingAfterSwitchDraft), true)]
    [InlineData(nameof(AppViewModel.SettingsOverlayMonitorModeDraft), OverlayMonitorMode.Primary)]
    [InlineData(nameof(AppViewModel.SettingsBluetoothReconnectEnabledDraft), false)]
    [InlineData(nameof(AppViewModel.SettingsDeviceReferenceFileModeDraft), DeviceReferenceFileMode.Hashed)]
    public void AutoSave_PersistsStandaloneSettingsDraftChanges(string propertyName, object value)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher,
                startupService: InMemoryStartupTaskStore.CreateStartupService());
            var model = harness.ViewModel;
            var cached = new Settings();
            cached.App.AutoSaveEnabled = true;
            cached.Hotkeys.App.ToggleAppVisibility = string.Empty;
            harness.SetCachedSettings(cached);
            harness.SettingsService.SaveSettings(cached);
            var property = typeof(AppViewModel).GetProperty(propertyName)!;
            Assert.NotEqual(value, property.GetValue(model));
            property.SetValue(model, value);

            TestPrivateAccess.RunTaskOnDispatcher(TestPrivateAccess.InvokeNonPublicTask(model, "RunAutoSaveAsync", "standalone-draft"));

            Settings saved = harness.SettingsService.LoadSettings();
            object actual = propertyName switch
            {
                nameof(AppViewModel.SettingsRunAtStartupDraft) => saved.Startup.Enabled,
                nameof(AppViewModel.SettingsStartInTrayDraft) => saved.Startup.StartInTray,
                nameof(AppViewModel.SettingsCloseButtonBehaviorDraft) => saved.App.CloseButtonBehavior,
                nameof(AppViewModel.SettingsMinimizeButtonBehaviorDraft) => saved.App.MinimizeButtonBehavior,
                nameof(AppViewModel.SettingsTrayLeftClickActionDraft) => saved.App.TrayLeftClickAction,
                nameof(AppViewModel.SettingsTrayDoubleClickActionDraft) => saved.App.TrayDoubleClickAction,
                nameof(AppViewModel.SettingsTrayMiddleClickActionDraft) => saved.App.TrayMiddleClickAction,
                nameof(AppViewModel.SettingsShowTrayInputStatusDraft) => saved.App.ShowTrayInputStatus,
                nameof(AppViewModel.SettingsThemeDraft) => saved.App.Theme,
                nameof(AppViewModel.SettingsLanguageDraft) => saved.App.Language,
                nameof(AppViewModel.SettingsPreserveAudioLevelsDraft) => saved.DeviceSwitching.PreserveAudioLevels,
                nameof(AppViewModel.SettingsAutoScrollToMixerOnRestoreDraft) => saved.App.AutoScrollToMixerOnRestore,
                nameof(AppViewModel.SettingsSuppressDeviceStartupWarningsDraft) => saved.Startup.SuppressDeviceWarnings,
                nameof(AppViewModel.SettingsOverlayEnabledDraft) => saved.Overlay.Enabled,
                nameof(AppViewModel.SettingsOverlayHotplugEnabledDraft) => saved.Overlay.ShowDeviceHotplugOverlays,
                nameof(AppViewModel.SettingsCheckRoutingAfterSwitchDraft) => saved.Overlay.CheckRoutingAfterSwitch,
                nameof(AppViewModel.SettingsOverlayMonitorModeDraft) => saved.Overlay.MonitorMode,
                nameof(AppViewModel.SettingsBluetoothReconnectEnabledDraft) => saved.DeviceSwitching.BluetoothReconnectEnabled,
                nameof(AppViewModel.SettingsDeviceReferenceFileModeDraft) => saved.Diagnostics.DeviceReferenceFileMode,
                _ => throw new InvalidOperationException(propertyName)
            };
            Assert.Equal(value, actual);
            if (propertyName == nameof(AppViewModel.SettingsCheckRoutingAfterSwitchDraft))
            {
                var overlay = TestPrivateAccess.GetField<OverlayService>(model, "_overlay");
                Assert.True(overlay.CanCheckAfterSwitch(OverlayDeviceKind.Output));
                Assert.True(overlay.CanCheckAfterSwitch(OverlayDeviceKind.Input));
            }
            Assert.Empty(harness.Messages.ErrorMessages);
        });
    }

    [Fact]
    public void ApplyExternallyReloadedSettings_NotifiesRunAtStartupAndQueuesAutoSaveWhenEnabledWithDirtyEdits()
    {
        using var autoSaveClock = new ManualTimeProvider();
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, allowBackgroundWork: true, autoSaveTimeProvider: autoSaveClock);
            var model = harness.ViewModel;
            var initial = new Settings();
            initial.App.AutoSaveEnabled = false;
            initial.Startup.Enabled = false;
            initial.Hotkeys.App.ToggleAppVisibility = string.Empty;
            harness.SetCachedSettings(initial);
            harness.SettingsService.SaveSettings(initial);

            // Make a pending routine edit while auto-save is off.
            model.Routines.Add(new AudioRoutine { Id = "pending-routine", Name = "Pending", OutputVolumePercent = 40, Enabled = false });
            List<string?> changedProperties = [];
            model.PropertyChanged += (_, e) => changedProperties.Add(e.PropertyName);

            Settings reloaded = initial.Clone();
            reloaded.Startup.Enabled = true;
            reloaded.App.AutoSaveEnabled = true;
            TestPrivateAccess.InvokeNonPublic(model, "ApplyExternallyReloadedSettings", reloaded, "cli");

            Assert.True(model.RunAtStartup);
            Assert.Contains(nameof(AppViewModel.RunAtStartup), changedProperties);

            CompleteAutoSave(model, autoSaveClock);
            Settings saved = harness.SettingsService.LoadSettings();
            Assert.Contains(saved.Routines.Items, routine => routine.Id == "pending-routine");
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FlushForShutdownOrUpdate_WaitsForActiveSaveBusyFlagBeforeFlushingPendingEdits(bool forUpdate)
    {
        using var autoSaveClock = new ManualTimeProvider();
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, allowBackgroundWork: true, autoSaveTimeProvider: autoSaveClock);
            var model = harness.ViewModel;
            var cached = new Settings();
            cached.App.AutoSaveEnabled = true;
            cached.Hotkeys.App.ToggleAppVisibility = string.Empty;
            harness.SetCachedSettings(cached);
            harness.SettingsService.SaveSettings(cached);

            string importPath = Path.Combine(_workspace.Root, $"flush-busy-race-{forUpdate}.json");
            var imported = cached.Clone();
            imported.Overlay.DurationSeconds = 5;
            SettingsTransferService.ExportSettings(imported, importPath);
            AppViewModel.ImportSettingsDialogForTests = _ => (true, importPath);
            var confirmation = new TaskCompletionSource<AppDialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            harness.Messages.PendingConfirmation = confirmation.Task;
            model.SettingsOverlayDurationSecondsDraft = "3.5";

            Task import = model.ImportSettingsForTestsAsync();
            Assert.True(model.IsApplyingSettings);

            Task flush;
            try
            {
                if (forUpdate)
                {
                    flush = model.FlushForUpdateAsync(TestContext.Current.CancellationToken);
                }
                else
                {
                    model.BeginRuntimeShutdown();
                    flush = model.FlushPendingAutoSaveForShutdownAsync("test-active-save-race");
                }
                Assert.False(flush.IsCompleted);
            }
            finally
            {
                confirmation.TrySetResult(AppDialogResult.Declined);
                AppViewModel.ImportSettingsDialogForTests = null;
            }

            TestPrivateAccess.RunTaskOnDispatcher(import.WaitAsync(TimeSpan.FromSeconds(10)));
            TestPrivateAccess.RunTaskOnDispatcher(flush.WaitAsync(TimeSpan.FromSeconds(10)));

            if (forUpdate)
            {
                Assert.True(((Task<bool>)flush).GetAwaiter().GetResult());
            }
            Assert.Equal(3.5, harness.SettingsService.LoadSettings().Overlay.DurationSeconds);
            Assert.False(model.IsApplyingSettings);
            Assert.Empty(harness.Messages.ErrorMessages);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ApplySettings_PreservesDraftEditedWhileSaveWasPending(bool autoSave)
    {
        using var autoSaveClock = new ManualTimeProvider();
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, allowBackgroundWork: autoSave, autoSaveTimeProvider: autoSaveClock);
            var model = harness.ViewModel;
            var cached = new Settings();
            cached.App.AutoSaveEnabled = autoSave;
            cached.Hotkeys.App.ToggleAppVisibility = string.Empty;
            harness.SetCachedSettings(cached);
            harness.SettingsService.SaveSettings(cached);
            model.SettingsOverlayDurationSecondsDraft = "2.5";
            model.SettingsKeepMuteStateWhenSwitchingDraft = false;
            TestPrivateAccess.RunTaskOnDispatcher(model.EnterSettingsWriteLockForTestsAsync());
            Task save;
            try
            {
                save = model.ApplySettingsForTestsAsync();
                Assert.True(model.IsApplyingSettings);
                Assert.False(model.ResetToDefaultsCommand.CanExecute(null));
                model.SettingsOverlayDurationSecondsDraft = "3.5";
            }
            finally { model.ReleaseSettingsWriteLockForTests(); }

            TestPrivateAccess.RunTaskOnDispatcher(save.WaitAsync(TimeSpan.FromSeconds(10)));
            string pendingDuration = model.SettingsOverlayDurationSecondsDraft;
            TabSaveState feedback = model.SettingsTabSaveState;
            bool pendingKeepMute = model.SettingsKeepMuteStateWhenSwitchingDraft;
            Settings firstCommit = harness.SettingsService.LoadSettings();
            CompleteAutoSave(model, autoSaveClock);
            Assert.Equal("3.5", pendingDuration);
            Assert.Equal(autoSave ? TabSaveState.None : TabSaveState.Unsaved, feedback);
            Assert.False(pendingKeepMute);
            Assert.Equal(2.5, firstCommit.Overlay.DurationSeconds);
            Assert.False(firstCommit.DeviceSwitching.KeepMuteStateWhenSwitching);
            Assert.Equal(autoSave ? 3.5 : 2.5, harness.SettingsService.LoadSettings().Overlay.DurationSeconds);
            Assert.False(harness.SettingsService.LoadSettings().DeviceSwitching.KeepMuteStateWhenSwitching);
            Assert.False(model.KeepMuteStateWhenSwitching);
        });
    }

    [Theory]
    [InlineData(false, 0, false)]
    [InlineData(false, 1, false)]
    [InlineData(true, 0, false)]
    [InlineData(true, 1, false)]
    [InlineData(false, 0, true)]
    [InlineData(false, 1, true)]
    [InlineData(true, 0, true)]
    [InlineData(true, 1, true)]
    public void ApplySettings_PreservesANewerThemeIncludingARevert_AndKeepsFeedbackInSettings(bool autoSave, int tab, bool revert)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);
            var model = harness.ViewModel;
            var saved = new Settings { App = new() { Theme = AppTheme.Dark } };
            saved.App.AutoSaveEnabled = autoSave;
            saved.Hotkeys.App.ToggleAppVisibility = string.Empty;
            harness.SetCachedSettings(saved);
            harness.SettingsService.SaveSettings(saved);
            model.SettingsPlayAppSoundsDraft = !saved.App.PlayAppSounds;
            if (revert) model.Theme = AppTheme.Light;
            AppTheme submitted = model.Theme;
            AppTheme newer = revert ? AppTheme.Dark : AppTheme.Light;
            TestPrivateAccess.RunTaskOnDispatcher(model.EnterSettingsWriteLockForTestsAsync());
            Task save;
            try
            {
                save = model.ApplySettingsForTestsAsync();
                Assert.True(model.IsApplyingSettings);
                model.SelectedSettingsTabIndex = tab;
                model.Theme = newer;
                model.SelectedSettingsTabIndex = 3;
            }
            finally { model.ReleaseSettingsWriteLockForTests(); }
            TestPrivateAccess.RunTaskOnDispatcher(save.WaitAsync(TimeSpan.FromSeconds(10)));
            TestPrivateAccess.RunTaskOnDispatcher(Dispatcher.CurrentDispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle).Task);
            Assert.Equal(newer, model.Theme);
            Assert.Equal(newer, model.SettingsThemeDraft);
            Assert.Equal(submitted, harness.SettingsService.LoadSettings().App.Theme);
            Assert.Equal(TabSaveState.None, model.OutputTabSaveState);
            Assert.Equal(TabSaveState.None, model.InputTabSaveState);
            // The newer theme now belongs to Settings, so its pending draft must not be confirmed as saved.
            Assert.Equal(autoSave ? TabSaveState.None : TabSaveState.Unsaved, model.SettingsTabSaveState);
            if (!autoSave) Assert.Contains("Theme", model.SettingsTabFeedbackText, StringComparison.Ordinal);

            TestPrivateAccess.RunTaskOnDispatcher(autoSave
                ? TestPrivateAccess.InvokeNonPublicTask(model, "RunAutoSaveAsync", "theme-after-apply")
                : model.ApplySettingsForTestsAsync());
            Assert.Equal(newer, harness.SettingsService.LoadSettings().App.Theme);
            Assert.Equal(newer, model.Theme);
            Assert.Equal(autoSave ? TabSaveState.None : TabSaveState.Saved, model.SettingsTabSaveState);
            Assert.NotEqual(TabSaveState.Unsaved, model.OutputTabSaveState);
            Assert.NotEqual(TabSaveState.Unsaved, model.InputTabSaveState);
        });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void SaveRoutines_PreservesEditsMadeWhileSaveWasPending(bool autoSave, bool removeRoutine)
    {
        using var autoSaveClock = new ManualTimeProvider();
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, allowBackgroundWork: autoSave, autoSaveTimeProvider: autoSaveClock);
            var model = harness.ViewModel;
            var cached = new Settings();
            cached.App.AutoSaveEnabled = autoSave;
            cached.Hotkeys.App.ToggleAppVisibility = string.Empty;
            cached.Routines.Items = [new AudioRoutine { Id = "saved", Name = "Saved", OutputVolumePercent = 50, Enabled = false }];
            harness.SetCachedSettings(cached);
            model.ApplyRoutinesFromSettings(cached.Routines.Items);
            harness.SettingsService.SaveSettings(cached);
            model.Routines[0].Name = "First edit";
            TestPrivateAccess.RunTaskOnDispatcher(model.EnterSettingsWriteLockForTestsAsync());
            Task save;
            try
            {
                save = model.SaveRoutinesAsync();
                Assert.True(model.IsSavingRoutines);
                Assert.False(model.ResetToDefaultsCommand.CanExecute(null));
                if (removeRoutine) model.Routines.Clear();
                else model.Routines[0].Name = "Newer edit";
            }
            finally { model.ReleaseSettingsWriteLockForTests(); }

            TestPrivateAccess.RunTaskOnDispatcher(save.WaitAsync(TimeSpan.FromSeconds(10)));
            if (removeRoutine) Assert.Empty(model.Routines);
            else Assert.Equal("Newer edit", Assert.Single(model.Routines).Name);
            Assert.True(model.HasUnsavedRoutineChanges);
            Assert.Equal("First edit", Assert.Single(harness.SettingsService.LoadSettings().Routines.Items).Name);
            CompleteAutoSave(model, autoSaveClock);
            if (removeRoutine) Assert.Empty(harness.SettingsService.LoadSettings().Routines.Items);
            else Assert.Equal(autoSave ? "Newer edit" : "First edit", Assert.Single(harness.SettingsService.LoadSettings().Routines.Items).Name);
            Assert.Equal(!autoSave, model.HasUnsavedRoutineChanges);
        });
    }

    [Fact]
    public void ResetToDefaults_CancelsPendingAutoSave_RestoresCompleteDefaults_AndAllowsNewRoutineSave()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            StartupService startup = InMemoryStartupTaskStore.CreateStartupService();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, startupService: startup, allowBackgroundWork: true);
            var model = harness.ViewModel;
            var cached = new Settings();
            cached.App.AutoSaveEnabled = true;
            cached.Hotkeys.App.ToggleAppVisibility = string.Empty;
            cached.DeviceSwitching.Output.ReverseSwitchHotkey = "Ctrl+Alt+F10";
            cached.DeviceSwitching.Input.ReverseSwitchHotkey = "Ctrl+Alt+F11";
            cached.Hotkeys.Media.SeekStepSeconds = 45;
            cached.Routines.Items = [new AudioRoutine { Id = "saved", Name = "Saved", OutputVolumePercent = 50, Enabled = false }];
            harness.SetCachedSettings(cached);
            model.ApplyRoutinesFromSettings(cached.Routines.Items);
            harness.SettingsService.SaveSettings(cached);
            model.Theme = AppTheme.Dark;
            harness.Messages.YesNoResponse = AppDialogResult.Confirmed;
            harness.Audio.RecentChanges.Record(new(AudioEditKind.Device, true, "output", Roles: [new(NAudio.CoreAudioApi.Role.Multimedia, "previous")]));
            TestPrivateAccess.SetField(model, "_disconnectedOutputSelection", new CycleDevice { Id = "previous-output" });
            TestPrivateAccess.SetField(model, "_disconnectedInputSelection", new CycleDevice { Id = "previous-input" });

            TestPrivateAccess.RunTaskOnDispatcher(model.EnterSettingsWriteLockForTestsAsync());
            try
            {
                model.ResetToDefaultsCommand.Execute(null);
                Assert.True(model.IsResettingSettings);
                Assert.True(harness.SettingsService.SettingsFileExists());
                Assert.False(model.SaveRoutinesCommand.CanExecute(null));
                Assert.False(model.ApplySettingsCommand.CanExecute(null));
                Assert.False(model.ResetToDefaultsCommand.CanExecute(null));
            }
            finally { model.ReleaseSettingsWriteLockForTests(); }
            TestPrivateAccess.RunTaskOnDispatcher(((RelayCommand)model.ResetToDefaultsCommand).LastExecutionTaskForTests.WaitAsync(TimeSpan.FromSeconds(10)));
            TestPrivateAccess.RunTaskOnDispatcher(model.WaitForQueuedBackgroundTasksForTestsAsync().WaitAsync(TimeSpan.FromSeconds(10)));

            Assert.False(model.IsResettingSettings);
            Assert.False(model.IsAutoSaveActive);
            Assert.Empty(harness.Audio.RecentChanges.Snapshot());
            Assert.Null(TestPrivateAccess.GetField<CycleDevice?>(model, "_disconnectedOutputSelection"));
            Assert.Null(TestPrivateAccess.GetField<CycleDevice?>(model, "_disconnectedInputSelection"));
            Assert.False(harness.SettingsService.SettingsFileExists());
            Assert.Empty(model.Routines);
            Assert.False(model.HasRoutineEdits());
            Assert.False(model.OutputReverseHotkey.HasMainInput);
            Assert.False(model.InputReverseHotkey.HasMainInput);
            Assert.Equal(JsonSerializer.Serialize(new Settings(), SettingsJson.Options), JsonSerializer.Serialize(model.CurrentSettings, SettingsJson.Options));
            Assert.Empty(harness.Messages.ErrorMessages);

            model.Routines.Add(new AudioRoutine { Id = "new", Name = "New", OutputVolumePercent = 25, Enabled = false });
            TestPrivateAccess.RunTaskOnDispatcher(model.SaveRoutinesAsync().WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Equal("new", Assert.Single(harness.SettingsService.LoadSettings().Routines.Items).Id);
        });
    }

    [Fact]
    public void CancelReset_ResumesPendingAutoSaveAndPreservesUndo()
    {
        using var autoSaveClock = new ManualTimeProvider();
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, allowBackgroundWork: true, autoSaveTimeProvider: autoSaveClock);
            var model = harness.ViewModel;
            var cached = new Settings();
            cached.App.AutoSaveEnabled = true;
            harness.SetCachedSettings(cached);
            harness.SettingsService.SaveSettings(cached);
            model.Theme = AppTheme.Dark;
            harness.Messages.YesNoResponse = AppDialogResult.Declined;
            harness.Audio.RecentChanges.Record(new(AudioEditKind.Device, true, "output", Roles: [new(NAudio.CoreAudioApi.Role.Multimedia, "previous")]));

            model.ResetToDefaultsCommand.Execute(null);
            TestPrivateAccess.RunTaskOnDispatcher(((RelayCommand)model.ResetToDefaultsCommand).LastExecutionTaskForTests);
            CompleteAutoSave(model, autoSaveClock);

            Assert.False(model.IsResettingSettings);
            Assert.True(model.IsAutoSaveActive);
            Assert.Equal("output", Assert.Single(harness.Audio.RecentChanges.Snapshot()).Destination);
            Assert.Equal(AppTheme.Dark, harness.SettingsService.LoadSettings().App.Theme);
            Assert.Single(harness.Messages.YesNoMessages);
            Assert.Empty(harness.Messages.ErrorMessages);

            AppDialogRequest confirmation = Assert.Single(harness.Messages.Requests);
            Assert.Equal(AppDialogResult.Declined, Assert.Single(confirmation.Actions, action => action.IsDefault).Result);
            Assert.True(Assert.Single(confirmation.Actions, action => action.Result == AppDialogResult.Declined).IsCancel);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResetToDefaults_OnlyRevokesSpeechPermissionOnCommit(bool confirm)
    {
        Assert.SkipUnless(SpeechAnalysis.IsAvailable, "The speech model is unavailable.");
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, startupService: InMemoryStartupTaskStore.CreateStartupService(),
                allowBackgroundWork: true);
            var settings = new Settings();
            harness.SetCachedSettings(settings);
            harness.SettingsService.SaveSettings(settings);
            harness.Messages.YesNoResponse = confirm ? AppDialogResult.Confirmed : AppDialogResult.Declined;
            var grant = new SpeechSettings { Source = SpeechSource.Microphone, MicrophoneId = "test-only" };
            try
            {
                // Grant only. No monitor, subscription or device access.
                SpeechAnalysis.Authorize(null, grant);
                Assert.True(SpeechAnalysis.IsAuthorized(null, grant));
                var reset = (RelayCommand)harness.ViewModel.ResetToDefaultsCommand;
                reset.Execute(null);
                TestPrivateAccess.RunTaskOnDispatcher(reset.LastExecutionTaskForTests);
                Assert.Single(harness.Messages.YesNoMessages);
                Assert.Empty(harness.Messages.ErrorMessages);
                Assert.Equal(!confirm, SpeechAnalysis.IsAuthorized(null, grant));
            }
            finally { SpeechAnalysis.StopAll(); }
        });
    }

    [Fact]
    public void ResetToDefaults_RecognizesUnsavedSettingsWithoutASettingsFile()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, startupService: InMemoryStartupTaskStore.CreateStartupService(),
                allowBackgroundWork: true);
            harness.SetCachedSettings(new Settings());
            harness.ViewModel.SettingsSeekStepSecondsDraft = "30";
            Assert.Equal(30m, harness.ViewModel.GetSeekStepFromCli(SeekStepOperation.Cycle));
            harness.ViewModel.SettingsCycleSeekStepHotkeyDraft = "Ctrl+Alt+S";
            harness.ViewModel.SettingsSeekCycleStepsDraft = "1s; 2s";
            harness.Messages.YesNoResponse = AppDialogResult.Confirmed;

            harness.ViewModel.ResetToDefaultsCommand.Execute(null);
            TestPrivateAccess.RunTaskOnDispatcher(((RelayCommand)harness.ViewModel.ResetToDefaultsCommand).LastExecutionTaskForTests);

            Assert.Single(harness.Messages.YesNoMessages);
            Assert.Empty(harness.Messages.InformationMessages);
            Assert.Empty(harness.Messages.ErrorMessages);
            Assert.Equal("10s", harness.ViewModel.SettingsSeekStepSecondsDraft);
            Assert.Equal(10m, harness.ViewModel.GetSeekStepFromCli(SeekStepOperation.Current));
            Assert.Empty(harness.ViewModel.SettingsCycleSeekStepHotkeyDraft);
            Assert.Equal(MediaSeekStep.DefaultCycle, harness.ViewModel.SettingsSeekCycleStepsDraft);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ResetToDefaults_ShutdownCancelsUncommittedResetAndFlushesPendingEdits(bool awaitingConfirmation)
    {
        using var autoSaveClock = new ManualTimeProvider();
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            var taskStore = new InMemoryStartupTaskStore();
            var startup = new StartupService("Software\\AudioPilot.Tests\\Reset", "AudioPilotTest", logger: null,
                new InMemoryUserRegistryAccessor(), taskStore: taskStore);
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, allowBackgroundWork: true,
                autoSaveTimeProvider: autoSaveClock, startupService: startup);
            var model = harness.ViewModel;
            var saved = new Settings { App = new() { AutoSaveEnabled = true } };
            harness.SetCachedSettings(saved);
            harness.SettingsService.SaveSettings(saved);
            model.Theme = AppTheme.Dark;
            var confirmation = new TaskCompletionSource<AppDialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (awaitingConfirmation) harness.Messages.PendingConfirmation = confirmation.Task;
            else harness.Messages.YesNoResponse = AppDialogResult.Confirmed;

            SemaphoreSlim writeGate = TestPrivateAccess.GetField<SemaphoreSlim>(model, "_settingsWriteSemaphore");
            if (!awaitingConfirmation) Assert.True(writeGate.Wait(0));
            Task reset;
            Task flush;
            try
            {
                model.ResetToDefaultsCommand.Execute(null);
                reset = ((RelayCommand)model.ResetToDefaultsCommand).LastExecutionTaskForTests;
                Assert.True(model.IsResettingSettings);
                Assert.False(reset.IsCompleted);
                model.BeginRuntimeShutdown();
                flush = model.FlushPendingAutoSaveForShutdownAsync("test-reset-shutdown");
                TestPrivateAccess.RunTaskOnDispatcher(reset, TimeSpan.FromSeconds(5));
            }
            finally
            {
                confirmation.TrySetResult(AppDialogResult.Confirmed);
                if (!awaitingConfirmation) writeGate.Release();
            }
            TestPrivateAccess.RunTaskOnDispatcher(flush);

            Assert.Empty(harness.Messages.ErrorMessages);
            Assert.False(model.ResetToDefaultsCommand.CanExecute(null));
            Assert.Equal(0, taskStore.ReadCount);
            Assert.Equal(AppTheme.Dark, harness.SettingsService.LoadSettingsReadOnly().App.Theme);
        });
    }

    [Fact]
    public void ResetToDefaults_SchedulerUnavailableKeepsSettingsAndExplainsWhy()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            var taskStore = new InMemoryStartupTaskStore { IsUnavailable = true };
            var startup = new StartupService("Software\\AudioPilot.Tests\\Reset", "AudioPilotTest", logger: null,
                new InMemoryUserRegistryAccessor(), taskStore: taskStore);
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, startupService: startup, allowBackgroundWork: true);
            var saved = new Settings { App = new() { Theme = AppTheme.Dark } };
            harness.SetCachedSettings(saved);
            harness.SettingsService.SaveSettings(saved);
            harness.Messages.YesNoResponse = AppDialogResult.Confirmed;

            var reset = (RelayCommand)harness.ViewModel.ResetToDefaultsCommand;
            reset.Execute(null);
            TestPrivateAccess.RunTaskOnDispatcher(reset.LastExecutionTaskForTests);

            Assert.Equal(AppTheme.Dark, harness.SettingsService.LoadSettingsReadOnly().App.Theme);
            Assert.Equal(1, taskStore.ReadCount);
            Assert.Contains("Windows startup registration", Assert.Single(harness.Messages.ErrorMessages).message, StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedReset_PreservesLiveConfiguration_AndRestoresScheduledStartup(bool lockBackup)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            var taskStore = new InMemoryStartupTaskStore { Xml = "existing task" };
            var startup = new StartupService("Software\\AudioPilot.Tests\\Reset", "AudioPilotTest", logger: null,
                new InMemoryUserRegistryAccessor(), taskStore: taskStore);
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, startupService: startup, allowBackgroundWork: true);
            var cached = new Settings { App = new() { Theme = AppTheme.Dark }, Startup = new() { Enabled = true } };
            cached.Startup.UseTaskScheduler = true;
            cached.Routines.Items = [new AudioRoutine { Id = "saved", Name = "Saved", OutputVolumePercent = 50, Enabled = false }];
            harness.SetCachedSettings(cached);
            harness.ViewModel.ApplyRoutinesFromSettings(cached.Routines.Items);
            harness.SettingsService.SaveSettings(cached);
            harness.Messages.YesNoResponse = AppDialogResult.Confirmed;
            string settingsPath = harness.SettingsService.GetSettingsPath();
            string originalJson = File.ReadAllText(settingsPath);
            string backupPath = Path.Combine(Path.GetDirectoryName(settingsPath)!, "backups", "settings.json.bak");
            Directory.CreateDirectory(Path.GetDirectoryName(backupPath)!);
            File.WriteAllText(backupPath, originalJson);
            using var locked = File.Open(lockBackup ? backupPath : settingsPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            harness.Audio.RecentChanges.Record(new(AudioEditKind.Device, true, "output", Roles: [new(NAudio.CoreAudioApi.Role.Multimedia, "previous")]));

            harness.ViewModel.ResetToDefaultsCommand.Execute(null);
            TestPrivateAccess.RunTaskOnDispatcher(((RelayCommand)harness.ViewModel.ResetToDefaultsCommand).LastExecutionTaskForTests.WaitAsync(TimeSpan.FromSeconds(10)));

            Assert.Single(harness.Messages.ErrorMessages);
            Assert.False(harness.ViewModel.IsResettingSettings);
            Assert.Equal("output", Assert.Single(harness.Audio.RecentChanges.Snapshot()).Destination);
            Assert.Equal(AppTheme.Dark, harness.ViewModel.Theme);
            Assert.Equal("saved", Assert.Single(harness.ViewModel.Routines).Id);
            Assert.Equal("existing task", taskStore.Xml);
            Assert.True(harness.SettingsService.SettingsFileExists());
            Assert.Equal(originalJson, File.ReadAllText(settingsPath));
            Assert.Equal(originalJson, File.ReadAllText(backupPath));
        });
    }

    [Fact]
    public void ResetToDefaults_RemovesRecoveryBackups_WhenNoSettingsFileOrDraftsExist()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, startupService: InMemoryStartupTaskStore.CreateStartupService(),
                allowBackgroundWork: true);
            harness.SetCachedSettings(new Settings());
            harness.SettingsService.DeleteSettingsFiles();
            string backupPath = Path.Combine(Path.GetDirectoryName(harness.SettingsService.GetSettingsPath())!, "backups", "settings.json.bak");
            Directory.CreateDirectory(Path.GetDirectoryName(backupPath)!);
            File.WriteAllText(backupPath, "invalid recovery data");
            Assert.False(File.Exists(harness.SettingsService.GetSettingsPath()));
            harness.Messages.YesNoResponse = AppDialogResult.Confirmed;

            harness.ViewModel.ResetToDefaultsCommand.Execute(null);
            TestPrivateAccess.RunTaskOnDispatcher(((RelayCommand)harness.ViewModel.ResetToDefaultsCommand).LastExecutionTaskForTests);

            Assert.Single(harness.Messages.YesNoMessages);
            Assert.Empty(harness.Messages.InformationMessages);
            Assert.Empty(harness.Messages.ErrorMessages);
            Assert.False(File.Exists(backupPath));
            Assert.False(harness.SettingsService.SettingsFileExists());
        });
    }

    [Fact]
    public void ApplyExternallyReloadedSettings_WhileNonCommitApplyDialogIsActive_SyncsCleanSettingsDrafts()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
            var model = harness.ViewModel;
            var initial = new Settings();
            initial.Hotkeys.App.ToggleAppVisibility = string.Empty;
            initial.Diagnostics.LogLevel = nameof(AudioPilot.Logging.LogLevel.Info);
            harness.SetCachedSettings(initial);
            Assert.Equal(AudioPilot.Logging.LogLevel.Info, model.SettingsLogLevelDraft);

            // Simulate an open import or post-apply dialog (IsApplyingSettings is true, but no write commit is in flight).
            TestPrivateAccess.SetField(model, "_isApplyingSettings", true);
            try
            {
                Settings reloaded = initial.Clone();
                reloaded.Diagnostics.LogLevel = nameof(AudioPilot.Logging.LogLevel.Warning);
                TestPrivateAccess.InvokeNonPublic(model, "ApplyExternallyReloadedSettings", reloaded, "cli");

                Assert.Equal(AudioPilot.Logging.LogLevel.Warning, model.SettingsLogLevelDraft);
            }
            finally
            {
                TestPrivateAccess.SetField(model, "_isApplyingSettings", false);
            }
        });
    }

    [Fact]
    public void ApplyExternallyReloadedSettings_ConfiguresOutputVolumeCapsFromCommittedSettings_NotUnsavedDrafts()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
            var model = harness.ViewModel;
            var initial = new Settings();
            initial.Hotkeys.App.ToggleAppVisibility = string.Empty;
            initial.DeviceSwitching.Output.CycleDevices = [new CycleDevice { Id = "out-1", Name = "Speakers", MaxVolumePercent = 80m }];
            harness.SetCachedSettings(initial);
            model.OutputCycleDevices.Clear();
            model.OutputCycleDevices.Add(new CycleDevice { Id = "out-1", Name = "Speakers", MaxVolumePercent = 45m });

            Settings reloaded = initial.Clone();
            reloaded.DeviceSwitching.Output.CycleDevices = [new CycleDevice { Id = "out-1", Name = "Speakers", MaxVolumePercent = 60m }];
            TestPrivateAccess.InvokeNonPublic(model, "ApplyExternallyReloadedSettings", reloaded, "cli");

            Assert.Equal(45m, Assert.Single(model.OutputCycleDevices).MaxVolumePercent);
            Assert.Equal(60m, harness.Audio.GetOutputVolumeCap("out-1"));
        });
    }
}
