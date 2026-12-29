using System.Text.RegularExpressions;
using AudioPilot.Constants;
using AudioPilot.Coordinators;
using AudioPilot.Localization;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using AudioPilot.Tests.TestDoubles;

namespace AudioPilot.Tests.Coordinators;

public sealed partial class AppStartupCoordinatorTests
{
    [Fact]
    public void StartupWarnings_GroupRepeatedGuidanceAndRetainEachAffectedItem()
    {
        var messages = AppStartupCoordinator.BuildStartupWarningMessages(new Settings(),
        [
            new("routine", "Routine A needs a trigger.", "Choose a shortcut or trigger."),
            new("routine", "Routine B needs a trigger.", "Choose a shortcut or trigger."),
        ], loadWarning: null, out int suppressed, out int count);

        Assert.Equal(0, suppressed);
        Assert.Equal(2, count);
        Assert.Equal("Choose a shortcut or trigger.\n- Routine A needs a trigger.\n- Routine B needs a trigger.", Assert.Single(messages));
    }

    [Fact]
    public void DisconnectedStartupWarningLocalizesGuidanceAndPreservesTheDeviceName()
    {
        var settings = new Settings();
        settings.DeviceSwitching.Output.CycleDevices.Add(new CycleDevice { Id = "disconnected", Name = "Available" });
        var diagnostics = SettingsValidationService.EvaluateDiagnostics(settings, [], []);
        var warnings = AppStartupCoordinator.BuildStartupWarningMessages(settings, diagnostics.Warnings, null, out _, out _,
            new LocalizationService("es"));
        Assert.Contains(warnings, warning => warning.Contains("dispositivo desconectado: Available.", StringComparison.Ordinal)
            && warning.Contains("Vuelve a conectar", StringComparison.Ordinal));
    }
    [Fact]
    public async Task InitializeAsync_ShowsWindow_WhenSettingsAreNull()
    {
        var vm = new FakeStartupViewModel { CurrentSettings = null };
        var hotkeys = new FakeStartupHotkeyRegistrar();
        using var loggerScope = new TestLoggerScope(nameof(AppStartupCoordinatorTests), "startup-null-settings.log", LogLevel.Info);
        var coordinator = new AppStartupCoordinator(vm, hotkeys, loggerScope.Logger);

        await coordinator.InitializeAsync(noSettingsFileExists: false);

        Assert.Equal(1, vm.InitializeCalls);
        Assert.Equal(1, vm.ShowCalls);
        Assert.Equal(0, vm.MinimizeCalls);
    }

