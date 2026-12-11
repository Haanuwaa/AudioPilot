using AudioPilot.Constants;
using AudioPilot.Coordinators;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Diagnostics;

namespace AudioPilot.Cli;

/// <summary>Shared CLI diagnostics, status, network, log-archive, and support-bundle operations used by GUI and headless runtimes.</summary>
internal static class CliDiagnosticsOperation
{
    internal static string FormatDiagnostic(SettingsDiagnostic warning) =>
        $"[diag-code:{warning.Code}] {warning.Message} {warning.SuggestedAction}";

    internal static List<string> BuildDiagnosticMessages(IReadOnlyList<SettingsDiagnostic> warnings)
    {
        var messages = new List<string>(warnings.Count);
        for (int index = 0; index < warnings.Count; index++)
        {
            messages.Add(FormatDiagnostic(warnings[index]));
        }

        return messages;
    }

    internal static string FormatStatus(
        Settings settings,
        bool startupEnabled,
        IReadOnlyList<CycleDevice> outputDevices,
        IReadOnlyList<CycleDevice> inputDevices,
        int configuredOutputCycleCount,
        int configuredInputCycleCount,
        InputListenStatusSnapshot listenStatus,
        bool jsonOutput,
        bool redactOutput,
        string processMonitorMode = "inactive",
        string? processMonitorFallbackReason = null)
    {
        SettingsDiagnosticsResult diagnostics = SettingsValidationService.EvaluateDiagnostics(settings, outputDevices, inputDevices);
        List<string> warnings = BuildDiagnosticMessages(diagnostics.Warnings);

        return CliOutputFormatter.FormatStatusSnapshot(
            startupEnabled,
            outputDevices.Count,
            inputDevices.Count,
            configuredOutputCycleCount,
            configuredInputCycleCount,
            listenStatus.Enabled,
            listenStatus.MonitorTargetOutputDeviceName,
            warnings,
            jsonOutput,
            settings.DeviceSwitching.BluetoothReconnectEnabled,
            BluetoothReconnectRuntimeConfig.MaxAttempts,
            BluetoothReconnectRuntimeConfig.AttemptTimeoutMs,
            BluetoothReconnectRuntimeConfig.CooldownMs,
            BluetoothReconnectRuntimeConfig.OnlyLikelyBluetoothEndpoints,
            RuntimeTuningConfig.OutputSwitchDebounceMs,
            RuntimeTuningConfig.InputSwitchDebounceMs,
            RuntimeTuningConfig.SwitchRetryDelayMs,
            RuntimeTuningConfig.SwitchRetryMaxDelayMs,
            RuntimeTuningConfig.SwitchMaxRetries,
            RuntimeTuningConfig.HotplugRefreshDebounceMs,
            RuntimeTuningConfig.HotplugConnectedOverlaySuppressAfterSwitchMs,
            RuntimeTuningConfig.MixerSessionRefreshDebounceMs,
            RuntimeTuningConfig.MixerSnapshotCacheInteractiveMs,
            RuntimeTuningConfig.MixerSnapshotCacheBackgroundMs,
            RuntimeTuningConfig.ResumeHotkeyRetryDelayMs,
            RuntimeTuningConfig.MixerDiagnosticsSummaryWindowSeconds,
            RuntimeTuningConfig.MixerCacheWindowDiagnosticsLogEveryNRefreshes,
            RuntimeTuningConfig.BluetoothReconnectSuccessObservedRecheckIntervalMs,
            RuntimeTuningConfig.BluetoothReconnectTimeoutCircuitThreshold,
            RuntimeTuningConfig.BluetoothReconnectTimeoutCircuitOpenMs,
            redactOutput: redactOutput,
            processMonitorMode: processMonitorMode,
            processMonitorFallbackReason: processMonitorFallbackReason,
            listenMonitorTargetUnavailable: listenStatus.MonitorTargetUnavailable);
    }

