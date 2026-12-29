using System.Text;

namespace AudioPilot.Cli
{
    public static partial class CliOutputFormatter
    {
        internal static object? FormatObsStatus(Services.Obs.ObsSnapshot snapshot, bool redact) =>
            redact || snapshot.Status == Services.Obs.ObsStatus.Disabled ? null :
                snapshot.Status == Services.Obs.ObsStatus.Connected
                    ? new { Status = "Connected", snapshot.Streaming, snapshot.Recording, snapshot.Paused, snapshot.Reconnecting }
                    : new { Status = snapshot.Status.ToString() };

        internal static string FormatSettingValue(string? value, bool redactOutput)
        {
            return redactOutput ? RedactLabel(value, "value") : value ?? string.Empty;
        }

        public static string FormatStatusSnapshot(
            bool startupEnabled,
            int availableOutputDevices,
            int availableInputDevices,
            int configuredOutputCycleDevices,
            int configuredInputCycleDevices,
            bool? currentInputListenEnabled,
            string? listenMonitorTargetOutputDeviceName,
            IReadOnlyList<string>? warnings,
            bool jsonOutput,
            bool redactOutput = false,
            string processMonitorMode = "inactive",
            string? processMonitorFallbackReason = null,
            bool listenMonitorTargetUnavailable = false)
        {
            return FormatStatusSnapshot(
                startupEnabled,
                availableOutputDevices,
                availableInputDevices,
                configuredOutputCycleDevices,
                configuredInputCycleDevices,
                currentInputListenEnabled,
                listenMonitorTargetOutputDeviceName,
                warnings,
                jsonOutput,
                bluetoothReconnectEnabled: false,
                bluetoothReconnectMaxAttempts: 0,
                bluetoothReconnectAttemptTimeoutMs: 0,
                bluetoothReconnectCooldownMs: 0,
                bluetoothReconnectOnlyLikely: false,
                outputSwitchDebounceMs: 0,
                inputSwitchDebounceMs: 0,
                switchRetryDelayMs: 0,
                switchRetryMaxDelayMs: 0,
                switchMaxRetries: 0,
                hotplugRefreshDebounceMs: 0,
                hotplugConnectedOverlaySuppressAfterSwitchMs: 0,
                mixerSessionRefreshDebounceMs: 0,
                mixerSnapshotCacheInteractiveMs: 0,
                mixerSnapshotCacheBackgroundMs: 0,
                mixerDiagnosticsSummaryWindowSeconds: 0,
                mixerCacheWindowDiagnosticsLogEveryNRefreshes: 0,
                resumeHotkeyRetryDelayMs: 0,
                bluetoothReconnectSuccessObservedRecheckIntervalMs: 0,
                bluetoothReconnectTimeoutCircuitThreshold: 0,
                bluetoothReconnectTimeoutCircuitOpenMs: 0,
                includeRuntimeTuning: false,
                includeBluetoothReconnect: false,
                redactOutput: redactOutput,
                processMonitorMode: processMonitorMode,
                processMonitorFallbackReason: processMonitorFallbackReason,
                listenMonitorTargetUnavailable: listenMonitorTargetUnavailable);
        }

