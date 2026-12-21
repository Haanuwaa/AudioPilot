namespace AudioPilot.Models
{
    public sealed record ExecutionHistoryEntry(
        string OpId,
        DateTimeOffset TimestampUtc,
        ExecutionHistoryKind Kind,
        string Source,
        string Action,
        bool Success,
        bool Skipped,
        string? Summary = null,
        string? Reason = null,
        string? RoutineId = null,
        string? RoutineName = null,
        string? OutputDeviceName = null,
        string? InputDeviceName = null,
        string? Target = null,
        bool? OutputSucceeded = null,
        bool? InputSucceeded = null,
        bool? Enabled = null,
        bool? AwaitingAppCompletion = null,
        bool? AppOutputApplied = null,
        bool? AppInputApplied = null,
        string? DiagCode = null,
        double? ElapsedMs = null,
        IReadOnlyDictionary<string, string>? Details = null,
        string? TraceId = null)
    {
        internal static string FormatRoutineRunSummary(string name, bool success, bool skipped, bool awaitingAppCompletion)
        {
            if (skipped) return $"Routine '{name}' skipped.";
            if (!success) return $"Routine '{name}' failed.";
            return awaitingAppCompletion ? $"Routine '{name}' started; waiting for app audio." : $"Routine '{name}' completed.";
        }

        internal static ExecutionHistoryEntry RoutineSkipped(AudioRoutine routine, string source, string code, string reason) => new(
            OpId: $"routine-run:{Guid.NewGuid():N}", TimestampUtc: DateTimeOffset.UtcNow, Kind: ExecutionHistoryKind.Routine,
            Source: source, Action: "routine-run", Success: false, Skipped: true,
            Summary: FormatRoutineRunSummary(routine.Name, success: false, skipped: true, awaitingAppCompletion: false),
            // The CLI error can contain the application name. History also feeds redacted Diagnostics.
            Reason: code switch
            {
                "routine-target-app-not-running" => "Skipped (app not running)",
                "routine-target-app-unavailable" => "Skipped (app state unavailable)",
                _ => reason,
            },
            RoutineId: routine.Id, RoutineName: routine.Name,
            Target: routine.TargetSummary, DiagCode: code,
            Details: new Dictionary<string, string> { ["trigger"] = routine.TriggerKind.ToString(), ["executionSource"] = source });

        internal static ExecutionHistoryEntry RoutineRun(
            AudioRoutine routine,
            string executionSource,
            RoutineExecutionResult result,
            string opId)
        {
            static string FormatBool(bool? value) => value.HasValue ? value.Value.ToString() : "none";

            bool skipped = result.Skipped || result.SkipCode != null;
            string? volumeFailure = result.Volume.MasterSucceeded == false && result.Volume.MicSucceeded == false
                ? "Master and microphone volume could not be applied."
                : result.Volume.MasterSucceeded == false ? "Master volume could not be applied."
                : result.Volume.MicSucceeded == false ? "Microphone volume could not be applied." : null;
            bool hasFailureDetail = (result.Output.Succeeded != true && !string.IsNullOrWhiteSpace(result.Output.FailureDetail))
                || (result.Input.Succeeded != true && !string.IsNullOrWhiteSpace(result.Input.FailureDetail))
                || !string.IsNullOrWhiteSpace(result.Mute.FailureDetail)
                || !string.IsNullOrWhiteSpace(result.Communications.FailureDetail)
                || !string.IsNullOrWhiteSpace(result.InputMonitoring.FailureDetail)
                || !string.IsNullOrWhiteSpace(result.AppAudio.FailureDetail);
            bool success = !skipped && result.Success && !hasFailureDetail;

            string? reason = skipped
                ? result.SkipReason ?? result.Output.FailureDetail ?? result.Input.FailureDetail ?? result.AppAudio.FailureDetail ?? routine.LastRunDetail
                : !success
                    ? result.Communications.FailureDetail ?? result.Mute.FailureDetail ?? result.InputMonitoring.FailureDetail ?? result.AppAudio.FailureDetail ?? result.Output.FailureDetail ?? result.Input.FailureDetail ?? volumeFailure ?? "Routine execution failed."
                    : result.AwaitingAppCompletion
                        ? "Waiting for app audio to appear before completing per-app routing."
                        : null;

            string diagCode = skipped
                ? result.SkipCode ?? "routine-run-skipped"
                : !success
                    ? result.HasPartialSuccess
                        ? "routine-run-partial"
                        : "routine-run-failed"
                    : result.AwaitingAppCompletion
                        ? "routine-run-awaiting-app-audio"
                        : "routine-run-success";

            return new ExecutionHistoryEntry(
                OpId: opId,
                TimestampUtc: DateTimeOffset.UtcNow,
                Kind: ExecutionHistoryKind.Routine,
                Source: executionSource,
                Action: "routine-run",
                Success: success,
                Skipped: skipped,
                Summary: FormatRoutineRunSummary(routine.Name, success, skipped, result.AwaitingAppCompletion),
                Reason: reason,
                RoutineId: routine.Id,
                RoutineName: routine.Name,
                OutputDeviceName: skipped ? null : result.Output.DeviceName,
                InputDeviceName: skipped ? null : result.Input.DeviceName,
                Target: routine.TargetSummary,
                OutputSucceeded: skipped ? null : result.Output.Succeeded,
                InputSucceeded: skipped ? null : result.Input.Succeeded,
                AwaitingAppCompletion: result.AwaitingAppCompletion,
                AppOutputApplied: result.Output.AppRouteApplied,
                AppInputApplied: result.Input.AppRouteApplied,
                DiagCode: diagCode,
                ElapsedMs: result.ElapsedMs,
                Details: new Dictionary<string, string>
                {
                    ["trigger"] = routine.TriggerKind.ToString(),
                    ["executionSource"] = executionSource,
                    ["masterVolumeSucceeded"] = FormatBool(result.Volume.MasterSucceeded),
                    ["micVolumeSucceeded"] = FormatBool(result.Volume.MicSucceeded),
                    ["communicationsOutputSucceeded"] = FormatBool(result.Communications.OutputSucceeded),
                    ["communicationsInputSucceeded"] = FormatBool(result.Communications.InputSucceeded),
                    ["outputMuteAction"] = routine.OutputMuteAction.ToString(),
                    ["inputMuteAction"] = routine.InputMuteAction.ToString(),
                    ["outputMuteSucceeded"] = FormatBool(result.Mute.OutputSucceeded),
                    ["inputMuteSucceeded"] = FormatBool(result.Mute.InputSucceeded),
                    ["inputMonitoringAction"] = routine.InputMonitoringAction.ToString(),
                    ["inputMonitoringSucceeded"] = FormatBool(result.InputMonitoring.Succeeded),
                    ["appMuteAction"] = routine.AppMuteAction.ToString(),
                    ["appAudioSucceeded"] = FormatBool(result.AppAudio.Succeeded),
                    ["appAudioApplied"] = result.AppAudio.Applied.ToString(),
                    ["appAudioRulesApplied"] = result.AppAudio.RulesApplied.ToString(),
                });
        }
    }
}
