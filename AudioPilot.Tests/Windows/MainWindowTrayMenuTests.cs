using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using AudioPilot.Controls;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using AudioPilot.Tests.TestDoubles;
using AudioPilot.ViewModels;
using H.NotifyIcon;

namespace AudioPilot.Tests;

[Collection("WpfApplicationIsolation")]
public sealed partial class MainWindowTrayMenuTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(120, false, true, false)]
    [InlineData(1440, false, true, false)]
    [InlineData(null, false, false, false)]
    [InlineData(null, false, false, true)]
    [InlineData(0, false, false, false)]
    [InlineData(1441, false, false, false)]
    [InlineData(45, true, false, false)]
    public void CustomPause_OnlyAppliesConfirmedValidDurationsBeforeShutdown(int? minutes, bool stopWhileChoosing, bool expected, bool initiallyPaused)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var runtime = new RecordingTrayRuntimeActions();
            if (initiallyPaused) runtime.PauseAutomaticRoutines(TimeSpan.FromHours(2));
            AppTrayIconService? activeService = null;
            var application = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            using var service = new AppTrayIconService(application, new RecordingAppDialogService(), requestPauseDuration: () =>
            {
                if (stopWhileChoosing) activeService!.BeginShutdown();
                return minutes.HasValue ? TimeSpan.FromMinutes(minutes.Value) : null;
            });
            activeService = service;
            service.AttachRuntime(runtime, new RecordingMainWindowManager(), () => Task.CompletedTask);
            var entry = new AppTrayMenuBuilder.TrayMenuEntry(AppTrayMenuBuilder.TrayMenuEntryKind.PauseAutomaticCustom, "Custom duration…");
            Assert.Equal(expected, service.ExecuteEntryAsync(entry).GetAwaiter().GetResult());
            Assert.Equal(initiallyPaused || expected, runtime.AutomaticRoutinesPaused);
            Assert.Equal(expected ? TimeSpan.FromMinutes(minutes!.Value) : initiallyPaused ? TimeSpan.FromHours(2) : null, runtime.LastPauseDuration);
        });
    }

    [Theory]
    [InlineData("PauseAutomatic15", 15)]
    [InlineData("PauseAutomatic30", 30)]
    [InlineData("PauseAutomatic60", 60)]
    public void PausePresets_ReachTheRuntimeWithTheRequestedTime(string action, int minutes)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var runtime = new RecordingTrayRuntimeActions();
            using var service = CreateTrayService(runtime, new RecordingMainWindowManager());
            var entry = new AppTrayMenuBuilder.TrayMenuEntry(Enum.Parse<AppTrayMenuBuilder.TrayMenuEntryKind>(action), action);
            Assert.True(service.ExecuteEntryAsync(entry).GetAwaiter().GetResult());
            Assert.Equal(TimeSpan.FromMinutes(minutes), runtime.LastPauseDuration);
        });
    }

    [Theory]
    [InlineData("PauseAutomatic15")]
    [InlineData("PauseAutomatic30")]
    [InlineData("PauseAutomatic60")]
    [InlineData("PauseAutomatic")]
    [InlineData("PauseAutomaticCustom")]
    public void StalePauseActions_DoNotPauseWithoutAutomaticRoutines(string action)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var runtime = new RecordingTrayRuntimeActions { HasAutomaticRoutines = false };
            var application = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            using var service = new AppTrayIconService(application, new RecordingAppDialogService(),
                requestPauseDuration: () => throw new InvalidOperationException("A stale pause action opened its chooser."));
            service.AttachRuntime(runtime, new RecordingMainWindowManager(), () => Task.CompletedTask);
            var entry = new AppTrayMenuBuilder.TrayMenuEntry(Enum.Parse<AppTrayMenuBuilder.TrayMenuEntryKind>(action), action);
            Assert.False(service.ExecuteEntryAsync(entry).GetAwaiter().GetResult());
            Assert.False(runtime.AutomaticRoutinesPaused);
        });
    }

    [Theory]
    [InlineData(TrayLeftClickAction.None, false, 0, 0, 0, 0, 0, 0, 0, 0)]
    [InlineData(TrayLeftClickAction.QuickMixer, true, 1, 0, 0, 0, 0, 0, 0, 0)]
    [InlineData(TrayLeftClickAction.QuickDevicePicker, true, 0, 1, 0, 0, 0, 0, 0, 0)]
    [InlineData(TrayLeftClickAction.ToggleWindow, true, 0, 0, 1, 0, 0, 0, 0, 0)]
    [InlineData(TrayLeftClickAction.SwitchOutput, true, 0, 0, 0, 1, 0, 0, 0, 0)]
    [InlineData(TrayLeftClickAction.SwitchInput, true, 0, 0, 0, 0, 1, 0, 0, 0)]
    [InlineData(TrayLeftClickAction.MuteOutput, true, 0, 0, 0, 0, 0, 1, 0, 0)]
    [InlineData(TrayLeftClickAction.MuteInput, true, 0, 0, 0, 0, 0, 0, 1, 0)]
    [InlineData(TrayLeftClickAction.Deafen, true, 0, 0, 0, 0, 0, 0, 0, 1)]
    public void LeftClickAction_DispatchesConfiguredRuntimeBehavior(
        TrayLeftClickAction action,
        bool expectedResult,
        int expectedQuickMixer,
        int expectedQuickPicker,
        int expectedWindowToggle,
        int expectedOutputSwitch,
        int expectedInputSwitch,
        int expectedMuteOutput,
        int expectedMuteInput,
        int expectedDeafen)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var runtime = new RecordingTrayRuntimeActions { TrayLeftClickAction = action };
            using var service = CreateTrayService(runtime, new RecordingMainWindowManager());
            bool result = service.ExecuteLeftClickActionAsync(action).GetAwaiter().GetResult();
            Assert.Equal(expectedResult, result);
            Assert.Equal(expectedQuickMixer, runtime.QuickMixerToggles);
            Assert.Equal(expectedQuickPicker, runtime.QuickDevicePickerToggles);
            Assert.Equal(expectedWindowToggle, runtime.WindowToggles);
            Assert.Equal(expectedOutputSwitch, runtime.OutputSwitches);
            Assert.Equal(expectedInputSwitch, runtime.InputSwitches);
            Assert.Equal(expectedMuteOutput, runtime.MuteOutputToggles);
            Assert.Equal(expectedMuteInput, runtime.MuteInputToggles);
            Assert.Equal(expectedDeafen, runtime.DeafenToggles);
        });
    }

    [Theory]
    [InlineData(TrayLeftClickAction.None, false, 0, 0, 0, 0, 0, 0, 0, 0)]
    [InlineData(TrayLeftClickAction.QuickMixer, true, 1, 0, 0, 0, 0, 0, 0, 0)]
    [InlineData(TrayLeftClickAction.QuickDevicePicker, true, 0, 1, 0, 0, 0, 0, 0, 0)]
    [InlineData(TrayLeftClickAction.ToggleWindow, true, 0, 0, 1, 0, 0, 0, 0, 0)]
    [InlineData(TrayLeftClickAction.SwitchOutput, true, 0, 0, 0, 1, 0, 0, 0, 0)]
    [InlineData(TrayLeftClickAction.SwitchInput, true, 0, 0, 0, 0, 1, 0, 0, 0)]
    [InlineData(TrayLeftClickAction.MuteOutput, true, 0, 0, 0, 0, 0, 1, 0, 0)]
    [InlineData(TrayLeftClickAction.MuteInput, true, 0, 0, 0, 0, 0, 0, 1, 0)]
    [InlineData(TrayLeftClickAction.Deafen, true, 0, 0, 0, 0, 0, 0, 0, 1)]
    public async Task DoubleClickAction_DispatchesConfiguredRuntimeBehavior(
        TrayLeftClickAction action,
        bool expectedResult,
        int expectedQuickMixer,
        int expectedQuickPicker,
        int expectedWindowToggle,
        int expectedOutputSwitch,
        int expectedInputSwitch,
        int expectedMuteOutput,
        int expectedMuteInput,
        int expectedDeafen)
    {
        await SharedStaDispatcherHost.RunAsync(async () =>
        {
            var runtime = new RecordingTrayRuntimeActions
            {
                TrayLeftClickAction = TrayLeftClickAction.None,
                TrayDoubleClickAction = action,
            };
            using var service = CreateTrayService(runtime, new RecordingMainWindowManager());
            bool result = await service.HandleTrayDoubleClickCoreAsync();
            Assert.Equal(expectedResult, result);
            Assert.Equal(expectedQuickMixer, runtime.QuickMixerToggles);
            Assert.Equal(expectedQuickPicker, runtime.QuickDevicePickerToggles);
            Assert.Equal(expectedWindowToggle, runtime.WindowToggles);
            Assert.Equal(expectedOutputSwitch, runtime.OutputSwitches);
            Assert.Equal(expectedInputSwitch, runtime.InputSwitches);
            Assert.Equal(expectedMuteOutput, runtime.MuteOutputToggles);
            Assert.Equal(expectedMuteInput, runtime.MuteInputToggles);
            Assert.Equal(expectedDeafen, runtime.DeafenToggles);
        });
    }

    [Theory]
    [InlineData(TrayLeftClickAction.None, false, 0, 0, 0, 0, 0, 0, 0, 0)]
    [InlineData(TrayLeftClickAction.QuickMixer, true, 1, 0, 0, 0, 0, 0, 0, 0)]
    [InlineData(TrayLeftClickAction.QuickDevicePicker, true, 0, 1, 0, 0, 0, 0, 0, 0)]
    [InlineData(TrayLeftClickAction.ToggleWindow, true, 0, 0, 1, 0, 0, 0, 0, 0)]
    [InlineData(TrayLeftClickAction.SwitchOutput, true, 0, 0, 0, 1, 0, 0, 0, 0)]
    [InlineData(TrayLeftClickAction.SwitchInput, true, 0, 0, 0, 0, 1, 0, 0, 0)]
    [InlineData(TrayLeftClickAction.MuteOutput, true, 0, 0, 0, 0, 0, 1, 0, 0)]
    [InlineData(TrayLeftClickAction.MuteInput, true, 0, 0, 0, 0, 0, 0, 1, 0)]
    [InlineData(TrayLeftClickAction.Deafen, true, 0, 0, 0, 0, 0, 0, 0, 1)]
    public async Task MiddleClickAction_DispatchesConfiguredRuntimeBehavior(
        TrayLeftClickAction action,
        bool expectedResult,
        int expectedQuickMixer,
        int expectedQuickPicker,
        int expectedWindowToggle,
        int expectedOutputSwitch,
        int expectedInputSwitch,
        int expectedMuteOutput,
        int expectedMuteInput,
        int expectedDeafen)
    {
        await SharedStaDispatcherHost.RunAsync(async () =>
        {
            var runtime = new RecordingTrayRuntimeActions
            {
                TrayLeftClickAction = TrayLeftClickAction.ToggleWindow,
                TrayMiddleClickAction = action,
            };
            using var service = CreateTrayService(runtime, new RecordingMainWindowManager());
            bool result = await service.HandleTrayMiddleClickCoreAsync();
            Assert.Equal(expectedResult, result);
            Assert.Equal(expectedQuickMixer, runtime.QuickMixerToggles);
            Assert.Equal(expectedQuickPicker, runtime.QuickDevicePickerToggles);
            Assert.Equal(expectedWindowToggle, runtime.WindowToggles);
            Assert.Equal(expectedOutputSwitch, runtime.OutputSwitches);
            Assert.Equal(expectedInputSwitch, runtime.InputSwitches);
            Assert.Equal(expectedMuteOutput, runtime.MuteOutputToggles);
            Assert.Equal(expectedMuteInput, runtime.MuteInputToggles);
            Assert.Equal(expectedDeafen, runtime.DeafenToggles);
        });
    }

    [Fact]
    public async Task DoubleClickSequence_SuppressesTrailingLeftClick_AndKeyboardSelectStillOpensWindow()
    {
        await SharedStaDispatcherHost.RunAsync(async () =>
        {
            var toggleRuntime = new RecordingTrayRuntimeActions
            {
                TrayLeftClickAction = TrayLeftClickAction.ToggleWindow,
                TrayDoubleClickAction = TrayLeftClickAction.ToggleWindow,
            };
            using (var service = CreateTrayService(toggleRuntime, new RecordingMainWindowManager()))
            {
                Assert.True(await service.HandleTrayLeftClickCoreAsync());
                Assert.False(await service.HandleTrayDoubleClickCoreAsync());
                Assert.False(await service.HandleTrayLeftClickCoreAsync());
                Assert.Equal(1, toggleRuntime.WindowToggles);
                Assert.Equal(0, toggleRuntime.ShowRequests);

                Assert.True(await service.HandleTrayKeyboardSelectCoreAsync());
                Assert.Equal(1, toggleRuntime.ShowRequests);
            }

            var mixerRuntime = new RecordingTrayRuntimeActions
            {
                TrayLeftClickAction = TrayLeftClickAction.QuickMixer,
                TrayDoubleClickAction = TrayLeftClickAction.ToggleWindow,
            };
            using (var service = CreateTrayService(mixerRuntime, new RecordingMainWindowManager(), getLeftClickDeferralDelay: static () => TimeSpan.FromMilliseconds(250)))
            {
                // Distinct single + double-click defers click 1 so double-click cancels it without flashing QuickMixer.
                Task<bool> deferredLeftClick = service.HandleTrayLeftClickCoreAsync();
                Assert.False(deferredLeftClick.IsCompleted);
                Assert.Equal(0, mixerRuntime.QuickMixerToggles);

                Assert.True(await service.HandleTrayDoubleClickCoreAsync());
                Assert.False(await deferredLeftClick);
                Assert.False(await service.HandleTrayLeftClickCoreAsync());
                Assert.Equal(0, mixerRuntime.QuickMixerToggles);
                Assert.Equal(1, mixerRuntime.WindowToggles);
            }

            var deferredSingleRuntime = new RecordingTrayRuntimeActions
            {
                TrayLeftClickAction = TrayLeftClickAction.QuickMixer,
                TrayDoubleClickAction = TrayLeftClickAction.ToggleWindow,
            };
            using (var service = CreateTrayService(deferredSingleRuntime, new RecordingMainWindowManager(), getLeftClickDeferralDelay: static () => TimeSpan.FromMilliseconds(20)))
            {
                Task<bool> deferredLeftClick = service.HandleTrayLeftClickCoreAsync();
                Assert.False(deferredLeftClick.IsCompleted);
                Assert.Equal(0, deferredSingleRuntime.QuickMixerToggles);

                Assert.True(await deferredLeftClick);
                Assert.Equal(1, deferredSingleRuntime.QuickMixerToggles);
                Assert.Equal(0, deferredSingleRuntime.WindowToggles);
            }

            var sameMixerRuntime = new RecordingTrayRuntimeActions
            {
                TrayLeftClickAction = TrayLeftClickAction.QuickMixer,
                TrayDoubleClickAction = TrayLeftClickAction.QuickMixer,
            };
            using (var service = CreateTrayService(sameMixerRuntime, new RecordingMainWindowManager()))
            {
                Assert.True(await service.HandleTrayLeftClickCoreAsync());
                Assert.False(await service.HandleTrayDoubleClickCoreAsync());
                Assert.False(await service.HandleTrayLeftClickCoreAsync());
                Assert.Equal(1, sameMixerRuntime.QuickMixerToggles);
                Assert.Empty(sameMixerRuntime.DismissedFlyouts);
            }

            var rapidSwitchRuntime = new RecordingTrayRuntimeActions
            {
                TrayLeftClickAction = TrayLeftClickAction.SwitchOutput,
                TrayDoubleClickAction = TrayLeftClickAction.None,
            };
            using (var service = CreateTrayService(rapidSwitchRuntime, new RecordingMainWindowManager()))
            {
                Assert.True(await service.HandleTrayLeftClickCoreAsync());
                Assert.False(await service.HandleTrayDoubleClickCoreAsync());
                Assert.True(await service.HandleTrayLeftClickCoreAsync());
                Assert.Equal(2, rapidSwitchRuntime.OutputSwitches);
            }

            var defaultToggleRuntime = new RecordingTrayRuntimeActions
            {
                TrayLeftClickAction = TrayLeftClickAction.ToggleWindow,
                TrayDoubleClickAction = TrayLeftClickAction.None,
            };
            using (var service = CreateTrayService(defaultToggleRuntime, new RecordingMainWindowManager()))
            {
                // Double-clicking with ToggleWindow + None must not toggle the window a second time on click-2 up.
                Assert.True(await service.HandleTrayLeftClickCoreAsync());
                Assert.False(await service.HandleTrayDoubleClickCoreAsync());
                Assert.False(await service.HandleTrayLeftClickCoreAsync());
                Assert.Equal(1, defaultToggleRuntime.WindowToggles);
            }

            var cancelRuntime = new RecordingTrayRuntimeActions
            {
                TrayLeftClickAction = TrayLeftClickAction.QuickMixer,
                TrayDoubleClickAction = TrayLeftClickAction.ToggleWindow,
            };
            using (var service = CreateTrayService(cancelRuntime, new RecordingMainWindowManager(), getLeftClickDeferralDelay: static () => TimeSpan.FromSeconds(5)))
            {
                Task<bool> pendingSuspend = service.HandleTrayLeftClickCoreAsync();
                Assert.False(pendingSuspend.IsCompleted);
                service.SetUpdateActionsSuspended(true);
                Assert.False(await pendingSuspend);
                service.SetUpdateActionsSuspended(false);

                Task<bool> pendingKeyboard = service.HandleTrayLeftClickCoreAsync();
                Assert.False(pendingKeyboard.IsCompleted);
                Assert.True(await service.HandleTrayKeyboardSelectCoreAsync());
                Assert.False(await pendingKeyboard);

                Task<bool> pendingFirst = service.HandleTrayLeftClickCoreAsync();
                Task<bool> pendingSecond = service.HandleTrayLeftClickCoreAsync();
                Assert.False(await pendingFirst);
                service.BeginShutdown();
                Assert.False(await pendingSecond);
                Assert.Equal(0, cancelRuntime.QuickMixerToggles);
            }
        });
    }

    [Fact]
    public void RemovingAutomaticRoutinesDuringCustomPause_DoesNotApplyButCanStillResume()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var runtime = new RecordingTrayRuntimeActions();
            runtime.PauseAutomaticRoutines(TimeSpan.FromMinutes(15));
            var application = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            using var service = new AppTrayIconService(application, new RecordingAppDialogService(), requestPauseDuration: () =>
            {
                runtime.HasAutomaticRoutines = false;
                return TimeSpan.FromMinutes(45);
            });
            service.AttachRuntime(runtime, new RecordingMainWindowManager(), () => Task.CompletedTask);
            Assert.False(service.ExecuteEntryAsync(new(AppTrayMenuBuilder.TrayMenuEntryKind.PauseAutomaticCustom, "Custom duration…")).GetAwaiter().GetResult());
            Assert.Equal(TimeSpan.FromMinutes(15), runtime.LastPauseDuration);
            Assert.True(service.ExecuteEntryAsync(new(AppTrayMenuBuilder.TrayMenuEntryKind.ResumeAutomatic, "Resume automatic routines")).GetAwaiter().GetResult());
            Assert.False(runtime.AutomaticRoutinesPaused);
        });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void AutomaticRoutineMenu_RequiresAutomaticRoutinesAndKeepsResumeReachable(bool hasAutomaticRoutines, bool paused)
    {
        var entries = AppTrayMenuBuilder.BuildTrayMenuEntries(false, null, false, null, null, false, null, null, [], paused, hasAutomaticRoutines);
        if (hasAutomaticRoutines)
        {
            var automation = Assert.Single(entries, entry => entry.Kind == AppTrayMenuBuilder.TrayMenuEntryKind.Automation);
            Assert.Equal(paused ? "Automatic routines (paused)" : "Automatic routines", automation.Label);
            Assert.Equal(paused, automation.Children!.Any(entry => entry.Kind == AppTrayMenuBuilder.TrayMenuEntryKind.ResumeAutomatic));
        }
        else
        {
            Assert.DoesNotContain(entries, entry => entry.Kind == AppTrayMenuBuilder.TrayMenuEntryKind.Automation);
            Assert.Equal(paused, entries.Any(entry => entry.Kind == AppTrayMenuBuilder.TrayMenuEntryKind.ResumeAutomatic));
        }
    }

    [Fact]
    public void AutomaticRoutineMenu_TimedPauseShowsResumeTimeAndOffersIndefinitePauseOption()
    {
        DateTimeOffset resumeAt = new(2026, 12, 7, 18, 30, 0, TimeSpan.Zero);

        var timedWithRoutines = AppTrayMenuBuilder.BuildTrayMenuEntries(
            false, null, false, null, null, false, null, null, [],
            automaticPaused: true, hasAutomaticRoutines: true, automaticResumeUtc: resumeAt);
        var timedAutomation = Assert.Single(timedWithRoutines, e => e.Kind == AppTrayMenuBuilder.TrayMenuEntryKind.Automation);
        Assert.Equal("Diag_PauseUntil", timedAutomation.LocalizedDetail?.Key);
        Assert.Contains(timedAutomation.Children!, e => e.Kind == AppTrayMenuBuilder.TrayMenuEntryKind.ResumeAutomatic);
        Assert.Contains(timedAutomation.Children!, e => e.Kind == AppTrayMenuBuilder.TrayMenuEntryKind.PauseAutomaticCustom);
        Assert.Contains(timedAutomation.Children!, e => e.Kind == AppTrayMenuBuilder.TrayMenuEntryKind.PauseAutomatic);

        var indefiniteWithRoutines = AppTrayMenuBuilder.BuildTrayMenuEntries(
            false, null, false, null, null, false, null, null, [],
            automaticPaused: true, hasAutomaticRoutines: true, automaticResumeUtc: null);
        var indefiniteAutomation = Assert.Single(indefiniteWithRoutines, e => e.Kind == AppTrayMenuBuilder.TrayMenuEntryKind.Automation);
        Assert.Null(indefiniteAutomation.LocalizedDetail);
        Assert.DoesNotContain(indefiniteAutomation.Children!, e => e.Kind == AppTrayMenuBuilder.TrayMenuEntryKind.PauseAutomatic);

        var timedWithoutRoutines = AppTrayMenuBuilder.BuildTrayMenuEntries(
            false, null, false, null, null, false, null, null, [],
            automaticPaused: true, hasAutomaticRoutines: false, automaticResumeUtc: resumeAt);
        var topResume = Assert.Single(timedWithoutRoutines, e => e.Kind == AppTrayMenuBuilder.TrayMenuEntryKind.ResumeAutomatic);
        Assert.Equal("Diag_PauseUntil", topResume.LocalizedDetail?.Key);
        TestExecutionGuards.RunSta(() =>
        {
            var language = new LocalizationService("en");
            foreach (var entry in new[] { timedAutomation, topResume })
            {
                var item = AppTrayMenuBuilder.CreateTrayMenuItem(entry);
                LocalizationContext.SetService(item, language);
                var detail = Assert.IsType<TextBlock>(Assert.IsType<StackPanel>(item.Header).Children[1]);
                foreach (var option in LocalizationService.Languages)
                {
                    language.SetLanguage(option.Code);
                    Assert.Equal(language.Format(entry.LocalizedDetail!), detail.Text);
                    Assert.Equal(language.Speech.Format(entry.LocalizedDetail!), AutomationProperties.GetHelpText(item));
                }
            }
        });
    }
    [Trait(TestCategories.Name, TestCategories.Integration)]
    [Trait(TestCategories.Name, TestCategories.VisualWpf)]
    [VisualIntegrationFact]
    public void RepeatedBalloonClicks_OpenMainWindowAndHonorShutdown()
    {
        if (!TestExecutionGuards.RequireVisualWpfIntegrationEnabled(nameof(RepeatedBalloonClicks_OpenMainWindowAndHonorShutdown)))
        {
            return;
        }

        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var actions = new RecordingTrayRuntimeActions
            {
                TrayDoubleClickAction = TrayLeftClickAction.ToggleWindow,
            };
            var manager = new RecordingMainWindowManager();
            using var service = CreateTrayService(actions, manager);
            Assert.True(service.EnsureVisible());
            TaskbarIcon icon = Assert.IsType<TaskbarIcon>(service.TaskbarIconForTests);

            icon.RaiseEvent(new RoutedEventArgs(TaskbarIcon.TrayBalloonTipClickedEvent));
            Assert.Empty(manager.ShowTargets);
            TestPrivateAccess.RunTaskOnDispatcher(Dispatcher.CurrentDispatcher.InvokeAsync(
                static () => { }, DispatcherPriority.ContextIdle).Task);
            Assert.Equal([MainWindowOpenTarget.Default], manager.ShowTargets);

            icon.RaiseEvent(new RoutedEventArgs(TaskbarIcon.TrayBalloonTipClickedEvent));
            TestPrivateAccess.RunTaskOnDispatcher(Dispatcher.CurrentDispatcher.InvokeAsync(
                static () => { }, DispatcherPriority.ContextIdle).Task);
            Assert.Equal([MainWindowOpenTarget.Default, MainWindowOpenTarget.Default], manager.ShowTargets);

            service.BeginShutdown();
            icon.RaiseEvent(new RoutedEventArgs(TaskbarIcon.TrayBalloonTipClickedEvent));
            TestPrivateAccess.RunTaskOnDispatcher(Dispatcher.CurrentDispatcher.InvokeAsync(
                static () => { }, DispatcherPriority.ContextIdle).Task);
            Assert.Equal(2, manager.ShowTargets.Count);
        });
    }

    [Theory]
    [InlineData(0, true, false)]
    [InlineData(2, false, false)]
    [InlineData(2, true, true)]
    public void ShouldShowSwitchMenuItem_RequiresDevicesAndEnabledState(int cycleDeviceCount, bool hotkeysEnabled, bool expected)
    {
        bool actual = AppTrayMenuBuilder.ShouldShowSwitchMenuItem(cycleDeviceCount, hotkeysEnabled);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void BuildTrayMenuEntries_WhenWindowIsHidden_UsesSingleShowActionAndStableFooter()
    {
        IReadOnlyList<AppTrayMenuBuilder.TrayMenuEntry> entries = AppTrayMenuBuilder.BuildTrayMenuEntries(
            isWindowVisible: false,
            toggleAppVisibilityHotkey: null,
            hasOutputCycle: false,
            outputDeviceName: null,
            outputSwitchHotkey: null,
            hasInputCycle: false,
            inputDeviceName: null,
            inputSwitchHotkey: null,
            routines: []);

        Assert.Collection(
            entries,
            entry => Assert.Equal(AppTrayMenuBuilder.TrayMenuEntryKind.ShowWindow, entry.Kind),
            entry => Assert.Equal(AppTrayMenuBuilder.TrayMenuEntryKind.QuickMixer, entry.Kind),
            entry => Assert.Equal(AppTrayMenuBuilder.TrayMenuEntryKind.QuickDevicePicker, entry.Kind),
            entry => Assert.Equal(AppTrayMenuBuilder.TrayMenuEntryKind.NowPlaying, entry.Kind),
            entry => Assert.Equal(AppTrayMenuBuilder.TrayMenuEntryKind.Separator, entry.Kind),
            entry => Assert.Equal(AppTrayMenuBuilder.TrayMenuEntryKind.WindowsAudioSettings, entry.Kind),
            entry => Assert.Equal(AppTrayMenuBuilder.TrayMenuEntryKind.Settings, entry.Kind),
            entry => Assert.Equal(AppTrayMenuBuilder.TrayMenuEntryKind.ResetWindowLayout, entry.Kind),
            entry => Assert.Equal(AppTrayMenuBuilder.TrayMenuEntryKind.Exit, entry.Kind));
        Assert.Equal("Show AudioPilot", entries[0].Label);
        Assert.Equal("Quick Mixer", entries[1].Label);
        Assert.Equal("Device picker", entries[2].Label);
        AppTrayMenuBuilder.TrayMenuEntry bluetooth = Assert.Single(entries.Single(entry => entry.Kind == AppTrayMenuBuilder.TrayMenuEntryKind.WindowsAudioSettings).Children!,
            entry => entry.Kind == AppTrayMenuBuilder.TrayMenuEntryKind.WindowsBluetoothSettings);
        Assert.Equal("Open Bluetooth settings", bluetooth.Label);
    }

    [Fact]
    public void BuildTrayMenuEntries_WhenVisibleWithDevicesAndRoutine_PreservesDetailsAndHotkey()
    {
        var routine = new AppTrayMenuBuilder.TrayRoutine("desk-routine", "  Desk  ", "  Ctrl+F8  ");

        IReadOnlyList<AppTrayMenuBuilder.TrayMenuEntry> entries = AppTrayMenuBuilder.BuildTrayMenuEntries(
            isWindowVisible: true,
            toggleAppVisibilityHotkey: "  Ctrl+Alt+H  ",
            hasOutputCycle: true,
            outputDeviceName: "  Headphones  ",
            outputSwitchHotkey: "  Ctrl+Alt+Multiply  ",
            hasInputCycle: true,
            inputDeviceName: null,
            inputSwitchHotkey: "  Ctrl+Prior  ",
            routines: [routine],
            quickMixerHotkey: "  Ctrl+Alt+M  ",
            quickDevicePickerHotkey: "  Ctrl+Alt+P  ");

        Assert.Equal(AppTrayMenuBuilder.TrayMenuEntryKind.HideWindow, entries[0].Kind);
        Assert.Equal("Hide AudioPilot", entries[0].Label);
        Assert.Equal("Ctrl+Alt+H", entries[0].GestureText);

        AppTrayMenuBuilder.TrayMenuEntry quickMixer = Assert.Single(entries, entry => entry.Kind == AppTrayMenuBuilder.TrayMenuEntryKind.QuickMixer);
        Assert.Equal("Ctrl+Alt+M", quickMixer.GestureText);

        AppTrayMenuBuilder.TrayMenuEntry quickPicker = Assert.Single(entries, entry => entry.Kind == AppTrayMenuBuilder.TrayMenuEntryKind.QuickDevicePicker);
        Assert.Equal("Ctrl+Alt+P", quickPicker.GestureText);

        AppTrayMenuBuilder.TrayMenuEntry output = Assert.Single(entries, entry => entry.Kind == AppTrayMenuBuilder.TrayMenuEntryKind.SwitchOutput);
        Assert.Equal("Headphones", output.Detail);
        Assert.Equal("Ctrl+Alt+Num *", output.GestureText);

        AppTrayMenuBuilder.TrayMenuEntry input = Assert.Single(entries, entry => entry.Kind == AppTrayMenuBuilder.TrayMenuEntryKind.SwitchInput);
        Assert.Null(input.Detail);
        Assert.Equal("Tray_Unavailable", input.LocalizedDetail?.Key);
        Assert.Equal("Ctrl+Page Up", input.GestureText);

        AppTrayMenuBuilder.TrayMenuEntry routineEntry = Assert.Single(entries, entry => entry.Kind == AppTrayMenuBuilder.TrayMenuEntryKind.Routine);
        Assert.Equal("Desk", routineEntry.Label);
        Assert.Equal("Ctrl+F8", routineEntry.GestureText);
        Assert.Equal("desk-routine", routineEntry.RoutineId);
        Assert.DoesNotContain(entries, entry => entry.Kind == AppTrayMenuBuilder.TrayMenuEntryKind.Automation);
    }

    [Fact]
    public void BuildTrayMenuEntries_IgnoresInvalidRoutineWithoutLeavingDuplicateSeparators()
    {
        IReadOnlyList<AppTrayMenuBuilder.TrayMenuEntry> entries = AppTrayMenuBuilder.BuildTrayMenuEntries(
            isWindowVisible: false,
            toggleAppVisibilityHotkey: " ",
            hasOutputCycle: false,
            outputDeviceName: null,
            outputSwitchHotkey: " Ctrl+Alt+O ",
            hasInputCycle: false,
            inputDeviceName: null,
            inputSwitchHotkey: " Ctrl+Alt+I ",
            routines: [new("", "Invalid", "")]);

        Assert.DoesNotContain(entries, entry => entry.Kind == AppTrayMenuBuilder.TrayMenuEntryKind.Routine);
        Assert.Equal(1, entries.Count(entry => entry.Kind == AppTrayMenuBuilder.TrayMenuEntryKind.Separator));
        Assert.DoesNotContain(entries.Zip(entries.Skip(1)), pair =>
            pair.First.Kind == AppTrayMenuBuilder.TrayMenuEntryKind.Separator && pair.Second.Kind == AppTrayMenuBuilder.TrayMenuEntryKind.Separator);
    }

    [Fact]
    public void RunTrayRoutine_ResolvesAnIndependentCopyInSavedOrder()
    {
        var hidden = new AudioRoutine { Id = "hidden", Enabled = true, ShowInTrayMenu = false };
        var selected = new AudioRoutine { Id = "desk", Name = "Desk", Enabled = true, ShowInTrayMenu = true };
        AudioRoutine[] saved = [hidden, selected];

        Assert.False(AppViewModelTrayRoutineHelper.TryResolveTrayRoutine("hidden", saved, out _));
        Assert.True(AppViewModelTrayRoutineHelper.TryResolveTrayRoutine("DESK", saved, out AudioRoutine copy));
        Assert.NotSame(selected, copy);
        Assert.Equal(2, copy.DisplayOrder);
        copy.Name = "Edited copy";
        Assert.Equal("Desk", selected.Name);
    }

    [Theory]
    [InlineData(1040, 96u, 560d)]
    [InlineData(1040, 144u, 560d)]
    [InlineData(600, 144u, 376d)]
    [InlineData(200, 192u, 76d)]
    [InlineData(0, 96u, 560d)]
    [InlineData(1040, 0u, 560d)]
    public void CalculateTrayMenuMaxHeight_UsesMonitorDpiAndSafeBounds(int workAreaHeightPx, uint dpiY, double expected)
    {
        double actual = AppTrayMenuBuilder.CalculateTrayMenuMaxHeight(workAreaHeightPx, dpiY);

        Assert.Equal(expected, actual, precision: 8);
    }

    [Fact]
    public void TrayLabelsPreserveDeviceAndRoutineNamesThatMatchFallbackText()
    {
        TestExecutionGuards.RunSta(() =>
        {
            var entries = AppTrayMenuBuilder.BuildTrayMenuEntries(false, null, true, "Unavailable", null,
                true, null, null, [new("one", "Unnamed routine", ""), new("two", " ", "")]);
            var language = new LocalizationService("es");
            var items = entries.Where(e => e.Kind is AppTrayMenuBuilder.TrayMenuEntryKind.SwitchOutput
                    or AppTrayMenuBuilder.TrayMenuEntryKind.SwitchInput or AppTrayMenuBuilder.TrayMenuEntryKind.Routine)
                .Select(AppTrayMenuBuilder.CreateTrayMenuItem).ToArray();
            foreach (var item in items) LocalizationContext.SetService(item, language);
            Assert.Equal("Dispositivo actual: Unavailable", AutomationProperties.GetHelpText(items[0]));
            Assert.Equal("Dispositivo actual: No disponible", AutomationProperties.GetHelpText(items[1]));
            Assert.Equal("Unnamed routine", AutomationProperties.GetName(items[2]));
            Assert.Equal("Rutina sin nombre", AutomationProperties.GetName(items[3]));
        });
    }

    [Fact]
    public void CreateTrayMenuItem_ProvidesAutomationMetadataAndDeviceHelpText()
    {
        TestExecutionGuards.RunSta(() =>
        {
            AppTrayMenuBuilder.TrayMenuEntry entry = new(
                AppTrayMenuBuilder.TrayMenuEntryKind.SwitchOutput,
                "Switch output",
                "Headphones",
                "Ctrl+F8");

            MenuItem item = AppTrayMenuBuilder.CreateTrayMenuItem(entry);

            Assert.Equal("Switch output", AutomationProperties.GetName(item));
            Assert.Equal("Current device: Headphones", AutomationProperties.GetHelpText(item));
            Assert.Equal("Ctrl+F8", item.InputGestureText);
            System.Windows.Shapes.Path glyph = Assert.IsType<System.Windows.Shapes.Path>(item.Icon);
            Assert.Equal(16d, glyph.Width);
            Assert.Equal(16d, glyph.Height);
            StackPanel header = Assert.IsType<StackPanel>(item.Header);
            Assert.Equal(2, header.Children.Count);
            Assert.Equal(HorizontalAlignment.Stretch, header.HorizontalAlignment);
        });
    }

    [Fact]
    public void TrayMenu_QuickPanelsExecuteAndWindowsSettingsSubmenuUsesDistinctGlyphs()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var actions = new RecordingTrayRuntimeActions();
            using var service = CreateTrayService(actions, new RecordingMainWindowManager());

            Assert.True(service.ExecuteEntryAsync(
                new AppTrayMenuBuilder.TrayMenuEntry(AppTrayMenuBuilder.TrayMenuEntryKind.QuickMixer, "Quick mixer"))
                .GetAwaiter().GetResult());
            Assert.True(service.ExecuteEntryAsync(
                new AppTrayMenuBuilder.TrayMenuEntry(AppTrayMenuBuilder.TrayMenuEntryKind.QuickDevicePicker, "Device picker"))
                .GetAwaiter().GetResult());
            Assert.Equal(1, actions.QuickMixerShows);
            Assert.Equal(1, actions.QuickDevicePickerShows);

            static void AssertGlyph(AppTrayMenuBuilder.TrayMenuEntryKind kind, System.Windows.Media.Geometry expected)
            {
                MenuItem item = AppTrayMenuBuilder.CreateTrayMenuItem(new(kind, "Menu item"));
                Assert.Same(expected, Assert.IsType<System.Windows.Shapes.Path>(item.Icon).Data);
            }

            AssertGlyph(AppTrayMenuBuilder.TrayMenuEntryKind.QuickMixer, AppMenuGlyphs.QuickMixer);
            AssertGlyph(AppTrayMenuBuilder.TrayMenuEntryKind.NowPlaying, AppMenuGlyphs.Media);
            AssertGlyph(AppTrayMenuBuilder.TrayMenuEntryKind.QuickDevicePicker, AppMenuGlyphs.Headphones);
            AssertGlyph(AppTrayMenuBuilder.TrayMenuEntryKind.Settings, AppMenuGlyphs.Settings);
            AssertGlyph(AppTrayMenuBuilder.TrayMenuEntryKind.WindowsAudioSettings, AppMenuGlyphs.WindowsAudio);
            AssertGlyph(AppTrayMenuBuilder.TrayMenuEntryKind.WindowsSoundSettings, AppMenuGlyphs.Output);
            AssertGlyph(AppTrayMenuBuilder.TrayMenuEntryKind.WindowsVolumeMixer, AppMenuGlyphs.VolumeMixer);
            AssertGlyph(AppTrayMenuBuilder.TrayMenuEntryKind.MicrophonePrivacy, AppMenuGlyphs.MicrophonePrivacy);
            AssertGlyph(AppTrayMenuBuilder.TrayMenuEntryKind.WindowsBluetoothSettings, AppMenuGlyphs.Bluetooth);
            AssertGlyph(AppTrayMenuBuilder.TrayMenuEntryKind.ResetWindowLayout, AppMenuGlyphs.RestoreWindow);
            AssertGlyph(AppTrayMenuBuilder.TrayMenuEntryKind.Automation, AppMenuGlyphs.Workflow);
            AssertGlyph(AppTrayMenuBuilder.TrayMenuEntryKind.Routine, AppMenuGlyphs.Routine);
            AssertGlyph(AppTrayMenuBuilder.TrayMenuEntryKind.PauseAutomatic, AppMenuGlyphs.Pause);
        });
    }

    [Fact]
    public void TrayMenu_EscapeOnlyReturnsFocusAtTopLevelAndResetsOnMouseInput()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var application = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            using var service = new AppTrayIconService(application, new RecordingAppDialogService());
            var menu = new ContextMenu();
            var submenuParent = new PopupFreeMenuItem { Header = "Parent" };
            submenuParent.Items.Add(new MenuItem { Header = "Child" });
            menu.Items.Add(submenuParent);

            var keySource = new TestKeyboardSource();
            var escape = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, keySource, 0, System.Windows.Input.Key.Escape)
            {
                RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent,
            };

            TestPrivateAccess.InvokeNonPublic(service, "OnContextMenuPreviewKeyDown", menu, escape);
            Assert.True(TestPrivateAccess.GetField<bool>(service, "_returnFocusToTray"));

            var click = new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
            {
                RoutedEvent = System.Windows.Input.Mouse.PreviewMouseDownEvent,
            };
            TestPrivateAccess.InvokeNonPublic(service, "OnContextMenuPreviewMouseDown", menu, click);
            Assert.False(TestPrivateAccess.GetField<bool>(service, "_returnFocusToTray"));

            submenuParent.IsSubmenuOpen = true;
            Assert.True(submenuParent.IsSubmenuOpen);
            TestPrivateAccess.InvokeNonPublic(service, "OnContextMenuPreviewKeyDown", menu, escape);
            Assert.False(TestPrivateAccess.GetField<bool>(service, "_returnFocusToTray"));
            submenuParent.IsSubmenuOpen = false;
        });
    }

    [Fact]
    public void AppContextMenuStyle_AlignsMixedIconItemsAndCollapsesIconlessMenus()
    {
        TestExecutionGuards.EnsureSharedWpfApplication();
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            WindowThemeHelper.ApplyApplicationThemeResources(AppTheme.Dark);
            Style menuStyle = Assert.IsType<Style>(Application.Current.FindResource("AppContextMenuStyle"));
            Style itemStyle = Assert.IsType<Style>(Application.Current.FindResource("AppContextMenuItemStyle"));

            var mixedMenu = new ContextMenu { Style = menuStyle };
            var withIcon = new MenuItem
            {
                Header = "Always on top",
                Icon = Application.Current.FindResource("AppMenuCheckIcon"),
                Style = itemStyle,
            };
            var withoutIcon = new MenuItem { Header = "Move", Style = itemStyle };
            mixedMenu.Items.Add(withIcon);
            mixedMenu.Items.Add(withoutIcon);
            mixedMenu.Measure(new Size(340, 400));
            mixedMenu.Arrange(new Rect(mixedMenu.DesiredSize));
            mixedMenu.UpdateLayout();

            var withIconGrid = Assert.Single(WpfVisualTree.Descendants(withIcon).OfType<Grid>(), grid => grid.ColumnDefinitions.Count == 3);
            var withoutIconGrid = Assert.Single(WpfVisualTree.Descendants(withoutIcon).OfType<Grid>(), grid => grid.ColumnDefinitions.Count == 3);
            Assert.True(withIconGrid.ColumnDefinitions[0].ActualWidth >= 24d);
            Assert.Equal(withIconGrid.ColumnDefinitions[0].ActualWidth, withoutIconGrid.ColumnDefinitions[0].ActualWidth, 4);

            var plainMenu = new ContextMenu { Style = menuStyle };
            var plainItem = new MenuItem { Header = "Pin app", Style = itemStyle };
            plainMenu.Items.Add(plainItem);
            plainMenu.Measure(new Size(340, 400));
            plainMenu.Arrange(new Rect(plainMenu.DesiredSize));
            plainMenu.UpdateLayout();

            var plainGrid = Assert.Single(WpfVisualTree.Descendants(plainItem).OfType<Grid>(), grid => grid.ColumnDefinitions.Count == 3);
            Assert.Equal(0d, plainGrid.ColumnDefinitions[0].ActualWidth, 4);
        });
    }

    private sealed class PopupFreeMenuItem : MenuItem
    {
        static PopupFreeMenuItem()
        {
            IsSubmenuOpenProperty.OverrideMetadata(
                typeof(PopupFreeMenuItem),
                new FrameworkPropertyMetadata(false, null, static (_, value) => value));
        }
    }

    [Fact]
    public void TraySubmenusReuseStableCommandsAndRefreshAfterPausing()
    {
        TestExecutionGuards.RunSta(() =>
        {
            var menu = new ContextMenu();
            List<AppTrayMenuBuilder.TrayMenuEntryKind> calls = [];
            void Refresh(bool paused)
            {
                var entries = AppTrayMenuBuilder.BuildTrayMenuEntries(false, null, false, null, null, false, null, null, [], paused, hasAutomaticRoutines: true);
                AppTrayMenuBuilder.UpdateMenuItems(menu, entries, (item, entry) => item.Click += (_, _) => calls.Add(entry.Kind));
            }

            MenuItem Find(AppTrayMenuBuilder.TrayMenuEntryKind kind) =>
                menu.Items.OfType<MenuItem>().Single(item => item.Tag is AppTrayMenuBuilder.TrayMenuEntry entry && entry.Kind == kind);

            Refresh(false);
            var settings = Find(AppTrayMenuBuilder.TrayMenuEntryKind.WindowsAudioSettings);
            var automatic = Find(AppTrayMenuBuilder.TrayMenuEntryKind.Automation);
            Refresh(false);
            Assert.Same(automatic, Find(AppTrayMenuBuilder.TrayMenuEntryKind.Automation));
            Assert.IsType<MenuItem>(automatic.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            Refresh(true);
            Assert.Same(settings, Find(AppTrayMenuBuilder.TrayMenuEntryKind.WindowsAudioSettings));
            var paused = Find(AppTrayMenuBuilder.TrayMenuEntryKind.Automation);
            Assert.NotSame(automatic, paused);
            Assert.IsType<MenuItem>(paused.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal([AppTrayMenuBuilder.TrayMenuEntryKind.PauseAutomatic15, AppTrayMenuBuilder.TrayMenuEntryKind.ResumeAutomatic], calls);
        });
    }

    [Fact]
    public void UpdateMenuItems_ReusesUnchangedCommandsAndReplacesChangedActions()
    {
        TestExecutionGuards.RunSta(() =>
        {
            var menu = new ContextMenu();
            AppTrayMenuBuilder.TrayMenuEntry routine = new(AppTrayMenuBuilder.TrayMenuEntryKind.Routine, "Desk", RoutineId: "first");
            List<string?> calls = [];
            void Attach(MenuItem item, AppTrayMenuBuilder.TrayMenuEntry entry) => item.Click += (_, _) => calls.Add(entry.RoutineId);

            AppTrayMenuBuilder.UpdateMenuItems(menu, [routine, AppTrayMenuBuilder.TrayMenuEntry.Separator], Attach);
            var original = Assert.IsType<MenuItem>(menu.Items[0]);
            AppTrayMenuBuilder.UpdateMenuItems(menu, [routine], Attach);
            Assert.Same(original, Assert.Single(menu.Items.Cast<object>()));
            original.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            AppTrayMenuBuilder.UpdateMenuItems(menu, [routine with { RoutineId = "second" }], Attach);
            var replacement = Assert.IsType<MenuItem>(menu.Items[0]);
            Assert.NotSame(original, replacement);
            replacement.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(["first", "second"], calls);

            AppTrayMenuBuilder.UpdateMenuItems(menu, [routine with { Label = "Studio", GestureText = "Ctrl+1" }], Attach);
            var renamed = Assert.IsType<MenuItem>(menu.Items[0]);
            Assert.Equal("Studio", AutomationProperties.GetName(renamed));
            Assert.Equal("Ctrl+1", renamed.InputGestureText);
        });
    }

    [Fact]
    public void CreateTrayMenuItem_ReusesFrozenGlyphGeometryAcrossMenuRefreshes()
    {
        TestExecutionGuards.RunSta(() =>
        {
            AppTrayMenuBuilder.TrayMenuEntry entry = new(AppTrayMenuBuilder.TrayMenuEntryKind.SwitchOutput, "Switch output");

            MenuItem first = AppTrayMenuBuilder.CreateTrayMenuItem(entry);
            MenuItem second = AppTrayMenuBuilder.CreateTrayMenuItem(entry);

            System.Windows.Shapes.Path firstGlyph = Assert.IsType<System.Windows.Shapes.Path>(first.Icon);
            System.Windows.Shapes.Path secondGlyph = Assert.IsType<System.Windows.Shapes.Path>(second.Icon);
            Assert.Same(firstGlyph.Data, secondGlyph.Data);
            Assert.True(firstGlyph.Data.IsFrozen);
        });
    }

    [Fact]
    public void SchedulePresentationPrewarm_RunsOnceAtDispatcherIdleWithoutCreatingTrayIcon()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            Application application = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            WindowThemeHelper.ApplyApplicationThemeResources(AppTheme.Dark);
            var service = new AppTrayIconService(application, new RecordingAppDialogService());

            service.SchedulePresentationPrewarm();
            service.SchedulePresentationPrewarm();
            Task idle = application.Dispatcher.InvokeAsync(static () => { }, System.Windows.Threading.DispatcherPriority.SystemIdle).Task;
            TestPrivateAccess.RunTaskOnDispatcher(idle);

            Assert.True(service.IsPresentationPrewarmedForTests);
            Assert.Equal(1, service.PresentationPrewarmAttemptCountForTests);
            Assert.False(service.IsReady);
            service.Dispose();
        });
    }

    [Fact]
    public void ExecuteEntryAsync_Show_UsesWindowManagerWithoutPrecreatingAWindow()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var actions = new RecordingTrayRuntimeActions();
            var manager = new RecordingMainWindowManager();
            var service = CreateTrayService(actions, manager);

            bool result = service.ExecuteEntryAsync(
                new AppTrayMenuBuilder.TrayMenuEntry(AppTrayMenuBuilder.TrayMenuEntryKind.ShowWindow, "Show AudioPilot"))
                .GetAwaiter()
                .GetResult();

            Assert.True(result);
            Assert.Equal(1, actions.ShowRequests);
            Assert.Equal([MainWindowOpenTarget.Default], manager.ShowTargets);
            Assert.False(manager.IsCreated);
        });
    }

    [Trait(TestCategories.Name, TestCategories.Integration)]
    [Trait(TestCategories.Name, TestCategories.VisualWpf)]
    [VisualIntegrationFact]
    public void TaskbarDoubleClick_UsesTheSameShowPathAsTheMenuCommand()
    {
        if (!TestExecutionGuards.RequireVisualWpfIntegrationEnabled(nameof(TaskbarDoubleClick_UsesTheSameShowPathAsTheMenuCommand)))
        {
            return;
        }

        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var actions = new RecordingTrayRuntimeActions
            {
                TrayDoubleClickAction = TrayLeftClickAction.ToggleWindow,
            };
            var manager = new RecordingMainWindowManager();
            using var service = CreateTrayService(actions, manager);

            Assert.True(service.EnsureVisible());
            TaskbarIcon taskbarIcon = Assert.IsType<TaskbarIcon>(service.TaskbarIconForTests);

            taskbarIcon.RaiseEvent(new RoutedEventArgs(TaskbarIcon.TrayMouseDoubleClickEvent));
            Assert.Equal(0, actions.WindowToggles);

            Task dispatcherDrain = Dispatcher.CurrentDispatcher.InvokeAsync(
                static () => { },
                DispatcherPriority.ContextIdle).Task;
            TestPrivateAccess.RunTaskOnDispatcher(dispatcherDrain);

            Assert.Equal(1, actions.WindowToggles);

            taskbarIcon.RaiseEvent(new RoutedEventArgs(TaskbarIcon.TrayMouseDoubleClickEvent));
            service.BeginShutdown();
            TestPrivateAccess.RunTaskOnDispatcher(Dispatcher.CurrentDispatcher.InvokeAsync(
                static () => { }, DispatcherPriority.ContextIdle).Task);
            Assert.Equal(1, actions.WindowToggles);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExecuteEntryAsync_SettingsAndLayoutReset_RequestTheirTargetWindow(bool resetLayout)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var actions = new RecordingTrayRuntimeActions();
            var manager = new RecordingMainWindowManager();
            var service = CreateTrayService(actions, manager);

            bool result = service.ExecuteEntryAsync(
                new AppTrayMenuBuilder.TrayMenuEntry(resetLayout ? AppTrayMenuBuilder.TrayMenuEntryKind.ResetWindowLayout : AppTrayMenuBuilder.TrayMenuEntryKind.Settings, "Window action"))
                .GetAwaiter()
                .GetResult();

            Assert.True(result);
            Assert.Equal(resetLayout ? 0 : 1, actions.SettingsSelections);
            Assert.Equal(1, actions.ShowRequests);
            Assert.Equal([resetLayout ? MainWindowOpenTarget.Default : MainWindowOpenTarget.Settings], manager.ShowTargets);
            if (resetLayout) Assert.Equal(new(Reset: true), Assert.Single(manager.LayoutChanges));
            else Assert.Empty(manager.LayoutChanges);
        });
    }

    [Trait(TestCategories.Name, TestCategories.Integration)]
    [Trait(TestCategories.Name, TestCategories.VisualWpf)]
    [VisualIntegrationTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void MenuClick_WaitsForNativeCloseAndHonorsShutdown(bool settings, bool shutdown)
    {
        if (!TestExecutionGuards.RequireVisualWpfIntegrationEnabled(nameof(MenuClick_WaitsForNativeCloseAndHonorsShutdown)))
        {
            Assert.Skip(TestExecutionGuards.GetVisualWpfSkipReason());
        }

        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var actions = new RecordingTrayRuntimeActions
            {
                TrayDoubleClickAction = TrayLeftClickAction.ToggleWindow,
            };
            var manager = new RecordingMainWindowManager();
            using var service = CreateTrayService(actions, manager);
            Assert.True(service.EnsureVisible());
            TaskbarIcon icon = Assert.IsType<TaskbarIcon>(service.TaskbarIconForTests);
            ContextMenu menu = icon.ContextMenu;
            bool menuClosed = false;
            long closeStarted = 0;
            bool? menuClosedWhenShowRequested = null;
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnClosed(object? sender, RoutedEventArgs args)
            {
                output.WriteLine($"Tray close completed in {Stopwatch.GetElapsedTime(closeStarted).TotalMilliseconds:F1} ms");
                menuClosed = true;
                closed.TrySetResult();
            }
            menu.Closed += OnClosed;
            actions.ShowAsync = (target, token) =>
            {
                menuClosedWhenShowRequested = menuClosed;
                shown.TrySetResult();
                return manager.ShowAsync(target, cancellationToken: token);
            };

            try
            {
                menu.IsOpen = true;
                icon.RaiseEvent(new RoutedEventArgs(TaskbarIcon.TrayContextMenuOpenEvent));
                TestPrivateAccess.RunTaskOnDispatcher(Dispatcher.CurrentDispatcher.InvokeAsync(
                    static () => { }, DispatcherPriority.ContextIdle).Task);
                Popup popup = Assert.IsType<Popup>(LogicalTreeHelper.GetParent(menu));
                Assert.Equal(PopupAnimation.None, popup.PopupAnimation);
                string name = LocalizationService.Default[settings ? "Common_Settings" : "Tray_ShowAudioPilot"];
                MenuItem item = menu.Items.OfType<MenuItem>().Single(candidate =>
                    AutomationProperties.GetName(candidate) == name);
                closeStarted = Stopwatch.GetTimestamp();
                menu.IsOpen = false;
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

                if (shutdown)
                {
                    service.BeginShutdown();
                    TestPrivateAccess.RunTaskOnDispatcher(closed.Task.WaitAsync(TimeSpan.FromSeconds(5)));
                    TestPrivateAccess.RunTaskOnDispatcher(Dispatcher.CurrentDispatcher.InvokeAsync(
                        static () => { }, DispatcherPriority.ContextIdle).Task);
                    Assert.Empty(manager.ShowTargets);
                    Assert.Equal(0, actions.ShowRequests);
                    Assert.Equal(0, actions.SettingsSelections);
                    return;
                }

                TestPrivateAccess.RunTaskOnDispatcher(Task.WhenAll(closed.Task, shown.Task).WaitAsync(TimeSpan.FromSeconds(5)));
                Assert.Equal(SystemParameters.MenuPopupAnimation, popup.PopupAnimation);
                Assert.True(menuClosed);
                Assert.True(menuClosedWhenShowRequested);
                Assert.Equal([settings ? MainWindowOpenTarget.Settings : MainWindowOpenTarget.Default], manager.ShowTargets);
                Assert.Equal(settings ? 1 : 0, actions.SettingsSelections);
            }
            finally
            {
                menu.Closed -= OnClosed;
                menu.IsOpen = false;
            }
        });
    }

    [Fact]
    public void ExecuteEntryAsync_Hide_DoesNotCreateAWindow()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var actions = new RecordingTrayRuntimeActions();
            var manager = new RecordingMainWindowManager();
            var service = CreateTrayService(actions, manager);

            bool result = service.ExecuteEntryAsync(
                new AppTrayMenuBuilder.TrayMenuEntry(AppTrayMenuBuilder.TrayMenuEntryKind.HideWindow, "Hide AudioPilot"))
                .GetAwaiter()
                .GetResult();

            Assert.True(result);
            Assert.Equal(1, actions.HideRequests);
            Assert.Empty(manager.ShowTargets);
            Assert.False(manager.IsCreated);
        });
    }

    [Fact]
    public void ExecuteEntryAsync_RuntimeCommandsRemainWindowless()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var actions = new RecordingTrayRuntimeActions();
            var manager = new RecordingMainWindowManager();
            int shutdownRequests = 0;
            var service = CreateTrayService(actions, manager, () =>
            {
                shutdownRequests++;
                return Task.CompletedTask;
            });

            service.ExecuteEntryAsync(new AppTrayMenuBuilder.TrayMenuEntry(AppTrayMenuBuilder.TrayMenuEntryKind.SwitchOutput, "Switch output")).GetAwaiter().GetResult();
            service.ExecuteEntryAsync(new AppTrayMenuBuilder.TrayMenuEntry(AppTrayMenuBuilder.TrayMenuEntryKind.SwitchInput, "Switch input")).GetAwaiter().GetResult();
            service.ExecuteEntryAsync(new AppTrayMenuBuilder.TrayMenuEntry(AppTrayMenuBuilder.TrayMenuEntryKind.Routine, "Desk", RoutineId: "routine-1")).GetAwaiter().GetResult();
            service.ExecuteEntryAsync(new AppTrayMenuBuilder.TrayMenuEntry(AppTrayMenuBuilder.TrayMenuEntryKind.Exit, "Exit")).GetAwaiter().GetResult();

            Assert.Equal(1, actions.OutputSwitches);
            Assert.Equal(1, actions.InputSwitches);
            Assert.Equal(["routine-1"], actions.RoutineIds);
            Assert.Equal(1, shutdownRequests);
            Assert.Empty(manager.ShowTargets);
            Assert.False(manager.IsCreated);
        });
    }

    [Fact]
    public void ExecuteEntryAsync_AfterShutdownBarrierRejectsTrayActions()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var actions = new RecordingTrayRuntimeActions();
            var manager = new RecordingMainWindowManager();
            var service = CreateTrayService(actions, manager);

            service.BeginShutdown();
            bool showResult = service.ExecuteEntryAsync(
                new AppTrayMenuBuilder.TrayMenuEntry(AppTrayMenuBuilder.TrayMenuEntryKind.ShowWindow, "Show AudioPilot"))
                .GetAwaiter()
                .GetResult();
            bool switchResult = service.ExecuteEntryAsync(
                new AppTrayMenuBuilder.TrayMenuEntry(AppTrayMenuBuilder.TrayMenuEntryKind.SwitchOutput, "Switch output"))
                .GetAwaiter()
                .GetResult();
            bool resetResult = service.ExecuteEntryAsync(
                new AppTrayMenuBuilder.TrayMenuEntry(AppTrayMenuBuilder.TrayMenuEntryKind.ResetWindowLayout, "Reset window layout"))
                .GetAwaiter().GetResult();

            Assert.False(showResult);
            Assert.False(switchResult);
            Assert.False(resetResult);
            Assert.Equal(0, actions.ShowRequests);
            Assert.Equal(0, actions.OutputSwitches);
            Assert.Empty(manager.ShowTargets);
            Assert.Empty(manager.LayoutChanges);
        });
    }

    [Fact]
    public void SelectRoutineListItem_SelectsBoundItem()
    {
        TestExecutionGuards.RunIsolatedSta(() =>
        {
            AudioRoutine routine = new() { Id = "routine-1", Name = "Desk" };
            ListBoxItem item = new()
            {
                DataContext = routine,
            };

            bool selected = MainWindow.SelectRoutineListItem(item);

            Assert.True(selected);
            Assert.True(item.IsSelected);
        });
    }

    [Fact]
    public void SelectRoutineListItem_ReturnsFalse_WhenItemHasNoRoutine()
    {
        TestExecutionGuards.RunIsolatedSta(() =>
        {
            bool selected = MainWindow.SelectRoutineListItem(new ListBoxItem());

            Assert.False(selected);
        });
    }

    [Fact]
    public void TryGetRoutineListItemFromEventSource_ResolvesDirectListBoxItem()
    {
        TestExecutionGuards.RunSta(() =>
        {
            AudioRoutine routine = new() { Id = "routine-1", Name = "Desk" };
            ListBoxItem item = new()
            {
                DataContext = routine,
            };

            bool resolved = MainWindow.TryGetRoutineListItemFromEventSource(item, out ListBoxItem? resolvedItem);

            Assert.True(resolved);
            Assert.Same(item, resolvedItem);
        });
    }

    private static AppTrayIconService CreateTrayService(
        RecordingTrayRuntimeActions actions,
        RecordingMainWindowManager manager,
        Func<Task>? shutdown = null,
        Func<TimeSpan>? getLeftClickDeferralDelay = null)
    {
        Application application = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var service = new AppTrayIconService(
            application,
            new RecordingAppDialogService(),
            getLeftClickDeferralDelay: getLeftClickDeferralDelay);
        actions.ShowAsync = (target, token) => manager.ShowAsync(target, cancellationToken: token);
        service.AttachRuntime(actions, manager, shutdown ?? (() => Task.CompletedTask));
        return service;
    }

    private sealed class RecordingTrayRuntimeActions : IAppTrayRuntimeActions
    {
        public bool AutomaticRoutinesPaused { get; private set; }
        public bool HasAutomaticRoutines { get; set; } = true;
        public TimeSpan? LastPauseDuration { get; private set; }
        public void PauseAutomaticRoutines(TimeSpan? duration) { AutomaticRoutinesPaused = true; LastPauseDuration = duration; }
        public void ResumeAutomaticRoutines() => AutomaticRoutinesPaused = false;
        public int OutputCycleDeviceCount => 0;
        public int InputCycleDeviceCount => 0;
        public bool OutputHotkeysEnabled => false;
        public bool InputHotkeysEnabled => false;
        public string? ToggleVisibilityHotkey => null;
        public (string? Output, string? Input) SwitchHotkeys => (null, null);
        public bool ThrowOnReadRoutines { get; set; }
        public IReadOnlyList<AppTrayMenuBuilder.TrayRoutine> Routines => ThrowOnReadRoutines
            ? throw new InvalidOperationException("Simulated routine enumeration failure.")
            : [];
        public int ShowRequests { get; private set; }
        public int HideRequests { get; private set; }
        public int SettingsSelections { get; private set; }
        public int OutputSwitches { get; private set; }
        public int InputSwitches { get; private set; }
        public int MuteOutputToggles { get; private set; }
        public int MuteInputToggles { get; private set; }
        public int DeafenToggles { get; private set; }
        public int WindowToggles { get; private set; }
        public int QuickMixerShows { get; private set; }
        public int QuickDevicePickerShows { get; private set; }
        public int QuickMixerToggles { get; private set; }
        public int QuickDevicePickerToggles { get; private set; }
        public TrayLeftClickAction TrayLeftClickAction { get; set; } = TrayLeftClickAction.None;
        public TrayLeftClickAction TrayDoubleClickAction { get; set; } = TrayLeftClickAction.None;
        public TrayLeftClickAction TrayMiddleClickAction { get; set; } = TrayLeftClickAction.None;
        public List<TrayLeftClickAction> DismissedFlyouts { get; } = [];
        public List<string> RoutineIds { get; } = [];
        public Func<MainWindowOpenTarget, CancellationToken, Task<bool>>? ShowAsync { get; set; }
        public Task<bool> RequestShowAsync(MainWindowOpenTarget target = MainWindowOpenTarget.Default)
        {
            ShowRequests++;
            return ShowAsync?.Invoke(target, CancellationToken.None) ?? Task.FromResult(true);
        }
        public Task<bool> ToggleWindowVisibilityAsync() { WindowToggles++; return Task.FromResult(true); }
        public void ShowQuickMixer() => QuickMixerShows++;
        public void ShowQuickDevicePicker() => QuickDevicePickerShows++;
        public void ToggleQuickMixerFromTray() => QuickMixerToggles++;
        public void ToggleQuickDevicePickerFromTray() => QuickDevicePickerToggles++;
        public void DismissUnpinnedQuickFlyout(TrayLeftClickAction action) => DismissedFlyouts.Add(action);
        public void RequestHide() => HideRequests++;
        public void SelectSettings() => SettingsSelections++;
        public Task SwitchOutputAsync() { OutputSwitches++; return Task.CompletedTask; }
        public Task SwitchInputAsync() { InputSwitches++; return Task.CompletedTask; }
        public Task<bool> ToggleMuteOutputAsync() { MuteOutputToggles++; return Task.FromResult(true); }
        public Task<bool> ToggleMuteInputAsync() { MuteInputToggles++; return Task.FromResult(true); }
        public Task<bool> ToggleDeafenAsync() { DeafenToggles++; return Task.FromResult(true); }
        public Task RunRoutineAsync(string routineId) { RoutineIds.Add(routineId); return Task.CompletedTask; }
    }

    private sealed class RecordingMainWindowManager : IAppMainWindowManager
    {
        public bool IsCreated { get; private set; }
        public bool IsVisible => false;
        public MainWindow? CurrentWindow => null;
        public List<MainWindowOpenTarget> ShowTargets { get; } = [];
        public List<WindowLayoutChange> LayoutChanges { get; } = [];
        public Task<WindowLayoutSnapshot> ChangeLayoutAsync(WindowLayoutChange change, CancellationToken cancellationToken = default)
        {
            LayoutChanges.Add(change);
            return Task.FromResult(new WindowLayoutSnapshot(100, 100, 462, 440, 96, "normal", false, "saved", true));
        }
        public Task<bool> ShowAsync(MainWindowOpenTarget target = MainWindowOpenTarget.Default, MainWindowHotkeyPresentation? hotkey = null,
            CancellationToken cancellationToken = default)
        {
            ShowTargets.Add(target);
            return Task.FromResult(true);
        }
        public bool Hide() => true;
        public Task<bool> HideAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
        public void BeginShutdown() { }
        public Task CloseForShutdownAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
