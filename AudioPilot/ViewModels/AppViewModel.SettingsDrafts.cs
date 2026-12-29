using AudioPilot.Models;

namespace AudioPilot.ViewModels;

public partial class AppViewModel
{
    private bool TryGetOverlayDurationSeconds(out double value)
    {
        if (!double.TryParse(OverlayDurationSecondsText, out value))
        {
            return false;
        }

        return double.IsFinite(value) && value >= 0.5 && value <= 10.0;
    }

    private void ApplyOverlayDisplaySettings()
    {
        _overlay.UpdateEnabled(OverlayEnabled);

        if (!TryGetOverlayDurationSeconds(out double durationSeconds))
        {
            return;
        }

        var overlay = CurrentSettings?.Overlay;
        _overlay.UpdateDisplayOptions(OverlayPosition, durationSeconds, overlay?.MonitorMode ?? OverlayMonitorMode.Cursor,
            overlay?.CheckRoutingAfterSwitch == true,
            overlay?.HideMediaDetails == true);
    }

    private void ApplySwitchHotkeyRegistrationFromCurrentUiState(bool output, bool previousEnabled)
    {
        if (_isInitializing || _isCleaningUp)
        {
            return;
        }

        Settings? cachedCopy;
        lock (_settingsLock)
        {
            cachedCopy = _cachedSettings;
        }

        if (cachedCopy == null)
        {
            return;
        }

        Settings savedSettings = cachedCopy;

        var registrationSettings = new Settings
        {
            DeviceSwitching = new DeviceSwitchingSettings
            {
                Output = new DeviceSwitchingOutputSettings
                {
                    HotkeysEnabled = OutputHotkeysEnabled,
                    SwitchHotkey = savedSettings.DeviceSwitching.Output.SwitchHotkey,
                    ReverseSwitchHotkey = savedSettings.DeviceSwitching.Output.ReverseSwitchHotkey,
                },
                Input = new DeviceSwitchingInputSettings
                {
                    HotkeysEnabled = InputHotkeysEnabled,
                    SwitchHotkey = savedSettings.DeviceSwitching.Input.SwitchHotkey,
                    ReverseSwitchHotkey = savedSettings.DeviceSwitching.Input.ReverseSwitchHotkey,
                },
            },
        };

        Settings previousRegistrationSettings = registrationSettings.Clone();
        if (output) previousRegistrationSettings.DeviceSwitching.Output.HotkeysEnabled = previousEnabled;
        else previousRegistrationSettings.DeviceSwitching.Input.HotkeysEnabled = previousEnabled;
        var switchRegistrationResult = _hotkeyRegistrationCoordinator.RegisterChangedSwitchHotkeys(previousRegistrationSettings, registrationSettings);
        _hotkeyRegistrationCoordinator.LogSwitchOnlyFailure(switchRegistrationResult, context: "toggle-update");
        RefreshRegistrationWarningsForSwitchHotkeys(registrationSettings);
    }
}
