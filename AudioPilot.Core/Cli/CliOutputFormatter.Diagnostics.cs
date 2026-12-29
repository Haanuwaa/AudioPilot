using System.Text;
using AudioPilot.Logging;
using AudioPilot.Models;

namespace AudioPilot.Cli
{
    public static partial class CliOutputFormatter
    {
        internal static string FormatProcessMonitorDiagnostic(ProcessMonitorDiagnosticResult result, bool jsonOutput)
        {
            string message = result.Success
                ? "WMI process-start and process-stop event delivery confirmed."
                : result.Outcome == "probe-busy"
                    ? "Another process monitor test is still running or cleaning up. Wait before retrying."
                : result.Outcome == "access-denied"
                    ? "WMI process events were denied by Windows permissions. AudioPilot can use its polling fallback."
                    : $"WMI process-event test did not complete successfully: {result.Outcome}.";
            if (jsonOutput)
            {
                return result.Success
                    ? SerializeCliJson(result)
                    : SerializeCliErrorJson(result, 3, $"process-monitor-{result.Outcome}", message);
            }
            if (Localized)
            {
                var language = CliLanguage.Localization;
                string outcome = result.Success ? language["Diag_Succeeded"] : result.Outcome switch
                {
                    "probe-busy" => language["Diag_Busy"],
                    "access-denied" => Result("Denied"),
                    _ => language["Diag_Failed"],
                };
                return $"{language["Diag_ProcessMonitor"]} (WMI): {outcome} ({result.Outcome}){Environment.NewLine}" +
                    $"subscriptionStarted={result.SubscriptionStarted}, startEventReceived={result.StartEventReceived}, stopEventReceived={result.StopEventReceived}, administrator={result.IsAdministrator}{Environment.NewLine}" +
                    $"{Result("Reason")}: {result.FailureReason ?? language["Update_None"]}";
            }
            return $"{message}{Environment.NewLine}subscription started: {result.SubscriptionStarted}{Environment.NewLine}start event received: {result.StartEventReceived}{Environment.NewLine}stop event received: {result.StopEventReceived}{Environment.NewLine}administrator: {result.IsAdministrator}{Environment.NewLine}failure reason: {result.FailureReason ?? "none"}";
        }

        public static string FormatExecutionHistory(IReadOnlyList<ExecutionHistoryEntry> entries, bool jsonOutput, bool redactOutput = false)
        {
            CliExecutionHistoryEntrySnapshot[] snapshots =
            [
                .. entries.Select(entry => CreateExecutionHistorySnapshot(entry, redactOutput))
            ];

            return jsonOutput ? SerializeCliJson(new CliExecutionHistorySnapshot(snapshots)) : FormatExecutionHistoryText(snapshots);
        }

        internal static string FormatExecutionHistoryText(IReadOnlyList<CliExecutionHistoryEntrySnapshot> snapshots)
        {
            if (snapshots.Count == 0)
            {
                return Result("NoHistory");
            }

            var builder = new StringBuilder();
            foreach (CliExecutionHistoryEntrySnapshot entry in snapshots)
            {
                builder.Append(entry.TimestampUtc);
                builder.Append(" | ");
                builder.Append(entry.Kind);
                builder.Append(" | ");
                builder.Append(entry.Action);
                builder.Append(" | ");
                builder.Append(entry.Outcome);
                builder.Append(" | ");
                builder.Append(HistorySummary(entry));

                if (!string.IsNullOrWhiteSpace(entry.RoutineName))
                {
                    builder.Append(" | ").Append(Ui("routine", "Ui_RoutineName")).Append(": ");
                    builder.Append(entry.RoutineName);
                }

                if (!string.IsNullOrWhiteSpace(entry.OutputDeviceName))
                {
                    builder.Append(" | ").Append(Ui("output", "Common_Output")).Append(": ");
                    builder.Append(entry.OutputDeviceName);
                }

                if (!string.IsNullOrWhiteSpace(entry.InputDeviceName))
                {
                    builder.Append(" | ").Append(Ui("input", "Common_Input")).Append(": ");
                    builder.Append(entry.InputDeviceName);
                }

                if (!string.IsNullOrWhiteSpace(entry.Reason))
                {
                    builder.Append(" | ").Append(Result("Reason")).Append(": ");
                    builder.Append(entry.Reason);
                }

                if (!string.IsNullOrWhiteSpace(entry.DiagCode))
                {
                    builder.Append(" | ").Append(Ui("diag", "Ui_Diagnostics")).Append(": ");
                    builder.Append(entry.DiagCode);
                }

                if (entry.ElapsedMs.HasValue)
                {
                    builder.Append(" | elapsedMs: ");
                    builder.Append(entry.ElapsedMs.Value.ToString("F1", System.Globalization.CultureInfo.InvariantCulture));
                }

                builder.Append(" | opId: ");
                builder.AppendLine(entry.OpId);
            }

            return builder.ToString().TrimEnd();
        }

