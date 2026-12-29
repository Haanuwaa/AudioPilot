using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using AudioPilot.Constants;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Serialization;

namespace AudioPilot.Cli
{
    public static class CliConfigManager
    {
        private const int MaxMidiVolumeControls = AppConstants.Limits.MaxMidiVolumeControls;
        private static readonly string[] SupportedSwitchRoles = ["Multimedia", "Communications", "Console"];
        private static readonly AudioPilotMidiControlsJsonContext CompactMidiControlsJsonContext = new(new JsonSerializerOptions
        {
            WriteIndented = false,
            PropertyNameCaseInsensitive = true,
        });
        private static readonly AudioPilotMidiControlsJsonContext StrictMidiControlsJsonContext = new(new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            AllowDuplicateProperties = false,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            MaxDepth = 16,
        });
        private static readonly ConfigEntry[] Entries =
        [
            CreateBoolEntry("push-to-talk-enabled",
                settings => settings.Hotkeys.Mute.PushToTalkEnabled,
                (settings, parsed) => settings.Hotkeys.Mute.PushToTalkEnabled = parsed),
            CreateBoolEntry(
                "check-for-updates",
                settings => settings.Updates.CheckAutomatically,
                (settings, parsed) => settings.Updates.CheckAutomatically = parsed),
            CreateEnumEntry(
                "theme",
                settings => settings.App.Theme,
                (settings, parsed) => settings.App.Theme = parsed,
                "Invalid theme value. Use: System|Light|Dark."),
            CreateCustomEntry(
                "language",
                settings => LocalizationService.NormalizeLanguage(settings.App.Language),
                (settings, value) =>
                {
                    string? language = LocalizationService.FindRegisteredCode(value.Trim());
                    if (language == null)
                        return ConfigSetResult.FromFailure("Invalid language. Use: " + string.Join("|", LocalizationService.Languages.Select(option => option.Code)) + ".");
                    settings.App.Language = language;
                    return ConfigSetResult.FromSuccess();
                },
                CliKeyMetadataFactory.Create("language", "string", string.Join("|", LocalizationService.Languages.Select(option => option.Code)),
                    "persisted", defaultValue: "System")),
            CreateBoolEntry(
                "auto-save-enabled",
                settings => settings.App.AutoSaveEnabled,
                (settings, parsed) => settings.App.AutoSaveEnabled = parsed),
            CreateBoolEntry(
                "play-app-sounds",
                settings => settings.App.PlayAppSounds,
                (settings, parsed) => settings.App.PlayAppSounds = parsed),
            CreateBoolEntry(
                "use-scheduled-startup",
                settings => settings.Startup.UseTaskScheduler,
                (settings, parsed) => settings.Startup.UseTaskScheduler = parsed),
            CreateBoolEntry(
                "run-at-startup",
                settings => settings.Startup.Enabled,
                (settings, parsed) => settings.Startup.Enabled = parsed),
            CreateEnumEntry(
                "start-in-tray",
                settings => settings.Startup.StartInTray,
                (settings, parsed) => settings.Startup.StartInTray = parsed,
                "Invalid startup tray behavior. Use: WindowsStartupOnly|Always|Never."),
            CreateBoolEntry(
                "preserve-audio-levels",
                settings => settings.DeviceSwitching.PreserveAudioLevels,
                (settings, parsed) => settings.DeviceSwitching.PreserveAudioLevels = parsed),
            CreateBoolEntry(
                "keep-mute-state-when-switching",
                settings => settings.DeviceSwitching.KeepMuteStateWhenSwitching,
                (settings, parsed) => settings.DeviceSwitching.KeepMuteStateWhenSwitching = parsed),
            CreateBoolEntry(
                "picker-show-all-available-devices",
                settings => settings.DeviceSwitching.PickerShowAllAvailableDevices,
                (settings, parsed) => settings.DeviceSwitching.PickerShowAllAvailableDevices = parsed),
            CreateBoolEntry(
                "auto-scroll-to-mixer-on-restore",
                settings => settings.App.AutoScrollToMixerOnRestore,
                (settings, parsed) => settings.App.AutoScrollToMixerOnRestore = parsed),
            CreateEnumEntry(
                "close-button-behavior",
                settings => settings.App.CloseButtonBehavior,
                (settings, parsed) => settings.App.CloseButtonBehavior = parsed,
                "Invalid close button behavior. Use: Exit|HideToTray."),
            CreateEnumEntry(
                "minimize-button-behavior",
                settings => settings.App.MinimizeButtonBehavior,
                (settings, parsed) => settings.App.MinimizeButtonBehavior = parsed,
                "Invalid minimize button behavior. Use: HideToTray|MinimizeToTaskbar."),
            CreateEnumEntry(
                "tray-left-click-action",
                settings => settings.App.TrayLeftClickAction,
                (settings, parsed) => settings.App.TrayLeftClickAction = parsed,
                "Invalid tray left-click action. Use: None|QuickMixer|QuickDevicePicker|NowPlaying|ToggleWindow|SwitchOutput|SwitchInput|MuteOutput|MuteInput|Deafen."),
            CreateEnumEntry(
                "tray-double-click-action",
                settings => settings.App.TrayDoubleClickAction,
                (settings, parsed) => settings.App.TrayDoubleClickAction = parsed,
                "Invalid tray double-click action. Use: None|QuickMixer|QuickDevicePicker|NowPlaying|ToggleWindow|SwitchOutput|SwitchInput|MuteOutput|MuteInput|Deafen."),
            CreateEnumEntry(
                "tray-middle-click-action",
                settings => settings.App.TrayMiddleClickAction,
                (settings, parsed) => settings.App.TrayMiddleClickAction = parsed,
                "Invalid tray middle-click action. Use: None|QuickMixer|QuickDevicePicker|NowPlaying|ToggleWindow|SwitchOutput|SwitchInput|MuteOutput|MuteInput|Deafen."),
            CreateBoolEntry(
                "show-tray-input-status",
                settings => settings.App.ShowTrayInputStatus,
                (settings, parsed) => settings.App.ShowTrayInputStatus = parsed),
            CreateBoolEntry(
                "suppress-device-startup-warnings",
                settings => settings.Startup.SuppressDeviceWarnings,
                (settings, parsed) => settings.Startup.SuppressDeviceWarnings = parsed),
            CreateEnumStringEntry<Logging.LogLevel>(
                "log-level",
                settings => settings.Diagnostics.LogLevel,
                (settings, parsed) => settings.Diagnostics.LogLevel = parsed.ToString(),
                "Invalid log level. Use: Trace|Debug|Info|Warning|Error|Fatal|None."),
            CreateBoolEntry(
                "redact-log-content",
                settings => settings.Diagnostics.RedactLogContent,
                (settings, parsed) => settings.Diagnostics.RedactLogContent = parsed),
            CreateEnumEntry(
                "overlay-position",
                settings => settings.Overlay.Position,
                (settings, parsed) => settings.Overlay.Position = parsed,
                "Invalid overlay position. Use: TopLeft|TopCenter|TopRight|BottomLeft|BottomCenter|BottomRight|Center."),
            CreateEnumEntry(
                "overlay-monitor",
                settings => settings.Overlay.MonitorMode,
                (settings, parsed) => settings.Overlay.MonitorMode = parsed,
                "Invalid overlay monitor. Use: Cursor|ActiveWindow|Primary."),
            CreateBoolEntry(
                "overlay-enabled",
                settings => settings.Overlay.Enabled,
                (settings, parsed) => settings.Overlay.Enabled = parsed),
            CreateBoolEntry(
                "overlay-hotplug-enabled",
                settings => settings.Overlay.ShowDeviceHotplugOverlays,
                (settings, parsed) => settings.Overlay.ShowDeviceHotplugOverlays = parsed),
            CreateBoolEntry(
                "overlay-check-routing-after-switch",
                settings => settings.Overlay.CheckRoutingAfterSwitch,
                (settings, parsed) => settings.Overlay.CheckRoutingAfterSwitch = parsed),
            CreateBoolEntry(
                "overlay-hide-media-details",
                settings => settings.Overlay.HideMediaDetails,
                (settings, parsed) => settings.Overlay.HideMediaDetails = parsed),
            CreateDoubleRangeEntry(
                "overlay-duration-seconds",
                settings => settings.Overlay.DurationSeconds,
                (settings, parsed) => settings.Overlay.DurationSeconds = parsed,
                0.5,
                10.0,
                "Invalid overlay duration. Use a number between 0.5 and 10.",
                "Invalid overlay duration range. Use a value between 0.5 and 10."),
            CreateValidatedHotkeyEntry(HotkeyDescriptors.GetById(AppConstants.Hotkeys.OutputSwitchHotkeyId)),
            CreateValidatedHotkeyEntry(HotkeyDescriptors.GetById(AppConstants.Hotkeys.OutputReverseSwitchHotkeyId)),
            CreateBoolEntry(
                "output-hotkeys-enabled",
                settings => settings.DeviceSwitching.Output.HotkeysEnabled,
                (settings, parsed) => settings.DeviceSwitching.Output.HotkeysEnabled = parsed),
            CreateBoolEntry(
                "output-mute-all-defaults",
                settings => settings.DeviceSwitching.Output.MuteAllDefaults,
                (settings, parsed) => settings.DeviceSwitching.Output.MuteAllDefaults = parsed),
            CreateCustomEntry(
                "output-switch-roles",
                settings => string.Join(",", NormalizeRoles(settings.DeviceSwitching.Output.SwitchRoles)),
                (settings, rawValue) =>
                {
                    if (!TryParseSwitchRoles(rawValue, out List<string> roles, out string? error))
                    {
                        return ConfigSetResult.FromFailure(error);
                    }

                    settings.DeviceSwitching.Output.SwitchRoles = roles;
                    return ConfigSetResult.FromSuccess();
                }),
            CreateValidatedHotkeyEntry(HotkeyDescriptors.GetById(AppConstants.Hotkeys.InputSwitchHotkeyId)),
            CreateValidatedHotkeyEntry(HotkeyDescriptors.GetById(AppConstants.Hotkeys.InputReverseSwitchHotkeyId)),
            CreateBoolEntry(
                "input-hotkeys-enabled",
                settings => settings.DeviceSwitching.Input.HotkeysEnabled,
                (settings, parsed) => settings.DeviceSwitching.Input.HotkeysEnabled = parsed),
            CreateBoolEntry(
                "input-mute-all-defaults",
                settings => settings.DeviceSwitching.Input.MuteAllDefaults,
                (settings, parsed) => settings.DeviceSwitching.Input.MuteAllDefaults = parsed),
            CreateCustomEntry(
                "input-switch-roles",
                settings => string.Join(",", NormalizeRoles(settings.DeviceSwitching.Input.SwitchRoles)),
                (settings, rawValue) =>
                {
                    if (!TryParseSwitchRoles(rawValue, out List<string> roles, out string? error))
                    {
                        return ConfigSetResult.FromFailure(error);
                    }

                    settings.DeviceSwitching.Input.SwitchRoles = roles;
                    return ConfigSetResult.FromSuccess();
                }),
            CreateValidatedHotkeyEntry(HotkeyDescriptors.GetById(AppConstants.Hotkeys.ToggleAppVisibilityHotkeyId)),
            CreateValidatedHotkeyEntry(HotkeyDescriptors.GetById(AppConstants.Hotkeys.ShowAudioStatusHotkeyId)),
            CreateValidatedHotkeyEntry(HotkeyDescriptors.GetById(AppConstants.Hotkeys.QuickDevicePickerHotkeyId)),
            CreateValidatedHotkeyEntry(HotkeyDescriptors.GetById(AppConstants.Hotkeys.VolumeMixerHotkeyId)),
            CreateValidatedHotkeyEntry(HotkeyDescriptors.GetById(AppConstants.Hotkeys.MediaShowCurrentTrackId)),
            CreateValidatedHotkeyEntry(HotkeyDescriptors.GetById(AppConstants.Hotkeys.MediaCyclePlayerId)),
            CreateValidatedHotkeyEntry(HotkeyDescriptors.GetById(AppConstants.Hotkeys.MediaNowPlayingId)),
            CreateValidatedHotkeyEntry(HotkeyDescriptors.GetById(AppConstants.Hotkeys.MediaCycleSeekStepId)),
            CreateValidatedHotkeyEntry(HotkeyDescriptors.GetById(AppConstants.Hotkeys.MediaPlayPauseId)),
            CreateValidatedHotkeyEntry(HotkeyDescriptors.GetById(AppConstants.Hotkeys.MediaNextTrackId)),
            CreateValidatedHotkeyEntry(HotkeyDescriptors.GetById(AppConstants.Hotkeys.MediaPrevTrackId)),
            CreateValidatedHotkeyEntry(HotkeyDescriptors.GetById(AppConstants.Hotkeys.MediaSeekForwardId)),
            CreateValidatedHotkeyEntry(HotkeyDescriptors.GetById(AppConstants.Hotkeys.MediaSeekBackwardId)),
            CreateCustomEntry(
                "media-preferred-player",
                settings => string.IsNullOrEmpty(settings.Hotkeys.Media.PreferredPlayer) ? "auto" : settings.Hotkeys.Media.PreferredPlayer,
                (settings, rawValue) =>
                {
                    if (!MediaPlayerPreference.IsValid(rawValue))
                        return ConfigSetResult.FromFailure("Use auto, a Windows media source ID, or site: followed by an approved hostname.");
                    settings.Hotkeys.Media.PreferredPlayer = rawValue.Equals("auto", StringComparison.OrdinalIgnoreCase) ? "" : rawValue;
                    return ConfigSetResult.FromSuccess();
                }),
            CreateBoolEntry(
                "media-player-fallback",
                settings => settings.Hotkeys.Media.AllowPlayerFallback,
                (settings, parsed) => settings.Hotkeys.Media.AllowPlayerFallback = parsed),
            CreateCustomEntry(
                "media-seek-cycle-steps",
                settings => settings.Hotkeys.Media.SeekCycleSteps,
                (settings, rawValue) =>
                {
                    if (!MediaSeekStep.TryParseCycle(rawValue, out var steps))
                        return ConfigSetResult.FromFailure(MediaSeekStep.CycleHelp);
                    settings.Hotkeys.Media.SeekCycleSteps = MediaSeekStep.FormatCycle(steps);
                    return ConfigSetResult.FromSuccess();
                }),
            CreateCustomEntry(
                "media-seek-step-seconds",
                settings => settings.Hotkeys.Media.SeekStepSeconds.ToString("0.#", CultureInfo.InvariantCulture),
                (settings, rawValue) =>
                {
                    if (!MediaSeekStep.TryParse(rawValue, out decimal parsed))
                    {
                        return ConfigSetResult.FromFailure(MediaSeekStep.InputHelp);
                    }

                    settings.Hotkeys.Media.SeekStepSeconds = parsed;
                    return ConfigSetResult.FromSuccess();
                }),
            CreateValidatedHotkeyEntry(HotkeyDescriptors.GetById(AppConstants.Hotkeys.MuteInputId)),
            CreateValidatedHotkeyEntry(HotkeyDescriptors.GetById(AppConstants.Hotkeys.MuteOutputId)),
            CreateValidatedHotkeyEntry(HotkeyDescriptors.GetById(AppConstants.Hotkeys.DeafenId)),
            CreateValidatedHotkeyEntry(HotkeyDescriptors.GetById(AppConstants.Hotkeys.ListenToInputHotkeyId)),
            CreateValidatedHotkeyEntry(HotkeyDescriptors.GetById(AppConstants.Hotkeys.OutputVolumeUpHotkeyId)),
            CreateValidatedHotkeyEntry(HotkeyDescriptors.GetById(AppConstants.Hotkeys.OutputVolumeDownHotkeyId)),
            CreateValidatedHotkeyEntry(HotkeyDescriptors.GetById(AppConstants.Hotkeys.InputVolumeUpHotkeyId)),
            CreateValidatedHotkeyEntry(HotkeyDescriptors.GetById(AppConstants.Hotkeys.ForegroundVolumeUpHotkeyId)),
            CreateValidatedHotkeyEntry(HotkeyDescriptors.GetById(AppConstants.Hotkeys.ForegroundVolumeDownHotkeyId)),
            CreateValidatedHotkeyEntry(HotkeyDescriptors.GetById(AppConstants.Hotkeys.ForegroundMuteHotkeyId)),
            CreateValidatedHotkeyEntry(HotkeyDescriptors.GetById(AppConstants.Hotkeys.PushToTalkHotkeyId)),
            CreateValidatedHotkeyEntry(HotkeyDescriptors.GetById(AppConstants.Hotkeys.HoldToMuteHotkeyId)),
            CreateValidatedHotkeyEntry(HotkeyDescriptors.GetById(AppConstants.Hotkeys.InputVolumeDownHotkeyId)),
            CreateCustomEntry(
                "output-volume-step-percent",
                settings => settings.Hotkeys.Volume.OutputVolumeStepPercent.ToString("0.#", CultureInfo.InvariantCulture),
                (settings, rawValue) =>
                {
                    if (!VolumePercent.TryParseStep(rawValue, out decimal parsed))
                    {
                        return ConfigSetResult.FromFailure(VolumePercent.StepGuidance);
                    }

                    settings.Hotkeys.Volume.OutputVolumeStepPercent = parsed;
                    return ConfigSetResult.FromSuccess();
                }),
            CreateCustomEntry(
                "input-volume-step-percent",
                settings => settings.Hotkeys.Volume.InputVolumeStepPercent.ToString("0.#", CultureInfo.InvariantCulture),
                (settings, rawValue) =>
                {
                    if (!VolumePercent.TryParseStep(rawValue, out decimal parsed))
                    {
                        return ConfigSetResult.FromFailure(VolumePercent.StepGuidance);
                    }

                    settings.Hotkeys.Volume.InputVolumeStepPercent = parsed;
                    return ConfigSetResult.FromSuccess();
                }),
            CreateCustomEntry(
                "foreground-volume-step-percent",
                settings => settings.Hotkeys.Volume.ForegroundVolumeStepPercent.ToString("0.#", CultureInfo.InvariantCulture),
                (settings, rawValue) =>
                {
                    if (!VolumePercent.TryParseStep(rawValue, out decimal parsed))
                    {
                        return ConfigSetResult.FromFailure(VolumePercent.StepGuidance);
                    }

                    settings.Hotkeys.Volume.ForegroundVolumeStepPercent = parsed;
                    return ConfigSetResult.FromSuccess();
                }),
            CreateCustomEntry(
                "midi-included-ports",
                settings => MidiPortFilter.FormatPatternList(settings.Midi?.IncludedPorts),
                (settings, rawValue) =>
                {
                    settings.Midi ??= new MidiSettings();
                    settings.Midi.IncludedPorts = MidiPortFilter.ParsePatternList(rawValue);
                    return ConfigSetResult.FromSuccess();
                },
                CliKeyMetadataFactory.Create("midi-included-ports", "string", "comma-separated port substrings or empty", "persisted", defaultValue: string.Empty)),
            CreateCustomEntry(
                "midi-excluded-ports",
                settings => MidiPortFilter.FormatPatternList(settings.Midi?.ExcludedPorts),
                (settings, rawValue) =>
                {
                    settings.Midi ??= new MidiSettings();
                    settings.Midi.ExcludedPorts = MidiPortFilter.ParsePatternList(rawValue);
                    return ConfigSetResult.FromSuccess();
                },
                CliKeyMetadataFactory.Create("midi-excluded-ports", "string", "comma-separated port substrings or empty", "persisted", defaultValue: string.Empty)),
            CreateCustomEntry(
                "midi-volume-controls",
                settings => JsonSerializer.Serialize(
                    settings.Midi.VolumeControls ?? [],
                    CompactMidiControlsJsonContext.ListMidiVolumeMapping),
                (settings, rawValue) =>
                {
                    if (!TryParseMidiVolumeControls(rawValue, out List<MidiVolumeMapping> parsed, out string? error))
                    {
                        return ConfigSetResult.FromFailure(error);
                    }

                    settings.Midi.VolumeControls = parsed;
                    return ConfigSetResult.FromSuccess();
                },
                CliKeyMetadataFactory.Create("midi-volume-controls", "json", "JSON array of MidiVolumeMapping objects (or [])", "persisted", defaultValue: "[]")),
            CreateTrimmedStringEntry(
                "listen-monitor-output-device-id",
                settings => settings.Hotkeys.Listen.MonitorOutputDeviceId,
                (settings, parsed) =>
                {
                    if (!string.Equals(settings.Hotkeys.Listen.MonitorOutputDeviceId, parsed, StringComparison.OrdinalIgnoreCase))
                        settings.Hotkeys.Listen.MonitorOutputDeviceStableId = null;
                    settings.Hotkeys.Listen.MonitorOutputDeviceId = parsed;
                }),
            CreateCustomEntry(
                "listen-monitor-output-device-stable-id",
                settings => settings.Hotkeys.Listen.MonitorOutputDeviceStableId ?? string.Empty,
                (settings, rawValue) =>
                {
                    settings.Hotkeys.Listen.MonitorOutputDeviceStableId = rawValue.Length == 0 ? null : rawValue;
                    return ConfigSetResult.FromSuccess();
                }),
            CreateTrimmedStringEntry(
                "listen-monitor-output-device-name",
                settings => settings.Hotkeys.Listen.MonitorOutputDeviceName,
                (settings, parsed) => settings.Hotkeys.Listen.MonitorOutputDeviceName = parsed),
            CreateBoolEntry(
                "bluetooth-reconnect-enabled",
                settings => settings.DeviceSwitching.BluetoothReconnectEnabled,
                (settings, parsed) => settings.DeviceSwitching.BluetoothReconnectEnabled = parsed),
            CreateBoolEntry(
                "fallback-output",
                settings => settings.DeviceSwitching.Fallback.Output,
                (settings, parsed) => settings.DeviceSwitching.Fallback.Output = parsed),
            CreateBoolEntry(
                "fallback-input",
                settings => settings.DeviceSwitching.Fallback.Input,
                (settings, parsed) => settings.DeviceSwitching.Fallback.Input = parsed),
            CreateBoolEntry(
                "fallback-communications",
                settings => settings.DeviceSwitching.Fallback.IncludeCommunications,
                (settings, parsed) => settings.DeviceSwitching.Fallback.IncludeCommunications = parsed),
            CreateBoolEntry(
                "fallback-return",
                settings => settings.DeviceSwitching.Fallback.ReturnOnReconnect,
                (settings, parsed) => settings.DeviceSwitching.Fallback.ReturnOnReconnect = parsed),
            CreateBoolEntry(
                "fallback-skip-recording",
                settings => settings.DeviceSwitching.Fallback.SkipWhileRecording,
                (settings, parsed) => settings.DeviceSwitching.Fallback.SkipWhileRecording = parsed),
            CreateIntRangeEntry(
                "auto-save-debounce-ms",
                settings => (settings.AdvancedTuning ??= new()).AutoSaveDebounceMs,
                (settings, parsed) => (settings.AdvancedTuning ??= new()).AutoSaveDebounceMs = parsed,
                AppConstants.Limits.AutoSaveDebounceMinMs,
                AppConstants.Limits.AutoSaveDebounceMaxMs,
                "Invalid auto-save debounce. Use a whole number between 100 and 10000."),
            CreateIntRangeEntry(
                "output-switch-debounce-ms",
                settings => (settings.AdvancedTuning ??= new()).OutputSwitchDebounceMs,
                (settings, parsed) => (settings.AdvancedTuning ??= new()).OutputSwitchDebounceMs = parsed,
                AppConstants.Limits.SwitchDebounceMinMs,
                AppConstants.Limits.SwitchDebounceMaxMs,
                "Invalid output switch debounce. Use a whole number between 25 and 2000."),
            CreateIntRangeEntry(
                "input-switch-debounce-ms",
                settings => (settings.AdvancedTuning ??= new()).InputSwitchDebounceMs,
                (settings, parsed) => (settings.AdvancedTuning ??= new()).InputSwitchDebounceMs = parsed,
                AppConstants.Limits.SwitchDebounceMinMs,
                AppConstants.Limits.SwitchDebounceMaxMs,
                "Invalid input switch debounce. Use a whole number between 25 and 2000."),
            CreateIntRangeEntry(
                "process-monitor-fallback-interval-ms",
                settings => (settings.AdvancedTuning ??= new()).ProcessMonitorFallbackIntervalMs,
                (settings, parsed) => (settings.AdvancedTuning ??= new()).ProcessMonitorFallbackIntervalMs = parsed,
                AppConstants.Limits.ProcessMonitorFallbackIntervalMinMs,
                AppConstants.Limits.ProcessMonitorFallbackIntervalMaxMs,
                "Invalid process monitor fallback interval. Use a whole number between 500 and 10000."),
            CreateIntRangeEntry(
                "bluetooth-reconnect-max-attempts",
                settings => GetBluetoothReconnectAdvancedTuning(settings).MaxAttempts,
                (settings, parsed) => GetBluetoothReconnectAdvancedTuning(settings).MaxAttempts = parsed,
                AppConstants.Limits.BluetoothReconnectMinAttempts,
                AppConstants.Limits.BluetoothReconnectMaxAttempts,
                "Invalid Bluetooth reconnect max attempts. Use a whole number between 1 and 3."),
            CreateIntRangeEntry(
                "bluetooth-reconnect-attempt-timeout-ms",
                settings => GetBluetoothReconnectAdvancedTuning(settings).AttemptTimeoutMs,
                (settings, parsed) => GetBluetoothReconnectAdvancedTuning(settings).AttemptTimeoutMs = parsed,
                AppConstants.Limits.BluetoothReconnectMinAttemptTimeoutMs,
                AppConstants.Limits.BluetoothReconnectMaxAttemptTimeoutMs,
                "Invalid Bluetooth reconnect attempt timeout. Use a whole number between 250 and 10000."),
            CreateIntRangeEntry(
                "bluetooth-reconnect-cooldown-ms",
                settings => GetBluetoothReconnectAdvancedTuning(settings).CooldownMs,
                (settings, parsed) => GetBluetoothReconnectAdvancedTuning(settings).CooldownMs = parsed,
                AppConstants.Limits.BluetoothReconnectMinCooldownMs,
                AppConstants.Limits.BluetoothReconnectMaxCooldownMs,
                "Invalid Bluetooth reconnect cooldown. Use a whole number between 500 and 30000."),
            CreateIntRangeEntry(
                "bluetooth-reconnect-success-stabilize-window-ms",
                settings => GetBluetoothReconnectAdvancedTuning(settings).SuccessStabilizeWindowMs,
                (settings, parsed) => GetBluetoothReconnectAdvancedTuning(settings).SuccessStabilizeWindowMs = parsed,
                AppConstants.Limits.BluetoothReconnectSuccessStabilizeWindowMinMs,
                AppConstants.Limits.BluetoothReconnectSuccessStabilizeWindowMaxMs,
                "Invalid Bluetooth endpoint wait window. Use a whole number between 1000 and 120000."),
            CreateBoolEntry(
                "bluetooth-reconnect-only-likely",
                settings => GetBluetoothReconnectAdvancedTuning(settings).OnlyLikelyBluetoothEndpoints,
                (settings, parsed) => GetBluetoothReconnectAdvancedTuning(settings).OnlyLikelyBluetoothEndpoints = parsed),
            CreateIntRangeEntry(
                "bluetooth-reconnect-cached-endpoint-probe-attempts",
                settings => GetBluetoothReconnectAdvancedTuning(settings).CachedEndpointVisibilityProbeAttempts,
                (settings, parsed) => GetBluetoothReconnectAdvancedTuning(settings).CachedEndpointVisibilityProbeAttempts = parsed,
                AppConstants.Limits.BluetoothReconnectCachedEndpointProbeMinAttempts,
                AppConstants.Limits.BluetoothReconnectCachedEndpointProbeMaxAttempts,
                "Invalid Bluetooth reconnect cached-endpoint probe attempts. Use a whole number between 1 and 10."),
            CreateIntRangeEntry(
                "bluetooth-reconnect-cached-endpoint-probe-delay-ms",
                settings => GetBluetoothReconnectAdvancedTuning(settings).CachedEndpointVisibilityProbeDelayMs,
                (settings, parsed) => GetBluetoothReconnectAdvancedTuning(settings).CachedEndpointVisibilityProbeDelayMs = parsed,
                AppConstants.Limits.BluetoothReconnectCachedEndpointProbeMinDelayMs,
                AppConstants.Limits.BluetoothReconnectCachedEndpointProbeMaxDelayMs,
                "Invalid Bluetooth reconnect cached-endpoint probe delay. Use a whole number between 25 and 1000."),
            CreateIntRangeEntry(
                "steam-big-picture-monitor-debounce-ms",
                settings => GetSteamBigPictureAdvancedTuning(settings).MonitorDebounceMs,
                (settings, parsed) => GetSteamBigPictureAdvancedTuning(settings).MonitorDebounceMs = parsed,
                AppConstants.Limits.SteamBigPictureMonitorDebounceMinMs,
                AppConstants.Limits.SteamBigPictureMonitorDebounceMaxMs,
                "Invalid Steam Big Picture monitor debounce. Use a whole number between 25 and 2000."),
            CreateIntRangeEntry(
                "steam-big-picture-confirmation-delay-ms",
                settings => GetSteamBigPictureAdvancedTuning(settings).ConfirmationDelayMs,
                (settings, parsed) => GetSteamBigPictureAdvancedTuning(settings).ConfirmationDelayMs = parsed,
                AppConstants.Limits.SteamBigPictureConfirmationDelayMinMs,
                AppConstants.Limits.SteamBigPictureConfirmationDelayMaxMs,
                "Invalid Steam Big Picture confirmation delay. Use a whole number between 50 and 5000."),
            CreateCustomEntry(
                "generate-device-reference-file",
                settings => settings.Diagnostics.DeviceReferenceFileMode switch
                {
                    DeviceReferenceFileMode.Off => "false",
                    DeviceReferenceFileMode.Plaintext => "true",
                    DeviceReferenceFileMode.Hashed => "hashed",
                    _ => "false",
                },
                (settings, rawValue) =>
                {
                    if (!TryParseDeviceReferenceFileMode(rawValue, out DeviceReferenceFileMode parsed))
                    {
                        return ConfigSetResult.FromFailure("Invalid value. Use: true|false|hashed.");
                    }

                    settings.Diagnostics.DeviceReferenceFileMode = parsed;
                    return ConfigSetResult.FromSuccess();
                }),
            CreateCustomEntry(
                "schedule-timezone",
                settings => string.IsNullOrWhiteSpace(settings.Routines.DefaultTimeZoneId) ? "auto" : settings.Routines.DefaultTimeZoneId,
                (settings, rawValue) =>
                {
                    string normalized = rawValue.Trim();
                    if (string.IsNullOrWhiteSpace(normalized) || normalized.Equals("auto", StringComparison.OrdinalIgnoreCase))
                    {
                        settings.Routines.DefaultTimeZoneId = string.Empty;
                        return ConfigSetResult.FromSuccess();
                    }

                    try
                    {
                        TimeZoneInfo.FindSystemTimeZoneById(normalized);
                    }
                    catch
                    {
                        return ConfigSetResult.FromFailure($"Invalid time zone '{normalized}'. Use 'auto' (follow Windows time zone) or a valid Windows time zone ID (e.g., 'Pacific Standard Time', 'UTC').");
                    }

                    settings.Routines.DefaultTimeZoneId = normalized;
                    return ConfigSetResult.FromSuccess();
                }),
        ];
        private static readonly string[] KnownKeys = [.. Entries.Select(static entry => entry.Key)];
        private static readonly Dictionary<string, ConfigEntry> EntriesByKey = Entries.ToDictionary(
            static entry => entry.Key,
            StringComparer.OrdinalIgnoreCase);

