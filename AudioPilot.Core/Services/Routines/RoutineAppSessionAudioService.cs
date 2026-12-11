using AudioPilot.Logging;
using AudioPilot.Models;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace AudioPilot.Services.Routines;

internal readonly record struct RoutineAppSessionRestoreRecord(
    uint ProcessId,
    string SessionInstanceId,
    float? OriginalVolume,
    float? AppliedVolume,
    bool? OriginalMute,
    bool? AppliedMute);

internal readonly record struct RoutineAppAudioApplicationResult(
    bool Success,
    bool Applied = false,
    bool DeferredNoAudio = false,
    IRoutineAudioChange? Change = null,
    string? FailureDetail = null,
    bool Changed = false,
    IReadOnlyList<RoutineAppSessionRestoreRecord>? RestorableSnapshots = null,
    IReadOnlyCollection<uint>? AppliedProcessIds = null,
    IReadOnlyCollection<string>? AppliedSessionKeys = null);

internal interface IRoutineAppAudioSession : IDisposable
{
    uint ProcessId { get; }
    string InstanceId { get; }
    bool IsExpired { get; }
    float Volume { get; set; }
    bool Mute { get; set; }
}

/// <summary>Applies per-application playback volume/mute to live WASAPI render sessions and restores prior values on deactivation unless modified externally.</summary>
internal static class RoutineAppSessionAudioService
{
    private const float VolumeTolerance = 0.005f;
    private static readonly Lock OwnershipLock = new();
    private static readonly Dictionary<string, AppSessionAudioChange> Owners = [with(StringComparer.OrdinalIgnoreCase)];

    internal static RoutineAppAudioApplicationResult Apply(
        AudioDeviceService audio,
        IRoutineProcessSnapshotProvider processSnapshots,
        Logger logger,
        uint rootProcessId,
        string targetAppPath,
        decimal? volumePercent,
        RoutineMuteAction muteAction,
        bool captureRestore,
        string operationId,
        string? preferredOutputDeviceId = null)
    {
        HashSet<uint> targetPids = CollectCandidateProcessIds(processSnapshots, rootProcessId, targetAppPath);
        return ApplyToSessions(
            () => EnumerateMatchingRenderSessions(audio, targetPids, logger, preferredOutputDeviceId),
            logger,
            volumePercent,
            muteAction,
            captureRestore,
            operationId,
            getRestoreSessions: () => EnumerateMatchingRenderSessions(audio, targetPids, logger));
    }

    internal static RoutineAppAudioApplicationResult ApplyForAppPath(
        AudioDeviceService audio,
        IRoutineProcessSnapshotProvider processSnapshots,
        Logger logger,
        string targetAppPath,
        decimal? volumePercent,
        RoutineMuteAction muteAction,
        bool captureRestore,
        string operationId,
        IReadOnlySet<string>? skipSessionKeys = null,
        IReadOnlyList<RoutineProcessSnapshot>? preCapturedSnapshots = null,
        RoutineAppStartSnapshotSet? preCapturedSnapshotSet = null)
    {
        if (!volumePercent.HasValue && muteAction == RoutineMuteAction.Unchanged)
        {
            return new RoutineAppAudioApplicationResult(true);
        }

        HashSet<uint> targetPids = CollectCandidateProcessIdsForAppPath(
            processSnapshots,
            targetAppPath,
            preCapturedSnapshots,
            preCapturedSnapshotSet);
        if (targetPids.Count == 0)
        {
            logger.Debug("RoutineAppAudio", () => $"routine-app-audio-rule-skipped-not-running | opId={operationId}");
            return new RoutineAppAudioApplicationResult(true, Applied: false, DeferredNoAudio: false);
        }

        return ApplyToSessions(
            () => EnumerateMatchingRenderSessions(audio, targetPids, logger),
            logger,
            volumePercent,
            muteAction,
            captureRestore,
            operationId,
            getRestoreSessions: () => EnumerateMatchingRenderSessions(audio, targetPids, logger),
            skipSessionKeys: skipSessionKeys);
    }

    internal static RoutineAppAudioApplicationResult ApplyToProcessIds(
        AudioDeviceService audio,
        Logger logger,
        IReadOnlyCollection<uint> processIds,
        decimal? volumePercent,
        RoutineMuteAction muteAction,
        bool captureRestore,
        string operationId,
        string? preferredOutputDeviceId = null,
        IReadOnlySet<string>? skipSessionKeys = null)
    {
        HashSet<uint> targetPids = processIds is HashSet<uint> set ? set : [.. processIds];
        return ApplyToSessions(
            () => EnumerateMatchingRenderSessions(audio, targetPids, logger, preferredOutputDeviceId),
            logger,
            volumePercent,
            muteAction,
            captureRestore,
            operationId,
            createOwnedChange: false,
            skipSessionKeys: skipSessionKeys);
    }

