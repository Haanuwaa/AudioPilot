using AudioPilot.Constants;
using AudioPilot.Localization;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Routines;

namespace AudioPilot.Services.Configuration
{
    public readonly record struct CycleValidationResult(
        bool IsValid,
        IReadOnlyList<string> DuplicateDeviceNames,
        IReadOnlyList<string> DisconnectedDeviceNames);

    public readonly record struct CycleSwitchPreflightResult(
        bool CanSwitch,
        int ConfiguredCount,
        int ConnectedConfiguredCount,
        bool HasDefaultInputDevice,
        IReadOnlyList<string> Reasons);

    public readonly record struct SettingsDiagnostic(
        string Code,
        string Message,
        string SuggestedAction)
    {
        public bool IsBlocking { get; init; }
        internal LocalizedText? UiMessage { get; init; }
        internal LocalizedText? UiSuggestedAction { get; init; }
    }

    public readonly record struct SettingsDiagnosticsResult(
        IReadOnlyList<SettingsDiagnostic> Warnings)
    {
        public bool HasWarnings => Warnings.Count > 0;
        public bool HasBlockingDiagnostics => Warnings.Any(static warning => warning.IsBlocking);
    }

    internal readonly record struct HotkeyValidationResult(
        bool IsValid,
        bool IsReserved,
        string ReservedShortcutName);

    public static class SettingsValidationService
    {
        public static void EnsureRequiredStructure(Settings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);

            settings.DeviceSwitching ??= new DeviceSwitchingSettings();
            settings.DeviceSwitching.Fallback ??= new DeviceFallbackSettings();
            settings.DeviceSwitching.Output ??= new DeviceSwitchingOutputSettings();
            settings.DeviceSwitching.Input ??= new DeviceSwitchingInputSettings();
            settings.DeviceSwitching.Output.CycleDevices ??= [];
            settings.DeviceSwitching.Input.CycleDevices ??= [];
            settings.Hotkeys ??= new HotkeysSettings();
            settings.Hotkeys.App ??= new HotkeysAppSettings();
            settings.Hotkeys.Media ??= new HotkeysMediaSettings();
            settings.Hotkeys.Mute ??= new HotkeysMuteSettings();
            settings.Hotkeys.Listen ??= new HotkeysListenSettings();
            settings.Hotkeys.Volume ??= new HotkeysVolumeSettings();
            settings.Midi ??= new MidiSettings();
            settings.Midi.VolumeControls ??= [];
            settings.Midi.IncludedPorts ??= [];
            settings.Midi.ExcludedPorts ??= [];
            settings.Routines ??= new RoutinesSettings();
            settings.Routines.Items ??= [];
            settings.Overlay ??= new OverlaySettings();
            settings.App ??= new AppSettings();
            settings.Startup ??= new StartupSettings();
            settings.Updates ??= new UpdateSettings();
            settings.Diagnostics ??= new DiagnosticsSettings();
            settings.AdvancedTuning ??= new AdvancedTuningSettings();
        }

        public static void Normalize(Settings settings)
        {
            EnsureRequiredStructure(settings);
            // A file imported from an MSI may request services that this deployment cannot own.
            if (AppDataPaths.IsPackagedDeployment())
            {
                settings.Startup.UseTaskScheduler = false;
                settings.Updates.CheckAutomatically = false;
            }
            settings.App.Language = Localization.LocalizationService.NormalizeLanguage(settings.App.Language);

            settings.Diagnostics.LogLevel = Logger.ParseLogLevel(settings.Diagnostics.LogLevel).ToString();

            settings.Overlay.DurationSeconds = double.IsFinite(settings.Overlay.DurationSeconds)
                ? Math.Clamp(settings.Overlay.DurationSeconds, 0.5, 10.0)
                : AppConstants.Timing.OverlayAutoHideSeconds;

            settings.DeviceSwitching.Output.CycleDevices = NormalizeCycleDevices(settings.DeviceSwitching.Output.CycleDevices, allowVolumeCap: true);
            settings.DeviceSwitching.Input.CycleDevices = NormalizeCycleDevices(settings.DeviceSwitching.Input.CycleDevices, allowVolumeCap: false);

            settings.DeviceSwitching.Output.SwitchRoles = NormalizeRoleList(
                settings.DeviceSwitching.Output.SwitchRoles,
                ["Multimedia", "Communications", "Console"]);

            settings.DeviceSwitching.Input.SwitchRoles = NormalizeRoleList(
                settings.DeviceSwitching.Input.SwitchRoles,
                ["Multimedia", "Communications", "Console"]);

            settings.Routines.DefaultTimeZoneId = settings.Routines.DefaultTimeZoneId?.Trim() ?? string.Empty;
            settings.Routines.Items = NormalizeRoutines(settings.Routines.Items);
            settings.Hotkeys.Volume.OutputVolumeStepPercent = VolumePercent.NormalizeStep(settings.Hotkeys.Volume.OutputVolumeStepPercent);
            settings.Hotkeys.Volume.InputVolumeStepPercent = VolumePercent.NormalizeStep(settings.Hotkeys.Volume.InputVolumeStepPercent);
            settings.Hotkeys.Volume.ForegroundVolumeStepPercent = VolumePercent.NormalizeStep(settings.Hotkeys.Volume.ForegroundVolumeStepPercent);
            settings.Hotkeys.Volume.SpecificApps = settings.Hotkeys.Volume.SpecificApps is { Count: > 0 } rows
                ? [.. rows.OfType<SpecificAppHotkeys>().Select(static row => row.Normalize())] : null;
            settings.Midi.VolumeControls = NormalizeMidiVolumeMappings(settings.Midi.VolumeControls);
            settings.Midi.IncludedPorts = MidiPortFilter.NormalizePatterns(settings.Midi.IncludedPorts);
            settings.Midi.ExcludedPorts = MidiPortFilter.NormalizePatterns(settings.Midi.ExcludedPorts);
            if (!MediaPlayerPreference.IsValid(settings.Hotkeys.Media.PreferredPlayer))
                settings.Hotkeys.Media.PreferredPlayer = string.Empty;
            settings.Hotkeys.Media.SeekStepSeconds = MediaSeekStep.Normalize(settings.Hotkeys.Media.SeekStepSeconds);
            if (settings.Hotkeys.Media.SeekCycleSteps != MediaSeekStep.DefaultCycle)
            {
                settings.Hotkeys.Media.SeekCycleSteps = MediaSeekStep.TryParseCycle(settings.Hotkeys.Media.SeekCycleSteps, out var cycle)
                    ? MediaSeekStep.FormatCycle(cycle) : MediaSeekStep.DefaultCycle;
            }
            NormalizeAdvancedTuning(settings);
        }

