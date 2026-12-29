using AudioPilot.Coordinators;
using AudioPilot.Models;

namespace AudioPilot.Tests.Coordinators;

public sealed class AppSettingsWorkflowCoordinatorTests
{
    [Fact]
    public void BuildAppliedSettings_PreservesCyclesAndRoutines_AndAppliesSelectedDraftSettings()
    {
        Settings cached = BuildCachedSettings();

        Settings built = AppSettingsWorkflowCoordinator.BuildAppliedSettings(
            cached,
            new ApplySettingsBuildInput(
                App: new ApplyAppBuildInput(
                    AutoSaveEnabled: true,
                    PlayAppSounds: false,
                    Theme: AppTheme.Dark,
                    AutoScrollToMixerOnRestore: false),
                Startup: new ApplyStartupBuildInput(
                    RunAtStartup: true,
                    UseScheduledStartup: true),
                DeviceSwitching: new ApplyDeviceSwitchingBuildInput(
                    OutputReverseSwitchHotkey: "Ctrl+Alt+Shift+O",
                    OutputHotkeysEnabled: false,
                    InputReverseSwitchHotkey: "Ctrl+Alt+Shift+I",
                    InputHotkeysEnabled: true,
                    OutputSwitchRoles: ["Console"],
                    InputSwitchRoles: ["Communications"],
                    PreserveAudioLevels: false,
                    KeepMuteStateWhenSwitching: false,
                    BluetoothReconnectEnabled: false),
                Hotkeys: new ApplyHotkeysBuildInput
                {
                    ToggleAppVisibility = "Ctrl+Alt+H",
                    ShowAudioStatus = "Ctrl+Alt+A",
                    QuickDevicePicker = "Ctrl+Alt+D",
                    VolumeMixer = "Ctrl+Alt+V",
                    ShowCurrentTrack = "Ctrl+Alt+Y",
                    PlayPause = "Ctrl+Alt+P",
                    NextTrack = "Ctrl+Alt+.",
                    PreviousTrack = "Ctrl+Alt+,",
                    SeekForward = "Ctrl+Shift+Right",
                    SeekBackward = "Ctrl+Shift+Left",
                    SeekStepSeconds = 30,
                    PreferredPlayer = "MSEdge",
                    AllowPlayerFallback = true,
                    MuteInput = "Ctrl+Alt+M",
                    MuteOutput = "Ctrl+Alt+S",
                    Deafen = "Ctrl+Alt+D",
                    ListenToInput = "Ctrl+Alt+L",
                    ListenMonitorOutputDeviceId = "monitor-out",
                    ListenMonitorOutputDeviceName = "Monitor Speakers",
                    OutputVolumeUp = "Ctrl+Alt+PageUp",
                    OutputVolumeDown = "Ctrl+Alt+PageDown",
                    InputVolumeUp = "Ctrl+Alt+Home",
                    InputVolumeDown = "Ctrl+Alt+End",
                    OutputVolumeStepPercent = 7,
                    InputVolumeStepPercent = 9,
                },
                Overlay: new ApplyOverlayBuildInput(
                    Enabled: false,
                    Position: OverlayPosition.Center,
                    DurationSeconds: 5.5),
                Diagnostics: new ApplyDiagnosticsBuildInput(
                    LogLevel: "Trace",
                    RedactLogContent: false,
                    DeviceReferenceFileMode: DeviceReferenceFileMode.Hashed),
                AvailableOutputDevices: [],
                CheckForUpdates: true));

        Assert.Equal("Ctrl+Alt+A", built.Hotkeys.App.ShowAudioStatus);
        Assert.Equal("Ctrl+Alt+D", built.Hotkeys.App.QuickDevicePicker);
        Assert.Equal("Ctrl+Alt+V", built.Hotkeys.App.VolumeMixer);
        Assert.False(built.DeviceSwitching.KeepMuteStateWhenSwitching);
        Assert.Equal("Ctrl+Shift+Right", built.Hotkeys.Media.SeekForward);
        Assert.Equal("Ctrl+Shift+Left", built.Hotkeys.Media.SeekBackward);
        Assert.Equal(30, built.Hotkeys.Media.SeekStepSeconds);
        Assert.Equal("MSEdge", built.Hotkeys.Media.PreferredPlayer);
        Assert.True(built.Hotkeys.Media.AllowPlayerFallback);
        Assert.Equal(cached.DeviceSwitching.Output.CycleDevices[0].Id, built.DeviceSwitching.Output.CycleDevices[0].Id);
        Assert.Equal(cached.DeviceSwitching.Input.CycleDevices[0].Id, built.DeviceSwitching.Input.CycleDevices[0].Id);
        Assert.Equal(cached.Routines.Items[0].Id, built.Routines.Items[0].Id);
        Assert.Equal(["Console"], built.DeviceSwitching.Output.SwitchRoles);
        Assert.Equal(["Communications"], built.DeviceSwitching.Input.SwitchRoles);
        Assert.Equal("monitor-out", built.Hotkeys.Listen.MonitorOutputDeviceId);
        Assert.Equal("Monitor Speakers", built.Hotkeys.Listen.MonitorOutputDeviceName);
        Assert.True(built.Startup.UseTaskScheduler);
        Assert.True(built.Updates.CheckAutomatically);
        Assert.False(cached.Updates.CheckAutomatically);
        Assert.False(cached.Startup.UseTaskScheduler);
        Assert.True(built.App.AutoSaveEnabled);
        Assert.False(built.App.PlayAppSounds);
        Assert.Equal(OverlayPosition.Center, built.Overlay.Position);
        Assert.Equal(5.5, built.Overlay.DurationSeconds);
        Assert.False(built.Diagnostics.RedactLogContent);
    }