    [Fact]
    public async Task InitializeAsync_Minimizes_WhenConfiguredOnLogonLaunch()
    {
        var vm = new FakeStartupViewModel
        {
            CurrentSettings = new Settings
            {
                DeviceSwitching = new DeviceSwitchingSettings
                {
                    Output = new DeviceSwitchingOutputSettings
                    {
                        SwitchHotkey = "Ctrl+Alt+Multiply"
                    }
                }
            }
        };
        vm.CurrentSettings!.Hotkeys.App.ShowAudioStatus = "Ctrl+Alt+A";
        vm.CurrentSettings.Hotkeys.App.QuickDevicePicker = "Ctrl+Alt+D";
        vm.CurrentSettings.Hotkeys.App.VolumeMixer = "Ctrl+Alt+V";
        vm.CurrentSettings.Hotkeys.Mute.PushToTalk = "F8";
        vm.CurrentSettings.Hotkeys.Mute.PushToTalkEnabled = true;
        vm.CurrentSettings.Hotkeys.Mute.HoldToMute = "F9";
        vm.CurrentSettings.Hotkeys.Volume.ForegroundUp = "Ctrl+F8";
        vm.CurrentSettings.Hotkeys.Volume.ForegroundDown = "Ctrl+F9";
        vm.CurrentSettings.Hotkeys.Volume.ForegroundMute = "Ctrl+F10";
        var hotkeys = new FakeStartupHotkeyRegistrar();
        using var loggerScope = new TestLoggerScope(nameof(AppStartupCoordinatorTests), "startup-minimize.log", LogLevel.Info);
        var coordinator = new AppStartupCoordinator(vm, hotkeys, loggerScope.Logger, isLogonLaunch: true);

        await coordinator.InitializeAsync(noSettingsFileExists: false);

        Assert.Equal(1, vm.InitializeCalls);
        Assert.Equal(0, vm.ShowCalls);
        Assert.Equal(1, vm.StartHiddenCalls);
        Assert.Equal(0, vm.MinimizeCalls);
        Assert.Equal(1, vm.EnableRoutineAppStartMonitoringCalls);
        Assert.Equal(1, vm.ExecuteAudioPilotStartupRoutinesCalls);
        Assert.True(vm.LastAudioPilotStartupShowOverlay);
        Assert.Equal(1, vm.MarkStartupVisibilityResolvedCalls);
        Assert.Equal(0, vm.RegisterRoutineHotkeysCalls);
        Assert.Equal(1, hotkeys.ToggleAppVisibilityCalls);
        Assert.Equal(1, hotkeys.QuickDevicePickerCalls);
        Assert.Equal("Ctrl+Alt+D", hotkeys.LastQuickDevicePickerHotkey);
        Assert.Equal(1, hotkeys.VolumeMixerCalls);
        Assert.Equal("Ctrl+Alt+V", hotkeys.LastVolumeMixerHotkey);
        Assert.Equal(1, hotkeys.ShowAudioStatusCalls);
        Assert.Equal("Ctrl+Alt+A", hotkeys.LastShowAudioStatusHotkey);
        Assert.Equal(1, hotkeys.MediaCalls);
        Assert.Equal(1, hotkeys.MuteCalls);
        Assert.Equal(("F8", "F9"), hotkeys.LastHolds);
        Assert.Equal(("Ctrl+F8", "Ctrl+F9", "Ctrl+F10"), hotkeys.LastForeground);
        Assert.Equal(1, hotkeys.ListenCalls);
        Assert.Equal(1, hotkeys.VolumeStepCalls);
        Assert.Equal(1, hotkeys.OutputSwitchCalls);
        Assert.Equal(1, hotkeys.InputSwitchCalls);
        Assert.Equal(1, hotkeys.OutputReverseCalls);
        Assert.Equal(1, hotkeys.InputReverseCalls);
    }

    [Theory]
    [InlineData(StartupTrayBehavior.WindowsStartupOnly, false, false, true, false)]
    [InlineData(StartupTrayBehavior.WindowsStartupOnly, true, false, true, true)]
    [InlineData(StartupTrayBehavior.WindowsStartupOnly, true, false, false, false)]
    [InlineData(StartupTrayBehavior.WindowsStartupOnly, true, true, true, false)]
    [InlineData(StartupTrayBehavior.Always, false, false, true, true)]
    [InlineData(StartupTrayBehavior.Always, false, false, false, true)]
    [InlineData(StartupTrayBehavior.Always, true, false, false, true)]
    [InlineData(StartupTrayBehavior.Always, false, true, true, false)]
    [InlineData(StartupTrayBehavior.Never, false, false, true, false)]
    [InlineData(StartupTrayBehavior.Never, true, false, true, false)]
    public async Task InitializeAsync_RespectsStartInTraySettingAndLaunchSource(
        StartupTrayBehavior startInTray,
        bool isLogonLaunch,
        bool noSettingsFileExists,
        bool configured,
        bool expectedHidden)
    {
        var settings = new Settings { Startup = new() { StartInTray = startInTray } };
        if (configured)
        {
            settings.DeviceSwitching.Output.SwitchHotkey = "Ctrl+Alt+Multiply";
        }

        var vm = new FakeStartupViewModel { CurrentSettings = settings };
        using var logger = Logger.CreateInMemoryForTests();
        var coordinator = new AppStartupCoordinator(vm, new FakeStartupHotkeyRegistrar(), logger, isLogonLaunch: isLogonLaunch);

        await coordinator.InitializeAsync(noSettingsFileExists);

        Assert.Equal(expectedHidden ? 1 : 0, vm.StartHiddenCalls);
        Assert.Equal(expectedHidden ? 0 : 1, vm.ShowCalls);
    }

