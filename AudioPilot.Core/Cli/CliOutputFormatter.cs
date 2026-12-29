using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using AudioPilot.Logging;
using AudioPilot.Models;

namespace AudioPilot.Cli
{
    public static partial class CliOutputFormatter
    {
        public const string JsonSchemaVersion = "1.0.0";

        internal static string FormatExitAccepted(bool jsonOutput) => jsonOutput
            ? SerializeCliJson(new { Success = true, DiagCode = "shutdown-accepted", State = "accepted", ProcessExitConfirmed = false })
            : $"[diag-code:shutdown-accepted] {Result("Shutdown")}";

        private static readonly JsonSerializerOptions CliJsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter<DayOfWeek>() },
            TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { SettingsJson.ConfigureRoutineTriggerSerialization } },
        };

        public static string FormatStartupStatus(bool startupEnabled, bool jsonOutput)
        {
            if (jsonOutput)
            {
                return SerializeCliJson(new { StartupEnabled = startupEnabled });
            }

            return startupEnabled ? Ui("enabled", "Ui_Enabled") : Ui("disabled", "Ui_Disabled");
        }

        private static string BuildBluetoothText(CliBluetoothReconnectSnapshot bluetooth) =>
                $"{KeyLabel("bluetooth reconnect enabled", "bluetooth-reconnect-enabled")}: {Flag(bluetooth.Enabled)}{Environment.NewLine}" +
                $"{KeyLabel("bluetooth reconnect max attempts", "bluetooth-reconnect-max-attempts")}: {bluetooth.MaxAttempts}{Environment.NewLine}" +
                $"{KeyLabel("bluetooth reconnect attempt timeout ms", "bluetooth-reconnect-attempt-timeout-ms")}: {bluetooth.AttemptTimeoutMs}{Environment.NewLine}" +
                $"{KeyLabel("bluetooth reconnect cooldown ms", "bluetooth-reconnect-cooldown-ms")}: {bluetooth.CooldownMs}{Environment.NewLine}" +
                $"{KeyLabel("bluetooth reconnect only likely", "bluetooth-reconnect-only-likely")}: {Flag(bluetooth.OnlyLikelyBluetoothEndpoints)}";

        private static string BuildRuntimeText(CliRuntimeTuningSnapshot? runtime)
        {
            if (runtime == null)
            {
                return string.Empty;
            }

            return
                $"{KeyLabel("runtime output switch debounce ms", "output-switch-debounce-ms")}: {runtime.OutputSwitchDebounceMs}{Environment.NewLine}" +
                $"{KeyLabel("runtime input switch debounce ms", "input-switch-debounce-ms")}: {runtime.InputSwitchDebounceMs}{Environment.NewLine}" +
                $"{KeyLabel("runtime switch retry delay ms", "switch-retry-delay-ms")}: {runtime.SwitchRetryDelayMs}{Environment.NewLine}" +
                $"{KeyLabel("runtime switch retry max delay ms", "switch-retry-max-delay-ms")}: {runtime.SwitchRetryMaxDelayMs}{Environment.NewLine}" +
                $"{KeyLabel("runtime switch max retries", "switch-max-retries")}: {runtime.SwitchMaxRetries}{Environment.NewLine}" +
                $"{KeyLabel("runtime hotplug refresh debounce ms", "hotplug-refresh-debounce-ms")}: {runtime.HotplugRefreshDebounceMs}{Environment.NewLine}" +
                $"{KeyLabel("runtime hotplug connected overlay suppress ms", "hotplug-connected-overlay-suppress-ms")}: {runtime.HotplugConnectedOverlaySuppressAfterSwitchMs}{Environment.NewLine}" +
                $"{KeyLabel("runtime mixer session refresh debounce ms", "mixer-session-refresh-debounce-ms")}: {runtime.MixerSessionRefreshDebounceMs}{Environment.NewLine}" +
                $"{KeyLabel("runtime mixer snapshot cache interactive ms", "mixer-snapshot-cache-interactive-ms")}: {runtime.MixerSnapshotCacheInteractiveMs}{Environment.NewLine}" +
                $"{KeyLabel("runtime mixer snapshot cache background ms", "mixer-snapshot-cache-background-ms")}: {runtime.MixerSnapshotCacheBackgroundMs}{Environment.NewLine}" +
                $"{KeyLabel("runtime resume hotkey retry delay ms", "resume-hotkey-retry-delay-ms")}: {runtime.ResumeHotkeyRetryDelayMs}{Environment.NewLine}" +
                $"{KeyLabel("runtime mixer diagnostics summary window seconds", "mixer-diagnostics-summary-window-seconds")}: {runtime.MixerDiagnosticsSummaryWindowSeconds}{Environment.NewLine}" +
                $"{KeyLabel("runtime mixer diagnostics log every n refreshes", "mixer-cache-window-diagnostics-log-every-n-refreshes")}: {runtime.MixerCacheWindowDiagnosticsLogEveryNRefreshes}{Environment.NewLine}" +
                $"{KeyLabel("runtime bluetooth reconnect success observed recheck interval ms", "bluetooth-reconnect-success-observed-recheck-interval-ms")}: {runtime.BluetoothReconnectSuccessObservedRecheckIntervalMs}{Environment.NewLine}" +
                $"{KeyLabel("runtime bluetooth reconnect timeout circuit threshold", "bluetooth-reconnect-timeout-circuit-threshold")}: {runtime.BluetoothReconnectTimeoutCircuitThreshold}{Environment.NewLine}" +
                $"{KeyLabel("runtime bluetooth reconnect timeout circuit open ms", "bluetooth-reconnect-timeout-circuit-open-ms")}: {runtime.BluetoothReconnectTimeoutCircuitOpenMs}";
        }

        private static string DisplayPath(string path, bool includeSensitivePaths, bool filePath, bool redactOutput)
        {
            if (includeSensitivePaths)
            {
                return path;
            }

            if (string.IsNullOrWhiteSpace(path))
            {
                return "<redacted>";
            }

            if (redactOutput)
            {
                return FormatPath(path, redactOutput);
            }

            if (filePath)
            {
                string fileName = Path.GetFileName(path);
                return string.IsNullOrWhiteSpace(fileName) ? "<redacted>" : fileName;
            }

            return "<redacted>";
        }

        private static List<string> DisplayPaths(IReadOnlyList<string> paths, bool includeSensitivePaths, bool redactOutput)
        {
            var displayed = new List<string>(paths.Count);
            for (int index = 0; index < paths.Count; index++)
            {
                displayed.Add(DisplayPath(paths[index], includeSensitivePaths, filePath: true, redactOutput));
            }

            return displayed;
        }

        private static string FormatListenState(bool? enabled)
        {
            return enabled.HasValue
                ? (enabled.Value ? Ui("enabled", "Ui_Enabled") : Ui("disabled", "Ui_Disabled"))
                : Ui("unknown", "Diag_Unknown");
        }

        private static string FormatMonitorTarget(string? monitorTargetOutputDeviceName, bool unavailable = false)
        {
            if (unavailable)
            {
                return Ui("unavailable", "Tray_Unavailable");
            }

            return string.IsNullOrWhiteSpace(monitorTargetOutputDeviceName)
                ? Ui("unknown", "Diag_Unknown")
                : monitorTargetOutputDeviceName;
        }

        private static string BuildWarningSection(IReadOnlyList<string> warnings)
        {
            if (warnings.Count == 0)
            {
                return string.Empty;
            }

            var builder = new StringBuilder();
            builder.AppendLine();
            builder.AppendLine();
            builder.Append(Ui("warnings", "Enum_LogLevel_Warning")).AppendLine(":");
            foreach (string warning in warnings)
            {
                builder.Append("- ");
                builder.AppendLine(CliMessages.Localize(warning));
            }

            return builder.ToString().TrimEnd();
        }

        public static string SerializeCliJson<T>(T data)
        {
            return JsonSerializer.Serialize(new CliJsonEnvelope<T>(JsonSchemaVersion, true, data, null), CliJsonOptions);
        }

        internal static string SerializeCliJson<T, TExtra>(T data, string property, TExtra? extra) where TExtra : class
        {
            if (extra == null) return SerializeCliJson(data);
            var payload = JsonSerializer.SerializeToNode(data, CliJsonOptions)!.AsObject();
            payload.Add(property, JsonSerializer.SerializeToNode(extra, CliJsonOptions));
            return SerializeCliJson(payload);
        }

        public static string SerializeCliErrorJson(int exitCode, string errorCode, string message)
        {
            return JsonSerializer.Serialize(
                new CliJsonEnvelope<object?>(JsonSchemaVersion, false, null, new CliJsonError(errorCode, message, exitCode)),
                CliJsonOptions);
        }

        public static string SerializeCliErrorJson<T>(T data, int exitCode, string errorCode, string message)
        {
            return JsonSerializer.Serialize(
                new CliJsonEnvelope<T>(JsonSchemaVersion, false, data, new CliJsonError(errorCode, message, exitCode)),
                CliJsonOptions);
        }

        internal static string FormatCommandError(int exitCode, string errorCode, string message, bool jsonOutput)
        {
            return jsonOutput
                ? SerializeCliErrorJson(exitCode, errorCode, message)
                : CliHostUtilities.FormatTextError(errorCode, message);
        }

        internal static string FormatCommandError<T>(T data, int exitCode, string errorCode, string message, bool jsonOutput)
        {
            return jsonOutput
                ? SerializeCliErrorJson(data, exitCode, errorCode, message)
                : CliHostUtilities.FormatTextError(errorCode, message);
        }

        public static string FormatDeviceName(string? deviceName, bool redactOutput)
        {
            return redactOutput ? RedactLabel(deviceName, "device") : deviceName ?? string.Empty;
        }

        public static string FormatDeviceId(string? deviceId, bool redactOutput)
        {
            return redactOutput ? RedactLabel(deviceId, "device-id") : deviceId ?? string.Empty;
        }

        public static string? FormatOptionalDeviceName(string? deviceName, bool redactOutput)
        {
            return string.IsNullOrWhiteSpace(deviceName) ? deviceName : FormatDeviceName(deviceName, redactOutput);
        }

        public static string? FormatOptionalDeviceId(string? deviceId, bool redactOutput)
        {
            return string.IsNullOrWhiteSpace(deviceId) ? deviceId : FormatDeviceId(deviceId, redactOutput);
        }

        public static string FormatRoutineName(string? routineName, bool redactOutput)
        {
            return redactOutput ? RedactLabel(routineName, "routine") : routineName ?? string.Empty;
        }

        private static string FormatRoutineId(string? id, bool redactOutput) =>
            redactOutput ? RedactLabel(id, "routine-id") : id ?? string.Empty;

        public static string FormatMediaField(string? value, bool redactOutput)
        {
            return redactOutput ? RedactLabel(value, "media") : value ?? string.Empty;
        }

        public static string? FormatOptionalMediaField(string? value, bool redactOutput)
        {
            return string.IsNullOrWhiteSpace(value) ? value : FormatMediaField(value, redactOutput);
        }

        public static string FormatMediaSource(string? source, bool redactOutput)
        {
            return redactOutput ? RedactLabel(source, "source") : source ?? string.Empty;
        }

        public static string FormatNetworkName(string? networkName, bool redactOutput)
        {
            return redactOutput ? RedactLabel(networkName, "network") : networkName ?? string.Empty;
        }

        public static string FormatNetworkList(IReadOnlyList<string> networkNames, bool jsonOutput, bool redactOutput, string? warning = null)
        {
            string[] formattedNetworks =
            [
                .. networkNames.Select(networkName => FormatNetworkName(networkName, redactOutput))
            ];

            if (jsonOutput)
            {
                return SerializeCliJson(new
                {
                    Success = true,
                    Count = formattedNetworks.Length,
                    Networks = formattedNetworks,
                    Warnings = warning == null ? Array.Empty<string>() : [warning],
                });
            }

            if (formattedNetworks.Length == 0)
            {
                return warning == null ? Result("NoNetworks") : $"{Ui("Warning", "Enum_LogLevel_Warning")}: {CliMessages.Localize(warning)}";
            }

            string networks = string.Join(Environment.NewLine, formattedNetworks);
            return warning == null ? networks : $"{Ui("Warning", "Enum_LogLevel_Warning")}: {CliMessages.Localize(warning)}{Environment.NewLine}{networks}";
        }

        public static string? FormatOptionalMediaSource(string? source, bool redactOutput)
        {
            return string.IsNullOrWhiteSpace(source) ? source : FormatMediaSource(source, redactOutput);
        }

        private static string GetVolumeLabel(string kind)
        {
            return kind switch
            {
                "output" => Ui("Output volume", "Ui_OutputVolume"),
                "input" => Ui("Input volume", "Ui_InputVolume"),
                _ => Ui("Volume", "Ui_ShortcutsGroupVolume"),
            };
        }

        private static string GetMuteStatusDiagCode(string target)
        {
            return target switch
            {
                "input" => "mute-input-status",
                "output" => "mute-output-status",
                "deafen" => "deafen-status",
                _ => throw new ArgumentOutOfRangeException(nameof(target), target, "Unknown mute target."),
            };
        }

        private static string GetMuteStatusLabel(string target)
        {
            return target switch
            {
                "input" => Ui("Input mute", "RoutinePreview_InputMute"),
                "output" => Ui("Output mute", "RoutinePreview_OutputMute"),
                "deafen" => Ui("Deafen", "Ui_DeafenText"),
                _ => throw new ArgumentOutOfRangeException(nameof(target), target, "Unknown mute target."),
            };
        }

        private static string FormatRoutineConflictSummary(
            AudioRoutine routine,
            IReadOnlyDictionary<string, string> conflictSummaries,
            bool redactOutput)
        {
            string conflictKey = string.IsNullOrWhiteSpace(routine.Id) ? "unknown" : routine.Id.Trim();
            if (!conflictSummaries.TryGetValue(conflictKey, out string? summary) || string.IsNullOrWhiteSpace(summary))
            {
                return string.Empty;
            }

            return redactOutput ? RedactRoutineConflictSummary(summary, routine) : summary;
        }

        public static string? FormatOptionalRoutineName(string? routineName, bool redactOutput)
        {
            return string.IsNullOrWhiteSpace(routineName) ? routineName : FormatRoutineName(routineName, redactOutput);
        }

        public static string FormatPath(string? path, bool redactOutput)
        {
            return redactOutput ? RedactLabel(path, "path") : path ?? string.Empty;
        }

        public static string? FormatOptionalPath(string? path, bool redactOutput)
        {
            return string.IsNullOrWhiteSpace(path) ? path : FormatPath(path, redactOutput);
        }

        public static string FormatProcessName(string? processName, bool redactOutput)
        {
            return redactOutput ? RedactLabel(processName, "process") : processName ?? string.Empty;
        }

        public static string? FormatOptionalProcessName(string? processName, bool redactOutput)
        {
            return string.IsNullOrWhiteSpace(processName) ? processName : FormatProcessName(processName, redactOutput);
        }

        public static IReadOnlyList<string> RedactWarnings(IReadOnlyList<string> warnings, bool redactOutput)
        {
            if (!redactOutput || warnings.Count == 0)
            {
                return warnings;
            }

            string[] redacted = new string[warnings.Count];
            for (int index = 0; index < warnings.Count; index++)
            {
                redacted[index] = RedactDiagnosticWarning(warnings[index]);
            }

            return redacted;
        }

        public static IReadOnlyList<string> RedactDeviceNames(IReadOnlyList<string> names, bool redactOutput)
        {
            if (!redactOutput || names.Count == 0)
            {
                return names;
            }

            string[] redacted = new string[names.Count];
            for (int index = 0; index < names.Count; index++)
            {
                redacted[index] = FormatDeviceName(names[index], redactOutput);
            }

            return redacted;
        }

        public static string RedactQuotedLiterals(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return value ?? string.Empty;
            }

            return LogContentRedactor.Sanitize(value, static quoted => RedactLabel(quoted, "value"));
        }

        internal static string RedactDiagnosticText(string message, bool redactOutput) =>
            redactOutput ? RedactDiagnosticWarning(message) : message;

        private static string RedactDiagnosticWarning(string? warning)
        {
            if (string.IsNullOrWhiteSpace(warning))
            {
                return warning ?? string.Empty;
            }

            // Redact device policy warnings before generic quoted-literal matching so device names containing apostrophes cannot leak.
            string preRedacted = DevicePolicyWarningRegex().Replace(warning, static match =>
                match.Groups["prefix"].Value + FormatDeviceName(match.Groups["name"].Value, redactOutput: true) + match.Groups["suffix"].Value);

            string redacted = RedactRoutineMutationMessage(preRedacted);

            redacted = DisconnectedDeviceWarningRegex().Replace(redacted, static match =>
            {
                string prefix = match.Groups["prefix"].Value;
                string names = match.Groups["names"].Value;
                string suffix = match.Groups["suffix"].Value;
                string[] redactedNames =
                [
                    .. names.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                        .Select(static name => FormatDeviceName(name, redactOutput: true))
                ];
                return prefix + string.Join(", ", redactedNames) + suffix;
            });

            redacted = MatchingIdsRegex().Replace(redacted, static match =>
            {
                string ids = match.Groups["ids"].Value;
                string[] redactedIds =
                [
                    .. ids.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                        .Select(static id => FormatDeviceId(id, redactOutput: true))
                ];
                return "Matching IDs: " + string.Join(", ", redactedIds) + match.Groups["suffix"].Value;
            });

            return redacted;
        }

        private static IReadOnlyList<string> RedactQuotedLiteralList(IReadOnlyList<string> values)
        {
            if (values.Count == 0)
            {
                return values;
            }

            string[] redacted = new string[values.Count];
            for (int index = 0; index < values.Count; index++)
            {
                redacted[index] = RedactQuotedLiterals(values[index]);
            }

            return redacted;
        }

        private static string RedactRoutineMessage(string message, AudioRoutine? routine, string? targetApplicationName)
        {
            string redacted = message;

            if (!string.IsNullOrWhiteSpace(routine?.Name))
            {
                redacted = ReplaceTokenBounded(redacted, routine.Name, FormatRoutineName(routine.Name, redactOutput: true));
            }

            if (!string.IsNullOrWhiteSpace(targetApplicationName))
            {
                redacted = ReplaceTokenBounded(redacted, targetApplicationName, FormatProcessName(targetApplicationName, redactOutput: true));
            }

            return RedactQuotedLiterals(redacted);
        }

        private static string ReplaceTokenBounded(string text, string value, string replacement)
        {
            string result = text
                .Replace($"'{value}'", $"'{replacement}'", StringComparison.Ordinal)
                .Replace($"\"{value}\"", $"\"{replacement}\"", StringComparison.Ordinal);

            int copiedIndex = 0;
            int searchIndex = 0;
            StringBuilder? builder = null;
            while (searchIndex < result.Length)
            {
                int matchIndex = result.IndexOf(value, searchIndex, StringComparison.Ordinal);
                if (matchIndex < 0)
                {
                    break;
                }

                int endIndex = matchIndex + value.Length;
                bool leftBoundary = matchIndex == 0 || !char.IsLetterOrDigit(result[matchIndex - 1]);
                bool rightBoundary = endIndex == result.Length || !char.IsLetterOrDigit(result[endIndex]);
                if (leftBoundary && rightBoundary)
                {
                    builder ??= new StringBuilder(result.Length);
                    builder.Append(result, copiedIndex, matchIndex - copiedIndex);
                    builder.Append(replacement);
                    copiedIndex = endIndex;
                    searchIndex = endIndex;
                }
                else
                {
                    searchIndex = matchIndex + 1;
                }
            }

            if (builder == null)
            {
                return result;
            }

            if (copiedIndex < result.Length)
            {
                builder.Append(result, copiedIndex, result.Length - copiedIndex);
            }

            return builder.ToString();
        }

        private static string RedactRoutineConflictSummary(string summary, AudioRoutine routine)
        {
            foreach (RoutineTrigger trigger in routine.Triggers)
            {
                if (trigger?.Kind != RoutineTriggerKind.Application || string.IsNullOrWhiteSpace(trigger.AppPath)) continue;
                string name = RoutineTriggerPathHelper.GetTriggerDisplayName(trigger.AppPath);
                summary = summary.Replace($"trigger for {name} conflicts with", $"trigger for {RedactLabel(name, "process")} conflicts with", StringComparison.OrdinalIgnoreCase);
            }

            return RedactQuotedLiterals(summary);
        }

        private static string RedactLabel(string? value, string kind)
        {
            return $"{kind}[{LogPrivacy.RedactedLabel(value)}]";
        }

        internal static CliExecutionHistoryEntrySnapshot CreateExecutionHistorySnapshot(ExecutionHistoryEntry entry, bool redactOutput)
        {
            string? routineName = FormatOptionalRoutineName(entry.RoutineName, redactOutput);
            // Replace the complete name before applying line-oriented redaction to free-form text.
            string RedactText(string value) => LogContentRedactor.Sanitize(
                routineName == null ? value : ReplaceSensitiveValue(value, entry.RoutineName, routineName));
            string? summary = entry.Summary;
            if (redactOutput && summary != null)
            {
                summary = entry.Kind == ExecutionHistoryKind.Routine && entry.Action == "routine-run" && routineName != null
                    ? ExecutionHistoryEntry.FormatRoutineRunSummary(routineName, entry.Success, entry.Skipped, entry.AwaitingAppCompletion == true)
                    : RedactText(summary);
            }

            IReadOnlyDictionary<string, string>? details = entry.Details?.ToDictionary(
                    static pair => pair.Key,
                    pair => redactOutput ? RedactText(pair.Value) : pair.Value,
                    StringComparer.OrdinalIgnoreCase);

            return new CliExecutionHistoryEntrySnapshot(
                entry.OpId,
                entry.TimestampUtc.ToString("O"),
                entry.Kind.ToString().ToLowerInvariant(),
                entry.Source,
                entry.Action,
                entry.Success,
                entry.Skipped,
                summary,
                redactOutput && entry.Reason is not null ? RedactText(entry.Reason) : entry.Reason,
                entry.RoutineId == null ? null : FormatRoutineId(entry.RoutineId, redactOutput),
                routineName,
                FormatOptionalDeviceName(entry.OutputDeviceName, redactOutput),
                FormatOptionalDeviceName(entry.InputDeviceName, redactOutput),
                RedactExecutionHistoryTarget(entry, redactOutput),
                entry.OutputSucceeded,
                entry.InputSucceeded,
                entry.Enabled,
                entry.AwaitingAppCompletion,
                entry.AppOutputApplied,
                entry.AppInputApplied,
                entry.DiagCode,
                entry.ElapsedMs,
                details,
                entry.TraceId == null ? null : redactOutput ? LogContentRedactor.Sanitize(entry.TraceId) : entry.TraceId);
        }

        private static void AppendOptionalDetailLine(List<string> lines, string label, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                lines.Add($"{label}: {value}");
            }
        }

        private static string? RedactExecutionHistoryTarget(ExecutionHistoryEntry entry, bool redactOutput)
        {
            if (!redactOutput || string.IsNullOrWhiteSpace(entry.Target))
            {
                return entry.Target;
            }

            string target = entry.Target;
            if (entry.Kind == ExecutionHistoryKind.Switch)
            {
                return FormatDeviceName(target, redactOutput: true);
            }

            target = ReplaceSensitiveValue(target, entry.OutputDeviceName, FormatDeviceName(entry.OutputDeviceName, redactOutput: true));
            target = ReplaceSensitiveValue(target, entry.InputDeviceName, FormatDeviceName(entry.InputDeviceName, redactOutput: true));
            target = ReplaceSensitiveValue(target, entry.RoutineName, FormatRoutineName(entry.RoutineName, redactOutput: true));
            if (entry.Kind == ExecutionHistoryKind.Routine)
            {
                // Each part is either a fixed label with a validated value or a redacted token.
                // Running the free-text log filter across joined tokens consumes intervening fields.
                return string.Join(" | ", target.Split(" | ", StringSplitOptions.None).Select(static part =>
                {
                    int separator = part.IndexOf(": ", StringComparison.Ordinal);
                    if (separator < 0) return RedactLabel(part, "target");
                    string label = part[..separator];
                    string value = part[(separator + 2)..];
                    if ((label is "Output volume" or "Input volume") && PercentageValueRegex().IsMatch(value)) return part;
                    if ((label is "Output" or "Input") && value is "Mute" or "Unmute") return part;
                    return label switch
                    {
                        "App" => $"{label}: {FormatProcessName(value, true)}",
                        "Output" or "Input" or "Communications output" or "Communications input" => $"{label}: {FormatDeviceName(value, true)}",
                        _ => RedactLabel(part, "target"),
                    };
                }));
            }
            return LogContentRedactor.Sanitize(target);
        }

        private static string ReplaceSensitiveValue(string text, string? rawValue, string redactedValue)
        {
            if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(rawValue))
            {
                return text;
            }

            return text.Replace(rawValue, redactedValue, StringComparison.Ordinal);
        }

        [GeneratedRegex(@"(?<prefix>\b(?:Output|Input) cycle includes disconnected devices?: )(?<names>[^\r\n]+?)(?<suffix>\. Reconnect (?:that|those) (?:output|input) devices?(?: to switch to (?:it|them), or remove (?:it|them) from the (?:output|input) cycle)?\.|\.)?\z", RegexOptions.CultureInvariant)]
        private static partial Regex DisconnectedDeviceWarningRegex();

        [GeneratedRegex(@"Matching IDs: (?<ids>[^\r\n]+?)(?<suffix>\.)?$", RegexOptions.CultureInvariant)]
        private static partial Regex MatchingIdsRegex();

        private static string FormatOptionalOutput(string? value)
        {
            return string.IsNullOrWhiteSpace(value) ? UnknownValue : value;
        }

        private sealed record CliStatusSnapshot(
            bool StartupEnabled,
            int AvailableOutputDevices,
            int AvailableInputDevices,
            int ConfiguredOutputCycleDevices,
            int ConfiguredInputCycleDevices,
            bool? CurrentInputListenEnabled,
            string? ListenMonitorTargetOutputDeviceName,
            IReadOnlyList<string> Warnings,
            CliBluetoothReconnectSnapshot? BluetoothReconnect,
            CliRuntimeTuningSnapshot? RuntimeTuning,
            string ProcessMonitorMode,
            string? ProcessMonitorFallbackReason,
            [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
            bool ListenMonitorTargetUnavailable = false);

        private sealed record CliListenStatusSnapshot(
            bool? CurrentInputListenEnabled,
            string? ListenMonitorTargetOutputDeviceName,
            [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
            bool ListenMonitorTargetUnavailable = false);

        private sealed record CliMediaStatusSnapshot(
            bool HasSession,
            string? PlaybackStatus,
            string? Title,
            string? Artist,
            string? AlbumTitle,
            string? SourceAppUserModelId,
            long? PositionSeconds);

        private sealed record CliRoutineListSnapshot(IReadOnlyList<CliRoutineItem> Routines);

        private sealed record CliRoutineItem(
            int Order,
            string Id,
            string Name,
            bool Enabled,
            string Hotkey,
            string TriggerMode,
            bool UsesApplicationTrigger,
            string TriggerAppPath,
            string TargetAppPath,
            string ScheduleTime,
            string ScheduleDays,
            string ScheduleTimeZone,
            bool NotifyBeforeScheduledRun,
            bool RestorePreviousAudioOnDeactivate,
            bool RouteToApplication,
            bool ShowInTrayMenu,
            string TriggerSummary,
            string OutputDeviceId,
            string OutputDeviceName,
            string InputDeviceId,
            string InputDeviceName,
            string TargetSummary,
            string ConflictSummary);

        private sealed record CliRoutineRunSnapshot(
            string Id,
            string Name,
            bool Enabled,
            string TriggerMode,
            bool UsesApplicationTrigger,
            string TriggerAppPath,
            string TargetAppPath,
            string ScheduleTime,
            string ScheduleDays,
            string ScheduleTimeZone,
            bool NotifyBeforeScheduledRun,
            bool RestorePreviousAudioOnDeactivate,
            bool RouteToApplication,
            bool ShowInTrayMenu,
            string TriggerSummary,
            string? AppliedOutputDeviceName,
            string? AppliedInputDeviceName,
            string DiagCode,
            RoutineMuteAction OutputMuteAction,
            RoutineMuteAction InputMuteAction,
            RoutineDeviceReference? CommunicationsOutput,
            RoutineDeviceReference? CommunicationsInput)
        {
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
            public bool OutputVolumeLowerOnly { get; init; }
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
            public bool AppVolumeLowerOnly { get; init; }
            public decimal? OutputVolumePercent { get; init; }
            public decimal? InputVolumePercent { get; init; }
            public decimal? AppVolumePercent { get; init; }
            public RoutineMuteAction AppMuteAction { get; init; }
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public RoutineAppAudioRule[]? AppAudioRules { get; init; }
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public bool? AnyAppAudioRuleApplied { get; init; }
            public RoutineInputMonitoringAction InputMonitoringAction { get; init; }
        }

        private sealed record CliRoutineStateSnapshot(
            string Id,
            string Name,
            bool Enabled,
            bool Updated,
            string DiagCode);

        private sealed record CliRoutineErrorSnapshot(
            string Code,
            string Message,
            int ExitCode,
            string? RoutineId,
            string? RoutineName,
            string? TriggerMode,
            bool? UsesApplicationTrigger,
            string? TriggerAppPath,
            string? TargetAppPath,
            string? ScheduleTime,
            string? ScheduleDays,
            string? ScheduleTimeZone,
            string? TargetApplicationName,
            bool? RequiresRunningTargetApplication,
            bool? RestorePreviousAudioOnDeactivate,
            bool? RouteToApplication,
            string? OutputDeviceId,
            string? InputDeviceId,
            bool? OutputSucceeded,
            string? AppliedOutputDeviceName,
            string? OutputFailureDetail,
            bool? InputSucceeded,
            string? AppliedInputDeviceName,
            string? InputFailureDetail,
            bool PartialFailure)
        {
            public bool? OutputVolumeSucceeded { get; init; }
            public bool? InputVolumeSucceeded { get; init; }
            public bool? OutputMuteSucceeded { get; init; }
            public bool? InputMuteSucceeded { get; init; }
            public string? MuteFailureDetail { get; init; }
            public bool? CommunicationsOutputSucceeded { get; init; }
            public bool? CommunicationsInputSucceeded { get; init; }
            public string? CommunicationsFailureDetail { get; init; }
            public bool? InputMonitoringSucceeded { get; init; }
            public string? InputMonitoringFailureDetail { get; init; }
            public bool? AppAudioSucceeded { get; init; }
            public string? AppAudioFailureDetail { get; init; }
        }

        private sealed record CliExecutionHistorySnapshot(IReadOnlyList<CliExecutionHistoryEntrySnapshot> Entries);

        internal sealed record CliExecutionHistoryEntrySnapshot(
            string OpId,
            string TimestampUtc,
            string Kind,
            string Source,
            string Action,
            bool Success,
            bool Skipped,
            string? Summary,
            string? Reason,
            string? RoutineId,
            string? RoutineName,
            string? OutputDeviceName,
            string? InputDeviceName,
            string? Target,
            bool? OutputSucceeded,
            bool? InputSucceeded,
            bool? Enabled,
            bool? AwaitingAppCompletion,
            bool? AppOutputApplied,
            bool? AppInputApplied,
            string? DiagCode,
            double? ElapsedMs,
            IReadOnlyDictionary<string, string>? Details,
            string? TraceId)
        {
            public string Outcome => Success ? Kind == "routine" && AwaitingAppCompletion == true ? "awaiting-app-audio" : "success" : Skipped ? "skipped"
                : DiagCode == "media-command-unconfirmed" ? "unconfirmed"
                : DiagCode == "switch-not-completed" ? "not-completed" : "failed";
        }

        private sealed record CliDeviceListSnapshot(string Kind, IReadOnlyList<CliDeviceItem> Devices);

        private sealed record CliDeviceItem(string Id, string Name);

        private sealed record CliCycleSnapshot(string Kind, IReadOnlyList<CliCycleItem> Devices);

        private sealed record CliCycleItem(
            int Order,
            string Id,
            string Name,
            [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? MaxVolumePercent = null,
            [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? StereoBalancePercent = null);

        private sealed record CliCycleValidationSnapshot(
            string Kind,
            IReadOnlyList<string> DuplicateDeviceNames,
            IReadOnlyList<string> DisconnectedDeviceNames,
            bool IsValid);

        private sealed record CliCycleTestSnapshot(
            string Kind,
            int ConfiguredCount,
            int ConnectedConfiguredCount,
            bool HasDefaultInputDevice,
            bool CanSwitch,
            IReadOnlyList<string> Reasons);

        private sealed record CliConfigValidationSnapshot(
            bool IsValid,
            IReadOnlyList<string> Warnings);

        public sealed record CliJsonError(string Code, string Message, int ExitCode);

        private sealed record CliJsonEnvelope<T>(string SchemaVersion, bool Ok, T? Data, CliJsonError? Error);

        [GeneratedRegex(@"\A(?<prefix>(?:\[diag-code:[^\]]+\]\s+)?(?:Output|Input) device )'(?<name>.+)'(?<suffix> (?:has an invalid|cannot set).*)\z", RegexOptions.CultureInvariant)]
        private static partial Regex DevicePolicyWarningRegex();

        [GeneratedRegex(@"\A[0-9]{1,3}(?:[.,][0-9])?%\z", RegexOptions.CultureInvariant)]
        private static partial Regex PercentageValueRegex();
    }
}
