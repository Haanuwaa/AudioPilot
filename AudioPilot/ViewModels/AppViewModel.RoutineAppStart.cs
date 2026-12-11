using AudioPilot.Constants;
using AudioPilot.Coordinators;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using static AudioPilot.Services.Routines.RoutineApplicationRouting;
using RoutineAppStartProcessSnapshot = AudioPilot.Platform.RoutineProcessSnapshot;

namespace AudioPilot.ViewModels
{
    public partial class AppViewModel
    {
        internal void EnableRoutineAppStartMonitoring()
        {
            _routineRuntime.EnableMonitoring();
            if (Services.Updates.AppUpdateLifecycleSession.Current?.Restart == true) _routineRuntime.UpdateAutomaticTriggers();
            RefreshRoutineRuntimeTriggers();
        }

        private void RefreshRoutineRuntimeTriggers()
        {
            _shell.RetainRoutineFailures(GetPersistedRoutineSnapshot().Where(static routine => routine.Enabled && routine.Triggers.Count > 0).Select(static routine => routine.Id));
            IReadOnlyList<RoutineLifetimeService.Deactivation> invalidSessions = _routineRuntime.ApplyConfiguration();

            UpdateRoutineAppStartMonitorState();
            UpdateSteamBigPictureMonitorState();
            QueueRoutineExitBaselineRefresh();

            if (invalidSessions.Count == 0)
            {
                return;
            }

            _routineRuntime.QueueWork(async cancellationToken =>
            {
                foreach (RoutineLifetimeService.Deactivation deactivation in invalidSessions)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await DeactivateRoutineStatefulSessionAsync(deactivation);
                }
            }, nameof(RefreshRoutineRuntimeTriggers));
        }

        private void UpdateRoutineAppStartMonitorState()
        {
            _routineRuntime.UpdateRoutingSessionMonitoring();
            _routineRuntime.UpdateProcessMonitoring();
        }

