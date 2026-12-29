using AudioPilot.Constants;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Services.Configuration;

[Trait(TestCategories.Execution, TestCategories.Pure)]
public sealed class SettingsValidationServiceTests
{
    [Fact]
    public void ShortcutConflicts_KeepOneLabelPerCycleGroupAndIncludeMatchingMidiFaders()
    {
        var settings = new Settings();
        settings.Routines.Items =
        [
            new() { Name = "First", Hotkey = "Midi:Ch2:CC7", HotkeyCycleGroup = "desk" },
            new() { Name = "Second", Hotkey = "Midi:Ch2:CC7", HotkeyCycleGroup = "DESK" },
            new() { Name = "Individual", Hotkey = "Midi:Ch2:CC7" },
            new() { Name = "Disabled", Hotkey = "Midi:Ch2:CC7", Enabled = false },
            new() { Name = "Separate", Hotkey = "Midi:Ch2:CC8" },
        ];
        settings.Midi.VolumeControls =
        [
            new() { Name = "Master", Control = "Midi:Any:CC7" },
            new() { Name = "Microphone", Control = "Midi:Ch1:CC8" },
        ];

        var conflict = Assert.Single(SettingsCommitValidator.BuildDuplicateHotkeyLabels(settings));
        Assert.Equal("Midi:Ch2:CC7", conflict.Key);
        Assert.Equal(["Routine: First", "Routine: Individual", "MIDI volume control: Master"], conflict.Value);
    }

    [Theory]
    [InlineData("999", "Info")]
    [InlineData("-1", "Info")]
    [InlineData("", "Info")]
    [InlineData(null, "Info")]
    [InlineData("unknown", "Info")]
    [InlineData("warning", "Warning")]
    [InlineData("None", "None")]
    public void Normalize_LogLevelUsesDefinedCanonicalValues(string? value, string expected)
    {
        var settings = new Settings();
        settings.Diagnostics.LogLevel = value!;
        SettingsValidationService.Normalize(settings);
        Assert.Equal(expected, settings.Diagnostics.LogLevel);
    }

    [Theory]
    [InlineData(36, false)]
    [InlineData(64, false)]
    [InlineData(65, true)]
    public void RoutineNameLimit_IsValidatedWithoutSilentlyTruncatingImportedNames(int length, bool invalid)
    {
        var routine = new AudioRoutine { Name = new string('N', length), OutputVolumePercent = 40 };
        var settings = new Settings { Routines = new() { Items = [routine] } };
        SettingsValidationService.Normalize(settings);
        Assert.Equal(length, settings.Routines.Items[0].Name.Length);
        var diagnostics = SettingsValidationService.EvaluateDiagnostics(settings, [], []);
        Assert.Equal(invalid, diagnostics.Warnings.Any(warning => warning.Code == "invalid-routine-name-0"));
    }

    [Fact]
    public void NormalizeAndSerialization_PreserveManualAccessOnAutomaticRoutine()
    {
        var routine = new AudioRoutine
        {
            TriggerKind = RoutineTriggerKind.Network,
            TriggerNetworkName = "Office",
            NetworkTriggerDirection = NetworkTriggerDirection.Disconnect,
            Hotkey = "Ctrl+Alt+R",
            ShowInTrayMenu = true,
            OutputDeviceId = "speakers",
        };
        var settings = new Settings { Routines = new RoutinesSettings { Items = [routine] } };
        SettingsValidationService.Normalize(settings);
        var reopened = System.Text.Json.JsonSerializer.Deserialize<AudioRoutine>(System.Text.Json.JsonSerializer.Serialize(Assert.Single(settings.Routines.Items)));
        Assert.NotNull(reopened);
        Assert.Equal("Ctrl+Alt+R", reopened.Hotkey);
        Assert.True(reopened.ShowInTrayMenu);
        Assert.Equal("Office", reopened.TriggerNetworkName);
        Assert.Equal(NetworkTriggerDirection.Disconnect, reopened.NetworkTriggerDirection);
    }

