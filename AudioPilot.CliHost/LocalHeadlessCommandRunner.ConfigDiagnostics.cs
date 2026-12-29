using AudioPilot.Cli;
using AudioPilot.Coordinators;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.UI;

namespace AudioPilot.CliHost
{
    internal sealed partial class LocalHeadlessCommandRunner
    {
        public Task RefreshAsync()
        {
            return Task.CompletedTask;
        }

        public async Task<(bool Success, string Output)> TestProcessMonitorAsync(bool jsonOutput)
        {
            ProcessMonitorDiagnosticResult result = await ProcessMonitorDiagnosticService.RunAsync(cancellationToken: GetLifetimeToken()).ConfigureAwait(false);
            return (result.Success, CliOutputFormatter.FormatProcessMonitorDiagnostic(result, jsonOutput));
        }

        public Task<bool> SetStartupEnabledAsync(bool enabled) => Task.FromResult(SetStartupEnabled(enabled));

        public bool SetStartupEnabled(bool enabled)
        {
            try
            {
                Settings currentSettings = LoadSettings();
                Settings updatedSettings = AppSettingsWorkflowCoordinator.CloneSettings(currentSettings);
                updatedSettings.Startup.Enabled = enabled;
                return StartupService.ApplyRegistration(enabled, updatedSettings.Startup.UseTaskScheduler,
                    () => SettingsService.SaveSettings(updatedSettings), allowIncompleteDisable: true) == StartupRegistrationOutcome.Applied;
            }
            catch
            {
                return false;
            }
        }

        public bool OpenStartupSettings()
        {
            return false;
        }

        public string GetStartupStatus(bool jsonOutput)
        {
            return CliOutputFormatter.FormatStartupStatus(StartupService.IsInStartupWithValidPath(), jsonOutput);
        }

        public string GetStatus(bool jsonOutput, bool redactOutput)
        {
            Settings settings = LoadSettings();
            return CliDiagnosticsOperation.FormatStatus(
                settings,
                StartupService.IsInStartupWithValidPath(),
                GetActiveOutputDeviceInfos(),
                GetActiveInputDeviceInfos(),
                settings.DeviceSwitching.Output.CycleDevices.Count,
                settings.DeviceSwitching.Input.CycleDevices.Count,
                AudioService.GetCurrentInputListenStatus(),
                jsonOutput,
                redactOutput);
        }

        public string GetDiagnosticsStatus(bool jsonOutput, bool showPaths, bool redactOutput)
        {
            Settings settings = LoadSettings();
            var runtimeHealth = new RuntimeHealthSnapshot(
                DateTimeOffset.UtcNow,
                "headless",
                "inactive",
                null,
                null,
                null,
                _logger.TotalDroppedCount,
                Settings: SettingsService.CaptureHealth(settings.App.AutoSaveEnabled, savePending: false),
                Logging: _logger.CaptureHealth(),
                AudioWorker: ComThreadingHelper.CaptureRuntimeHealth());

            return CliDiagnosticsOperation.FormatDiagnosticsStatus(
                settings,
                SettingsService.GetSettingsPath(),
                GetLogRootDirectory(),
                runtimeHealth,
                jsonOutput,
                showPaths,
                redactOutput);
        }

        public (bool Success, string Output) ExportLogs(string path, bool allowAnyPath, CliDiagnosticsExportDetailLevel detailLevel, bool jsonOutput, bool redactOutput) =>
            CliDiagnosticsOperation.ExportLogs(
                path,
                SettingsService.GetSettingsPath(),
                GetLogRootDirectory(),
                allowAnyPath,
                detailLevel,
                jsonOutput,
                redactOutput,
                _logger,
                "LocalHeadlessCommandRunner",
                nameof(ExportLogs));

