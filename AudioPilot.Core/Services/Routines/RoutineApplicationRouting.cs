using AudioPilot.Models;
using RoutineAppStartProcessSnapshot = AudioPilot.Platform.RoutineProcessSnapshot;

namespace AudioPilot.Services.Routines;

internal static class RoutineApplicationRouting
{
    internal const int MaxAncestorDepth = 12;

    internal static int? FindRunningProcessId(string? triggerAppPath, IReadOnlyList<RoutineAppStartProcessSnapshot> processSnapshots)
    {
        if (RoutineTriggerPathHelper.LooksLikeExecutablePath(triggerAppPath))
        {
            string normalizedTriggerPath = RoutineTriggerPathHelper.NormalizeExecutablePath(triggerAppPath);
            List<RoutineAppStartProcessSnapshot> matches =
            [
                .. processSnapshots.Where(snapshot =>
                    snapshot.ProcessId > 0 &&
                    RoutineTriggerPathHelper.IsExecutablePathMatch(snapshot.ExecutablePath, normalizedTriggerPath)),
            ];
            return SelectPreferredRootProcessId(matches);
        }

        if (RoutineTriggerPathHelper.LooksLikePackagedAppId(triggerAppPath))
        {
            List<RoutineAppStartProcessSnapshot> matches =
            [
                .. processSnapshots.Where(snapshot =>
                    snapshot.ProcessId > 0 &&
                    RoutineTriggerPathHelper.IsPackagedAppMatch(triggerAppPath, snapshot.AppUserModelId, snapshot.ExecutablePath)),
            ];
            return SelectPreferredRootProcessId(matches);
        }

        return null;
    }

