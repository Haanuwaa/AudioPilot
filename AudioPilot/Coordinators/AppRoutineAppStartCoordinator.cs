using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.ViewModels;

namespace AudioPilot.Coordinators
{
    internal enum RoutineAppStartMonitorAction
    {
        None,
        Start,
        Stop,
    }

    internal readonly record struct RoutineAppStartMonitorDecision(
        RoutineAppStartMonitorAction Action,
        bool ShouldMonitor);

    internal readonly record struct RoutineAppStartProcessWorkload(
        RoutineProcessSnapshot Snapshot,
        IReadOnlyList<RoutineAppStartMatch> Matches,
        bool RequiresProcessSnapshotCapture);

    internal enum RoutineAppStartMatchExecutionAction
    {
        Execute,
        SkipExistingActiveLease,
    }

    internal readonly record struct RoutineAppStartMatchExecutionPlan(
        RoutineAppStartMatch Match,
        RoutineAppStartMatchExecutionAction Action);

    internal readonly record struct RoutineAppOutputLeaseRefreshPreparation(
        int PreviousLeaseCount,
        Dictionary<string, RoutineAppOutputLease> ReconciledLeases,
        IReadOnlyList<RoutineAppOutputLease> ActiveLeases,
        IReadOnlyList<RoutineAppOutputLease> RemovedLeases);

    internal static class AppRoutineAppStartCoordinator
    {
        /// <summary>
        /// Decides whether the app-start monitor should be running based on watched routines, active leases, and
        /// stateful sessions that still depend on process lifecycle updates.
        /// </summary>
        internal static RoutineAppStartMonitorDecision ResolveMonitorDecision(
            bool monitoringEnabled,
            bool isCleaningUp,
            int watchedRoutineCount,
            int activeLeaseCount,
            bool hasActiveAppStartStatefulSessions,
            bool isRunning)
        {
            bool shouldMonitor = monitoringEnabled &&
                !isCleaningUp &&
                (watchedRoutineCount > 0 || activeLeaseCount > 0 || hasActiveAppStartStatefulSessions);

            if (!shouldMonitor)
            {
                return new RoutineAppStartMonitorDecision(
                    isRunning ? RoutineAppStartMonitorAction.Stop : RoutineAppStartMonitorAction.None,
                    ShouldMonitor: false);
            }

            return new RoutineAppStartMonitorDecision(
                !isRunning ? RoutineAppStartMonitorAction.Start : RoutineAppStartMonitorAction.None,
                ShouldMonitor: true);
        }

        /// <summary>
        /// Reconciles persisted app-output leases against the current watched routines and process snapshot set while
        /// preserving the previous lease count for change diagnostics.
        /// </summary>
        internal static RoutineAppOutputLeaseRefreshPreparation PrepareLeaseRefresh(
            IReadOnlyDictionary<string, RoutineAppOutputLease> currentLeases,
            IReadOnlyList<AudioRoutine> watchedRoutines,
            IReadOnlyList<RoutineProcessSnapshot> processSnapshots,
            DateTime? nowUtc = null)
        {
            return PrepareLeaseRefresh(
                currentLeases,
                watchedRoutines,
                RoutineApplicationRouting.CreateRoutineAppStartSnapshotSet(processSnapshots),
                nowUtc);
        }

        internal static RoutineAppOutputLeaseRefreshPreparation PrepareLeaseRefresh(
            IReadOnlyDictionary<string, RoutineAppOutputLease> currentLeases,
            IReadOnlyList<AudioRoutine> watchedRoutines,
            RoutineAppStartSnapshotSet processSnapshotSet,
            DateTime? nowUtc = null)
        {
            int previousLeaseCount = currentLeases.Count;
            Dictionary<string, RoutineAppOutputLease> reconciledLeases = RoutineApplicationRouting.ReconcileRoutineAppOutputLeases(
                currentLeases,
                watchedRoutines,
                processSnapshotSet,
                nowUtc);
            List<RoutineAppOutputLease> removedLeases =
            [
                .. currentLeases
                    .Where(entry => !reconciledLeases.ContainsKey(entry.Key))
                    .Select(static entry => entry.Value.Clone())
            ];

            return new RoutineAppOutputLeaseRefreshPreparation(
                previousLeaseCount,
                reconciledLeases,
                [.. reconciledLeases.Values.Select(static lease => lease.Clone())],
                removedLeases);
        }