        public static string FormatStatusSnapshot(
            bool startupEnabled,
            int availableOutputDevices,
            int availableInputDevices,
            int configuredOutputCycleDevices,
            int configuredInputCycleDevices,
            bool? currentInputListenEnabled,
            string? listenMonitorTargetOutputDeviceName,
            IReadOnlyList<string>? warnings,
            bool jsonOutput,
            bool bluetoothReconnectEnabled,
            int bluetoothReconnectMaxAttempts,
            int bluetoothReconnectAttemptTimeoutMs,
            int bluetoothReconnectCooldownMs,
            bool bluetoothReconnectOnlyLikely,
            int outputSwitchDebounceMs,
            int inputSwitchDebounceMs,
            int switchRetryDelayMs,
            int switchRetryMaxDelayMs,
            int switchMaxRetries,
            int hotplugRefreshDebounceMs,
            int hotplugConnectedOverlaySuppressAfterSwitchMs,
            int mixerSessionRefreshDebounceMs,
            int mixerSnapshotCacheInteractiveMs,
            int mixerSnapshotCacheBackgroundMs,
            int resumeHotkeyRetryDelayMs,
            int mixerDiagnosticsSummaryWindowSeconds,
            int mixerCacheWindowDiagnosticsLogEveryNRefreshes,
            int bluetoothReconnectSuccessObservedRecheckIntervalMs,
            int bluetoothReconnectTimeoutCircuitThreshold,
            int bluetoothReconnectTimeoutCircuitOpenMs,
            bool includeRuntimeTuning = true,
            bool includeBluetoothReconnect = true,
            bool redactOutput = false,
            string processMonitorMode = "inactive",
            string? processMonitorFallbackReason = null,
            bool listenMonitorTargetUnavailable = false)
        {
            CliBluetoothReconnectSnapshot? bluetoothReconnect = includeBluetoothReconnect
                ? new CliBluetoothReconnectSnapshot(
                    bluetoothReconnectEnabled,
                    bluetoothReconnectMaxAttempts,
                    bluetoothReconnectAttemptTimeoutMs,
                    bluetoothReconnectCooldownMs,
                    bluetoothReconnectOnlyLikely)
                : null;

            CliRuntimeTuningSnapshot? runtimeTuning = includeRuntimeTuning
                ? new CliRuntimeTuningSnapshot(
                    outputSwitchDebounceMs,
                    inputSwitchDebounceMs,
                    switchRetryDelayMs,
                    switchRetryMaxDelayMs,
                    switchMaxRetries,
                    hotplugRefreshDebounceMs,
                    hotplugConnectedOverlaySuppressAfterSwitchMs,
                    mixerSessionRefreshDebounceMs,
                    mixerSnapshotCacheInteractiveMs,
                    mixerSnapshotCacheBackgroundMs,
                    resumeHotkeyRetryDelayMs,
                    mixerDiagnosticsSummaryWindowSeconds,
                    mixerCacheWindowDiagnosticsLogEveryNRefreshes,
                    bluetoothReconnectSuccessObservedRecheckIntervalMs,
                    bluetoothReconnectTimeoutCircuitThreshold,
                    bluetoothReconnectTimeoutCircuitOpenMs)
                : null;

            var status = new CliStatusSnapshot(
                startupEnabled,
                availableOutputDevices,
                availableInputDevices,
                configuredOutputCycleDevices,
                configuredInputCycleDevices,
                currentInputListenEnabled,
                FormatOptionalDeviceName(listenMonitorTargetOutputDeviceName, redactOutput),
                RedactWarnings(warnings ?? [], redactOutput),
                bluetoothReconnect,
                runtimeTuning,
                processMonitorMode,
                processMonitorFallbackReason,
                listenMonitorTargetUnavailable);

            var obs = Services.Obs.ObsIntegration.Current;
            if (jsonOutput)
            {
                return SerializeCliJson(status, "obs", FormatObsStatus(obs, redactOutput));
            }

            string baseOutput = $"{Ui("startup", "Import_Group_Startup")}: {(status.StartupEnabled ? Ui("enabled", "Ui_Enabled") : Ui("disabled", "Ui_Disabled"))}{Environment.NewLine}" +
                       $"{Ui("available output devices", "Ui_AvailableOutputDevicesText")}: {status.AvailableOutputDevices}{Environment.NewLine}" +
                       $"{Ui("available input devices", "Ui_AvailableInputDevicesText")}: {status.AvailableInputDevices}{Environment.NewLine}" +
                       $"{Ui("configured output cycle devices", "Ui_OutputSwitchOrder")}: {status.ConfiguredOutputCycleDevices}{Environment.NewLine}" +
                       $"{Ui("configured input cycle devices", "Ui_InputSwitchOrder")}: {status.ConfiguredInputCycleDevices}{Environment.NewLine}" +
                       $"{Ui("listen to input", "Routine_InputMonitoring")}: {FormatListenState(status.CurrentInputListenEnabled)}{Environment.NewLine}" +
                       $"{Ui("listen monitor target output", "Ui_ListenMonitorOutputText")}: {FormatMonitorTarget(status.ListenMonitorTargetOutputDeviceName, status.ListenMonitorTargetUnavailable)}";

            baseOutput += Environment.NewLine + $"{Ui("process monitor", "Diag_ProcessMonitor")}: {status.ProcessMonitorMode}";
            if (status.ProcessMonitorFallbackReason != null)
                baseOutput += Environment.NewLine + $"{Ui("process monitor fallback reason", "Diag_FallbackReason")}: {status.ProcessMonitorFallbackReason}";

            if (!redactOutput && obs.StatusKey is { } key)
            {
                baseOutput += Environment.NewLine + $"OBS Studio: {Ui(obs.Status.ToString(), key)}";
                if (obs.Streaming) baseOutput += " · " + (obs.Reconnecting
                    ? Ui("Stream reconnecting", "Obs_Reconnecting") : Ui("Streaming", "Obs_Streaming"));
                if (obs.Recording) baseOutput += " · " + (obs.Paused
                    ? Ui("Recording paused", "Obs_Paused") : Ui("Recording", "Obs_Recording"));
            }

            if (status.BluetoothReconnect == null && status.RuntimeTuning == null)
            {
                return baseOutput + BuildWarningSection(status.Warnings);
            }

            if (status.BluetoothReconnect == null)
            {
                return baseOutput + Environment.NewLine +
                    BuildRuntimeText(status.RuntimeTuning) +
                    BuildWarningSection(status.Warnings);
            }

            string bluetoothText = BuildBluetoothText(status.BluetoothReconnect);

            string runtimeText = BuildRuntimeText(status.RuntimeTuning);
            string composed = baseOutput + Environment.NewLine + bluetoothText;

            if (!string.IsNullOrWhiteSpace(runtimeText))
            {
                composed += Environment.NewLine + runtimeText;
            }

            return composed + BuildWarningSection(status.Warnings);
        }