        public async Task<(bool Success, string Output)> ExportDiagnosticBundleAsync(string path, bool allowAnyPath, CliDiagnosticsExportDetailLevel detailLevel, bool includeSensitive, bool jsonOutput)
        {
            var (success, output, _) = await CliDiagnosticsOperation.ExportDiagnosticBundleAsync(
                path,
                SettingsService.GetSettingsPath(),
                GetLogRootDirectory(),
                allowAnyPath,
                detailLevel,
                includeSensitive,
                jsonOutput,
                redact => GetDiagnosticsStatus(jsonOutput: true, showPaths: includeSensitive, redactOutput: redact),
                redact => GetDiagnosticsHistory(jsonOutput: true, limit: 100, type: null, redactOutput: redact),
                redact => GetConfigValidation(jsonOutput: true, redactOutput: redact).Output,
                (redact, token) => CliDiagnosticsOperation.CaptureBundleMediaStatusAsync(
                    ct => new MediaOverlayCommandService().GetPlayerSnapshotAsync(MediaPlayerPreference.From(LoadSettings(readOnly: true)), throwOnCaptureFailure: true, ct),
                    redact,
                    token),
                _logger,
                "LocalHeadlessCommandRunner",
                nameof(ExportDiagnosticBundleAsync),
                runExportOnThreadPool: false,
                GetLifetimeToken()).ConfigureAwait(false);
            return (success, output);
        }

        public async Task<(bool Success, string Output)> ResetPerAppAudioRoutingAsync(bool jsonOutput)
        {
            try
            {
                PerAppAudioRoutingResetResult result = await AudioService.ResetAllPerAppAudioRoutingAsync(GetLifetimeToken()).ConfigureAwait(false);
                return (result.Success, CliOutputFormatter.FormatPerAppAudioResetResult(result, jsonOutput));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.Error("LocalHeadlessCommandRunner", "cli-reset-per-app-audio-failed", nameof(ResetPerAppAudioRoutingAsync), ex);
                PerAppAudioRoutingResetResult failed = new(Success: false, HadAssignments: false);
                return (false, CliOutputFormatter.FormatPerAppAudioResetResult(failed, jsonOutput));
            }
        }

        public (bool Found, string? Value, string? Error) GetConfig(string key)
        {
            Settings settings = LoadSettings();
            bool found = CliConfigManager.TryGet(settings, key, out string value, out string? error);
            return (found, found ? value : null, error);
        }

        public string GetConfigList(bool jsonOutput)
        {
            return CliOutputFormatter.FormatSupportedKeyList("config", CliConfigManager.GetKnownKeys(), jsonOutput);
        }

        public (bool Updated, string? Error) SetConfig(string key, string value)
        {
            Settings previous = LoadSettings();
            Settings settings = previous.Clone();
            if (!CliConfigTransferOperation.TryApplyConfigSet(previous, settings, key, value, out string? error))
            {
                return (false, error);
            }

            try
            {
                bool forceStartup = CliConfigTransferOperation.IsForcedStartupConfigKey(key, settings);
                StartupRegistrationOutcome startupOutcome = StartupRegistrationOutcome.Applied;
                SettingsPersistenceTransaction.Save(previous, settings, candidate => SettingsService.SaveSettings(candidate),
                    (candidate, persist) => startupOutcome = StartupService.ApplyRegistration(
                        candidate.Startup.Enabled,
                        candidate.Startup.UseTaskScheduler,
                        persist,
                        allowIncompleteDisable: forceStartup && !candidate.Startup.Enabled),
                    forceStartup: forceStartup);

                _logger.ApplyLogLevel(settings);
                if (key.Trim().Equals("generate-device-reference-file", StringComparison.OrdinalIgnoreCase)
                    && !RetireDeviceReferences(settings.Diagnostics.DeviceReferenceFileMode))
                    return (false, IncompleteReferenceCleanup);
                return startupOutcome == StartupRegistrationOutcome.Applied
                    ? (true, null)
                    : (false, CliConfigTransferOperation.IncompleteStartupDisableMessage);
            }
            catch (Exception ex)
            {
                _logger.Error("LocalHeadlessCommandRunner", "cli-config-set-failed", nameof(SetConfig), ex);
                return (false, ex is InvalidDataException ? ex.Message : "Failed to persist config value.");
            }
        }

        private const string IncompleteReferenceCleanup =
            "Settings were saved, but AudioPilot could not remove the previous DEVICES.txt export. Check file access and retry.";

