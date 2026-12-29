using AudioPilot.Logging;
using AudioPilot.Models;

namespace AudioPilot.Cli
{
    public readonly record struct CliExecutionResult(int ExitCode, string? Output = null)
    {
        internal Action? AfterResponse { get; init; }
    }

    public interface ICliCommandRuntime
    {
        Task<CliExecutionResult> ExecuteUpdateAsync(CliCommand command) => Task.FromResult(CliCommandExecutor.BuildExecutionFailureResult(3, "update-unavailable", "Update controls are unavailable.", command.JsonOutput));
        Task<CliExecutionResult> ExecuteWindowLayoutAsync(CliCommand command) => Task.FromResult(
            CliCommandExecutor.BuildExecutionFailureResult(3, "window-layout-unavailable", "Window placement is unavailable.", command.JsonOutput));
        void ShowWindow();
        bool OpenPlayer() => false;
        Task<CliExecutionResult> ExecuteCreatorAsync(CliCommand command) => Task.FromResult(new CliExecutionResult(3));
        Task<CliExecutionResult> ExecuteGroupAsync(CliCommand command) => Task.FromResult(new CliExecutionResult(3));
        void HideWindow();
        Task<CliExecutionResult> PrepareExitAsync(bool jsonOutput) => Task.FromResult(
            CliCommandExecutor.BuildExecutionFailureResult(3, "ui-host-unavailable", "Exit requires a running AudioPilot instance.", jsonOutput));
        Task<bool> ShowWindowAsync()
        {
            ShowWindow();
            return Task.FromResult(true);
        }
        Task<bool> HideWindowAsync()
        {
            HideWindow();
            return Task.FromResult(true);
        }
        Task<CliExecutionResult> ExecuteAppAudioAsync(CliCommand command);
        Task<CliExecutionResult> ExecuteAppRoutingAsync(CliCommand command);
        CliExecutionResult GetBrowserStatus(bool jsonOutput) => CliCommandExecutor.BuildExecutionFailureResult(
            3, "ui-host-unavailable", "Browser status requires a running AudioPilot instance.", jsonOutput);
        Task<bool> ChangePlayerPinAsync(bool clear) => Task.FromResult(false);
        Task<decimal?> GetSeekStepAsync(SeekStepOperation operation) => Task.FromResult<decimal?>(null);
        void MediaPlayPause();
        void MediaNextTrack();
        void MediaPreviousTrack();
        Task<MediaSeekResult> MediaSeekAsync(bool backward, decimal? seconds);
        Task<MediaPlaybackResult> MediaSetPlayingAsync(bool playing);
        Task<string> GetMediaStatusAsync(bool jsonOutput, bool redactOutput);
        Task<bool> ToggleMuteInputAsync();
        Task<bool> SetMuteInputAsync(bool enabled);
        Task<bool> ToggleMuteOutputAsync();
        Task<bool> SetMuteOutputAsync(bool enabled);
        Task<bool> ToggleDeafenAsync();
        Task<bool> SetDeafenAsync(bool enabled);
        bool ToggleListenToInput();
        bool SetListenToInput(bool enabled);
        string? GetMuteStatus(string target, bool jsonOutput);
        string GetListenStatus(bool jsonOutput, bool redactOutput);
        (bool Success, string Output) GetVolume(bool playback, string? deviceId, bool jsonOutput, bool redactOutput = false);
        (bool Success, string Output) SetVolume(bool playback, string? deviceId, float percent, bool jsonOutput, bool redactOutput = false, bool relative = false);
        /// <summary>Returns detached routines for read-only CLI queries without exposing live settings.</summary>
        IReadOnlyList<AudioRoutine> GetRoutinesSnapshot();
        Task<CliExecutionResult> RunRoutineAsync(string routineSelector, bool jsonOutput, bool redactOutput);
        Task<CliExecutionResult> CheckRoutineAsync(string routineSelector, bool jsonOutput, bool redactOutput);
        CliExecutionResult PauseAutomaticRoutines(int? minutes, bool jsonOutput) => BuildAutomaticRoutineHostUnavailable(jsonOutput);
        CliExecutionResult ResumeAutomaticRoutines(bool jsonOutput) => BuildAutomaticRoutineHostUnavailable(jsonOutput);
        private static CliExecutionResult BuildAutomaticRoutineHostUnavailable(bool jsonOutput) =>
            CliCommandExecutor.BuildExecutionFailureResult(3, "ui-host-unavailable", "Automatic routine controls require a running AudioPilot instance.", jsonOutput);
        Task<CliExecutionResult> SetRoutineEnabledAsync(string routineSelector, bool enabled, bool jsonOutput, bool redactOutput);
        Task<CliExecutionResult> CreateRoutineAsync(string path, bool allowAnyPath, bool jsonOutput, bool redactOutput);
        Task<CliExecutionResult> UpdateRoutineAsync(string routineSelector, string path, bool allowAnyPath, bool jsonOutput, bool redactOutput);
        Task<CliExecutionResult> DeleteRoutineAsync(string routineSelector, bool jsonOutput, bool redactOutput);
        Task<CliExecutionResult> ImportRoutinesAsync(string path, bool replaceImport, bool allowAnyPath, bool jsonOutput, bool redactOutput);
        ValueTask<bool> SwitchOutputAsync(bool muteInput, bool muteOutput, bool deafen, bool reverse);
        ValueTask<bool> SwitchInputAsync(bool reverse);
        Task<CliExecutionResult> SwitchToDeviceAsync(CliCommand command);
        Task RefreshAsync();
        Task<bool> SetStartupEnabledAsync(bool enabled);
        bool OpenStartupSettings();
        string GetStartupStatus(bool jsonOutput);
        CliExecutionResult ExplainAudio(uint? pid, bool jsonOutput, bool redactOutput) =>
            CliCommandExecutor.BuildExecutionFailureResult(3, "ui-host-unavailable", "Explaining audio requires a running AudioPilot instance.", jsonOutput);
        Task<CliExecutionResult> CheckReferencesAsync(bool jsonOutput, bool redactOutput);
        string GetFallbackStatus(bool jsonOutput, bool redactOutput);
        string GetStatus(bool jsonOutput, bool redactOutput);
        string GetDiagnosticsStatus(bool jsonOutput, bool showPaths, bool redactOutput);
        Task<(bool Success, string Output)> TestProcessMonitorAsync(bool jsonOutput);
        string GetDiagnosticsHistory(bool jsonOutput, int? limit, string? type, bool redactOutput);
        (bool Found, string Output) GetDiagnosticsHistoryDetail(string opId, bool jsonOutput, bool redactOutput);
        string GetDeviceList(bool output, bool jsonOutput, bool redactOutput);
        string GetMidiPortList(IReadOnlyList<string> ports, bool jsonOutput, bool redactOutput) => CliDeviceQueryOperation.GetMidiPortList(ports, null, jsonOutput, redactOutput);
        (bool Found, string Output) GetDevice(bool output, string selector, bool jsonOutput, bool redactOutput);
        (bool Found, string Output) FindDevices(bool output, string query, bool jsonOutput, bool redactOutput);
        string GetCycle(bool output, bool jsonOutput, bool redactOutput);
        (bool IsValid, string Output) GetCycleValidation(bool output, bool jsonOutput, bool redactOutput);
        (bool CanSwitch, string Output) GetCycleTest(bool output, bool jsonOutput, bool redactOutput);
        Task<(bool Success, string Output)> AddCycleDeviceAsync(bool output, string deviceId, bool jsonOutput, bool redactOutput);
        Task<(bool Success, string Output)> RemoveCycleDeviceAsync(bool output, string deviceId, bool jsonOutput, bool redactOutput);
        Task<(bool Success, string Output)> ReorderCycleAsync(bool output, IReadOnlyList<string> deviceIds, bool jsonOutput, bool redactOutput);
        Task<(bool Success, string Output)> SetOutputCycleCapAsync(string deviceId, string capValue, bool jsonOutput, bool redactOutput) => Task.FromResult((false, CliCycleManager.FormatMutationFailure("set-cap", "Per-device volume caps are unavailable.", jsonOutput, redactOutput)));
        Task<(bool Success, string Output)> SetOutputCycleBalanceAsync(string deviceId, string balanceValue, bool jsonOutput, bool redactOutput) => Task.FromResult((false, CliCycleManager.FormatMutationFailure("set-balance", "Per-device stereo balance is unavailable.", jsonOutput, redactOutput)));
        (bool CanSwitch, string Output) PreviewSwitch(bool output, bool reverse, bool jsonOutput, bool redactOutput);
        string? GetCurrentDeviceId(bool output);
        Task<(bool Found, string Output)> WaitForDeviceAsync(string deviceId, int timeoutMs, bool outputOnly, bool inputOnly, bool jsonOutput, bool redactOutput);
        (bool Found, string? Value, string? Error) GetConfig(string key);
        string GetConfigList(bool jsonOutput);
        Task<(bool Updated, string? Error)> SetConfigAsync(string key, string value);
        (bool Found, string? Value, string? Error) GetRuntime(string key);
        string GetRuntimeList(bool jsonOutput);
        (bool Updated, string? Error) SetRuntime(string key, string value);
        (int Count, string? Value, string? Error) ResetRuntime(string key);
        (bool IsValid, string Output) GetConfigValidation(bool jsonOutput, bool redactOutput);
        Task<CliExecutionResult> ValidateConfigFileAsync(string path, bool allowAnyPath, bool jsonOutput, bool redactOutput);
        Task<(bool Success, string Output)> ExportLogsAsync(string path, bool allowAnyPath, CliDiagnosticsExportDetailLevel detailLevel, bool jsonOutput, bool redactOutput);
        Task<(bool Success, string Output)> ExportDiagnosticBundleAsync(string path, bool allowAnyPath, CliDiagnosticsExportDetailLevel detailLevel, bool includeSensitive, bool jsonOutput);
        Task<(bool Success, string Output)> ResetPerAppAudioRoutingAsync(bool jsonOutput);
        Task<(bool Success, string Output)> PreviewConfigImportAsync(string path, bool replaceImport, bool allowAnyPath, bool jsonOutput, bool redactOutput);
        Task<(bool Success, string Output)> ExportRoutinesAsync(string path, bool allowAnyPath, bool jsonOutput, bool redactOutput);
        Task<(bool Success, string Output)> ExportConfigAsync(string path, bool allowAnyPath, bool jsonOutput, bool redactOutput);
        Task<(bool Success, string Output)> ImportConfigAsync(string path, bool replaceImport, bool allowAnyPath, bool jsonOutput, bool redactOutput);
        Task<string> GetNetworkListAsync(bool jsonOutput, bool redactOutput);
    }