        public static string FormatConfigValidation(IReadOnlyList<string> warnings, bool jsonOutput, bool redactOutput = false)
        {
            bool isValid = warnings.Count == 0;
            var snapshot = new CliConfigValidationSnapshot(isValid, RedactWarnings(warnings, redactOutput));

            if (jsonOutput)
            {
                return snapshot.IsValid
                    ? SerializeCliJson(snapshot)
                    : SerializeCliErrorJson(snapshot, 5, "config-validation-warnings", "Configuration has warnings.");
            }

            if (snapshot.IsValid)
            {
                return Localized ? $"{CliLanguage.Localization["Common_Settings"]}: {Result("Valid")}"
                : "configuration is valid.";
            }

            var lines = new List<string> { Localized ? $"{CliLanguage.Localization["Common_Settings"]}: {Result("HasWarnings")}:" : "configuration has warnings:" };
            for (int index = 0; index < snapshot.Warnings.Count; index++)
            {
                lines.Add($"- {CliMessages.Localize(snapshot.Warnings[index])}");
            }

            return string.Join(Environment.NewLine, lines);
        }

        internal static string FormatConfigFileValidation(string path, IReadOnlyList<string> warnings, bool jsonOutput, bool redactOutput)
        {
            IReadOnlyList<string> safeWarnings = RedactWarnings(warnings, redactOutput);
            string code = warnings.Count == 0 ? "config-validation-file-valid" : "config-validation-file-warnings";
            if (jsonOutput)
            {
                var payload = new
                {
                    IsValid = warnings.Count == 0,
                    ReadOnly = true,
                    Scope = "offline",
                    DiagCode = code,
                    Path = FormatPath(path, redactOutput),
                    Warnings = safeWarnings,
                    Note = EnglishResult("ImportCheck")
                };
                return warnings.Count == 0
                    ? SerializeCliJson(payload)
                    : SerializeCliErrorJson(payload, 5, code, $"{FormatPath(path, redactOutput)}: has warnings.");
            }
            return $"[diag-code:{code}] {FormatPath(path, redactOutput)}: {(warnings.Count == 0 ? Result("Valid") : Result("HasWarnings"))}.{Environment.NewLine}" +
                string.Join(Environment.NewLine, safeWarnings.Select(static warning => $"- {CliMessages.Localize(warning)}")) + Environment.NewLine + Result("ImportCheck");
        }

        public static string FormatSupportedKeyList(string kind, IReadOnlyList<string> keys, bool jsonOutput)
        {
            IReadOnlyList<CliKeyMetadata> metadata = ResolveKeyMetadata(kind, keys);

            if (jsonOutput)
            {
                return SerializeCliJson(new
                {
                    Kind = kind,
                    Keys = keys,
                    Details = metadata,
                });
            }

            if (keys.Count == 0)
            {
                return Localized ? $"{Result("Keys", kind)}: {CliLanguage.Localization["Update_None"]}"
                    : $"No supported {kind} keys.";
            }

            var builder = new StringBuilder();
            builder.AppendLine(Result("Keys", kind) + ":");
            for (int index = 0; index < keys.Count; index++)
            {
                CliKeyMetadata detail = metadata[index];
                builder.Append(index + 1);
                builder.Append(". ");
                builder.AppendLine(detail.Key);
                builder.Append("   ");
                builder.Append(detail.ValueType);
                if (!string.IsNullOrWhiteSpace(detail.Range))
                {
                    builder.Append(" | ").Append(Result("Range")).Append(' ');
                    builder.Append(CliKeyMetadataFactory.RangeForDisplay(detail));
                }

                builder.Append(" | ");
                builder.Append(CliKeyMetadataFactory.ScopeForDisplay(detail));
                if (!string.IsNullOrWhiteSpace(detail.DefaultValue))
                {
                    builder.Append(" | ").Append(CliLanguage.KeyText("default") ?? "default").Append(' ');
                    builder.Append(detail.DefaultValue);
                }

                if (!string.IsNullOrWhiteSpace(detail.CurrentValue))
                {
                    builder.Append(" | ").Append(Result("Current")).Append(' ');
                    builder.Append(detail.CurrentValue);
                }

                builder.AppendLine();
                builder.Append("   ");
                builder.AppendLine(CliKeyMetadataFactory.DescribeForDisplay(detail));
            }

            return builder.ToString().TrimEnd();
        }

        private static IReadOnlyList<CliKeyMetadata> ResolveKeyMetadata(string kind, IReadOnlyList<string> keys)
        {
            IReadOnlyList<CliKeyMetadata> knownMetadata = kind.ToLowerInvariant() switch
            {
                "config" => CliConfigManager.GetKeyMetadata(),
                "runtime" => CliRuntimeManager.GetKeyMetadata(),
                _ => [],
            };
            Dictionary<string, CliKeyMetadata> byKey = knownMetadata.ToDictionary(
                static detail => detail.Key,
                StringComparer.OrdinalIgnoreCase);

            return [.. keys.Select(key => byKey.TryGetValue(key, out CliKeyMetadata? detail)
                ? detail
                : CliKeyMetadataFactory.Create(key, "unknown", null, kind))];
        }
    }
}
