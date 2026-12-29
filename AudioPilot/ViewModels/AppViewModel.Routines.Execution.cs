using AudioPilot.Cli;
using AudioPilot.Localization;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Browser;
using AudioPilot.Services.Routines;

namespace AudioPilot.ViewModels
{
    public partial class AppViewModel
    {
        private Task<RoutineExecutionResult> ExecuteRoutineForResolvedProcessAsync(AudioRoutine routine, int processId, bool showOverlay, string executionSource, string? correlatedOperationId = null, bool trackLifetime = true, CancellationToken cancellationToken = default)
        {
            if (IsRuntimeShutdownRequested || IsUpdateAdmissionBlocked) return Task.FromResult(BuildSkippedRoutineExecutionResult());
            return ExecuteClonedRoutineForResolvedProcessAsync(routine, routine.Clone(), processId, showOverlay, executionSource, correlatedOperationId, trackLifetime, cancellationToken);
        }

        private async Task<RoutineExecutionResult> ExecuteClonedRoutineForResolvedProcessAsync(AudioRoutine sourceRoutine, AudioRoutine snapshot, int processId, bool showOverlay, string executionSource, string? correlatedOperationId = null, bool trackLifetime = true, CancellationToken cancellationToken = default)
        {
            if (IsRuntimeShutdownRequested || IsUpdateAdmissionBlocked) return BuildSkippedRoutineExecutionResult();
            bool isManual = IsManualRoutineSource(executionSource);
            if (_routineRuntime.AutomaticPaused && !isManual)
                return BuildSkippedRoutineExecutionResult();
            if (!trackLifetime && snapshot.Triggers.Count > 0 && string.IsNullOrEmpty(snapshot.TriggerIdentity))
                snapshot.TriggerIdentity = snapshot.Triggers[0].Id;
            bool delayed = !isManual && snapshot.TriggerDelaySeconds > 0;
            if (delayed)
                RecordRoutineStage(snapshot, executionSource, "routine-delay", "Waiting for the activation delay.");
            try
            {
                RoutineExecutionResult result = await _routineRuntime.Lifetime.RunActivationAsync(snapshot, processId,
                    token => executionSource == "application-exit" && !_routineRuntime.ApplicationExits.IsCurrent(sourceRoutine)
                        ? Task.FromResult(RecordExpiredTrigger(snapshot, executionSource))
                        : ExecuteRoutineActivationAsync(sourceRoutine, snapshot, processId, showOverlay, executionSource, correlatedOperationId, trackLifetime, token), isManual: isManual, cancellationToken: cancellationToken);
                if (snapshot.PlaySoundAfterApplying && executionSource != "cli" && result.CanPlayCompletionSound)
                    QueueRoutineCue(snapshot.Id, isManual, () => !cancellationToken.IsCancellationRequested);
                return result;
            }
            catch (OperationCanceledException)
            {
                if (delayed && !IsRuntimeShutdownRequested)
                    RecordRoutineStage(snapshot, executionSource, "routine-cancelled", "Delayed activation was cancelled.", skipped: true);
                if (cancellationToken.IsCancellationRequested) throw;
                if (snapshot.Speech == null)
                    _logger.Debug("AppViewModel", () => $"routine-activation-cancelled | routineId={LogPrivacy.Id(snapshot.Id)} source={executionSource}");
                return BuildSkippedRoutineExecutionResult();
            }
        }