    public static partial class CliCommandExecutor
    {
        public static async Task<CliExecutionResult> ExecuteAsync(CliCommand command, ICliCommandRuntime runtime)
        {
            using var language = CliLanguage.Use(command.JsonOutput ? "en" : command.Language ?? CliLanguage.Code);
            using var trace = OperationTrace.Start($"cli-{command.Action}");
            string? previousDirectory = CliPathPolicy.WorkingDirectory;
            CliPathPolicy.WorkingDirectory = command.WorkingDirectory;
            try
            {
                CliExecutionResult result = command.Action switch
                {
                    CliAction.None => new CliExecutionResult(0),
                    CliAction.Update => await runtime.ExecuteUpdateAsync(command),
                    CliAction.WindowStatus or CliAction.WindowSet or CliAction.WindowReset => await runtime.ExecuteWindowLayoutAsync(command),
                    CliAction.Exit => await runtime.PrepareExitAsync(command.JsonOutput),
                    CliAction.MixGet or CliAction.MixSet or CliAction.MixAdjust or CliAction.MixReset or
                    CliAction.TargetAdjust or CliAction.TargetMute or CliAction.OpenPanel =>
                        await runtime.ExecuteCreatorAsync(command),
                    CliAction.MediaOpen => runtime.OpenPlayer()
                        ? new CliExecutionResult(0, command.JsonOutput ? CliOutputFormatter.SerializeCliJson(new { Action = "open" }) : null)
                        : BuildErrorResult(3, "media-open-unavailable", "Now playing requires a running desktop app.", command.JsonOutput),
                    CliAction.AppGroupList or CliAction.AppGroupGet or CliAction.AppGroupAdjust or CliAction.AppGroupMute =>
                        await runtime.ExecuteGroupAsync(command),
                    CliAction.Show => await runtime.ShowWindowAsync()
                                            ? new CliExecutionResult(0)
                                            : BuildExecutionFailureResult(7, "window-show-failed", "AudioPilot could not display its main window.", command.JsonOutput),
                    CliAction.Hide => await runtime.HideWindowAsync()
                                            ? new CliExecutionResult(0)
                                            : BuildExecutionFailureResult(7, "window-hide-failed", "AudioPilot could not hide its main window.", command.JsonOutput),
                    CliAction.BrowserStatus => runtime.GetBrowserStatus(command.JsonOutput),
                    CliAction.MediaCycle or CliAction.MediaUnpin or CliAction.MediaSeekStep or CliAction.MediaPlayPause or CliAction.MediaPlay or CliAction.MediaPause or CliAction.MediaNextTrack or CliAction.MediaPreviousTrack or CliAction.MediaStatus or CliAction.MediaSeek => await ExecuteMediaCommandAsync(command, runtime),
                    CliAction.MuteInputToggle or CliAction.MuteInputOn or CliAction.MuteInputOff or CliAction.MuteOutputToggle or CliAction.MuteOutputOn or CliAction.MuteOutputOff or CliAction.DeafenToggle or CliAction.DeafenOn or CliAction.DeafenOff or CliAction.ListenToggle or CliAction.ListenOn or CliAction.ListenOff or CliAction.VolumeGetOutput or CliAction.VolumeGetInput or CliAction.VolumeSetOutput or CliAction.VolumeSetInput or CliAction.VolumeAdjustOutput or CliAction.VolumeAdjustInput or CliAction.SwitchOutput or CliAction.SwitchInput or CliAction.SwitchOutputToDevice or CliAction.SwitchInputToDevice => await ExecuteMediaAndVolumeCommandAsync(command, runtime),
                    CliAction.AudioExplain => runtime.ExplainAudio(null, command.JsonOutput, command.RedactOutput),
                    CliAction.AppExplain => command.Key?.StartsWith("pid:", StringComparison.Ordinal) == true
                        && int.TryParse(command.Key.AsSpan(4), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int pid) && pid > 0
                        ? runtime.ExplainAudio((uint)pid, command.JsonOutput, command.RedactOutput)
                        : BuildErrorResult(2, "invalid-process-id", "Use a positive process ID.", command.JsonOutput),
                    CliAction.ReferencesCheck => await runtime.CheckReferencesAsync(command.JsonOutput, command.RedactOutput),
                    CliAction.FallbackStatus => new CliExecutionResult(0, runtime.GetFallbackStatus(command.JsonOutput, command.RedactOutput)),
                    CliAction.NetworkList => await ExecuteNetworkCommandAsync(command, runtime),
                    CliAction.RoutinePause or CliAction.RoutineResume or CliAction.RoutineList or CliAction.RoutineGet or CliAction.RoutineNext or CliAction.RoutineRun or CliAction.RoutineCheck or CliAction.RoutineEnable or CliAction.RoutineDisable or CliAction.RoutineCreate or CliAction.RoutineUpdate or CliAction.RoutineDelete or CliAction.RoutineImport or CliAction.RoutineExport or CliAction.DiagnosticsStatus or CliAction.DiagnosticsTestProcessMonitor or CliAction.DiagnosticsHistory or CliAction.DiagnosticsHistoryDetail or CliAction.DiagnosticsExportLogs or CliAction.DiagnosticsExportBundle or CliAction.DiagnosticsResetPerAppAudio => await ExecuteRoutinesAndDiagnosticsAsync(command, runtime),
                    CliAction.AppList or CliAction.AppListInput or CliAction.AppVolumeGet or CliAction.AppVolumeSet or CliAction.AppVolumeAdjust or CliAction.AppMuteOn or CliAction.AppMuteOff or CliAction.AppMuteToggle => await runtime.ExecuteAppAudioAsync(command),
                    CliAction.AppRouteListOutput or CliAction.AppRouteListInput or CliAction.AppRouteGetOutput or CliAction.AppRouteGetInput or CliAction.AppRouteSetOutput or CliAction.AppRouteSetInput or CliAction.AppRouteClearOutput or CliAction.AppRouteClearInput => await runtime.ExecuteAppRoutingAsync(command),
                    CliAction.WaitForDevice or CliAction.Refresh or CliAction.StartupEnable or CliAction.StartupDisable or CliAction.StartupStatus or CliAction.StartupOpen or CliAction.Status or CliAction.DevicesListOutput or CliAction.DevicesListInput or CliAction.DevicesListMidi or CliAction.DevicesGetOutput or CliAction.DevicesGetInput or CliAction.DevicesFindOutput or CliAction.DevicesFindInput or CliAction.CycleShowOutput or CliAction.CycleShowInput or CliAction.CycleValidateOutput or CliAction.CycleValidateInput or CliAction.CycleTestOutput or CliAction.CycleTestInput or CliAction.CycleAddOutput or CliAction.CycleAddInput or CliAction.CycleRemoveOutput or CliAction.CycleRemoveInput or CliAction.CycleReorderOutput or CliAction.CycleReorderInput or CliAction.CycleSetCapOutput or CliAction.CycleSetBalanceOutput or CliAction.ConfigGet or CliAction.ConfigList or CliAction.ConfigSet or CliAction.RuntimeGet or CliAction.RuntimeList or CliAction.RuntimeSet or CliAction.RuntimeReset or CliAction.ConfigValidate or CliAction.ConfigExport or CliAction.ConfigImport or CliAction.ConfigImportPreview => await ExecuteDevicesAndConfigAsync(command, runtime),
                    _ => BuildErrorResult(2, "unsupported-command", "Unsupported command.", command.JsonOutput),
                };
                if (command.Language != null && !command.JsonOutput && result.Output is { } text && CliLanguage.Code != "en")
                {
                    result = result with
                    {
                        Output = result.ExitCode == 0 ? CliMessages.LocalizeSuccess(command.Action, text) : CliMessages.Localize(text),
                    };
                }
                trace.Complete(result.ExitCode == 0 ? "success" : $"exit-{result.ExitCode}");
                return result;
            }
            catch (OperationCanceledException)
            {
                trace.Complete("cancelled");
                throw;
            }
            catch
            {
                trace.Complete("failed");
                throw;
            }
            finally
            {
                CliPathPolicy.WorkingDirectory = previousDirectory;
            }
        }

