using AudioPilot.Cli;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Cli;
using NAudio.CoreAudioApi;

namespace AudioPilot.ViewModels;

public partial class AppViewModel
{
    public (bool CanSwitch, string Output) PreviewSwitchFromCli(bool output, bool reverse, bool jsonOutput, bool redactOutput = false) =>
        _cliRuntime.PreviewSwitch(output, reverse, jsonOutput, redactOutput);

    public string? GetCurrentDeviceIdFromCli(bool output) => _cliRuntime.GetCurrentDeviceId(output);

    public Task<(bool Found, string Output)> WaitForDeviceFromCliAsync(
        string deviceId, int timeoutMs, bool outputOnly, bool inputOnly, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default) =>
        _cliRuntime.WaitForDeviceAsync(deviceId, timeoutMs, outputOnly, inputOnly, jsonOutput, redactOutput, cancellationToken);

    public string GetDeviceListFromCli(bool output, bool jsonOutput, bool redactOutput = false) =>
        _cliRuntime.GetDeviceList(output, jsonOutput, redactOutput);

    public string GetMidiPortListFromCli(bool jsonOutput, bool redactOutput = false) =>
        _cliRuntime.GetMidiPortList(jsonOutput, redactOutput);

    public (bool Found, string Output) GetDeviceFromCli(bool output, string selector, bool jsonOutput, bool redactOutput = false) =>
        _cliRuntime.GetDevice(output, selector, jsonOutput, redactOutput);

    public (bool Found, string Output) FindDevicesFromCli(bool output, string query, bool jsonOutput, bool redactOutput = false) =>
        _cliRuntime.FindDevices(output, query, jsonOutput, redactOutput);

    public string GetCycleFromCli(bool output, bool jsonOutput, bool redactOutput = false) =>
        _cliRuntime.GetCycle(output, jsonOutput, redactOutput);

    public (bool IsValid, string Output) GetCycleValidationFromCli(bool output, bool jsonOutput, bool redactOutput = false) =>
        _cliRuntime.GetCycleValidation(output, jsonOutput, redactOutput);

    public (bool CanSwitch, string Output) GetCycleTestFromCli(bool output, bool jsonOutput, bool redactOutput = false) =>
        _cliRuntime.GetCycleTest(output, jsonOutput, redactOutput);

    public (bool Success, string Output) AddCycleDeviceFromCli(bool output, string deviceId, bool jsonOutput, bool redactOutput = false) =>
        _cliRuntime.AddCycleDevice(output, deviceId, jsonOutput, redactOutput);

    public Task<(bool Success, string Output)> AddCycleDeviceFromCliAsync(bool output, string deviceId, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default) =>
        _cliRuntime.AddCycleDeviceAsync(output, deviceId, jsonOutput, redactOutput, cancellationToken);

    public (bool Success, string Output) RemoveCycleDeviceFromCli(bool output, string deviceId, bool jsonOutput, bool redactOutput = false) =>
        _cliRuntime.RemoveCycleDevice(output, deviceId, jsonOutput, redactOutput);

    public Task<(bool Success, string Output)> RemoveCycleDeviceFromCliAsync(bool output, string deviceId, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default) =>
        _cliRuntime.RemoveCycleDeviceAsync(output, deviceId, jsonOutput, redactOutput, cancellationToken);

    public (bool Success, string Output) ReorderCycleFromCli(bool output, IReadOnlyList<string> deviceIds, bool jsonOutput, bool redactOutput = false) =>
        _cliRuntime.ReorderCycle(output, deviceIds, jsonOutput, redactOutput);

    public Task<(bool Success, string Output)> ReorderCycleFromCliAsync(bool output, IReadOnlyList<string> deviceIds, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default) =>
        _cliRuntime.ReorderCycleAsync(output, deviceIds, jsonOutput, redactOutput, cancellationToken);

    public Task<(bool Success, string Output)> SetOutputCycleCapFromCliAsync(string deviceId, string capValue, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default) =>
        _cliRuntime.SetOutputCycleCapAsync(deviceId, capValue, jsonOutput, redactOutput, cancellationToken);