        public static string FormatExecutionHistoryDetail(ExecutionHistoryEntry entry, bool jsonOutput, bool redactOutput = false)
        {
            CliExecutionHistoryEntrySnapshot snapshot = CreateExecutionHistorySnapshot(entry, redactOutput);
            return jsonOutput ? SerializeCliJson(snapshot) : FormatExecutionHistoryDetailText(snapshot);
        }

        // Leave unstructured history records intact. A routine run can be rendered from
        // its typed fields, but only when the recorded summary uses the standard template.
        private static string? HistorySummary(CliExecutionHistoryEntrySnapshot item)
        {
            if (!Localized || item.Kind != "routine" || item.Action != "routine-run" || item.RoutineName == null ||
                item.Summary != ExecutionHistoryEntry.FormatRoutineRunSummary(item.RoutineName, item.Success, item.Skipped, item.AwaitingAppCompletion == true))
                return item.Summary;

            var language = CliLanguage.Localization;
            string key = item.Skipped ? "Routine_Skipped" : !item.Success ? "Diag_Failed" :
                item.AwaitingAppCompletion == true ? "Routine_LastRunWaitingForAppAudio" : "Diag_Completed";
            return $"{language.FormatKey("Validation_RoutineName", item.RoutineName)} · {language[key]}";
        }

        internal static string FormatExecutionHistoryDetailText(CliExecutionHistoryEntrySnapshot snapshot)
        {
            var lines = new List<string>
            {
                $"opId: {snapshot.OpId}",
                $"timestampUtc: {snapshot.TimestampUtc}",
                $"{Ui("kind", "Diag_Activity")}: {snapshot.Kind}",
                $"{Result("Source")}: {snapshot.Source}",
                $"{Ui("action", "Ui_Actions")}: {snapshot.Action}",
                $"{Ui("outcome", "Diag_Result")}: {snapshot.Outcome}",
                $"{Ui("success", "Enum_AppDialogKind_Success")}: {Flag(snapshot.Success)}",
                $"{Ui("skipped", "Routine_Skipped")}: {Flag(snapshot.Skipped)}",
                $"{Ui("summary", "Ui_Details")}: {HistorySummary(snapshot)}",
            };

            AppendOptionalDetailLine(lines, Result("Reason"), snapshot.Reason);
            AppendOptionalDetailLine(lines, "routineId", snapshot.RoutineId);
            AppendOptionalDetailLine(lines, Ui("routineName", "Ui_RoutineName"), snapshot.RoutineName);
            AppendOptionalDetailLine(lines, Result("Target"), snapshot.Target);
            AppendOptionalDetailLine(lines, Ui("outputDeviceName", "Ui_OutputTarget"), snapshot.OutputDeviceName);
            AppendOptionalDetailLine(lines, Ui("inputDeviceName", "Ui_InputTarget"), snapshot.InputDeviceName);
            AppendOptionalDetailLine(lines, "outputSucceeded", snapshot.OutputSucceeded?.ToString());
            AppendOptionalDetailLine(lines, "inputSucceeded", snapshot.InputSucceeded?.ToString());
            AppendOptionalDetailLine(lines, Ui("enabled", "Ui_Enabled"), snapshot.Enabled is bool enabled ? Flag(enabled) : null);
            AppendOptionalDetailLine(lines, "awaitingAppCompletion", snapshot.AwaitingAppCompletion?.ToString());
            AppendOptionalDetailLine(lines, "appOutputApplied", snapshot.AppOutputApplied?.ToString());
            AppendOptionalDetailLine(lines, "appInputApplied", snapshot.AppInputApplied?.ToString());
            AppendOptionalDetailLine(lines, "diagCode", snapshot.DiagCode);
            AppendOptionalDetailLine(lines, "traceId", snapshot.TraceId);
            AppendOptionalDetailLine(lines, "elapsedMs", snapshot.ElapsedMs?.ToString("F1", System.Globalization.CultureInfo.InvariantCulture));
            if (snapshot.Details is { Count: > 0 })
            {
                foreach (KeyValuePair<string, string> detail in snapshot.Details.OrderBy(static pair => pair.Key, StringComparer.OrdinalIgnoreCase))
                {
                    AppendOptionalDetailLine(lines, $"detail.{detail.Key}", detail.Value);
                }
            }

            return string.Join(Environment.NewLine, lines);
        }

