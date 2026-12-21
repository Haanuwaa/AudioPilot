using AudioPilot.Models;

namespace AudioPilot.Coordinators
{
    internal readonly record struct ApplySettingsSideEffectResult(IReadOnlyList<string> Warnings);

    internal readonly record struct SaveSettingsSideEffectResult(IReadOnlyList<string> Warnings);

    internal static class AppSettingsEffectsCoordinator
    {
        internal static ApplySettingsSideEffectResult RunApplySideEffects(
            Settings? previousSettings,
            Settings newSettings,
            bool outputRolesFallbackApplied,
            bool inputRolesFallbackApplied,
            Action persistUiState,
            Func<HotkeyRegistrationResult> registerHotkeys,
            Action<HotkeyRegistrationResult> logHotkeyResults,
            Action<Settings> registerRoutineHotkeys,
            Action<Settings> updateAudioConfiguration,
            Action<Settings> updateOverlayState,
            Action generateDeviceReferenceFile,
            Action syncSettingsDrafts,
            Func<HotkeyRegistrationResult, List<string>> getHotkeyRegistrationWarnings,
            bool retryDeviceReferenceCleanup = false)
        {
            persistUiState();

            bool hotkeysChanged = HaveGlobalHotkeysChanged(previousSettings, newSettings);
            bool roleConfigurationChanged = HaveRoleSelectionsChanged(previousSettings, newSettings);
            bool overlayStateChanged = HaveOverlaySettingsChanged(previousSettings, newSettings);
            bool deviceReferenceModeChanged = HaveDeviceReferenceModeChanged(previousSettings, newSettings);
            HotkeyRegistrationResult? hotkeyRegistrationResult = null;

            if (hotkeysChanged)
            {
                hotkeyRegistrationResult = registerHotkeys();
                logHotkeyResults(hotkeyRegistrationResult.Value);
                registerRoutineHotkeys(newSettings);
            }

            if (roleConfigurationChanged)
            {
                updateAudioConfiguration(newSettings);
            }

            if (overlayStateChanged)
            {
                updateOverlayState(newSettings);
            }

            if (deviceReferenceModeChanged || retryDeviceReferenceCleanup)
            {
                generateDeviceReferenceFile();
            }

            syncSettingsDrafts();

            List<string> warnings = [];
            if (outputRolesFallbackApplied)
            {
                warnings.Add("Output roles were all unchecked, so all output roles were restored (Multimedia, Communications, Console).");
            }

            if (inputRolesFallbackApplied)
            {
                warnings.Add("Input roles were all unchecked, so all input roles were restored (Multimedia, Communications, Console).");
            }

            if (hotkeyRegistrationResult.HasValue)
            {
                warnings.AddRange(getHotkeyRegistrationWarnings(hotkeyRegistrationResult.Value));
            }

            return new ApplySettingsSideEffectResult(warnings);
        }

        internal static SaveSettingsSideEffectResult RunSaveSideEffects(
            Settings? previousSettings,
            Settings newSettings,
            IReadOnlyList<string> disconnectedOutput,
            IReadOnlyList<string> disconnectedInput,
            Action persistUiState,
            Func<SwitchHotkeyRegistrationResult> registerSwitchHotkeys,
            Action<SwitchHotkeyRegistrationResult> logSwitchHotkeyResults,
            Action<Settings> updateAudioConfiguration,
            Action<Settings> updateOverlayState,
            Func<SwitchHotkeyRegistrationResult, List<string>> getSwitchHotkeyRegistrationWarnings)
        {
            bool switchHotkeysChanged = HaveSwitchHotkeysChanged(previousSettings, newSettings);
            bool roleConfigurationChanged = HaveRoleSelectionsChanged(previousSettings, newSettings);
            bool overlayStateChanged = HaveOverlaySettingsChanged(previousSettings, newSettings);
            SwitchHotkeyRegistrationResult? switchRegistrationResult = null;

            if (switchHotkeysChanged)
            {
                switchRegistrationResult = registerSwitchHotkeys();
                logSwitchHotkeyResults(switchRegistrationResult.Value);
            }

            persistUiState();

            if (roleConfigurationChanged)
            {
                updateAudioConfiguration(newSettings);
            }

            if (overlayStateChanged)
            {
                updateOverlayState(newSettings);
            }

            List<string> warnings = [];
            if (disconnectedOutput.Count > 0 || disconnectedInput.Count > 0)
            {
                var sections = new List<string>();
                if (disconnectedOutput.Count > 0)
                {
                    sections.Add($"Output disconnected: {string.Join(", ", disconnectedOutput)}");
                }

                if (disconnectedInput.Count > 0)
                {
                    sections.Add($"Input disconnected: {string.Join(", ", disconnectedInput)}");
                }

                warnings.Add("Some configured devices are disconnected: " + string.Join(" | ", sections));
            }

            if (switchRegistrationResult.HasValue)
            {
                warnings.AddRange(getSwitchHotkeyRegistrationWarnings(switchRegistrationResult.Value));
            }

            return new SaveSettingsSideEffectResult(warnings);
        }

