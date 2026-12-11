using System.Diagnostics;
using System.IO;
using AudioPilot.Cli;
using AudioPilot.Coordinators;
using AudioPilot.Models;
using AudioPilot.Services.Audio.Testing;

namespace AudioPilot.Services.Cli;

internal sealed partial class AppCliRuntimeService
{
    internal (bool CanSwitch, string Output) PreviewSwitch(bool output, bool reverse, bool jsonOutput, bool redactOutput = false) =>
        CliDeviceQueryOperation.PreviewSwitch(
            output,
            output ? _callbacks.Devices.GetOutputCycle() : _callbacks.Devices.GetInputCycle(),
            output ? _callbacks.Devices.GetActiveOutputDevices() : _callbacks.Devices.GetActiveInputDevices(),
            HasDefaultInputDevice(),
            () => GetCurrentDeviceId(output),
            reverse,
            jsonOutput,
            redactOutput);

    internal string? GetCurrentDeviceId(bool output)
    {
        try
        {
            if (DeviceCacheHelper.IsInitialized)
            {
                if (output)
                {
                    using var cachedPlayback = DeviceCacheHelper.Instance.GetPrimaryPlaybackDevice();
                    if (cachedPlayback != null)
                    {
                        return cachedPlayback.ID;
                    }
                }
                else
                {
                    using var cachedRecording = DeviceCacheHelper.Instance.GetPrimaryRecordingDevice();
                    if (cachedRecording != null)
                    {
                        return cachedRecording.ID;
                    }
                }
            }

            if (output)
            {
                using var device = _audio.GetDefaultPlaybackDevice();
                return device?.ID;
            }

            using var inputDevice = _audio.GetDefaultRecordingDevice();
            return inputDevice?.ID;
        }
        catch (Exception ex)
        {
            _logger.Debug("AppCliRuntimeService", () => $"get-current-device-id-failed | flow={(output ? "output" : "input")} error={ex.GetType().Name}", nameof(GetCurrentDeviceId));
            return null;
        }
    }

    internal async Task<(bool Found, string Output)> WaitForDeviceAsync(
        string deviceId,
        int timeoutMs,
        bool outputOnly,
        bool inputOnly,
        bool jsonOutput,
        bool redactOutput = false,
        CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ShutdownToken);
        CancellationToken token = linked.Token;
        var stopwatch = Stopwatch.StartNew();
        int normalizedTimeoutMs = Math.Max(0, timeoutMs);
        string scope = outputOnly ? "output" : inputOnly ? "input" : "any";
        using var change = normalizedTimeoutMs > 0 ? new DeviceStateChangeSignal(_audio) : null;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            bool found = (outputOnly || !inputOnly) && ContainsDeviceId(_callbacks.Devices.GetActiveOutputDevices(), deviceId)
                || (inputOnly || !outputOnly) && ContainsDeviceId(_callbacks.Devices.GetActiveInputDevices(), deviceId);
            if (found)
            {
                return (true, CliOutputFormatter.FormatDeviceWaitResult(deviceId, true, scope, stopwatch.ElapsedMilliseconds, normalizedTimeoutMs, jsonOutput, redactOutput));
            }

            int nextDelayMs = CliWaitTiming.ResolveRemainingDelayMs(stopwatch.ElapsedMilliseconds, normalizedTimeoutMs, 250);
            if (nextDelayMs <= 0 || change == null)
            {
                break;
            }

