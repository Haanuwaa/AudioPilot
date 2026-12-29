using AudioPilot.Cli;
using AudioPilot.Coordinators;
using AudioPilot.Logging;
using AudioPilot.Models;

namespace AudioPilot.ViewModels
{
    public partial class AppViewModel
    {
        private void RecordExecutionHistory(ExecutionHistoryEntry entry)
        {
            _executionHistory.Value.Record(entry);
            if (entry.Kind == ExecutionHistoryKind.Routine) RefreshRoutineHistory(entry.RoutineId);
            if (entry.TraceId != null)
            {
                using var trace = OperationTrace.Attach(entry.TraceId);
                _logger.Info("Diagnostics", () => $"operation-completed | historyId={entry.OpId} kind={entry.Kind} action={entry.Action} outcome={(entry.Success ? "success" : entry.Skipped ? "skipped" : entry.DiagCode ?? "failed")}");
            }
        }

        private void RecordMuteHistory(PendingMuteStateApply request, bool succeeded, bool skipped, bool partial, bool unchanged = false)
        {
            string target = request.Context == nameof(MuteInput) ? "input" : request.Context == nameof(MuteOutput) ? "output" : "deafen";
            bool enabled = (target == "input" ? request.MuteMicrophone : request.MutePlayback) == true;
            RecordExecutionHistory(new ExecutionHistoryEntry(request.OperationId ?? $"mute:{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ExecutionHistoryKind.Mute,
                request.Source, request.Action ?? (target == "deafen" ? "deafen-set" : $"mute-{target}-set"), succeeded, skipped || unchanged,
                unchanged ? "Mute state already matched." : skipped ? "Mute request superseded by a newer choice." : succeeded ? $"{target} mute {(enabled ? "enabled" : "disabled")}."
                    : partial ? "Mute change partially applied." : "Mute change could not be confirmed.",
                Target: target, Enabled: succeeded ? enabled : null, DiagCode: unchanged ? "mute-no-change" : succeeded || skipped ? null : partial ? "mute-change-partial" : "mute-change-failed",
                ElapsedMs: System.Diagnostics.Stopwatch.GetElapsedTime(request.StartedTimestamp).TotalMilliseconds, TraceId: request.TraceId));
        }

        private async Task<bool> ApplyCliMuteAsync(string actionName, string target, bool enabled, Action<bool> change, CancellationToken cancellationToken)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ShutdownToken);
            linked.Token.ThrowIfCancellationRequested();
            if (IsRuntimeShutdownRequested || _isCleaningUp) return false;
            if (target == "input" && PushToTalkOwnsInput) return false;
            // Deafen owns both endpoints. A matching request still needs to await any pending write.
            bool heldByDeafen = Deafen && target != "deafen";
            if (heldByDeafen && (!enabled || actionName.EndsWith("-toggle", StringComparison.Ordinal))) return false;
            string previousSource = _muteRequestSource;
            string? previousAction = _muteRequestAction;
            long revision = _muteIntentRevision;
            Task<MuteStateApplyOutcome>? pending;
            try
            {
                _muteRequestSource = "cli";
                _muteRequestAction = actionName;
                if (!heldByDeafen) change(enabled);
                pending = revision != _muteIntentRevision || _lastMuteStateApplyTask is { IsCompleted: false } ? _lastMuteStateApplyTask : null;
            }
            finally { _muteRequestSource = previousSource; _muteRequestAction = previousAction; }

