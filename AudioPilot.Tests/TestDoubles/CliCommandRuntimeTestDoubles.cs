using AudioPilot.Cli;
using AudioPilot.Models;

namespace AudioPilot.Tests.TestDoubles;

internal sealed class FakeRuntime : ICliCommandRuntime
{
    public Func<bool, Task<CliExecutionResult>>? ExitPreparationOverride { get; set; }
    public Task<CliExecutionResult> PrepareExitAsync(bool jsonOutput) => ExitPreparationOverride?.Invoke(jsonOutput)
        ?? Task.FromResult(new CliExecutionResult(0, CliOutputFormatter.FormatExitAccepted(jsonOutput)));
    public Task<bool>? MuteApplyCompletion { get; set; }
    public Func<bool, int?, bool, CliExecutionResult>? AutomaticRoutinePauseOverride { get; set; }
    public CliExecutionResult PauseAutomaticRoutines(int? minutes, bool jsonOutput) => AutomaticRoutinePauseOverride?.Invoke(true, minutes, jsonOutput) ?? new(0);
    public CliExecutionResult ResumeAutomaticRoutines(bool jsonOutput) => AutomaticRoutinePauseOverride?.Invoke(false, null, jsonOutput) ?? new(0);
    public Func<CliCommand, Task<CliExecutionResult>>? AppAudioOverride { get; set; }
    public Task<CliExecutionResult> ExecuteAppAudioAsync(CliCommand command) => AppAudioOverride?.Invoke(command) ?? Task.FromResult(new CliExecutionResult(0));
    public Func<CliCommand, Task<CliExecutionResult>>? AppRoutingOverride { get; set; }
    public Task<CliExecutionResult> ExecuteAppRoutingAsync(CliCommand command) => AppRoutingOverride?.Invoke(command) ?? Task.FromResult(new CliExecutionResult(0));
    public bool SwitchOutputResult { get; set; } = true;
    public bool SwitchInputResult { get; set; } = true;
    public bool StartupEnableResult { get; set; } = true;
    public bool StartupDisableResult { get; set; } = true;
    public bool StartupOpenResult { get; set; } = true;
    public string StartupStatusText { get; set; } = "enabled";
    public Func<bool, decimal?, Task<MediaSeekResult>>? MediaSeekOverride { get; set; }
    public Func<SeekStepOperation, decimal?>? SeekStepOverride { get; set; }
    public Task<decimal?> GetSeekStepAsync(SeekStepOperation operation) => Task.FromResult(SeekStepOverride?.Invoke(operation));
    public Func<bool, Task<MediaPlaybackResult>>? MediaPlaybackOverride { get; set; }
    public Func<bool, Task<bool>>? ChangePlayerPinOverride { get; set; }
    public string MediaStatusText { get; set; } = "media-status";
    public Func<Task<string>>? MediaStatusAsyncOverride { get; set; }
    public Func<Task<string>>? NetworkListAsyncOverride { get; set; }
    public string StatusText { get; set; } = "status";
    public string DiagnosticsStatusText { get; set; } = "diagnostics";
    public string DiagnosticsHistoryText { get; set; } = "history";
    public (bool Found, string Output) DiagnosticsHistoryDetailResult { get; set; } = (true, "history-detail");
    public bool LastDiagnosticsShowPaths { get; private set; }
    public int? LastDiagnosticsLimit { get; private set; }
    public string? LastDiagnosticsType { get; private set; }
    public string? LastDiagnosticsHistoryOpId { get; private set; }
    public bool LastRedactOutput { get; private set; }
    public string DeviceListText { get; set; } = "devices";
    public (bool Found, string Output) DeviceGetResult { get; set; } = (true, "device");
    public (bool Found, string Output) DeviceFindResult { get; set; } = (true, "device-find");
    public string CycleText { get; set; } = "cycle";
    public (bool IsValid, string Output) ValidationResult { get; set; } = (true, "valid");
    public (bool CanSwitch, string Output) CycleTestResult { get; set; } = (true, "ok");
    public (bool Success, string Output) CycleMutationResult { get; set; } = (true, "cycle-updated");
    public bool ToggleMuteInputResult { get; set; } = true;
    public bool SetMuteInputResult { get; set; } = true;
    public bool ToggleMuteOutputResult { get; set; } = true;
    public bool SetMuteOutputResult { get; set; } = true;
    public bool ToggleDeafenResult { get; set; } = true;
    public bool SetDeafenResult { get; set; } = true;
    public bool ToggleListenResult { get; set; } = true;
    public bool SetListenResult { get; set; } = true;
    public string MuteStatusText { get; set; } = "mute-status";
    public string ListenStatusText { get; set; } = "listen-status";
    public (bool Success, string Output) VolumeResult { get; set; } = (true, "volume-ok");
    public string? LastVolumeDeviceId { get; private set; }
    public float? LastVolumePercent { get; private set; }
    public bool LastVolumeRelative { get; private set; }
    public IReadOnlyList<AudioRoutine> Routines { get; set; } = [];
    public CliExecutionResult RunRoutineResult { get; set; } = new(0, "routine-run");
    public CliExecutionResult SetRoutineEnabledResult { get; set; } = new(0, "routine-updated");
    public CliExecutionResult CreateRoutineResult { get; set; } = new(0, "routine-created");
    public CliExecutionResult UpdateRoutineResult { get; set; } = new(0, "routine-updated");
    public CliExecutionResult DeleteRoutineResult { get; set; } = new(0, "routine-deleted");
    public CliExecutionResult ImportRoutinesResult { get; set; } = new(0, "routine-imported");
    public string? LastRoutineSelector { get; private set; }
    public string? LastRoutinePath { get; private set; }
    public bool LastRoutineEnabledValue { get; private set; }
    public bool LastRoutineAllowAnyPath { get; private set; }
    public bool LastReplaceImport { get; private set; }
    public (bool Found, string? Value, string? Error) ConfigGetResult { get; set; } = (true, "value", null);
    public (bool Updated, string? Error) ConfigSetResult { get; set; } = (true, null);
    public (bool Found, string? Value, string? Error) RuntimeGetResult { get; set; } = (true, "value", null);
    public (bool Updated, string? Error) RuntimeSetResult { get; set; } = (true, null);
    public (bool IsValid, string Output) ConfigValidationResult { get; set; } = (true, "configuration is valid.");
    public (bool CanSwitch, string Output) PreviewResult { get; set; } = (true, "preview");
    public string? CurrentOutputDeviceId { get; set; } = "out-1";
    public string? CurrentInputDeviceId { get; set; } = "in-1";
    public (bool Found, string Output) WaitResult { get; set; } = (false, "timeout");
    public (bool Success, string Output) LogExportResult { get; set; } = (true, "logs-exported");
    public (bool Success, string Output) BundleExportResult { get; set; } = (true, "bundle-exported");
    public Func<Task<(bool Success, string Output)>>? BundleExportAsyncOverride { get; set; }
    public (bool Success, string Output) ResetPerAppAudioResult { get; set; } = (true, "[diag-code:diagnostics-reset-per-app-audio-success] Per-application audio assignments were reset.");
    public (bool Success, string Output) ExportResult { get; set; } = (true, "exported");
    public (bool Success, string Output) ImportResult { get; set; } = (true, "imported");
    public (bool Success, string Output) RoutineExportResult { get; set; } = (true, "routines-exported");
    public bool LastExportAllowAnyPath { get; private set; }
    public string? LastExportPath { get; private set; }
    public CliDiagnosticsExportDetailLevel LastExportDetailLevel { get; private set; } = CliDiagnosticsExportDetailLevel.Summary;
    public bool LastIncludeSensitive { get; private set; }
    public bool RefreshCalled { get; private set; }
    public Exception? RefreshException { get; set; }