    [Fact]
    public void BuildAppliedSettings_ReconcilesListenMonitorOutputAgainstAvailableDevices()
    {
        Settings cached = BuildCachedSettings();

        Settings built = AppSettingsWorkflowCoordinator.BuildAppliedSettings(
            cached,
            CreateDefaultApplyInput(cached) with
            {
                Hotkeys = new ApplyHotkeysBuildInput
                {
                    ToggleAppVisibility = cached.Hotkeys.App.ToggleAppVisibility,
                    ListenMonitorOutputDeviceId = "missing-monitor",
                    ListenMonitorOutputDeviceName = "Desk Speakers",
                },
                AvailableOutputDevices = [new CycleDevice { Id = "fresh-monitor", Name = "Desk Speakers (USB)" }],
            });

        Assert.Equal("fresh-monitor", built.Hotkeys.Listen.MonitorOutputDeviceId);
        Assert.Equal("Desk Speakers (USB)", built.Hotkeys.Listen.MonitorOutputDeviceName);
    }

    [Fact]
    public void BuildAppliedSettings_EmptyDefaultScheduleTimeZoneId_ClearsExplicitTimeZoneBackToAutomatic()
    {
        Settings cached = BuildCachedSettings();
        cached.Routines.DefaultTimeZoneId = "Eastern Standard Time";

        Settings built = AppSettingsWorkflowCoordinator.BuildAppliedSettings(
            cached,
            CreateDefaultApplyInput(cached) with
            {
                DefaultScheduleTimeZoneId = string.Empty,
            });

        Assert.Equal(string.Empty, built.Routines.DefaultTimeZoneId);
    }

    private static ApplySettingsBuildInput CreateDefaultApplyInput(Settings cached) => new(
        App: new ApplyAppBuildInput(false, true, AppTheme.System, true),
        Startup: new ApplyStartupBuildInput(false),
        DeviceSwitching: new ApplyDeviceSwitchingBuildInput("", true, "", true, [], [], true),
        Hotkeys: new ApplyHotkeysBuildInput { ToggleAppVisibility = cached.Hotkeys.App.ToggleAppVisibility },
        Overlay: new ApplyOverlayBuildInput(true, OverlayPosition.TopRight, 2.0),
        Diagnostics: new ApplyDiagnosticsBuildInput("Info", true, DeviceReferenceFileMode.Off),
        AvailableOutputDevices: []);

