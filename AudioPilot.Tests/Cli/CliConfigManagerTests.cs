using AudioPilot.Cli;
using AudioPilot.Localization;
using AudioPilot.Models;

namespace AudioPilot.Tests.Cli;

public sealed class CliConfigManagerTests
{
    [Theory]
    [InlineData("output")]
    [InlineData("input")]
    public void FallbackValidation_ExplainsInactiveConfigurationsWithoutBlockingSetup(string flow)
    {
        var settings = new Settings();
        Assert.True(CliConfigManager.TrySet(settings, $"{flow}-switch-roles", "Communications", out _));
        Assert.True(CliConfigManager.TrySet(settings, $"fallback-{flow}", "true", out _));
        var (valid, json) = CliDiagnosticsOperation.FormatConfigValidation(settings, [], jsonOutput: true, redactOutput: true);
        Assert.False(valid);
        Assert.Contains($"[fallback-{flow}-empty]", json);
        Assert.Contains($"[fallback-{flow}-roles]", json);

        var devices = flow == "output" ? settings.DeviceSwitching.Output.CycleDevices : settings.DeviceSwitching.Input.CycleDevices;
        devices.Add(new() { Id = "private-device" });
        var (_, text) = CliDiagnosticsOperation.FormatConfigValidation(settings, [], jsonOutput: false, redactOutput: true);
        Assert.DoesNotContain("private-device", text);
        Assert.DoesNotContain($"[fallback-{flow}-empty]", text);
        Assert.Contains($"[fallback-{flow}-roles]", text);
        Assert.True(CliConfigManager.TrySet(settings, "fallback-communications", "true", out _));
        Assert.True(CliDiagnosticsOperation.FormatConfigValidation(settings, [], jsonOutput: false, redactOutput: false).IsValid);
    }