    public Task<(bool Success, string Output)> SetOutputCycleBalanceFromCliAsync(string deviceId, string balanceValue, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default) =>
        _cliRuntime.SetOutputCycleBalanceAsync(deviceId, balanceValue, jsonOutput, redactOutput, cancellationToken);

    public (bool Found, string? Value, string? Error) GetConfigFromCli(string key) => _cliRuntime.GetConfig(key);

    public (bool Updated, string? Error) SetConfigFromCli(string key, string value) => _cliRuntime.SetConfig(key, value);

    public Task<(bool Updated, string? Error)> SetConfigFromCliAsync(string key, string value, CancellationToken cancellationToken = default) =>
        _cliRuntime.SetConfigAsync(key, value, cancellationToken);

    public static (bool Found, string? Value, string? Error) GetRuntimeFromCli(string key) => AppCliRuntimeService.GetRuntime(key);

    public static (bool Updated, string? Error) SetRuntimeFromCli(string key, string value) => AppCliRuntimeService.SetRuntime(key, value);

    public Task<CliExecutionResult> ValidateConfigFileFromCliAsync(string path, bool allowAnyPath, bool jsonOutput, bool redactOutput, CancellationToken cancellationToken = default) =>
        _cliRuntime.ValidateConfigFileAsync(path, allowAnyPath, jsonOutput, redactOutput, cancellationToken);

    public (bool IsValid, string Output) GetConfigValidationFromCli(bool jsonOutput, bool redactOutput = false) =>
        _cliRuntime.GetConfigValidation(jsonOutput, redactOutput);

    public (bool Success, string Output) ExportConfigFromCli(string path, bool allowAnyPath, bool jsonOutput, bool redactOutput = false) =>
        _cliRuntime.ExportConfig(path, allowAnyPath, jsonOutput, redactOutput);

    public Task<(bool Success, string Output)> ExportConfigFromCliAsync(string path, bool allowAnyPath, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default) =>
        _cliRuntime.ExportConfigAsync(path, allowAnyPath, jsonOutput, redactOutput, cancellationToken);

    public (bool Success, string Output) ImportConfigFromCli(string path, bool replaceImport, bool allowAnyPath, bool jsonOutput, bool redactOutput = false) =>
        _cliRuntime.ImportConfig(path, replaceImport, allowAnyPath, jsonOutput, redactOutput);

    internal Task<(bool Success, string Output)> PreviewConfigImportFromCliAsync(string path, bool replaceImport, bool allowAnyPath, bool jsonOutput, bool redactOutput, CancellationToken cancellationToken) =>
        _cliRuntime.PreviewConfigImportAsync(path, replaceImport, allowAnyPath, jsonOutput, redactOutput, cancellationToken);

    public Task<(bool Success, string Output)> ImportConfigFromCliAsync(string path, bool replaceImport, bool allowAnyPath, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default) =>
        _cliRuntime.ImportConfigAsync(path, replaceImport, allowAnyPath, jsonOutput, redactOutput, cancellationToken);

    public Task<CliExecutionResult> SwitchToDeviceFromCliAsync(CliCommand command) => _cliRuntime.SwitchToDeviceAsync(command);

    public ValueTask<bool> SwitchOutputFromCliAsync(bool muteMic, bool muteSound, bool deafen, bool reverse) =>
        _cliRuntime.SwitchOutputAsync(muteMic, muteSound, deafen, reverse);

    public ValueTask<bool> SwitchInputFromCliAsync(bool reverse) => _cliRuntime.SwitchInputAsync(reverse);

    public Task<string> GetNetworkListFromCliAsync(bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default) =>
        _cliRuntime.GetNetworkListAsync(jsonOutput, redactOutput, cancellationToken);

    public Task<bool> SetStartupEnabledFromCliAsync(bool enabled, CancellationToken cancellationToken = default) =>
        _cliRuntime.SetStartupEnabledAsync(enabled, cancellationToken);

    public bool OpenStartupSettingsFromCli() => _cliRuntime.OpenStartupSettings();

    public string GetStartupStatusFromCli(bool jsonOutput) => _cliRuntime.GetStartupStatus(jsonOutput);

    public string GetStatusFromCli(bool jsonOutput, bool redactOutput = false) => _cliRuntime.GetStatus(jsonOutput, redactOutput);