    [Fact]
    public void PushToTalk_RequiresAHotkeyOnlyWhenEnabled()
    {
        var settings = new Settings();
        const string code = "invalid-hotkey-push-to-talk-hotkey";
        Assert.DoesNotContain(SettingsValidationService.EvaluateDiagnostics(settings, [], []).Warnings, warning => warning.Code == code);
        settings.Hotkeys.Mute.PushToTalkEnabled = true;
        Assert.Contains(SettingsValidationService.EvaluateDiagnostics(settings, [], []).Warnings, warning => warning.Code == code);
        settings.Hotkeys.Mute.PushToTalk = "Mouse4";
        Assert.DoesNotContain(SettingsValidationService.EvaluateDiagnostics(settings, [], []).Warnings, warning => warning.Code == code);
    }
    [Theory]
    [InlineData(double.NaN, AppConstants.Timing.OverlayAutoHideSeconds)]
    [InlineData(double.PositiveInfinity, AppConstants.Timing.OverlayAutoHideSeconds)]
    [InlineData(double.NegativeInfinity, AppConstants.Timing.OverlayAutoHideSeconds)]
    [InlineData(0.0, 0.5)]
    [InlineData(11.0, 10.0)]
    [InlineData(3.75, 3.75)]
    public void Normalize_OverlayDuration_IsFiniteAndWithinDisplayLimits(double duration, double expected)
    {
        var settings = new Settings();
        settings.Overlay.DurationSeconds = duration;

        SettingsValidationService.Normalize(settings);

        Assert.Equal(expected, settings.Overlay.DurationSeconds);
    }

    [Fact]
    public void Normalize_PreservesInvalidScheduledTimeZoneForValidation()
    {
        var settings = new Settings
        {
            Routines = new RoutinesSettings
            {
                Items =
                [
                    new AudioRoutine
                    {
                        Id = "routine-schedule",
                        Name = "Morning",
                        Enabled = true,
                        TriggerKind = RoutineTriggerKind.Scheduled,
                        ScheduleTime = new TimeOnly(8, 0),
                        ScheduleTimeZoneId = "Invalid/TimeZone",
                        OutputDeviceId = "out-1",
                    }
                ]
            }
        };

        SettingsValidationService.Normalize(settings);

        var routine = Assert.Single(settings.Routines.Items);
        Assert.Equal("Invalid/TimeZone", routine.ScheduleTimeZoneId);
        Assert.NotNull(routine.ValidateTriggers());
    }