    [Theory]
    [InlineData("media", true)]
    [InlineData("master", true)]
    [InlineData("microphone", true)]
    [InlineData("foreground", true)]
    [InlineData("mute", true)]
    [InlineData("hold", true)]
    [InlineData("push-to-talk", true)]
    [InlineData("disabled-push-to-talk", false)]
    [InlineData("listen", true)]
    [InlineData("status", true)]
    [InlineData("picker", true)]
    [InlineData("defaults", false)]
    public async Task InitializeAsync_RecognizesStandaloneShortcutSetups(string setup, bool expectedHidden)
    {
        var settings = new Settings();
        switch (setup)
        {
            case "media": settings.Hotkeys.Media.NextTrack = "Ctrl+F9"; break;
            case "master": settings.Hotkeys.Volume.OutputUp = "Ctrl+F9"; break;
            case "microphone": settings.Hotkeys.Volume.InputDown = "Ctrl+F9"; break;
            case "foreground": settings.Hotkeys.Volume.ForegroundMute = "Ctrl+F9"; break;
            case "mute": settings.Hotkeys.Mute.Output = "Ctrl+F9"; break;
            case "hold": settings.Hotkeys.Mute.HoldToMute = "Ctrl+F9"; break;
            case "push-to-talk":
            case "disabled-push-to-talk":
                settings.Hotkeys.Mute.PushToTalk = "F9";
                settings.Hotkeys.Mute.PushToTalkEnabled = setup == "push-to-talk";
                break;
            case "listen": settings.Hotkeys.Listen.ListenToInput = "Ctrl+F9"; break;
            case "status": settings.Hotkeys.App.ShowAudioStatus = "Ctrl+F9"; break;
            case "picker": settings.Hotkeys.App.QuickDevicePicker = "Ctrl+F9"; break;
        }
        var vm = new FakeStartupViewModel { CurrentSettings = settings };
        using var logger = Logger.CreateInMemoryForTests();
        var coordinator = new AppStartupCoordinator(vm, new FakeStartupHotkeyRegistrar(), logger, isLogonLaunch: true);
        await coordinator.InitializeAsync(noSettingsFileExists: false);
        Assert.Equal(expectedHidden ? 1 : 0, vm.StartHiddenCalls);
        Assert.Equal(expectedHidden ? 0 : 1, vm.ShowCalls);
    }

    [Fact]
    public async Task InitializeAsync_ShowsWindow_WhenUnconfigured()
    {
        var vm = new FakeStartupViewModel
        {
            CurrentSettings = new Settings()
        };
        var hotkeys = new FakeStartupHotkeyRegistrar();
        using var loggerScope = new TestLoggerScope(nameof(AppStartupCoordinatorTests), "startup-unconfigured.log", LogLevel.Info);
        var coordinator = new AppStartupCoordinator(vm, hotkeys, loggerScope.Logger);

        await coordinator.InitializeAsync(noSettingsFileExists: true);

        Assert.Equal(1, vm.InitializeCalls);
        Assert.Equal(true, vm.LastNoSettingsFlag);
        Assert.Equal(1, vm.ShowCalls);
        Assert.Equal(0, vm.MinimizeCalls);
        Assert.Equal(1, vm.EnableRoutineAppStartMonitoringCalls);
        Assert.Equal(1, vm.ExecuteAudioPilotStartupRoutinesCalls);
        Assert.True(vm.LastAudioPilotStartupShowOverlay);
        Assert.Equal(1, vm.MarkStartupVisibilityResolvedCalls);
        Assert.Equal(0, vm.RegisterRoutineHotkeysCalls);
    }

    [Fact]
    public async Task InitializeAsync_ShowsWindow_WhenConfiguredButShowWasRequestedDuringStartup()
    {
        var vm = new FakeStartupViewModel
        {
            CurrentSettings = new Settings
            {
                DeviceSwitching = new DeviceSwitchingSettings
                {
                    Output = new DeviceSwitchingOutputSettings
                    {
                        SwitchHotkey = "Ctrl+Alt+Multiply"
                    }
                }
            },
            HasInteractiveShowRequest = true,
        };
        var hotkeys = new FakeStartupHotkeyRegistrar();
        using var loggerScope = new TestLoggerScope(nameof(AppStartupCoordinatorTests), "startup-show-request.log", LogLevel.Info);
        var coordinator = new AppStartupCoordinator(vm, hotkeys, loggerScope.Logger);

        await coordinator.InitializeAsync(noSettingsFileExists: false);

        Assert.Equal(1, vm.ShowCalls);
        Assert.Equal(0, vm.StartHiddenCalls);
    }