    public string GetDiagnosticsStatusFromCli(bool jsonOutput, bool showPaths, bool redactOutput = false) =>
        _cliRuntime.GetDiagnosticsStatus(jsonOutput, showPaths, redactOutput);

    public Task<(bool Success, string Output)> TestProcessMonitorFromCliAsync(bool jsonOutput, CancellationToken cancellationToken = default) =>
        _cliRuntime.TestProcessMonitorAsync(jsonOutput, cancellationToken);

    public string GetDiagnosticsHistoryFromCli(bool jsonOutput, int? limit, string? type, bool redactOutput = false) =>
        _cliRuntime.GetDiagnosticsHistory(jsonOutput, limit, type, redactOutput);

    public (bool Found, string Output) GetDiagnosticsHistoryDetailFromCli(string opId, bool jsonOutput, bool redactOutput = false) =>
        _cliRuntime.GetDiagnosticsHistoryDetail(opId, jsonOutput, redactOutput);

    public (bool Success, string Output) ExportLogsFromCli(string path, bool allowAnyPath, CliDiagnosticsExportDetailLevel detailLevel, bool jsonOutput, bool redactOutput = false) =>
        _cliRuntime.ExportLogs(path, allowAnyPath, detailLevel, jsonOutput, redactOutput);

    public Task<(bool Success, string Output)> ExportLogsFromCliAsync(string path, bool allowAnyPath, CliDiagnosticsExportDetailLevel detailLevel, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default) =>
        _cliRuntime.ExportLogsAsync(path, allowAnyPath, detailLevel, jsonOutput, redactOutput, cancellationToken);

    public Task<(bool Success, string Output)> ExportDiagnosticBundleFromCliAsync(string path, bool allowAnyPath, CliDiagnosticsExportDetailLevel detailLevel, bool includeSensitive, bool jsonOutput, CancellationToken cancellationToken = default) =>
        _cliRuntime.ExportDiagnosticBundleAsync(path, allowAnyPath, detailLevel, includeSensitive, jsonOutput, cancellationToken);

    private Task<(bool Success, string Output, DiagnosticBundleExportResult? Export)> ExportDiagnosticBundleCoreAsync(string path, bool allowAnyPath, CliDiagnosticsExportDetailLevel detailLevel, bool includeSensitive, bool jsonOutput, CancellationToken cancellationToken = default) =>
        _cliRuntime.ExportDiagnosticBundleCoreAsync(path, allowAnyPath, detailLevel, includeSensitive, jsonOutput, cancellationToken);

    internal Task<(string Json, DiagnosticBundleCollectionIssue? Issue)> CaptureDiagnosticBundleMediaStatusAsync(bool redactOutput, CancellationToken cancellationToken = default) =>
        _cliRuntime.CaptureDiagnosticBundleMediaStatusAsync(redactOutput, cancellationToken);

    internal Task<(bool Success, string Output)> ResetPerAppAudioRoutingFromCliAsync(bool jsonOutput, CancellationToken cancellationToken) =>
        _cliRuntime.ResetPerAppAudioRoutingAsync(jsonOutput, cancellationToken);

    internal Task<CliExecutionResult> ExecuteApplicationRoutingFromCliAsync(CliCommand command, CancellationToken cancellationToken, ApplicationRoutingOperations? routing = null) =>
        _cliRuntime.ExecuteApplicationRoutingAsync(command, cancellationToken, routing);

    public Task RefreshFromCliAsync() => _cliRuntime.RefreshAsync();

    public void MediaPlayPauseFromCli() => _cliRuntime.MediaPlayPause();

    public void MediaNextTrackFromCli() => _cliRuntime.MediaNextTrack();

    public void MediaPreviousTrackFromCli() => _cliRuntime.MediaPreviousTrack();

    public Task<MediaSeekResult> MediaSeekFromCliAsync(bool backward, decimal? seconds, CancellationToken cancellationToken = default) =>
        _cliRuntime.MediaSeekAsync(backward, seconds, cancellationToken);

    public Task<MediaPlaybackResult> MediaSetPlayingFromCliAsync(bool playing, CancellationToken cancellationToken = default) =>
        _cliRuntime.MediaSetPlayingAsync(playing, cancellationToken);