    [Fact]
    public void BuildSavedSettings_AppliesEditableFields_AndPreservesNonEditableFallbacks()
    {
        Settings cached = BuildCachedSettings();
        SaveEditState editState = new(
            CurrentOutputHotkey: "Ctrl+Alt+1",
            CurrentInputHotkey: "Ctrl+Alt+2",
            OutputEdited: true,
            InputEdited: true,
            OutputCleared: false,
            InputCleared: true);

        Settings built = AppSettingsWorkflowCoordinator.BuildSavedSettings(
            cached,
            new SaveSettingsBuildInput(
                OutputCycleDevices: [new CycleDevice { Id = "new-out", Name = "Desk" }],
                InputCycleDevices: [new CycleDevice { Id = "new-in", Name = "Mic" }],
                AvailableOutputDevices: [],
                AvailableInputDevices: [],
                EditState: editState,
                CurrentOutputReverseHotkey: "Ctrl+Alt+Shift+1",
                CurrentInputReverseHotkey: "Ctrl+Alt+Shift+2",
                OutputHotkeysEnabled: true,
                InputHotkeysEnabled: false,
                RunAtStartup: true,
                PreserveAudioLevels: false,
                OverlayEnabled: false,
                OverlayPosition: OverlayPosition.BottomCenter,
                OverlayDurationSeconds: 3.5,
                RedactLogContent: false,
                KeepMuteStateWhenSwitching: false));

        Assert.Equal("new-out", built.DeviceSwitching.Output.CycleDevices[0].Id);
        Assert.False(built.DeviceSwitching.KeepMuteStateWhenSwitching);
        Assert.Empty(built.DeviceSwitching.Input.CycleDevices);
        Assert.Equal("Ctrl+Alt+1", built.DeviceSwitching.Output.SwitchHotkey);
        Assert.Equal("Ctrl+Alt+2", built.DeviceSwitching.Input.SwitchHotkey);
        Assert.Equal(cached.Hotkeys.App.ToggleAppVisibility, built.Hotkeys.App.ToggleAppVisibility);
        Assert.Equal(cached.Diagnostics.LogLevel, built.Diagnostics.LogLevel);
        Assert.Equal(cached.App.Theme, built.App.Theme);
        Assert.True(built.Startup.Enabled);
        Assert.Equal(cached.DeviceSwitching.BluetoothReconnectEnabled, built.DeviceSwitching.BluetoothReconnectEnabled);
        Assert.False(built.Diagnostics.RedactLogContent);
    }

    [Fact]
    public void BuildSavedSettings_ReconcilesCycleDevicesAgainstAvailableDevices()
    {
        Settings cached = BuildCachedSettings();
        SaveEditState editState = new(
            CurrentOutputHotkey: "Ctrl+Alt+1",
            CurrentInputHotkey: "Ctrl+Alt+2",
            OutputEdited: true,
            InputEdited: true,
            OutputCleared: false,
            InputCleared: false);

        Settings built = AppSettingsWorkflowCoordinator.BuildSavedSettings(
            cached,
            new SaveSettingsBuildInput(
                OutputCycleDevices: [new CycleDevice { Id = "stale-out", Name = "Desk Speakers" }],
                InputCycleDevices: [new CycleDevice { Id = "in-1", Name = "Old Mic" }],
                AvailableOutputDevices: [new CycleDevice { Id = "fresh-out", Name = "Desk Speakers (USB)" }],
                AvailableInputDevices: [new CycleDevice { Id = "in-1", Name = "Renamed Mic" }],
                EditState: editState,
                CurrentOutputReverseHotkey: "",
                CurrentInputReverseHotkey: "",
                OutputHotkeysEnabled: true,
                InputHotkeysEnabled: true,
                RunAtStartup: false,
                PreserveAudioLevels: true,
                OverlayEnabled: true,
                OverlayPosition: OverlayPosition.TopRight,
                OverlayDurationSeconds: 2.0,
                RedactLogContent: true));

        Assert.Equal("fresh-out", Assert.Single(built.DeviceSwitching.Output.CycleDevices).Id);
        Assert.Equal("Desk Speakers (USB)", built.DeviceSwitching.Output.CycleDevices[0].Name);
        Assert.Equal("in-1", Assert.Single(built.DeviceSwitching.Input.CycleDevices).Id);
        Assert.Equal("Renamed Mic", built.DeviceSwitching.Input.CycleDevices[0].Name);
    }