    internal static string FormatDiagnosticsStatus(
        Settings settings,
        string settingsPath,
        string? logRootDirectory,
        RuntimeHealthSnapshot runtimeHealth,
        bool jsonOutput,
        bool showPaths,
        bool redactOutput)
    {
        LogFileInventory logInventory = LogArchiveExportService.GetInventory(logRootDirectory);
        string? settingsDirectory = Path.GetDirectoryName(settingsPath);
        string settingsBackupDirectory = Path.Combine(settingsDirectory ?? string.Empty, AppConstants.Files.BackupFolderName);
        List<string> settingsBackupFiles = GetSortedFiles(settingsBackupDirectory, AppConstants.Files.SettingsFileName + ".bak*");

        return CliOutputFormatter.FormatDiagnosticsStatus(
            new CliDiagnosticsSnapshot(
                logInventory.LogFilePath,
                logInventory.LogFileExists,
                logInventory.LogFileBytes,
                logInventory.LogBackupDirectory,
                logInventory.LogBackupFiles,
                AppConstants.Files.LogBackupRetentionCount,
                AppConstants.Logging.LogBackupMaxAgeDays,
                settingsPath,
                settingsBackupDirectory,
                settingsBackupFiles,
                AppConstants.Files.SettingsBackupRetentionCount,
                BluetoothReconnect: CliBluetoothReconnectSnapshot.Capture(settings.DeviceSwitching.BluetoothReconnectEnabled),
                RuntimeTuning: CliRuntimeTuningSnapshot.Capture(),
                Process: RuntimeProcessSnapshot.Capture(),
                RuntimeHealth: runtimeHealth),
            jsonOutput,
            includeSensitivePaths: showPaths,
            redactOutput: redactOutput);
    }

    internal static (bool IsValid, string Output) FormatConfigValidation(
        Settings settings,
        IReadOnlyList<SettingsDiagnostic> diagnostics,
        bool jsonOutput,
        bool redactOutput)
    {
        List<string> warnings = BuildDiagnosticMessages(diagnostics);
        CliConfigFileValidator.AppendDuplicateHotkeyWarnings(settings, warnings);
        return (warnings.Count == 0, CliOutputFormatter.FormatConfigValidation(warnings, jsonOutput, redactOutput));
    }

    internal static string GetExecutionHistory(
        ExecutionHistoryService history,
        bool jsonOutput,
        int? limit,
        string? type,
        bool redactOutput) =>
        CliOutputFormatter.FormatExecutionHistory(
            history.GetEntries(limit, TryParseExecutionHistoryKind(type)),
            jsonOutput,
            redactOutput);

    internal static (bool Found, string Output) GetExecutionHistoryDetail(
        ExecutionHistoryService history,
        string opId,
        bool jsonOutput,
        bool redactOutput)
    {
        ExecutionHistoryEntry? entry = history.GetEntry(opId);
        return entry == null
            ? (false, CliOutputFormatter.FormatExecutionHistoryNotFound(opId, jsonOutput, redactOutput))
            : (true, CliOutputFormatter.FormatExecutionHistoryDetail(entry, jsonOutput, redactOutput));
    }

    internal static ExecutionHistoryKind? TryParseExecutionHistoryKind(string? type) => type switch
    {
        null or "" => null,
        "routine" => ExecutionHistoryKind.Routine,
        "switch" => ExecutionHistoryKind.Switch,
        "media" => ExecutionHistoryKind.Media,
        "mute" => ExecutionHistoryKind.Mute,
        _ => null,
    };

    internal static async Task<string> GetNetworkListAsync(Logger logger, bool jsonOutput, bool redactOutput, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var wifiNetworks = await NativeWifiScanner.GetAvailableSsidsAsync(logger: logger, cancellationToken: cancellationToken).ConfigureAwait(false);
        HashSet<string> nlmNetworks = NetworkTriggerCoordinator.GetAvailableNetworkNames();
        HashSet<string> allNetworks = [.. wifiNetworks.Ssids, .. nlmNetworks];
        List<string> sortedNetworks = [.. allNetworks.Order()];
        return CliOutputFormatter.FormatNetworkList(sortedNetworks, jsonOutput, redactOutput, wifiNetworks.Warning);
    }