    public void ShowCurrentTrackFromCli() => _cliRuntime.ShowCurrentTrack();

    public Task<string> GetMediaStatusFromCliAsync(bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default) =>
        _cliRuntime.GetMediaStatusAsync(jsonOutput, redactOutput, cancellationToken);

    public Task<bool> ToggleMuteMicFromCliAsync(CancellationToken cancellationToken = default) => _cliRuntime.ToggleMuteMicAsync(cancellationToken);

    public Task<bool> SetMuteMicFromCliAsync(bool enabled, CancellationToken cancellationToken = default) => _cliRuntime.SetMuteMicAsync(enabled, cancellationToken);

    public Task<bool> ToggleMuteSoundFromCliAsync(CancellationToken cancellationToken = default) => _cliRuntime.ToggleMuteSoundAsync(cancellationToken);

    public Task<bool> SetMuteSoundFromCliAsync(bool enabled, CancellationToken cancellationToken = default) => _cliRuntime.SetMuteSoundAsync(enabled, cancellationToken);

    public Task<bool> ToggleDeafenFromCliAsync(CancellationToken cancellationToken = default) => _cliRuntime.ToggleDeafenAsync(cancellationToken);

    public Task<bool> SetDeafenFromCliAsync(bool enabled, CancellationToken cancellationToken = default) => _cliRuntime.SetDeafenAsync(enabled, cancellationToken);

    public bool ToggleListenToInputFromCli() => _cliRuntime.ToggleListenToInput();

    public bool SetListenToInputFromCli(bool enabled) => _cliRuntime.SetListenToInput(enabled);

    public string GetMuteStatusFromCli(string target, bool jsonOutput) => _cliRuntime.GetMuteStatus(target, jsonOutput);

    public (bool Success, string Output) GetVolumeFromCli(bool playback, string? deviceId, bool jsonOutput, bool redactOutput = false) =>
        _cliRuntime.GetVolume(playback, deviceId, jsonOutput, redactOutput);

    public (bool Success, string Output) SetVolumeFromCli(bool playback, string? deviceId, float percent, bool jsonOutput, bool redactOutput = false, bool relative = false) =>
        _cliRuntime.SetVolume(playback, deviceId, percent, jsonOutput, redactOutput, relative);

    internal (bool Success, float Percent, bool Muted) ApplyCliEndpointVolume(MMDevice device, bool playback, float percent) =>
        _cliRuntime.ApplyEndpointVolume(device, playback, percent);

    public string GetListenStatusFromCli(bool jsonOutput, bool redactOutput = false) => _cliRuntime.GetListenStatus(jsonOutput, redactOutput);

    public IReadOnlyList<AudioRoutine> GetRoutinesSnapshotForCli() => _cliRuntime.GetRoutinesSnapshot();

    public Task<CliExecutionResult> RunRoutineFromCliAsync(string selector, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default) =>
        _cliRuntime.RunRoutineAsync(selector, jsonOutput, redactOutput, cancellationToken);

    public Task<CliExecutionResult> CheckRoutineFromCliAsync(string selector, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default) =>
        _cliRuntime.CheckRoutineAsync(selector, jsonOutput, redactOutput, cancellationToken);

    public CliExecutionResult SetRoutineEnabledFromCli(string selector, bool enabled, bool jsonOutput, bool redactOutput = false) =>
        _cliRuntime.SetRoutineEnabled(selector, enabled, jsonOutput, redactOutput);

    public Task<CliExecutionResult> SetRoutineEnabledFromCliAsync(string selector, bool enabled, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default) =>
        _cliRuntime.SetRoutineEnabledAsync(selector, enabled, jsonOutput, redactOutput, cancellationToken);

    public CliExecutionResult CreateRoutineFromCli(string path, bool allowAnyPath, bool jsonOutput, bool redactOutput = false) =>
        _cliRuntime.CreateRoutine(path, allowAnyPath, jsonOutput, redactOutput);

    public Task<CliExecutionResult> CreateRoutineFromCliAsync(string path, bool allowAnyPath, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default) =>
        _cliRuntime.CreateRoutineAsync(path, allowAnyPath, jsonOutput, redactOutput, cancellationToken);