    internal static RoutineAppAudioApplicationResult ApplyToSessions(
        Func<IReadOnlyList<IRoutineAppAudioSession>> getMatchingSessions,
        Logger logger,
        decimal? volumePercent,
        RoutineMuteAction muteAction,
        bool captureRestore,
        string operationId,
        Func<IReadOnlyList<IRoutineAppAudioSession>>? getRestoreSessions = null,
        bool createOwnedChange = true,
        IReadOnlySet<string>? skipSessionKeys = null)
    {
        if (!volumePercent.HasValue && muteAction == RoutineMuteAction.Unchanged)
        {
            return new RoutineAppAudioApplicationResult(true);
        }

        return ComThreadingHelper.RunOnCoreAudioThread(() =>
        {
            IReadOnlyList<IRoutineAppAudioSession> sessions = [];
            try
            {
                sessions = getMatchingSessions();
                List<IRoutineAppAudioSession> liveSessions =
                [
                    .. sessions.Where(session =>
                        !session.IsExpired
                        && (skipSessionKeys == null || !skipSessionKeys.Contains(GetOwnershipKey(session.ProcessId, session.InstanceId)))),
                ];
                if (liveSessions.Count == 0)
                {
                    logger.Debug("RoutineAppAudio", () => $"routine-app-audio-deferred-no-session | opId={operationId}");
                    return new RoutineAppAudioApplicationResult(true, Applied: false, DeferredNoAudio: true);
                }

                float? targetVolume = volumePercent.HasValue ? (float)Math.Clamp(volumePercent.Value, 0m, 100m) / 100f : null;
                bool? targetMute = muteAction switch
                {
                    RoutineMuteAction.Mute => true,
                    RoutineMuteAction.Unmute => false,
                    _ => null,
                };

                List<RoutineAppSessionRestoreRecord> snapshots = [];
                HashSet<uint> appliedProcessIds = [];
                HashSet<string> touchedOwnerKeys = [with(StringComparer.OrdinalIgnoreCase)];
                bool anyApplied = false;
                bool anyChanged = false;
                bool anyFailed = false;

                foreach (IRoutineAppAudioSession session in liveSessions)
                {
                    float? originalVolume = null;
                    float? appliedVolume = null;
                    bool? originalMute = null;
                    bool? appliedMute = null;
                    try
                    {
                        if (targetVolume.HasValue)
                        {
                            originalVolume = session.Volume;
                            session.Volume = targetVolume.Value;
                            appliedVolume = session.Volume;
                            if (Math.Abs(appliedVolume.Value - originalVolume.Value) > VolumeTolerance)
                            {
                                anyChanged = true;
                            }
                        }

                        if (targetMute.HasValue)
                        {
                            originalMute = session.Mute;
                            session.Mute = targetMute.Value;
                            appliedMute = session.Mute;
                            if (appliedMute.Value != originalMute.Value)
                            {
                                anyChanged = true;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        anyFailed = true;
                        logger.Debug("RoutineAppAudio", () => $"routine-app-audio-session-write-failed | pid={LogPrivacy.Id(session.ProcessId.ToString())} opId={operationId} error={ex.GetType().Name}");
                    }
                    finally
                    {
                        if (appliedVolume.HasValue || appliedMute.HasValue)
                        {
                            anyApplied = true;
                            appliedProcessIds.Add(session.ProcessId);
                            touchedOwnerKeys.Add(GetOwnershipKey(session.ProcessId, session.InstanceId));
                            if (captureRestore)
                            {
                                snapshots.Add(new RoutineAppSessionRestoreRecord(
                                    session.ProcessId,
                                    session.InstanceId,
                                    originalVolume,
                                    appliedVolume,
                                    originalMute,
                                    appliedMute));
                            }
                        }
                    }
                }

                if (!anyApplied)
                {
                    return new RoutineAppAudioApplicationResult(false, FailureDetail: "Failed to apply per-app playback volume or mute.");
                }

                logger.Debug("RoutineAppAudio", () => $"routine-app-audio-applied | sessions={liveSessions.Count} changed={anyChanged} partialFailure={anyFailed} opId={operationId}");
                AppSessionAudioChange? change = createOwnedChange && captureRestore && snapshots.Count > 0
                    ? new AppSessionAudioChange(getRestoreSessions ?? getMatchingSessions, snapshots, logger, operationId)
                    : null;
                UpdateOwnership(touchedOwnerKeys, change);
                return new RoutineAppAudioApplicationResult(
                    !anyFailed,
                    Applied: true,
                    DeferredNoAudio: false,
                    Change: change,
                    FailureDetail: anyFailed ? "Only part of the per-app playback volume or mute change was applied." : null,
                    Changed: anyChanged,
                    RestorableSnapshots: captureRestore && snapshots.Count > 0 ? snapshots : null,
                    AppliedProcessIds: appliedProcessIds,
                    AppliedSessionKeys: touchedOwnerKeys);
            }
            catch (Exception ex)
            {
                logger.Warning("RoutineAppAudio", $"routine-app-audio-failed | opId={operationId}", nameof(ApplyToSessions), ex);
                return new RoutineAppAudioApplicationResult(false, FailureDetail: "Failed to apply per-app playback volume or mute.");
            }
            finally
            {
                foreach (IRoutineAppAudioSession session in sessions)
                {
                    try { session.Dispose(); }
                    catch { }
                }
            }
        });
    }

    internal static void RestoreSnapshots(
        AudioDeviceService audio,
        Logger logger,
        IReadOnlyList<RoutineAppSessionRestoreRecord> snapshots,
        string operationId)
    {
        if (snapshots.Count == 0)
        {
            return;
        }

        HashSet<uint> targetPids = [.. snapshots.Select(static item => item.ProcessId)];
        RestoreToSessions(
            () => EnumerateMatchingRenderSessions(audio, targetPids, logger),
            snapshots,
            logger,
            operationId);
    }

    internal static void RestoreToSessions(
        Func<IReadOnlyList<IRoutineAppAudioSession>> getMatchingSessions,
        IReadOnlyList<RoutineAppSessionRestoreRecord> snapshots,
        Logger logger,
        string operationId)
    {
        if (snapshots.Count == 0)
        {
            return;
        }

        ComThreadingHelper.RunOnCoreAudioThread(() =>
        {
            IReadOnlyList<IRoutineAppAudioSession> sessions = [];
            try
            {
                sessions = getMatchingSessions();
                foreach (RoutineAppSessionRestoreRecord record in snapshots)
                {
                    IEnumerable<IRoutineAppAudioSession> matches = !string.IsNullOrEmpty(record.SessionInstanceId)
                        ? sessions.Where(session =>
                            !session.IsExpired &&
                            string.Equals(session.InstanceId, record.SessionInstanceId, StringComparison.OrdinalIgnoreCase)).Take(1)
                        : sessions.Where(session => !session.IsExpired && session.ProcessId == record.ProcessId);

                    foreach (IRoutineAppAudioSession match in matches)
                    {
                        try
                        {
                            if (record.OriginalVolume.HasValue && record.AppliedVolume.HasValue)
                            {
                                float current = match.Volume;
                                if (Math.Abs(current - record.AppliedVolume.Value) <= VolumeTolerance)
                                {
                                    match.Volume = record.OriginalVolume.Value;
                                }
                                else
                                {
                                    logger.Debug("RoutineAppAudio", () => $"routine-app-audio-volume-restore-skipped | pid={LogPrivacy.Id(record.ProcessId.ToString())} opId={operationId} reason=newer-change");
                                }
                            }

                            if (record.OriginalMute.HasValue && record.AppliedMute.HasValue)
                            {
                                bool currentMute = match.Mute;
                                if (currentMute == record.AppliedMute.Value)
                                {
                                    match.Mute = record.OriginalMute.Value;
                                }
                                else
                                {
                                    logger.Debug("RoutineAppAudio", () => $"routine-app-audio-mute-restore-skipped | pid={LogPrivacy.Id(record.ProcessId.ToString())} opId={operationId} reason=newer-change");
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            logger.Debug("RoutineAppAudio", () => $"routine-app-audio-restore-session-failed | pid={LogPrivacy.Id(record.ProcessId.ToString())} opId={operationId} error={ex.GetType().Name}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                logger.Warning("RoutineAppAudio", $"routine-app-audio-restore-failed | opId={operationId}", nameof(RestoreToSessions), ex);
            }
            finally
            {
                foreach (IRoutineAppAudioSession session in sessions)
                {
                    try { session.Dispose(); }
                    catch { }
                }
            }
        });
    }

    private static HashSet<uint> CollectCandidateProcessIds(
        IRoutineProcessSnapshotProvider processSnapshots,
        uint rootProcessId,
        string targetAppPath)
    {
        HashSet<uint> result = [rootProcessId];
        if (rootProcessId == 0 || rootProcessId > int.MaxValue || string.IsNullOrWhiteSpace(targetAppPath))
        {
            return result;
        }

        try
        {
            RoutineProcessSnapshotCaptureOptions captureOptions = RoutineProcessSnapshotCaptureOptions.IncludeParentProcessId
                | (RoutineTriggerPathHelper.LooksLikePackagedAppId(targetAppPath)
                    ? RoutineProcessSnapshotCaptureOptions.IncludeAppUserModelId
                    : RoutineProcessSnapshotCaptureOptions.None);
            List<RoutineProcessSnapshot> all = processSnapshots.CaptureAll(captureOptions);
            IReadOnlyList<uint> candidates = RoutineApplicationRouting.CollectRoutineAppOutputCandidateProcessIds(
                (int)rootProcessId,
                targetAppPath,
                all,
                []);
            foreach (uint candidate in candidates)
            {
                result.Add(candidate);
            }
        }
        catch
        {
        }

        return result;
    }

    private static HashSet<uint> CollectCandidateProcessIdsForAppPath(
        IRoutineProcessSnapshotProvider processSnapshots,
        string targetAppPath,
        IReadOnlyList<RoutineProcessSnapshot>? preCapturedSnapshots = null,
        RoutineAppStartSnapshotSet? preCapturedSnapshotSet = null)
    {
        HashSet<uint> result = [];
        string normalizedTarget = RoutineTriggerPathHelper.NormalizeTriggerTarget(targetAppPath);
        if (!RoutineTriggerPathHelper.LooksLikeSupportedStartupTarget(normalizedTarget))
        {
            return result;
        }

        try
        {
            IReadOnlyList<RoutineProcessSnapshot> all;
            RoutineAppStartSnapshotSet snapshotSet;
            if (preCapturedSnapshots != null)
            {
                all = preCapturedSnapshots;
                snapshotSet = preCapturedSnapshotSet ?? RoutineApplicationRouting.CreateRoutineAppStartSnapshotSet(all);
            }
            else
            {
                RoutineProcessSnapshotCaptureOptions captureOptions = RoutineProcessSnapshotCaptureOptions.IncludeParentProcessId
                    | (RoutineTriggerPathHelper.LooksLikePackagedAppId(normalizedTarget)
                        ? RoutineProcessSnapshotCaptureOptions.IncludeAppUserModelId
                        : RoutineProcessSnapshotCaptureOptions.None);
                all = processSnapshots.CaptureAll(captureOptions);
                snapshotSet = RoutineApplicationRouting.CreateRoutineAppStartSnapshotSet(all);
            }

            foreach (RoutineProcessSnapshot snapshot in all)
            {
                if (snapshot.ProcessId <= 0 || !RoutineApplicationRouting.IsRoutineAppDirectMatch(normalizedTarget, snapshot))
                {
                    continue;
                }

                if (!result.Add((uint)snapshot.ProcessId))
                {
                    continue;
                }
                IReadOnlyList<uint> candidates = RoutineApplicationRouting.CollectRoutineAppOutputCandidateProcessIds(
                    snapshot.ProcessId,
                    normalizedTarget,
                    snapshotSet,
                    []);
                foreach (uint candidate in candidates)
                {
                    result.Add(candidate);
                }
            }
        }
        catch
        {
        }

        return result;
    }

    private static List<IRoutineAppAudioSession> EnumerateMatchingRenderSessions(
        AudioDeviceService audio,
        HashSet<uint> targetProcessIds,
        Logger logger,
        string? preferredOutputDeviceId = null)
    {
        List<IRoutineAppAudioSession> matched = [];
        if (targetProcessIds.Count == 0)
        {
            return matched;
        }

        try
        {
            using MMDeviceCollection devices = audio.GetActivePlaybackDevices();
            if (devices == null)
            {
                return matched;
            }

            for (int deviceIndex = 0; deviceIndex < devices.Count; deviceIndex++)
            {
                MMDevice? device = null;
                try
                {
                    device = devices[deviceIndex];
                    if (device == null)
                    {
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(preferredOutputDeviceId)
                        && !string.Equals(device.ID, preferredOutputDeviceId, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    using AudioSessionManager manager = device.AudioSessionManager;
                    using SessionCollection sessions = manager.Sessions;
                    for (int sessionIndex = 0; sessionIndex < sessions.Count; sessionIndex++)
                    {
                        AudioSessionControl? control = null;
                        try
                        {
                            control = sessions[sessionIndex];
                            if (control == null || control.IsSystemSoundsSession)
                            {
                                control?.Dispose();
                                continue;
                            }

                            uint pid = control.GetProcessID;
                            if (!targetProcessIds.Contains(pid) || control.State == AudioSessionState.AudioSessionStateExpired)
                            {
                                control.Dispose();
                                continue;
                            }

                            matched.Add(new NativeAppAudioSession(control, pid));
                            control = null;
                        }
                        catch
                        {
                            control?.Dispose();
                        }
                    }
                }
                catch (Exception ex)
                {
                    logger.Trace("RoutineAppAudio", () => $"routine-app-audio-endpoint-skipped | deviceIndex={deviceIndex} error={ex.GetType().Name}");
                }
                finally
                {
                    device?.Dispose();
                }
            }
        }
        catch (Exception ex)
        {
            foreach (IRoutineAppAudioSession session in matched)
            {
                try { session.Dispose(); }
                catch { }
            }

            logger.Warning("RoutineAppAudio", $"routine-app-audio-enumerate-failed | error={ex.GetType().Name}", nameof(EnumerateMatchingRenderSessions), ex);
            throw;
        }

        return matched;
    }

    private sealed class NativeAppAudioSession : IRoutineAppAudioSession
    {
        private readonly AudioSessionControl _session;

        internal NativeAppAudioSession(AudioSessionControl session, uint processId)
        {
            _session = session;
            ProcessId = processId;
            string instanceId = string.Empty;
            try { instanceId = session.GetSessionInstanceIdentifier ?? string.Empty; }
            catch { }
            InstanceId = instanceId;
        }

        public uint ProcessId { get; }
        public string InstanceId { get; }
        public bool IsExpired
        {
            get
            {
                try { return _session.State == AudioSessionState.AudioSessionStateExpired; }
                catch { return true; }
            }
        }

        public float Volume
        {
            get => _session.SimpleAudioVolume.Volume;
            set => _session.SimpleAudioVolume.Volume = Math.Clamp(value, 0f, 1f);
        }

        public bool Mute
        {
            get => _session.SimpleAudioVolume.Mute;
            set => _session.SimpleAudioVolume.Mute = value;
        }

        public void Dispose() => _session.Dispose();
    }

    private static string GetOwnershipKey(uint processId, string? instanceId) =>
        !string.IsNullOrEmpty(instanceId) ? instanceId : $"pid:{processId}";

    private static void UpdateOwnership(HashSet<string> keys, AppSessionAudioChange? next)
    {
        lock (OwnershipLock)
        {
            foreach (string key in keys)
            {
                if (Owners.TryGetValue(key, out AppSessionAudioChange? previous) && !ReferenceEquals(previous, next))
                {
                    previous.InvalidateKey(key);
                    Owners.Remove(key);
                }

                if (next != null)
                {
                    Owners[key] = next;
                }
            }
        }
    }

    private sealed class AppSessionAudioChange(
        Func<IReadOnlyList<IRoutineAppAudioSession>> getMatchingSessions,
        List<RoutineAppSessionRestoreRecord> snapshots,
        Logger logger,
        string operationId) : IRoutineAudioChange
    {
        private readonly HashSet<string> _invalidatedKeys = [with(StringComparer.OrdinalIgnoreCase)];
        private int _disposed;

        internal void InvalidateKey(string key) => _invalidatedKeys.Add(key);

        public void Restore()
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            List<RoutineAppSessionRestoreRecord> owned;
            lock (OwnershipLock)
            {
                owned = [.. snapshots.Where(record =>
                {
                    string key = GetOwnershipKey(record.ProcessId, record.SessionInstanceId);
                    return !_invalidatedKeys.Contains(key)
                        && Owners.TryGetValue(key, out AppSessionAudioChange? owner)
                        && ReferenceEquals(owner, this);
                })];
            }

            if (owned.Count == 0) return;
            RestoreToSessions(getMatchingSessions, owned, logger, operationId);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (OwnershipLock)
            {
                foreach (RoutineAppSessionRestoreRecord record in snapshots)
                {
                    string key = GetOwnershipKey(record.ProcessId, record.SessionInstanceId);
                    if (Owners.TryGetValue(key, out AppSessionAudioChange? owner) && ReferenceEquals(owner, this))
                    {
                        Owners.Remove(key);
                    }
                }
            }
        }
    }
}
