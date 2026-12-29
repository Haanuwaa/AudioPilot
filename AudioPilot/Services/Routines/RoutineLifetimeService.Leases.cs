using AudioPilot.Coordinators;
using AudioPilot.Models;
using static AudioPilot.Services.Routines.RoutineApplicationRouting;

namespace AudioPilot.Services.Routines;

internal sealed partial class RoutineLifetimeService
{
    internal readonly record struct LeaseRegistration(RoutineAppOutputLease Lease, bool Created, bool OutputChanged, bool InputChanged);

    private Dictionary<string, RoutineAppOutputLease> _leases = [with(StringComparer.OrdinalIgnoreCase)];
    private int _pendingOutput;
    private int _pendingInput;
    // Saved configuration can retire a lease before its stateful session acquires the audio gate for teardown.
    private readonly List<RoutineAppOutputLease> _retiredRoutingLeases = [];
    private readonly HashSet<RoutineAppOutputLease> _routingRestorations = [];

    internal bool HasRoutingOwnership { get { lock (_sync) return _leases.Count > 0 || _retiredRoutingLeases.Count > 0 || _routingRestorations.Count > 0 || LaunchCaptureOptions != null; } }

    internal IReadOnlyList<RoutineAppOutputLease> MarkManualRouting(uint processId, bool output, IReadOnlyList<RoutineProcessSnapshot> processes)
    {
        var byPid = processes.GroupBy(process => process.ProcessId).ToDictionary(group => group.Key, group => group.First());
        List<RoutineAppOutputLease> newlyCompleted = [];
        lock (_sync)
        {
            foreach (var session in _sessions.Values)
                if (session.AppAudioRuleTracker.LaunchRoutes is { } routes)
                    foreach (var route in routes) route.Override(output, processId, processes);
            foreach (var lease in _leases.Values.Concat(_retiredRoutingLeases).Concat(_routingRestorations))
            {
                bool affected = lease.RootProcessId == processId || lease.AppliedOutputProcessIds.Contains(processId) || lease.AppliedInputProcessIds.Contains(processId)
                    || (processId <= int.MaxValue && RoutineApplicationRouting.IsRoutineAppOutputCandidateProcess((int)processId, lease.RootProcessId, byPid, byPid.ContainsKey(lease.RootProcessId)));
                if (!affected) continue;
                bool wasComplete = RoutineApplicationRouting.HasRoutineAppOutputLeaseCompleted(lease);
                if (output) lease.OutputManuallyOverridden = true;
                else lease.InputManuallyOverridden = true;
                lease.Generation = Guid.NewGuid();
                if (!wasComplete && RoutineApplicationRouting.HasRoutineAppOutputLeaseCompleted(lease))
                    newlyCompleted.Add(lease.Clone());
            }
            RecalculateLeaseCounts();
        }
        return newlyCompleted;
    }

    internal IReadOnlyList<RoutineAppOutputLease> MarkAllRoutingManuallyOverridden()
    {
        List<RoutineAppOutputLease> newlyCompleted = [];
        lock (_sync)
        {
            foreach (var session in _sessions.Values)
                if (session.AppAudioRuleTracker.LaunchRoutes is { } routes)
                    foreach (var route in routes)
                    {
                        route.Override(true, null, []);
                        route.Override(false, null, []);
                    }
            foreach (var lease in _leases.Values.Concat(_retiredRoutingLeases).Concat(_routingRestorations))
            {
                bool wasComplete = RoutineApplicationRouting.HasRoutineAppOutputLeaseCompleted(lease);
                lease.OutputManuallyOverridden = true;
                lease.InputManuallyOverridden = true;
                lease.AppAudioManuallyOverridden = true;
                lease.Generation = Guid.NewGuid();
                if (!wasComplete && RoutineApplicationRouting.HasRoutineAppOutputLeaseCompleted(lease))
                    newlyCompleted.Add(lease.Clone());
            }
            RecalculateLeaseCounts();
        }
        return newlyCompleted;
    }

