using AudioPilot.Cli;
using AudioPilot.CliHost;
using AudioPilot.Constants;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Cli;

[Collection("RuntimeTuningConfigIsolation")]
public sealed class AdvancedTuningTests : IDisposable
{
    private readonly IReadOnlyList<CliKeyMetadata> _original = CliRuntimeManager.GetKeyMetadata();

    public void Dispose()
    {
        foreach (var entry in _original)
            Assert.True(CliRuntimeManager.TrySet(entry.Key, entry.CurrentValue!, out _));
    }

    [Fact]
    public void ResetRestoresOneOrAllBaselinesWithoutSavingOrChangingUnrelatedOverrides()
    {
        var settings = new Settings();
        settings.AdvancedTuning.AutoSaveDebounceMs = 1220;
        settings.AdvancedTuning.BluetoothReconnect.OnlyLikelyBluetoothEndpoints = false;
        var baseline = new AdvancedTuningState();
        baseline.Apply(settings.AdvancedTuning);
        var expected = CliRuntimeManager.GetKeyMetadata();
        Assert.True(CliRuntimeManager.TrySet("auto-save-debounce-ms", "251", out _));
        Assert.True(CliRuntimeManager.TrySet("bluetooth-reconnect-only-likely", "true", out _));
        Assert.True(CliRuntimeManager.TrySet("hotplug-refresh-debounce-ms", "1999", out _));
        Assert.Equal(0, CliRuntimeManager.Reset("missing", settings).Count);
        Assert.Equal(251, RuntimeTuningConfig.AutoSaveDebounceMs);
        var (singleCount, restoredValue, singleError) = CliRuntimeManager.Reset("AUTO-SAVE-DEBOUNCE-MS", settings);
        Assert.Null(singleError);
        Assert.Equal("1220", restoredValue);
        Assert.Equal(1, singleCount);
        Assert.Equal(1999, RuntimeTuningConfig.HotplugRefreshDebounceMs);
        Assert.True(BluetoothReconnectRuntimeConfig.OnlyLikelyBluetoothEndpoints);
        var (temporaryCount, _, temporaryError) = CliRuntimeManager.Reset("hotplug-refresh-debounce-ms", settings);
        Assert.Equal(AppConstants.Timing.HotplugRefreshDebounceMs, RuntimeTuningConfig.HotplugRefreshDebounceMs);
        Assert.Null(temporaryError);
        Assert.Equal(1, temporaryCount);
        var (allCount, _, allError) = CliRuntimeManager.Reset("ALL", settings);
        Assert.Null(allError);
        Assert.Equal(expected.Count, allCount);
        Assert.Equal(expected, CliRuntimeManager.GetKeyMetadata());
        Assert.False(settings.AdvancedTuning.BluetoothReconnect.OnlyLikelyBluetoothEndpoints);
        Assert.Equal(1220, settings.AdvancedTuning.AutoSaveDebounceMs);
    }

    [Fact]
    public void InvalidSavedValueCannotPartiallyResetEarlierKeys()
    {
        var settings = new Settings();
        settings.AdvancedTuning.ProcessMonitorFallbackIntervalMs = 750;
        settings.AdvancedTuning.AutoSaveDebounceMs = -1;
        Assert.True(CliRuntimeManager.TrySet("process-monitor-fallback-interval-ms", "1250", out _));
        var before = CliRuntimeManager.GetKeyMetadata();

        var (count, _, error) = CliRuntimeManager.Reset("all", settings);

        Assert.Equal(0, count);
        Assert.NotNull(error);
        Assert.Equal(before, CliRuntimeManager.GetKeyMetadata());
    }

    [Fact]
    public void SavedAndRuntimeTuningAgreeOnDefaultsTypesAndRanges()
    {
        var config = CliConfigManager.GetKeyMetadata().ToDictionary(entry => entry.Key, StringComparer.OrdinalIgnoreCase);
        var settings = new Settings();
        new AdvancedTuningState().Apply(settings.AdvancedTuning);
        foreach (var entry in CliRuntimeManager.GetKeyMetadata())
        {
            if (!config.TryGetValue(entry.Key, out var saved))
            {
                Assert.Equal("runtime-only", entry.Scope);
                continue;
            }
            Assert.Equal("runtime override; persisted via config", entry.Scope);
            Assert.Equal((entry.Key, saved.DefaultValue, saved.Range, saved.ValueType),
                (entry.Key, entry.DefaultValue, entry.Range, entry.ValueType));
            Assert.Equal((entry.Key, saved.DefaultValue), (entry.Key, entry.CurrentValue));
        }
    }