        private void OnRoutineAppProcessStarted(int processId)
        {
            if (_isCleaningUp || processId <= 0 || _routineRuntime.AutomaticPaused)
            {
                return;
            }

            RequestSteamBigPictureFallbackRevalidation();

            IReadOnlyList<AudioRoutine> watchedRoutines;
            RoutineProcessSnapshotCaptureOptions startedSnapshotCaptureOptions;
            int activeLeaseCount;
            lock (_routineRuntime.Sync)
            {
                watchedRoutines = _routineRuntime.AppLaunchRoutines;
                startedSnapshotCaptureOptions = _routineRuntime.StartedSnapshotCaptureOptions;
                activeLeaseCount = _routineRuntime.Lifetime.LeaseCount;
            }

            if (!_routineRuntime.MonitoringEnabled || (watchedRoutines.Count == 0 && !_routineRuntime.ApplicationExits.HasTriggers))
            {
                return;
            }

            long automationGeneration = _routineRuntime.AutomationGeneration;
            var exitStart = _routineRuntime.ApplicationExits.BeginStart(processId);
            _routineRuntime.QueueWork(async cancellationToken =>
            {
                RoutineAppStartProcessSnapshot? exitSnapshot = null;
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (_routineRuntime.AutomaticPaused || automationGeneration != _routineRuntime.AutomationGeneration) return;
                    if (exitStart != null) exitSnapshot = TryCaptureProcessSnapshot(processId, startedSnapshotCaptureOptions);
                }
                finally { _routineRuntime.ApplicationExits.CompleteStart(exitStart, exitSnapshot); }
                if (watchedRoutines.Count == 0) return;
                RoutineAppStartProcessWorkload? workload = await AppRoutineAppStartCoordinator.PrepareStartedProcessWorkloadAsync(
                    processId,
                    watchedRoutines,
                    activeLeaseCount,
                    startedProcessId => exitStart != null ? exitSnapshot : TryCaptureProcessSnapshot(startedProcessId, startedSnapshotCaptureOptions),
                    cancellationToken);
                if (!workload.HasValue)
                {
                    return;
                }

                string opId = CreateRoutineAppStartOperationId("application-trigger-routine");
                _logger.Info(
                    "AppViewModel",
                    () => $"{AppConstants.Audio.LogEvents.ViewModel.App.RoutineApplicationTriggerBatch} | phase=start opId={NormalizeRoutineLogValue(opId)} processId={FormatRoutineLogProcessId(processId)} matchCount={workload.Value.Matches.Count} requiresProcessSnapshotCapture={workload.Value.RequiresProcessSnapshotCapture} activeLeaseCount={activeLeaseCount}");

                List<RoutineAppStartProcessSnapshot> processSnapshots = [];
                RoutineAppStartSnapshotSet? processSnapshotSet = null;
                IReadOnlyList<RoutineAppOutputLease> activeLeases = [];
                if (workload.Value.RequiresProcessSnapshotCapture)
                {
                    processSnapshots = await Task.Run(
                        () => CaptureProcessSnapshots(RoutineProcessSnapshotCaptureOptions.Full),
                        cancellationToken);
                    processSnapshotSet = CreateRoutineAppStartSnapshotSet(processSnapshots);
                    lock (_routineRuntime.Sync)
                    {
                        activeLeases = _routineRuntime.Lifetime.GetLeases();
                    }
                }

                IReadOnlyList<RoutineAppStartMatchExecutionPlan> executionPlans = processSnapshotSet.HasValue
                    ? AppRoutineAppStartCoordinator.PlanStartedMatchExecutions(
                        workload.Value.Matches,
                        workload.Value.Snapshot,
                        activeLeases,
                        processSnapshotSet.Value)
                    : AppRoutineAppStartCoordinator.PlanStartedMatchExecutions(
                        workload.Value.Matches,
                        workload.Value.Snapshot,
                        activeLeases,
                        processSnapshots);

                int executedCount = 0;
                int skippedExistingLeaseCount = 0;
                int skippedClaimCount = 0;

                foreach (RoutineAppStartMatchExecutionPlan executionPlan in executionPlans)
                {
                    if (_routineRuntime.AutomaticPaused || automationGeneration != _routineRuntime.AutomationGeneration) return;
                    if (executionPlan.Action == RoutineAppStartMatchExecutionAction.SkipExistingActiveLease &&
                        !_routineRuntime.Lifetime.Sessions.Any(session => string.Equals(session.RoutineId, executionPlan.Match.Routine.Id, StringComparison.OrdinalIgnoreCase)))
                    {
                        skippedExistingLeaseCount++;
                        LogRoutineAppStartMatchSkipped(executionPlan.Match, "existing-active-lease", opId);
                        continue;
                    }

                    RoutineAppStartMatch match = executionPlan.Match;
                    if (!_routineRuntime.Lifetime.TryClaim(match.Routine, workload.Value.Snapshot, out RoutineLifetimeService.ActivationClaim? claim, out string claimFailureReason))
                    {
                        skippedClaimCount++;
                        LogRoutineAppStartMatchSkipped(match, claimFailureReason, opId);
                        continue;
                    }

                    executedCount++;
                    if (match.Routine.TriggerDelaySeconds > 0)
                    {
                        RoutineLifetimeService.ActivationClaim delayedClaim = claim!;
                        if (!_routineRuntime.QueueWork(async delayedToken =>
                        {
                            try
                            {
                                await ExecuteRoutineFromAppStartAsync(match, delayedToken, opId);
                            }
                            finally
                            {
                                _routineRuntime.Lifetime.ReleaseClaim(delayedClaim);
                            }
                        }, nameof(OnRoutineAppProcessStarted), onDiscarded: () => _routineRuntime.Lifetime.ReleaseClaim(delayedClaim)))
                        {
                            _routineRuntime.Lifetime.ReleaseClaim(delayedClaim);
                        }
                        continue;
                    }

                    try
                    {
                        await ExecuteRoutineFromAppStartAsync(match, cancellationToken, opId);
                    }
                    finally
                    {
                        _routineRuntime.Lifetime.ReleaseClaim(claim!);
                    }
                }

                _logger.Info(
                    "AppViewModel",
                    () => $"{AppConstants.Audio.LogEvents.ViewModel.App.RoutineApplicationTriggerBatch} | phase=completed opId={NormalizeRoutineLogValue(opId)} processId={FormatRoutineLogProcessId(processId)} matchCount={workload.Value.Matches.Count} executedCount={executedCount} skippedExistingLeaseCount={skippedExistingLeaseCount} skippedClaimCount={skippedClaimCount} processSnapshotCount={processSnapshots.Count}");
            }, nameof(OnRoutineAppProcessStarted), onDiscarded: () => _routineRuntime.ApplicationExits.CompleteStart(exitStart, null));
        }

        private void LogRoutineAppStartMatchSkipped(RoutineAppStartMatch match, string reason, string? correlatedOperationId = null)
        {
            _logger.Info(
                "AppViewModel",
                () => $"routine-application-trigger-match-skipped | processId={FormatRoutineLogProcessId(match.ProcessId)} reason={reason} {BuildRoutineExecutionLogContext(match.Routine, "application-launch", showOverlay: true, applicationProcessId: match.ProcessId)}{BuildRoutineExecutionCorrelationLogContext(correlatedOperationId)}");
        }

        private void OnRoutineAppProcessStopped(int processId)
        {
            if (_isCleaningUp || processId <= 0)
            {
                return;
            }

            RequestSteamBigPictureFallbackRevalidation();

            int activeLeaseCount;
            int activeAppStartStatefulSessionCount;
            lock (_routineRuntime.Sync)
            {
                activeLeaseCount = _routineRuntime.Lifetime.LeaseCount;
                activeAppStartStatefulSessionCount = _routineRuntime.Lifetime.Sessions.Count(static session => session.TriggerKind == RoutineTriggerKind.Application);
            }

            var exitContext = (Configuration: _routineRuntime.ApplicationExits.Generation, Automation: _routineRuntime.AutomationGeneration);
            bool observeExit = !_routineRuntime.AutomaticPaused && _routineRuntime.ApplicationExits.ShouldObserveStop(processId);
            if (!ShouldCaptureProcessSnapshotsForStoppedProcess(activeLeaseCount, activeAppStartStatefulSessionCount) && !observeExit)
            {
                UpdateRoutineAppStartMonitorState();
                return;
            }

            if (!observeExit
                && _routineRuntime.ProcessSnapshots is RoutineProcessSnapshotProvider
                && _routineRuntime.Lifetime.TryGetVerifiableTrackedRootsIfUnrelated(processId, out List<(int ProcessId, long StartTimeUtcTicks)> trackedRoots)
                && AreAllTrackedProcessesAlive(trackedRoots))
            {
                return;
            }

            Task exitStartCompletion = _routineRuntime.ApplicationExits.PendingStart(processId);
            Task exitBaseline = Volatile.Read(ref _routineExitBaseline);
            _routineRuntime.QueueWork(async cancellationToken =>
            {
                if (observeExit)
                {
                    await Task.WhenAll(exitStartCompletion, exitBaseline).WaitAsync(cancellationToken);
                }
                var options = activeLeaseCount > 0 || activeAppStartStatefulSessionCount > 0 ? RoutineProcessSnapshotCaptureOptions.Full
                    : GetCaptureOptionsForTriggerTargets(_routineRuntime.ApplicationRoutines.Where(static routine => routine.ApplicationTriggerMode == ApplicationTriggerMode.AppExit).Select(static routine => routine.TriggerAppPath));
                long exitObservationVersion = _routineRuntime.ApplicationExits.ObservationVersion;
                List<RoutineAppStartProcessSnapshot> processSnapshots = await Task.Run(
                    () => CaptureProcessSnapshots(options),
                    cancellationToken);
                if (options != RoutineProcessSnapshotCaptureOptions.Full)
                {
                    bool needsFullSnapshots;
                    lock (_routineRuntime.Sync)
                    {
                        needsFullSnapshots = _routineRuntime.Lifetime.LeaseCount > 0;
                    }

                    if (needsFullSnapshots)
                    {
                        processSnapshots = await Task.Run(
                            () => CaptureProcessSnapshots(RoutineProcessSnapshotCaptureOptions.Full),
                            cancellationToken);
                    }
                }

                IReadOnlyList<RoutineAppOutputLease> removedLeases;
                lock (_routineRuntime.Sync)
                {
                    RoutineAppOutputLeaseRefreshPreparation preparation = _routineRuntime.Lifetime.PrepareLeaseRefresh(_routineRuntime.RoutingRoutines, processSnapshots);
                    removedLeases = preparation.RemovedLeases;

                }

                CompletePendingAppAudioWaitForRemovedLeases(removedLeases);
                await DeactivateEndedAppStartSessionsAsync(processSnapshots, cancellationToken);
                if (observeExit) await ExecuteRoutineExitTriggersAsync(processId, processSnapshots, exitContext, exitObservationVersion, cancellationToken);

                UpdateRoutineAppStartMonitorState();
            }, nameof(OnRoutineAppProcessStopped));
        }

        private static bool AreAllTrackedProcessesAlive(List<(int ProcessId, long StartTimeUtcTicks)> trackedRoots)
        {
            for (int i = 0; i < trackedRoots.Count; i++)
            {
                (int pid, long expectedStartTicks) = trackedRoots[i];
                if (!ProcessEnumerationHelper.TryGetRunningStartTimeUtcTicks((uint)pid, out long runningStartTicks, out _)
                    || runningStartTicks != expectedStartTicks)
                {
                    return false;
                }
            }

            return true;
        }

        private async Task ExecuteRoutineFromAppStartAsync(RoutineAppStartMatch match, CancellationToken cancellationToken, string? correlatedOperationId = null)
        {
            AudioRoutine routine = match.Routine;
            if (!routine.Enabled)
            {
                return;
            }

            if (!routine.HasExecutionTarget)
            {
                return;
            }

            cancellationToken.ThrowIfCancellationRequested();
            await ExecuteRoutineForResolvedProcessAsync(
                routine,
                match.ProcessId,
                showOverlay: true,
                executionSource: "application-launch",
                correlatedOperationId: correlatedOperationId,
                cancellationToken: cancellationToken);
        }

        private void RegisterRoutineAppOutputLease(AudioRoutine routine, int rootProcessId, bool outputApplied, bool inputApplied, bool completionOverlayShown,
            RoutineAppStartProcessSnapshot? processIdentity = null, bool isManual = false, RoutineDeferredSound? pendingSound = null,
            bool appAudioApplied = false, bool captureAppAudioRestore = false, IReadOnlyCollection<uint>? appliedAppAudioProcessIds = null, bool suppressCompletionOverlay = false, CancellationToken cancellationToken = default)
        {
            RoutineLifetimeService.LeaseRegistration? registration = _routineRuntime.Lifetime.RegisterLease(
                routine, rootProcessId, outputApplied, inputApplied, completionOverlayShown, processIdentity, isManual, pendingSound, appAudioApplied, captureAppAudioRestore, appliedAppAudioProcessIds, suppressCompletionOverlay, cancellationToken);
            if (registration is not { } result) return;
            string eventName = result.Created ? "routine-application-lease-created" : "routine-application-lease-updated";
            _logger.Info("AppViewModel", () => $"{eventName} | {BuildRoutineAppOutputLeaseLogContext(result.Lease)} outputTargetChanged={result.OutputChanged} inputTargetChanged={result.InputChanged} initialOutputApplied={outputApplied} initialInputApplied={inputApplied} initialAppAudioApplied={appAudioApplied}");
            UpdateRoutineAppStartMonitorState();
        }

        private void QueueRoutineAppOutputLeaseRefresh(AudioMixerMode? triggerMode = null)
        {
            _routineRuntime.QueueRoutingRefresh(triggerMode, ApplyRoutineAppOutputLeasesAsync);
        }

        private async Task ApplyRoutineAppOutputLeasesAsync(string operationId, int coalescedSignals, bool runOutputRules, CancellationToken cancellationToken)
        {
            bool hasLeases = _routineRuntime.Lifetime.LeaseCount > 0;
            List<RoutineStatefulSession> activeRuleSessions = runOutputRules
                ? CollectDistinctActiveAppAudioRuleSessions()
                : [];
            if (!hasLeases && activeRuleSessions.Count == 0)
            {
                return;
            }

            _logger.Info(
                "AppViewModel",
                () => $"{AppConstants.Audio.LogEvents.ViewModel.App.RoutineApplicationLeaseRefresh} | phase=start opId={NormalizeRoutineLogValue(operationId)} coalescedSignals={coalescedSignals} hasLeases={hasLeases} activeRuleActivationCount={activeRuleSessions.Count}");

            IEnumerable<string> captureTargets = [];
            if (hasLeases)
            {
                captureTargets = captureTargets.Concat(_routineRuntime.RoutingRoutines.Select(static routine => routine.TargetAppPath));
            }
            if (activeRuleSessions.Count > 0)
            {
                captureTargets = captureTargets.Concat(activeRuleSessions.SelectMany(static session => session.AppAudioRules).Select(static rule => rule.AppPath));
            }

            RoutineProcessSnapshotCaptureOptions captureOptions = GetCaptureOptionsForTriggerTargets(captureTargets)
                | RoutineProcessSnapshotCaptureOptions.IncludeParentProcessId;
            List<RoutineAppStartProcessSnapshot> processSnapshots = await Task.Run(
                () => CaptureProcessSnapshots(captureOptions),
                cancellationToken);
            RoutineAppStartSnapshotSet processSnapshotSet = CreateRoutineAppStartSnapshotSet(processSnapshots);

            IReadOnlyList<RoutineAppOutputLease> activeLeases = [];
            if (hasLeases)
            {
                IReadOnlyList<RoutineAppOutputLease> removedLeases;
                int previousLeaseCount;
                lock (_routineRuntime.Sync)
                {
                    RoutineAppOutputLeaseRefreshPreparation preparation = _routineRuntime.Lifetime.PrepareLeaseRefresh(_routineRuntime.RoutingRoutines, processSnapshots);
                    previousLeaseCount = preparation.PreviousLeaseCount;

                    activeLeases = preparation.ActiveLeases;
                    removedLeases = preparation.RemovedLeases;
                }

                _logger.Info(
                    "AppViewModel",
                    () => $"{AppConstants.Audio.LogEvents.ViewModel.App.RoutineApplicationLeaseRefresh} | phase=completed opId={NormalizeRoutineLogValue(operationId)} coalescedSignals={coalescedSignals} previousLeaseCount={previousLeaseCount} activeLeaseCount={activeLeases.Count} processSnapshotCount={processSnapshots.Count}");

                CompletePendingAppAudioWaitForRemovedLeases(removedLeases);
                UpdateRoutineAppStartMonitorState();
            }

            List<RoutineAppOutputLease> pendingLeases = [];
            for (int index = 0; index < activeLeases.Count; index++)
            {
                RoutineAppOutputLease lease = activeLeases[index];
                if (AppRoutineAppStartCoordinator.HasPendingLeaseApplications(lease))
                {
                    pendingLeases.Add(lease);
                }
            }

            Dictionary<string, long> claimedRuleSequences = activeRuleSessions.Count > 0
                ? await ApplyActiveStatefulAppAudioRulesAsync(
                    operationId,
                    activeRuleSessions,
                    processSnapshots,
                    processSnapshotSet,
                    pendingLeases,
                    cancellationToken: cancellationToken)
                : [with(StringComparer.OrdinalIgnoreCase)];

            if (activeLeases.Count == 0)
            {
                return;
            }

            if (pendingLeases.Count == 0)
            {
                _logger.Info(
                    "AppViewModel",
                    () => $"{AppConstants.Audio.LogEvents.ViewModel.App.RoutineApplicationLeaseRefresh} | phase=skipped-no-pending-work opId={NormalizeRoutineLogValue(operationId)} coalescedSignals={coalescedSignals} activeLeaseCount={activeLeases.Count}");
                return;
            }

            IReadOnlyList<AudioSessionSnapshot> sessionSnapshots = await _audio.GetAllAudioSessionSnapshotsAsync(cancellationToken: cancellationToken);

            await AppRoutineAppStartCoordinator.ExecuteLeaseApplicationsAsync(
                pendingLeases,
                processSnapshots,
                sessionSnapshots,
                (rootProcessId, triggerAppPath, _, currentSessionSnapshots) => CollectRoutineAppOutputCandidateProcessIds(
                    rootProcessId,
                    triggerAppPath,
                    processSnapshotSet,
                    currentSessionSnapshots),
                (lease, processId) => TryApplyRoutineAppOutputLeaseAsync(lease, processId, true),
                (lease, processId) => TryApplyRoutineAppOutputLeaseAsync(lease, processId, false),
                ShowRoutineAppOutputLeaseOverlayAsync,
                _routineRuntime.Lifetime.MarkLeaseOverlayShown,
                MarkRoutineAppOutputLeaseCompleted,
                _logger,
                cancellationToken,
                tryApplyAppAudioAsync: (lease, processId) => TryApplyRoutineAppAudioLeaseAsync(lease, processId, claimedRuleSequences));
        }

        private Task<bool> TryApplyRoutineAppAudioLeaseAsync(
            RoutineAppOutputLease lease,
            uint processId,
            IReadOnlyDictionary<string, long>? claimedRuleSequences = null)
        {
            return _routineRuntime.Lifetime.ApplyRoutingAsync(
                () => !lease.AppAudioManuallyOverridden && lease.HasAppAudioTarget && _routineRuntime.Lifetime.IsLeaseCurrent(lease),
                async () =>
                {
                    HashSet<string>? skipSessionKeys = null;
                    if (claimedRuleSequences is { Count: > 0 } && lease.AutomaticActivationSequence is long leaseSeq)
                    {
                        foreach ((string sessionKey, long ruleSeq) in claimedRuleSequences)
                        {
                            if (ruleSeq > leaseSeq)
                            {
                                skipSessionKeys ??= [with(StringComparer.OrdinalIgnoreCase)];
                                skipSessionKeys.Add(sessionKey);
                            }
                        }
                    }

                    string? preferredOutputDeviceId = !lease.OutputManuallyOverridden && !string.IsNullOrWhiteSpace(lease.OutputDeviceId)
                        ? lease.ResolveTarget(true, GetRoutineAvailabilityDevices(playback: true))?.Id ?? lease.OutputDeviceId
                        : null;
                    RoutineAppAudioApplicationResult result = await Task.Run(() => RoutineAppSessionAudioService.ApplyToProcessIds(
                        _audio,
                        _logger,
                        [processId],
                        lease.AppVolumePercent,
                        lease.AppMuteAction,
                        lease.CaptureAppAudioRestore,
                        CreateRoutineAppStartOperationId("routine-app-audio-lease"),
                        preferredOutputDeviceId,
                        skipSessionKeys));
                    if (result.Changed) lease.PendingSound?.RecordChange();
                    if (!result.Applied) return false;
                    _routineRuntime.Lifetime.MarkLeaseAppAudioApplied(lease, processId, result.RestorableSnapshots);
                    return true;
                });
        }

        private Task<bool> TryApplyRoutineAppOutputLeaseAsync(RoutineAppOutputLease lease, uint processId, bool output)
        {
            return _routineRuntime.Lifetime.ApplyRoutingAsync(
                () => !(output ? lease.OutputManuallyOverridden : lease.InputManuallyOverridden) && _routineRuntime.Lifetime.IsLeaseCurrent(lease), async () =>
            {
                CycleDevice? target = lease.ResolveTarget(output, GetRoutineAvailabilityDevices(output));
                if (target == null) return false;
                bool detectChange = !lease.CompletionOverlayShown && lease.PendingSound != null;
                ProcessAudioDeviceSwitchResult result = output
                    ? await _audio.SwitchApplicationOutputDeviceDetailedAsync(processId, target.Id, target.Name, CreateRoutineAppStartOperationId("routine-app-output-lease"), detectChange)
                    : await _audio.SwitchApplicationInputDeviceDetailedAsync(processId, target.Id, target.Name, CreateRoutineAppStartOperationId("routine-app-input-lease"), detectChange);
                if (result.Changed) lease.PendingSound?.RecordChange();
                if (result.Result != ProcessAudioRoutingResult.Applied) return false;
                // Configuration can retire the lease during the native call. Record its write before teardown takes the audio gate.
                _routineRuntime.Lifetime.MarkLeaseProcessApplied(lease, processId, output);
                return true;
            });
        }

        internal static string BuildRoutineAppOutputLeaseLogContext(RoutineAppOutputLease lease)
        {
            ArgumentNullException.ThrowIfNull(lease);

            return $"leaseKey={FormatRoutineLogIdentifier(lease.LeaseKey)} routineId={FormatRoutineLogIdentifier(lease.RoutineId)} routineName={FormatRoutineLogLabel(lease.RoutineName)} rootProcessId={FormatRoutineLogProcessId(lease.RootProcessId)} hasOutputTarget={!string.IsNullOrWhiteSpace(lease.OutputDeviceId)} hasInputTarget={!string.IsNullOrWhiteSpace(lease.InputDeviceId)} completionOverlayShown={lease.CompletionOverlayShown} appliedOutputProcessCount={lease.AppliedOutputProcessIds.Count} appliedInputProcessCount={lease.AppliedInputProcessIds.Count}";
        }

        private async Task ShowRoutineAppOutputLeaseOverlayAsync(RoutineAppOutputLease lease, string? appliedOutputDeviceName, string? appliedInputDeviceName)
        {
            string? outputDeviceName = AppViewModelRoutineOverlayHelper.ResolveRoutineOverlayDeviceName(
                !string.IsNullOrWhiteSpace(lease.OutputDeviceId),
                appliedOutputDeviceName,
                lease.OutputDeviceName,
                fallbackLabel: "Output device");
            string? inputDeviceName = AppViewModelRoutineOverlayHelper.ResolveRoutineOverlayDeviceName(
                !string.IsNullOrWhiteSpace(lease.InputDeviceId),
                appliedInputDeviceName,
                lease.InputDeviceName,
                fallbackLabel: "Input device");

            if (string.IsNullOrWhiteSpace(outputDeviceName) && string.IsNullOrWhiteSpace(inputDeviceName))
            {
                if (!lease.HasAppAudioTarget)
                {
                    return;
                }

                await InvokeOnDispatcherAsync(() =>
                {
                    if (!_routineRuntime.Lifetime.IsLeaseCurrent(lease)) return;
                    string appName = Cli.CliRoutineExecutionPolicy.GetApplicationDisplayName(lease.TriggerAppPath);
                    _overlay.Show(OverlayDeviceKind.Output, lease.RoutineName, appName, icon: OverlayIcon.None);
                });
                return;
            }

            await InvokeOnDispatcherAsync(() =>
            {
                if (!_routineRuntime.Lifetime.IsLeaseCurrent(lease)) return;
                if (!AppViewModelRoutineOverlayHelper.TryBuildRoutineSuccessOverlayPlan(
                        lease.RoutineName,
                        outputDeviceName,
                        inputDeviceName,
                        out AppViewModelRoutineOverlayHelper.RoutineSuccessOverlayPlan plan))
                {
                    return;
                }

                if (plan.ShowCombined)
                {
                    _overlay.ShowRoutine(plan.Header, plan.OutputDeviceName!, plan.InputDeviceName!);
                    return;
                }

                _overlay.Show(plan.Kind, plan.Header, plan.DeviceName ?? string.Empty);
            });
        }

        private static string CreateRoutineAppStartOperationId(string prefix)
        {
            return $"{prefix}:{Guid.NewGuid():N}";
        }

        private void MarkRoutineAppOutputLeaseCompleted(RoutineAppOutputLease expectedLease)
        {
            if (!_routineRuntime.Lifetime.IsLeaseCurrent(expectedLease) || string.IsNullOrWhiteSpace(expectedLease.RoutineId))
            {
                return;
            }

            if (!expectedLease.OutputManuallyOverridden && !expectedLease.InputManuallyOverridden && !expectedLease.AppAudioManuallyOverridden && expectedLease.PendingSound?.TryConsume() == true)
                QueueRoutineCue(expectedLease.RoutineId, expectedLease.IsManual, () => _routineRuntime.Lifetime.IsLeaseCurrent(expectedLease));

            RoutineRuntimeState? runtimeState = GetRoutineRuntimeStateSnapshot(NormalizeRoutineId(expectedLease.RoutineId));
            if (runtimeState?.LastRunState != RoutineLastRunState.WaitingForApp)
            {
                return;
            }

            SetRoutineLastRunState(expectedLease.RoutineId, RoutineLastRunState.Succeeded);
            if (!expectedLease.OutputManuallyOverridden && !expectedLease.InputManuallyOverridden && !expectedLease.AppAudioManuallyOverridden)
                _shell.ClearRoutineFailure(expectedLease.RoutineId);
        }

        private void CompletePendingAppAudioWaitForRemovedLeases(IReadOnlyList<RoutineAppOutputLease> removedLeases)
        {
            if (removedLeases.Count == 0)
            {
                return;
            }

            foreach (RoutineAppOutputLease lease in removedLeases)
            {
                CompletePendingAppAudioWaitForRemovedLease(lease);
            }
        }

        private void SettleManuallyOverriddenWaitingRoutines(IReadOnlyList<RoutineAppOutputLease> completedByOverride)
        {
            if (completedByOverride.Count == 0)
            {
                return;
            }

            foreach (RoutineAppOutputLease lease in completedByOverride)
            {
                if (string.IsNullOrWhiteSpace(lease.RoutineId))
                {
                    continue;
                }

                string normalizedRoutineId = NormalizeRoutineId(lease.RoutineId);
                lock (_routineRuntime.Sync)
                {
                    bool hasRemainingIncompleteLease = _routineRuntime.Lifetime.GetLeases().Any(activeLease =>
                        !HasRoutineAppOutputLeaseCompleted(activeLease) &&
                        string.Equals(NormalizeRoutineId(activeLease.RoutineId), normalizedRoutineId, StringComparison.OrdinalIgnoreCase));
                    if (hasRemainingIncompleteLease)
                    {
                        continue;
                    }
                }

                RoutineRuntimeState? runtimeState = GetRoutineRuntimeStateSnapshot(normalizedRoutineId);
                if (runtimeState?.LastRunState != RoutineLastRunState.WaitingForApp)
                {
                    continue;
                }

                SetRoutineLastRunState(
                    lease.RoutineId,
                    RoutineLastRunState.Skipped,
                    "Routing changed manually");
            }
        }

        private void CompletePendingAppAudioWaitForRemovedLease(RoutineAppOutputLease lease)
        {
            if (string.IsNullOrWhiteSpace(lease.RoutineId) || HasRoutineAppOutputLeaseCompleted(lease))
            {
                return;
            }

            string normalizedRoutineId = NormalizeRoutineId(lease.RoutineId);
            lock (_routineRuntime.Sync)
            {
                bool hasRemainingLease = _routineRuntime.Lifetime.GetLeases().Any(activeLease =>
                    !HasRoutineAppOutputLeaseCompleted(activeLease) &&
                    string.Equals(NormalizeRoutineId(activeLease.RoutineId), normalizedRoutineId, StringComparison.OrdinalIgnoreCase));
                if (hasRemainingLease)
                {
                    return;
                }

                bool hasRemainingSession = _routineRuntime.Lifetime.Sessions.Any(activeSession =>
                    activeSession.TriggerKind == RoutineTriggerKind.Application &&
                    string.Equals(NormalizeRoutineId(activeSession.RoutineId), normalizedRoutineId, StringComparison.OrdinalIgnoreCase));
                if (hasRemainingSession)
                {
                    return;
                }
            }

            RoutineRuntimeState? runtimeState = GetRoutineRuntimeStateSnapshot(normalizedRoutineId);
            if (runtimeState?.LastRunState != RoutineLastRunState.WaitingForApp)
            {
                return;
            }

            _logger.Info(
                "AppViewModel",
                () => $"routine-application-lease-removed-before-audio | {BuildRoutineAppOutputLeaseLogContext(lease)}");
            SetRoutineLastRunState(
                lease.RoutineId,
                RoutineLastRunState.Skipped,
                "App closed before audio appeared");
        }

        private List<RoutineStatefulSession> CollectDistinctActiveAppAudioRuleSessions()
        {
            List<RoutineStatefulSession> ordered =
            [
                .. _routineRuntime.Lifetime.Sessions
                    .Where(static session => session.AppAudioRules.Count > 0)
                    .OrderByDescending(static session => session.ActivationSequence),
            ];
            if (ordered.Count <= 1)
            {
                return ordered;
            }

            List<RoutineStatefulSession> distinct = [with(ordered.Count)];
            HashSet<(string RoutineId, long ActivationSequence)> seen = [];
            foreach (RoutineStatefulSession session in ordered)
            {
                if (seen.Add((session.RoutineId.ToUpperInvariant(), session.ActivationSequence)))
                {
                    distinct.Add(session);
                }
            }

            return distinct;
        }

        internal async Task<Dictionary<string, long>> ApplyActiveStatefulAppAudioRulesAsync(
            string operationId,
            IReadOnlyList<RoutineStatefulSession>? activeRuleSessions = null,
            IReadOnlyList<RoutineAppStartProcessSnapshot>? preCapturedSnapshots = null,
            RoutineAppStartSnapshotSet? preCapturedSnapshotSet = null,
            IReadOnlyList<RoutineAppOutputLease>? pendingLeases = null,
            Func<string, decimal?, RoutineMuteAction, bool, string, IReadOnlySet<string>?, RoutineAppAudioApplicationResult>? applyRuleOverride = null,
            CancellationToken cancellationToken = default)
        {
            Dictionary<string, long> claimedRuleSequences = [with(StringComparer.OrdinalIgnoreCase)];
            IReadOnlyList<RoutineStatefulSession> sessions = activeRuleSessions ?? CollectDistinctActiveAppAudioRuleSessions();
            if (sessions.Count == 0)
            {
                return claimedRuleSequences;
            }

            HashSet<string> claimedSessionKeys = [with(StringComparer.OrdinalIgnoreCase)];

            foreach (RoutineStatefulSession session in sessions)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!_routineRuntime.Lifetime.HasActiveActivation(session.RoutineId, session.ActivationSequence))
                {
                    continue;
                }

                foreach (RoutineAppAudioRule rule in session.AppAudioRules)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (HasNewerPendingAppAudioLeaseForTarget(pendingLeases, rule.AppPath, session.ActivationSequence))
                    {
                        continue;
                    }

                    string ruleOpId = $"routine-app-audio-rule-live:{Guid.NewGuid():N}";
                    try
                    {
                        await _routineRuntime.Lifetime.ApplyRoutingAsync(
                            () => _routineRuntime.Lifetime.HasActiveActivation(session.RoutineId, session.ActivationSequence),
                            async () =>
                            {
                                HashSet<string> skipSessionKeys = session.SnapshotAppliedAppAudioRuleSessionKeys();
                                if (claimedSessionKeys.Count > 0)
                                {
                                    skipSessionKeys.UnionWith(claimedSessionKeys);
                                }

                                RoutineAppAudioApplicationResult result = await Task.Run(
                                    () => applyRuleOverride != null
                                        ? applyRuleOverride(
                                            rule.AppPath,
                                            rule.VolumePercent,
                                            rule.MuteAction,
                                            session.RestorePreviousAudioOnDeactivate,
                                            ruleOpId,
                                            skipSessionKeys)
                                        : RoutineAppSessionAudioService.ApplyForAppPath(
                                            _audio,
                                            _routineRuntime.ProcessSnapshots,
                                            _logger,
                                            rule.AppPath,
                                            rule.VolumePercent,
                                            rule.MuteAction,
                                            captureRestore: session.RestorePreviousAudioOnDeactivate,
                                            operationId: ruleOpId,
                                            skipSessionKeys: skipSessionKeys,
                                            preCapturedSnapshots: preCapturedSnapshots,
                                            preCapturedSnapshotSet: preCapturedSnapshotSet),
                                    cancellationToken);

                                if (!result.Applied)
                                {
                                    result.Change?.Dispose();
                                    return false;
                                }

                                if (result.Change is { } change)
                                {
                                    bool attached = session.RestorePreviousAudioOnDeactivate
                                        && _routineRuntime.Lifetime.HasActiveActivation(session.RoutineId, session.ActivationSequence)
                                        && session.RestoreSnapshot?.AudioRestoration is { } restoration
                                        && restoration.TryAddChange(change);
                                    if (!attached)
                                    {
                                        try
                                        {
                                            await Task.Run(() =>
                                            {
                                                try { change.Restore(); }
                                                finally { change.Dispose(); }
                                            }, CancellationToken.None);
                                        }
                                        catch (Exception ex)
                                        {
                                            _logger.Warning("AppViewModel", $"routine-app-audio-rule-live-rollback-failed | opId={NormalizeRoutineLogValue(operationId)} routineId={FormatRoutineLogIdentifier(session.RoutineId)}", nameof(ApplyActiveStatefulAppAudioRulesAsync), ex);
                                        }

                                        return false;
                                    }
                                }

                                session.RecordAppliedAppAudioRuleSessionKeys(result.AppliedSessionKeys);
                                if (result.AppliedSessionKeys != null)
                                {
                                    foreach (string appliedKey in result.AppliedSessionKeys)
                                    {
                                        claimedSessionKeys.Add(appliedKey);
                                        claimedRuleSequences.TryAdd(appliedKey, session.ActivationSequence);
                                    }
                                }

                                return true;
                            },
                            cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        _logger.Warning("AppViewModel", $"routine-app-audio-rule-live-failed | opId={NormalizeRoutineLogValue(operationId)} routineId={FormatRoutineLogIdentifier(session.RoutineId)}", nameof(ApplyActiveStatefulAppAudioRulesAsync), ex);
                    }
                }

                // Preserve priority for sessions already owned by this newer routine so older routines
                // and older pending leases cannot overwrite them on subsequent refresh passes.
                foreach (string ownedKey in session.SnapshotAppliedAppAudioRuleSessionKeys())
                {
                    claimedSessionKeys.Add(ownedKey);
                    claimedRuleSequences.TryAdd(ownedKey, session.ActivationSequence);
                }
            }

            return claimedRuleSequences;
        }

        private static bool HasNewerPendingAppAudioLeaseForTarget(
            IReadOnlyList<RoutineAppOutputLease>? pendingLeases,
            string ruleAppPath,
            long ruleActivationSequence)
        {
            if (pendingLeases == null || pendingLeases.Count == 0)
            {
                return false;
            }

            string normalizedRuleTarget = Helpers.RoutineTriggerPathHelper.NormalizeTriggerTarget(ruleAppPath);
            if (string.IsNullOrWhiteSpace(normalizedRuleTarget))
            {
                return false;
            }

            for (int i = 0; i < pendingLeases.Count; i++)
            {
                RoutineAppOutputLease lease = pendingLeases[i];
                if (!lease.HasAppAudioTarget || lease.AppAudioManuallyOverridden)
                {
                    continue;
                }

                bool isNewer = lease.AutomaticActivationSequence is not long leaseSeq || leaseSeq > ruleActivationSequence;
                if (!isNewer)
                {
                    continue;
                }

                string normalizedLeaseTarget = Helpers.RoutineTriggerPathHelper.NormalizeTriggerTarget(lease.TriggerAppPath);
                if (string.Equals(normalizedLeaseTarget, normalizedRuleTarget, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private RoutineAppStartProcessSnapshot? TryCaptureProcessSnapshot(
            int processId,
            RoutineProcessSnapshotCaptureOptions options = RoutineProcessSnapshotCaptureOptions.IncludeAppUserModelId)
        {
            return _routineRuntime.ProcessSnapshots.TryCapture(processId, options);
        }

        private List<RoutineAppStartProcessSnapshot> CaptureProcessSnapshots(
            RoutineProcessSnapshotCaptureOptions options = RoutineProcessSnapshotCaptureOptions.Full)
        {
            return _routineRuntime.ProcessSnapshots.CaptureAll(options);
        }

        private static RoutineProcessSnapshotCaptureOptions GetCaptureOptionsForTriggerTargets(IEnumerable<string> triggerTargets)
        {
            foreach (string? triggerTarget in triggerTargets)
            {
                if (RoutineTriggerPathHelper.LooksLikePackagedAppId(triggerTarget))
                {
                    return RoutineProcessSnapshotCaptureOptions.IncludeAppUserModelId;
                }
            }

            return RoutineProcessSnapshotCaptureOptions.None;
        }
    }
}