        public static string FormatExecutionHistoryNotFound(string opId, bool jsonOutput, bool redactOutput = false)
        {
            opId = redactOutput ? RedactLabel(opId, "op-id") : opId;
            string message = !jsonOutput && Localized ? $"{CliLanguage.Localization["Settings_FindNoMatches"]} · opId '{opId}' · {CliLanguage.Localization["History_Header"]}."
                : $"No execution history entry with opId '{opId}' was found in the current session.";
            return FormatCommandError(5, "diagnostics-history-not-found", message, jsonOutput);
        }

        internal static string FormatDiagnosticsStatus(CliDiagnosticsSnapshot snapshot, bool jsonOutput,
            bool includeSensitivePaths = false, bool redactOutput = false)
        {
            bool displaySensitivePaths = includeSensitivePaths && !redactOutput;
            var status = snapshot with
            {
                LogFilePath = DisplayPath(snapshot.LogFilePath, displaySensitivePaths, filePath: true, redactOutput),
                LogBackupDirectory = DisplayPath(snapshot.LogBackupDirectory, displaySensitivePaths, filePath: false, redactOutput),
                LogBackupFiles = DisplayPaths(snapshot.LogBackupFiles, displaySensitivePaths, redactOutput),
                SettingsPath = DisplayPath(snapshot.SettingsPath, displaySensitivePaths, filePath: true, redactOutput),
                SettingsBackupDirectory = DisplayPath(snapshot.SettingsBackupDirectory, displaySensitivePaths, filePath: false, redactOutput),
                SettingsBackupFiles = DisplayPaths(snapshot.SettingsBackupFiles, displaySensitivePaths, redactOutput),
                PathsRedacted = !displaySensitivePaths,
            };
            RuntimeProcessSnapshot? process = status.Process;
            RuntimeHealthSnapshot? runtimeHealth = status.RuntimeHealth;

            if (jsonOutput)
            {
                return SerializeCliJson(status);
            }

            string baseOutput = $"{Result("Log")}: {status.LogFilePath}{Environment.NewLine}" +
                       $"{(Localized ? $"{Result("Log")} · {CliLanguage.Localization["Picker_Available"]}" : "log exists")}: {Flag(status.LogFileExists)}{Environment.NewLine}" +
                       $"{(Localized ? $"{Result("Log")} (B)" : "log bytes")}: {status.LogFileBytes}{Environment.NewLine}" +
                       $"{(Localized ? $"{Result("Log")} · {Result("Backups")} (dir)" : "log backup dir")}: {status.LogBackupDirectory}{Environment.NewLine}" +
                       $"{(Localized ? $"{Result("Log")} · {Result("Backups")}" : "log backups")}: {status.LogBackupFiles.Count}{Environment.NewLine}" +
                       $"{(Localized ? $"{Result("Log")} · {Result("Retention")}" : "log retention")}: count={status.LogBackupRetentionCount}, days={status.LogBackupMaxAgeDays}{Environment.NewLine}" +
                       $"{Ui("settings file", "Common_Settings")}: {status.SettingsPath}{Environment.NewLine}" +
                       $"{(Localized ? $"{CliLanguage.Localization["Common_Settings"]} · {Result("Backups")} (dir)" : "settings backup dir")}: {status.SettingsBackupDirectory}{Environment.NewLine}" +
                       $"{(Localized ? $"{CliLanguage.Localization["Common_Settings"]} · {Result("Backups")}" : "settings backups")}: {status.SettingsBackupFiles.Count}{Environment.NewLine}" +
                       $"{(Localized ? $"{CliLanguage.Localization["Common_Settings"]} · {Result("Retention")}" : "settings retention")}: count={status.SettingsBackupRetentionCount}{Environment.NewLine}" +
                       $"{Result("Redacted")}: {Flag(status.PathsRedacted)}";

            if (process != null)
                baseOutput += $"{Environment.NewLine}{Result("Process")}: pid={process.ProcessId}, architecture={process.Architecture}, allocatedBytes={process.AllocatedBytes}, managedBytes={process.ManagedBytes}, privateBytes={process.PrivateBytes}, handles={process.Handles}";

            if (runtimeHealth != null)
            {
                baseOutput += $"{Environment.NewLine}{(Localized ? "runtime" : "runtime host")}: {runtimeHealth.HostMode}{Environment.NewLine}{Ui("process monitor", "Diag_ProcessMonitor")}: {runtimeHealth.ProcessMonitorMode}";
                if (runtimeHealth.ProcessMonitorFallbackReason != null) baseOutput += $" ({runtimeHealth.ProcessMonitorFallbackReason})";
                baseOutput += $"{Environment.NewLine}{Ui("dropped log messages", "Diag_DroppedMessages")}: {runtimeHealth.DroppedLogMessages}";
                if (runtimeHealth.Hotkeys is { } hotkeys)
                {
                    string controllersSuffix = hotkeys.GamepadPollingActive && hotkeys.GamepadConnectedControllers is { Count: > 0 }
                        ? $", gamepadControllers={string.Join("; ", hotkeys.GamepadConnectedControllers)}"
                        : string.Empty;
                    string midiPorts = hotkeys.MidiOpenPortCount?.ToString(System.Globalization.CultureInfo.InvariantCulture)
                        ?? (hotkeys.MidiState == MidiInputState.Idle ? "dormant" : "unavailable");
                    baseOutput += $"{Environment.NewLine}{Ui("hotkeys", "Diag_Hotkeys")}: bindings={hotkeys.BindingCount}, captureSuspended={hotkeys.CaptureSuspended}, keyboardMessages={hotkeys.KeyboardMessageHostRunning}, keyboardHook={hotkeys.KeyboardHookRunning}, mouseHook={hotkeys.MouseHookRunning}, gamepadPolling={hotkeys.GamepadPollingActive}, gamepadBindings={hotkeys.GamepadBindingCount}, gamepadConnectedSlots={hotkeys.GamepadConnectedSlotCount?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "dormant"}{controllersSuffix}, midiActive={hotkeys.MidiActive}, midiBindings={hotkeys.MidiBindingCount}, midiVolumeMappings={hotkeys.MidiVolumeMappingCount}, midiOpenPorts={midiPorts}, midiBusyPorts={hotkeys.MidiBusyPortCount}, midiState={hotkeys.MidiState}";
                }
                if (runtimeHealth.RoutineWork is { } routines)
                    baseOutput += $"{Environment.NewLine}{Ui("automatic routines", "Tray_AutomaticRoutines")}: {(routines.AutomaticPaused ? Ui("paused", "Enum_UpdateJobPhase_Paused") : routines.HasAutomaticRoutines == false ? Ui("none configured", "Update_None") : routines.HasAutomaticRoutines == true ? Ui("active", "Diag_RoutineActive") : Ui("not paused", "Diag_NotPaused"))}{Environment.NewLine}{Result("ResumeUtc")}: {routines.AutomaticResumeUtc?.ToString("O") ?? Ui("not scheduled", "Update_None")}{Environment.NewLine}{Ui("routine work", "Diag_RoutineWork")}: active={routines.ActiveTasks}, deferred={routines.DeferredOperations}, debounceSlots={routines.DebounceSlots.Count}, stopping={routines.Stopping}, outputSessionMonitoring={routines.OutputSessionMonitoring}, inputSessionMonitoring={routines.InputSessionMonitoring}, activeAppAudioRuleSessions={routines.ActiveAppAudioRuleSessions}, pendingOutputLeases={routines.PendingOutputLeases}, pendingInputLeases={routines.PendingInputLeases}";
                if (runtimeHealth.Audio is { } audio)
                    baseOutput += $"{Environment.NewLine}{Ui("cached audio defaults", "Ui_AudioDefaults")}: output={audio.OutputDefault}, input={audio.InputDefault}, splitOutputRoles={audio.OutputRolesSplit}, splitInputRoles={audio.InputRolesSplit}, refreshPending={audio.RefreshPending}, stale={audio.Stale}, lastRefreshedUtc={audio.LastRefreshedUtc?.ToString("O") ?? "not sampled"}";
                if (runtimeHealth.AudioWorker is { } worker)
                    baseOutput += $"{Environment.NewLine}{Ui("audio worker", "Diag_AudioWorker")}: initialized={worker.Initialized}, running={worker.Running}, stopping={worker.ShuttingDown}, busy={worker.Busy}, queuedEntries={worker.QueuedEntries}/{worker.QueueCapacity}, activeMs={worker.ActiveOperationElapsedMs?.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) ?? "none"}, lastCompletedUtc={worker.LastCompletedUtc?.ToString("O") ?? "none"}";
                if (runtimeHealth.Settings is { } settings)
                    baseOutput += $"{Environment.NewLine}{Ui("settings health", "Common_Settings")}: autoSave={settings.AutoSaveEnabled}, pending={settings.SavePending}, fallbackStorage={settings.UsingFallback}, recoveryWarning={settings.RecoveryWarning}{Environment.NewLine}{Ui("last save", "Diag_LastSaveAttempt")}: utc={settings.LastSaveAttemptUtc?.ToString("O") ?? "none"}, succeeded={settings.LastSaveSucceeded?.ToString() ?? "not recorded"}, error={settings.LastSaveError ?? "none"}";
                if (runtimeHealth.Logging is { } logging)
                    baseOutput += $"{Environment.NewLine}{Ui("logging health", "Diag_LoggingState")}: level={logging.Level}, redaction={logging.RedactionEnabled}, queued={logging.QueuedMessages}, failedFileBatches={logging.FailedWriteBatches}, directoryError={logging.FileDirectoryError ?? "none"}{Environment.NewLine}{Ui("last log write", "Diag_LastFileWrite")}: utc={logging.LastWriteAttemptUtc?.ToString("O") ?? "none"}, succeeded={logging.LastWriteSucceeded?.ToString() ?? "not recorded"}, error={logging.LastWriteError ?? "none"}";
                if (runtimeHealth.Recovery is { } recovery)
                    baseOutput += $"{Environment.NewLine}{Ui("last resume recovery", "Diag_ResumeRecovery")}: utc={recovery.CompletedUtc:O}, succeeded={recovery.Succeeded}, hotkeyAttempts={recovery.HotkeyAttempts}, hotkeyFailures={recovery.HotkeyFailedCount}, audioRecovered={recovery.AudioRecovered?.ToString() ?? "unknown"}, devicesRefreshed={recovery.DevicesRefreshed?.ToString() ?? "unknown"}";
            }

            if (status.BluetoothReconnect == null && status.RuntimeTuning == null)
            {
                return baseOutput;
            }

            if (status.BluetoothReconnect == null)
            {
                return baseOutput + Environment.NewLine + BuildRuntimeText(status.RuntimeTuning);
            }

            string bluetoothText = BuildBluetoothText(status.BluetoothReconnect);

            string runtimeText = BuildRuntimeText(status.RuntimeTuning);

            if (string.IsNullOrWhiteSpace(runtimeText))
            {
                return baseOutput + Environment.NewLine + bluetoothText;
            }

            return baseOutput + Environment.NewLine + bluetoothText + Environment.NewLine + runtimeText;
        }