    internal static (bool Success, string Output) ExportLogs(
        string path,
        string settingsPath,
        string? logRootDirectory,
        bool allowAnyPath,
        CliDiagnosticsExportDetailLevel detailLevel,
        bool jsonOutput,
        bool redactOutput,
        Logger logger,
        string logComponent,
        string memberName)
    {
        try
        {
            if (!TryPrepareLogExport(path, settingsPath, allowAnyPath, jsonOutput, out string fullPath, out string? errorOutput))
            {
                return (false, errorOutput!);
            }

            LogArchiveExportResult result = LogArchiveExportService.ExportLogs(logRootDirectory, fullPath, redactOutput);
            return (true, CliOutputFormatter.FormatLogExportResult(result, detailLevel, jsonOutput, redactOutput));
        }
        catch (InvalidOperationException ex)
        {
            return (false, CliOutputFormatter.FormatCommandError(3, "diagnostics-export-logs-unavailable", ex.Message, jsonOutput));
        }
        catch (Exception ex)
        {
            logger.Error(logComponent, "cli-diagnostics-export-logs-failed", memberName, ex);
            return (false, CliOutputFormatter.FormatCommandError(3, "diagnostics-export-logs-failed", "Failed to export log archive.", jsonOutput));
        }
    }

    internal static async Task<(bool Success, string Output)> ExportLogsAsync(
        string path,
        string settingsPath,
        string? logRootDirectory,
        bool allowAnyPath,
        CliDiagnosticsExportDetailLevel detailLevel,
        bool jsonOutput,
        bool redactOutput,
        Logger logger,
        string logComponent,
        string memberName,
        CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryPrepareLogExport(path, settingsPath, allowAnyPath, jsonOutput, out string fullPath, out string? errorOutput))
            {
                return (false, errorOutput!);
            }