    [Fact]
    public void BuildSavedSettings_PreservesDisabledSwitchHotkeys_WhenCycleIsCleared()
    {
        Settings cached = BuildCachedSettings();
        SaveEditState editState = new(
            CurrentOutputHotkey: "Ctrl+Alt+1",
            CurrentInputHotkey: string.Empty,
            OutputEdited: true,
            InputEdited: false,
            OutputCleared: true,
            InputCleared: false);

        Settings built = AppSettingsWorkflowCoordinator.BuildSavedSettings(
            cached,
            new SaveSettingsBuildInput(
                OutputCycleDevices: [],
                InputCycleDevices: cached.DeviceSwitching.Input.CycleDevices,
                AvailableOutputDevices: [],
                AvailableInputDevices: [],
                EditState: editState,
                CurrentOutputReverseHotkey: "Ctrl+Alt+Shift+1",
                CurrentInputReverseHotkey: cached.DeviceSwitching.Input.ReverseSwitchHotkey,
                OutputHotkeysEnabled: false,
                InputHotkeysEnabled: cached.DeviceSwitching.Input.HotkeysEnabled,
                RunAtStartup: cached.Startup.Enabled,
                PreserveAudioLevels: cached.DeviceSwitching.PreserveAudioLevels,
                OverlayEnabled: cached.Overlay.Enabled,
                OverlayPosition: cached.Overlay.Position,
                OverlayDurationSeconds: cached.Overlay.DurationSeconds,
                RedactLogContent: cached.Diagnostics.RedactLogContent));

        Assert.Empty(built.DeviceSwitching.Output.CycleDevices);
        Assert.False(built.DeviceSwitching.Output.HotkeysEnabled);
        Assert.Equal("Ctrl+Alt+1", built.DeviceSwitching.Output.SwitchHotkey);
        Assert.Equal("Ctrl+Alt+Shift+1", built.DeviceSwitching.Output.ReverseSwitchHotkey);
    }

    [Fact]
    public void AreCycleListsEquivalent_ReturnsTrue_WhenSameIdsDifferOnlyByCase()
    {
        var left = new[]
        {
            new CycleDevice { Id = "A", Name = "One" },
            new CycleDevice { Id = "b", Name = "Two" }
        };
        var right = new[]
        {
            new CycleDevice { Id = "a", Name = "Different" },
            new CycleDevice { Id = "B", Name = "Ignored" }
        };

        bool equal = AppSettingsWorkflowCoordinator.AreCycleListsEquivalent(left, right);

        Assert.True(equal);
    }

    [Fact]
    public void AreCycleListsEquivalent_ReturnsFalse_WhenOrderOrCountDiffers()
    {
        var left = new[]
        {
            new CycleDevice { Id = "A", Name = "One" },
            new CycleDevice { Id = "B", Name = "Two" }
        };

        var rightDifferentOrder = new[]
        {
            new CycleDevice { Id = "B", Name = "Two" },
            new CycleDevice { Id = "A", Name = "One" }
        };

        var rightDifferentCount = new[]
        {
            new CycleDevice { Id = "A", Name = "One" }
        };

        Assert.False(AppSettingsWorkflowCoordinator.AreCycleListsEquivalent(left, rightDifferentOrder));
        Assert.False(AppSettingsWorkflowCoordinator.AreCycleListsEquivalent(left, rightDifferentCount));
    }

    [Fact]
    public void CountValidCycleDevices_IgnoresEmptyEntries()
    {
        int count = AppSettingsWorkflowCoordinator.CountValidCycleDevices(
        [
            new CycleDevice { Id = "one", Name = "One" },
            new CycleDevice { Id = " ", Name = "Blank" },
            new CycleDevice { Id = "two", Name = "Two" },
        ]);

        Assert.Equal(2, count);
    }