        public static IReadOnlyList<string> GetKnownKeys()
        {
            return KnownKeys;
        }

        internal static bool HasKey(string key) => EntriesByKey.ContainsKey(key);

        public static IReadOnlyList<CliKeyMetadata> GetKeyMetadata()
        {
            var defaultSettings = new Settings();
            return [.. Entries.Select(entry => entry.Metadata with
            {
                DefaultValue = entry.GetValue(defaultSettings),
            })];
        }

        public static bool TryGet(Settings settings, string key, out string value, out string? error)
        {
            value = string.Empty;
            error = null;

            if (!TryGetEntry(key, out ConfigEntry? entry) || entry is null)
            {
                error = CliSuggestionHelper.BuildUnknownKeyError("config", key ?? string.Empty, KnownKeys);
                return false;
            }

            ConfigEntry resolvedEntry = entry;
            value = resolvedEntry.GetValue(settings);
            return true;
        }

        public static bool TrySet(Settings settings, string key, string value, out string? error)
        {
            if (!TryGetEntry(key, out ConfigEntry? entry) || entry is null)
            {
                error = CliSuggestionHelper.BuildUnknownKeyError("config", key ?? string.Empty, KnownKeys);
                return false;
            }

            if (AppDataPaths.IsPackagedDeployment() && entry.Key is "check-for-updates" or "use-scheduled-startup"
                && CliValueParser.TryParseBool(value, out bool enable) && enable)
            {
                error = entry.Key == "check-for-updates"
                    ? "Windows manages updates for this package."
                    : "Scheduled startup is unavailable for this package.";
                return false;
            }
            ConfigSetResult result = entry.TrySetValue(settings, value);
            error = result.Error;
            return result.Success;
        }