        private async Task<RoutineExecutionResult> ExecuteRoutineActivationAsync(AudioRoutine sourceRoutine, AudioRoutine routine, int processId, bool showOverlay, string executionSource, string? correlatedOperationId = null, bool trackLifetime = true, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            RoutineProcessSnapshot? processIdentity = null;
            if (executionSource == "device-default" && !await _routineRuntime.RecheckDefaultAsync(sourceRoutine, cancellationToken))
                return RecordExpiredTrigger(routine, executionSource);
            if (executionSource is "schedule-range" or "obs-studio" or "device-activity" or "power-plugged-in" or "power-battery"
                && !await _routineRuntime.RecheckEnvironmentAsync(routine, executionSource, cancellationToken))
                return RecordExpiredTrigger(routine, executionSource);
            if (executionSource == "website-audio" &&
                (routine.TriggerWebsite is not { } site || !BrowserHub.IsSiteActive(site)))
                return RecordExpiredTrigger(routine, executionSource);
            if (routine.Speech != null && executionSource == "application-playback" && processId == 0)
            {
                await _routineRuntime.RecheckSpeechAsync(routine, cancellationToken);
            }
            else if (executionSource is "application-recording" or "application-playback")
            {
                processIdentity = await _routineRuntime.GetCurrentActivityProcessAsync(routine, processId, cancellationToken);
                if (processIdentity == null) return RecordExpiredTrigger(routine, executionSource);
            }
            if (executionSource == "device-availability" && (!_routineRuntime.Availability.IsCurrentConfiguration(routine) || !_routineRuntime.Availability.IsPending(sourceRoutine)))
                return RecordExpiredTrigger(routine, executionSource);
            if (executionSource is "network-connect-trigger" or "network-disconnect-trigger" && routine.TriggerDelaySeconds > 0
                && !IsNetworkTriggerStillSatisfied(routine, executionSource))
                return RecordExpiredTrigger(routine, executionSource);
            if (processId > 0) processIdentity ??= _routineRuntime.ProcessSnapshots.TryCapture(processId);
            bool extendApplicationRouting = executionSource == "application-launch" && routine.RouteToApplication &&
                string.Equals(Helpers.RoutineTriggerPathHelper.NormalizeTriggerTarget(routine.TargetAppPath),
                    Helpers.RoutineTriggerPathHelper.NormalizeTriggerTarget(routine.TriggerAppPath), StringComparison.OrdinalIgnoreCase);
            if (extendApplicationRouting && processIdentity is { } started && _routineRuntime.Lifetime.LeaseCount > 0)
            {
                var processes = await Task.Run(() => CaptureProcessSnapshots(RoutineProcessSnapshotCaptureOptions.Full), cancellationToken);
                extendApplicationRouting = !RoutineApplicationRouting.ShouldSkipRoutineAppStartMatchForExistingLease(
                    new(routine, processId), started, _routineRuntime.Lifetime.GetLeases(), processes);
            }
            bool joined = false;
            if (!IsManualRoutineSource(executionSource))
            {
                RoutineExecutionService? requirements = routine.Conditions.HasRequirements ? CreateRoutineExecutionService() : null;
                bool Join() => _routineRuntime.Lifetime.TryJoinActiveRoutine(routine, processId, processIdentity, trackLifetime, extendApplicationRouting, cancellationToken,
                    isEligible: requirements == null ? null : () => requirements.CheckConditions(routine.Conditions, cancellationToken) == null);
                joined = requirements == null ? Join() : await Task.Run(Join, cancellationToken);
            }
            if (joined)
            {
                if (extendApplicationRouting)
                {
                    UpdateRoutineAppStartMonitorState();
                    QueueRoutineAppOutputLeaseRefresh();
                }
                RecordRoutineStage(routine, executionSource, "routine-joined", "The same actions are already active.", skipped: true);
                if (routine.Speech == null)
                    _logger.Debug("AppViewModel", () => $"routine-trigger-joined | routineId={LogPrivacy.Id(routine.Id)} trigger={LogPrivacy.Id(routine.RuntimeTriggerKey)} source={executionSource} processId={FormatRoutineLogProcessId(processId)} extendRouting={extendApplicationRouting}");
                return BuildSkippedRoutineExecutionResult();
            }
            RoutineExecutionResult executed = default;
            bool restorationAdopted = false;
            try
            {
                int? routingHint = !trackLifetime || string.Equals(routine.TargetAppPath, routine.TriggerAppPath, StringComparison.OrdinalIgnoreCase)
                    ? processId > 0 ? processId : null : null;
                RoutineStatefulActivationExecutionResult activationResult = await AppViewModelRoutineStatefulActivationHelper.ExecuteAsync(
                    routine,
                    routine.TriggerKind == RoutineTriggerKind.Application ? processId : null,
                    showOverlay,
                    executionSource,
                    _logger,
                    CaptureRoutineRestoreSnapshotIfNeeded,
                    async (targetRoutine, shouldShowOverlay, rootProcessId, source) =>
                    {
                        executed = await InvokeOnDispatcherAsync(
                            () => ExecuteClonedRoutineAsync(targetRoutine, shouldShowOverlay, applicationProcessId: targetRoutine.RouteToApplication ? routingHint : rootProcessId, executionSource: source, correlatedOperationId: correlatedOperationId, captureAudioRestoration: trackLifetime && targetRoutine.RestorePreviousAudioOnDeactivate && targetRoutine.IsStatefulTrigger, cancellationToken: cancellationToken),
                            BuildSkippedRoutineExecutionResult());
                        return executed;
                    },
                    (target, pid, restore) =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (executed.OwnsRoleRestoration && restore is { } oldSnapshot)
                            restore = oldSnapshot with
                            {
                                PreviousOutputDeviceId = "",
                                PreviousInputDeviceId = "",
                                PreviousOutputVolumePercent = target.HasOutputTarget ? null : oldSnapshot.PreviousOutputVolumePercent,
                                PreviousInputVolumePercent = target.HasInputTarget ? null : oldSnapshot.PreviousInputVolumePercent,
                            };
                        if (executed.OwnsVolumeRestoration && restore is { } volumeSnapshot)
                            restore = volumeSnapshot with { PreviousOutputVolumePercent = null, PreviousInputVolumePercent = null };
                        if (executed.AudioRestoration != null)
                            restore = (restore ?? new RoutineAudioRestoreSnapshot("", "", "", "")) with { AudioRestoration = executed.AudioRestoration };
                        RegisterRoutineStatefulSession(target, pid, restore, processIdentity,
                            executed.RoutingProcessId is int routedPid ? _routineRuntime.Lifetime.FindLease(RoutineApplicationRouting.CreateRoutineAppOutputLeaseKey(target.Id, routedPid)) : null,
                            executed.AppAudio.AppliedRuleSessionKeys,
                            executed.LaunchRoutes, cancellationToken);
                        restorationAdopted = true;
                    },
                    BuildRoutineExecutionLogContext,
                    BuildRoutineExecutionResultLogContext, trackLifetime, cancellationToken);
                RoutineExecutionResult result = activationResult.Result;

                return result;
            }
            finally
            {
                if (!restorationAdopted)
                {
                    if (executed.AudioRestoration is { } restoration)
                        await Task.Run(() => restoration.Complete(true), CancellationToken.None);
                    if (trackLifetime && routine.RouteToApplication && executed.HasPerAppRoutingContinuation && executed.RoutingProcessId is int orphanedPid)
                    {
                        string leaseKey = RoutineApplicationRouting.CreateRoutineAppOutputLeaseKey(routine.Id, orphanedPid);
                        if (_routineRuntime.Lifetime.FindLease(leaseKey) is { IsManual: false, AutomaticActivationSequence: null } orphanedLease)
                        {
                            RoutineAppOutputLease? removed = _routineRuntime.Lifetime.RemoveLease(orphanedLease.LeaseKey, orphanedLease.Generation);
                            if (removed != null)
                            {
                                CompletePendingAppAudioWaitForRemovedLease(removed);
                                _routineRuntime.UpdateRoutingSessionMonitoring();
                                UpdateRoutineAppStartMonitorState();
                                if (routine.RestorePreviousAudioOnDeactivate && orphanedPid > 0)
                                {
                                    var (resetOutput, resetInput) = _routineRuntime.Lifetime.GetOwnedRoutingResetFlows(removed, output: true, input: true);
                                    if (resetOutput || resetInput)
                                    {
                                        await Task.Run(() => ResetOwnedRoutineRouting(removed, resetOutput, resetInput, $"routine-orphan-cleanup:{routine.Id}"), CancellationToken.None);
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }

        private void OnRoutineTriggeredFromHotkey(AudioRoutine routine)
        {
            long generation = _hotkeys.CaptureGeneration;
            _routineRuntime.QueueWork(async workToken =>
            {
                try
                {
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(ShutdownToken, workToken);
                    CancellationToken token = linked.Token;
                    await InvokeOnDispatcherAsync(async () =>
                    {
                        if (IsRuntimeShutdownRequested || IsUpdateAdmissionBlocked || _isCleaningUp || token.IsCancellationRequested || !_hotkeys.CanDispatch(generation)) return;
                        AudioRoutine? current;
                        lock (_settingsLock)
                        {
                            current = _cachedSettings?.Routines.Items.FirstOrDefault(candidate =>
                                candidate.Enabled && string.Equals(candidate.Id, routine.Id, StringComparison.OrdinalIgnoreCase) &&
                                string.Equals(candidate.HotkeyCycleGroup, routine.HotkeyCycleGroup, StringComparison.OrdinalIgnoreCase) &&
                                AreHotkeyStringsEquivalent(candidate.Hotkey, routine.Hotkey));
                        }
                        if (current != null && _hotkeyRegistrationCoordinator.IsCurrentRoutineHotkeyRegistered(current))
                            await ExecuteRoutineFromHotkeyCoreAsync(current, token);
                    });
                }
                catch (OperationCanceledException) when (ShutdownToken.IsCancellationRequested || workToken.IsCancellationRequested)
                {
                }
                catch (Exception ex)
                {
                    _logger.Error("AppViewModel", "routine-hotkey-dispatch-failed", nameof(OnRoutineTriggeredFromHotkey), ex);
                }
            }, nameof(OnRoutineTriggeredFromHotkey));
        }

        private Task ExecuteRoutineFromHotkeyAsync(AudioRoutine routine) =>
            ExecuteRoutineFromHotkeyCoreAsync(routine, ShutdownToken);

        private async Task ExecuteRoutineFromHotkeyCoreAsync(AudioRoutine routine, CancellationToken cancellationToken)
        {
            if (!routine.Enabled)
            {
                return;
            }

            if (!string.IsNullOrEmpty(routine.HotkeyCycleGroup))
            {
                await CycleRoutineHotkeyGroupCoreAsync(routine.HotkeyCycleGroup, cancellationToken);
                return;
            }
            await RunRoutineManuallyCoreAsync(routine, "hotkey", cancellationToken);
        }

        private readonly RoutineHotkeyCycleService _routineHotkeyCycles = new();

        private Task CycleRoutineHotkeyGroupAsync(string group) =>
            CycleRoutineHotkeyGroupCoreAsync(group, ShutdownToken);

        private async Task CycleRoutineHotkeyGroupCoreAsync(string group, CancellationToken cancellationToken)
        {
            bool executionAttempted = false;
            var skippedCodes = new HashSet<string>(StringComparer.Ordinal);
            RoutineCycleResult cycle = await _routineHotkeyCycles.RunAsync(group, GetPersistedRoutineSnapshot(), async (candidate, token) =>
            {
                var resolution = await Task.Run(() =>
                {
                    bool found = CliRoutineExecutionPolicy.TryResolveManualRunProcessId(candidate, _routineRuntime.ProcessSnapshots, out int? pid, out string? code, out string? message, includeParentProcessId: true);
                    return (found, pid, code, message);
                }, token);
                if (!resolution.found)
                {
                    if (resolution.code != null) skippedCodes.Add(resolution.code);
                    SetRoutineLastRunState(candidate, RoutineLastRunState.Skipped,
                        resolution.code == CliRoutineExecutionPolicy.TargetAppUnavailableCode ? "Skipped (app state unavailable)" : "Skipped (app not running)",
                        skipCode: resolution.code);
                    return new RoutineExecutionResult(false, Skipped: true, SkipCode: resolution.code, SkipReason: resolution.message);
                }
                executionAttempted = true;
                return await ExecuteRoutineForResolvedProcessAsync(candidate, resolution.pid ?? 0, showOverlay: false,
                    executionSource: "hotkey", trackLifetime: false, cancellationToken: token);
            }, cancellationToken, CycleAppDevicesAsync);
            _logger.Debug("AppViewModel", () => $"routine-cycle-result | group={LogPrivacy.Label(group)} code={cycle.Code} routineId={LogPrivacy.Id(cycle.Routine?.Id)}");
            if (cycle.Code == "routine-cycle-busy") return;
            if (cycle.Code is AppDeviceCycle.Unavailable or AppDeviceCycle.NoAlternative or
                CliRoutineExecutionPolicy.TargetAppUnavailableCode or "routine-target-app-not-running")
            {
                string reason = Localization[cycle.Code switch
                {
                    AppDeviceCycle.NoAlternative => "AppCycle_NoOther",
                    AppDeviceCycle.Unavailable => "Routing_ReadFailed",
                    CliRoutineExecutionPolicy.TargetAppUnavailableCode => "Overlay_ApplicationStateUnavailable",
                    _ => "Overlay_ApplicationNotRunning",
                }];
                RecordExecutionHistory(new($"routine-cycle:{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ExecutionHistoryKind.Routine,
                    "hotkey", "routine-cycle", false, true, "No eligible routines in the hotkey group.", reason,
                    DiagCode: cycle.Code, Details: new Dictionary<string, string> { ["skipCodes"] = cycle.Code }));
                _overlay.Show(OverlayDeviceKind.Error, Localization["Overlay_NoEligibleRoutines"], reason);
                return;
            }
            if (cycle.Code == "routine-cycle-no-eligible-routines" && !executionAttempted)
                RecordExecutionHistory(new($"routine-cycle:{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ExecutionHistoryKind.Routine,
                    "hotkey", "routine-cycle", false, true, "No eligible routines in the hotkey group.",
                    "Group members are disabled or their target application is not available.", DiagCode: cycle.Code,
                    Details: new Dictionary<string, string> { ["skipCodes"] = string.Join(",", skippedCodes.Order(StringComparer.Ordinal)) }));
            if (cycle.Routine is { } selected)
            {
                if (cycle.Execution.Output.Succeeded == true && !cycle.Execution.AwaitingAppCompletion && !string.IsNullOrWhiteSpace(cycle.Execution.Output.DeviceName))
                    MarkSwitchOverlayShown(output: true);
                if (cycle.Execution.Input.Succeeded == true && !string.IsNullOrWhiteSpace(cycle.Execution.Input.DeviceName))
                    MarkSwitchOverlayShown(output: false);
                if (cycle.Execution.Success)
                    _overlay.ShowRoutineSummary(selected.Name, selected.BuildTargetSummary(" | ", _localization ?? LocalizationService.Default));
                else
                    _overlay.Show(OverlayDeviceKind.Error, "Routine failed",
                        cycle.Execution.Output.FailureDetail ?? cycle.Execution.Input.FailureDetail ??
                        cycle.Execution.Communications.FailureDetail ?? cycle.Execution.Mute.FailureDetail ?? cycle.Execution.InputMonitoring.FailureDetail ?? cycle.Execution.AppAudio.FailureDetail ??
                        GetVolumeFailureDetail(cycle.Execution) ?? "Check the device states and try again.",
                        icon: OverlayIcon.Warning);
                if (!cycle.Execution.Success && !_overlay.IsOverlayEnabled())
                    ShowManualRoutineFailure(selected.Name);
            }
            else _overlay.Show(OverlayDeviceKind.Error, "No eligible routines", group);
        }

        internal bool CanRunRoutineManually(AudioRoutine? routine) => routine is { Enabled: true } && Routines.Contains(routine)
            && !IsRuntimeShutdownRequested && !_isCleaningUp && !IsResettingSettings && !_isApplyingSettings && !_isSaving && !IsSavingRoutines;

        private Task RunRoutineManuallyAsync(AudioRoutine routine, string source) =>
            RunRoutineManuallyCoreAsync(routine, source, ShutdownToken);

        private async Task RunRoutineManuallyCoreAsync(AudioRoutine routine, string source, CancellationToken cancellationToken)
        {
            AudioRoutine snapshot = routine.Clone();
            var (success, processId, errorCode, errorMessage) = await Task.Run(() =>
            {
                bool resolved = CliRoutineExecutionPolicy.TryResolveManualRunProcessId(
                    snapshot, _routineRuntime.ProcessSnapshots, out int? resolvedProcessId, out string? code, out string? message, includeParentProcessId: true);
                return (resolved, resolvedProcessId, code, message);
            }, cancellationToken);
            if (!success)
            {
                bool unknown = errorCode == CliRoutineExecutionPolicy.TargetAppUnavailableCode;
                SetRoutineLastRunState(routine, RoutineLastRunState.Skipped, unknown ? "Skipped (app state unavailable)" : "Skipped (app not running)",
                    skipCode: errorCode);
                RecordExecutionHistory(ExecutionHistoryEntry.RoutineSkipped(snapshot, source,
                    errorCode ?? "routine-target-app-not-running", errorMessage ?? "Target application is not running."));
                _overlay.Show(OverlayDeviceKind.Error, unknown ? "Application state unavailable" : "Application not running",
                    CliRoutineExecutionPolicy.GetApplicationDisplayName(routine.TargetAppPath));
                _logger.Info("AppViewModel", () => $"routine-manual-run-skipped | routineId={LogPrivacy.Id(routine.Id)} source={source} reason={errorCode}");
                return;
            }
            await ExecuteClonedRoutineForResolvedProcessAsync(routine, snapshot, processId ?? 0, showOverlay: true,
                executionSource: source, trackLifetime: false, cancellationToken: cancellationToken);
        }

        internal Task<RoutineExecutionResult> ExecuteRoutineAsync(AudioRoutine routine, bool showOverlay, int? applicationProcessId = null, string executionSource = "manual", string? correlatedOperationId = null, bool captureAudioRestoration = false, bool isTestRun = false, CancellationToken cancellationToken = default) =>
            ExecuteClonedRoutineAsync(routine.Clone(), showOverlay, applicationProcessId, executionSource, correlatedOperationId, captureAudioRestoration, isTestRun, cancellationToken);

        private async Task<RoutineExecutionResult> ExecuteClonedRoutineAsync(AudioRoutine routine, bool showOverlay, int? applicationProcessId = null, string executionSource = "manual", string? correlatedOperationId = null, bool captureAudioRestoration = false, bool isTestRun = false, CancellationToken cancellationToken = default)
        {
            bool isManual = IsManualRoutineSource(executionSource);
            if (routine.Speech == null || isManual)
                _logger.Debug("AppViewModel",
                    () => $"routine-execution-started | {BuildRoutineExecutionLogContext(routine, executionSource, showOverlay, applicationProcessId)}{BuildRoutineExecutionCorrelationLogContext(correlatedOperationId)}");
            if (routine.RouteToApplication && applicationProcessId is not > 0)
            {
                var resolution = await Task.Run(() =>
                {
                    bool found = CliRoutineExecutionPolicy.TryResolveManualRunProcessId(routine, _routineRuntime.ProcessSnapshots,
                        out int? pid, out string? code, out string? message, includeParentProcessId: true);
                    return (found, pid, code, message);
                }, cancellationToken);
                if (!resolution.found)
                {
                    if (showOverlay && isManual) _overlay.Show(OverlayDeviceKind.Error,
                        resolution.code == CliRoutineExecutionPolicy.TargetAppUnavailableCode ? "Application state unavailable" : "Application not running",
                        CliRoutineExecutionPolicy.GetApplicationDisplayName(routine.TargetAppPath));
                    RoutineExecutionResult notRunningResult = new(
                        false,
                        Output: routine.HasOutputTarget ? new(Succeeded: false, FailureDetail: resolution.message) : default,
                        Input: routine.HasInputTarget ? new(Succeeded: false, FailureDetail: resolution.message) : default,
                        AppAudio: routine.HasAppAudioTarget ? new(Succeeded: false, FailureDetail: resolution.message) : default,
                        Skipped: true,
                        SkipCode: resolution.code,
                        SkipReason: resolution.message);
                    return isTestRun ? notRunningResult : CompleteRoutineExecution(routine, executionSource, showOverlay, null, notRunningResult, correlatedOperationId);
                }
                applicationProcessId = resolution.pid;
            }
            RoutineExecutionResult finalResult = await CreateRoutineExecutionService().ExecuteAsync(
                routine, new RoutineExecutionOptions(_preserveAudioLevelsBackingField, _muteInputBackingField, _muteOutputBackingField, _deafenBackingField, AllowDeferredRouting: !isTestRun,
                    CaptureAudioRestoration: captureAudioRestoration, TrackLaunchRoutes: !isTestRun && !isManual), applicationProcessId, cancellationToken);
            try
            {
                if (finalResult.SkipCode != null)
                {
                    if (showOverlay && isManual) _overlay.Show(OverlayDeviceKind.Error, "Routine skipped", finalResult.SkipReason ?? string.Empty);
                    return isTestRun ? finalResult : CompleteRoutineExecution(routine, executionSource, showOverlay, applicationProcessId, finalResult, correlatedOperationId);
                }
                if (!isTestRun && routine.RouteToApplication && applicationProcessId is > 0 && finalResult.HasPerAppRoutingContinuation)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var pendingSound = routine.PlaySoundAfterApplying && executionSource != "cli" && finalResult.Success && finalResult.AwaitingAppCompletion
                        ? new RoutineDeferredSound(finalResult.AudioChanged) : null;
                    RegisterRoutineAppOutputLease(routine, applicationProcessId.Value, finalResult.Output.AppRouteApplied, finalResult.Input.AppRouteApplied,
                        finalResult.Success && !finalResult.AwaitingAppCompletion, _routineRuntime.ProcessSnapshots.TryCapture(applicationProcessId.Value),
                        isManual, pendingSound, finalResult.AppAudio.Applied, captureAudioRestoration, finalResult.AppAudio.AppliedProcessIds, suppressCompletionOverlay: !showOverlay,
                        appliedDevices: (finalResult.Output.AppliedRouteId, finalResult.Input.AppliedRouteId), cancellationToken: cancellationToken);
                    QueueRoutineAppOutputLeaseRefresh();
                }
                if (showOverlay)
                {
                    if (finalResult.Output.Succeeded == true && !finalResult.AwaitingAppCompletion && !string.IsNullOrWhiteSpace(finalResult.Output.DeviceName))
                        MarkSwitchOverlayShown(output: true);
                    if (finalResult.Input.Succeeded == true && !string.IsNullOrWhiteSpace(finalResult.Input.DeviceName))
                        MarkSwitchOverlayShown(output: false);
                }
                AppViewModelRoutineCompletionDecisionHelper.RoutineCompletionDecision completionDecision = AppViewModelRoutineCompletionDecisionHelper.Decide(
                    showOverlay, routine.Name, routine.OutputDeviceName, routine.InputDeviceName, finalResult,
                    _localization ?? LocalizationService.Default);

                bool showFailureFeedback = showOverlay && (isManual || (_shell.IsWindowVisible && !finalResult.IsExpectedAutomaticSkip));
                string? actionFailure = finalResult.Mute.FailureDetail ?? finalResult.Communications.FailureDetail ?? finalResult.InputMonitoring.FailureDetail ?? (finalResult.AppAudio.Succeeded == false ? finalResult.AppAudio.FailureDetail : null) ?? GetVolumeFailureDetail(finalResult);
                if (showFailureFeedback && actionFailure != null)
                {
                    _overlay.Show(OverlayDeviceKind.Error, "Routine action unavailable", actionFailure);
                }
                else if (showFailureFeedback && completionDecision.ShowFailureOverlay)
                {
                    ShowRoutineFailureOverlay(completionDecision.FailureOverlayPlan);
                }
                if (showOverlay && isManual && executionSource != "cli" && !finalResult.Success && !finalResult.Skipped
                    && (!_overlay.IsOverlayEnabled() || (actionFailure == null && !completionDecision.ShowFailureOverlay)))
                {
                    ShowManualRoutineFailure(routine.Name);
                }

                if (showOverlay && finalResult.Success && routine.HasCommunicationsTarget && !finalResult.AwaitingAppCompletion)
                {
                    _overlay.ShowRoutineSummary(routine.Name, routine.BuildTargetSummary(" | ", _localization ?? LocalizationService.Default));
                }
                else if (completionDecision.ShowSuccessOverlay)
                {
                    ShowRoutineSuccessOverlay(completionDecision.SuccessOverlayPlan);
                }
                else if (showOverlay && finalResult.Success && (routine.HasMuteTarget || routine.HasInputMonitoringTarget || routine.HasAppAudioTarget || routine.HasAppAudioRules || routine.HasVolumeTarget) && !finalResult.AwaitingAppCompletion)
                {
                    _overlay.ShowRoutineSummary(routine.Name, routine.BuildTargetSummary(" | ", _localization ?? LocalizationService.Default));
                }

                return isTestRun
                    ? finalResult
                    : CompleteRoutineExecution(
                        routine,
                        executionSource,
                        showOverlay,
                        applicationProcessId,
                        finalResult,
                        correlatedOperationId);
            }
            catch
            {
                if (finalResult.AudioRestoration is { } restoration)
                    await Task.Run(() => restoration.Complete(true), CancellationToken.None);
                throw;
            }
        }

        private static bool IsManualRoutineSource(string source) => source is "hotkey" or "tray" or "cli" or "manual";

        private static string? GetVolumeFailureDetail(RoutineExecutionResult result)
        {
            bool output = result.Volume.OutputSucceeded == false && result.Output.Succeeded != false;
            bool input = result.Volume.InputSucceeded == false && result.Input.Succeeded != false;
            return (output, input) switch
            {
                (true, true) => "Failed to apply output and input volume levels.",
                (true, false) => "Failed to apply the output volume level.",
                (false, true) => "Failed to apply the input volume level.",
                _ => null
            };
        }

        private void ShowManualRoutineFailure(string routineName)
        {
            if (_isCleaningUp || IsRuntimeShutdownRequested || IsUpdateAdmissionBlocked) return;
            RunBackgroundWork(token =>
                _dialogs.ShowAsync(AppDialogRequest.Acknowledge(new LocalizedText("Dialog_RoutineActionsFailed", routineName),
                    DialogText.Captions.Error, AppDialogKind.Error) with
                {
                    CaptionResource = new("Overlay_RoutineActionUnavailable"),
                }, token), "show-routine-failure-dialog");
        }

        private void ShowRoutineSuccessOverlay(AppViewModelRoutineOverlayHelper.RoutineSuccessOverlayPlan plan)
        {
            if (plan.ShowCombined)
            {
                _overlay.ShowRoutine(
                    plan.Header,
                    plan.OutputDeviceName,
                    plan.InputDeviceName);
                return;
            }

            _overlay.Show(
                plan.Kind,
                plan.Header,
                plan.DeviceName ?? string.Empty);
        }

        private RoutineExecutionResult CompleteRoutineExecution(AudioRoutine routine, string executionSource, bool showOverlay, int? applicationProcessId, RoutineExecutionResult result, string? correlatedOperationId = null)
        {
            // A timestamped history of automatic speech transitions can reveal conversation timing.
            if (routine.Speech != null && executionSource == "application-playback") return result;
            string executionContext = BuildRoutineExecutionLogContext(routine, executionSource, showOverlay, applicationProcessId);
            string correlationContext = BuildRoutineExecutionCorrelationLogContext(correlatedOperationId);
            string resultContext = BuildRoutineExecutionResultLogContext(result);
            string eventName = GetRoutineCompletionEventName(result);

            UpdateRoutineLastRunState(routine, result);
            RecordRoutineExecutionHistory(routine, executionSource, result, correlatedOperationId);
            if (!_isCleaningUp)
            {
                // A completed activation can outlive the saved automatic configuration.
                bool enabled;
                lock (_settingsLock)
                    enabled = _cachedSettings?.Routines.Items.Any(current =>
                        string.Equals(current.Id, routine.Id, StringComparison.OrdinalIgnoreCase) && current.Enabled && current.Triggers.Count > 0) == true;
                _shell.ReportRoutineResult(routine.Id, enabled, result.Success,
                    result.IsExpectedAutomaticSkip || (result.Success && result.AwaitingAppCompletion),
                    !IsManualRoutineSource(executionSource));
            }

            if (result.Skipped)
            {
                _logger.Debug("AppViewModel", () => $"{eventName} | {executionContext}{correlationContext} {resultContext}");
                return result;
            }

            if (!result.Success)
            {
                _logger.Warning("AppViewModel", () => $"{eventName} | {executionContext}{correlationContext} {resultContext}");
                return result;
            }

            _logger.Debug("AppViewModel", () => $"{eventName} | {executionContext}{correlationContext} {resultContext}");
            return result;
        }

        private void ShowRoutineFailureOverlay(AppViewModelRoutineOverlayHelper.RoutineFailureOverlayPlan plan)
        {
            if (plan.IsPartial)
            {
                _overlay.ShowRoutinePartial(
                    plan.Header,
                    plan.SuccessfulOutputName,
                    plan.SuccessfulInputName,
                    plan.FailedOutputName,
                    plan.FailedInputName);
                return;
            }

            _overlay.Show(plan.Kind, plan.Header, plan.DeviceName ?? string.Empty);
        }

        internal Func<bool>? IsMicrophoneHoldControlling { get; set; }

        private string? GetRoutineMuteBlockReason(bool playback, bool muted)
        {
            if (!muted && Deafen) return "Unmute is blocked while deafen is active.";
            if (!playback && IsMicrophoneHoldControlling?.Invoke() == true)
                return "Microphone mute is controlled by push-to-talk or a held microphone shortcut.";
            return null;
        }

        private bool IsNetworkTriggerStillSatisfied(AudioRoutine routine, string executionSource)
        {
            if (routine.TriggerKind != RoutineTriggerKind.Network) return true;
            IReadOnlyCollection<string>? connected = RoutineExecutionOperationsForTests?.GetConnectedNetworks?.Invoke()
                ?? RoutineReadOperations.Create(_audio, _logger, _routineRuntime.ProcessSnapshots).GetConnectedNetworks?.Invoke();
            if (connected == null) return true;
            bool matchesTarget = string.IsNullOrWhiteSpace(routine.TriggerNetworkName)
                ? connected.Count > 0
                : connected.Contains(routine.TriggerNetworkName, StringComparer.Ordinal);
            return routine.NetworkTriggerDirection switch
            {
                NetworkTriggerDirection.Connect => matchesTarget,
                NetworkTriggerDirection.Disconnect => !matchesTarget,
                NetworkTriggerDirection.Both => executionSource == "network-connect-trigger" ? matchesTarget : !matchesTarget,
                _ => true,
            };
        }

        private RoutineExecutionService CreateRoutineExecutionService()
        {
            Settings settings = CurrentSettings ?? new Settings();
            RoutineExecutionOperations operations = RoutineExecutionOperationsForTests ?? RoutineExecutionOperations.Create(_audio, GetRoutineBluetoothReconnectCoordinator,
                BluetoothReconnectOptions.FromSettings(settings), _logger, processSnapshots: _routineRuntime.ProcessSnapshots, muteGuard: GetRoutineMuteBlockReason,
                getMonitorOutput: () =>
                {
                    var listen = (CurrentSettings ?? settings).Hotkeys.Listen;
                    return (listen.MonitorOutputDeviceId, listen.MonitorOutputDeviceName, listen.MonitorOutputDeviceStableId);
                }, roleRestored: _routineRuntime.OnRoleRestored);
            if (ApplyRoutineAbsoluteVolumeOverrideForTests is { } applyVolume)
                operations = operations with
                {
                    ApplyVolume = request => new(applyVolume(request.Playback, request.DeviceId, request.Percent, request.OperationId)),
                    OwnsVolumeRestoration = false,
                };
            return new RoutineExecutionService(_routineRuntime.TrackDefaultWrites(operations), _logger);
        }

        private BluetoothReconnectCoordinator GetRoutineBluetoothReconnectCoordinator()
        {
            _routineBluetoothReconnectCoordinator ??= _routineBluetoothReconnectCoordinatorFactory?.Invoke()
                ?? new BluetoothReconnectCoordinator(new BluetoothReconnectService(), _logger);
            return _routineBluetoothReconnectCoordinator;
        }

        internal static string BuildRoutineExecutionLogContext(AudioRoutine routine, string executionSource, bool showOverlay, int? applicationProcessId)
        {
            ArgumentNullException.ThrowIfNull(routine);

            string routineId = string.IsNullOrWhiteSpace(routine.Id) ? "unknown" : routine.Id;
            string applicationProcessValue = FormatRoutineLogProcessId(applicationProcessId);
            return $"routineId={FormatRoutineLogIdentifier(routineId)} routineName={FormatRoutineLogLabel(routine.Name)} source={NormalizeRoutineLogValue(executionSource)} triggerKind={routine.TriggerKind} triggerDelaySeconds={routine.TriggerDelaySeconds} showOverlay={showOverlay} applicationProcessId={applicationProcessValue} hasOutputTarget={routine.HasOutputTarget} hasInputTarget={routine.HasInputTarget} hasOutputVolumeTarget={routine.HasOutputVolumeTarget} hasInputVolumeTarget={routine.HasInputVolumeTarget} hasInputMonitoringTarget={routine.HasInputMonitoringTarget} hasAppAudioTarget={routine.HasAppAudioTarget} appAudioRulesConfigured={routine.AppAudioRules is { Count: > 0 }} routeToApplication={routine.RouteToApplication}";
        }

        internal static string BuildRoutineExecutionResultLogContext(RoutineExecutionResult result)
        {
            string elapsedMs = result.ElapsedMs.HasValue ? result.ElapsedMs.Value.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) : "none";
            return $"success={result.Success} skipped={result.Skipped} skipCode={NormalizeRoutineLogValue(result.SkipCode)} awaitingAppCompletion={result.AwaitingAppCompletion} appOutputApplied={result.Output.AppRouteApplied} appInputApplied={result.Input.AppRouteApplied} outputSucceeded={FormatRoutineLogBool(result.Output.Succeeded)} inputSucceeded={FormatRoutineLogBool(result.Input.Succeeded)} outputVolumeSucceeded={FormatRoutineLogBool(result.Volume.OutputSucceeded)} inputVolumeSucceeded={FormatRoutineLogBool(result.Volume.InputSucceeded)} outputReconnectAttempted={result.Output.ReconnectAttempted} outputReconnectSucceeded={result.Output.ReconnectSucceeded} inputReconnectAttempted={result.Input.ReconnectAttempted} inputReconnectSucceeded={result.Input.ReconnectSucceeded} outputDevice={FormatRoutineLogDevice(result.Output.DeviceName)} inputDevice={FormatRoutineLogDevice(result.Input.DeviceName)} outputFailureDetail={NormalizeRoutineLogValue(result.Output.FailureDetail)} inputFailureDetail={NormalizeRoutineLogValue(result.Input.FailureDetail)} outputMuteSucceeded={FormatRoutineLogBool(result.Mute.OutputSucceeded)} inputMuteSucceeded={FormatRoutineLogBool(result.Mute.InputSucceeded)} communicationsOutputSucceeded={FormatRoutineLogBool(result.Communications.OutputSucceeded)} communicationsInputSucceeded={FormatRoutineLogBool(result.Communications.InputSucceeded)} communicationsFailureDetail={NormalizeRoutineLogValue(result.Communications.FailureDetail)} muteFailureDetail={NormalizeRoutineLogValue(result.Mute.FailureDetail)} elapsedMs={elapsedMs}";
        }

        internal static string BuildRoutineExecutionCorrelationLogContext(string? correlatedOperationId)
        {
            return string.IsNullOrWhiteSpace(correlatedOperationId)
                ? string.Empty
                : $" opId={NormalizeRoutineLogValue(correlatedOperationId)}";
        }

        internal static string GetRoutineCompletionEventName(RoutineExecutionResult result)
        {
            if (result.Skipped)
            {
                return "routine-execution-skipped";
            }

            if (!result.Success)
            {
                return result.HasPartialSuccess
                    ? "routine-execution-partial-failure"
                    : "routine-execution-failed";
            }

            return result.AwaitingAppCompletion
                ? "routine-execution-awaiting-app-completion"
                : "routine-execution-completed";
        }

        internal static string CreateRoutineOperationId(string prefix)
        {
            string normalizedPrefix = NormalizeRoutineLogValue(prefix);
            return $"{normalizedPrefix}:{Guid.NewGuid():N}";
        }

        internal static string NormalizeRoutineLogValue(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return "none";
            }

            string normalized = string.Join(" ", value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return normalized.Replace('|', '/');
        }

        internal static string FormatRoutineLogIdentifier(string? value)
        {
            string normalized = NormalizeRoutineLogValue(value);
            return string.Equals(normalized, "none", StringComparison.Ordinal)
                ? normalized
                : LogPrivacy.Id(normalized);
        }

        internal static string FormatRoutineLogProcessId(int? processId)
        {
            return processId is > 0
                ? LogPrivacy.Id(processId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))
                : "none";
        }

        internal static string FormatRoutineLogLabel(string? value)
        {
            string normalized = NormalizeRoutineLogValue(value);
            return string.Equals(normalized, "none", StringComparison.Ordinal)
                ? normalized
                : LogPrivacy.Label(normalized);
        }

        internal static string FormatRoutineLogDevice(string? value)
        {
            string normalized = NormalizeRoutineLogValue(value);
            return string.Equals(normalized, "none", StringComparison.Ordinal)
                ? normalized
                : LogPrivacy.Device(normalized);
        }

        internal static string FormatRoutineLogSession(string? value)
        {
            string normalized = NormalizeRoutineLogValue(value);
            return string.Equals(normalized, "none", StringComparison.Ordinal)
                ? normalized
                : LogPrivacy.Session(normalized);
        }

        internal static string FormatRoutineLogBool(bool? value)
        {
            return value.HasValue ? value.Value.ToString() : "none";
        }
    }
}