    [Fact]
    public void LanguageConfig_CanonicalizesAndPersistsSupportedValues()
    {
        var settings = new Settings();
        Assert.True(CliConfigManager.TryGet(settings, "language", out string initial, out _));
        Assert.Equal("System", initial);
        foreach (LanguageOption option in LocalizationService.Languages)
        {
            Assert.True(CliConfigManager.TrySet(settings, "language", $" {option.Code.ToUpperInvariant()} ", out _));
            Assert.Equal(option.Code, settings.App.Language);
        }
        Assert.True(CliConfigManager.TrySet(settings, "language", " ES ", out _));
        Assert.False(CliConfigManager.TrySet(settings, "language", "es-BO", out _));
        Assert.False(CliConfigManager.TrySet(settings, "language", "unknown", out _));
        string json = System.Text.Json.JsonSerializer.Serialize(settings, SettingsJson.Options);
        Settings imported = System.Text.Json.JsonSerializer.Deserialize<Settings>(json, SettingsJson.ImportOptions)!;
        Assert.True(CliConfigManager.TryGet(imported, "language", out string actual, out _));
        Assert.Equal("es", actual);
        Assert.True(CliConfigManager.TrySet(imported, "language", " sYsTeM ", out _));
        Assert.Equal("System", imported.App.Language);
        using var document = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(imported, SettingsJson.Options));
        Assert.Equal("System", document.RootElement.GetProperty("App").GetProperty("Language").GetString());
    }

    [Theory]
    [InlineData("foreground-volume-up-hotkey", "Ctrl+F8")]
    [InlineData("foreground-volume-down-hotkey", "Ctrl+F9")]
    [InlineData("foreground-mute-hotkey", "F10")]
    [InlineData("foreground-volume-step-percent", "7")]
    [InlineData("master-volume-step-percent", "0.1")]
    [InlineData("mic-volume-step-percent", "0.1")]
    [InlineData("foreground-volume-step-percent", "0.1")]
    [InlineData("master-volume-step-percent", "0.4")]
    [InlineData("master-volume-step-percent", "1.5")]
    [InlineData("mic-volume-step-percent", "0.5")]
    [InlineData("foreground-volume-step-percent", "1.5")]
    [InlineData("push-to-talk-hotkey", "Mouse4")]
    [InlineData("push-to-talk-enabled", "true")]
    [InlineData("hold-to-mute-hotkey", "Scroll")]
    public void ForegroundAndHoldSettings_RoundTripThroughCloneAndJson(string key, string value)
    {
        var settings = new Settings();
        Assert.True(CliConfigManager.TrySet(settings, key, value, out string? error), error);
        var copy = System.Text.Json.JsonSerializer.Deserialize<Settings>(System.Text.Json.JsonSerializer.Serialize(settings.Clone(), SettingsJson.Options), SettingsJson.Options)!;
        Assert.True(CliConfigManager.TryGet(copy, key, out string actual, out error), error);
        Assert.Equal(value, actual);
    }

    [Theory]
    [InlineData("push-to-talk-hotkey", "Ctrl+WheelUp")]
    [InlineData("hold-to-mute-hotkey", "Pause")]
    [InlineData("push-to-talk-hotkey", "PrintScreen")]
    [InlineData("foreground-volume-step-percent", "0")]
    [InlineData("foreground-volume-step-percent", "101")]
    [InlineData("master-volume-step-percent", "0.09")]
    [InlineData("mic-volume-step-percent", "1.55")]
    [InlineData("foreground-volume-step-percent", "1,5")]
    public void ForegroundAndHoldSettings_RejectUnusableValues(string key, string value)
    {
        Assert.False(CliConfigManager.TrySet(new Settings(), key, value, out _));
    }

    [Theory]
    [InlineData("Pause")]
    [InlineData("Scroll")]
    [InlineData("PrintScreen")]
    [InlineData("Insert")]
    [InlineData("NumLock")]
    [InlineData("Mouse4")]
    [InlineData("Mouse5")]
    [InlineData("MouseX1")]
    [InlineData("MouseX2")]
    public void StandaloneHotkey_RoundTripsWithoutAdditionalConfiguration(string key)
    {
        var settings = new Settings();
        Assert.True(CliConfigManager.TrySet(settings, "toggle-app-visibility-hotkey", key, out string? error), error);
        Assert.True(CliConfigManager.TryGet(settings, "toggle-app-visibility-hotkey", out string actual, out error), error);
        Assert.True(new AudioPilot.ViewModels.HotkeyViewModel().LoadFromString(actual));
        Assert.DoesNotContain(SettingsValidationService.EvaluateDiagnostics(settings, [], []).Warnings,
            warning => warning.Code == "invalid-hotkey-toggle-app-visibility-hotkey");
    }

    [Theory]
    [InlineData("Home")]
    [InlineData("Delete")]
    [InlineData("A")]
    [InlineData("MouseLeft")]
    public void StandaloneHotkey_RejectsTypingNavigationAndMouseInputs(string key)
    {
        var settings = new Settings();
        Assert.False(CliConfigManager.TrySet(settings, "toggle-app-visibility-hotkey", key, out _));
        Assert.Equal("Ctrl+Alt+H", settings.Hotkeys.App.ToggleAppVisibility);
    }

    [Fact]
    public void ShowAudioStatusHotkey_RoundTripsThroughConfigCloneAndJson_AndCanBeCleared()
    {
        const string key = "show-audio-status-hotkey";
        var settings = new Settings();
        Assert.Empty(settings.Hotkeys.App.ShowAudioStatus);
        Assert.True(CliConfigManager.TrySet(settings, key, "Ctrl+Alt+A", out _));
        string json = System.Text.Json.JsonSerializer.Serialize(settings.Clone(), SettingsJson.Options);
        Settings imported = System.Text.Json.JsonSerializer.Deserialize<Settings>(json, SettingsJson.ImportOptions)!;
        Assert.True(CliConfigManager.TryGet(imported, key, out string binding, out _));
        Assert.Equal("Ctrl+Alt+A", binding);
        Assert.False(CliConfigManager.TrySet(imported, key, "NotAKey", out _));
        Assert.Equal("Ctrl+Alt+A", imported.Hotkeys.App.ShowAudioStatus);
        Assert.True(CliConfigManager.TrySet(imported, key, "", out _));
        Assert.Empty(imported.Hotkeys.App.ShowAudioStatus);
    }

    [Fact]
    public void PickerShowAllAvailableDevices_RoundTripsThroughConfigCloneAndJson()
    {
        const string key = "picker-show-all-available-devices";
        var settings = new Settings();
        Assert.False(settings.DeviceSwitching.PickerShowAllAvailableDevices);
        Assert.True(CliConfigManager.TryGet(settings, key, out string initial, out _));
        Assert.Equal("false", initial);
        Assert.True(CliConfigManager.TrySet(settings, key, "true", out _));
        string json = System.Text.Json.JsonSerializer.Serialize(settings.Clone(), SettingsJson.Options);
        Settings imported = System.Text.Json.JsonSerializer.Deserialize<Settings>(json, SettingsJson.ImportOptions)!;
        Assert.True(CliConfigManager.TryGet(imported, key, out string actual, out _));
        Assert.Equal("true", actual);
        Assert.False(CliConfigManager.TrySet(imported, key, "not-a-bool", out _));
        Assert.True(imported.DeviceSwitching.PickerShowAllAvailableDevices);
    }

    [Fact]
    public void QuickDevicePickerHotkey_RoundTripsThroughConfigCloneAndJson_AndCanBeCleared()
    {
        const string key = "quick-device-picker-hotkey";
        var settings = new Settings();
        Assert.Empty(settings.Hotkeys.App.QuickDevicePicker);
        Assert.True(CliConfigManager.TrySet(settings, key, "Ctrl+Alt+D", out _));
        string json = System.Text.Json.JsonSerializer.Serialize(settings.Clone(), SettingsJson.Options);
        Settings imported = System.Text.Json.JsonSerializer.Deserialize<Settings>(json, SettingsJson.ImportOptions)!;
        Assert.True(CliConfigManager.TryGet(imported, key, out string binding, out _));
        Assert.Equal("Ctrl+Alt+D", binding);
        Assert.False(CliConfigManager.TrySet(imported, key, "NotAKey", out _));
        Assert.Equal("Ctrl+Alt+D", imported.Hotkeys.App.QuickDevicePicker);
        Assert.True(CliConfigManager.TrySet(imported, key, "", out _));
        Assert.Empty(imported.Hotkeys.App.QuickDevicePicker);
    }

    [Fact]
    public void CheckForUpdates_DefaultsOff_AndSurvivesCliJsonAndClone()
    {
        var settings = new Settings();
        Assert.True(CliConfigManager.TryGet(settings, "check-for-updates", out string initial, out _));
        Assert.Equal("false", initial);
        Assert.True(CliConfigManager.TrySet(settings, "check-for-updates", "true", out _));
        string json = System.Text.Json.JsonSerializer.Serialize(settings.Clone(), SettingsJson.Options);
        Settings imported = System.Text.Json.JsonSerializer.Deserialize<Settings>(json, SettingsJson.ImportOptions)!;
        Assert.True(imported.Updates.CheckAutomatically);
        Assert.False(CliConfigManager.TrySet(imported, "check-for-updates", "maybe", out _));
        Assert.True(imported.Updates.CheckAutomatically);
        Assert.True(CliConfigManager.TrySet(imported, "check-for-updates", "false", out _));
        Assert.False(imported.Updates.CheckAutomatically);
    }

    [Theory]
    [InlineData("preserve-audio-levels", "PreserveAudioLevels")]
    [InlineData("keep-mute-state-when-switching", "KeepMuteStateWhenSwitching")]
    [InlineData("bluetooth-reconnect-enabled", "BluetoothReconnectEnabled")]
    [InlineData("fallback-output", "Output", false)]
    [InlineData("fallback-input", "Input", false)]
    [InlineData("fallback-communications", "IncludeCommunications", false)]
    [InlineData("fallback-return", "ReturnOnReconnect", false)]
    [InlineData("fallback-skip-recording", "SkipWhileRecording")]
    public void DeviceSwitchingOptions_CliJsonAndClone_UseDeviceSwitchingSection(string key, string property, bool enabled = true)
    {
        var settings = new Settings();
        Assert.True(CliConfigManager.TryGet(settings, key, out string initial, out _));
        Assert.Equal(enabled ? "true" : "false", initial);
        string edited = enabled ? "false" : "true";
        Assert.True(CliConfigManager.TrySet(settings, key, edited, out _));

        string json = System.Text.Json.JsonSerializer.Serialize(settings.Clone(), SettingsJson.Options);
        using var document = System.Text.Json.JsonDocument.Parse(json);
        var switching = document.RootElement.GetProperty("DeviceSwitching");
        var section = key.StartsWith("fallback-", StringComparison.Ordinal) ? switching.GetProperty("Fallback") : switching;
        Assert.Equal(!enabled, section.GetProperty(property).GetBoolean());
        Assert.False(document.RootElement.TryGetProperty("Miscellaneous", out _));
        Assert.False(document.RootElement.GetProperty("App").TryGetProperty(property, out _));

        Settings imported = System.Text.Json.JsonSerializer.Deserialize<Settings>(json, SettingsJson.ImportOptions)!;
        Assert.True(CliConfigManager.TryGet(imported, key, out string value, out _));
        Assert.Equal(edited, value);
        Assert.False(CliConfigManager.TrySet(imported, key, "maybe", out _));
        Assert.True(CliConfigManager.TryGet(imported, key, out value, out _));
        Assert.Equal(edited, value);
    }

    [Fact]
    public void TrySetThenGet_AutoSaveEnabled_RoundTrips()
    {
        var settings = new Settings();

        bool updated = CliConfigManager.TrySet(settings, "auto-save-enabled", "true", out string? setError);
        bool found = CliConfigManager.TryGet(settings, "auto-save-enabled", out string value, out string? getError);

        Assert.True(updated);
        Assert.Null(setError);
        Assert.True(found);
        Assert.Null(getError);
        Assert.True(settings.App.AutoSaveEnabled);
        Assert.Equal("true", value);
    }

    [Fact]
    public void TrySetThenGet_PlayAppSounds_RoundTrips()
    {
        var settings = new Settings();

        bool updated = CliConfigManager.TrySet(settings, "play-app-sounds", "false", out string? setError);
        bool found = CliConfigManager.TryGet(settings, "play-app-sounds", out string value, out string? getError);

        Assert.True(updated);
        Assert.Null(setError);
        Assert.True(found);
        Assert.Null(getError);
        Assert.False(settings.App.PlayAppSounds);
        Assert.Equal("false", value);
    }

    [Theory]
    [InlineData("output-reverse-switch-hotkey", "Ctrl+Alt+Shift+O")]
    [InlineData("input-reverse-switch-hotkey", "Ctrl+Alt+Shift+I")]
    [InlineData("listen-to-input-hotkey", "Ctrl+Alt+L")]
    [InlineData("show-current-track-hotkey", "Ctrl+Alt+Y")]
    [InlineData("master-volume-up-hotkey", "Ctrl+Alt+PageUp")]
    [InlineData("listen-monitor-output-device-id", "{0.0.0.00000000}.\"listen-target\"")]
    [InlineData("listen-monitor-output-device-name", "Desk Speakers")]
    public void TrySetThenGet_StringKeys_RoundTrips(string key, string expected)
    {
        var settings = new Settings();
        bool updated = CliConfigManager.TrySet(settings, key, expected, out string? setError);
        bool found = CliConfigManager.TryGet(settings, key, out string value, out string? getError);

        Assert.True(updated);
        Assert.Null(setError);
        Assert.True(found);
        Assert.Null(getError);
        Assert.Equal(expected, value);
    }

    [Fact]
    public void TrySetThenGet_ScheduleTimeZone_DefaultsToAutoAndRoundTripsExplicitOrAuto()
    {
        var settings = new Settings();
        Assert.Equal(string.Empty, settings.Routines.DefaultTimeZoneId);
        Assert.True(CliConfigManager.TryGet(settings, "schedule-timezone", out string initialValue, out string? initialError));
        Assert.Null(initialError);
        Assert.Equal("auto", initialValue);

        string expected = TimeZoneInfo.Local.Id;
        bool updated = CliConfigManager.TrySet(settings, "schedule-timezone", expected, out string? setError);
        bool found = CliConfigManager.TryGet(settings, "schedule-timezone", out string value, out string? getError);

        Assert.True(updated);
        Assert.Null(setError);
        Assert.True(found);
        Assert.Null(getError);
        Assert.Equal(expected, value);

        Assert.True(CliConfigManager.TrySet(settings, "schedule-timezone", "auto", out string? resetError));
        Assert.Null(resetError);
        Assert.Equal(string.Empty, settings.Routines.DefaultTimeZoneId);
        Assert.True(CliConfigManager.TryGet(settings, "schedule-timezone", out string autoValue, out _));
        Assert.Equal("auto", autoValue);
    }

    [Fact]
    public void TrySet_ScheduleTimeZone_InvalidTimeZone_ReturnsError()
    {
        var settings = new Settings();
        const string invalidTimeZone = "InvalidTimeZone";

        bool updated = CliConfigManager.TrySet(settings, "schedule-timezone", invalidTimeZone, out string? setError);

        Assert.False(updated);
        Assert.NotNull(setError);
        Assert.Contains("Invalid time zone", setError, StringComparison.Ordinal);
    }

    [Fact]
    public void TrySetThenGet_OutputSwitchRoles_RoundTripsCanonicalSubset()
    {
        var settings = new Settings();

        bool updated = CliConfigManager.TrySet(settings, "output-switch-roles", "console,multimedia", out string? setError);
        bool found = CliConfigManager.TryGet(settings, "output-switch-roles", out string value, out string? getError);

        Assert.True(updated);
        Assert.Null(setError);
        Assert.True(found);
        Assert.Null(getError);
        Assert.Equal(["Multimedia", "Console"], settings.DeviceSwitching.Output.SwitchRoles);
        Assert.Equal("Multimedia,Console", value);
    }

    [Fact]
    public void TrySet_InputSwitchRoles_All_RestoresDefaultRoles()
    {
        var settings = new Settings
        {
            DeviceSwitching = new DeviceSwitchingSettings
            {
                Input = new DeviceSwitchingInputSettings
                {
                    SwitchRoles = ["Console"]
                }
            }
        };

        bool updated = CliConfigManager.TrySet(settings, "input-switch-roles", "all", out string? error);

        Assert.True(updated);
        Assert.Null(error);
        Assert.Equal(["Multimedia", "Communications", "Console"], settings.DeviceSwitching.Input.SwitchRoles);
    }

    [Fact]
    public void TrySet_SwitchRoles_InvalidValue_ReturnsError()
    {
        var settings = new Settings();

        bool updated = CliConfigManager.TrySet(settings, "output-switch-roles", "console,game", out string? error);

        Assert.False(updated);
        Assert.NotNull(error);
    }

    [Fact]
    public void TrySet_Hotkey_ReservedShortcut_ReturnsError()
    {
        var settings = new Settings();

        bool updated = CliConfigManager.TrySet(settings, "toggle-app-visibility-hotkey", "Win+S", out string? error);

        Assert.False(updated);
        Assert.Equal("Ctrl+Alt+H", settings.Hotkeys.App.ToggleAppVisibility);
        Assert.Equal("show/hide app hotkey uses reserved Windows shortcut 'Win+S'.", error);
    }

    [Fact]
    public void TrySet_MasterVolumeStepPercent_ValidValue_UpdatesSetting()
    {
        var settings = new Settings();

        bool updated = CliConfigManager.TrySet(settings, "master-volume-step-percent", "7", out string? error);

        Assert.True(updated);
        Assert.Null(error);
        Assert.Equal(7, settings.Hotkeys.Volume.MasterVolumeStepPercent);
    }

    [Fact]
    public void TrySet_MicVolumeStepPercent_InvalidValue_ReturnsError()
    {
        var settings = new Settings();

        bool updated = CliConfigManager.TrySet(settings, "mic-volume-step-percent", "0", out string? error);

        Assert.False(updated);
        Assert.NotNull(error);
    }

    [Fact]
    public void TryGet_LogLevel_ReturnsConfiguredValue()
    {
        var settings = new Settings
        {
            Diagnostics = new() { LogLevel = "Warning" }
        };

        bool found = CliConfigManager.TryGet(settings, "log-level", out string value, out string? error);

        Assert.True(found);
        Assert.Null(error);
        Assert.Equal("Warning", value);
    }

    [Fact]
    public void TrySet_LogLevel_None_UpdatesSetting()
    {
        var settings = new Settings();

        bool updated = CliConfigManager.TrySet(settings, "log-level", "none", out string? error);

        Assert.True(updated);
        Assert.Null(error);
        Assert.Equal("None", settings.Diagnostics.LogLevel);
    }

    [Fact]
    public void TrySet_LogLevel_InvalidValue_ReturnsError()
    {
        var settings = new Settings();

        bool updated = CliConfigManager.TrySet(settings, "log-level", "verbose", out string? error);

        Assert.False(updated);
        Assert.NotNull(error);
    }

    [Fact]
    public void TrySetThenGet_RedactLogContent_RoundTrips()
    {
        var settings = new Settings();

        bool updated = CliConfigManager.TrySet(settings, "redact-log-content", "false", out string? setError);
        bool found = CliConfigManager.TryGet(settings, "redact-log-content", out string value, out string? getError);

        Assert.True(updated);
        Assert.Null(setError);
        Assert.True(found);
        Assert.Null(getError);
        Assert.Equal("false", value);
        Assert.False(settings.Diagnostics.RedactLogContent);
    }

    [Fact]
    public void TrySet_RedactLogContent_InvalidValue_ReturnsError()
    {
        var settings = new Settings();

        bool updated = CliConfigManager.TrySet(settings, "redact-log-content", "sometimes", out string? error);

        Assert.False(updated);
        Assert.NotNull(error);
    }

    [Fact]
    public void TryGet_OverlayPosition_ReturnsConfiguredValue()
    {
        var settings = new Settings
        {
            Overlay = new OverlaySettings { Position = OverlayPosition.TopCenter },
        };

        bool found = CliConfigManager.TryGet(settings, "overlay-position", out string value, out string? error);

        Assert.True(found);
        Assert.Null(error);
        Assert.Equal("TopCenter", value);
    }

    [Fact]
    public void TrySet_OverlayPosition_ValidValue_UpdatesSetting()
    {
        var settings = new Settings();

        bool updated = CliConfigManager.TrySet(settings, "overlay-position", "center", out string? error);

        Assert.True(updated);
        Assert.Null(error);
        Assert.Equal(OverlayPosition.Center, settings.Overlay.Position);
    }

    [Fact]
    public void TrySet_OverlayPosition_InvalidValue_ReturnsError()
    {
        var settings = new Settings();

        bool updated = CliConfigManager.TrySet(settings, "overlay-position", "middle-right", out string? error);

        Assert.False(updated);
        Assert.NotNull(error);
    }

    [Fact]
    public void TrySetThenGet_OverlayEnabled_RoundTrips()
    {
        var settings = new Settings();

        bool updated = CliConfigManager.TrySet(settings, "overlay-enabled", "false", out string? setError);
        bool found = CliConfigManager.TryGet(settings, "overlay-enabled", out string value, out string? getError);

        Assert.True(updated);
        Assert.Null(setError);
        Assert.True(found);
        Assert.Null(getError);
        Assert.Equal("false", value);
        Assert.False(settings.Overlay.Enabled);
    }

    [Fact]
    public void TrySet_OverlayEnabled_InvalidValue_ReturnsError()
    {
        var settings = new Settings();

        bool updated = CliConfigManager.TrySet(settings, "overlay-enabled", "maybe", out string? error);

        Assert.False(updated);
        Assert.NotNull(error);
    }

    [Fact]
    public void TrySet_OverlayDuration_ValidValue_UpdatesSetting()
    {
        var settings = new Settings();

        bool updated = CliConfigManager.TrySet(settings, "overlay-duration-seconds", "3.75", out string? error);

        Assert.True(updated);
        Assert.Null(error);
        Assert.Equal(3.75, settings.Overlay.DurationSeconds, 3);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("0.4")]
    [InlineData("10.1")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    public void TrySet_OverlayDuration_InvalidValue_ReturnsError(string value)
    {
        var settings = new Settings();

        bool updated = CliConfigManager.TrySet(settings, "overlay-duration-seconds", value, out string? error);

        Assert.False(updated);
        Assert.NotNull(error);
    }

    [Fact]
    public void TrySetThenGet_BluetoothReconnectEnabled_RoundTrips()
    {
        var settings = new Settings();

        bool updated = CliConfigManager.TrySet(settings, "bluetooth-reconnect-enabled", "false", out string? setError);
        bool found = CliConfigManager.TryGet(settings, "bluetooth-reconnect-enabled", out string value, out string? getError);

        Assert.True(updated);
        Assert.Null(setError);
        Assert.True(found);
        Assert.Null(getError);
        Assert.Equal("false", value);
        Assert.False(settings.DeviceSwitching.BluetoothReconnectEnabled);
    }

    [Fact]
    public void TrySetThenGet_StartInTray_RoundTripsAndRejectsInvalidValues()
    {
        var settings = new Settings();

        Assert.True(CliConfigManager.TryGet(settings, "start-in-tray", out string defaultValue, out string? defaultError));
        Assert.Null(defaultError);
        Assert.Equal("WindowsStartupOnly", defaultValue);

        foreach (StartupTrayBehavior expected in Enum.GetValues<StartupTrayBehavior>())
        {
            Assert.True(CliConfigManager.TrySet(settings, "start-in-tray", expected.ToString(), out string? setError));
            Assert.Null(setError);
            Assert.True(CliConfigManager.TryGet(settings, "start-in-tray", out string value, out string? getError));
            Assert.Null(getError);
            Assert.Equal(expected.ToString(), value);
            Assert.Equal(expected, settings.Startup.StartInTray);
        }

        Assert.False(CliConfigManager.TrySet(settings, "start-in-tray", "sometimes", out string? invalidError));
        Assert.Contains("WindowsStartupOnly|Always|Never", invalidError, StringComparison.Ordinal);
    }

    [Fact]
    public void TrySetThenGet_CloseButtonBehavior_RoundTripsAndRejectsInvalidValues()
    {
        var settings = new Settings();

        Assert.True(CliConfigManager.TryGet(settings, "close-button-behavior", out string defaultValue, out string? defaultError));
        Assert.Null(defaultError);
        Assert.Equal("Exit", defaultValue);

        foreach (CloseButtonBehavior expected in Enum.GetValues<CloseButtonBehavior>())
        {
            Assert.True(CliConfigManager.TrySet(settings, "close-button-behavior", expected.ToString(), out string? setError));
            Assert.Null(setError);
            Assert.True(CliConfigManager.TryGet(settings, "close-button-behavior", out string value, out string? getError));
            Assert.Null(getError);
            Assert.Equal(expected.ToString(), value);
            Assert.Equal(expected, settings.App.CloseButtonBehavior);
        }

        Assert.False(CliConfigManager.TrySet(settings, "close-button-behavior", "minimize", out string? invalidError));
        Assert.Contains("Exit|HideToTray", invalidError, StringComparison.Ordinal);
    }

    [Fact]
    public void TrySetThenGet_TrayLeftClickAction_RoundTripsAndRejectsInvalidValues()
    {
        var settings = new Settings();

        Assert.True(CliConfigManager.TryGet(settings, "tray-left-click-action", out string defaultValue, out string? defaultError));
        Assert.Null(defaultError);
        Assert.Equal("ToggleWindow", defaultValue);

        foreach (TrayLeftClickAction expected in Enum.GetValues<TrayLeftClickAction>())
        {
            Assert.True(CliConfigManager.TrySet(settings, "tray-left-click-action", expected.ToString(), out string? setError));
            Assert.Null(setError);
            Assert.True(CliConfigManager.TryGet(settings, "tray-left-click-action", out string value, out string? getError));
            Assert.Null(getError);
            Assert.Equal(expected.ToString(), value);
            Assert.Equal(expected, settings.App.TrayLeftClickAction);
        }

        Assert.False(CliConfigManager.TrySet(settings, "tray-left-click-action", "mute", out string? invalidError));
        Assert.Contains("None|QuickMixer|QuickDevicePicker|ToggleWindow|SwitchOutput|SwitchInput|MuteOutput|MuteMic|Deafen", invalidError, StringComparison.Ordinal);
    }

    [Fact]
    public void TrySetThenGet_TrayDoubleClickAction_RoundTripsAndRejectsInvalidValues()
    {
        var settings = new Settings();

        Assert.True(CliConfigManager.TryGet(settings, "tray-double-click-action", out string defaultValue, out string? defaultError));
        Assert.Null(defaultError);
        Assert.Equal("None", defaultValue);

        foreach (TrayLeftClickAction expected in Enum.GetValues<TrayLeftClickAction>())
        {
            Assert.True(CliConfigManager.TrySet(settings, "tray-double-click-action", expected.ToString(), out string? setError));
            Assert.Null(setError);
            Assert.True(CliConfigManager.TryGet(settings, "tray-double-click-action", out string value, out string? getError));
            Assert.Null(getError);
            Assert.Equal(expected.ToString(), value);
            Assert.Equal(expected, settings.App.TrayDoubleClickAction);
        }

        Assert.False(CliConfigManager.TrySet(settings, "tray-double-click-action", "mute", out string? invalidError));
        Assert.Contains("None|QuickMixer|QuickDevicePicker|ToggleWindow|SwitchOutput|SwitchInput|MuteOutput|MuteMic|Deafen", invalidError, StringComparison.Ordinal);
    }

    [Fact]
    public void TrySetThenGet_TrayMiddleClickAction_RoundTripsAndRejectsInvalidValues()
    {
        var settings = new Settings();

        Assert.True(CliConfigManager.TryGet(settings, "tray-middle-click-action", out string defaultValue, out string? defaultError));
        Assert.Null(defaultError);
        Assert.Equal("None", defaultValue);

        foreach (TrayLeftClickAction expected in Enum.GetValues<TrayLeftClickAction>())
        {
            Assert.True(CliConfigManager.TrySet(settings, "tray-middle-click-action", expected.ToString(), out string? setError));
            Assert.Null(setError);
            Assert.True(CliConfigManager.TryGet(settings, "tray-middle-click-action", out string value, out string? getError));
            Assert.Null(getError);
            Assert.Equal(expected.ToString(), value);
            Assert.Equal(expected, settings.App.TrayMiddleClickAction);
        }

        Assert.False(CliConfigManager.TrySet(settings, "tray-middle-click-action", "mute", out string? invalidError));
        Assert.Contains("None|QuickMixer|QuickDevicePicker|ToggleWindow|SwitchOutput|SwitchInput|MuteOutput|MuteMic|Deafen", invalidError, StringComparison.Ordinal);
    }

    [Fact]
    public void TrySetThenGet_MinimizeButtonBehavior_RoundTripsAndRejectsInvalidValues()
    {
        var settings = new Settings();

        Assert.True(CliConfigManager.TryGet(settings, "minimize-button-behavior", out string defaultValue, out string? defaultError));
        Assert.Null(defaultError);
        Assert.Equal("HideToTray", defaultValue);

        foreach (MinimizeButtonBehavior expected in Enum.GetValues<MinimizeButtonBehavior>())
        {
            Assert.True(CliConfigManager.TrySet(settings, "minimize-button-behavior", expected.ToString(), out string? setError));
            Assert.Null(setError);
            Assert.True(CliConfigManager.TryGet(settings, "minimize-button-behavior", out string value, out string? getError));
            Assert.Null(getError);
            Assert.Equal(expected.ToString(), value);
            Assert.Equal(expected, settings.App.MinimizeButtonBehavior);
        }

        Assert.False(CliConfigManager.TrySet(settings, "minimize-button-behavior", "exit", out string? invalidError));
        Assert.Contains("HideToTray|MinimizeToTaskbar", invalidError, StringComparison.Ordinal);
    }

    [Fact]
    public void TrySetThenGet_OverlayOptions_RoundTripAndRejectInvalidValues()
    {
        var settings = new Settings();

        Assert.True(CliConfigManager.TryGet(settings, "overlay-monitor", out string defaultMonitor, out string? monitorErr));
        Assert.Null(monitorErr);
        Assert.Equal("Cursor", defaultMonitor);
        Assert.True(CliConfigManager.TryGet(settings, "overlay-hotplug-enabled", out string defaultHotplug, out string? hotplugErr));
        Assert.Null(hotplugErr);
        Assert.Equal("true", defaultHotplug);

        foreach (OverlayMonitorMode expected in Enum.GetValues<OverlayMonitorMode>())
        {
            Assert.True(CliConfigManager.TrySet(settings, "overlay-monitor", expected.ToString(), out string? setError));
            Assert.Null(setError);
            Assert.Equal(expected, settings.Overlay.MonitorMode);
        }

        Assert.False(CliConfigManager.TrySet(settings, "overlay-monitor", "secondary", out string? invalidMonitorError));
        Assert.Contains("Cursor|ActiveWindow|Primary", invalidMonitorError, StringComparison.Ordinal);

        Assert.True(CliConfigManager.TrySet(settings, "overlay-hotplug-enabled", "false", out string? setHotplugError));
        Assert.Null(setHotplugError);
        Assert.False(settings.Overlay.ShowDeviceHotplugOverlays);

        const string routingCheck = "overlay-check-routing-after-switch";
        Assert.True(CliConfigManager.TryGet(settings, routingCheck, out string initial, out _));
        Assert.Equal("false", initial);
        Assert.True(CliConfigManager.TrySet(settings, routingCheck, "true", out _));
        Assert.False(CliConfigManager.TrySet(settings, routingCheck, "maybe", out _));
        Assert.True(settings.Overlay.CheckRoutingAfterSwitch);
    }

    [Fact]
    public void TrySetThenGet_SuppressDeviceStartupWarnings_RoundTrips()
    {
        var settings = new Settings();

        bool updated = CliConfigManager.TrySet(settings, "suppress-device-startup-warnings", "true", out string? setError);
        bool found = CliConfigManager.TryGet(settings, "suppress-device-startup-warnings", out string value, out string? getError);

        Assert.True(updated);
        Assert.Null(setError);
        Assert.True(found);
        Assert.Null(getError);
        Assert.Equal("true", value);
        Assert.True(settings.Startup.SuppressDeviceWarnings);
    }

    [Fact]
    public void TrySetThenGet_GenerateDeviceReferenceFile_RoundTrips()
    {
        var settings = new Settings();

        bool updated = CliConfigManager.TrySet(settings, "generate-device-reference-file", "true", out string? setError);
        bool found = CliConfigManager.TryGet(settings, "generate-device-reference-file", out string value, out string? getError);

        Assert.True(updated);
        Assert.Null(setError);
        Assert.True(found);
        Assert.Null(getError);
        Assert.Equal("true", value);
        Assert.Equal(DeviceReferenceFileMode.Plaintext, settings.Diagnostics.DeviceReferenceFileMode);
    }

    [Fact]
    public void TrySetThenGet_GenerateDeviceReferenceFile_HashedMode_RoundTrips()
    {
        var settings = new Settings();

        bool updated = CliConfigManager.TrySet(settings, "generate-device-reference-file", "hashed", out string? setError);
        bool found = CliConfigManager.TryGet(settings, "generate-device-reference-file", out string value, out string? getError);

        Assert.True(updated);
        Assert.Null(setError);
        Assert.True(found);
        Assert.Null(getError);
        Assert.Equal("hashed", value);
        Assert.Equal(DeviceReferenceFileMode.Hashed, settings.Diagnostics.DeviceReferenceFileMode);
    }

    [Fact]
    public void TrySet_GenerateDeviceReferenceFile_InvalidValue_ReturnsError()
    {
        var settings = new Settings();

        bool updated = CliConfigManager.TrySet(settings, "generate-device-reference-file", "maybe", out string? error);

        Assert.False(updated);
        Assert.NotNull(error);
    }

    [Theory]
    [InlineData("bluetooth-reconnect-max-attempts", "2")]
    [InlineData("bluetooth-reconnect-attempt-timeout-ms", "1400")]
    [InlineData("bluetooth-reconnect-cooldown-ms", "1500")]
    [InlineData("bluetooth-reconnect-only-likely", "false")]
    [InlineData("bluetooth-reconnect-cached-endpoint-probe-attempts", "5")]
    [InlineData("bluetooth-reconnect-cached-endpoint-probe-delay-ms", "150")]
    [InlineData("steam-big-picture-monitor-debounce-ms", "200")]
    [InlineData("steam-big-picture-confirmation-delay-ms", "800")]
    public void TrySetThenGet_AdvancedTuningConfigKeys_RoundTrip(string key, string expected)
    {
        var settings = new Settings();

        bool updated = CliConfigManager.TrySet(settings, key, expected, out string? setError);
        bool found = CliConfigManager.TryGet(settings, key, out string value, out string? getError);

        Assert.True(updated);
        Assert.Null(setError);
        Assert.True(found);
        Assert.Null(getError);
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("theme", "999")]
    [InlineData("theme", "-1")]
    [InlineData("theme", "0")]
    [InlineData("theme", "Light,Dark")]
    [InlineData("log-level", "999")]
    [InlineData("log-level", "-1")]
    [InlineData("overlay-position", "999")]
    [InlineData("overlay-position", "TopLeft,BottomRight")]
    public void TrySet_EnumKeys_RejectsNumericAndUndefinedValues(string key, string rawValue)
    {
        var settings = new Settings();

        bool updated = CliConfigManager.TrySet(settings, key, rawValue, out string? error);

        Assert.False(updated);
        Assert.NotNull(error);
    }

    [Fact]
    public void TrySetThenGet_MidiPortFilters_NormalizeRoundTripAndClear()
    {
        var settings = new Settings();

        Assert.True(CliConfigManager.TryGet(settings, "midi-included-ports", out string initialInclude, out _));
        Assert.Equal(string.Empty, initialInclude);
        Assert.True(CliConfigManager.TryGet(settings, "midi-excluded-ports", out string initialExclude, out _));
        Assert.Equal(string.Empty, initialExclude);

        Assert.True(CliConfigManager.TrySet(settings, "midi-included-ports", " nanoKONTROL2 , X-Touch , nanokontrol2 ", out string? err1));
        Assert.Null(err1);
        Assert.Equal(["nanoKONTROL2", "X-Touch"], settings.Midi.IncludedPorts);
        Assert.True(CliConfigManager.TryGet(settings, "midi-included-ports", out string includeValue, out _));
        Assert.Equal("nanoKONTROL2, X-Touch", includeValue);

        Assert.True(CliConfigManager.TrySet(settings, "midi-excluded-ports", "KeyLab, LoopBe", out string? err2));
        Assert.Null(err2);
        Assert.Equal(["KeyLab", "LoopBe"], settings.Midi.ExcludedPorts);
        Assert.True(CliConfigManager.TryGet(settings, "midi-excluded-ports", out string excludeValue, out _));
        Assert.Equal("KeyLab, LoopBe", excludeValue);

        // Clearing with empty string removes all patterns
        Assert.True(CliConfigManager.TrySet(settings, "midi-included-ports", "", out _));
        Assert.Empty(settings.Midi.IncludedPorts);
        Assert.True(CliConfigManager.TrySet(settings, "midi-excluded-ports", "   ", out _));
        Assert.Empty(settings.Midi.ExcludedPorts);
    }

    [Fact]
    public void TrySetThenGet_MidiVolumeControls_RoundTripsValidatesAndBlocksConflicts()
    {
        var settings = new Settings();
        Assert.True(CliConfigManager.TryGet(settings, "midi-volume-controls", out string initial, out _));
        Assert.Equal("[]", initial);

        const string validJson = """[{"Control":"Ch1:CC7","TargetKind":"MasterOutput"},{"Control":"Midi:Ch2:CC21","TargetKind":"Application","TargetAppName":"Spotify.exe","Mode":"RelativeSignBit","RelativeStepPercent":2.5}]""";
        Assert.True(CliConfigManager.TrySet(settings, "midi-volume-controls", validJson, out string? setError));
        Assert.Null(setError);
        Assert.Equal(2, settings.Midi.VolumeControls.Count);
        Assert.Equal("Midi:Ch1:CC7", settings.Midi.VolumeControls[0].Control);
        Assert.Equal(MidiVolumeControlMode.Absolute, settings.Midi.VolumeControls[0].Mode);
        Assert.Equal("Midi:Ch2:CC21", settings.Midi.VolumeControls[1].Control);
        Assert.Equal("Spotify", settings.Midi.VolumeControls[1].TargetAppName);
        Assert.Equal(MidiVolumeControlMode.RelativeSignBit, settings.Midi.VolumeControls[1].Mode);
        Assert.Equal(2.5f, settings.Midi.VolumeControls[1].RelativeStepPercent);

        // Round-trip via TryGet -> TrySet
        Assert.True(CliConfigManager.TryGet(settings, "midi-volume-controls", out string serialized, out _));
        var roundTripped = new Settings();
        Assert.True(CliConfigManager.TrySet(roundTripped, "midi-volume-controls", serialized, out string? rtError));
        Assert.Null(rtError);
        Assert.Equal(2, roundTripped.Midi.VolumeControls.Count);
        Assert.Equal(MidiVolumeControlMode.RelativeSignBit, roundTripped.Midi.VolumeControls[1].Mode);

        // Clear with [] and empty value
        Assert.True(CliConfigManager.TrySet(settings, "midi-volume-controls", "[]", out _));
        Assert.Empty(settings.Midi.VolumeControls);
        Assert.True(CliConfigManager.TrySet(roundTripped, "midi-volume-controls", "", out _));
        Assert.Empty(roundTripped.Midi.VolumeControls);

        // Reject malformed JSON, unknown properties, null entries, and out-of-range values
        Assert.False(CliConfigManager.TrySet(settings, "midi-volume-controls", "{not-an-array}", out _));
        Assert.False(CliConfigManager.TrySet(settings, "midi-volume-controls", """[{"Control":"Midi:Ch1:CC7","UnknownProp":1}]""", out _));
        Assert.False(CliConfigManager.TrySet(settings, "midi-volume-controls", "[null]", out _));
        Assert.False(CliConfigManager.TrySet(settings, "midi-volume-controls", """[{"Control":"Midi:Ch1:CC7","RelativeStepPercent":50}]""", out _));
        Assert.False(CliConfigManager.TrySet(settings, "midi-volume-controls", """[{"Control":"Midi:Ch1:CC7","MaxPercent":150}]""", out _));
        Assert.False(CliConfigManager.TrySet(settings, "midi-volume-controls", """[{"Control":"Midi:Ch1:CC7","Mode":"BogusMode"}]""", out _));

        // Full config-mutation pipeline rejects MIDI button/fader CC conflict and missing TargetAppName
        var withTrigger = new Settings();
        withTrigger.Hotkeys.Mute.Mic = "Midi:Ch1:CC7";
        var conflictCandidate = withTrigger.Clone();
        Assert.False(CliConfigTransferOperation.TryApplyConfigSet(
            withTrigger,
            conflictCandidate,
            "midi-volume-controls",
            """[{"Control":"Midi:Ch1:CC7","TargetKind":"MasterOutput"}]""",
            out string? conflictError));
        Assert.NotNull(conflictError);
        Assert.Contains("Duplicate hotkey", conflictError, StringComparison.OrdinalIgnoreCase);

        var missingAppCandidate = new Settings();
        Assert.False(CliConfigTransferOperation.TryApplyConfigSet(
            new Settings(),
            missingAppCandidate,
            "midi-volume-controls",
            """[{"Control":"Midi:Ch1:CC7","TargetKind":"Application"}]""",
            out string? appError));
        Assert.NotNull(appError);
        Assert.Contains("no app process name", appError, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EnumConfigKeysExposeAllowedValuesInKeyMetadata_AndLiveValidationRejectsInvalidDefaultTimeZone()
    {
        IReadOnlyList<CliKeyMetadata> metadata = CliConfigManager.GetKeyMetadata();
        CliKeyMetadata theme = Assert.Single(metadata, static entry => entry.Key == "theme");
        Assert.Equal("System|Light|Dark", theme.Range);
        CliKeyMetadata trayLeft = Assert.Single(metadata, static entry => entry.Key == "tray-left-click-action");
        Assert.Contains("QuickMixer", trayLeft.Range, StringComparison.Ordinal);
        CliKeyMetadata logLevel = Assert.Single(metadata, static entry => entry.Key == "log-level");
        Assert.Contains("Warning", logLevel.Range, StringComparison.Ordinal);

        var settings = new Settings();
        settings.Routines.DefaultTimeZoneId = "Invalid/Not_A_Windows_TZ";
        SettingsDiagnosticsResult diagnostics = SettingsValidationService.EvaluateDiagnostics(settings, [], [], includeDeviceAvailability: false);
        Assert.Contains(diagnostics.Warnings, static warning => warning.Code == "invalid-routine-default-timezone" && warning.IsBlocking);
    }

    [Fact]
    public void TrySet_GamepadAndMidiHotkeys_NormalizesAliasesToCanonicalTokens()
    {
        var settings = new Settings();

        Assert.True(CliConfigManager.TrySet(settings, "mute-mic-hotkey", "Gamepad:Cross+L1", out string? err1));
        Assert.Null(err1);
        Assert.Equal("Gamepad:LB+A", settings.Hotkeys.Mute.Mic);

        Assert.True(CliConfigManager.TrySet(settings, "deafen-hotkey", "Gamepad:LeftPaddle+Share", out string? err2));
        Assert.Null(err2);
        Assert.Equal("Gamepad:Back+L4", settings.Hotkeys.Mute.Deafen);

        Assert.True(CliConfigManager.TrySet(settings, "mute-sound-hotkey", "Midi:note36", out string? err3));
        Assert.Null(err3);
        Assert.Equal("Midi:Any:Note36", settings.Hotkeys.Mute.Sound);
    }
}