    [Fact]
    public async Task InitializeAsync_PublishesShellThenWaitsForStartupRoutinesButNotWarningAcknowledgement()
    {
        var vm = new FakeStartupViewModel { CurrentSettings = new Settings(), Warnings = ["Test warning"] };
        vm.CurrentSettings.DeviceSwitching.Output.CycleDevices.Add(new CycleDevice { Id = "test-output" });
        var warning = new TaskCompletionSource<AppDialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var routine = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.StartupRoutinesAsync = () => routine.Task;
        using var loggerScope = TestLoggerScope.CreateInMemory("startup-shell-ready.log");
        bool shellPublished = false;
        bool reconciledAfterShellPublish = false;
        vm.ReconcileStartupRegistrationHandler = _ =>
        {
            reconciledAfterShellPublish = shellPublished;
            return Task.CompletedTask;
        };
        bool warningQueuedAfterShell = false;
        var coordinator = new AppStartupCoordinator(vm, new FakeStartupHotkeyRegistrar(), loggerScope.Logger,
            showWarning: (_, _) =>
            {
                warningQueuedAfterShell = shellPublished && vm.ExecuteAudioPilotStartupRoutinesCalls == 0;
                return warning.Task;
            }, isLogonLaunch: true);

        Task initialize = coordinator.InitializeAsync(false, () =>
        {
            shellPublished = true;
            return Task.CompletedTask;
        }, TestContext.Current.CancellationToken);
        try
        {
            Assert.True(shellPublished);
            Assert.Equal(1, vm.StartHiddenCalls);
            Assert.Equal(1, vm.ReconcileStartupRegistrationCalls);
            Assert.True(warningQueuedAfterShell);
            Assert.Equal(1, vm.ExecuteAudioPilotStartupRoutinesCalls);
            Assert.False(initialize.IsCompleted);
            vm.HasInteractiveShowRequest = true;
            routine.SetResult();
            await initialize.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.False(warning.Task.IsCompleted);
        }
        finally
        {
            warning.TrySetResult(AppDialogResult.Acknowledged);
            routine.TrySetResult();
            await initialize;
        }

        Assert.True(reconciledAfterShellPublish);
        Assert.Equal(1, vm.StartHiddenCalls);
        Assert.Equal(0, vm.ShowCalls);
    }