    [Fact]
    public void BuildSaveEditState_DetectsClearedOutputCycle()
    {
        var cached = new Settings
        {
            DeviceSwitching = new DeviceSwitchingSettings
            {
                Output = new DeviceSwitchingOutputSettings
                {
                    CycleDevices =
                    [
                        new CycleDevice { Id = "out-1", Name = "Speakers" },
                        new CycleDevice { Id = "out-2", Name = "Headset" }
                    ],
                    SwitchHotkey = "Ctrl+Alt+1",
                    HotkeysEnabled = true
                },
                Input = new DeviceSwitchingInputSettings
                {
                    CycleDevices =
                    [
                        new CycleDevice { Id = "in-1", Name = "Mic" }
                    ],
                    SwitchHotkey = "Ctrl+Alt+2",
                    HotkeysEnabled = true
                }
            },
            Hotkeys = new HotkeysSettings
            {
                App = new HotkeysAppSettings
                {
                    ToggleAppVisibility = "Ctrl+Alt+H"
                }
            }
        };

        SaveEditState state = AppSettingsWorkflowCoordinator.BuildSaveEditState(
            outputCycleDevices: [],
            inputCycleDevices: cached.DeviceSwitching.Input.CycleDevices,
            currentOutputHotkey: "Ctrl+Alt+O",
            currentInputHotkey: "Ctrl+Alt+2",
            outputHotkeysEnabled: true,
            inputHotkeysEnabled: true,
            cachedSettings: cached);

        Assert.True(state.OutputEdited);
        Assert.True(state.OutputCleared);
        Assert.False(state.InputEdited);
    }

    [Fact]
    public void BuildSaveEditState_DetectsToggleOnlyChangesAsEdits()
    {
        var cached = new Settings
        {
            DeviceSwitching = new DeviceSwitchingSettings
            {
                Output = new DeviceSwitchingOutputSettings
                {
                    CycleDevices = [],
                    SwitchHotkey = "Ctrl+Alt+1",
                    HotkeysEnabled = true
                },
                Input = new DeviceSwitchingInputSettings
                {
                    CycleDevices = [],
                    SwitchHotkey = "Ctrl+Alt+2",
                    HotkeysEnabled = true
                }
            }
        };

        SaveEditState state = AppSettingsWorkflowCoordinator.BuildSaveEditState(
            outputCycleDevices: cached.DeviceSwitching.Output.CycleDevices,
            inputCycleDevices: cached.DeviceSwitching.Input.CycleDevices,
            currentOutputHotkey: cached.DeviceSwitching.Output.SwitchHotkey,
            currentInputHotkey: cached.DeviceSwitching.Input.SwitchHotkey,
            outputHotkeysEnabled: false,
            inputHotkeysEnabled: false,
            cachedSettings: cached);

        Assert.True(state.OutputEdited);
        Assert.True(state.InputEdited);
    }

    private static Settings BuildCachedSettings()
    {
        return new Settings
        {
            DeviceSwitching = new DeviceSwitchingSettings
            {
                Output = new DeviceSwitchingOutputSettings
                {
                    CycleDevices =
                    [
                        new CycleDevice { Id = "cached-out", Name = "Speakers" },
                        new CycleDevice { Id = "cached-out-2", Name = "Headset" },
                    ],
                    SwitchHotkey = "Ctrl+Alt+1",
                    HotkeysEnabled = true
                },
                Input = new DeviceSwitchingInputSettings
                {
                    CycleDevices =
                    [
                        new CycleDevice { Id = "cached-in", Name = "Microphone" },
                    ],
                    SwitchHotkey = "Ctrl+Alt+2",
                    HotkeysEnabled = true
                }
            },
            Routines = new RoutinesSettings
            {
                Items =
                [
                    new AudioRoutine { Id = "routine-1", Name = "Routine 1", Enabled = true },
                ]
            },
            Hotkeys = new HotkeysSettings
            {
                App = new HotkeysAppSettings
                {
                    ToggleAppVisibility = "Ctrl+Alt+H"
                },
                Listen = new HotkeysListenSettings
                {
                    ListenToInput = string.Empty,
                    MonitorOutputDeviceId = string.Empty,
                    MonitorOutputDeviceName = "Cached Monitor"
                }
            },
            Overlay = new OverlaySettings
            {
                Enabled = true,
                Position = OverlayPosition.TopRight,
                DurationSeconds = 2.0
            },
            Diagnostics = new() { LogLevel = "Debug" }
        };
    }
}