        private static bool TryGetEntry(string? key, out ConfigEntry? entry)
        {
            return EntriesByKey.TryGetValue(NormalizeKey(key), out entry);
        }

        private static ConfigEntry CreateTrimmedStringEntry(
            string key,
            Func<Settings, string> getter,
            Action<Settings, string> setter)
        {
            return CreateCustomEntry(
                key,
                getter,
                (settings, rawValue) =>
                {
                    setter(settings, rawValue.Trim());
                    return ConfigSetResult.FromSuccess();
                });
        }

        private static ConfigEntry CreateValidatedHotkeyEntry(HotkeyDescriptor descriptor)
        {
            string displayName = descriptor.ValidationDisplayName.ToLowerInvariant();
            return CreateCustomEntry(
                descriptor.CliKey,
                settings => descriptor.GetRawValue(settings)
                    ?? (descriptor.Id == AppConstants.Hotkeys.ToggleAppVisibilityHotkeyId
                        ? AppConstants.Hotkeys.DefaultToggleAppVisibility
                        : string.Empty),
                (settings, rawValue) =>
                {
                    string trimmed = rawValue.Trim();
                    HotkeyValidationResult validation = SettingsValidationService.ValidateHotkey(trimmed);
                    if (!validation.IsValid)
                    {
                        return validation.IsReserved
                            ? ConfigSetResult.FromFailure($"{displayName} uses reserved Windows shortcut '{validation.ReservedShortcutName}'.")
                            : ConfigSetResult.FromFailure($"Invalid {displayName}. Use a valid combination such as Ctrl+Alt+H, Gamepad:Back+RB, or Midi:Ch1:Note36, or clear it with an empty value.");
                    }

                    var parsed = trimmed.Length > 0 ? HotkeySyntax.Parse(trimmed) : null;
                    if (descriptor.RequiresHeldInput && trimmed.Length > 0)
                    {
                        if (!parsed.HasValue || !HotkeySyntax.IsHoldable(parsed.Value.MainInput))
                            return ConfigSetResult.FromFailure("Choose a keyboard key, mouse button, controller button, or MIDI trigger that can be held; wheel input, Pause, and Print Screen are not supported for microphone holds.");
                    }
                    string valueToStore = parsed is { MainInput.Kind: HotkeyMainInputKind.Gamepad or HotkeyMainInputKind.Midi }
                        ? parsed.Value.MainInput.SerializationToken
                        : trimmed;
                    descriptor.SetValue(settings, valueToStore);
                    return ConfigSetResult.FromSuccess();
                });
        }