        public static CliExecutionResult BuildRuntimeUnavailableResult(bool jsonOutput)
        {
            return BuildErrorResult(3, "app-not-ready", "App is not ready.", jsonOutput);
        }

        public static CliExecutionResult BuildExecutionFailureResult(int exitCode, string errorCode, string message, bool jsonOutput)
        {
            return BuildErrorResult(exitCode, errorCode, message, jsonOutput);
        }

        public static string BuildJsonErrorPayload(int exitCode, string errorCode, string message)
        {
            return CliOutputFormatter.SerializeCliErrorJson(exitCode, errorCode, message);
        }

        private static CliExecutionResult BuildErrorResult(int exitCode, string errorCode, string message, bool jsonOutput)
        {
            if (!jsonOutput)
            {
                return new CliExecutionResult(exitCode, CliHostUtilities.FormatTextError(errorCode, message));
            }

            string output = BuildJsonErrorPayload(exitCode, errorCode, message);
            return new CliExecutionResult(exitCode, output);
        }

        private static IReadOnlyList<string> SplitDeviceIds(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return [];
            }

            return [.. value
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(static id => !string.IsNullOrWhiteSpace(id))];
        }

        private static async Task<CliExecutionResult> ExecuteNetworkCommandAsync(CliCommand command, ICliCommandRuntime runtime)
        {
            try
            {
                return new CliExecutionResult(
                    0,
                    await runtime.GetNetworkListAsync(command.JsonOutput, command.RedactOutput));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Logging.Logger.Instance.Error("CliCommandExecutor", "cli-network-list-failed", nameof(ExecuteNetworkCommandAsync), ex);
                return BuildErrorResult(7, "network-list-failed", "Failed to scan networks.", command.JsonOutput);
            }
        }
    }
}