        /// <summary>
        /// Captures the work needed for a started-process notification only when the process still resolves to a
        /// snapshot and at least one watched routine matches it.
        /// </summary>
        /// <remarks>
        /// The returned workload also records whether the caller should capture a broader process snapshot set for
        /// lease de-duplication, which avoids that extra work when no matched routine needs it.
        /// </remarks>
        internal static Task<RoutineAppStartProcessWorkload?> PrepareStartedProcessWorkloadAsync(
            int processId,
            IReadOnlyList<AudioRoutine> watchedRoutines,
            int activeLeaseCount,
            Func<int, RoutineProcessSnapshot?> tryCaptureSnapshot,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(watchedRoutines);
            ArgumentNullException.ThrowIfNull(tryCaptureSnapshot);

            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromCanceled<RoutineAppStartProcessWorkload?>(cancellationToken);
            }

            RoutineProcessSnapshot? snapshot = tryCaptureSnapshot(processId);
            if (!snapshot.HasValue)
            {
                return Task.FromResult<RoutineAppStartProcessWorkload?>(null);
            }

            IReadOnlyList<RoutineAppStartMatch> matches = RoutineApplicationRouting.EvaluateRoutineAppStartMatchesForProcess(
                watchedRoutines,
                snapshot.Value);
            if (matches.Count == 0)
            {
                return Task.FromResult<RoutineAppStartProcessWorkload?>(null);
            }

            return Task.FromResult<RoutineAppStartProcessWorkload?>(new RoutineAppStartProcessWorkload(
                snapshot.Value,
                matches,
                RoutineApplicationRouting.ShouldCaptureProcessSnapshotsForStartedMatches(matches, activeLeaseCount)));
        }

        internal static IReadOnlyList<RoutineAppStartMatchExecutionPlan> PlanStartedMatchExecutions(
            IReadOnlyList<RoutineAppStartMatch> matches,
            RoutineProcessSnapshot processSnapshot,
            IReadOnlyList<RoutineAppOutputLease> activeLeases,
            IReadOnlyList<RoutineProcessSnapshot> processSnapshots)
        {
            return PlanStartedMatchExecutions(
                matches,
                processSnapshot,
                activeLeases,
                RoutineApplicationRouting.CreateRoutineAppStartSnapshotSet(processSnapshots));
        }

        internal static IReadOnlyList<RoutineAppStartMatchExecutionPlan> PlanStartedMatchExecutions(
            IReadOnlyList<RoutineAppStartMatch> matches,
            RoutineProcessSnapshot processSnapshot,
            IReadOnlyList<RoutineAppOutputLease> activeLeases,
            RoutineAppStartSnapshotSet processSnapshotSet)
        {
            ArgumentNullException.ThrowIfNull(matches);
            ArgumentNullException.ThrowIfNull(activeLeases);

            var plans = new List<RoutineAppStartMatchExecutionPlan>(matches.Count);
            foreach (RoutineAppStartMatch match in matches)
            {
                bool shouldSkip = RoutineApplicationRouting.ShouldSkipRoutineAppStartMatchForExistingLease(
                    match,
                    processSnapshot,
                    activeLeases,
                    processSnapshotSet);

                plans.Add(new RoutineAppStartMatchExecutionPlan(
                    match,
                    shouldSkip ? RoutineAppStartMatchExecutionAction.SkipExistingActiveLease : RoutineAppStartMatchExecutionAction.Execute));
            }

            return plans;
        }