        // The GUI queues this cleanup with inventory refreshes. A headless write has no refresh loop.
        private bool RetireDeviceReferences(DeviceReferenceFileMode mode) => mode switch
        {
            DeviceReferenceFileMode.Off => SettingsService.DeleteDeviceReferenceFiles(),
            DeviceReferenceFileMode.Hashed => SettingsService.DeleteDeviceReferenceFiles(plaintextOnly: true),
            _ => true,
        };

        public (bool Found, string? Value, string? Error) GetRuntime(string key)
        {
            _ = LoadSettings();
            bool found = CliRuntimeManager.TryGet(key, out string value, out string? error);
            return (found, found ? value : null, error);
        }

        public string GetRuntimeList(bool jsonOutput)
        {
            _ = LoadSettings();
            return CliOutputFormatter.FormatSupportedKeyList("runtime", CliRuntimeManager.GetKnownKeys(), jsonOutput);
        }

        public (int Count, string? Value, string? Error) ResetRuntime(string key) =>
            (0, null, "Runtime changes require a running AudioPilot instance.");

        public (bool Updated, string? Error) SetRuntime(string key, string value)
        {
            _ = LoadSettings();
            return CliRuntimeManager.TrySet(key, value, out string? error)
                ? (true, null)
                : (false, error);
        }

        public string GetDiagnosticsHistory(bool jsonOutput, int? limit, string? type, bool redactOutput) =>
            CliDiagnosticsOperation.GetExecutionHistory(_executionHistory, jsonOutput, limit, type, redactOutput);

        public (bool Found, string Output) GetDiagnosticsHistoryDetail(string opId, bool jsonOutput, bool redactOutput) =>
            CliDiagnosticsOperation.GetExecutionHistoryDetail(_executionHistory, opId, jsonOutput, redactOutput);

        public Task<CliExecutionResult> ValidateConfigFileAsync(string path, bool allowAnyPath, bool jsonOutput, bool redactOutput) =>
            CliConfigFileValidator.ValidateAsync(path, SettingsService.GetSettingsPath(), allowAnyPath, jsonOutput, redactOutput, GetLifetimeToken());

        public (bool IsValid, string Output) GetConfigValidation(bool jsonOutput, bool redactOutput)
        {
            Settings settings = LoadSettings();
            SettingsDiagnosticsResult diagnostics = SettingsValidationService.EvaluateDiagnostics(
                settings,
                GetActiveOutputDeviceInfos(),
                GetActiveInputDeviceInfos());

            return CliDiagnosticsOperation.FormatConfigValidation(settings, diagnostics.Warnings, jsonOutput, redactOutput);
        }

        public (bool Success, string Output) ExportConfig(string path, bool allowAnyPath, bool jsonOutput, bool redactOutput) =>
            CliConfigTransferOperation.Export(
                LoadSettings().Clone(),
                path,
                SettingsService.GetSettingsPath(),
                allowAnyPath,
                jsonOutput,
                redactOutput,
                _logger,
                "LocalHeadlessCommandRunner",
                nameof(ExportConfig));

