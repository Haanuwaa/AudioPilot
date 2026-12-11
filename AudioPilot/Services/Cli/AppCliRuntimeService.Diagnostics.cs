using System.Diagnostics;
using System.IO;
using AudioPilot.Cli;
using AudioPilot.Logging;
using AudioPilot.Models;

namespace AudioPilot.Services.Cli;

internal sealed partial class AppCliRuntimeService
{
    internal async Task<string> GetNetworkListAsync(bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ShutdownToken);
        return await CliDiagnosticsOperation.GetNetworkListAsync(_logger, jsonOutput, redactOutput, linked.Token).ConfigureAwait(false);
    }

    internal async Task<bool> SetStartupEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        var (updated, _) = await SetConfigAsync("run-at-startup", enabled ? "true" : "false", cancellationToken);
        return updated;
    }

    internal bool IsStartupEnabled() => _startup.IsInStartupWithValidPath();

    internal bool OpenStartupSettings()
    {
        try
        {
            _callbacks.Host.ShowWindow();
            if ((CurrentSettings ?? _settings.LoadSettings()).Startup.UseTaskScheduler)
            {
                return TryOpenStartupSettingsUri(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "taskschd.msc"));
            }

            return TryOpenStartupSettingsUri("ms-settings:startupapps")
                || TryOpenStartupSettingsUri("shell:startup");
        }
        catch
        {
            return false;
        }
    }

    internal string GetStartupStatus(bool jsonOutput) =>
        CliOutputFormatter.FormatStartupStatus(IsStartupEnabled(), jsonOutput);

    internal string GetStatus(bool jsonOutput, bool redactOutput = false)
    {
        Settings settings = CurrentSettings ?? _settings.LoadSettings();
        ProcessLifecycleMonitorStatus processMonitor = _routineRuntime.ProcessMonitor is FallbackProcessLifecycleMonitor monitor
            ? monitor.GetStatus() : new(_routineRuntime.ProcessMonitor.IsRunning ? "active" : "inactive", null);

        return CliDiagnosticsOperation.FormatStatus(
            settings,
            IsStartupEnabled(),
            _callbacks.Devices.GetActiveOutputDevices(),
            _callbacks.Devices.GetActiveInputDevices(),
            _callbacks.Devices.GetOutputCycle().Count,
            _callbacks.Devices.GetInputCycle().Count,
            _audio.GetCurrentInputListenStatus(),
            jsonOutput,
            redactOutput,
            processMonitor.Mode,
            processMonitor.FallbackReason);
    }

    internal string GetDiagnosticsStatus(bool jsonOutput, bool showPaths, bool redactOutput = false) =>
        CliDiagnosticsOperation.FormatDiagnosticsStatus(
            CurrentSettings ?? _settings.LoadSettings(),
            _settings.GetSettingsPath(),
            _logger.RootDirectory,
            _callbacks.RoutinesAndDiagnostics.CaptureRuntimeHealth(),
            jsonOutput,
            showPaths,
            redactOutput);

    internal async Task<(bool Success, string Output)> TestProcessMonitorAsync(bool jsonOutput, CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ShutdownToken);
        ProcessMonitorDiagnosticResult result = await _callbacks.RoutinesAndDiagnostics.RunProcessMonitorDiagnosticAsync(linked.Token).ConfigureAwait(false);
        return (result.Success, CliOutputFormatter.FormatProcessMonitorDiagnostic(result, jsonOutput));
    }

    internal string GetDiagnosticsHistory(bool jsonOutput, int? limit, string? type, bool redactOutput = false) =>
        _callbacks.RoutinesAndDiagnostics.GetDiagnosticsHistoryOutput(jsonOutput, limit, type, redactOutput);

    internal (bool Found, string Output) GetDiagnosticsHistoryDetail(string opId, bool jsonOutput, bool redactOutput = false) =>
        _callbacks.RoutinesAndDiagnostics.GetDiagnosticsHistoryDetailOutput(opId, jsonOutput, redactOutput);

    internal (bool Success, string Output) ExportLogs(string path, bool allowAnyPath, CliDiagnosticsExportDetailLevel detailLevel, bool jsonOutput, bool redactOutput = false) =>
        CliDiagnosticsOperation.ExportLogs(
            path,
            _settings.GetSettingsPath(),
            _logger.RootDirectory,
            allowAnyPath,
            detailLevel,
            jsonOutput,
            redactOutput,
            _logger,
            "AppViewModel",
            nameof(ExportLogs));

    internal async Task<(bool Success, string Output)> ExportLogsAsync(string path, bool allowAnyPath, CliDiagnosticsExportDetailLevel detailLevel, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ShutdownToken);
        return await CliDiagnosticsOperation.ExportLogsAsync(
            path,
            _settings.GetSettingsPath(),
            _logger.RootDirectory,
            allowAnyPath,
            detailLevel,
            jsonOutput,
            redactOutput,
            _logger,
            "AppViewModel",
            nameof(ExportLogsAsync),
            linked.Token).ConfigureAwait(false);
    }

    internal async Task<(bool Success, string Output)> ExportDiagnosticBundleAsync(string path, bool allowAnyPath, CliDiagnosticsExportDetailLevel detailLevel, bool includeSensitive, bool jsonOutput, CancellationToken cancellationToken = default)
    {
        var (success, output, _) = await ExportDiagnosticBundleCoreAsync(path, allowAnyPath, detailLevel, includeSensitive, jsonOutput, cancellationToken);
        return (success, output);
    }

    internal async Task<(bool Success, string Output, DiagnosticBundleExportResult? Export)> ExportDiagnosticBundleCoreAsync(string path, bool allowAnyPath, CliDiagnosticsExportDetailLevel detailLevel, bool includeSensitive, bool jsonOutput, CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ShutdownToken);
        return await CliDiagnosticsOperation.ExportDiagnosticBundleAsync(
            path,
            _settings.GetSettingsPath(),
            _logger.RootDirectory,
            allowAnyPath,
            detailLevel,
            includeSensitive,
            jsonOutput,
            redact => GetDiagnosticsStatus(jsonOutput: true, showPaths: includeSensitive, redactOutput: redact),
            redact => GetDiagnosticsHistory(jsonOutput: true, limit: 100, type: null, redactOutput: redact),
            redact => GetConfigValidation(jsonOutput: true, redactOutput: redact).Output,
            CaptureDiagnosticBundleMediaStatusAsync,
            _logger,
            "AppViewModel",
            nameof(ExportDiagnosticBundleAsync),
            runExportOnThreadPool: true,
            linked.Token).ConfigureAwait(false);
    }

    internal Task<(string Json, DiagnosticBundleCollectionIssue? Issue)> CaptureDiagnosticBundleMediaStatusAsync(bool redactOutput, CancellationToken cancellationToken = default) =>
        CliDiagnosticsOperation.CaptureBundleMediaStatusAsync(
            token => AudioCommandCoordinator.GetCurrentMediaSnapshotAsync(throwOnCaptureFailure: true, token),
            redactOutput,
            cancellationToken);

    internal async Task<(bool Success, string Output)> ResetPerAppAudioRoutingAsync(bool jsonOutput, CancellationToken cancellationToken)
    {
        try
        {
            PerAppAudioRoutingResetResult result = await _callbacks.Audio.ResetPerAppAudioRoutingCoreAsync(cancellationToken);
            return (result.Success, CliOutputFormatter.FormatPerAppAudioResetResult(result, jsonOutput));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.Error("AppViewModel", "cli-reset-per-app-audio-failed", nameof(ResetPerAppAudioRoutingAsync), ex);
            PerAppAudioRoutingResetResult failed = new(Success: false, HadAssignments: false);
            return (false, CliOutputFormatter.FormatPerAppAudioResetResult(failed, jsonOutput));
        }
    }

    private static bool TryOpenStartupSettingsUri(string uri)
    {
        try
        {
            using Process? process = Process.Start(new ProcessStartInfo
            {
                FileName = uri,
                UseShellExecute = true,
            });

            return true;
        }
        catch
        {
            return false;
        }
    }
}