        public static SettingsDiagnosticsResult EvaluateDiagnostics(
            Settings settings,
            IEnumerable<CycleDevice>? activeOutputDevices,
            IEnumerable<CycleDevice>? activeInputDevices,
            bool includeDeviceAvailability = true)
        {
            ArgumentNullException.ThrowIfNull(settings);

            var warnings = new List<SettingsDiagnostic>();

            AddInvalidHotkeyWarnings(settings, warnings);
            AddInvalidMidiVolumeMappingWarnings(settings, warnings);
            if (!MidiIndicator.ValidSet(settings.Midi?.Indicators, settings.Midi?.VolumeControls))
            {
                warnings.Add(new SettingsDiagnostic("invalid-midi-indicators",
                    "Invalid or conflicting MIDI status lights.", "Use a unique output, channel and note for each light, including mute lights.")
                {
                    IsBlocking = true,
                    UiMessage = new("Hardware_Invalid"),
                    UiSuggestedAction = new("Hardware_Unique"),
                });
            }
            AddInvalidVolumeCapWarnings(settings, warnings);
            AddInvalidRoutineTimeZoneWarning(settings, warnings);
            AddInvalidRoutineWarnings(settings, warnings);

            if (!includeDeviceAvailability) return new SettingsDiagnosticsResult(warnings);

            AddDeviceWarning(settings.DeviceSwitching.Output.CycleDevices, activeOutputDevices, output: true);
            AddDeviceWarning(settings.DeviceSwitching.Input.CycleDevices, activeInputDevices, output: false);

            return new SettingsDiagnosticsResult(warnings);

            void AddDeviceWarning(IEnumerable<CycleDevice> configured, IEnumerable<CycleDevice>? active, bool output)
            {
                if (active is null or AudioDeviceInventory { IsComplete: false }) return;
                CycleValidationResult validation = ValidateCycle(configured, active);
                if (validation.DisconnectedDeviceNames.Count > 0)
                    warnings.Add(BuildDisconnectedCycleDiagnostic(output, validation.DisconnectedDeviceNames));
            }
        }

        private static SettingsDiagnostic BuildDisconnectedCycleDiagnostic(bool output, IReadOnlyList<string> disconnectedNames)
        {
            string deviceKind = output ? "Output" : "Input";
            string flow = output ? "output" : "input";
            string names = string.Join(", ", disconnectedNames);
            string label = disconnectedNames.Count == 1 ? "device" : "devices";
            return new($"{flow}-cycle-disconnected-devices", $"{deviceKind} cycle includes disconnected {label}: {names}.",
                BuildDisconnectedCycleSuggestedAction(flow, disconnectedNames.Count))
            {
                UiMessage = new(disconnectedNames.Count == 1 ? "Startup_DisconnectedDevice" : "Startup_DisconnectedDevices",
                    new LocalizedText(output ? "Common_Output" : "Common_Input"), names),
                UiSuggestedAction = new(disconnectedNames.Count == 1 ? "Startup_ReconnectDevice" : "Startup_ReconnectDevices"),
            };
        }

        private static string BuildDisconnectedCycleSuggestedAction(string deviceKind, int disconnectedCount)
        {
            if (disconnectedCount == 1)
            {
                return $"Reconnect that {deviceKind} device to switch to it, or remove it from the {deviceKind} cycle.";
            }

            return $"Reconnect those {deviceKind} devices to switch to them, or remove them from the {deviceKind} cycle.";
        }

        public static CycleValidationResult ValidateCycle(
            IEnumerable<CycleDevice>? configuredCycle,
            IEnumerable<CycleDevice>? activeDevices)
        {
            var configured = NormalizeConfiguredCycle(configuredCycle);
            var normalizedActive = NormalizeConfiguredCycle(activeDevices);
            var activeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int index = 0; index < normalizedActive.Count; index++)
            {
                activeIds.Add(normalizedActive[index].Id);
            }