    public CliExecutionResult UpdateRoutineFromCli(string selector, string path, bool allowAnyPath, bool jsonOutput, bool redactOutput = false) =>
        _cliRuntime.UpdateRoutine(selector, path, allowAnyPath, jsonOutput, redactOutput);

    public Task<CliExecutionResult> UpdateRoutineFromCliAsync(string selector, string path, bool allowAnyPath, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default) =>
        _cliRuntime.UpdateRoutineAsync(selector, path, allowAnyPath, jsonOutput, redactOutput, cancellationToken);

    public CliExecutionResult DeleteRoutineFromCli(string selector, bool jsonOutput, bool redactOutput = false) =>
        _cliRuntime.DeleteRoutine(selector, jsonOutput, redactOutput);

    public Task<CliExecutionResult> DeleteRoutineFromCliAsync(string selector, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default) =>
        _cliRuntime.DeleteRoutineAsync(selector, jsonOutput, redactOutput, cancellationToken);

    public CliExecutionResult ImportRoutinesFromCli(string path, bool replaceImport, bool allowAnyPath, bool jsonOutput, bool redactOutput = false) =>
        _cliRuntime.ImportRoutines(path, replaceImport, allowAnyPath, jsonOutput, redactOutput);

    public Task<CliExecutionResult> ImportRoutinesFromCliAsync(string path, bool replaceImport, bool allowAnyPath, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default) =>
        _cliRuntime.ImportRoutinesAsync(path, replaceImport, allowAnyPath, jsonOutput, redactOutput, cancellationToken);

    public (bool Success, string Output) ExportRoutinesFromCli(string path, bool allowAnyPath, bool jsonOutput, bool redactOutput = false) =>
        _cliRuntime.ExportRoutines(path, allowAnyPath, jsonOutput, redactOutput);

    public Task<(bool Success, string Output)> ExportRoutinesFromCliAsync(string path, bool allowAnyPath, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default) =>
        _cliRuntime.ExportRoutinesAsync(path, allowAnyPath, jsonOutput, redactOutput, cancellationToken);

    private void PublishCliTheme(Settings settings, long editRevision)
    {
        if (!_dispatcher.CheckAccess())
        {
            if (AppDispatcherHelper.IsDispatcherUnavailable(_dispatcher)) return;
            try
            {
                _dispatcher.Invoke(() => PublishCliTheme(settings, editRevision));
            }
            catch (OperationCanceledException) when (AppDispatcherHelper.IsDispatcherUnavailable(_dispatcher))
            {
            }
            catch (InvalidOperationException) when (AppDispatcherHelper.IsDispatcherUnavailable(_dispatcher))
            {
            }

            return;
        }

        bool preserveDraft = CurrentSettings is { } previous && (SettingsThemeDraft != previous.App.Theme || Theme != previous.App.Theme);
        lock (_settingsLock) _cachedSettings = settings;
        UpdateLastSettingsWriteTime();
        if (!preserveDraft && Volatile.Read(ref _themeEditRevision) == editRevision && !_isCleaningUp && !IsRuntimeShutdownRequested)
        {
            using var suppression = SuppressAutoSave();
            Theme = settings.App.Theme;
        }

        QueueSettingsFeedbackRefresh();
    }

    private void PublishCliPersistedSettings(Settings settings)
    {
        ApplyExternallyReloadedSettings(settings, context: "cli");
        UpdateLastSettingsWriteTime();
    }

    private IReadOnlyList<CycleDevice> SnapshotCycleDevicesForCli(System.Collections.ObjectModel.ObservableCollection<CycleDevice> devices)
    {
        if (_dispatcher.CheckAccess())
        {
            return [.. devices];
        }

        if (AppDispatcherHelper.IsDispatcherUnavailable(_dispatcher))
        {
            return [];
        }

        try
        {
            return _dispatcher.Invoke<IReadOnlyList<CycleDevice>>(() => [.. devices]);
        }
        catch (OperationCanceledException) when (AppDispatcherHelper.IsDispatcherUnavailable(_dispatcher))
        {
            return [];
        }
        catch (InvalidOperationException) when (AppDispatcherHelper.IsDispatcherUnavailable(_dispatcher))
        {
            return [];
        }
    }
}