            await change.WaitAsync(TimeSpan.FromMilliseconds(nextDelayMs), token);
        }

        return (false, CliOutputFormatter.FormatDeviceWaitResult(deviceId, false, scope, stopwatch.ElapsedMilliseconds, normalizedTimeoutMs, jsonOutput, redactOutput));
    }

    private static bool ContainsDeviceId(List<CycleDevice> devices, string deviceId)
    {
        for (int index = 0; index < devices.Count; index++)
        {
            if (string.Equals(devices[index].Id, deviceId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    internal string GetDeviceList(bool output, bool jsonOutput, bool redactOutput = false) =>
        CliDeviceQueryOperation.GetDeviceList(output, output ? _callbacks.Devices.GetActiveOutputDevices() : _callbacks.Devices.GetActiveInputDevices(), jsonOutput, redactOutput);

    internal string GetMidiPortList(bool jsonOutput, bool redactOutput = false)
    {
        Settings settings = CurrentSettings ?? _settings.LoadSettings();
        return CliDeviceQueryOperation.GetMidiPortList(
            Hotkeys.WinMmMidiInputBackend.EnumerateInputPortNames(),
            settings.Hotkeys.Midi,
            jsonOutput,
            redactOutput);
    }

    internal (bool Found, string Output) GetDevice(bool output, string selector, bool jsonOutput, bool redactOutput = false) =>
        CliDeviceQueryOperation.GetDevice(output, output ? _callbacks.Devices.GetActiveOutputDevices() : _callbacks.Devices.GetActiveInputDevices(), selector, jsonOutput, redactOutput);

    internal (bool Found, string Output) FindDevices(bool output, string query, bool jsonOutput, bool redactOutput = false) =>
        CliDeviceQueryOperation.FindDevices(output, output ? _callbacks.Devices.GetActiveOutputDevices() : _callbacks.Devices.GetActiveInputDevices(), query, jsonOutput, redactOutput);

    internal string GetCycle(bool output, bool jsonOutput, bool redactOutput = false) =>
        CliDeviceQueryOperation.GetCycle(output, output ? _callbacks.Devices.GetOutputCycle() : _callbacks.Devices.GetInputCycle(), jsonOutput, redactOutput);

    internal (bool IsValid, string Output) GetCycleValidation(bool output, bool jsonOutput, bool redactOutput = false) =>
        CliDeviceQueryOperation.GetCycleValidation(
            output,
            output ? _callbacks.Devices.GetOutputCycle() : _callbacks.Devices.GetInputCycle(),
            output ? _callbacks.Devices.GetActiveOutputDevices() : _callbacks.Devices.GetActiveInputDevices(),
            jsonOutput,
            redactOutput);

    internal (bool CanSwitch, string Output) GetCycleTest(bool output, bool jsonOutput, bool redactOutput = false) =>
        CliDeviceQueryOperation.GetCycleTest(
            output,
            output ? _callbacks.Devices.GetOutputCycle() : _callbacks.Devices.GetInputCycle(),
            output ? _callbacks.Devices.GetActiveOutputDevices() : _callbacks.Devices.GetActiveInputDevices(),
            HasDefaultInputDevice(),
            jsonOutput,
            redactOutput);

    internal (bool Success, string Output) AddCycleDevice(bool output, string deviceId, bool jsonOutput, bool redactOutput = false) =>
        UpdateCycle(output, "add", deviceId, null, jsonOutput, redactOutput);

    internal Task<(bool Success, string Output)> AddCycleDeviceAsync(bool output, string deviceId, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default) =>
        UpdateCycleAsync(output, "add", deviceId, null, jsonOutput, redactOutput, cancellationToken: cancellationToken);

    internal (bool Success, string Output) RemoveCycleDevice(bool output, string deviceId, bool jsonOutput, bool redactOutput = false) =>
        UpdateCycle(output, "remove", deviceId, null, jsonOutput, redactOutput);

    internal Task<(bool Success, string Output)> RemoveCycleDeviceAsync(bool output, string deviceId, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default) =>
        UpdateCycleAsync(output, "remove", deviceId, null, jsonOutput, redactOutput, cancellationToken: cancellationToken);

    internal (bool Success, string Output) ReorderCycle(bool output, IReadOnlyList<string> deviceIds, bool jsonOutput, bool redactOutput = false) =>
        UpdateCycle(output, "reorder", null, deviceIds, jsonOutput, redactOutput);

    internal Task<(bool Success, string Output)> ReorderCycleAsync(bool output, IReadOnlyList<string> deviceIds, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default) =>
        UpdateCycleAsync(output, "reorder", null, deviceIds, jsonOutput, redactOutput, cancellationToken: cancellationToken);

    internal Task<(bool Success, string Output)> SetOutputCycleCapAsync(string deviceId, string capValue, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default) =>
        UpdateCycleAsync(output: true, "set-cap", deviceId, null, jsonOutput, redactOutput, capValue, cancellationToken);

    internal Task<(bool Success, string Output)> SetOutputCycleBalanceAsync(string deviceId, string balanceValue, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default) =>
        UpdateCycleAsync(output: true, "set-balance", deviceId, null, jsonOutput, redactOutput, balanceValue, cancellationToken);

    private (bool Success, string Output) UpdateCycle(
        bool output,
        string action,
        string? deviceId,
        IReadOnlyList<string>? orderedDeviceIds,
        bool jsonOutput,
        bool redactOutput)
    {
        Settings previous = CurrentSettings ?? _settings.LoadSettings();
        Settings settings = previous.Clone();
        (bool Success, string Output) result = ApplyCycleMutation(settings, output, action, deviceId, orderedDeviceIds, jsonOutput, redactOutput);
        if (!result.Success)
        {
            return result;
        }

        try
        {
            _callbacks.Settings.ValidateDraftConflicts(previous, settings);
            _settings.SaveSettings(settings);
            _callbacks.Settings.PublishPersistedSettings(settings);
            return result;
        }
        catch (CliDraftConflictException ex)
        {
            return (false, CliCycleManager.FormatMutationFailure(action, ex.Message, jsonOutput, redactOutput));
        }
        catch (Exception ex)
        {
            _logger.Error("AppViewModel", "cli-cycle-update-failed", nameof(UpdateCycle), ex);
            return (false, CliCycleManager.FormatMutationFailure(action, "Failed to persist cycle changes.", jsonOutput, redactOutput));
        }
    }

    private async Task<(bool Success, string Output)> UpdateCycleAsync(
        bool output,
        string action,
        string? deviceId,
        IReadOnlyList<string>? orderedDeviceIds,
        bool jsonOutput,
        bool redactOutput,
        string? policyValue = null,
        CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ShutdownToken);
        try
        {
            CliSettingsMutationOutcome<(bool Success, string Output)> outcome = await AppCliSettingsMutationCoordinator.ExecuteAsync(
                _callbacks.Settings.GetCachedSettings,
                () => Task.Run(_settings.LoadSettings, linked.Token),
                settings =>
                {
                    (bool Success, string Output) result = ApplyCycleMutation(settings, output, action, deviceId, orderedDeviceIds, jsonOutput, redactOutput, policyValue);
                    return new CliSettingsMutationDecision<(bool Success, string Output)>(result, Persist: result.Success);
                },
                settings => Task.Run(() => _settings.SaveSettings(settings), linked.Token),
                _callbacks.Settings.PublishPersistedSettings,
                _settingsWriteSemaphore,
                _callbacks.Settings.ValidateDraftConflicts,
                linked.Token);

            return outcome.Result;
        }
        catch (OperationCanceledException) when (linked.Token.IsCancellationRequested)
        {
            throw;
        }
        catch (CliDraftConflictException ex)
        {
            return (false, CliCycleManager.FormatMutationFailure(action, ex.Message, jsonOutput, redactOutput));
        }
        catch (Exception ex)
        {
            _logger.Error("AppViewModel", "cli-cycle-update-failed", nameof(UpdateCycleAsync), ex);
            return (false, CliCycleManager.FormatMutationFailure(action, "Failed to persist cycle changes.", jsonOutput, redactOutput));
        }
    }

    private (bool Success, string Output) ApplyCycleMutation(
        Settings settings,
        bool output,
        string action,
        string? deviceId,
        IReadOnlyList<string>? orderedDeviceIds,
        bool jsonOutput,
        bool redactOutput,
        string? policyValue = null)
    {
        return CliCycleManager.ApplyMutation(
            output ? settings.DeviceSwitching.Output.CycleDevices : settings.DeviceSwitching.Input.CycleDevices,
            output ? _callbacks.Devices.GetActiveOutputDevices() : _callbacks.Devices.GetActiveInputDevices(),
            output ? "output" : "input",
            action,
            deviceId,
            orderedDeviceIds,
            jsonOutput,
            redactOutput,
            policyValue);
    }

    private bool HasDefaultInputDevice()
    {
        try
        {
            using var device = _audio.GetDefaultRecordingDevice();
            return device != null;
        }
        catch
        {
            return false;
        }
    }

    internal (bool Found, string? Value, string? Error) GetConfig(string key)
    {
        Settings settings = CurrentSettings ?? _settings.LoadSettings();
        bool found = CliConfigManager.TryGet(settings, key, out string value, out string? error);
        return (found, found ? value : null, error);
    }

    internal (bool Updated, string? Error) SetConfig(string key, string value)
    {
        long languageRevision = _callbacks.Settings.ReadLanguageEditRevision();
        long themeRevision = _callbacks.Settings.ReadThemeEditRevision();
        Settings previous = CurrentSettings ?? _settings.LoadSettings();
        Settings settings = previous.Clone();
        if (!CliConfigTransferOperation.TryApplyConfigSet(previous, settings, key, value, out string? error))
        {
            return (false, error);
        }

        try
        {
            _callbacks.Settings.ValidateDraftConflicts(previous, settings);
            StartupRegistrationOutcome startupOutcome = _callbacks.Settings.SaveSettingsWithStartupRegistration(
                settings,
                CliConfigTransferOperation.IsForcedStartupConfigKey(key, settings));

            if (IsLanguageConfigKey(key)) _callbacks.Settings.PublishLanguage(settings, languageRevision);
            else if (IsThemeConfigKey(key)) _callbacks.Settings.PublishTheme(settings, themeRevision);
            else _callbacks.Settings.PublishPersistedSettings(settings);

            return startupOutcome == StartupRegistrationOutcome.Applied
                ? (true, null) : (false, CliConfigTransferOperation.IncompleteStartupDisableMessage);
        }
        catch (CliDraftConflictException ex)
        {
            return (false, ex.Message);
        }
        catch (Exception ex)
        {
            _logger.Error("AppViewModel", "cli-config-set-failed", nameof(SetConfig), ex);
            return (false, ex is InvalidDataException ? ex.Message : "Failed to persist config value.");
        }
    }

    internal async Task<(bool Updated, string? Error)> SetConfigAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        long languageRevision = _callbacks.Settings.ReadLanguageEditRevision();
        long themeRevision = _callbacks.Settings.ReadThemeEditRevision();
        using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(ShutdownToken, cancellationToken);
        try
        {
            StartupRegistrationOutcome startupOutcome = StartupRegistrationOutcome.Applied;
            CliSettingsMutationOutcome<(bool Updated, string? Error)> outcome = await AppCliSettingsMutationCoordinator.ExecuteAsync(
                _callbacks.Settings.GetCachedSettings,
                () => Task.Run(_settings.LoadSettings, linkedCancellation.Token),
                settings =>
                {
                    Settings previous = settings.Clone();
                    return CliConfigTransferOperation.TryApplyConfigSet(previous, settings, key, value, out string? error)
                        ? new CliSettingsMutationDecision<(bool Updated, string? Error)>((true, null), Persist: true)
                        : new CliSettingsMutationDecision<(bool Updated, string? Error)>((false, error), Persist: false);
                },
                settings => Task.Run(() =>
                {
                    startupOutcome = _callbacks.Settings.SaveSettingsWithStartupRegistration(
                        settings,
                        CliConfigTransferOperation.IsForcedStartupConfigKey(key, settings));
                }, linkedCancellation.Token),
                IsLanguageConfigKey(key) ? settings => _callbacks.Settings.PublishLanguage(settings, languageRevision)
                    : IsThemeConfigKey(key) ? settings => _callbacks.Settings.PublishTheme(settings, themeRevision)
                    : _callbacks.Settings.PublishPersistedSettings,
                _settingsWriteSemaphore,
                _callbacks.Settings.ValidateDraftConflicts,
                linkedCancellation.Token);

            return startupOutcome == StartupRegistrationOutcome.Applied
                ? outcome.Result : (false, CliConfigTransferOperation.IncompleteStartupDisableMessage);
        }
        catch (OperationCanceledException) when (linkedCancellation.Token.IsCancellationRequested)
        {
            throw;
        }
        catch (CliDraftConflictException ex)
        {
            return (false, ex.Message);
        }
        catch (Exception ex)
        {
            _logger.Error("AppViewModel", "cli-config-set-failed", nameof(SetConfigAsync), ex);
            return (false, ex is InvalidDataException ? ex.Message : "Failed to persist config value.");
        }
    }

    private static bool IsLanguageConfigKey(string? key) =>
        key?.Trim().Equals("language", StringComparison.OrdinalIgnoreCase) == true;

    private static bool IsThemeConfigKey(string? key) =>
        key?.Trim().Equals("theme", StringComparison.OrdinalIgnoreCase) == true;

    internal static (bool Found, string? Value, string? Error) GetRuntime(string key)
    {
        bool found = CliRuntimeManager.TryGet(key, out string value, out string? error);
        return (found, found ? value : null, error);
    }

    internal static (bool Updated, string? Error) SetRuntime(string key, string value)
    {
        return CliRuntimeManager.TrySet(key, value, out string? error)
            ? (true, null)
            : (false, error);
    }

    internal async Task<CliExecutionResult> ValidateConfigFileAsync(string path, bool allowAnyPath, bool jsonOutput, bool redactOutput, CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ShutdownToken);
        return await CliConfigFileValidator.ValidateAsync(path, _settings.GetSettingsPath(), allowAnyPath, jsonOutput, redactOutput, linked.Token).ConfigureAwait(false);
    }

    internal (bool IsValid, string Output) GetConfigValidation(bool jsonOutput, bool redactOutput = false)
    {
        Settings settings = CurrentSettings ?? _settings.LoadSettings();
        var diagnostics = _callbacks.Settings.BuildSettingsDiagnostics();
        return CliDiagnosticsOperation.FormatConfigValidation(settings, diagnostics.Warnings, jsonOutput, redactOutput);
    }

    internal (bool Success, string Output) ExportConfig(string path, bool allowAnyPath, bool jsonOutput, bool redactOutput = false) =>
        CliConfigTransferOperation.Export(
            (CurrentSettings ?? _settings.LoadSettings()).Clone(),
            path,
            _settings.GetSettingsPath(),
            allowAnyPath,
            jsonOutput,
            redactOutput,
            _logger,
            "AppViewModel",
            nameof(ExportConfig));

    internal async Task<(bool Success, string Output)> ExportConfigAsync(string path, bool allowAnyPath, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ShutdownToken);
        return await CliConfigTransferOperation.ExportAsync(
            async () => _callbacks.Settings.GetCachedSettings() ?? await Task.Run(_settings.LoadSettings, linked.Token),
            path,
            _settings.GetSettingsPath(),
            allowAnyPath,
            jsonOutput,
            redactOutput,
            _logger,
            "AppViewModel",
            nameof(ExportConfigAsync),
            linked.Token).ConfigureAwait(false);
    }

    internal (bool Success, string Output) ImportConfig(string path, bool replaceImport, bool allowAnyPath, bool jsonOutput, bool redactOutput = false)
    {
        try
        {
            if (!CliConfigTransferOperation.TryResolveImportPath(path, _settings.GetSettingsPath(), allowAnyPath, jsonOutput, redactOutput, out string fullPath, out string? errorOutput))
            {
                return (false, errorOutput!);
            }

            Settings current = CurrentSettings ?? _settings.LoadSettingsReadOnly();
            string importJson = SettingsTransferService.ReadImportText(fullPath, _settings.ReadTextFileWithSettingsLock);
            CliConfigTransferOperation.EnsureNonEmptyImportJson(importJson);
            Settings imported = AppSettingsTransferCoordinator.PrepareImport(importJson, current, replaceImport);
            _callbacks.Settings.ValidateDraftConflicts(current, imported);
            StartupRegistrationOutcome startupOutcome = _callbacks.Settings.SaveSettingsWithStartupRegistration(imported, false);
            _callbacks.Settings.PublishPersistedSettings(imported);
            if (startupOutcome != StartupRegistrationOutcome.Applied)
            {
                return CliConfigTransferOperation.BuildImportFailure(
                    "config-import-startup-incomplete",
                    CliConfigTransferOperation.IncompleteStartupDisableMessage,
                    jsonOutput,
                    redactOutput);
            }

            return (true, CliConfigTransferOperation.FormatImportSuccessOutput(fullPath, replaceImport, jsonOutput, redactOutput));
        }
        catch (CliDraftConflictException ex)
        {
            return CliConfigTransferOperation.BuildImportFailure("gui-draft-conflict", ex.Message, jsonOutput, redactOutput);
        }
        catch (Exception ex)
        {
            return CliConfigTransferOperation.MapImportException(ex, _logger, "AppViewModel", nameof(ImportConfig), jsonOutput, redactOutput);
        }
    }

    internal async Task<(bool Success, string Output)> PreviewConfigImportAsync(
        string path,
        bool replaceImport,
        bool allowAnyPath,
        bool jsonOutput,
        bool redactOutput,
        CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ShutdownToken);
        CancellationToken token = linked.Token;
        await _settingsWriteSemaphore.WaitAsync(token);
        try
        {
            return await Task.Run(() => CliConfigFileValidator.PreviewImport(
                path,
                _settings.GetSettingsPath(),
                () => _callbacks.Settings.GetCachedSettings() ?? _settings.LoadSettingsReadOnly(),
                replaceImport,
                allowAnyPath,
                jsonOutput,
                redactOutput,
                token), token);
        }
        finally
        {
            _settingsWriteSemaphore.Release();
        }
    }

    internal async Task<(bool Success, string Output)> ImportConfigAsync(string path, bool replaceImport, bool allowAnyPath, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ShutdownToken);
        try
        {
            if (!CliConfigTransferOperation.TryResolveImportPath(path, _settings.GetSettingsPath(), allowAnyPath, jsonOutput, redactOutput, out string fullPath, out string? errorOutput))
            {
                return (false, errorOutput!);
            }

            string importJson = await Task.Run(() => SettingsTransferService.ReadImportText(fullPath, _settings.ReadTextFileWithSettingsLock), linked.Token);
            CliConfigTransferOperation.EnsureNonEmptyImportJson(importJson);
            StartupRegistrationOutcome startupOutcome = StartupRegistrationOutcome.Applied;
            CliSettingsMutationOutcome<(bool Success, string Output)> outcome = await AppCliSettingsMutationCoordinator.ExecuteAsync(
                _callbacks.Settings.GetCachedSettings,
                () => Task.Run(() => _settings.LoadSettingsReadOnly(), linked.Token),
                current =>
                {
                    Settings imported = AppSettingsTransferCoordinator.PrepareImport(importJson, current, replaceImport);
                    string output = CliConfigTransferOperation.FormatImportSuccessOutput(fullPath, replaceImport, jsonOutput, redactOutput);
                    return new CliSettingsMutationDecision<(bool Success, string Output)>((true, output), Persist: true, ReplacementSettings: imported);
                },
                settings => Task.Run(() =>
                {
                    startupOutcome = _callbacks.Settings.SaveSettingsWithStartupRegistration(settings, false);
                }, linked.Token),
                _callbacks.Settings.PublishPersistedSettings,
                _settingsWriteSemaphore,
                _callbacks.Settings.ValidateDraftConflicts,
                linked.Token);
            return startupOutcome == StartupRegistrationOutcome.Applied
                ? outcome.Result
                : CliConfigTransferOperation.BuildImportFailure(
                    "config-import-startup-incomplete",
                    CliConfigTransferOperation.IncompleteStartupDisableMessage,
                    jsonOutput,
                    redactOutput);
        }
        catch (OperationCanceledException) when (linked.Token.IsCancellationRequested)
        {
            throw;
        }
        catch (CliDraftConflictException ex)
        {
            return CliConfigTransferOperation.BuildImportFailure("gui-draft-conflict", ex.Message, jsonOutput, redactOutput);
        }
        catch (Exception ex)
        {
            return CliConfigTransferOperation.MapImportException(ex, _logger, "AppViewModel", nameof(ImportConfigAsync), jsonOutput, redactOutput);
        }
    }

    internal Task<CliExecutionResult> SwitchToDeviceAsync(CliCommand command)
    {
        bool output = command.Action == CliAction.SwitchOutputToDevice;
        return CliDirectDeviceSwitch.ExecuteAsync(
            command,
            () => output ? _callbacks.Devices.GetActiveOutputDevices() : _callbacks.Devices.GetActiveInputDevices(),
            () => GetCurrentDeviceId(output),
            async target => await _callbacks.Devices.TrackDeviceSwitchAsync(async () =>
            {
                await _callbacks.Devices.StopAudioEndpointTestAsync(AudioEndpointTestStopReason.Replaced);
                string opId = $"cli-direct:{Guid.NewGuid():N}";
                bool success;
                bool preserveAudioLevels = _callbacks.Audio.GetPreserveAudioLevels();
                if (output)
                {
                    (success, _) = await _audio.SwitchAudioDeviceAsync(
                        target.Id,
                        command.MuteMic,
                        command.MuteSound,
                        command.Deafen || _callbacks.Audio.GetMuteState("deafen"),
                        preserveAudioLevels,
                        opId: opId);
                    if (success)
                    {
                        _overlay.Show(OverlayDeviceKind.Output, "Switched output device", target.Name);
                        _callbacks.Devices.ScheduleOutputPostSwitchRefresh(opId);
                    }
                }
                else
                {
                    (success, _) = await _audio.SwitchInputDeviceToAsync(
                        target.Id,
                        target.Name,
                        preserveAudioLevels,
                        (kind, title, message) => _overlay.Show(kind, title, message),
                        opId);
                }

                return success;
            }, output, false, "cli", target.Name, true));
    }

    internal ValueTask<bool> SwitchOutputAsync(bool muteMic, bool muteSound, bool deafen, bool reverse) =>
        _callbacks.Devices.SwitchOutputAsync(muteMic, muteSound, deafen, reverse);

    internal ValueTask<bool> SwitchInputAsync(bool reverse) =>
        _callbacks.Devices.SwitchInputAsync(reverse);
}