    public void ShowWindow() { }
    public void HideWindow() { }
    public void MediaPlayPause() { }
    public void MediaNextTrack() { }
    public void MediaPreviousTrack() { }
    public Task<MediaSeekResult> MediaSeekAsync(bool backward, decimal? seconds) => MediaSeekOverride?.Invoke(backward, seconds) ?? Task.FromResult(new MediaSeekResult(true, "media-seek-accepted", "Seek accepted", 20));
    public Task<bool> ChangePlayerPinAsync(bool clear) => ChangePlayerPinOverride?.Invoke(clear) ?? Task.FromResult(false);
    public Task<MediaPlaybackResult> MediaSetPlayingAsync(bool playing) => MediaPlaybackOverride?.Invoke(playing) ?? Task.FromResult(new MediaPlaybackResult(true, "media-playback-confirmed", "Playback confirmed.", playing ? "Playing" : "Paused", Confirmed: true));
    public Task<string> GetMediaStatusAsync(bool jsonOutput, bool redactOutput)
    {
        LastRedactOutput = redactOutput;
        return MediaStatusAsyncOverride?.Invoke() ?? Task.FromResult(MediaStatusText);
    }
    public Task<bool> ToggleMuteInputAsync() => MuteApplyCompletion ?? Task.FromResult(ToggleMuteInputResult);
    public Task<bool> SetMuteInputAsync(bool enabled) => MuteApplyCompletion ?? Task.FromResult(SetMuteInputResult);
    public Task<bool> ToggleMuteOutputAsync() => MuteApplyCompletion ?? Task.FromResult(ToggleMuteOutputResult);
    public Task<bool> SetMuteOutputAsync(bool enabled) => MuteApplyCompletion ?? Task.FromResult(SetMuteOutputResult);
    public Task<bool> ToggleDeafenAsync() => MuteApplyCompletion ?? Task.FromResult(ToggleDeafenResult);
    public Task<bool> SetDeafenAsync(bool enabled) => MuteApplyCompletion ?? Task.FromResult(SetDeafenResult);
    public bool ToggleListenToInput() => ToggleListenResult;
    public bool SetListenToInput(bool enabled) => SetListenResult;
    public string GetMuteStatus(string target, bool jsonOutput) => MuteStatusText;
    public string GetListenStatus(bool jsonOutput, bool redactOutput)
    {
        LastRedactOutput = redactOutput;
        return ListenStatusText;
    }
    public (bool Success, string Output) GetVolume(bool playback, string? deviceId, bool jsonOutput, bool redactOutput = false)
    {
        LastVolumeDeviceId = deviceId;
        LastRedactOutput = redactOutput;
        return VolumeResult;
    }
    public (bool Success, string Output) SetVolume(bool playback, string? deviceId, float percent, bool jsonOutput, bool redactOutput = false, bool relative = false)
    {
        LastVolumeDeviceId = deviceId;
        LastRedactOutput = redactOutput;
        LastVolumePercent = percent;
        LastVolumeRelative = relative;
        return VolumeResult;
    }
    public IReadOnlyList<AudioRoutine> GetRoutinesSnapshot() => [.. Routines.Select(static routine => routine.Clone())];
    public Task<CliExecutionResult> RunRoutineAsync(string routineSelector, bool jsonOutput, bool redactOutput)
    {
        LastRedactOutput = redactOutput;
        LastRoutineSelector = routineSelector;
        return Task.FromResult(RunRoutineResult);
    }
    public Task<CliExecutionResult> CheckRoutineAsync(string routineSelector, bool jsonOutput, bool redactOutput)
    {
        LastRedactOutput = redactOutput;
        LastRoutineSelector = routineSelector;
        return Task.FromResult(RunRoutineResult);
    }
    public Task<CliExecutionResult> SetRoutineEnabledAsync(string routineSelector, bool enabled, bool jsonOutput, bool redactOutput)
    {
        LastRedactOutput = redactOutput;
        LastRoutineSelector = routineSelector;
        LastRoutineEnabledValue = enabled;
        return Task.FromResult(SetRoutineEnabledResult);
    }
    public Task<CliExecutionResult> CreateRoutineAsync(string path, bool allowAnyPath, bool jsonOutput, bool redactOutput)
    {
        LastRedactOutput = redactOutput;
        LastRoutinePath = path;
        LastRoutineAllowAnyPath = allowAnyPath;
        return Task.FromResult(CreateRoutineResult);
    }
    public Task<CliExecutionResult> UpdateRoutineAsync(string routineSelector, string path, bool allowAnyPath, bool jsonOutput, bool redactOutput)
    {
        LastRedactOutput = redactOutput;
        LastRoutineSelector = routineSelector;
        LastRoutinePath = path;
        LastRoutineAllowAnyPath = allowAnyPath;
        return Task.FromResult(UpdateRoutineResult);
    }
    public Task<CliExecutionResult> DeleteRoutineAsync(string routineSelector, bool jsonOutput, bool redactOutput)
    {
        LastRedactOutput = redactOutput;
        LastRoutineSelector = routineSelector;
        return Task.FromResult(DeleteRoutineResult);
    }
    public Task<CliExecutionResult> ImportRoutinesAsync(string path, bool replaceImport, bool allowAnyPath, bool jsonOutput, bool redactOutput)
    {
        LastRedactOutput = redactOutput;
        LastRoutinePath = path;
        LastReplaceImport = replaceImport;
        LastRoutineAllowAnyPath = allowAnyPath;
        return Task.FromResult(ImportRoutinesResult);
    }
    public ValueTask<bool> SwitchOutputAsync(bool muteInput, bool muteOutput, bool deafen, bool reverse) => ValueTask.FromResult(SwitchOutputResult);
    public ValueTask<bool> SwitchInputAsync(bool reverse) => ValueTask.FromResult(SwitchInputResult);
    public CliCommand? LastDirectSwitchCommand { get; private set; }
    public Task<CliExecutionResult> SwitchToDeviceAsync(CliCommand command)
    {
        LastDirectSwitchCommand = command;
        return Task.FromResult(new CliExecutionResult(0, "direct-switch"));
    }
    public Task RefreshAsync()
    {
        RefreshCalled = true;
        if (RefreshException != null)
        {
            return Task.FromException(RefreshException);
        }

        return Task.CompletedTask;
    }
    public Task<bool> SetStartupEnabledAsync(bool enabled) => Task.FromResult(enabled ? StartupEnableResult : StartupDisableResult);
    public bool OpenStartupSettings() => StartupOpenResult;
    public Task<CliExecutionResult> CheckReferencesAsync(bool jsonOutput, bool redactOutput) => Task.FromResult(new CliExecutionResult(0));
    public string GetFallbackStatus(bool jsonOutput, bool redactOutput) => "fallback";
    public string GetStartupStatus(bool jsonOutput) => StartupStatusText;
    public string GetStatus(bool jsonOutput, bool redactOutput)
    {
        LastRedactOutput = redactOutput;
        return StatusText;
    }
    public string GetDiagnosticsStatus(bool jsonOutput, bool showPaths, bool redactOutput)
    {
        LastDiagnosticsShowPaths = showPaths;
        LastRedactOutput = redactOutput;
        return DiagnosticsStatusText;
    }
    public string GetDiagnosticsHistory(bool jsonOutput, int? limit, string? type, bool redactOutput)
    {
        LastDiagnosticsLimit = limit;
        LastDiagnosticsType = type;
        LastRedactOutput = redactOutput;
        return DiagnosticsHistoryText;
    }