        internal static bool HaveGlobalHotkeysChanged(Settings? previousSettings, Settings newSettings)
        {
            if (previousSettings == null)
            {
                return true;
            }

            if (previousSettings.Hotkeys.Mute.PushToTalkEnabled != newSettings.Hotkeys.Mute.PushToTalkEnabled
                || HaveSwitchHotkeysChanged(previousSettings, newSettings)
                || !(previousSettings.Midi.Indicators ?? []).SequenceEqual(newSettings.Midi.Indicators ?? [])
                || !MidiPortFilter.AreEquivalent(previousSettings.Midi.IncludedPorts, newSettings.Midi.IncludedPorts)
                || !MidiPortFilter.AreEquivalent(previousSettings.Midi.ExcludedPorts, newSettings.Midi.ExcludedPorts)
                || !HaveEquivalentMidiVolumeMappings(previousSettings.Midi.VolumeControls, newSettings.Midi.VolumeControls))
            {
                return true;
            }

            foreach (HotkeyDescriptor descriptor in HotkeyDescriptors.All)
            {
                if (descriptor.Category != HotkeyCategory.Switch
                    && !HaveEquivalentHotkey(descriptor.GetEffectiveBinding(previousSettings), descriptor.GetEffectiveBinding(newSettings)))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HaveSwitchHotkeysChanged(Settings? previousSettings, Settings newSettings)
        {
            if (previousSettings == null)
            {
                return true;
            }

            if (previousSettings.DeviceSwitching.Output.HotkeysEnabled != newSettings.DeviceSwitching.Output.HotkeysEnabled
                || previousSettings.DeviceSwitching.Input.HotkeysEnabled != newSettings.DeviceSwitching.Input.HotkeysEnabled)
            {
                return true;
            }

            foreach (HotkeyDescriptor descriptor in HotkeyDescriptors.All)
            {
                if (descriptor.Category == HotkeyCategory.Switch
                    && !HaveEquivalentHotkey(descriptor.GetRawValue(previousSettings), descriptor.GetRawValue(newSettings)))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HaveRoleSelectionsChanged(Settings? previousSettings, Settings newSettings)
        {
            if (previousSettings == null)
            {
                return true;
            }

            return !HaveEquivalentStringSet(previousSettings.DeviceSwitching.Output.SwitchRoles, newSettings.DeviceSwitching.Output.SwitchRoles) ||
                !HaveEquivalentStringSet(previousSettings.DeviceSwitching.Input.SwitchRoles, newSettings.DeviceSwitching.Input.SwitchRoles);
        }

        private static bool HaveOverlaySettingsChanged(Settings? previousSettings, Settings newSettings)
        {
            if (previousSettings == null)
            {
                return true;
            }

            return previousSettings.Overlay.Enabled != newSettings.Overlay.Enabled ||
                previousSettings.Overlay.CheckRoutingAfterSwitch != newSettings.Overlay.CheckRoutingAfterSwitch ||
                previousSettings.Overlay.Position != newSettings.Overlay.Position ||
                previousSettings.Overlay.MonitorMode != newSettings.Overlay.MonitorMode ||
                Math.Abs(previousSettings.Overlay.DurationSeconds - newSettings.Overlay.DurationSeconds) > 0.001;
        }

        private static bool HaveDeviceReferenceModeChanged(Settings? previousSettings, Settings newSettings)
        {
            return previousSettings == null || previousSettings.Diagnostics.DeviceReferenceFileMode != newSettings.Diagnostics.DeviceReferenceFileMode;
        }

        private static bool HaveEquivalentHotkey(string? left, string? right)
        {
            return string.Equals(left ?? string.Empty, right ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }

        private static bool HaveEquivalentMidiVolumeMappings(
            List<MidiVolumeMapping>? left,
            List<MidiVolumeMapping>? right)
        {
            int leftCount = left?.Count ?? 0;
            int rightCount = right?.Count ?? 0;
            if (leftCount != rightCount)
            {
                return false;
            }

            for (int i = 0; i < leftCount; i++)
            {
                MidiVolumeMapping? a = left![i];
                MidiVolumeMapping? b = right![i];
                if (ReferenceEquals(a, b))
                {
                    continue;
                }

                if (a == null || b == null
                    || a.Enabled != b.Enabled
                    || !string.Equals(a.Control, b.Control, StringComparison.OrdinalIgnoreCase)
                    || a.TargetKind != b.TargetKind
                    || !string.Equals(a.TargetAppName, b.TargetAppName, StringComparison.OrdinalIgnoreCase)
                    || a.Mode != b.Mode
                    || Math.Abs(a.MinPercent - b.MinPercent) > 0.001f
                    || Math.Abs(a.MaxPercent - b.MaxPercent) > 0.001f
                    || Math.Abs(a.RelativeStepPercent - b.RelativeStepPercent) > 0.001f)
                {
                    return false;
                }
            }

            return true;
        }

        private static bool HaveEquivalentStringSet(IEnumerable<string>? left, IEnumerable<string>? right)
        {
            string[] leftNormalized = NormalizeStrings(left);
            string[] rightNormalized = NormalizeStrings(right);

            if (leftNormalized.Length != rightNormalized.Length)
            {
                return false;
            }

            for (int index = 0; index < leftNormalized.Length; index++)
            {
                if (!string.Equals(leftNormalized[index], rightNormalized[index], StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return true;
        }

        private static string[] NormalizeStrings(IEnumerable<string>? values)
        {
            if (values == null)
            {
                return [];
            }

            return [.. values
                .Where(static value => !string.IsNullOrWhiteSpace(value))
                .Select(static value => value.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(static value => value, StringComparer.OrdinalIgnoreCase)];
        }
    }
}