        /// <summary>
        /// Applies outstanding per-process lease targets and emits the completion overlay only after the lease has
        /// satisfied all required output and input work.
        /// </summary>
        /// <remarks>
        /// Each lease tracks applied process ids separately for output and input so the method can retry incomplete
        /// halves without replaying already successful work on later refreshes.
        /// </remarks>
        internal static async Task ExecuteLeaseApplicationsAsync(
            IReadOnlyList<RoutineAppOutputLease> activeLeases,
            IReadOnlyList<RoutineProcessSnapshot> processSnapshots,
            IReadOnlyList<AudioSessionSnapshot> sessionSnapshots,
            Func<int, string, IReadOnlyList<RoutineProcessSnapshot>, IReadOnlyList<AudioSessionSnapshot>, IReadOnlyList<uint>> collectCandidateProcessIds,
            Func<RoutineAppOutputLease, uint, Task<bool>> tryApplyOutputAsync,
            Func<RoutineAppOutputLease, uint, Task<bool>> tryApplyInputAsync,
            Func<RoutineAppOutputLease, string?, string?, Task> showCompletionOverlayAsync,
            Action<RoutineAppOutputLease> markLeaseOverlayShown,
            Action<RoutineAppOutputLease> markLeaseCompleted,
            Logger logger,
            CancellationToken cancellationToken,
            Func<RoutineAppOutputLease, uint, Task<bool>>? tryApplyAppAudioAsync = null)
        {
            foreach (RoutineAppOutputLease lease in activeLeases)
            {
                cancellationToken.ThrowIfCancellationRequested();

                IReadOnlyList<uint> candidateProcessIds = collectCandidateProcessIds(
                    lease.RootProcessId,
                    lease.TriggerAppPath,
                    processSnapshots,
                    sessionSnapshots);

                foreach (uint processId in candidateProcessIds)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    bool outputAppliedForProcess = false;
                    bool inputAppliedForProcess = false;
                    bool appAudioAppliedForProcess = false;

                    if (!string.IsNullOrWhiteSpace(lease.OutputDeviceId) && !lease.AppliedOutputProcessIds.Contains(processId))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        outputAppliedForProcess = await tryApplyOutputAsync(lease, processId);
                        if (outputAppliedForProcess)
                        {
                            lease.AppliedOutputProcessIds.Add(processId);
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(lease.InputDeviceId) && !lease.AppliedInputProcessIds.Contains(processId))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        inputAppliedForProcess = await tryApplyInputAsync(lease, processId);
                        if (inputAppliedForProcess)
                        {
                            lease.AppliedInputProcessIds.Add(processId);
                        }
                    }

                    if (tryApplyAppAudioAsync != null && lease.HasAppAudioTarget && !lease.AppliedAppAudioProcessIds.Contains(processId))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        appAudioAppliedForProcess = await tryApplyAppAudioAsync(lease, processId);
                        if (appAudioAppliedForProcess)
                        {
                            lease.AppliedAppAudioProcessIds.Add(processId);
                        }
                    }

                    if (outputAppliedForProcess || inputAppliedForProcess || appAudioAppliedForProcess)
                    {
                        logger.Info(
                            "AppViewModel",
                            () => $"routine-application-lease-process-applied | {AppViewModel.BuildRoutineAppOutputLeaseLogContext(lease)} processId={AppViewModel.FormatRoutineLogProcessId((int)processId)} outputApplied={outputAppliedForProcess} inputApplied={inputAppliedForProcess} appAudioApplied={appAudioAppliedForProcess}");
                    }

                    if (!lease.CompletionOverlayShown && HasLeaseCompleted(lease) && (outputAppliedForProcess || inputAppliedForProcess || appAudioAppliedForProcess))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!lease.SuppressCompletionOverlay)
                        {
                            await showCompletionOverlayAsync(
                                lease,
                                outputAppliedForProcess ? lease.OutputDeviceName : null,
                                inputAppliedForProcess ? lease.InputDeviceName : null);
                        }
                        markLeaseOverlayShown(lease);
                        markLeaseCompleted(lease);
                        lease.CompletionOverlayShown = true;
                        logger.Info(
                            "AppViewModel",
                            () => $"routine-application-lease-completed | {AppViewModel.BuildRoutineAppOutputLeaseLogContext(lease)}");
                    }
                }
            }
        }

        internal static bool HasPendingLeaseApplications(RoutineAppOutputLease lease)
        {
            ArgumentNullException.ThrowIfNull(lease);

            return !HasLeaseCompleted(lease);
        }

        private static bool HasLeaseCompleted(RoutineAppOutputLease lease) =>
            RoutineApplicationRouting.HasRoutineAppOutputLeaseCompleted(lease);

        internal static bool DoesLiveLeaseMatchExpectedSnapshot(
            RoutineAppOutputLease currentLease,
            RoutineAppOutputLease expectedLease)
        {
            ArgumentNullException.ThrowIfNull(currentLease);
            ArgumentNullException.ThrowIfNull(expectedLease);

            return currentLease.Generation == expectedLease.Generation && string.Equals(currentLease.LeaseKey, expectedLease.LeaseKey, StringComparison.OrdinalIgnoreCase)
                && string.Equals(currentLease.TriggerAppPath, expectedLease.TriggerAppPath, StringComparison.OrdinalIgnoreCase)
                && string.Equals(currentLease.OutputDeviceId, expectedLease.OutputDeviceId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(currentLease.InputDeviceId, expectedLease.InputDeviceId, StringComparison.OrdinalIgnoreCase)
                && currentLease.AppVolumePercent == expectedLease.AppVolumePercent
                && currentLease.AppVolumeLowerOnly == expectedLease.AppVolumeLowerOnly
                && currentLease.AppMuteAction == expectedLease.AppMuteAction;
        }
    }
}