    [Fact]
    public void Normalize_AssignsUniqueIdsToDuplicateRoutines()
    {
        var settings = new Settings
        {
            Routines = new RoutinesSettings
            {
                Items =
                [
                    new AudioRoutine { Id = "duplicate", Name = "One", OutputDeviceId = "out-1" },
                    new AudioRoutine { Id = "DUPLICATE", Name = "Two", OutputDeviceId = "out-2" },
                ]
            }
        };

        SettingsValidationService.Normalize(settings);

        Assert.Equal(2, settings.Routines.Items.Select(static routine => routine.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal("duplicate", settings.Routines.Items[0].Id);
        Assert.NotEqual("DUPLICATE", settings.Routines.Items[1].Id);
    }

    private static readonly string[] ExpectedOutputRoles = ["Console", "Multimedia", "Communications"];
    private static readonly string[] ExpectedInputRoles = ["Multimedia", "Communications", "Console"];

    [Fact]
    public void Normalize_CanonicalizesAndDeduplicatesRoleSelections()
    {
        var settings = new Settings
        {
            DeviceSwitching = new DeviceSwitchingSettings
            {
                Output = new DeviceSwitchingOutputSettings
                {
                    SwitchRoles = ["console", "MULTIMEDIA", "unknown", " communications ", "console"]
                },
                Input = new DeviceSwitchingInputSettings
                {
                    SwitchRoles = null!
                }
            }
        };

        SettingsValidationService.Normalize(settings);

        Assert.Equal(ExpectedOutputRoles, settings.DeviceSwitching.Output.SwitchRoles);
        Assert.Equal(ExpectedInputRoles, settings.DeviceSwitching.Input.SwitchRoles);
    }

    [Fact]
    public void Normalize_PreservesPackagedAppRoutineTriggerAndPerAppRouting()
    {
        var settings = new Settings
        {
            Routines = new RoutinesSettings
            {
                Items =
                [
                    new AudioRoutine
                    {
                        Id = " routine-1 ",
                        Name = " Spotify ",
                        Enabled = true,
                        UsesApplicationTrigger = true,
                        TriggerAppPath = "  SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify  ",
                        RouteToApplication = true,
                        OutputDeviceId = " out-1 ",
                        OutputDeviceName = " Speakers "
                    }
                ]
            }
        };

        SettingsValidationService.Normalize(settings);

        AudioRoutine routine = Assert.Single(settings.Routines.Items);
        Assert.Equal("routine-1", routine.Id);
        Assert.Equal("Spotify", routine.Name);
        Assert.Equal(RoutineTriggerKind.Application, routine.TriggerKind);
        Assert.Equal("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", routine.TriggerAppPath);
        Assert.True(routine.RouteToApplication);
        Assert.Equal("out-1", routine.OutputDeviceId);
        Assert.Equal("Speakers", routine.OutputDeviceName);
    }

    [Fact]
    public void Normalize_PreservesProcessFocusRoutineMetadata()
    {
        var settings = new Settings
        {
            Routines = new RoutinesSettings
            {
                Items =
                [
                    new AudioRoutine
                    {
                        Id = " routine-1 ",
                        Name = " Spotify Focus ",
                        Enabled = true,
                        TriggerKind = RoutineTriggerKind.Application,
                        TriggerAppPath = "  C:\\Apps\\Spotify\\Spotify.exe  ",
                        ApplicationTriggerMode = ApplicationTriggerMode.ProcessFocus,
                        ApplicationTriggerTitlePattern = "  playlist  ",
                        ApplicationTriggerTitleMatchMode = ApplicationTriggerTitleMatchMode.Regex,
                        OutputDeviceId = " out-1 ",
                        OutputDeviceName = " Speakers "
                    }
                ]
            }
        };

        SettingsValidationService.Normalize(settings);

        AudioRoutine routine = Assert.Single(settings.Routines.Items);
        Assert.Equal("routine-1", routine.Id);
        Assert.Equal("Spotify Focus", routine.Name);
        Assert.Equal(RoutineTriggerKind.Application, routine.TriggerKind);
        Assert.Equal(@"C:\Apps\Spotify\Spotify.exe", routine.TriggerAppPath);
        Assert.Equal(ApplicationTriggerMode.ProcessFocus, routine.ApplicationTriggerMode);
        Assert.Equal("playlist", routine.ApplicationTriggerTitlePattern);
        Assert.Equal(ApplicationTriggerTitleMatchMode.Regex, routine.ApplicationTriggerTitleMatchMode);
    }

    [Fact]
    public void Normalize_PreservesDeviceChangeTriggerWithoutRestoringOnDeactivate()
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
                        Triggers = [new() { Kind = RoutineTriggerKind.DeviceChange }],
                        OutputDeviceId = "out-1",
                        OutputDeviceName = "Speakers"
                    }
                ]
            }
        };

        SettingsValidationService.Normalize(settings);

        AudioRoutine routine = Assert.Single(settings.Routines.Items);
        Assert.Equal(RoutineTriggerKind.DeviceChange, routine.TriggerKind);
        Assert.False(routine.RestorePreviousAudioOnDeactivate);
        Assert.Equal(RoutineTriggerKind.DeviceChange, Assert.Single(routine.Triggers).Kind);
    }

    [Fact]
    public void Normalize_PreservesRoutineVolumeTargets()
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
                        OutputVolumePercent = 35,
                        InputVolumePercent = 0
                    }
                ]
            }
        };

        SettingsValidationService.Normalize(settings);

        AudioRoutine routine = Assert.Single(settings.Routines.Items);
        Assert.Equal(35, routine.OutputVolumePercent);
        Assert.Equal(0, routine.InputVolumePercent);
    }

    [Fact]
    public void Normalize_PreservesScheduledRoutineTriggerData()
    {
        var settings = new Settings
        {
            Routines = new RoutinesSettings
            {
                Items =
                [
                    new AudioRoutine
                    {
                        Id = "routine-schedule",
                        Name = "Morning",
                        Enabled = true,
                        TriggerKind = RoutineTriggerKind.Scheduled,
                        ScheduleTime = new TimeOnly(9, 30),
                        ScheduleDays = [DayOfWeek.Monday, DayOfWeek.Wednesday],
                        ScheduleTimeZoneId = "Pacific Standard Time",
                        OutputDeviceId = "out-1",
                        OutputDeviceName = "Speakers"
                    }
                ]
            }
        };

        SettingsValidationService.Normalize(settings);

        AudioRoutine routine = Assert.Single(settings.Routines.Items);
        Assert.Equal(RoutineTriggerKind.Scheduled, routine.TriggerKind);
        Assert.Equal(new TimeOnly(9, 30), routine.ScheduleTime);
        Assert.Equal([DayOfWeek.Monday, DayOfWeek.Wednesday], [.. routine.ScheduleDays.OrderBy(static day => (int)day)]);
        Assert.Equal("Pacific Standard Time", routine.ScheduleTimeZoneId);
    }

    [Fact]
    public void Normalize_PreservesWifiRoutineTriggerData()
    {
        var settings = new Settings
        {
            Routines = new RoutinesSettings
            {
                Items =
                [
                    new AudioRoutine
                    {
                        Id = "routine-wifi",
                        Name = "Office",
                        Enabled = true,
                        TriggerKind = RoutineTriggerKind.Network,
                        TriggerNetworkName = "  Office WiFi  ",
                        NetworkTriggerDirection = NetworkTriggerDirection.Both,
                        OutputDeviceId = "out-1",
                        OutputDeviceName = "Speakers"
                    }
                ]
            }
        };

        SettingsValidationService.Normalize(settings);

        AudioRoutine routine = Assert.Single(settings.Routines.Items);
        Assert.Equal(RoutineTriggerKind.Network, routine.TriggerKind);
        Assert.Equal("  Office WiFi  ", routine.TriggerNetworkName);
        Assert.Equal(NetworkTriggerDirection.Both, routine.NetworkTriggerDirection);
    }

    [Fact]
    public void Normalize_PreservesNetworkName_ForDisconnectOnlyRoutine()
    {
        var settings = new Settings
        {
            Routines = new RoutinesSettings
            {
                Items =
                [
                    new AudioRoutine
                    {
                        Id = "routine-network-disconnect",
                        Name = "Leave Network",
                        Enabled = true,
                        TriggerKind = RoutineTriggerKind.Network,
                        TriggerNetworkName = "  Office WiFi  ",
                        NetworkTriggerDirection = NetworkTriggerDirection.Disconnect,
                        OutputDeviceId = "out-1",
                        OutputDeviceName = "Speakers"
                    }
                ]
            }
        };

        SettingsValidationService.Normalize(settings);

        AudioRoutine routine = Assert.Single(settings.Routines.Items);
        Assert.Equal(RoutineTriggerKind.Network, routine.TriggerKind);
        Assert.Equal("  Office WiFi  ", routine.TriggerNetworkName);
        Assert.Equal(NetworkTriggerDirection.Disconnect, routine.NetworkTriggerDirection);
    }

    [Fact]
    public void ValidateCycle_ReturnsDuplicateAndDisconnectedConfiguredDeviceNames()
    {
        CycleDevice[] configured =
        [
            new CycleDevice { Id = "a", Name = "Speakers" },
            new CycleDevice { Id = "a", Name = "Speakers" },
            new CycleDevice { Id = "b", Name = "Headset" },
            new CycleDevice { Id = "c", Name = "USB DAC" },
        ];

        CycleDevice[] active =
        [
            new CycleDevice { Id = "b", Name = "Headset (Active)" },
        ];

        CycleValidationResult result = SettingsValidationService.ValidateCycle(configured, active);

        Assert.False(result.IsValid);
        Assert.Equal(["Speakers"], result.DuplicateDeviceNames);
        Assert.Equal(["Speakers", "USB DAC"], result.DisconnectedDeviceNames);
    }

    [Fact]
    public void EvaluateCycleSwitchPreflight_ReportsExpectedInputReasons()
    {
        CycleDevice[] configured =
        [
            new CycleDevice { Id = "a", Name = "Mic A" },
            new CycleDevice { Id = "b", Name = "Mic B" },
        ];

        CycleDevice[] active =
        [
            new CycleDevice { Id = "a", Name = "Mic A (Connected)" },
        ];

        CycleSwitchPreflightResult result = SettingsValidationService.EvaluateCycleSwitchPreflight(
            configured,
            active,
            hasDefaultInputDevice: false,
            output: false);

        Assert.False(result.CanSwitch);
        Assert.Equal(2, result.ConfiguredCount);
        Assert.Equal(1, result.ConnectedConfiguredCount);
        Assert.False(result.HasDefaultInputDevice);
        Assert.Equal(["no-alternate-connected-device", AppConstants.Audio.ErrorCodes.CyclePreflight.NoDefaultInputDevice], result.Reasons);
    }

    [Fact]
    public void EvaluateDiagnostics_ReportsInvalidHotkey()
    {
        var settings = new Settings
        {
            Hotkeys = new HotkeysSettings
            {
                App = new HotkeysAppSettings
                {
                    ToggleAppVisibility = "Ctrl+Alt+H"
                },
                Listen = new HotkeysListenSettings
                {
                    ListenToInput = "Ctrl+BadToken+L"
                },
                Volume = new HotkeysVolumeSettings
                {
                    OutputUp = "Ctrl+BadToken+PageUp"
                }
            }
        };

        CycleDevice[] activeOutputs =
        [
            new CycleDevice { Id = "out-a", Name = "Speakers" },
        ];

        CycleDevice[] activeInputs =
        [
            new CycleDevice { Id = "in-a", Name = "Mic" },
        ];

        SettingsDiagnosticsResult diagnostics = SettingsValidationService.EvaluateDiagnostics(settings, activeOutputs, activeInputs);

        Assert.True(diagnostics.HasWarnings);
        Assert.Contains(diagnostics.Warnings, warning => warning.Code == "invalid-hotkey-listen-to-input-hotkey");
        Assert.Contains(diagnostics.Warnings, warning => warning.Code == "invalid-hotkey-output-volume-up-hotkey");
    }

    [Fact]
    public void EvaluateDiagnostics_ReportsMissingWifiSsid()
    {
        var settings = new Settings
        {
            Routines = new RoutinesSettings
            {
                Items =
                [
                    new AudioRoutine
                    {
                        Id = "routine-wifi",
                        Name = "Office",
                        Enabled = true,
                        TriggerKind = RoutineTriggerKind.Network,
                        TriggerNetworkName = string.Empty,
                        OutputDeviceId = "out-1",
                        OutputDeviceName = "Speakers"
                    }
                ]
            }
        };

        SettingsDiagnosticsResult diagnostics = SettingsValidationService.EvaluateDiagnostics(settings, [], []);

        Assert.Contains(diagnostics.Warnings, warning => warning.Code == "invalid-routine-trigger-network-name-0");
    }

    [Fact]
    public void EvaluateDiagnostics_DoesNotReportMissingNetworkName_ForDisconnectOnlyNetworkRoutine()
    {
        var settings = new Settings
        {
            Routines = new RoutinesSettings
            {
                Items =
                [
                    new AudioRoutine
                    {
                        Id = "routine-network-disconnect",
                        Name = "Leave Network",
                        Enabled = true,
                        TriggerKind = RoutineTriggerKind.Network,
                        NetworkTriggerDirection = NetworkTriggerDirection.Disconnect,
                        TriggerNetworkName = string.Empty,
                        OutputDeviceId = "out-1",
                        OutputDeviceName = "Speakers"
                    }
                ]
            }
        };

        SettingsDiagnosticsResult diagnostics = SettingsValidationService.EvaluateDiagnostics(settings, [], []);

        Assert.DoesNotContain(diagnostics.Warnings, warning => warning.Code == "invalid-routine-trigger-network-name-0");
    }

    [Fact]
    public void EvaluateDiagnostics_TreatsMouseHotkeysWithoutModifierAsInvalid()
    {
        var settings = new Settings
        {
            Hotkeys = new HotkeysSettings
            {
                App = new HotkeysAppSettings
                {
                    ToggleAppVisibility = "WheelUp"
                },
                Media = new HotkeysMediaSettings
                {
                    NextTrack = "Ctrl+MouseX1"
                }
            }
        };

        SettingsDiagnosticsResult diagnostics = SettingsValidationService.EvaluateDiagnostics(settings, [], []);

        Assert.Contains(diagnostics.Warnings, warning => warning.Code == "invalid-hotkey-toggle-app-visibility-hotkey");
        Assert.DoesNotContain(diagnostics.Warnings, warning => warning.Code == "invalid-hotkey-next-track-hotkey");
    }

    [Fact]
    public void EvaluateDiagnostics_TreatsBareTextKeysAsInvalid_ButAllowsStandaloneFunctionKeys()
    {
        var settings = new Settings
        {
            Hotkeys = new HotkeysSettings
            {
                App = new HotkeysAppSettings
                {
                    ToggleAppVisibility = "A"
                },
                Media = new HotkeysMediaSettings
                {
                    PlayPause = "F8"
                }
            }
        };

        SettingsDiagnosticsResult diagnostics = SettingsValidationService.EvaluateDiagnostics(settings, [], []);

        Assert.Contains(diagnostics.Warnings, warning => warning.Code == "invalid-hotkey-toggle-app-visibility-hotkey");
        Assert.DoesNotContain(diagnostics.Warnings, warning => warning.Code == "invalid-hotkey-play-pause-hotkey");
    }

    [Fact]
    public void EvaluateDiagnostics_ReportsInvalidShowCurrentTrackHotkey()
    {
        var settings = new Settings
        {
            Hotkeys = new HotkeysSettings
            {
                Media = new HotkeysMediaSettings
                {
                    ShowCurrentTrack = "Ctrl+BadToken+I"
                }
            }
        };

        SettingsDiagnosticsResult diagnostics = SettingsValidationService.EvaluateDiagnostics(settings, [], []);

        Assert.Contains(diagnostics.Warnings, warning => warning.Code == "invalid-hotkey-show-current-track-hotkey");
    }

    [Fact]
    public void EvaluateDiagnostics_ReportsReservedWindowsHotkeys()
    {
        var settings = new Settings
        {
            Hotkeys = new HotkeysSettings
            {
                App = new HotkeysAppSettings
                {
                    ToggleAppVisibility = "Win+A"
                },
                Volume = new HotkeysVolumeSettings
                {
                    OutputUp = "Alt+Tab"
                },
                Mute = new HotkeysMuteSettings
                {
                    Input = "Win+Shift+S",
                    Output = "Win+Space",
                    Deafen = "Win+P"
                },
                Listen = new HotkeysListenSettings
                {
                    ListenToInput = "Alt+F4"
                },
                Media = new HotkeysMediaSettings
                {
                    NextTrack = "Alt+Space",
                    PreviousTrack = "Win+Left",
                    PlayPause = "Win+S"
                }
            }
        };

        SettingsDiagnosticsResult diagnostics = SettingsValidationService.EvaluateDiagnostics(settings, [], []);

        Assert.Contains(diagnostics.Warnings, warning => warning.Code == "reserved-hotkey-toggle-app-visibility-hotkey");
        Assert.Contains(diagnostics.Warnings, warning => warning.Code == "reserved-hotkey-output-volume-up-hotkey");
        Assert.Contains(diagnostics.Warnings, warning => warning.Code == "reserved-hotkey-mute-input-hotkey");
        Assert.Contains(diagnostics.Warnings, warning => warning.Code == "reserved-hotkey-mute-output-hotkey");
        Assert.Contains(diagnostics.Warnings, warning => warning.Code == "reserved-hotkey-deafen-hotkey");
        Assert.Contains(diagnostics.Warnings, warning => warning.Code == "reserved-hotkey-listen-to-input-hotkey");
        Assert.Contains(diagnostics.Warnings, warning => warning.Code == "reserved-hotkey-next-track-hotkey");
        Assert.Contains(diagnostics.Warnings, warning => warning.Code == "reserved-hotkey-previous-track-hotkey");
        Assert.Contains(diagnostics.Warnings, warning => warning.Code == "reserved-hotkey-play-pause-hotkey");
        Assert.Contains(diagnostics.Warnings, warning => warning.Code == "reserved-hotkey-toggle-app-visibility-hotkey");
    }

    [Fact]
    public void EvaluateDiagnostics_AllowsStandaloneSpecialKeysButRejectsNavigationKeys()
    {
        var settings = new Settings
        {
            Hotkeys = new HotkeysSettings
            {
                App = new HotkeysAppSettings
                {
                    ToggleAppVisibility = "PrintScreen"
                },
                Media = new HotkeysMediaSettings
                {
                    PlayPause = "Home"
                },
                Volume = new HotkeysVolumeSettings
                {
                    OutputUp = "Ctrl+Up",
                    OutputDown = "Ctrl+Down"
                },
                Mute = new HotkeysMuteSettings
                {
                    Input = "Ctrl+Shift+M",
                    Output = "Ctrl+Shift+S",
                    Deafen = "Ctrl+Shift+D"
                },
            }
        };

        SettingsDiagnosticsResult diagnostics = SettingsValidationService.EvaluateDiagnostics(settings, [], []);

        Assert.DoesNotContain(diagnostics.Warnings, warning => warning.Code == "invalid-hotkey-toggle-app-visibility-hotkey");
        Assert.Contains(diagnostics.Warnings, warning => warning.Code == "invalid-hotkey-play-pause-hotkey");
    }

    [Fact]
    public void EvaluateDiagnostics_ReportsReservedRoutineHotkey()
    {
        var settings = new Settings
        {
            Routines = new RoutinesSettings
            {
                Items =
                [
                    new AudioRoutine
                    {
                        Name = "Routine 1",
                        Enabled = true,
                        TriggerKind = RoutineTriggerKind.Hotkey,
                        OutputDeviceId = "out-1",
                        Hotkey = "Ctrl+Esc"
                    }
                ]
            }
        };

        SettingsDiagnosticsResult diagnostics = SettingsValidationService.EvaluateDiagnostics(settings, [], []);

        Assert.Contains(diagnostics.Warnings, warning => warning.Code == "reserved-routine-hotkey-0");
    }

    [Fact]
    public void EvaluateDiagnostics_ReportsInvalidVolumeStep()
    {
        var settings = new Settings
        {
            Hotkeys = new HotkeysSettings
            {
                Volume = new HotkeysVolumeSettings
                {
                    OutputVolumeStepPercent = 0,
                    InputVolumeStepPercent = 101
                }
            }
        };

        SettingsDiagnosticsResult diagnostics = SettingsValidationService.EvaluateDiagnostics(settings, [], []);

        Assert.Contains(diagnostics.Warnings, warning => warning.Code == "invalid-output-volume-step-percent");
        Assert.Contains(diagnostics.Warnings, warning => warning.Code == "invalid-input-volume-step-percent");
    }

    [Fact]
    public void EvaluateDiagnostics_ReportsDisconnectedCycleDevices()
    {
        var settings = new Settings
        {
            DeviceSwitching = new DeviceSwitchingSettings
            {
                Output = new DeviceSwitchingOutputSettings
                {
                    CycleDevices =
                    [
                        new CycleDevice { Id = "out-missing", Name = "Desk Speakers" }
                    ]
                },
                Input = new DeviceSwitchingInputSettings
                {
                    CycleDevices =
                    [
                        new CycleDevice { Id = "in-missing", Name = "USB Mic" }
                    ]
                }
            }
        };

        CycleDevice[] activeOutputs =
        [
            new CycleDevice { Id = "out-a", Name = "Connected Output" },
        ];

        CycleDevice[] activeInputs =
        [
            new CycleDevice { Id = "in-a", Name = "Connected Input" },
        ];

        SettingsDiagnosticsResult diagnostics = SettingsValidationService.EvaluateDiagnostics(settings, activeOutputs, activeInputs);

        Assert.Contains(diagnostics.Warnings, warning => warning.Code == "output-cycle-disconnected-devices");
        Assert.Contains(diagnostics.Warnings, warning => warning.Code == "input-cycle-disconnected-devices");
    }

    [Fact]
    public void RoutineDiagnostics_DescribeAcceptedActionsAndTriggersConsistently()
    {
        var schedule = new RoutineTrigger { Kind = RoutineTriggerKind.Scheduled, Time = new(9, 0), EndTime = new(17, 0) };
        var routine = new AudioRoutine
        {
            Name = "Studio",
            RouteToApplication = true,
            TargetAppPath = @"C:\Apps\Player.exe",
            Triggers = [schedule],
            RestorePreviousAudioOnDeactivate = true,
        };
        // The setter rejects restoration without an active interval. Remove the
        // interval after opting in to exercise the inconsistent draft diagnostic.
        routine.Triggers = [];
        Assert.True(routine.RestorePreviousAudioOnDeactivate);
        List<SettingsDiagnostic> warnings = [];
        RoutineValidator.AddDiagnostics([routine], warnings);
        foreach (string code in new[] { "target", "stateful-options", "stateful-restore-target", "app-audio-only" })
        {
            var warning = Assert.Single(warnings, item => item.Code == $"invalid-routine-{code}-0");
            Assert.Equal(warning.Message, LocalizationService.English.Format(warning.UiMessage!));
            Assert.Equal(warning.SuggestedAction, LocalizationService.English.Format(warning.UiSuggestedAction!));
        }

        routine.Triggers = [schedule];
        routine.AppVolumePercent = 50;
        warnings.Clear();
        RoutineValidator.AddDiagnostics([routine], warnings);
        Assert.Empty(warnings);

        routine.AppVolumePercent = null;
        routine.AppMuteAction = RoutineMuteAction.Mute;
        RoutineValidator.AddDiagnostics([routine], warnings);
        Assert.Empty(warnings);

        routine.AppMuteAction = RoutineMuteAction.Unchanged;
        routine.RouteToApplication = false;
        routine.InputMonitoringAction = RoutineInputMonitoringAction.Disable;
        RoutineValidator.AddDiagnostics([routine], warnings);
        Assert.Empty(warnings);
    }

    [Fact]
    public void EvaluateDiagnostics_AllowsVolumeOnlyRoutineTargets()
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
                        TriggerKind = RoutineTriggerKind.Hotkey,
                        Hotkey = "Ctrl+Alt+R",
                        OutputVolumePercent = 50
                    }
                ]
            }
        };

        SettingsDiagnosticsResult diagnostics = SettingsValidationService.EvaluateDiagnostics(settings, [], []);

        Assert.DoesNotContain(diagnostics.Warnings, warning => warning.Code == "invalid-routine-target-0");
    }

    [Fact]
    public void Normalize_ClampsRoutineVolumeTargetsIntoRange()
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
                        OutputVolumePercent = -1,
                        InputVolumePercent = 101
                    }
                ]
            }
        };

        SettingsValidationService.Normalize(settings);

        AudioRoutine routine = Assert.Single(settings.Routines.Items);
        Assert.Equal(0, routine.OutputVolumePercent);
        Assert.Equal(100, routine.InputVolumePercent);
    }

    [Fact]
    public void EvaluateDiagnostics_IgnoresDisabledSwitchHotkeyWarnings()
    {
        var settings = new Settings
        {
            DeviceSwitching = new DeviceSwitchingSettings
            {
                Output = new DeviceSwitchingOutputSettings
                {
                    HotkeysEnabled = false,
                    SwitchHotkey = "Ctrl+BadToken+X",
                    ReverseSwitchHotkey = "Ctrl+BadToken+Y"
                },
                Input = new DeviceSwitchingInputSettings
                {
                    HotkeysEnabled = false,
                    SwitchHotkey = "Ctrl+BadToken+Z",
                    ReverseSwitchHotkey = "Ctrl+BadToken+Q"
                }
            }
        };

        SettingsDiagnosticsResult diagnostics = SettingsValidationService.EvaluateDiagnostics(settings, [], []);

        Assert.DoesNotContain(diagnostics.Warnings, warning => warning.Code == "invalid-hotkey-output-switch-hotkey");
        Assert.DoesNotContain(diagnostics.Warnings, warning => warning.Code == "invalid-hotkey-output-reverse-switch-hotkey");
        Assert.DoesNotContain(diagnostics.Warnings, warning => warning.Code == "invalid-hotkey-input-switch-hotkey");
        Assert.DoesNotContain(diagnostics.Warnings, warning => warning.Code == "invalid-hotkey-input-reverse-switch-hotkey");
    }

    [Fact]
    public void EvaluateDiagnostics_ReportsOutputAndInputSwitchHotkeyWarningsIndependently()
    {
        var settings = new Settings
        {
            DeviceSwitching = new DeviceSwitchingSettings
            {
                Output = new DeviceSwitchingOutputSettings
                {
                    HotkeysEnabled = true,
                    SwitchHotkey = "Ctrl+BadToken+O",
                    ReverseSwitchHotkey = "Ctrl+BadToken+Shift+O",
                },
                Input = new DeviceSwitchingInputSettings
                {
                    HotkeysEnabled = true,
                    SwitchHotkey = "Ctrl+BadToken+I",
                    ReverseSwitchHotkey = "Ctrl+BadToken+Shift+I",
                }
            }
        };

        SettingsDiagnosticsResult diagnostics = SettingsValidationService.EvaluateDiagnostics(settings, [], []);

        Assert.Contains(diagnostics.Warnings, warning => warning.Code == "invalid-hotkey-output-switch-hotkey");
        Assert.Contains(diagnostics.Warnings, warning => warning.Code == "invalid-hotkey-output-reverse-switch-hotkey");
        Assert.Contains(diagnostics.Warnings, warning => warning.Code == "invalid-hotkey-input-switch-hotkey");
        Assert.Contains(diagnostics.Warnings, warning => warning.Code == "invalid-hotkey-input-reverse-switch-hotkey");
    }
}