    internal void CompleteRoutingRestoration(RoutineAppOutputLease lease) { lock (_sync) _routingRestorations.Remove(lease); }

    internal Dictionary<string, RoutineAppOutputLease> LeasesForTests => _leases;

    internal int LeaseCount { get { lock (_sync) return _leases.Count; } }

    /// <summary>
    /// Returns true when <paramref name="stoppedProcessId"/> is not referenced by any active lease or Application
    /// stateful session and every tracked root carries a verifiable start-time identity for a fast liveness check.
    /// </summary>
    internal bool TryGetVerifiableTrackedRootsIfUnrelated(int stoppedProcessId, out List<(int ProcessId, long StartTimeUtcTicks)> trackedRoots)
    {
        trackedRoots = [];
        uint stoppedUint = stoppedProcessId > 0 ? (uint)stoppedProcessId : 0u;
        lock (_sync)
        {
            foreach (RoutineAppOutputLease lease in _leases.Values)
            {
                if (lease.RootProcessId == stoppedProcessId
                    || (stoppedUint != 0 && (lease.AppliedOutputProcessIds.Contains(stoppedUint)
                        || lease.AppliedInputProcessIds.Contains(stoppedUint)
                        || lease.AppliedAppAudioProcessIds.Contains(stoppedUint)))
                    || lease.RootProcessId <= 0
                    || lease.ProcessIdentity?.StartTimeUtcTicks is not long leaseStart)
                {
                    trackedRoots.Clear();
                    return false;
                }

                AddUniqueTrackedRoot(trackedRoots, lease.RootProcessId, leaseStart);
            }

            foreach (RoutineStatefulSession session in _sessions.Values)
            {
                if (session.TriggerKind != RoutineTriggerKind.Application || session.ActiveTrigger?.Speech != null ||
                    session.ActiveTrigger?.ApplicationMode == ApplicationTriggerMode.WebsiteActive)
                {
                    continue;
                }

                if (session.RootProcessId is not int rootPid
                    || rootPid <= 0
                    || rootPid == stoppedProcessId
                    || session.ProcessIdentity?.StartTimeUtcTicks is not long sessionStart)
                {
                    trackedRoots.Clear();
                    return false;
                }

                AddUniqueTrackedRoot(trackedRoots, rootPid, sessionStart);
            }
        }

        return trackedRoots.Count > 0;
    }

    private static void AddUniqueTrackedRoot(List<(int ProcessId, long StartTimeUtcTicks)> trackedRoots, int processId, long startTimeUtcTicks)
    {
        for (int i = 0; i < trackedRoots.Count; i++)
        {
            if (trackedRoots[i].ProcessId == processId && trackedRoots[i].StartTimeUtcTicks == startTimeUtcTicks)
            {
                return;
            }
        }

        trackedRoots.Add((processId, startTimeUtcTicks));
    }

    internal (int Output, int Input) PendingLeaseCounts { get { lock (_sync) return (_pendingOutput, _pendingInput); } }