    private static readonly TimeSpan RoutineAppOutputLeaseStartupGracePeriod = TimeSpan.FromSeconds(5);
    internal static IReadOnlyList<RoutineAppStartMatch> EvaluateRoutineAppStartMatchesForProcess(
        IReadOnlyList<AudioRoutine> watchedRoutines,
        RoutineAppStartProcessSnapshot processSnapshot)
    {
        if (watchedRoutines.Count == 0)
        {
            return [];
        }

        string normalizedExecutablePath = RoutineTriggerPathHelper.NormalizeExecutablePath(processSnapshot.ExecutablePath);
        string normalizedAumid = RoutineTriggerPathHelper.NormalizePackagedAppId(processSnapshot.AppUserModelId);
        bool hasNormalizedExecutablePath = !string.IsNullOrWhiteSpace(normalizedExecutablePath);
        bool hasNormalizedAumid = !string.IsNullOrWhiteSpace(normalizedAumid);
        bool windowsAppsChecked = false;
        string? windowsAppsFamilyName = null;
        List<RoutineAppStartMatch>? matches = null;

        for (int i = 0; i < watchedRoutines.Count; i++)
        {
            AudioRoutine routine = watchedRoutines[i];
            if (!RoutineTriggerPathHelper.TryClassifyTriggerTarget(routine.TriggerAppPath, out string normalizedTarget, out bool isExecutablePath))
            {
                continue;
            }

            if (isExecutablePath)
            {
                if (!hasNormalizedExecutablePath ||
                    !RoutineTriggerPathHelper.IsNormalizedExecutableProcessMatch(normalizedExecutablePath, normalizedTarget))
                {
                    continue;
                }
            }
            else if (hasNormalizedAumid)
            {
                if (!string.Equals(normalizedTarget, normalizedAumid, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
            }
            else
            {
                if (!windowsAppsChecked)
                {
                    windowsAppsChecked = true;
                    if (hasNormalizedExecutablePath &&
                        RoutineTriggerPathHelper.TryExtractWindowsAppsPackageFamilyName(normalizedExecutablePath, out string extractedFamily))
                    {
                        windowsAppsFamilyName = extractedFamily;
                    }
                }

                if (!RoutineTriggerPathHelper.IsPackagedAppPackageFamilyMatch(normalizedTarget, windowsAppsFamilyName))
                {
                    continue;
                }
            }

            matches ??= [];
            matches.Add(new RoutineAppStartMatch(routine, processSnapshot.ProcessId));
        }

        return matches ?? (IReadOnlyList<RoutineAppStartMatch>)[];
    }

    internal static bool ShouldCaptureProcessSnapshotsForStartedMatches(
        IReadOnlyList<RoutineAppStartMatch> matches,
        int activeLeaseCount)
    {
        ArgumentNullException.ThrowIfNull(matches);

        if (activeLeaseCount <= 0)
        {
            return false;
        }

        for (int i = 0; i < matches.Count; i++)
        {
            if (matches[i].Routine.RouteToApplication)
            {
                return true;
            }
        }

        return false;
    }

    internal static bool ShouldCaptureProcessSnapshotsForStoppedProcess(
        int activeLeaseCount,
        int activeAppStartStatefulSessionCount)
    {
        return activeLeaseCount > 0 || activeAppStartStatefulSessionCount > 0;
    }

    internal static Dictionary<string, RoutineAppOutputLease> SynchronizeRoutineAppOutputLeasesWithWatchedRoutines(
        IReadOnlyDictionary<string, RoutineAppOutputLease> currentLeases,
        IReadOnlyList<AudioRoutine> watchedRoutines)
    {
        Dictionary<string, AudioRoutine> routinesById = watchedRoutines
            .Where(static routine =>
                routine.Enabled &&
                routine.RouteToApplication &&
                RoutineTriggerPathHelper.LooksLikeSupportedStartupTarget(routine.TargetAppPath) &&
                (!string.IsNullOrWhiteSpace(routine.OutputDeviceId) || !string.IsNullOrWhiteSpace(routine.InputDeviceId) || routine.HasAppAudioTarget))
            .GroupBy(static routine => string.IsNullOrWhiteSpace(routine.Id) ? "unknown" : routine.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(static group => group.Key, static group => group.Last(), StringComparer.OrdinalIgnoreCase);

        var synchronized = new Dictionary<string, RoutineAppOutputLease>(StringComparer.OrdinalIgnoreCase);
        foreach ((string leaseKey, RoutineAppOutputLease lease) in currentLeases)
        {
            if (!routinesById.TryGetValue(lease.RoutineId, out AudioRoutine? routine))
            {
                continue;
            }

            string normalizedTriggerPath = RoutineTriggerPathHelper.NormalizeTriggerTarget(routine.TargetAppPath);
            if (string.IsNullOrWhiteSpace(normalizedTriggerPath) || !string.Equals(lease.TriggerAppPath, normalizedTriggerPath, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            RoutineAppOutputLease updatedLease = lease.Clone();
            bool outputTargetChanged = !string.Equals(updatedLease.OutputDeviceId, routine.OutputDeviceId, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(updatedLease.OutputDeviceStableId, routine.OutputDeviceStableId, StringComparison.Ordinal);
            bool inputTargetChanged = !string.Equals(updatedLease.InputDeviceId, routine.InputDeviceId, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(updatedLease.InputDeviceStableId, routine.InputDeviceStableId, StringComparison.Ordinal);
            decimal? targetAppVolume = routine.HasAppVolumeTarget ? routine.AppVolumePercent : null;
            RoutineMuteAction targetAppMute = routine.HasAppMuteTarget ? routine.AppMuteAction : RoutineMuteAction.Unchanged;
            bool appAudioTargetChanged = updatedLease.AppVolumePercent != targetAppVolume
                || updatedLease.AppVolumeLowerOnly != routine.AppVolumeLowerOnly || updatedLease.AppMuteAction != targetAppMute;
            if (outputTargetChanged || inputTargetChanged || appAudioTargetChanged || (!lease.IsManual && !routine.PlaySoundAfterApplying))
            {
                updatedLease.PendingSound?.Cancel();
                updatedLease.PendingSound = null;
            }
            if (outputTargetChanged || inputTargetChanged || appAudioTargetChanged || !string.Equals(updatedLease.TriggerAppPath, normalizedTriggerPath, StringComparison.OrdinalIgnoreCase))
            {
                updatedLease.Generation = Guid.NewGuid();
                updatedLease.AutomaticActivationSequence = null;
            }
            updatedLease.RoutineName = routine.Name;
            updatedLease.TriggerAppPath = normalizedTriggerPath;
            updatedLease.OutputDeviceId = routine.OutputDeviceId;
            updatedLease.OutputDeviceStableId = routine.OutputDeviceStableId;
            updatedLease.OutputDeviceName = routine.OutputDeviceName;
            updatedLease.InputDeviceId = routine.InputDeviceId;
            updatedLease.InputDeviceStableId = routine.InputDeviceStableId;
            updatedLease.InputDeviceName = routine.InputDeviceName;
            updatedLease.AppVolumePercent = targetAppVolume;
            updatedLease.AppVolumeLowerOnly = routine.AppVolumeLowerOnly;
            updatedLease.AppMuteAction = targetAppMute;
            if (outputTargetChanged)
            {
                updatedLease.ClearDevices(true);
                updatedLease.OutputManuallyOverridden = false;
            }

            if (inputTargetChanged)
            {
                updatedLease.ClearDevices(false);
                updatedLease.InputManuallyOverridden = false;
            }

            if (appAudioTargetChanged)
            {
                updatedLease.AppliedAppAudioProcessIds.Clear();
                updatedLease.AppAudioManuallyOverridden = false;
                updatedLease.RestorableAppAudioSnapshots.Clear();
            }

            if (outputTargetChanged || inputTargetChanged || appAudioTargetChanged)
            {
                updatedLease.CompletionOverlayShown = false;
            }

            synchronized[leaseKey] = updatedLease;
        }

        return synchronized;
    }

    internal static Dictionary<string, RoutineAppOutputLease> ReconcileRoutineAppOutputLeases(
        IReadOnlyDictionary<string, RoutineAppOutputLease> currentLeases,
        IReadOnlyList<AudioRoutine> watchedRoutines,
        IReadOnlyList<RoutineAppStartProcessSnapshot> processSnapshots,
        DateTime? nowUtc = null)
    {
        return ReconcileRoutineAppOutputLeases(
            currentLeases,
            watchedRoutines,
            CreateRoutineAppStartSnapshotSet(processSnapshots),
            nowUtc);
    }

    internal static Dictionary<string, RoutineAppOutputLease> ReconcileRoutineAppOutputLeases(
        IReadOnlyDictionary<string, RoutineAppOutputLease> currentLeases,
        IReadOnlyList<AudioRoutine> watchedRoutines,
        RoutineAppStartSnapshotSet processSnapshotSet,
        DateTime? nowUtc = null)
    {
        Dictionary<string, RoutineAppOutputLease> synchronized = SynchronizeRoutineAppOutputLeasesWithWatchedRoutines(currentLeases, watchedRoutines);
        var reconciled = new Dictionary<string, RoutineAppOutputLease>(StringComparer.OrdinalIgnoreCase);
        DateTime comparisonUtc = nowUtc ?? DateTime.UtcNow;

        foreach ((string leaseKey, RoutineAppOutputLease lease) in synchronized)
        {
            if (processSnapshotSet.SnapshotsByPid.TryGetValue(lease.RootProcessId, out RoutineAppStartProcessSnapshot current))
            {
                if (lease.ProcessIdentity is RoutineAppStartProcessSnapshot identity &&
                    IsKnownDifferentProcess(identity, current)) continue;
                if (current.IdentityUnavailable)
                {
                    reconciled[leaseKey] = lease;
                    continue;
                }

                if (!IsRoutineAppDirectMatch(lease.TriggerAppPath, current))
                {
                    continue;
                }
            }

            if (IsRoutineAppOutputLeaseAlive(lease.RootProcessId, lease.TriggerAppPath, processSnapshotSet) ||
                ShouldRetainPendingRoutineAppOutputLeaseDuringStartupGrace(lease, comparisonUtc))
            {
                reconciled[leaseKey] = lease;
            }
        }

        return reconciled;
    }

    internal static bool ShouldRetainPendingRoutineAppOutputLeaseDuringStartupGrace(RoutineAppOutputLease lease, DateTime nowUtc)
    {
        return !HasRoutineAppOutputLeaseCompleted(lease) &&
            nowUtc - lease.CreatedUtc <= RoutineAppOutputLeaseStartupGracePeriod;
    }

    internal static bool IsRoutineAppOutputLeaseAlive(
        int rootProcessId,
        string triggerAppPath,
        IReadOnlyList<RoutineAppStartProcessSnapshot> processSnapshots)
    {
        return IsRoutineAppOutputLeaseAlive(
            rootProcessId,
            triggerAppPath,
            CreateRoutineAppStartSnapshotSet(processSnapshots));
    }

    internal static bool IsRoutineAppOutputLeaseAlive(
        int rootProcessId,
        string triggerAppPath,
        RoutineAppStartSnapshotSet processSnapshotSet)
    {
        string normalizedTriggerPath = RoutineTriggerPathHelper.NormalizeTriggerTarget(triggerAppPath);
        if (rootProcessId <= 0 || !RoutineTriggerPathHelper.LooksLikeSupportedStartupTarget(normalizedTriggerPath))
        {
            return false;
        }

        bool rootProcessAlive = DoesRoutineAppLeaseRootMatchTriggerTarget(
            rootProcessId,
            normalizedTriggerPath,
            processSnapshotSet.SnapshotsByPid);
        bool rootProcessExited = !rootProcessAlive && !processSnapshotSet.SnapshotsByPid.ContainsKey(rootProcessId);

        return processSnapshotSet.Snapshots.Any(snapshot =>
            IsRoutineAppOutputCandidateProcess(
                snapshot.ProcessId,
                rootProcessId,
                processSnapshotSet.SnapshotsByPid,
                rootProcessAlive)
            || (rootProcessExited && !snapshot.IdentityUnavailable
                && IsRoutineAppDirectMatch(normalizedTriggerPath, snapshot)
                && IsDescendantProcess(snapshot.ProcessId, rootProcessId, processSnapshotSet.SnapshotsByPid)));
    }

    internal static IReadOnlyList<uint> CollectRoutineAppOutputCandidateProcessIds(
        int rootProcessId,
        string triggerAppPath,
        IReadOnlyList<RoutineAppStartProcessSnapshot> processSnapshots,
        IReadOnlyList<AudioSessionSnapshot> sessionSnapshots)
    {
        return CollectRoutineAppOutputCandidateProcessIds(
            rootProcessId,
            triggerAppPath,
            CreateRoutineAppStartSnapshotSet(processSnapshots),
            sessionSnapshots);
    }

    internal static IReadOnlyList<uint> CollectRoutineAppOutputCandidateProcessIds(
        int rootProcessId,
        string triggerAppPath,
        RoutineAppStartSnapshotSet processSnapshotSet,
        IReadOnlyList<AudioSessionSnapshot> sessionSnapshots)
    {
        string normalizedTriggerPath = RoutineTriggerPathHelper.NormalizeTriggerTarget(triggerAppPath);
        if (rootProcessId <= 0 || !RoutineTriggerPathHelper.LooksLikeSupportedStartupTarget(normalizedTriggerPath))
        {
            return [];
        }

        bool rootProcessAlive = DoesRoutineAppLeaseRootMatchTriggerTarget(
            rootProcessId,
            normalizedTriggerPath,
            processSnapshotSet.SnapshotsByPid);
        bool rootProcessExited = !rootProcessAlive && !processSnapshotSet.SnapshotsByPid.ContainsKey(rootProcessId);
        var candidateProcessIds = new HashSet<uint>();
        if (rootProcessAlive)
        {
            candidateProcessIds.Add((uint)rootProcessId);
        }

        foreach (RoutineAppStartProcessSnapshot snapshot in processSnapshotSet.Snapshots)
        {
            if (IsRoutineAppOutputCandidateProcess(snapshot.ProcessId, rootProcessId, processSnapshotSet.SnapshotsByPid, rootProcessAlive)
                || (rootProcessExited && !snapshot.IdentityUnavailable
                    && IsRoutineAppDirectMatch(normalizedTriggerPath, snapshot)
                    && IsDescendantProcess(snapshot.ProcessId, rootProcessId, processSnapshotSet.SnapshotsByPid)))
            {
                candidateProcessIds.Add((uint)snapshot.ProcessId);
            }
        }

        foreach (AudioSessionSnapshot sessionSnapshot in sessionSnapshots)
        {
            if (!sessionSnapshot.ProcessId.HasValue || sessionSnapshot.ProcessId.Value == 0 || sessionSnapshot.ProcessId.Value > int.MaxValue)
            {
                continue;
            }

            int sessionProcessId = (int)sessionSnapshot.ProcessId.Value;
            if (IsRoutineAppOutputCandidateProcess(
                sessionProcessId,
                rootProcessId,
                processSnapshotSet.SnapshotsByPid,
                rootProcessAlive))
            {
                candidateProcessIds.Add((uint)sessionProcessId);
            }
        }

        return [.. candidateProcessIds.OrderBy(static processId => processId)];
    }

    internal static RoutineAppStartSnapshotSet CreateRoutineAppStartSnapshotSet(
        IReadOnlyList<RoutineAppStartProcessSnapshot> processSnapshots)
    {
        ArgumentNullException.ThrowIfNull(processSnapshots);

        var snapshotsByPid = new Dictionary<int, RoutineAppStartProcessSnapshot>();
        foreach (RoutineAppStartProcessSnapshot snapshot in processSnapshots)
        {
            if (snapshot.ProcessId > 0)
            {
                snapshotsByPid[snapshot.ProcessId] = snapshot;
            }
        }

        return new RoutineAppStartSnapshotSet(processSnapshots, snapshotsByPid);
    }

    internal static int? FindRunningRoutineTriggerProcessId(
        AudioRoutine routine,
        IReadOnlyList<RoutineAppStartProcessSnapshot> processSnapshots)
    {
        if (routine == null || !routine.HasApplicationTrigger)
        {
            return null;
        }

        if (RoutineTriggerPathHelper.LooksLikeExecutablePath(routine.TriggerAppPath))
        {
            string normalizedTriggerPath = RoutineTriggerPathHelper.NormalizeExecutablePath(routine.TriggerAppPath);
            if (string.IsNullOrWhiteSpace(normalizedTriggerPath))
            {
                return null;
            }

            List<RoutineAppStartProcessSnapshot> matches =
            [
                .. processSnapshots.Where(snapshot =>
                    snapshot.ProcessId > 0 &&
                    RoutineTriggerPathHelper.IsExecutableProcessMatch(
                        snapshot.ExecutablePath,
                        normalizedTriggerPath,
                        Path.GetFileNameWithoutExtension(snapshot.ExecutablePath)))
            ];
            return SelectPreferredRootProcessId(matches);
        }

        if (RoutineTriggerPathHelper.LooksLikePackagedAppId(routine.TriggerAppPath))
        {
            List<RoutineAppStartProcessSnapshot> matches =
            [
                .. processSnapshots.Where(snapshot =>
                    snapshot.ProcessId > 0 &&
                    RoutineTriggerPathHelper.IsPackagedAppMatch(routine.TriggerAppPath, snapshot.AppUserModelId, snapshot.ExecutablePath))
            ];
            return SelectPreferredRootProcessId(matches);
        }

        return null;
    }

    internal static int? SelectPreferredRootProcessId(List<RoutineAppStartProcessSnapshot> matches)
    {
        if (matches.Count == 0)
        {
            return null;
        }

        if (matches.Count == 1)
        {
            return matches[0].ProcessId;
        }

        HashSet<int> matchedPids = [.. matches.Select(static snapshot => snapshot.ProcessId)];
        return matches
            .OrderBy(snapshot => snapshot.ParentProcessId is int parent && matchedPids.Contains(parent) ? 1 : 0)
            .ThenBy(static snapshot => snapshot.StartTimeUtcTicks ?? long.MaxValue)
            .ThenBy(static snapshot => snapshot.ProcessId)
            .Select(static snapshot => (int?)snapshot.ProcessId)
            .FirstOrDefault();
    }

    internal static IReadOnlyList<int> FindRunningProcessIdsForTriggerTarget(
        string triggerTarget,
        IReadOnlyList<RoutineAppStartProcessSnapshot> processSnapshots)
    {
        string normalizedTriggerTarget = RoutineTriggerPathHelper.NormalizeTriggerTarget(triggerTarget);
        if (!RoutineTriggerPathHelper.LooksLikeSupportedStartupTarget(normalizedTriggerTarget))
        {
            return [];
        }

        return
        [
            .. processSnapshots
                .Where(snapshot => snapshot.ProcessId > 0 && IsRoutineAppDirectMatch(normalizedTriggerTarget, snapshot))
                .OrderBy(static snapshot => snapshot.ProcessId)
                .Select(static snapshot => snapshot.ProcessId)
        ];
    }

    internal static bool IsRoutineAppOutputCandidateProcess(
        int processId,
        int rootProcessId,
        Dictionary<int, RoutineAppStartProcessSnapshot> snapshotsByPid,
        bool rootProcessAlive)
    {
        if (processId <= 0)
        {
            return false;
        }

        if (processId == rootProcessId)
        {
            return rootProcessAlive;
        }

        if (!rootProcessAlive || (snapshotsByPid.TryGetValue(processId, out var candidate) && candidate.IdentityUnavailable))
        {
            return false;
        }

        return IsDescendantProcess(processId, rootProcessId, snapshotsByPid);
    }

    internal static bool DoesRoutineAppLeaseRootMatchTriggerTarget(
        int rootProcessId,
        string triggerAppPath,
        Dictionary<int, RoutineAppStartProcessSnapshot> snapshotsByPid)
    {
        if (rootProcessId <= 0 || !snapshotsByPid.TryGetValue(rootProcessId, out RoutineAppStartProcessSnapshot rootSnapshot))
        {
            return false;
        }

        return IsRoutineAppDirectMatch(triggerAppPath, rootSnapshot);
    }

    internal static bool? GetApplicationPresence(string target, IReadOnlyList<RoutineAppStartProcessSnapshot> snapshots)
    {
        bool classified = RoutineTriggerPathHelper.TryClassifyTriggerTarget(target, out string normalizedTarget, out bool isExecutablePath);
        ReadOnlySpan<char> expectedProcessName = isExecutablePath
            ? Path.GetFileNameWithoutExtension(normalizedTarget.AsSpan())
            : [];

        bool hasAmbiguousUnavailable = false;
        for (int i = 0; i < snapshots.Count; i++)
        {
            RoutineAppStartProcessSnapshot snapshot = snapshots[i];
            if (snapshot.IdentityUnavailable)
            {
                if (!hasAmbiguousUnavailable &&
                    (!isExecutablePath || string.IsNullOrEmpty(snapshot.ProcessName) ||
                     expectedProcessName.Equals(snapshot.ProcessName.AsSpan(), StringComparison.OrdinalIgnoreCase)))
                {
                    hasAmbiguousUnavailable = true;
                }

                continue;
            }

            if (!classified)
            {
                continue;
            }

            if (isExecutablePath)
            {
                string normalizedProcessPath = RoutineTriggerPathHelper.NormalizeExecutablePath(snapshot.ExecutablePath);
                if (RoutineTriggerPathHelper.IsNormalizedExecutableProcessMatch(normalizedProcessPath, normalizedTarget))
                {
                    return true;
                }
            }
            else if (RoutineTriggerPathHelper.IsPackagedAppMatch(normalizedTarget, snapshot.AppUserModelId, snapshot.ExecutablePath))
            {
                return true;
            }
        }

        return hasAmbiguousUnavailable ? null : false;
    }

    internal static bool IsRoutineAppDirectMatch(
        string triggerTarget,
        RoutineAppStartProcessSnapshot processSnapshot)
    {
        if (processSnapshot.IdentityUnavailable) return false;

        if (!RoutineTriggerPathHelper.TryClassifyTriggerTarget(triggerTarget, out string normalizedTarget, out bool isExecutablePath))
        {
            return false;
        }

        if (isExecutablePath)
        {
            string normalizedProcessPath = RoutineTriggerPathHelper.NormalizeExecutablePath(processSnapshot.ExecutablePath);
            return RoutineTriggerPathHelper.IsNormalizedExecutableProcessMatch(normalizedProcessPath, normalizedTarget);
        }

        return RoutineTriggerPathHelper.IsPackagedAppMatch(normalizedTarget, processSnapshot.AppUserModelId, processSnapshot.ExecutablePath);
    }

    internal static bool IsDescendantProcess(
        int processId,
        int rootProcessId,
        Dictionary<int, RoutineAppStartProcessSnapshot> snapshotsByPid) =>
        IsDescendantProcess(GetSnapshot(processId, snapshotsByPid), GetSnapshot(rootProcessId, snapshotsByPid), snapshotsByPid, null);

    internal static bool IsDescendantProcess(
        RoutineAppStartProcessSnapshot child,
        RoutineAppStartProcessSnapshot root,
        IRoutineProcessSnapshotProvider processes) =>
        IsDescendantProcess(child, root, null, processes);

    private static RoutineAppStartProcessSnapshot GetSnapshot(int pid, Dictionary<int, RoutineAppStartProcessSnapshot> snapshotsByPid) =>
        snapshotsByPid.TryGetValue(pid, out var snapshot) ? snapshot : new(pid, string.Empty);

    // Discovery can fill gaps in a process list using Windows parent IDs. Resetting a
    // route requires a verified live chain and must stop on any unreadable ancestor.
    private static bool IsDescendantProcess(
        RoutineAppStartProcessSnapshot child,
        RoutineAppStartProcessSnapshot root,
        Dictionary<int, RoutineAppStartProcessSnapshot>? snapshotsByPid,
        IRoutineProcessSnapshotProvider? processes)
    {
        Span<int> visited = stackalloc int[MaxAncestorDepth];
        for (int depth = 0; depth < visited.Length; depth++)
        {
            visited[depth] = child.ProcessId;
            int parentId = child.ParentProcessId.GetValueOrDefault();
            if (parentId <= 0 && snapshotsByPid != null) parentId = AudioDeviceHelper.GetParentPid(child.ProcessId);
            if (parentId <= 0 || visited[..(depth + 1)].Contains(parentId)) return false;
            RoutineAppStartProcessSnapshot parent;
            if (parentId == root.ProcessId) parent = root;
            else if (depth + 1 == visited.Length) return false;
            else if (snapshotsByPid != null) parent = GetSnapshot(parentId, snapshotsByPid);
            else if (processes?.TryCapture(parentId, RoutineProcessSnapshotCaptureOptions.IncludeParentProcessId)
                is { IdentityUnavailable: false } live) parent = live;
            else return false;

            if (parent.StartTimeUtcTicks > child.StartTimeUtcTicks) return false;
            if (parentId == root.ProcessId) return true;
            child = parent;
        }

        return false;
    }

    internal static bool HasRoutineAppOutputLeaseCompleted(RoutineAppOutputLease lease)
    {
        bool outputCompleted = !IsRoutineAppOutputLeaseOutputPending(lease);
        bool inputCompleted = !IsRoutineAppOutputLeaseInputPending(lease);
        bool appAudioCompleted = !IsRoutineAppOutputLeaseAppAudioPending(lease);
        return outputCompleted && inputCompleted && appAudioCompleted;
    }

    internal static void ApplyInitialLeaseProcessState(RoutineAppOutputLease lease, uint rootProcessId, bool outputApplied, bool inputApplied, bool appAudioApplied = false, IReadOnlyCollection<uint>? appliedAppAudioProcessIds = null)
    {
        if (outputApplied && !string.IsNullOrWhiteSpace(lease.OutputDeviceId))
        {
            lease.AppliedOutputProcessIds.Add(rootProcessId);
        }

        if (inputApplied && !string.IsNullOrWhiteSpace(lease.InputDeviceId))
        {
            lease.AppliedInputProcessIds.Add(rootProcessId);
        }

        if (appAudioApplied && lease.HasAppAudioTarget)
        {
            if (appliedAppAudioProcessIds is { Count: > 0 })
            {
                lease.AppliedAppAudioProcessIds.UnionWith(appliedAppAudioProcessIds);
            }
            else
            {
                lease.AppliedAppAudioProcessIds.Add(rootProcessId);
            }
        }
    }

    internal static bool ShouldSkipRoutineAppStartMatchForExistingLease(
        RoutineAppStartMatch match,
        RoutineAppStartProcessSnapshot processSnapshot,
        IReadOnlyList<RoutineAppOutputLease> activeLeases,
        IReadOnlyList<RoutineAppStartProcessSnapshot> processSnapshots)
    {
        return ShouldSkipRoutineAppStartMatchForExistingLease(
            match,
            processSnapshot,
            activeLeases,
            CreateRoutineAppStartSnapshotSet(processSnapshots));
    }

    internal static bool ShouldSkipRoutineAppStartMatchForExistingLease(
        RoutineAppStartMatch match,
        RoutineAppStartProcessSnapshot processSnapshot,
        IReadOnlyList<RoutineAppOutputLease> activeLeases,
        RoutineAppStartSnapshotSet processSnapshotSet)
    {
        if (!match.Routine.RouteToApplication || processSnapshot.ProcessId <= 0)
        {
            return false;
        }

        if (activeLeases.Count == 0)
        {
            return false;
        }

        foreach (RoutineAppOutputLease lease in activeLeases)
        {
            if (!string.Equals(lease.RoutineId, match.Routine.Id, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (lease.ProcessIdentity is RoutineAppStartProcessSnapshot identity &&
                processSnapshotSet.SnapshotsByPid.TryGetValue(lease.RootProcessId, out RoutineAppStartProcessSnapshot current) &&
                !IsSameProcess(identity, current)) continue;
            bool rootProcessAlive = DoesRoutineAppLeaseRootMatchTriggerTarget(
                lease.RootProcessId,
                RoutineTriggerPathHelper.NormalizeTriggerTarget(lease.TriggerAppPath),
                processSnapshotSet.SnapshotsByPid);
            if (IsRoutineAppOutputCandidateProcess(
                processSnapshot.ProcessId,
                lease.RootProcessId,
                processSnapshotSet.SnapshotsByPid,
                rootProcessAlive))
            {
                return true;
            }
        }

        return false;
    }

    internal static string CreateRoutineAppOutputLeaseKey(string routineId, int rootProcessId)
    {
        string normalizedRoutineId = NormalizeRoutineAppStartRoutineId(routineId);
        return $"{normalizedRoutineId}:{rootProcessId}";
    }

    internal static string NormalizeRoutineAppStartRoutineId(string? routineId)
    {
        return string.IsNullOrWhiteSpace(routineId) ? "unknown" : routineId;
    }

    internal static bool IsRoutineAppOutputLeaseOutputPending(RoutineAppOutputLease lease)
    {
        return !lease.OutputManuallyOverridden && !string.IsNullOrWhiteSpace(lease.OutputDeviceId) && lease.AppliedOutputProcessIds.Count == 0;
    }

    internal static bool IsRoutineAppOutputLeaseInputPending(RoutineAppOutputLease lease)
    {
        return !lease.InputManuallyOverridden && !string.IsNullOrWhiteSpace(lease.InputDeviceId) && lease.AppliedInputProcessIds.Count == 0;
    }

    internal static bool IsRoutineAppOutputLeaseAppAudioPending(RoutineAppOutputLease lease)
    {
        return !lease.AppAudioManuallyOverridden && lease.HasAppAudioTarget && lease.AppliedAppAudioProcessIds.Count == 0;
    }

    internal static bool IsSameProcess(RoutineAppStartProcessSnapshot expected, RoutineAppStartProcessSnapshot current)
    {
        return expected.ProcessId == current.ProcessId &&
            string.Equals(expected.ExecutablePath, current.ExecutablePath, StringComparison.OrdinalIgnoreCase) &&
            (!expected.StartTimeUtcTicks.HasValue || !current.StartTimeUtcTicks.HasValue || expected.StartTimeUtcTicks == current.StartTimeUtcTicks);
    }

    internal static bool IsKnownDifferentProcess(RoutineAppStartProcessSnapshot expected, RoutineAppStartProcessSnapshot current) =>
        current.IdentityUnavailable
            ? expected.StartTimeUtcTicks is long expectedStart && current.StartTimeUtcTicks is long currentStart && expectedStart != currentStart
            : !IsSameProcess(expected, current);
}