            var countsById = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var firstNameById = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int index = 0; index < configured.Count; index++)
            {
                CycleDevice device = configured[index];

                if (!countsById.TryGetValue(device.Id, out int count))
                {
                    countsById[device.Id] = 1;
                    firstNameById[device.Id] = device.Name;
                }
                else
                {
                    countsById[device.Id] = count + 1;
                }
            }

            var duplicateNames = new List<string>();
            var seenDuplicateNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in countsById)
            {
                if (entry.Value <= 1)
                {
                    continue;
                }

                string firstName = firstNameById[entry.Key];
                if (!string.IsNullOrWhiteSpace(firstName) && seenDuplicateNames.Add(firstName))
                {
                    duplicateNames.Add(firstName);
                }
            }

            duplicateNames.Sort(StringComparer.OrdinalIgnoreCase);

            var disconnectedNames = new List<string>();
            var seenDisconnectedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int index = 0; index < configured.Count; index++)
            {
                CycleDevice device = configured[index];
                if (activeIds.Contains(device.Id) || string.IsNullOrWhiteSpace(device.Name) || !seenDisconnectedNames.Add(device.Name))
                {
                    continue;
                }

                disconnectedNames.Add(device.Name);
            }

            disconnectedNames.Sort(StringComparer.OrdinalIgnoreCase);

            bool isValid = duplicateNames.Count == 0 && disconnectedNames.Count == 0;
            return new CycleValidationResult(isValid, duplicateNames, disconnectedNames);
        }

        public static CycleSwitchPreflightResult EvaluateCycleSwitchPreflight(
            IEnumerable<CycleDevice>? configuredCycle,
            IEnumerable<CycleDevice>? activeDevices,
            bool hasDefaultInputDevice,
            bool output)
        {
            var configured = NormalizeConfiguredCycle(configuredCycle);
            var normalizedActive = NormalizeConfiguredCycle(activeDevices);
            var activeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int index = 0; index < normalizedActive.Count; index++)
            {
                activeIds.Add(normalizedActive[index].Id);
            }

            int configuredCount = configured.Count;
            var connectedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int index = 0; index < configured.Count; index++)
            {
                CycleDevice device = configured[index];
                if (activeIds.Contains(device.Id))
                {
                    connectedIds.Add(device.Id);
                }
            }

            int connectedCount = connectedIds.Count;

            bool effectiveHasDefaultInput = output || hasDefaultInputDevice;

            var reasons = new List<string>();
            if (configuredCount == 0)
            {
                reasons.Add("no-configured-devices");
            }

            if (configuredCount > 0 && connectedCount == 0)
            {
                reasons.Add("no-connected-configured-devices");
            }

            if (connectedCount == 1)
            {
                reasons.Add("no-alternate-connected-device");
            }

            if (!output && !effectiveHasDefaultInput)
            {
                reasons.Add(AppConstants.Audio.ErrorCodes.CyclePreflight.NoDefaultInputDevice);
            }

            return new CycleSwitchPreflightResult(
                reasons.Count == 0,
                configuredCount,
                connectedCount,
                effectiveHasDefaultInput,
                reasons);
        }

        private static List<CycleDevice> NormalizeConfiguredCycle(IEnumerable<CycleDevice>? devices)
        {
            if (devices == null)
            {
                return [];
            }

            var normalized = new List<CycleDevice>();
            foreach (var device in devices)
            {
                if (device == null || string.IsNullOrWhiteSpace(device.Id))
                {
                    continue;
                }

                normalized.Add(new CycleDevice
                {
                    Id = device.Id,
                    Name = device.Name,
                    StableId = device.StableId,
                    MaxVolumePercent = device.MaxVolumePercent,
                    StereoBalancePercent = device.StereoBalancePercent,
                });
            }

            return normalized;
        }

        private static List<string> NormalizeRoleList(IEnumerable<string>? roles, IReadOnlyList<string> fallback)
        {
            if (roles == null)
            {
                return [.. fallback];
            }

            var normalized = new List<string>();
            foreach (var role in roles)
            {
                if (string.IsNullOrWhiteSpace(role))
                {
                    continue;
                }

                string? canonical = role.Trim().ToLowerInvariant() switch
                {
                    "console" => "Console",
                    "multimedia" => "Multimedia",
                    "communications" => "Communications",
                    _ => null,
                };

                if (canonical != null && !normalized.Contains(canonical, StringComparer.OrdinalIgnoreCase))
                {
                    normalized.Add(canonical);
                }
            }

            return normalized.Count > 0 ? normalized : [.. fallback];
        }

        private static void AddInvalidHotkeyWarnings(Settings settings, List<SettingsDiagnostic> warnings)
        {
            if (settings.Hotkeys.Mute.PushToTalkEnabled && string.IsNullOrWhiteSpace(settings.Hotkeys.Mute.PushToTalk))
            {
                warnings.Add(new SettingsDiagnostic("invalid-hotkey-push-to-talk-hotkey", "Push-to-talk requires a hotkey before it can be enabled.", "Assign a push-to-talk hotkey or disable the mode.")
                {
                    IsBlocking = true,
                    UiMessage = new("Validation_TalkShortcutRequired"),
                    UiSuggestedAction = new("Validation_TalkShortcutGuidance"),
                });
            }

            if (settings.Hotkeys.Volume.MixBalance is { } pair && !pair.TryResolve(settings.Hotkeys.Volume.SpecificApps, out _, out _))
                warnings.Add(new SettingsDiagnostic("invalid-mix-balance", "Invalid mix balance targets.", "Select two distinct playback targets.")
                {
                    IsBlocking = true,
                    UiMessage = new("Mix_Invalid"),
                });

            if (settings.Hotkeys.Volume.SpecificApps is { Count: > 0 } rows)
            {
                HashSet<string> targets = [with(StringComparer.OrdinalIgnoreCase)];
                HashSet<string> groupIds = [with(StringComparer.Ordinal)];
                if (rows.Count > SpecificAppBinding.MaxApps || rows.Any(row => row == null ||
                    !row.HasValidTarget() || !targets.Add(row.Normalize().Target) || row.GroupId != null && !groupIds.Add(row.GroupId)))
                {
                    warnings.Add(new SettingsDiagnostic("invalid-specific-app", "Invalid or duplicate app shortcut target.", "Select distinct applications.")
                    {
                        IsBlocking = true,
                        UiMessage = new("Validation_SpecificApps", SpecificAppBinding.MaxApps),
                    });
                }
            }
            if (settings.Hotkeys.Volume.MixBalance != null || settings.Hotkeys.Volume.SpecificApps != null)
            {
                foreach (var binding in SpecificAppBinding.Enumerate(settings))
                {
                    var label = new LocalizedText(binding.IsBalance ? "Balance_Title" : "Ui_SpecificApps");
                    var validation = ValidateHotkey(binding.Hotkey);
                    if (validation.IsValid) continue;
                    warnings.Add(new SettingsDiagnostic("invalid-specific-app-shortcut", $"Invalid shortcut for {binding.Label}.", "Choose another shortcut.")
                    {
                        IsBlocking = true,
                        UiMessage = validation.IsReserved
                            ? new("Validation_ReservedShortcut", label, binding.Hotkey, validation.ReservedShortcutName)
                            : new("Validation_ValueInvalid", label, binding.Hotkey),
                    });
                }
            }

            foreach (HotkeyDescriptor descriptor in HotkeyDescriptors.All)
            {
                string value = descriptor.GetValueForValidation(settings);
                if (string.IsNullOrWhiteSpace(value))
                {
                    continue;
                }

                HotkeyValidationResult validation = ValidateHotkey(value);
                if (validation.IsValid)
                {
                    if (descriptor.RequiresHeldInput)
                    {
                        var parsed = HotkeySyntax.Parse(value);
                        if (parsed.HasValue && !HotkeySyntax.IsHoldable(parsed.Value.MainInput))
                        {
                            warnings.Add(new SettingsDiagnostic($"invalid-hotkey-{descriptor.CliKey}", $"{descriptor.ValidationDisplayName} requires a key or button that can be held.", "Choose a keyboard key, mouse button, controller button, or MIDI trigger other than Pause or Print Screen; wheel input cannot be held.")
                            {
                                IsBlocking = true,
                                UiMessage = new("Validation_HoldShortcutRequired", new LocalizedText(descriptor.ValidationUiKey)),
                                UiSuggestedAction = new("Validation_HoldShortcutGuidance"),
                            });
                        }
                    }
                    continue;
                }

                if (validation.IsReserved)
                {
                    warnings.Add(new SettingsDiagnostic(
                        Code: $"reserved-hotkey-{descriptor.CliKey}",
                        Message: $"{descriptor.ValidationDisplayName} value '{value}' uses reserved Windows shortcut '{validation.ReservedShortcutName}'.",
                        SuggestedAction: "Choose a different hotkey that is not reserved by Windows or the shell.")
                    {
                        IsBlocking = true,
                        UiMessage = new("Validation_ReservedShortcut", new LocalizedText(descriptor.ValidationUiKey), value, validation.ReservedShortcutName),
                        UiSuggestedAction = new("Validation_ReservedShortcutGuidance"),
                    });
                    continue;
                }

                warnings.Add(new SettingsDiagnostic(
                    Code: $"invalid-hotkey-{descriptor.CliKey}",
                    Message: $"{descriptor.ValidationDisplayName} value '{value}' is invalid.",
                    SuggestedAction: $"Set a valid combination (example: Ctrl+Alt+H) or clear it with config set {descriptor.CliKey} \"\".")
                {
                    IsBlocking = true,
                    UiMessage = new("Validation_ValueInvalid", new LocalizedText(descriptor.ValidationUiKey), value),
                    UiSuggestedAction = new("Validation_ShortcutGuidance", descriptor.CliKey),
                });
            }

            AddInvalidVolumeStepWarnings(settings, warnings);
            if (settings.Hotkeys.Media.SeekCycleSteps != MediaSeekStep.DefaultCycle &&
                !MediaSeekStep.TryParseCycle(settings.Hotkeys.Media.SeekCycleSteps, out _))
            {
                warnings.Add(new SettingsDiagnostic("invalid-media-seek-cycle-steps", "Invalid seek steps.", MediaSeekStep.CycleHelp)
                {
                    UiMessage = new("Validation_SeekCycleSteps"),
                    UiSuggestedAction = new("Message_SeekCycleHelp"),
                });
            }
            if (!MediaSeekStep.IsValid(settings.Hotkeys.Media.SeekStepSeconds))
            {
                warnings.Add(new SettingsDiagnostic("invalid-media-seek-step-seconds", "Media seek step is invalid.", MediaSeekStep.InputHelp)
                {
                    UiMessage = new("Validation_SeekStepInvalid"),
                    UiSuggestedAction = new("Validation_SeekStep"),
                });
            }
        }

        private static void AddInvalidRoutineTimeZoneWarning(Settings settings, List<SettingsDiagnostic> warnings)
        {
            string tz = settings.Routines?.DefaultTimeZoneId?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(tz))
            {
                return;
            }

            try
            {
                _ = TimeZoneInfo.FindSystemTimeZoneById(tz);
            }
            catch (Exception ex) when (ex is ArgumentException or TimeZoneNotFoundException or InvalidTimeZoneException)
            {
                warnings.Add(new SettingsDiagnostic(
                    Code: "invalid-routine-default-timezone",
                    Message: $"Routines default time zone '{tz}' is not a valid Windows time zone ID.",
                    SuggestedAction: "Use a valid Windows time zone ID (for example 'Pacific Standard Time' or 'UTC').")
                {
                    IsBlocking = true,
                    UiMessage = new("Validation_RoutineTimeZoneInvalid", tz),
                    UiSuggestedAction = new("Validation_RoutineTimeZoneGuidance"),
                });
            }
        }

        private static void AddInvalidVolumeStepWarnings(Settings settings, List<SettingsDiagnostic> warnings)
        {
            AddInvalidVolumeStepWarning(
                settings.Hotkeys.Volume.OutputVolumeStepPercent,
                "output-volume-step-percent",
                "Output volume step",
                warnings);

            AddInvalidVolumeStepWarning(
                settings.Hotkeys.Volume.InputVolumeStepPercent,
                "input-volume-step-percent",
                "Input volume step",
                warnings);
            AddInvalidVolumeStepWarning(settings.Hotkeys.Volume.ForegroundVolumeStepPercent, "foreground-volume-step-percent", "Foreground app volume step", warnings);
        }

        private static void AddInvalidVolumeStepWarning(decimal value, string cliKey, string displayName, List<SettingsDiagnostic> warnings)
        {
            if (VolumePercent.IsValidStep(value))
            {
                return;
            }

            warnings.Add(new SettingsDiagnostic(
                Code: $"invalid-{cliKey}",
                Message: FormattableString.Invariant($"{displayName} value '{value}' is invalid."),
                SuggestedAction: $"Set {cliKey} to a value from 0.1 to 100 with at most one decimal place.")
            {
                UiMessage = new("Validation_ValueInvalid", new LocalizedText(cliKey switch
                {
                    "output-volume-step-percent" => "Message_OutputVolumeStep",
                    "input-volume-step-percent" => "Message_InputVolumeStep",
                    _ => "Message_ForegroundAppVolumeStep",
                }), value),
                UiSuggestedAction = new("Validation_VolumeStepGuidance", cliKey),
            });
        }

        private static List<CycleDevice> NormalizeCycleDevices(List<CycleDevice>? devices, bool allowVolumeCap)
        {
            if (devices == null || devices.Count == 0)
            {
                return [];
            }

            var normalized = new List<CycleDevice>(devices.Count);
            foreach (CycleDevice? device in devices)
            {
                if (device == null)
                {
                    continue;
                }

                device.Id = device.Id?.Trim() ?? string.Empty;
                device.Name = device.Name?.Trim() ?? string.Empty;
                if (allowVolumeCap && device.MaxVolumePercent is decimal cap && Services.Audio.OutputVolumeCapPolicy.IsValidCap(cap))
                {
                    device.MaxVolumePercent = Services.Audio.OutputVolumeCapPolicy.NormalizeCap(cap);
                }
                if (allowVolumeCap && device.StereoBalancePercent is int balance && Services.Audio.OutputStereoBalancePolicy.IsValidBalance(balance))
                {
                    device.StereoBalancePercent = Services.Audio.OutputStereoBalancePolicy.NormalizeBalance(balance);
                }
                normalized.Add(device);
            }

            return normalized;
        }

        private static void NormalizeAdvancedTuning(Settings settings)
        {
            settings.AdvancedTuning ??= new AdvancedTuningSettings();
            settings.AdvancedTuning.AutoSaveDebounceMs = Math.Clamp(
                settings.AdvancedTuning.AutoSaveDebounceMs,
                AppConstants.Limits.AutoSaveDebounceMinMs,
                AppConstants.Limits.AutoSaveDebounceMaxMs);
            settings.AdvancedTuning.OutputSwitchDebounceMs = Math.Clamp(
                settings.AdvancedTuning.OutputSwitchDebounceMs,
                AppConstants.Limits.SwitchDebounceMinMs,
                AppConstants.Limits.SwitchDebounceMaxMs);
            settings.AdvancedTuning.InputSwitchDebounceMs = Math.Clamp(
                settings.AdvancedTuning.InputSwitchDebounceMs,
                AppConstants.Limits.SwitchDebounceMinMs,
                AppConstants.Limits.SwitchDebounceMaxMs);
            settings.AdvancedTuning.ProcessMonitorFallbackIntervalMs = Math.Clamp(
                settings.AdvancedTuning.ProcessMonitorFallbackIntervalMs,
                AppConstants.Limits.ProcessMonitorFallbackIntervalMinMs,
                AppConstants.Limits.ProcessMonitorFallbackIntervalMaxMs);
            settings.AdvancedTuning.BluetoothReconnect ??= new BluetoothReconnectAdvancedTuningSettings();
            settings.AdvancedTuning.SteamBigPicture ??= new SteamBigPictureAdvancedTuningSettings();

            BluetoothReconnectAdvancedTuningSettings bluetoothReconnect = settings.AdvancedTuning.BluetoothReconnect;
            bluetoothReconnect.MaxAttempts = Math.Clamp(
                bluetoothReconnect.MaxAttempts,
                AppConstants.Limits.BluetoothReconnectMinAttempts,
                AppConstants.Limits.BluetoothReconnectMaxAttempts);
            bluetoothReconnect.AttemptTimeoutMs = Math.Clamp(
                bluetoothReconnect.AttemptTimeoutMs,
                AppConstants.Limits.BluetoothReconnectMinAttemptTimeoutMs,
                AppConstants.Limits.BluetoothReconnectMaxAttemptTimeoutMs);
            bluetoothReconnect.CooldownMs = Math.Clamp(
                bluetoothReconnect.CooldownMs,
                AppConstants.Limits.BluetoothReconnectMinCooldownMs,
                AppConstants.Limits.BluetoothReconnectMaxCooldownMs);
            bluetoothReconnect.SuccessStabilizeWindowMs = Math.Clamp(
                bluetoothReconnect.SuccessStabilizeWindowMs,
                AppConstants.Limits.BluetoothReconnectSuccessStabilizeWindowMinMs,
                AppConstants.Limits.BluetoothReconnectSuccessStabilizeWindowMaxMs);
            bluetoothReconnect.CachedEndpointVisibilityProbeAttempts = Math.Clamp(
                bluetoothReconnect.CachedEndpointVisibilityProbeAttempts,
                AppConstants.Limits.BluetoothReconnectCachedEndpointProbeMinAttempts,
                AppConstants.Limits.BluetoothReconnectCachedEndpointProbeMaxAttempts);
            bluetoothReconnect.CachedEndpointVisibilityProbeDelayMs = Math.Clamp(
                bluetoothReconnect.CachedEndpointVisibilityProbeDelayMs,
                AppConstants.Limits.BluetoothReconnectCachedEndpointProbeMinDelayMs,
                AppConstants.Limits.BluetoothReconnectCachedEndpointProbeMaxDelayMs);

            SteamBigPictureAdvancedTuningSettings steamBigPicture = settings.AdvancedTuning.SteamBigPicture;
            steamBigPicture.MonitorDebounceMs = Math.Clamp(
                steamBigPicture.MonitorDebounceMs,
                AppConstants.Limits.SteamBigPictureMonitorDebounceMinMs,
                AppConstants.Limits.SteamBigPictureMonitorDebounceMaxMs);
            steamBigPicture.ConfirmationDelayMs = Math.Clamp(
                steamBigPicture.ConfirmationDelayMs,
                AppConstants.Limits.SteamBigPictureConfirmationDelayMinMs,
                AppConstants.Limits.SteamBigPictureConfirmationDelayMaxMs);
        }

        private static void AddInvalidRoutineWarnings(Settings settings, List<SettingsDiagnostic> warnings) =>
            RoutineValidator.AddDiagnostics(settings.Routines.Items, warnings);

        private static List<AudioRoutine> NormalizeRoutines(List<AudioRoutine>? routines)
        {
            if (routines == null || routines.Count == 0) return [];

            List<AudioRoutine> normalized = [with(routines.Count)];
            var seenRoutineIds = new HashSet<string>(routines.Count, StringComparer.OrdinalIgnoreCase);
            int displayOrder = 1;
            foreach (AudioRoutine? routine in routines)
            {
                if (routine == null)
                {
                    continue;
                }

                string id = string.IsNullOrWhiteSpace(routine.Id)
                    ? Guid.NewGuid().ToString("N")
                    : routine.Id.Trim();
                while (!seenRoutineIds.Add(id))
                {
                    id = Guid.NewGuid().ToString("N");
                }

                normalized.Add(new AudioRoutine
                {
                    Id = id,
                    Name = routine.Name?.Trim() ?? string.Empty,
                    Enabled = routine.Enabled,
                    CommunicationsOutput = routine.CommunicationsOutput,
                    CommunicationsInput = routine.CommunicationsInput,
                    OutputDeviceId = routine.OutputDeviceId?.Trim() ?? string.Empty,
                    OutputDeviceStableId = routine.OutputDeviceStableId,
                    OutputDeviceName = routine.OutputDeviceName?.Trim() ?? string.Empty,
                    InputDeviceId = routine.InputDeviceId?.Trim() ?? string.Empty,
                    InputDeviceStableId = routine.InputDeviceStableId,
                    InputDeviceName = routine.InputDeviceName?.Trim() ?? string.Empty,
                    OutputVolumePercent = routine.OutputVolumePercent,
                    OutputVolumeLowerOnly = routine.HasOutputVolumeTarget && routine.OutputVolumeLowerOnly,
                    InputVolumePercent = routine.InputVolumePercent,
                    AppVolumePercent = routine.RouteToApplication ? routine.AppVolumePercent : null,
                    AppVolumeLowerOnly = routine.HasAppVolumeTarget && routine.AppVolumeLowerOnly,
                    AppMuteAction = routine.RouteToApplication ? routine.AppMuteAction : RoutineMuteAction.Unchanged,
                    AppAudioRules = NormalizeAppAudioRules(routine.AppAudioRules, routine.HasStatefulTriggers),
                    OutputMuteAction = routine.OutputMuteAction,
                    InputMuteAction = routine.InputMuteAction,
                    InputMonitoringAction = routine.InputMonitoringAction,
                    Hotkey = routine.Hotkey?.Trim() ?? string.Empty,
                    HotkeyCycleGroup = routine.HotkeyCycleGroup,
                    TriggerDelaySeconds = routine.TriggerDelaySeconds,
                    Triggers = routine.Triggers.Count == 0 ? [] : [.. routine.Triggers.Select(static trigger => trigger?.Normalize()!)],
                    Conditions = routine.Conditions,
                    RouteToApplication = routine.RouteToApplication,
                    TargetAppPath = RoutineTriggerPathHelper.NormalizeTriggerTarget(routine.TargetAppPath),
                    ShowInTrayMenu = routine.ShowInTrayMenu,
                    PlaySoundAfterApplying = routine.PlaySoundAfterApplying,
                    RestorePreviousAudioOnDeactivate = routine.HasStatefulTriggers && routine.RestorePreviousAudioOnDeactivate,
                    DisplayOrder = displayOrder++,
                });
            }

            return normalized;
        }

        private static List<RoutineAppAudioRule>? NormalizeAppAudioRules(List<RoutineAppAudioRule>? rules, bool hasStatefulTriggers)
        {
            if (rules == null || rules.Count == 0)
            {
                return null;
            }

            List<RoutineAppAudioRule> normalized = [with(rules.Count)];
            foreach (var rule in rules)
            {
                var item = rule?.Normalize();
                if (item != null && !hasStatefulTriggers) item.RouteOnLaunch = false;
                normalized.Add(item!);
            }
            return normalized;
        }

        private static void AddInvalidVolumeCapWarnings(Settings settings, List<SettingsDiagnostic> warnings)
        {
            List<CycleDevice>? outputDevices = settings.DeviceSwitching?.Output?.CycleDevices;
            if (outputDevices != null)
            {
                for (int i = 0; i < outputDevices.Count; i++)
                {
                    CycleDevice? device = outputDevices[i];
                    if (device?.MaxVolumePercent is decimal cap && !Services.Audio.OutputVolumeCapPolicy.IsValidCap(cap))
                    {
                        string uiName = string.IsNullOrWhiteSpace(device.Name) ? $"Output device #{i + 1}" : device.Name;
                        string diagnosticLabel = string.IsNullOrWhiteSpace(device.Name) ? $"Output device #{i + 1}" : $"Output device '{device.Name}'";
                        warnings.Add(new SettingsDiagnostic(
                            Code: $"invalid-output-volume-cap-{i}",
                            Message: FormattableString.Invariant($"{diagnosticLabel} has an invalid maximum volume cap '{cap}'."),
                            SuggestedAction: "Set MaxVolumePercent to a value from 1 to 100 with at most one decimal place, or omit it for no cap.")
                        {
                            IsBlocking = true,
                            UiMessage = new("Validation_OutputVolumeCapInvalid", uiName, cap),
                            UiSuggestedAction = new("Validation_OutputVolumeCapGuidance"),
                        });
                    }
                    if (device?.StereoBalancePercent is int balance && !Services.Audio.OutputStereoBalancePolicy.IsValidBalance(balance))
                    {
                        string uiName = string.IsNullOrWhiteSpace(device.Name) ? $"Output device #{i + 1}" : device.Name;
                        string diagnosticLabel = string.IsNullOrWhiteSpace(device.Name) ? $"Output device #{i + 1}" : $"Output device '{device.Name}'";
                        warnings.Add(new SettingsDiagnostic(
                            Code: $"invalid-output-stereo-balance-{i}",
                            Message: FormattableString.Invariant($"{diagnosticLabel} has an invalid stereo balance '{balance}'."),
                            SuggestedAction: "Set StereoBalancePercent to an integer from -100 to 100, or omit it for centered balance.")
                        {
                            IsBlocking = true,
                            UiMessage = new("Validation_OutputStereoBalanceInvalid", uiName, balance),
                            UiSuggestedAction = new("Validation_OutputStereoBalanceGuidance"),
                        });
                    }
                }
            }

            List<CycleDevice>? inputDevices = settings.DeviceSwitching?.Input?.CycleDevices;
            if (inputDevices != null)
            {
                for (int i = 0; i < inputDevices.Count; i++)
                {
                    CycleDevice? device = inputDevices[i];
                    if (device?.MaxVolumePercent.HasValue == true)
                    {
                        string uiName = string.IsNullOrWhiteSpace(device.Name) ? $"Input device #{i + 1}" : device.Name;
                        string diagnosticLabel = string.IsNullOrWhiteSpace(device.Name) ? $"Input device #{i + 1}" : $"Input device '{device.Name}'";
                        warnings.Add(new SettingsDiagnostic(
                            Code: $"invalid-input-volume-cap-{i}",
                            Message: $"{diagnosticLabel} cannot set MaxVolumePercent on an input device.",
                            SuggestedAction: "Remove MaxVolumePercent from input cycle devices; volume caps apply to output devices only.")
                        {
                            IsBlocking = true,
                            UiMessage = new("Validation_InputVolumeCapUnsupported", uiName),
                            UiSuggestedAction = new("Validation_InputVolumeCapGuidance"),
                        });
                    }
                    if (device?.StereoBalancePercent.HasValue == true)
                    {
                        string uiName = string.IsNullOrWhiteSpace(device.Name) ? $"Input device #{i + 1}" : device.Name;
                        string diagnosticLabel = string.IsNullOrWhiteSpace(device.Name) ? $"Input device #{i + 1}" : $"Input device '{device.Name}'";
                        warnings.Add(new SettingsDiagnostic(
                            Code: $"invalid-input-stereo-balance-{i}",
                            Message: $"{diagnosticLabel} cannot set StereoBalancePercent on an input device.",
                            SuggestedAction: "Remove StereoBalancePercent from input cycle devices; stereo balance applies to output devices only.")
                        {
                            IsBlocking = true,
                            UiMessage = new("Validation_InputStereoBalanceUnsupported", uiName),
                            UiSuggestedAction = new("Validation_InputStereoBalanceGuidance"),
                        });
                    }
                }
            }
        }

        private static List<MidiVolumeMapping> NormalizeMidiVolumeMappings(IEnumerable<MidiVolumeMapping>? mappings)
        {
            if (mappings == null)
            {
                return [];
            }

            List<MidiVolumeMapping> normalized = [];
            HashSet<string> seenIds = [with(StringComparer.OrdinalIgnoreCase)];
            foreach (MidiVolumeMapping? mapping in mappings)
            {
                if (mapping == null)
                {
                    continue;
                }

                MidiVolumeMapping clone = mapping.Clone();
                string trimmedId = clone.Id?.Trim() ?? string.Empty;
                if (trimmedId.Length == 0 || !seenIds.Add(trimmedId))
                {
                    do
                    {
                        trimmedId = Guid.NewGuid().ToString("N");
                    }
                    while (!seenIds.Add(trimmedId));
                }

                clone.Id = trimmedId;
                clone.Name = clone.Name?.Trim() ?? string.Empty;
                clone.FeedbackPort = string.IsNullOrWhiteSpace(clone.FeedbackPort) ? null : clone.FeedbackPort.Trim();
                if (!Enum.IsDefined(clone.TargetKind))
                {
                    clone.TargetKind = MidiVolumeTargetKind.MainOutput;
                }

                if (!Enum.IsDefined(clone.Mode))
                {
                    clone.Mode = MidiVolumeControlMode.Absolute;
                }

                clone.TargetAppName = MidiVolumeControlService.NormalizeTarget(clone.TargetKind, clone.TargetAppName);
                clone.Control = MidiContinuousControlSyntax.TryNormalize(clone.Control, out string canonicalControl)
                    ? canonicalControl
                    : clone.Control?.Trim() ?? string.Empty;
                normalized.Add(clone);
            }

            return normalized;
        }

        private static void AddInvalidMidiVolumeMappingWarnings(Settings settings, List<SettingsDiagnostic> warnings)
        {
            List<MidiVolumeMapping>? controls = settings.Midi?.VolumeControls;
            if (controls == null || controls.Count == 0)
            {
                return;
            }

            if (controls.Count > AppConstants.Limits.MaxMidiVolumeControls)
            {
                warnings.Add(new SettingsDiagnostic(
                    Code: "too-many-midi-volume-controls",
                    Message: $"MIDI volume controls supports at most {AppConstants.Limits.MaxMidiVolumeControls} mappings ({controls.Count} configured).",
                    SuggestedAction: $"Remove extra MIDI volume controls so at most {AppConstants.Limits.MaxMidiVolumeControls} remain.")
                {
                    IsBlocking = true,
                    UiMessage = new("Validation_MidiVolumeControlLimitExceeded", AppConstants.Limits.MaxMidiVolumeControls, controls.Count),
                    UiSuggestedAction = new("Validation_MidiVolumeControlLimitGuidance", AppConstants.Limits.MaxMidiVolumeControls),
                });
            }

            List<(int Index, MidiContinuousControl Control, MidiVolumeTargetKind TargetKind, string NormalizedAppName)> seenEnabled = [];

            for (int i = 0; i < controls.Count; i++)
            {
                MidiVolumeMapping? mapping = controls[i];
                if (mapping == null)
                {
                    continue;
                }

                string label = string.IsNullOrWhiteSpace(mapping.Name)
                    ? $"MIDI volume control #{i + 1}"
                    : $"MIDI volume control '{mapping.Name}'";

                if (!mapping.ValidFeedback() || (!string.IsNullOrWhiteSpace(mapping.FeedbackPort)
                    && controls.Take(i).Any(other => other != null && mapping.ConflictsWithFeedback(other))))
                {
                    warnings.Add(new SettingsDiagnostic(
                        Code: $"invalid-midi-feedback-{i}",
                        Message: $"{label} has an invalid feedback or pickup configuration.",
                        SuggestedAction: "Use an absolute endpoint control with a fixed channel for output and an optional mute note (0-127).")
                    {
                        IsBlocking = true,
                        UiMessage = new("Validation_MidiFeedback"),
                        UiSuggestedAction = new("Validation_MidiFeedbackHelp"),
                    });
                }

                bool validControl = MidiContinuousControlSyntax.TryParse(mapping.Control, out MidiContinuousControl parsedControl);
                if (!validControl)
                {
                    warnings.Add(new SettingsDiagnostic(
                        Code: $"invalid-midi-volume-control-{i}",
                        Message: $"{label} has an invalid MIDI control '{mapping.Control}'.",
                        SuggestedAction: "Use a MIDI CC or Pitch Bend control such as Midi:Ch1:CC7 or Midi:Ch1:PitchBend, or use Learn.")
                    {
                        IsBlocking = true,
                        UiMessage = new("Validation_MidiControlInvalid", i + 1),
                        UiSuggestedAction = new("Validation_MidiControlGuidance"),
                    });
                }

                string normalizedApp = MidiVolumeControlService.NormalizeTarget(mapping.TargetKind, mapping.TargetAppName);
                if (mapping.TargetKind == MidiVolumeTargetKind.ApplicationGroup &&
                    (mapping.Mode == MidiVolumeControlMode.Absolute || !SpecificAppHotkeys.ValidGroupId(normalizedApp)))
                {
                    warnings.Add(new SettingsDiagnostic(
                        Code: $"invalid-midi-group-{i}",
                        Message: $"{label} requires a saved application group and a relative encoder.",
                        SuggestedAction: "Choose a saved group and relative CC mode.")
                    {
                        IsBlocking = true,
                        UiMessage = new("Validation_MidiGroup"),
                    });
                }

                if (mapping.TargetKind == MidiVolumeTargetKind.Application
                    && string.IsNullOrWhiteSpace(normalizedApp))
                {
                    warnings.Add(new SettingsDiagnostic(
                        Code: $"invalid-midi-volume-app-{i}",
                        Message: $"{label} targets an application but has no app process name.",
                        SuggestedAction: "Enter an application name (for example Spotify or Discord) or choose a different target.")
                    {
                        IsBlocking = true,
                        UiMessage = new("Validation_MidiTargetAppRequired", i + 1),
                        UiSuggestedAction = new("Validation_MidiTargetAppGuidance"),
                    });
                }

                bool invalidBounds = !float.IsFinite(mapping.MinPercent)
                    || !float.IsFinite(mapping.MaxPercent)
                    || mapping.MinPercent < 0f || mapping.MinPercent > 100f
                    || mapping.MaxPercent < 0f || mapping.MaxPercent > 100f;
                if (invalidBounds || (mapping.Mode == MidiVolumeControlMode.Absolute && Math.Abs(mapping.MinPercent - mapping.MaxPercent) < 0.01f))
                {
                    warnings.Add(new SettingsDiagnostic(
                        Code: $"invalid-midi-volume-range-{i}",
                        Message: $"{label} has an invalid range ({mapping.MinPercent}%-{mapping.MaxPercent}%).",
                        SuggestedAction: "Set MinPercent and MaxPercent between 0 and 100 with distinct values.")
                    {
                        IsBlocking = true,
                        UiMessage = new("Validation_MidiRangeInvalid", i + 1),
                        UiSuggestedAction = new("Validation_MidiRangeGuidance"),
                    });
                }

                if (mapping.Mode != MidiVolumeControlMode.Absolute && validControl && parsedControl.Kind == MidiContinuousKind.PitchBend)
                {
                    warnings.Add(new SettingsDiagnostic(
                        Code: $"invalid-midi-volume-pitchbend-relative-{i}",
                        Message: $"{label} uses Pitch Bend with relative mode, which is unsupported.",
                        SuggestedAction: "Use Absolute mode for Pitch Bend or choose a MIDI CC rotary encoder for Relative mode.")
                    {
                        IsBlocking = true,
                        UiMessage = new("Validation_MidiPitchBendRelativeUnsupported", i + 1),
                        UiSuggestedAction = new("Validation_MidiPitchBendRelativeGuidance"),
                    });
                }

                if (!float.IsFinite(mapping.RelativeStepPercent)
                    || mapping.RelativeStepPercent < 0.5f
                    || mapping.RelativeStepPercent > 25f)
                {
                    warnings.Add(new SettingsDiagnostic(
                        Code: $"invalid-midi-volume-step-{i}",
                        Message: $"{label} has an invalid relative step '{mapping.RelativeStepPercent}%'.",
                        SuggestedAction: "Set RelativeStepPercent between 0.5 and 25.")
                    {
                        IsBlocking = true,
                        UiMessage = new("Validation_MidiRelativeStepInvalid", i + 1),
                        UiSuggestedAction = new("Validation_MidiRelativeStepGuidance"),
                    });
                }

                if (mapping.Enabled && validControl)
                {
                    string targetAppKey = mapping.TargetKind is MidiVolumeTargetKind.Application or MidiVolumeTargetKind.ApplicationGroup
                        ? normalizedApp
                        : string.Empty;
                    for (int prevIndex = 0; prevIndex < seenEnabled.Count; prevIndex++)
                    {
                        var prior = seenEnabled[prevIndex];
                        if (prior.TargetKind == mapping.TargetKind
                            && string.Equals(prior.NormalizedAppName, targetAppKey, StringComparison.OrdinalIgnoreCase)
                            && prior.Control.Kind == parsedControl.Kind
                            && prior.Control.Number == parsedControl.Number
                            && (prior.Control.IsAnyChannel || parsedControl.IsAnyChannel || prior.Control.Channel == parsedControl.Channel))
                        {
                            warnings.Add(new SettingsDiagnostic(
                                Code: $"duplicate-midi-volume-control-{i}",
                                Message: $"{label} duplicates MIDI volume control #{prior.Index + 1} for the same target.",
                                SuggestedAction: "Assign a different MIDI control or target, or disable one of the duplicate entries.")
                            {
                                IsBlocking = true,
                                UiMessage = new("Validation_MidiDuplicateVolumeControl", i + 1, prior.Index + 1),
                                UiSuggestedAction = new("Validation_MidiDuplicateVolumeControlGuidance"),
                            });
                            break;
                        }
                    }

                    seenEnabled.Add((i, parsedControl, mapping.TargetKind, targetAppKey));
                }
            }
        }

        internal static HotkeyValidationResult ValidateHotkey(string? hotkey)
        {
            if (string.IsNullOrWhiteSpace(hotkey))
            {
                return new HotkeyValidationResult(true, false, string.Empty);
            }

            var parsed = HotkeySyntax.Parse(hotkey);
            if (!parsed.HasValue)
            {
                return new HotkeyValidationResult(false, false, string.Empty);
            }

            if (HotkeySyntax.IsReserved(parsed.Value.MainInput, parsed.Value.Modifiers, out string reservedShortcutName))
            {
                return new HotkeyValidationResult(false, true, reservedShortcutName);
            }

            bool isSupported = parsed.Value.MainInput.IsSupportedModifierCount(parsed.Value.Modifiers.Length);
            return new HotkeyValidationResult(isSupported, false, string.Empty);
        }
    }
}