    [Fact]
    public void ProcessFallbackInterval_IsPersistedViaConfigAndReportsBuiltInDefault()
    {
        const string key = "process-monitor-fallback-interval-ms";
        Assert.True(CliRuntimeManager.TrySet(key, "500", out _));
        var metadata = Assert.Single(CliRuntimeManager.GetKeyMetadata(), entry => entry.Key == key);
        Assert.Equal("runtime override; persisted via config", metadata.Scope);
        Assert.Equal("2000", metadata.DefaultValue);
        Assert.Equal("500", metadata.CurrentValue);
        Assert.Contains(key, CliConfigManager.GetKnownKeys());

        var settings = new Settings();
        Assert.True(CliConfigManager.TrySet(settings, key, "750", out _));
        Assert.Equal(750, settings.AdvancedTuning.ProcessMonitorFallbackIntervalMs);
        Assert.True(CliConfigManager.TryGet(settings, key, out string persisted, out _));
        Assert.Equal("750", persisted);
        Assert.False(CliConfigManager.TrySet(settings, key, "499", out _));
        Assert.False(CliConfigManager.TrySet(settings, key, "10001", out _));
    }

    [Fact]
    public void Headless_LoadsSavedTuningWithoutCreatingAudio_AndReloadsChangedValues()
    {
        using var workspace = new TestSettingsWorkspace(nameof(AdvancedTuningTests));
        var settingsService = new SettingsService(workspace.PrimaryDir, workspace.FallbackDir);
        var settings = new Settings();
        Dictionary<string, string> values = new()
        {
            ["auto-save-debounce-ms"] = "1250",
            ["output-switch-debounce-ms"] = "200",
            ["input-switch-debounce-ms"] = "250",
            ["bluetooth-reconnect-max-attempts"] = "3",
            ["bluetooth-reconnect-attempt-timeout-ms"] = "1800",
            ["bluetooth-reconnect-cooldown-ms"] = "6000",
            ["bluetooth-reconnect-only-likely"] = "false",
            ["bluetooth-reconnect-success-stabilize-window-ms"] = "25000",
            ["bluetooth-reconnect-cached-endpoint-probe-attempts"] = "5",
            ["bluetooth-reconnect-cached-endpoint-probe-delay-ms"] = "200",
            ["steam-big-picture-monitor-debounce-ms"] = "300",
            ["steam-big-picture-confirmation-delay-ms"] = "900",
            ["process-monitor-fallback-interval-ms"] = "1500",
        };
        foreach (var (key, value) in values)
            Assert.True(CliConfigManager.TrySet(settings, key, value, out _));
        settingsService.SaveSettings(settings);
        using var runner = new LocalHeadlessCommandRunner(new LocalHeadlessCommandRunner.RuntimeServiceFactories(
            CreateSettingsService: () => settingsService,
            CreateAudioService: () => throw new InvalidOperationException("Tuning must not create audio services."),
            CreateBluetoothReconnectCoordinator: () => throw new InvalidOperationException("Tuning must not create reconnect services.")));

        foreach (var (key, value) in values)
            Assert.Equal(value, runner.GetRuntime(key).Value);
        Assert.Equal(3, BluetoothReconnectOptions.FromSettings(settings).MaxAttempts);
        Assert.True(runner.SetConfig("bluetooth-reconnect-success-stabilize-window-ms", "30000").Updated);
        Assert.Equal("30000", runner.GetRuntime("bluetooth-reconnect-success-stabilize-window-ms").Value);
        foreach (var key in new[] { "auto-save-debounce-ms", "output-switch-debounce-ms", "input-switch-debounce-ms" })
        {
            Assert.True(runner.SetConfig(key, "500").Updated);
            Assert.Equal("500", runner.GetRuntime(key).Value);
        }
    }

    [Fact]
    public void PersistedReload_PreservesOverridesUntilThatSavedValueChanges()
    {
        var state = new AdvancedTuningState();
        var settings = new AdvancedTuningSettings();
        state.Apply(settings);
        BluetoothReconnectRuntimeConfig.MaxAttempts = 3;
        RuntimeTuningConfig.SteamBigPictureConfirmationDelayMs = 950;
        RuntimeTuningConfig.BluetoothReconnectSuccessStabilizeWindowMs = 30000;
        RuntimeTuningConfig.AutoSaveDebounceMs = 1500;
        RuntimeTuningConfig.OutputSwitchDebounceMs = 300;
        RuntimeTuningConfig.InputSwitchDebounceMs = 400;
        RuntimeTuningConfig.ProcessMonitorFallbackIntervalMs = 1200;

        state.Apply(AdvancedTuningSettings.Clone(settings));
        Assert.Equal(3, BluetoothReconnectRuntimeConfig.MaxAttempts);
        Assert.Equal(950, RuntimeTuningConfig.SteamBigPictureConfirmationDelayMs);
        Assert.Equal(30000, RuntimeTuningConfig.BluetoothReconnectSuccessStabilizeWindowMs);
        Assert.Equal(1500, RuntimeTuningConfig.AutoSaveDebounceMs);
        Assert.Equal(300, RuntimeTuningConfig.OutputSwitchDebounceMs);
        Assert.Equal(400, RuntimeTuningConfig.InputSwitchDebounceMs);
        Assert.Equal(1200, RuntimeTuningConfig.ProcessMonitorFallbackIntervalMs);

        settings.BluetoothReconnect.MaxAttempts = 1;
        settings.AutoSaveDebounceMs = 1000;
        settings.ProcessMonitorFallbackIntervalMs = 1750;
        state.Apply(settings);
        Assert.Equal(1, BluetoothReconnectRuntimeConfig.MaxAttempts);
        Assert.Equal(950, RuntimeTuningConfig.SteamBigPictureConfirmationDelayMs);
        Assert.Equal(30000, RuntimeTuningConfig.BluetoothReconnectSuccessStabilizeWindowMs);
        Assert.Equal(1000, RuntimeTuningConfig.AutoSaveDebounceMs);
        Assert.Equal(300, RuntimeTuningConfig.OutputSwitchDebounceMs);
        Assert.Equal(400, RuntimeTuningConfig.InputSwitchDebounceMs);
        Assert.Equal(1750, RuntimeTuningConfig.ProcessMonitorFallbackIntervalMs);

        settings.OutputSwitchDebounceMs = 150;
        settings.InputSwitchDebounceMs = 175;
        state.Apply(settings);
        Assert.Equal(150, RuntimeTuningConfig.OutputSwitchDebounceMs);
        Assert.Equal(175, RuntimeTuningConfig.InputSwitchDebounceMs);
        RuntimeTuningConfig.AutoSaveDebounceMs = 1600;

        new AdvancedTuningState().Apply(settings);
        Assert.Equal(1000, RuntimeTuningConfig.AutoSaveDebounceMs);
        Assert.Equal(settings.SteamBigPicture.ConfirmationDelayMs, RuntimeTuningConfig.SteamBigPictureConfirmationDelayMs);
        Assert.Equal(settings.BluetoothReconnect.SuccessStabilizeWindowMs, RuntimeTuningConfig.BluetoothReconnectSuccessStabilizeWindowMs);
    }