    public Task<(bool Success, string Output)> TestProcessMonitorAsync(bool jsonOutput) => Task.FromResult((ProcessMonitorTestSuccess, "process-monitor-test"));

    public bool ProcessMonitorTestSuccess { get; set; } = true;
    public (bool Found, string Output) GetDiagnosticsHistoryDetail(string opId, bool jsonOutput, bool redactOutput)
    {
        LastDiagnosticsHistoryOpId = opId;
        LastRedactOutput = redactOutput;
        return DiagnosticsHistoryDetailResult;
    }
    public string GetDeviceList(bool output, bool jsonOutput, bool redactOutput)
    {
        LastRedactOutput = redactOutput;
        return DeviceListText;
    }
    public (bool Found, string Output) GetDevice(bool output, string selector, bool jsonOutput, bool redactOutput)
    {
        LastRedactOutput = redactOutput;
        return DeviceGetResult;
    }
    public (bool Found, string Output) FindDevices(bool output, string query, bool jsonOutput, bool redactOutput)
    {
        LastRedactOutput = redactOutput;
        return DeviceFindResult;
    }
    public string GetCycle(bool output, bool jsonOutput, bool redactOutput)
    {
        LastRedactOutput = redactOutput;
        return CycleText;
    }
    public (bool IsValid, string Output) GetCycleValidation(bool output, bool jsonOutput, bool redactOutput)
    {
        LastRedactOutput = redactOutput;
        return ValidationResult;
    }
    public (bool CanSwitch, string Output) GetCycleTest(bool output, bool jsonOutput, bool redactOutput)
    {
        LastRedactOutput = redactOutput;
        return CycleTestResult;
    }
    public Task<(bool Success, string Output)> AddCycleDeviceAsync(bool output, string deviceId, bool jsonOutput, bool redactOutput)
    {
        LastRedactOutput = redactOutput;
        return Task.FromResult(CycleMutationResult);
    }
    public Task<(bool Success, string Output)> RemoveCycleDeviceAsync(bool output, string deviceId, bool jsonOutput, bool redactOutput)
    {
        LastRedactOutput = redactOutput;
        return Task.FromResult(CycleMutationResult);
    }
    public Task<(bool Success, string Output)> ReorderCycleAsync(bool output, IReadOnlyList<string> deviceIds, bool jsonOutput, bool redactOutput)
    {
        LastRedactOutput = redactOutput;
        return Task.FromResult(CycleMutationResult);
    }
    public (bool CanSwitch, string Output) PreviewSwitch(bool output, bool reverse, bool jsonOutput, bool redactOutput)
    {
        LastRedactOutput = redactOutput;
        return PreviewResult;
    }
    public string? GetCurrentDeviceId(bool output) => output ? CurrentOutputDeviceId : CurrentInputDeviceId;
    public Task<(bool Found, string Output)> WaitForDeviceAsync(string deviceId, int timeoutMs, bool outputOnly, bool inputOnly, bool jsonOutput, bool redactOutput)
    {
        LastRedactOutput = redactOutput;
        return Task.FromResult(WaitResult);
    }
    public (bool Found, string? Value, string? Error) GetConfig(string key) => ConfigGetResult;
    public string GetConfigList(bool jsonOutput) => CliOutputFormatter.FormatSupportedKeyList("config", CliConfigManager.GetKnownKeys(), jsonOutput);
    public Task<(bool Updated, string? Error)> SetConfigAsync(string key, string value) => Task.FromResult(ConfigSetResult);
    public (bool Found, string? Value, string? Error) GetRuntime(string key) => RuntimeGetResult;
    public string GetRuntimeList(bool jsonOutput) => CliOutputFormatter.FormatSupportedKeyList("runtime", CliRuntimeManager.GetKnownKeys(), jsonOutput);
    public (bool Updated, string? Error) SetRuntime(string key, string value) => RuntimeSetResult;
    public (int Count, string? Value, string? Error) ResetRuntime(string key) =>
        key == "all" ? (48, null, null) : key == "auto-save-debounce-ms" ? (1, "900", null) : (0, null, "Unknown runtime key.");
    public Task<CliExecutionResult> ValidateConfigFileAsync(string path, bool allowAnyPath, bool jsonOutput, bool redactOutput) =>
        Task.FromResult(new CliExecutionResult(0, "file-valid"));
    public (bool IsValid, string Output) GetConfigValidation(bool jsonOutput, bool redactOutput) => ConfigValidationResult;
    public Task<(bool Success, string Output)> ExportLogsAsync(string path, bool allowAnyPath, CliDiagnosticsExportDetailLevel detailLevel, bool jsonOutput, bool redactOutput)
    {
        LastRedactOutput = redactOutput;
        LastExportAllowAnyPath = allowAnyPath;
        LastExportPath = path;
        LastExportDetailLevel = detailLevel;
        return Task.FromResult(LogExportResult);
    }
    public Task<(bool Success, string Output)> ExportDiagnosticBundleAsync(string path, bool allowAnyPath, CliDiagnosticsExportDetailLevel detailLevel, bool includeSensitive, bool jsonOutput)
    {
        LastExportAllowAnyPath = allowAnyPath;
        LastExportPath = path;
        LastExportDetailLevel = detailLevel;
        LastIncludeSensitive = includeSensitive;
        return BundleExportAsyncOverride?.Invoke() ?? Task.FromResult(BundleExportResult);
    }
    public Task<(bool Success, string Output)> ResetPerAppAudioRoutingAsync(bool jsonOutput) => Task.FromResult(ResetPerAppAudioResult);
    public Task<(bool Success, string Output)> ExportRoutinesAsync(string path, bool allowAnyPath, bool jsonOutput, bool redactOutput)
    {
        LastRedactOutput = redactOutput;
        LastExportPath = path;
        LastExportAllowAnyPath = allowAnyPath;
        return Task.FromResult(RoutineExportResult);
    }
    public Task<(bool Success, string Output)> ExportConfigAsync(string path, bool allowAnyPath, bool jsonOutput, bool redactOutput)
    {
        LastRedactOutput = redactOutput;
        LastExportPath = path;
        LastExportAllowAnyPath = allowAnyPath;
        return Task.FromResult(ExportResult);
    }
    public Task<(bool Success, string Output)> ImportConfigAsync(string path, bool replaceImport, bool allowAnyPath, bool jsonOutput, bool redactOutput)
    {
        LastRedactOutput = redactOutput;
        return Task.FromResult(ImportResult);
    }

    public Task<(bool Success, string Output)> PreviewConfigImportAsync(string path, bool replaceImport, bool allowAnyPath, bool jsonOutput, bool redactOutput) =>
        throw new NotSupportedException();
    public Task<string> GetNetworkListAsync(bool jsonOutput, bool redactOutput) =>
        NetworkListAsyncOverride?.Invoke()
        ?? Task.FromResult(jsonOutput ? "{\"Success\":true,\"Count\":0,\"Networks\":[]}" : "No networks detected.");
}