        internal static string FormatLogExportResult(LogArchiveExportResult result, CliDiagnosticsExportDetailLevel detailLevel, bool jsonOutput, bool redactOutput = false)
        {
            int missingAtExportCount = result.Entries.Count(static entry => entry.Status == "missing-at-export");
            int unavailableSourceCount = result.Entries.Count(static entry => entry.Status == "unavailable");
            int skippedCount = missingAtExportCount + unavailableSourceCount;
            int truncatedCount = result.Entries.Count(static entry => entry.Status == "truncated");
            bool partialExport = skippedCount > 0 || truncatedCount > 0;

            if (jsonOutput)
            {
                object payload = detailLevel == CliDiagnosticsExportDetailLevel.Manifest
                    ? new
                    {
                        Success = true,
                        DiagCode = "diagnostics-export-logs-success",
                        DetailLevel = "manifest",
                        PartialExport = partialExport,
                        MissingAtExportCount = missingAtExportCount,
                        UnavailableSourceCount = unavailableSourceCount,
                        TruncatedCount = truncatedCount,
                        ExportPath = FormatPath(result.ExportPath, redactOutput),
                        FileCount = result.ExportedFileCount,
                        result.ExportedBytes,
                        ArchiveFormat = "zip",
                        Entries = result.Entries.Select(entry => new
                        {
                            entry.Status,
                            entry.SourceKind,
                            SourcePath = FormatPath(entry.SourcePath, redactOutput),
                            entry.ArchiveEntry,
                            entry.Bytes,
                        }).ToArray(),
                    }
                    : new
                    {
                        Success = true,
                        DiagCode = "diagnostics-export-logs-success",
                        DetailLevel = "summary",
                        PartialExport = partialExport,
                        MissingAtExportCount = missingAtExportCount,
                        UnavailableSourceCount = unavailableSourceCount,
                        TruncatedCount = truncatedCount,
                        ExportPath = FormatPath(result.ExportPath, redactOutput),
                        FileCount = result.ExportedFileCount,
                        result.ExportedBytes,
                        ArchiveFormat = "zip",
                    };

                return SerializeCliJson(payload);
            }

            string fileLabel = result.ExportedFileCount == 1 ? "log file" : "log files";
            string summary = Localized ? $"[diag-code:diagnostics-export-logs-success] {Result("Exported")} · {Result("Log")} ({result.ExportedFileCount}): {FormatPath(result.ExportPath, redactOutput)}."
                : $"[diag-code:diagnostics-export-logs-success] Exported {result.ExportedFileCount} {fileLabel} to {FormatPath(result.ExportPath, redactOutput)}.";
            if (skippedCount > 0)
            {
                string skippedLabel = skippedCount == 1 ? "entry was" : "entries were";
                summary += Localized ? $" {CliLanguage.Localization["Tray_Unavailable"]}: {skippedCount}." : $" {skippedCount} additional {skippedLabel} unavailable during export.";
            }
            if (truncatedCount > 0)
            {
                summary += Localized ? $" {Result("PartialLog")}" : " Export limits truncated some log content or omitted backups. Use --detail manifest for details.";
            }

            if (detailLevel != CliDiagnosticsExportDetailLevel.Manifest)
            {
                return summary;
            }

            var builder = new StringBuilder(summary);
            builder.AppendLine();
            builder.Append("manifest:");

            for (int index = 0; index < result.Entries.Count; index++)
            {
                LogArchiveExportEntryResult entry = result.Entries[index];
                builder.AppendLine();
                builder.Append("- ");
                builder.Append(entry.Status);
                builder.Append(' ');
                builder.Append(entry.SourceKind);
                builder.Append(Localized ? " -> " : " log -> ");
                builder.Append(entry.ArchiveEntry);
                builder.Append(Localized ? $" · {Result("Source")}: " : " from ");
                builder.Append(FormatPath(entry.SourcePath, redactOutput));

                if (entry.Bytes > 0)
                {
                    builder.Append(" (");
                    builder.Append(entry.Bytes);
                    builder.Append(Localized ? " B)" : " bytes)");
                }
            }

            return builder.ToString();
        }