    [Fact]
    public void RuntimeMetadata_ReportsStableDefaultsAndDescriptionsAfterOverrides()
    {
        Assert.True(CliRuntimeManager.TrySet("auto-save-debounce-ms", "1234", out _));
        var metadata = CliRuntimeManager.GetKeyMetadata();
        Assert.All(metadata, entry =>
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.DefaultValue));
            Assert.NotEqual($"Controls {entry.Key.Replace('-', ' ')}.", entry.Description);
        });
        var autoSave = Assert.Single(metadata, entry => entry.Key == "auto-save-debounce-ms");
        Assert.Equal(AppConstants.Timing.AutoSaveDebounceMs.ToString(System.Globalization.CultureInfo.InvariantCulture), autoSave.DefaultValue);
        Assert.Equal("1234", autoSave.CurrentValue);
        Assert.Equal("runtime override; persisted via config", autoSave.Scope);
        var endpointWait = Assert.Single(metadata, entry => entry.Key == "bluetooth-reconnect-success-stabilize-window-ms");
        Assert.Equal("runtime override; persisted via config", endpointWait.Scope);
        var settings = new Settings();
        Assert.False(CliConfigManager.TrySet(settings, endpointWait.Key, "120001", out _));
        settings.AdvancedTuning.BluetoothReconnect.SuccessStabilizeWindowMs = 120001;
        settings.AdvancedTuning.AutoSaveDebounceMs = int.MaxValue;
        settings.AdvancedTuning.OutputSwitchDebounceMs = int.MinValue;
        settings.AdvancedTuning.InputSwitchDebounceMs = int.MaxValue;
        SettingsValidationService.Normalize(settings);
        Assert.Equal(10000, settings.AdvancedTuning.AutoSaveDebounceMs);
        Assert.Equal(25, settings.AdvancedTuning.OutputSwitchDebounceMs);
        Assert.Equal(2000, settings.AdvancedTuning.InputSwitchDebounceMs);
        Assert.Equal(120000, settings.Clone().AdvancedTuning.BluetoothReconnect.SuccessStabilizeWindowMs);
    }

    [Theory]
    [InlineData("auto-save-debounce-ms", 750, 100, 10000)]
    [InlineData("output-switch-debounce-ms", 100, 25, 2000)]
    [InlineData("input-switch-debounce-ms", 100, 25, 2000)]
    [InlineData("process-monitor-fallback-interval-ms", 2000, 500, 10000)]
    public void PersistedDebounce_ValidatesBoundsAndPreservesValuesThroughSerialization(string key, int defaultValue, int minimum, int maximum)
    {
        var settings = new Settings();
        Assert.True(CliConfigManager.TryGet(settings, key, out string value, out _));
        Assert.Equal(defaultValue.ToString(System.Globalization.CultureInfo.InvariantCulture), value);
        foreach (int invalid in new[] { minimum - 1, maximum + 1 })
            Assert.False(CliConfigManager.TrySet(settings, key, invalid.ToString(System.Globalization.CultureInfo.InvariantCulture), out _));
        foreach (int valid in new[] { minimum, maximum })
        {
            string expected = valid.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Assert.True(CliConfigManager.TrySet(settings, key, expected, out _));
            var roundTrip = System.Text.Json.JsonSerializer.Deserialize<Settings>(System.Text.Json.JsonSerializer.Serialize(settings.Clone(), SettingsJson.Options), SettingsJson.Options)!;
            SettingsValidationService.Normalize(roundTrip);
            Assert.True(CliConfigManager.TryGet(roundTrip, key, out value, out _));
            Assert.Equal(expected, value);
        }
    }
}