            bool changed = revision != _muteIntentRevision;
            long requestedRevision = _muteIntentRevision;
            MuteStateApplyOutcome outcome = pending != null
                ? await pending.WaitAsync(linked.Token)
                : new(requestedRevision, true, true, false);
            linked.Token.ThrowIfCancellationRequested();
            if (IsRuntimeShutdownRequested || _isCleaningUp || !outcome.IsCurrent
                || outcome.Revision != _muteIntentRevision || requestedRevision != _muteIntentRevision) return false;
            if (!changed)
                RecordExecutionHistory(new ExecutionHistoryEntry($"mute:{Guid.NewGuid():N}", DateTimeOffset.UtcNow,
                    ExecutionHistoryKind.Mute, "cli", actionName, false, true, "No mute state change requested.", DiagCode: "mute-no-change"));
            bool effective = target switch { "input" => Deafen || MuteInput, "output" => Deafen || MuteOutput, _ => Deafen };
            bool succeeded = outcome.Succeeded && !DeafenPartial &&
                (actionName.EndsWith("-toggle", StringComparison.Ordinal) || effective == enabled);
            _audioCommandCoordinator.ShowMuteResult(target, effective, succeeded, outcome.PartiallySucceeded || DeafenPartial);
            return succeeded;
        }

        private async ValueTask<DirectDeviceSwitchOutcome> TrackDirectDeviceSwitchAsync(Func<ValueTask<DirectDeviceSwitchOutcome>> operation, bool output, string name)
        {
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            string operationId = $"switch:{Guid.NewGuid():N}";
            using var receipt = ManualSwitchReceipt.Begin(output, operationId);
            using var trace = OperationTrace.Start("device-switch", _logger, OperationTrace.CurrentId ?? operationId);
            DirectDeviceSwitchOutcome outcome = DirectDeviceSwitchOutcome.Failed;
            string? error = null;
            try { return outcome = await operation(); }
            catch (OperationCanceledException) when (IsRuntimeShutdownRequested) { return outcome = DirectDeviceSwitchOutcome.Canceled; }
            catch (Exception ex) { error = ex.GetType().Name; throw; }
            finally
            {
                if (outcome == DirectDeviceSwitchOutcome.Succeeded) receipt.Commit(_audio.RecentChanges);
                trace.Complete(outcome.ToString().ToLowerInvariant());
                string summary = outcome switch
                {
                    DirectDeviceSwitchOutcome.Succeeded => "Device switch completed.",
                    DirectDeviceSwitchOutcome.Unavailable => "The requested device is unavailable.",
                    DirectDeviceSwitchOutcome.Canceled => "Device switch canceled.",
                    _ => "Device switch failed.",
                };
                RecordExecutionHistory(new ExecutionHistoryEntry(operationId, DateTimeOffset.UtcNow, ExecutionHistoryKind.Switch, "manual",
                    output ? "switch-output-device" : "switch-input-device", outcome == DirectDeviceSwitchOutcome.Succeeded,
                    outcome == DirectDeviceSwitchOutcome.Canceled, summary, outcome is DirectDeviceSwitchOutcome.Failed or DirectDeviceSwitchOutcome.Unavailable ? error ?? summary : null,
                    OutputDeviceName: output ? name : null, InputDeviceName: output ? null : name,
                    DiagCode: outcome switch { DirectDeviceSwitchOutcome.Succeeded => null, DirectDeviceSwitchOutcome.Unavailable => "switch-device-unavailable", DirectDeviceSwitchOutcome.Canceled => "switch-canceled", _ => "switch-failed" },
                    ElapsedMs: System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds, TraceId: trace.Id));
            }
        }

        private async ValueTask<bool> TrackDeviceSwitchAsync(Func<ValueTask<bool>> operation, bool output, bool reverse, string source, string? requestedName = null, bool direct = false)
        {
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            string operationId = $"switch:{Guid.NewGuid():N}";
            using var receipt = ManualSwitchReceipt.Begin(output, operationId);
            using var trace = OperationTrace.Start("device-switch", _logger, OperationTrace.CurrentId ?? operationId);
            string? previous = source == "cli" && !direct ? TryGetCurrentDefaultDeviceName(output) : null;
            bool success = false;
            string? error = null;
            try { success = await operation(); trace.Complete(success ? "success" : "not-completed"); return success; }
            catch (Exception ex) { error = ex.GetType().Name; throw; }
            finally
            {
                if (success) receipt.Commit(_audio.RecentChanges);
                string? current = source == "cli" && !direct ? TryGetCurrentDefaultDeviceName(output) : requestedName;
                RecordSwitchHistory(output, reverse, source, success, false,
                    error ?? (success ? "Device switch completed." : "Device switch was not completed or was rejected; recovery may still be pending."),
                    System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds, previous, current, error != null, operationId, trace.Id, direct);
            }
        }

        private void RecordFallbackHistory(DeviceFallbackResult result)
        {
            string summary = result.Outcome == DeviceFallbackOutcome.Recording
                ? $"{result.Role} · Input in use"
                : result.Role.ToString();
            RecordSwitchHistory(result.Output, false, result.Returning ? "priority-return" : "fallback",
                result.Outcome == DeviceFallbackOutcome.Switched,
                result.Outcome is DeviceFallbackOutcome.Recording or DeviceFallbackOutcome.Skipped,
                summary, direct: true);
        }

        private void RecordSwitchHistory(bool output, bool reverse, string source, bool success, bool skipped, string summary,
            double? elapsedMs = null, string? previous = null, string? deviceName = null, bool faulted = false,
            string? operationId = null, string? traceId = null, bool direct = false)
        {
            RecordExecutionHistory(new ExecutionHistoryEntry(operationId ?? $"switch:{Guid.NewGuid():N}", DateTimeOffset.UtcNow,
                ExecutionHistoryKind.Switch, source, direct || source == "picker" ? output ? "switch-output-device" : "switch-input-device"
                    : output ? reverse ? "switch-output-reverse" : "switch-output" : reverse ? "switch-input-reverse" : "switch-input",
                success, skipped, summary, success ? null : summary, OutputDeviceName: output ? deviceName : null,
                InputDeviceName: output ? null : deviceName, Target: previous,
                DiagCode: success || skipped ? null : faulted ? "switch-failed" : "switch-not-completed", ElapsedMs: elapsedMs, TraceId: traceId));
        }

        internal void RecordCoordinatorExecutionHistory(ExecutionHistoryEntry entry)
        {
            RecordExecutionHistory(entry);
        }

        private string GetDiagnosticsHistoryOutput(bool jsonOutput, int? limit, string? type, bool redactOutput) =>
            CliDiagnosticsOperation.GetExecutionHistory(_executionHistory.Value, jsonOutput, limit, type, redactOutput);

        private (bool Found, string Output) GetDiagnosticsHistoryDetailOutput(string opId, bool jsonOutput, bool redactOutput) =>
            CliDiagnosticsOperation.GetExecutionHistoryDetail(_executionHistory.Value, opId, jsonOutput, redactOutput);

        private void RecordRoutineExecutionHistory(AudioRoutine routine, string executionSource, RoutineExecutionResult result, string? correlatedOperationId)
        {
            string opId = string.IsNullOrWhiteSpace(correlatedOperationId)
                ? CreateRoutineOperationId("routine-execution")
                : correlatedOperationId!;

            RecordExecutionHistory(ExecutionHistoryEntry.RoutineRun(routine, executionSource, result, opId));
        }

        private string? TryGetCurrentDefaultDeviceName(bool output)
        {
            try
            {
                using var device = output
                    ? _audio.GetDefaultPlaybackDevice()
                    : _audio.GetDefaultRecordingDevice();
                return device?.FriendlyName;
            }
            catch
            {
                return null;
            }
        }
    }
}