        internal static string FormatDiagnosticBundleExportResult(DiagnosticBundleExportResult result, CliDiagnosticsExportDetailLevel detailLevel, bool jsonOutput)
        {
            string redactionMode = result.IncludeSensitive ? "sensitive" : "redacted";

            if (jsonOutput)
            {
                object payload = detailLevel == CliDiagnosticsExportDetailLevel.Manifest
                    ? new
                    {
                        Success = true,
                        DiagCode = "diagnostics-export-bundle-success",
                        DetailLevel = "manifest",
                        RedactionMode = redactionMode,
                        result.PartialExport,
                        CollectionIssueCount = result.CollectionIssues?.Count ?? 0,
                        CollectionIssues = result.CollectionIssues ?? [],
                        ExportPath = FormatPath(result.ExportPath, redactOutput: !result.IncludeSensitive),
                        FileCount = result.ExportedFileCount,
                        result.ExportedBytes,
                        ArchiveFormat = "zip",
                        Entries = result.Entries.Select(static entry => new
                        {
                            entry.Status,
                            entry.SourceKind,
                            entry.ArchiveEntry,
                            entry.Bytes,
                        }).ToArray(),
                    }
                    : new
                    {
                        Success = true,
                        DiagCode = "diagnostics-export-bundle-success",
                        DetailLevel = "summary",
                        RedactionMode = redactionMode,
                        result.PartialExport,
                        CollectionIssueCount = result.CollectionIssues?.Count ?? 0,
                        ExportPath = FormatPath(result.ExportPath, redactOutput: !result.IncludeSensitive),
                        FileCount = result.ExportedFileCount,
                        result.ExportedBytes,
                        ArchiveFormat = "zip",
                    };

                return SerializeCliJson(payload);
            }

            string summary;
            if (Localized)
            {
                string privacy = result.IncludeSensitive ? Result("Sensitive") : Result("Sanitized");
                summary = $"[diag-code:diagnostics-export-bundle-success] {Result("Exported")} · {CliLanguage.Localization["Ui_Diagnostics"]} ({result.ExportedFileCount}) · {privacy}: {FormatPath(result.ExportPath, !result.IncludeSensitive)}.";
            }
            else
            {
                summary = $"[diag-code:diagnostics-export-bundle-success] Exported {redactionMode} diagnostic bundle with {result.ExportedFileCount} files to {FormatPath(result.ExportPath, !result.IncludeSensitive)}.";
            }

            if (result.CollectionIssues is { Count: > 0 })
            {
                summary += Localized ? $" {Result("PartialBundle")}" : " Some diagnostic information could not be collected; see manifest.json.";
            }
            else if (result.PartialExport)
            {
                summary += Localized ? $" {Result("PartialBundle")}" : " Some entries were unavailable or truncated. Check manifest.json for details.";
            }

            if (detailLevel != CliDiagnosticsExportDetailLevel.Manifest)
            {
                return summary;
            }

            var builder = new StringBuilder(summary);
            builder.AppendLine();
            builder.Append("manifest:");
            foreach (DiagnosticBundleCollectionIssue issue in result.CollectionIssues ?? [])
            {
                builder.AppendLine();
                builder.Append($"- {Ui("collection failed", "Diag_Failed")}: {issue.ArchiveEntry} ({issue.DiagCode}; {issue.ErrorType})");
            }
            foreach (DiagnosticBundleExportEntryResult entry in result.Entries)
            {
                builder.AppendLine();
                builder.Append("- ");
                builder.Append(entry.Status);
                builder.Append(' ');
                builder.Append(entry.SourceKind);
                builder.Append(" -> ");
                builder.Append(entry.ArchiveEntry);
                if (entry.Bytes > 0)
                {
                    builder.Append(" (");
                    builder.Append(entry.Bytes);
                    builder.Append(Localized ? " B)" : " bytes)");
                }
            }

            return builder.ToString();
        }

        internal static string FormatPerAppAudioResetResult(PerAppAudioRoutingResetResult result, bool jsonOutput)
        {
            string diagCode;
            string message;

            if (!result.Success)
            {
                diagCode = "diagnostics-reset-per-app-audio-failed";
                message = jsonOutput
                    ? EnglishResult("ResetFailed")
                    : result.HadAssignments
                        ? CliLanguage.Localization["Message_AppAudioResetUnconfirmed"]
                        : Result("ResetFailed");
            }
            else if (!result.HadAssignments)
            {
                diagCode = "diagnostics-reset-per-app-audio-noop";
                message = jsonOutput ? EnglishResult("NoReset") : Result("NoReset");
            }
            else
            {
                diagCode = "diagnostics-reset-per-app-audio-success";
                message = jsonOutput ? EnglishResult("Reset") : Result("Reset");
            }

            if (jsonOutput)
            {
                var payload = new
                {
                    result.Success,
                    result.HadAssignments,
                    DiagCode = diagCode,
                    message,
                };
                return result.Success
                    ? SerializeCliJson(payload)
                    : SerializeCliErrorJson(payload, 3, diagCode, message);
            }

            return $"[diag-code:{diagCode}] {message}";
        }
    }
}