    internal bool HasPendingAudio(string routineId, string? exceptLeaseKey = null)
    {
        lock (_sync)
        {
            foreach (var lease in _leases.Values)
                if (string.Equals(lease.RoutineId, routineId, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(lease.LeaseKey, exceptLeaseKey, StringComparison.OrdinalIgnoreCase) &&
                    !HasRoutineAppOutputLeaseCompleted(lease)) return true;
            return false;
        }
    }

    // The activation carries an initial clone. Later child processes and manual
    // overrides are recorded only on the live lease. Copy values, never the lease.
    internal void DescribeRouting(RoutineStatefulSession session, uint? pid, List<RoutineOwnedRoute> routes,
        List<RoutineOwnedLevel> levels)
    {
        if (session.RoutingLease is not { } initial) return;
        lock (_sync)
        {
            if (!_leases.TryGetValue(initial.LeaseKey, out var lease) || !IsOwnedByActivation(lease, session)) return;
            if (!lease.OutputManuallyOverridden)
                foreach (uint id in lease.AppliedOutputProcessIds)
                    if (pid == null || pid == id) routes.Add(new(id, true, lease.OutputDeviceName));
            if (!lease.InputManuallyOverridden)
                foreach (uint id in lease.AppliedInputProcessIds)
                    if (pid == null || pid == id) routes.Add(new(id, false, lease.InputDeviceName));
            if (lease.AppAudioManuallyOverridden) return;
            foreach (var record in lease.RestorableAppAudioSnapshots)
                if ((pid == null || pid == record.ProcessId) && lease.AppliedAppAudioProcessIds.Contains(record.ProcessId)
                    && RoutineOwnedLevel.Read(record) is { } level) levels.Add(level);
        }
    }

    internal IReadOnlyList<RoutineAppOutputLease> GetLeases()
    {
        lock (_sync) return [.. _leases.Values.Select(static lease => lease.Clone())];
    }

    internal void SynchronizeLeases(IReadOnlyList<AudioRoutine> routines)
    {
        lock (_sync)
        {
            _leases = SynchronizeRoutineAppOutputLeasesWithWatchedRoutines(_leases, routines);
            RecalculateLeaseCounts();
        }
    }

    private void RetireRoutingForDeactivations(HashSet<string> endingKeys)
    {
        if (endingKeys.Count == 0 || _leases.Count == 0) return;
        HashSet<long> endingActivations = [.. _sessions.Values.Where(session => endingKeys.Contains(session.SessionKey))
            .Select(static session => session.ActivationSequence)];
        endingActivations.ExceptWith(_sessions.Values.Where(session => !endingKeys.Contains(session.SessionKey))
            .Select(static session => session.ActivationSequence));
        foreach (RoutineAppOutputLease lease in _leases.Values.ToArray())
        {
            if (lease.AutomaticActivationSequence is not long sequence || !endingActivations.Contains(sequence)) continue;
            _leases.Remove(lease.LeaseKey);
            _retiredRoutingLeases.Add(lease);
        }
    }

    private static bool OwnsSameActivation(RoutineStatefulSession left, RoutineStatefulSession right) =>
        left.ActivationSequence == right.ActivationSequence && string.Equals(left.RoutineId, right.RoutineId, StringComparison.OrdinalIgnoreCase);

    private static bool IsOwnedByActivation(RoutineAppOutputLease lease, RoutineStatefulSession session) =>
        lease.AutomaticActivationSequence == session.ActivationSequence && string.Equals(lease.RoutineId, session.RoutineId, StringComparison.OrdinalIgnoreCase);

    internal RoutineAppOutputLeaseRefreshPreparation PrepareLeaseRefresh(IReadOnlyList<AudioRoutine> routines, IReadOnlyList<RoutineProcessSnapshot> snapshots)
    {
        lock (_sync)
        {
            RoutineAppOutputLeaseRefreshPreparation result = AppRoutineAppStartCoordinator.PrepareLeaseRefresh(_leases, routines, snapshots, DateTime.UtcNow);
            _leases = result.ReconciledLeases;
            RecalculateLeaseCounts();
            return result;
        }
    }

    internal IReadOnlyList<(RoutineAppOutputLease Lease, bool ResetOutput, bool ResetInput, bool RestoreAppAudio)> ReleaseSessionRouting(RoutineStatefulSession session, bool shouldRestore)
    {
        lock (_sync)
        {
            if (_sessions.Values.Any(active => OwnsSameActivation(active, session))) return [];
            if (session.RoutingLease is not { } expected)
            {
                _retiredRoutingLeases.RemoveAll(lease => IsOwnedByActivation(lease, session));
                return [];
            }
            bool hasReplacementSession = _sessions.Values.Any(active => string.Equals(active.RoutineId, session.RoutineId, StringComparison.OrdinalIgnoreCase));
            IEnumerable<RoutineAppOutputLease> live = hasReplacementSession ? [] : _leases.Values;
            RoutineAppOutputLease[] ending = [.. live.Concat(_retiredRoutingLeases).Where(lease => IsOwnedByActivation(lease, session))];
            List<(RoutineAppOutputLease Lease, bool ResetOutput, bool ResetInput, bool RestoreAppAudio)> plans = [];
            foreach (RoutineAppOutputLease current in ending)
            {
                bool wasRetired = _retiredRoutingLeases.Remove(current);
                if (!string.Equals(current.TriggerAppPath, expected.TriggerAppPath, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(current.OutputDeviceId, expected.OutputDeviceId, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(current.InputDeviceId, expected.InputDeviceId, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(current.OutputDeviceStableId, expected.OutputDeviceStableId, StringComparison.Ordinal) ||
                    !string.Equals(current.InputDeviceStableId, expected.InputDeviceStableId, StringComparison.Ordinal) ||
                    current.AppVolumePercent != expected.AppVolumePercent ||
                    current.AppVolumeLowerOnly != expected.AppVolumeLowerOnly ||
                    current.AppMuteAction != expected.AppMuteAction ||
                    (current.RootProcessId == expected.RootProcessId && expected.ProcessIdentity is { } expectedIdentity &&
                        current.ProcessIdentity is { } currentIdentity && !IsSameProcess(expectedIdentity, currentIdentity))) continue;
                if (!wasRetired) _leases.Remove(current.LeaseKey);
                var (output, input) = GetOwnedRoutingResetFlows(current, shouldRestore, shouldRestore);
                bool restoreAppAudio = shouldRestore && !current.AppAudioManuallyOverridden && current.RestorableAppAudioSnapshots.Count > 0;
                var restoring = current.Clone();
                if (output || input) _routingRestorations.Add(restoring);
                plans.Add((restoring, output, input, restoreAppAudio));
            }
            RecalculateLeaseCounts();
            return plans;
        }
    }

    internal (bool Output, bool Input) GetOwnedRoutingResetFlows(RoutineAppOutputLease lease, bool output, bool input)
    {
        (HashSet<uint> outputPids, HashSet<uint> inputPids) = GetOwnedRoutingResetProcessIds(lease, output, input);
        return (outputPids.Count > 0, inputPids.Count > 0);
    }

    internal (HashSet<uint> OutputProcessIds, HashSet<uint> InputProcessIds) GetOwnedRoutingResetProcessIds(RoutineAppOutputLease lease, bool output, bool input)
    {
        lock (_sync)
        {
            HashSet<uint> outputPids = output && !lease.OutputManuallyOverridden
                ? [.. lease.AppliedOutputProcessIds]
                : [];
            HashSet<uint> inputPids = input && !lease.InputManuallyOverridden
                ? [.. lease.AppliedInputProcessIds]
                : [];
            if (outputPids.Count == 0 && inputPids.Count == 0)
            {
                return (outputPids, inputPids);
            }

            foreach (RoutineAppOutputLease other in _leases.Values)
            {
                if (other.Generation == lease.Generation) continue;
                bool sameRoot = other.RootProcessId == lease.RootProcessId;
                if (!string.IsNullOrWhiteSpace(other.OutputDeviceId))
                {
                    if (sameRoot) outputPids.Clear();
                    else
                    {
                        if (other.RootProcessId > 0) outputPids.Remove((uint)other.RootProcessId);
                        outputPids.ExceptWith(other.AppliedOutputProcessIds);
                    }
                }
                if (!string.IsNullOrWhiteSpace(other.InputDeviceId))
                {
                    if (sameRoot) inputPids.Clear();
                    else
                    {
                        if (other.RootProcessId > 0) inputPids.Remove((uint)other.RootProcessId);
                        inputPids.ExceptWith(other.AppliedInputProcessIds);
                    }
                }
            }

            return (outputPids, inputPids);
        }
    }

    internal LeaseRegistration? RegisterLease(AudioRoutine routine, int processId, bool outputApplied, bool inputApplied, bool overlayShown,
        RoutineProcessSnapshot? processIdentity = null, bool isManual = false, RoutineDeferredSound? pendingSound = null,
        bool appAudioApplied = false, bool captureAppAudioRestore = false, IReadOnlyCollection<uint>? appliedAppAudioProcessIds = null, bool suppressCompletionOverlay = false,
        (string? Output, string? Input) appliedDevices = default, CancellationToken cancellationToken = default)
    {
        string trigger = RoutineTriggerPathHelper.NormalizeTriggerTarget(routine.TargetAppPath);
        if (processId <= 0 || string.IsNullOrWhiteSpace(trigger) || (!routine.HasOutputTarget && !routine.HasInputTarget && !routine.HasAppAudioTarget))
            return null;
        string routineId = NormalizeRoutineAppStartRoutineId(routine.Id);
        string key = CreateRoutineAppOutputLeaseKey(routineId, processId);
        decimal? targetAppVolume = routine.HasAppVolumeTarget ? routine.AppVolumePercent : null;
        RoutineMuteAction targetAppMute = routine.HasAppMuteTarget ? routine.AppMuteAction : RoutineMuteAction.Unchanged;
        lock (_sync)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_stopping) return null;
            bool created = !_leases.TryGetValue(key, out RoutineAppOutputLease? previous);
            bool outputChanged = previous != null && (!string.Equals(previous.OutputDeviceId, routine.OutputDeviceId, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(previous.OutputDeviceStableId, routine.OutputDeviceStableId, StringComparison.Ordinal));
            bool inputChanged = previous != null && (!string.Equals(previous.InputDeviceId, routine.InputDeviceId, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(previous.InputDeviceStableId, routine.InputDeviceStableId, StringComparison.Ordinal));
            bool appAudioChanged = previous != null && (previous.AppVolumePercent != targetAppVolume
                || previous.AppVolumeLowerOnly != routine.AppVolumeLowerOnly || previous.AppMuteAction != targetAppMute);
            var lease = new RoutineAppOutputLease(key, routineId, routine.Name, processId, trigger,
                routine.OutputDeviceId, routine.OutputDeviceName, routine.InputDeviceId, routine.InputDeviceName)
            {
                OutputDeviceStableId = routine.OutputDeviceStableId,
                InputDeviceStableId = routine.InputDeviceStableId,
                AppVolumePercent = targetAppVolume,
                AppVolumeLowerOnly = routine.AppVolumeLowerOnly,
                AppMuteAction = targetAppMute,
                CaptureAppAudioRestore = captureAppAudioRestore,
                CompletionOverlayShown = overlayShown,
                SuppressCompletionOverlay = suppressCompletionOverlay,
                PendingSound = pendingSound,
                IsManual = isManual,
                ProcessIdentity = processIdentity,
                CreatedUtc = previous?.CreatedUtc ?? DateTime.UtcNow,
            };
            if (previous != null)
            {
                if (!outputChanged && outputApplied && !previous.OutputManuallyOverridden) lease.InheritDevices(previous, true);
                if (!inputChanged && inputApplied && !previous.InputManuallyOverridden) lease.InheritDevices(previous, false);
                if (!appAudioChanged && appAudioApplied && !previous.AppAudioManuallyOverridden) lease.AppliedAppAudioProcessIds.UnionWith(previous.AppliedAppAudioProcessIds);
            }
            ApplyInitialLeaseProcessState(lease, (uint)processId, outputApplied, inputApplied, appAudioApplied, appliedAppAudioProcessIds);
            if (outputApplied) lease.RecordDevice((uint)processId, true, appliedDevices.Output);
            if (inputApplied) lease.RecordDevice((uint)processId, false, appliedDevices.Input);
            SupersedeRetiredRouting((uint)processId, outputApplied, inputApplied);
            _leases[key] = lease;
            RecalculateLeaseCounts();
            return new(lease.Clone(), created, outputChanged, inputChanged);
        }
    }

    internal RoutineAppOutputLease? FindLease(string key)
    {
        lock (_sync) return _leases.TryGetValue(key, out RoutineAppOutputLease? lease) ? lease.Clone() : null;
    }

    internal RoutineAppOutputLease? RemoveLease(string key, Guid? expectedGeneration = null, bool retainForRestore = false)
    {
        lock (_sync)
        {
            if (!_leases.TryGetValue(key, out RoutineAppOutputLease? lease) ||
                (expectedGeneration.HasValue && expectedGeneration != lease.Generation)) return null;
            _leases.Remove(key);
            RecalculateLeaseCounts();
            var removed = lease.Clone();
            if (retainForRestore) _routingRestorations.Add(removed);
            return removed;
        }
    }

    internal bool IsLeaseCurrent(RoutineAppOutputLease expected)
    {
        lock (_sync) return _leases.TryGetValue(expected.LeaseKey, out RoutineAppOutputLease? current) &&
            AppRoutineAppStartCoordinator.DoesLiveLeaseMatchExpectedSnapshot(current, expected);
    }

    internal void MarkLeaseProcessApplied(RoutineAppOutputLease expected, uint processId, bool output, string? appliedDevice = null)
    {
        lock (_sync)
        {
            if (!IsLeaseCurrent(expected))
            {
                RoutineAppOutputLease? retired = _retiredRoutingLeases.Find(lease => lease.Generation == expected.Generation);
                if (retired != null)
                {
                    (output ? retired.AppliedOutputProcessIds : retired.AppliedInputProcessIds).Add(processId);
                    retired.RecordDevice(processId, output, appliedDevice);
                }
                return;
            }
            RoutineAppOutputLease lease = _leases[expected.LeaseKey];
            (output ? lease.AppliedOutputProcessIds : lease.AppliedInputProcessIds).Add(processId);
            lease.RecordDevice(processId, output, appliedDevice);
            SupersedeRetiredRouting(processId, output, !output);
            RecalculateLeaseCounts();
        }
    }

    private void SupersedeRetiredRouting(uint processId, bool output, bool input)
    {
        foreach (RoutineAppOutputLease lease in _retiredRoutingLeases)
        {
            if (output && (lease.RootProcessId == processId || lease.AppliedOutputProcessIds.Contains(processId))) lease.OutputManuallyOverridden = true;
            if (input && (lease.RootProcessId == processId || lease.AppliedInputProcessIds.Contains(processId))) lease.InputManuallyOverridden = true;
        }
    }

    internal void MarkLeaseAppAudioApplied(RoutineAppOutputLease expected, uint processId, IReadOnlyList<RoutineAppSessionRestoreRecord>? restoreSnapshots = null)
    {
        lock (_sync)
        {
            if (!IsLeaseCurrent(expected))
            {
                RoutineAppOutputLease? retired = _retiredRoutingLeases.Find(lease => lease.Generation == expected.Generation);
                if (retired != null)
                {
                    retired.AppliedAppAudioProcessIds.Add(processId);
                    if (restoreSnapshots != null) retired.RestorableAppAudioSnapshots.AddRange(restoreSnapshots);
                }
                return;
            }
            RoutineAppOutputLease lease = _leases[expected.LeaseKey];
            lease.AppliedAppAudioProcessIds.Add(processId);
            if (restoreSnapshots != null) lease.RestorableAppAudioSnapshots.AddRange(restoreSnapshots);
            RecalculateLeaseCounts();
        }
    }

    internal void MarkLeaseOverlayShown(RoutineAppOutputLease expected)
    {
        lock (_sync)
            if (IsLeaseCurrent(expected)) _leases[expected.LeaseKey].CompletionOverlayShown = true;
    }

    internal void RecalculateLeaseCounts()
    {
        lock (_sync)
        {
            _pendingOutput = _leases.Values.Count(static lease => IsRoutineAppOutputLeaseOutputPending(lease) || IsRoutineAppOutputLeaseAppAudioPending(lease));
            _pendingInput = _leases.Values.Count(IsRoutineAppOutputLeaseInputPending);
        }
    }
}