            LogArchiveExportResult result = await Task.Run(
                () =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return LogArchiveExportService.ExportLogs(logRootDirectory, fullPath, redactOutput);
                },
                cancellationToken).ConfigureAwait(false);
            return (true, CliOutputFormatter.FormatLogExportResult(result, detailLevel, jsonOutput, redactOutput));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (InvalidOperationException ex)
        {
            return (false, CliOutputFormatter.FormatCommandError(3, "diagnostics-export-logs-unavailable", ex.Message, jsonOutput));
        }
        catch (Exception ex)
        {
            logger.Error(logComponent, "cli-diagnostics-export-logs-failed", memberName, ex);
            return (false, CliOutputFormatter.FormatCommandError(3, "diagnostics-export-logs-failed", "Failed to export log archive.", jsonOutput));
        }
    }

    internal static async Task<(bool Success, string Output, DiagnosticBundleExportResult? Export)> ExportDiagnosticBundleAsync(
        string path,
        string settingsPath,
        string? logRootDirectory,
        bool allowAnyPath,
        CliDiagnosticsExportDetailLevel detailLevel,
        bool includeSensitive,
        bool jsonOutput,
        Func<bool, string> getDiagnosticsStatusJson,
        Func<bool, string> getDiagnosticsHistoryJson,
        Func<bool, string> getConfigValidationJson,
        Func<bool, CancellationToken, Task<(string Json, DiagnosticBundleCollectionIssue? Issue)>> captureMediaStatusAsync,
        Logger logger,
        string logComponent,
        string memberName,
        bool runExportOnThreadPool,
        CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!CliPathPolicy.TryResolveConfigPath(path, settingsPath, allowAnyPath, out string fullPath, out string? pathError))
            {
                return (false, CliOutputFormatter.FormatCommandError(3, "diagnostics-export-bundle-path-blocked", pathError ?? "Export path is not allowed.", jsonOutput), null);
            }

            if (!string.Equals(Path.GetExtension(fullPath), ".zip", StringComparison.OrdinalIgnoreCase))
            {
                const string message = "Only .zip diagnostic bundle exports are supported.";
                return (false, CliOutputFormatter.FormatCommandError(3, "diagnostics-export-bundle-invalid-path", message, jsonOutput), null);
            }

            bool redactBundleOutput = !includeSensitive;
            string statusJson = getDiagnosticsStatusJson(redactBundleOutput);
            string historyJson = getDiagnosticsHistoryJson(redactBundleOutput);
            string configValidationJson = getConfigValidationJson(redactBundleOutput);
            var (mediaJson, mediaIssue) = await captureMediaStatusAsync(redactBundleOutput, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            DiagnosticBundlePayloads payloads = new(
                StatusJson: statusJson,
                HistoryJson: historyJson,
                MediaStatusJson: mediaJson,
                ConfigValidationJson: configValidationJson,
                CollectionIssues: mediaIssue is { } issue ? [issue] : []);

            DiagnosticBundleExportResult result = runExportOnThreadPool
                ? await Task.Run(
                    () =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        return DiagnosticBundleExportService.ExportBundle(logRootDirectory, fullPath, payloads, includeSensitive);
                    },
                    cancellationToken).ConfigureAwait(false)
                : DiagnosticBundleExportService.ExportBundle(logRootDirectory, fullPath, payloads, includeSensitive);
            return (true, CliOutputFormatter.FormatDiagnosticBundleExportResult(result, detailLevel, jsonOutput), result);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.Error(logComponent, "cli-diagnostics-export-bundle-failed", memberName, ex);
            return (false, CliOutputFormatter.FormatCommandError(3, "diagnostics-export-bundle-failed", "Failed to export diagnostic bundle.", jsonOutput), null);
        }
    }

    internal static async Task<(string Json, DiagnosticBundleCollectionIssue? Issue)> CaptureBundleMediaStatusAsync(
        Func<CancellationToken, Task<MediaOverlaySessionSnapshot>> captureSnapshotAsync,
        bool redactOutput,
        CancellationToken cancellationToken)
    {
        try
        {
            MediaOverlaySessionSnapshot snapshot = await captureSnapshotAsync(cancellationToken).ConfigureAwait(false);
            return (CliOutputFormatter.FormatMediaStatus(snapshot, jsonOutput: true, redactOutput), null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var issue = new DiagnosticBundleCollectionIssue(
                "diagnostics/media-status.json",
                "diagnostics-bundle-media-status-unavailable",
                ex is MediaSnapshotUnavailableException unavailable ? unavailable.ErrorType : ex.GetType().Name);
            return (CliOutputFormatter.SerializeCliErrorJson(
                new
                {
                    Available = false,
                    issue.DiagCode,
                },
                3,
                issue.DiagCode,
                issue.ErrorType), issue);
        }
    }

    private static bool TryPrepareLogExport(
        string path,
        string settingsPath,
        bool allowAnyPath,
        bool jsonOutput,
        out string fullPath,
        out string? errorOutput)
    {
        if (!CliPathPolicy.TryResolveConfigPath(path, settingsPath, allowAnyPath, out fullPath, out string? pathError))
        {
            errorOutput = CliOutputFormatter.FormatCommandError(3, "diagnostics-export-logs-path-blocked", pathError ?? "Export path is not allowed.", jsonOutput);
            return false;
        }

        if (!string.Equals(Path.GetExtension(fullPath), ".zip", StringComparison.OrdinalIgnoreCase))
        {
            const string message = "Only .zip log exports are supported.";
            errorOutput = CliOutputFormatter.FormatCommandError(3, "diagnostics-export-logs-invalid-path", message, jsonOutput);
            return false;
        }

        errorOutput = null;
        return true;
    }

    private static List<string> GetSortedFiles(string directory, string pattern)
    {
        if (!Directory.Exists(directory))
        {
            return [];
        }

        try
        {
            string[] files = Directory.GetFiles(directory, pattern);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            return [.. files];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