    [Fact]
    public async Task InitializeAsync_WarningFailureDoesNotBlockStartupOrLogPrivateDetails()
    {
        var vm = new FakeStartupViewModel { CurrentSettings = new Settings(), Warnings = ["Test warning"] };
        using var loggerScope = TestLoggerScope.CreateInMemory("startup-warning.log");
        var coordinator = new AppStartupCoordinator(vm, new FakeStartupHotkeyRegistrar(), loggerScope.Logger,
            showWarning: (_, _) => Task.FromException<AppDialogResult>(new InvalidOperationException("private detail")));

        await coordinator.InitializeAsync(false);

        Assert.Equal(1, vm.ExecuteAudioPilotStartupRoutinesCalls);
        string log = loggerScope.DisposeAndReadLogText();
        Assert.Contains("startup-warning-display-failed", log, StringComparison.Ordinal);
        Assert.DoesNotContain("private detail", log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InitializeAsync_ShutdownWhileQueuingWarningCancelsBeforeStartupRoutines()
    {
        var vm = new FakeStartupViewModel { CurrentSettings = new Settings(), Warnings = ["Test warning"] };
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var loggerScope = TestLoggerScope.CreateInMemory("startup-warning-shutdown.log");
        var coordinator = new AppStartupCoordinator(vm, new FakeStartupHotkeyRegistrar(), loggerScope.Logger,
            showWarning: (_, token) =>
            {
                cancellation.Cancel();
                return Task.FromCanceled<AppDialogResult>(token);
            });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            coordinator.InitializeAsync(false, static () => Task.CompletedTask, cancellation.Token));

        Assert.Equal(0, vm.ExecuteAudioPilotStartupRoutinesCalls);
        Assert.DoesNotContain("startup-warning-display-failed", loggerScope.DisposeAndReadLogText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task InitializeAsync_CancellingAtShellPublicationSkipsStartupRoutines()
    {
        var vm = new FakeStartupViewModel { CurrentSettings = new Settings() };
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var loggerScope = TestLoggerScope.CreateInMemory("startup-shell-exit.log");
        var coordinator = new AppStartupCoordinator(vm, new FakeStartupHotkeyRegistrar(), loggerScope.Logger);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => coordinator.InitializeAsync(false, () =>
        {
            cancellation.Cancel();
            return Task.CompletedTask;
        }, cancellation.Token));

        Assert.Equal(1, vm.ShowCalls);
        Assert.Equal(0, vm.ExecuteAudioPilotStartupRoutinesCalls);
    }

    [Fact]
    public async Task InitializeAsync_DisabledSwitchHotkeys_RegisterAsEmpty()
    {
        var vm = new FakeStartupViewModel
        {
            CurrentSettings = new Settings
            {
                DeviceSwitching = new DeviceSwitchingSettings
                {
                    Output = new DeviceSwitchingOutputSettings
                    {
                        SwitchHotkey = "Ctrl+Alt+Multiply",
                        ReverseSwitchHotkey = "Ctrl+Alt+Shift+Multiply",
                        HotkeysEnabled = false
                    },
                    Input = new DeviceSwitchingInputSettings
                    {
                        SwitchHotkey = "Ctrl+Alt+Subtract",
                        ReverseSwitchHotkey = "Ctrl+Alt+Shift+Subtract",
                        HotkeysEnabled = false
                    }
                }
            }
        };

        var hotkeys = new FakeStartupHotkeyRegistrar();
        using var loggerScope = new TestLoggerScope(nameof(AppStartupCoordinatorTests), "startup-disabled-switch-hotkeys.log", LogLevel.Info);
        var coordinator = new AppStartupCoordinator(vm, hotkeys, loggerScope.Logger);

        await coordinator.InitializeAsync(noSettingsFileExists: false);

        Assert.Equal(string.Empty, hotkeys.LastOutputSwitchHotkey);
        Assert.Equal(string.Empty, hotkeys.LastOutputReverseHotkey);
        Assert.Equal(string.Empty, hotkeys.LastInputSwitchHotkey);
        Assert.Equal(string.Empty, hotkeys.LastInputReverseHotkey);
    }

    [Fact]
    public async Task InitializeAsync_ShowsSettingsWarning_WhenDiagnosticsExist()
    {
        var vm = new FakeStartupViewModel
        {
            CurrentSettings = new Settings
            {
                DeviceSwitching = new DeviceSwitchingSettings
                {
                    Output = new DeviceSwitchingOutputSettings
                    {
                        SwitchHotkey = "Ctrl+Alt+Multiply"
                    }
                }
            },
            Warnings =
            [
                "Show/hide app hotkey value 'BadKey' is invalid. Set a valid combination."
            ]
        };

        var hotkeys = new FakeStartupHotkeyRegistrar();
        using var loggerScope = new TestLoggerScope(nameof(AppStartupCoordinatorTests), "startup-settings-warning.log", LogLevel.Info);

        string? warningMessage = null;
        string? warningCaption = null;
        var coordinator = new AppStartupCoordinator(
            vm,
            hotkeys,
            loggerScope.Logger,
            (request, _) =>
            {
                warningMessage = request.FullMessage;
                warningCaption = request.Caption;
                return Task.FromResult(AppDialogResult.Acknowledged);
            });

        await coordinator.InitializeAsync(noSettingsFileExists: false);

        Assert.Equal("Settings Warnings", warningCaption);
        Assert.NotNull(warningMessage);
        Assert.Contains("One setting needs attention.", warningMessage);
        Assert.Contains("Show/hide app hotkey", warningMessage);
    }

    [Fact]
    public async Task InitializeAsync_SuppressesDisconnectedDeviceWarnings_WhenConfigured()
    {
        var vm = new FakeStartupViewModel
        {
            CurrentSettings = new Settings
            {
                DeviceSwitching = new DeviceSwitchingSettings
                {
                    Output = new DeviceSwitchingOutputSettings
                    {
                        SwitchHotkey = "Ctrl+Alt+Multiply"
                    }
                },
                Startup = new() { SuppressDeviceWarnings = true }
            },
            Diagnostics =
            [
                new("output-cycle-disconnected-devices", "Output cycle includes disconnected device: Headset.", "Reconnect that output device."),
                new("input-cycle-disconnected-devices", "Input cycle includes disconnected device: Mic.", "Reconnect that input device."),
            ]
        };

        var hotkeys = new FakeStartupHotkeyRegistrar();
        using var loggerScope = new TestLoggerScope(nameof(AppStartupCoordinatorTests), "startup-settings-warning-suppressed.log", LogLevel.Debug);

        string? warningMessage = null;
        var coordinator = new AppStartupCoordinator(
            vm,
            hotkeys,
            loggerScope.Logger,
            (request, _) =>
            {
                warningMessage = request.FullMessage;
                return Task.FromResult(AppDialogResult.Acknowledged);
            });

        await coordinator.InitializeAsync(noSettingsFileExists: false);

        string logText = loggerScope.DisposeAndReadLogText();
        Assert.Null(warningMessage);
        Assert.False(vm.IncludedDeviceAvailability);
        Assert.Contains("startup-settings-warnings-suppressed", logText, StringComparison.Ordinal);
        Assert.Contains("deviceAvailability=skipped", logText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InitializeAsync_SuppressesOnlyDisconnectedDeviceWarnings()
    {
        var vm = new FakeStartupViewModel
        {
            CurrentSettings = new Settings
            {
                DeviceSwitching = new DeviceSwitchingSettings
                {
                    Output = new DeviceSwitchingOutputSettings
                    {
                        SwitchHotkey = "Ctrl+Alt+Multiply"
                    }
                },
                Startup = new() { SuppressDeviceWarnings = true }
            },
            Diagnostics =
            [
                new("output-cycle-disconnected-devices", "Output cycle includes disconnected device: Headset.", "Reconnect that output device."),
                new("invalid-hotkey-toggle-app-visibility-hotkey", "Show/hide app hotkey value 'BadKey' is invalid.", "Set a valid combination."),
            ]
        };

        var hotkeys = new FakeStartupHotkeyRegistrar();
        using var loggerScope = new TestLoggerScope(nameof(AppStartupCoordinatorTests), "startup-settings-warning-partial-suppressed.log", LogLevel.Info);

        string? warningMessage = null;
        var coordinator = new AppStartupCoordinator(
            vm,
            hotkeys,
            loggerScope.Logger,
            (request, _) =>
            {
                warningMessage = request.FullMessage;
                return Task.FromResult(AppDialogResult.Acknowledged);
            });

        await coordinator.InitializeAsync(noSettingsFileExists: false);

        Assert.NotNull(warningMessage);
        Assert.False(vm.IncludedDeviceAvailability);
        Assert.DoesNotContain("Output cycle", warningMessage);
        Assert.Contains("Show/hide app hotkey", warningMessage);
    }

    [Fact]
    public async Task InitializeAsync_EmitsCorrelatedStartupLifecycleLogs()
    {
        using var loggerScope = new TestLoggerScope(nameof(AppStartupCoordinatorTests), "startup.log", LogLevel.Debug);

        var vm = new FakeStartupViewModel
        {
            CurrentSettings = new Settings
            {
                DeviceSwitching = new DeviceSwitchingSettings
                {
                    Output = new DeviceSwitchingOutputSettings
                    {
                        SwitchHotkey = "Ctrl+Alt+Multiply"
                    }
                }
            }
        };
        var hotkeys = new FakeStartupHotkeyRegistrar();
        var coordinator = new AppStartupCoordinator(vm, hotkeys, loggerScope.Logger, isLogonLaunch: true);

        await coordinator.InitializeAsync(noSettingsFileExists: false);

        string logText = loggerScope.DisposeAndReadLogText();

        Match opIdMatch = MyRegex().Match(logText);
        Assert.True(opIdMatch.Success, $"Expected startup opId in log.\nLog text:\n{logText}");
        string startupOpId = opIdMatch.Groups[1].Value;

        Assert.Contains(AppConstants.Audio.LogEvents.StartupCoordinator.Start, logText, StringComparison.Ordinal);
        Assert.Contains(AppConstants.Audio.LogEvents.StartupCoordinator.Complete, logText, StringComparison.Ordinal);
        Assert.Contains($"opId={startupOpId}", logText, StringComparison.Ordinal);
        Assert.Contains("action=start-hidden-to-tray", logText, StringComparison.Ordinal);
        Assert.DoesNotContain(AppConstants.Audio.LogEvents.StartupCoordinator.HotkeysRegisterProcessed, logText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InitializeAsync_LogsCorrelatedHotkeyRegistrationFailure()
    {
        using var loggerScope = new TestLoggerScope(nameof(AppStartupCoordinatorTests), "startup-failure.log", LogLevel.Debug);

        var vm = new FakeStartupViewModel
        {
            CurrentSettings = new Settings
            {
                DeviceSwitching = new DeviceSwitchingSettings
                {
                    Output = new DeviceSwitchingOutputSettings
                    {
                        SwitchHotkey = "Ctrl+Alt+Multiply"
                    }
                }
            }
        };
        var hotkeys = new FakeStartupHotkeyRegistrar
        {
            OutputSwitchResult = false,
        };
        var coordinator = new AppStartupCoordinator(vm, hotkeys, loggerScope.Logger);

        await coordinator.InitializeAsync(noSettingsFileExists: false);

        string logText = loggerScope.DisposeAndReadLogText();

        Match opIdMatch = MyRegex().Match(logText);
        Assert.True(opIdMatch.Success, $"Expected startup opId in log.\nLog text:\n{logText}");
        string startupOpId = opIdMatch.Groups[1].Value;

        Assert.Contains(AppConstants.Audio.LogEvents.StartupCoordinator.HotkeysRegisterFailed, logText, StringComparison.Ordinal);
        Assert.Contains($"opId={startupOpId}", logText, StringComparison.Ordinal);
        Assert.Contains("output=False", logText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InitializeAsync_RegistersVolumeStepHotkeys_OnStartup()
    {
        var vm = new FakeStartupViewModel
        {
            CurrentSettings = new Settings
            {
                Hotkeys = new HotkeysSettings
                {
                    Volume = new HotkeysVolumeSettings
                    {
                        OutputUp = "Alt+WheelUp",
                        OutputDown = "Alt+WheelDown"
                    }
                }
            }
        };
        var hotkeys = new FakeStartupHotkeyRegistrar();
        using var loggerScope = new TestLoggerScope(nameof(AppStartupCoordinatorTests), "startup-volume-step.log", LogLevel.Debug);
        var coordinator = new AppStartupCoordinator(vm, hotkeys, loggerScope.Logger);

        await coordinator.InitializeAsync(noSettingsFileExists: false);

        string logText = loggerScope.DisposeAndReadLogText();

        Assert.Equal(1, hotkeys.VolumeStepCalls);
        Assert.DoesNotContain(AppConstants.Audio.LogEvents.StartupCoordinator.HotkeysRegisterProcessed, logText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InitializeAsync_LogsVolumeStepRegistrationFailure()
    {
        using var loggerScope = new TestLoggerScope(nameof(AppStartupCoordinatorTests), "startup-volume-step-failure.log", LogLevel.Debug);

        var vm = new FakeStartupViewModel
        {
            CurrentSettings = new Settings
            {
                Hotkeys = new HotkeysSettings
                {
                    Volume = new HotkeysVolumeSettings
                    {
                        OutputUp = "Alt+WheelUp"
                    }
                }
            }
        };
        var hotkeys = new FakeStartupHotkeyRegistrar
        {
            VolumeStepResult = false,
        };
        var coordinator = new AppStartupCoordinator(vm, hotkeys, loggerScope.Logger);

        await coordinator.InitializeAsync(noSettingsFileExists: false);

        string logText = loggerScope.DisposeAndReadLogText();

        Assert.Contains(AppConstants.Audio.LogEvents.StartupCoordinator.HotkeysRegisterFailed, logText, StringComparison.Ordinal);
        Assert.Contains("volumeStep=False", logText, StringComparison.Ordinal);
    }

    [GeneratedRegex(@"opId=(startup:[0-9a-f]{32})", RegexOptions.CultureInvariant)]
    private static partial Regex MyRegex();
}