        private static ConfigEntry CreateBoolEntry(
            string key,
            Func<Settings, bool> getter,
            Action<Settings, bool> setter)
        {
            return CreateCustomEntry(
                key,
                settings => getter(settings) ? "true" : "false",
                (settings, rawValue) =>
                {
                    if (!CliValueParser.TryParseBool(rawValue, out bool parsed))
                    {
                        return ConfigSetResult.FromFailure("Invalid boolean value. Use true/false.");
                    }

                    setter(settings, parsed);
                    return ConfigSetResult.FromSuccess();
                },
                CliKeyMetadataFactory.Create(key, "boolean", null, "persisted"));
        }

        private static ConfigEntry CreateDoubleRangeEntry(
            string key,
            Func<Settings, double> getter,
            Action<Settings, double> setter,
            double minValue,
            double maxValue,
            string parseError,
            string rangeError)
        {
            return CreateCustomEntry(
                key,
                settings => getter(settings).ToString("0.###", CultureInfo.InvariantCulture),
                (settings, rawValue) =>
                {
                    if (!double.TryParse(rawValue.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
                    {
                        return ConfigSetResult.FromFailure(parseError);
                    }

                    if (!double.IsFinite(parsed) || parsed < minValue || parsed > maxValue)
                    {
                        return ConfigSetResult.FromFailure(rangeError);
                    }

                    setter(settings, parsed);
                    return ConfigSetResult.FromSuccess();
                },
                CliKeyMetadataFactory.Create(
                    key,
                    "number",
                    $"{minValue.ToString(CultureInfo.InvariantCulture)}..{maxValue.ToString(CultureInfo.InvariantCulture)}",
                    "persisted"));
        }

        private static ConfigEntry CreateEnumEntry<TEnum>(
            string key,
            Func<Settings, TEnum> getter,
            Action<Settings, TEnum> setter,
            string invalidValueError)
            where TEnum : struct, Enum
        {
            return CreateCustomEntry(
                key,
                settings => getter(settings).ToString(),
                (settings, rawValue) =>
                {
                    if (!TryParseDefinedEnumName(rawValue, out TEnum parsed))
                    {
                        return ConfigSetResult.FromFailure(invalidValueError);
                    }

                    setter(settings, parsed);
                    return ConfigSetResult.FromSuccess();
                },
                CliKeyMetadataFactory.Create(key, "string", string.Join("|", Enum.GetNames<TEnum>()), "persisted"));
        }

        private static ConfigEntry CreateEnumStringEntry<TEnum>(
            string key,
            Func<Settings, string> getter,
            Action<Settings, TEnum> setter,
            string invalidValueError)
            where TEnum : struct, Enum
        {
            return CreateCustomEntry(
                key,
                getter,
                (settings, rawValue) =>
                {
                    if (!TryParseDefinedEnumName(rawValue, out TEnum parsed))
                    {
                        return ConfigSetResult.FromFailure(invalidValueError);
                    }

                    setter(settings, parsed);
                    return ConfigSetResult.FromSuccess();
                },
                CliKeyMetadataFactory.Create(key, "string", string.Join("|", Enum.GetNames<TEnum>()), "persisted"));
        }

        private static bool TryParseDefinedEnumName<TEnum>(string rawValue, out TEnum parsed)
            where TEnum : struct, Enum
        {
            parsed = default;
            string trimmed = rawValue.Trim();
            if (trimmed.Length == 0 || trimmed.Contains(',') || char.IsDigit(trimmed[0]) || trimmed[0] is '+' or '-')
            {
                return false;
            }

            return Enum.TryParse(trimmed, ignoreCase: true, out parsed) && Enum.IsDefined(parsed);
        }

        private static ConfigEntry CreateCustomEntry(
            string key,
            Func<Settings, string> getter,
            TrySetConfigValue setter,
            CliKeyMetadata? metadata = null)
        {
            return new ConfigEntry(
                key,
                getter,
                setter,
                metadata ?? CliKeyMetadataFactory.Create(key, "string", null, "persisted"));
        }

        private static ConfigEntry CreateIntRangeEntry(
            string key,
            Func<Settings, int> getter,
            Action<Settings, int> setter,
            int minValue,
            int maxValue,
            string invalidValueError)
        {
            return CreateCustomEntry(
                key,
                settings => getter(settings).ToString(CultureInfo.InvariantCulture),
                (settings, rawValue) =>
                {
                    if (!int.TryParse(rawValue.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
                        || parsed < minValue
                        || parsed > maxValue)
                    {
                        return ConfigSetResult.FromFailure(invalidValueError);
                    }

                    setter(settings, parsed);
                    return ConfigSetResult.FromSuccess();
                },
                CliKeyMetadataFactory.Create(key, "integer", $"{minValue}..{maxValue}", "persisted"));
        }

        private static bool TryParseDeviceReferenceFileMode(string value, out DeviceReferenceFileMode mode)
        {
            mode = DeviceReferenceFileMode.Off;
            string normalized = value.Trim();

            if (string.Equals(normalized, "hashed", StringComparison.OrdinalIgnoreCase))
            {
                mode = DeviceReferenceFileMode.Hashed;
                return true;
            }

            if (!CliValueParser.TryParseBool(normalized, out bool enabled))
            {
                return false;
            }

            mode = enabled
                ? DeviceReferenceFileMode.Plaintext
                : DeviceReferenceFileMode.Off;
            return true;
        }

        private static bool TryParseSwitchRoles(string value, out List<string> roles, out string? error)
        {
            error = null;

            string normalized = value.Trim();
            if (string.IsNullOrWhiteSpace(normalized) || string.Equals(normalized, "all", StringComparison.OrdinalIgnoreCase))
            {
                roles = [.. SupportedSwitchRoles];
                return true;
            }

            string[] rawTokens = normalized.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (rawTokens.Length == 0)
            {
                roles = [.. SupportedSwitchRoles];
                return true;
            }

            var requested = new HashSet<string>(rawTokens, StringComparer.OrdinalIgnoreCase);
            foreach (string token in requested)
            {
                if (!SupportedSwitchRoles.Contains(token, StringComparer.OrdinalIgnoreCase))
                {
                    roles = [];
                    error = "Invalid switch roles value. Use a comma-separated subset of Multimedia,Communications,Console or 'all'.";
                    return false;
                }
            }

            roles = NormalizeRoles(requested);
            return true;
        }

        private static List<string> NormalizeRoles(IEnumerable<string>? roles)
        {
            var requested = roles == null
                ? [with(StringComparer.OrdinalIgnoreCase)]
                : new HashSet<string>(roles.Where(role => !string.IsNullOrWhiteSpace(role)), StringComparer.OrdinalIgnoreCase);

            var normalized = new List<string>(SupportedSwitchRoles.Length);
            foreach (string role in SupportedSwitchRoles)
            {
                if (requested.Contains(role))
                {
                    normalized.Add(role);
                }
            }

            return normalized.Count > 0 ? normalized : [.. SupportedSwitchRoles];
        }

        private static BluetoothReconnectAdvancedTuningSettings GetBluetoothReconnectAdvancedTuning(Settings settings)
        {
            settings.AdvancedTuning ??= new AdvancedTuningSettings();
            settings.AdvancedTuning.BluetoothReconnect ??= new BluetoothReconnectAdvancedTuningSettings();
            return settings.AdvancedTuning.BluetoothReconnect;
        }

        private static SteamBigPictureAdvancedTuningSettings GetSteamBigPictureAdvancedTuning(Settings settings)
        {
            settings.AdvancedTuning ??= new AdvancedTuningSettings();
            settings.AdvancedTuning.SteamBigPicture ??= new SteamBigPictureAdvancedTuningSettings();
            return settings.AdvancedTuning.SteamBigPicture;
        }

        private static string NormalizeKey(string? key)
        {
            return (key ?? string.Empty).Trim().ToLowerInvariant();
        }

        private static bool TryParseMidiVolumeControls(
            string rawValue,
            out List<MidiVolumeMapping> mappings,
            out string? error)
        {
            mappings = [];
            error = null;

            string trimmed = rawValue.Trim();
            if (trimmed.Length == 0)
            {
                return true;
            }

            if (!trimmed.StartsWith('['))
            {
                error = "Invalid MIDI volume controls value. Use a JSON array of mapping objects (for example [{\"Control\":\"Midi:Ch1:CC7\",\"TargetKind\":\"MainOutput\"}]) or [] to clear.";
                return false;
            }

            List<MidiVolumeMapping>? deserialized;
            try
            {
                deserialized = JsonSerializer.Deserialize(trimmed, StrictMidiControlsJsonContext.ListMidiVolumeMapping);
            }
            catch (JsonException ex)
            {
                error = $"Invalid MIDI volume controls JSON: {ex.Message}";
                return false;
            }

            if (deserialized == null)
            {
                error = "Invalid MIDI volume controls value. Use a JSON array of mapping objects or [] to clear.";
                return false;
            }

            if (deserialized.Count > MaxMidiVolumeControls)
            {
                error = $"MIDI volume controls supports at most {MaxMidiVolumeControls} mappings.";
                return false;
            }

            HashSet<string> seenIds = [with(StringComparer.OrdinalIgnoreCase)];
            for (int i = 0; i < deserialized.Count; i++)
            {
                MidiVolumeMapping? entry = deserialized[i];
                if (entry == null)
                {
                    error = $"MIDI volume control #{i + 1} cannot be null.";
                    return false;
                }

                if (!Enum.IsDefined(entry.TargetKind))
                {
                    error = $"MIDI volume control #{i + 1} has an invalid TargetKind. Use: MainOutput|MainInput|ForegroundApp|Application|ApplicationGroup|MixBalance.";
                    return false;
                }

                if (!Enum.IsDefined(entry.Mode))
                {
                    error = $"MIDI volume control #{i + 1} has an invalid Mode. Use: Absolute|RelativeTwosComplement|RelativeBinaryOffset|RelativeSignBit.";
                    return false;
                }

                if (!float.IsFinite(entry.MinPercent) || entry.MinPercent is < 0f or > 100f)
                {
                    error = $"MIDI volume control #{i + 1} has an invalid MinPercent. Use a number between 0 and 100.";
                    return false;
                }

                if (!float.IsFinite(entry.MaxPercent) || entry.MaxPercent is < 0f or > 100f)
                {
                    error = $"MIDI volume control #{i + 1} has an invalid MaxPercent. Use a number between 0 and 100.";
                    return false;
                }

                if (!entry.ValidFeedback() || mappings.Any(entry.ConflictsWithFeedback))
                {
                    error = $"Invalid MIDI feedback or pickup configuration for control #{i + 1}.";
                    return false;
                }

                if (!float.IsFinite(entry.RelativeStepPercent) || entry.RelativeStepPercent is < 0.5f or > 25f)
                {
                    error = $"MIDI volume control #{i + 1} has an invalid RelativeStepPercent. Use a number between 0.5 and 25.";
                    return false;
                }

                MidiVolumeMapping normalized = entry.Clone();
                string id = string.IsNullOrWhiteSpace(normalized.Id)
                    ? Guid.NewGuid().ToString("N")
                    : normalized.Id.Trim();
                while (!seenIds.Add(id))
                {
                    id = Guid.NewGuid().ToString("N");
                }

                normalized.Id = id;
                normalized.Name = normalized.Name?.Trim() ?? string.Empty;
                normalized.TargetAppName = MidiVolumeControlService.NormalizeTarget(normalized.TargetKind, normalized.TargetAppName);
                normalized.Control = MidiContinuousControlSyntax.TryNormalize(normalized.Control, out string canonicalControl)
                    ? canonicalControl
                    : normalized.Control?.Trim() ?? string.Empty;
                mappings.Add(normalized);
            }

            return true;
        }

        private delegate ConfigSetResult TrySetConfigValue(Settings settings, string value);

        private readonly record struct ConfigSetResult(bool Success, string? Error)
        {
            public static ConfigSetResult FromSuccess()
            {
                return new(true, null);
            }

            public static ConfigSetResult FromFailure(string? error)
            {
                return new(false, error);
            }
        }

        private sealed record ConfigEntry(
            string Key,
            Func<Settings, string> GetValue,
            TrySetConfigValue TrySetValue,
            CliKeyMetadata Metadata);
    }
}