        public (bool Success, string Output) ImportConfig(string path, bool replaceImport, bool allowAnyPath, bool jsonOutput, bool redactOutput)
        {
            try
            {
                if (!CliConfigTransferOperation.TryResolveImportPath(path, SettingsService.GetSettingsPath(), allowAnyPath, jsonOutput, redactOutput, out string fullPath, out string? errorOutput))
                {
                    return (false, errorOutput!);
                }

                Settings current = _commandSettings ?? SettingsService.LoadSettingsReadOnly();
                string importJson = SettingsTransferService.ReadImportText(fullPath, SettingsService.ReadTextFileWithSettingsLock);
                CliConfigTransferOperation.EnsureNonEmptyImportJson(importJson);
                Settings imported = AppSettingsTransferCoordinator.PrepareImport(importJson, current, replaceImport);
                StartupRegistrationOutcome startupOutcome = StartupRegistrationOutcome.Applied;
                SettingsPersistenceTransaction.Save(
                    current,
                    imported,
                    candidate => SettingsService.SaveSettings(candidate),
                    (candidate, persist) => startupOutcome = StartupService.ApplyRegistration(
                        candidate.Startup.Enabled,
                        candidate.Startup.UseTaskScheduler,
                        persist,
                        allowIncompleteDisable: true));

                _logger.ApplyLogLevel(imported);
                bool cleanupFailed = (replaceImport || current.Diagnostics.DeviceReferenceFileMode != imported.Diagnostics.DeviceReferenceFileMode)
                    && !RetireDeviceReferences(imported.Diagnostics.DeviceReferenceFileMode);
                if (startupOutcome != StartupRegistrationOutcome.Applied || cleanupFailed)
                {
                    bool startupFailed = startupOutcome != StartupRegistrationOutcome.Applied;
                    string message = startupFailed ? CliConfigTransferOperation.IncompleteStartupDisableMessage : string.Empty;
                    if (cleanupFailed) message = startupFailed ? message + " " + IncompleteReferenceCleanup : IncompleteReferenceCleanup;
                    return CliConfigTransferOperation.BuildImportFailure(
                        startupFailed ? "config-import-startup-incomplete" : "config-import-reference-cleanup-incomplete",
                        message,
                        jsonOutput,
                        redactOutput);
                }

                return (true, CliConfigTransferOperation.FormatImportSuccessOutput(fullPath, replaceImport, jsonOutput, redactOutput));
            }
            catch (Exception ex)
            {
                return CliConfigTransferOperation.MapImportException(ex, _logger, "LocalHeadlessCommandRunner", nameof(ImportConfig), jsonOutput, redactOutput);
            }
        }

        public Task<(bool Success, string Output)> PreviewConfigImportAsync(string path, bool replaceImport,
            bool allowAnyPath, bool jsonOutput, bool redactOutput) => Task.FromResult(
            CliConfigFileValidator.PreviewImport(path, SettingsService.GetSettingsPath(), () => SettingsService.LoadSettingsReadOnly(),
                replaceImport, allowAnyPath, jsonOutput, redactOutput, GetLifetimeToken()));

        public Task<string> GetNetworkListAsync(bool jsonOutput, bool redactOutput) =>
            CliDiagnosticsOperation.GetNetworkListAsync(_logger, jsonOutput, redactOutput, GetLifetimeToken());

        private string? GetLogRootDirectory()
        {
            return _audioOverrides?.GetLogRootDirectory?.Invoke() ?? _logger.RootDirectory;
        }

        private void RecordCliActionHistory(ExecutionHistoryKind kind, string action, bool success, bool skipped, string summary, string? reason = null, string? target = null, string? outputDeviceName = null, string? inputDeviceName = null, bool? enabled = null, string? diagCode = null, double? elapsedMs = null, IReadOnlyDictionary<string, string>? details = null)
        {
            _executionHistory.Record(new ExecutionHistoryEntry(
                OpId: $"cli-{action}:{Guid.NewGuid():N}",
                TimestampUtc: DateTimeOffset.UtcNow,
                Kind: kind,
                Source: "cli",
                Action: action,
                Success: success,
                Skipped: skipped,
                Summary: summary,
                Reason: reason,
                OutputDeviceName: outputDeviceName,
                InputDeviceName: inputDeviceName,
                Target: target,
                Enabled: enabled,
                DiagCode: diagCode,
                ElapsedMs: elapsedMs,
                Details: details));
        }

        internal static bool DisposeForCleanup(IDisposable? disposable, string operation, string disposalTarget, ILogger? logger = null)
        {
            if (disposable == null)
            {
                return true;
            }

            try
            {
                disposable.Dispose();
                return true;
            }
            catch (Exception ex)
            {
                ILogger cleanupLogger = logger ?? Logger.Instance;
                if (cleanupLogger.IsEnabled(LogLevel.Trace))
                {
                    cleanupLogger.Trace(
                        "LocalHeadlessCommandRunner",
                        () => $"headless-cleanup-dispose-ignored | target={disposalTarget} exceptionType={ex.GetType().Name}",
                        operation);
                }

                return false;
            }
        }
    }
}
