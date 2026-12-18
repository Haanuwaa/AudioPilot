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
    bool? AppliedMute,
    int FadeMilliseconds = 0,
    RoutineVolumeProgress? Progress = null,
    RoutineVolumeProgress? Resume = null,
    decimal? DuckPercent = null,
    int AttackMilliseconds = 0);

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

    internal static bool ShouldFade(float original, float target, int milliseconds) =>
        milliseconds > 0 && Math.Abs(target - original) > VolumeTolerance;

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
        Logger? logger,
        string targetAppPath,
        decimal? volumePercent,
        RoutineMuteAction muteAction,
        bool captureRestore,
        string operationId,
        Func<string, bool>? skipSession = null,
        IReadOnlyList<RoutineProcessSnapshot>? preCapturedSnapshots = null,
        RoutineAppStartSnapshotSet? preCapturedSnapshotSet = null,
        bool duck = false,
        int fadeMilliseconds = 0,
        RoutineVolumeRamps? ramps = null,
        int? returnFadeMilliseconds = null)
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
            logger?.Debug("RoutineAppAudio", () => $"routine-app-audio-rule-skipped-not-running | opId={operationId}");
            return new RoutineAppAudioApplicationResult(true, Applied: false, DeferredNoAudio: false);
        }

        return ApplyToSessions(
            () => EnumerateMatchingRenderSessions(audio, targetPids, logger),
            logger,
            volumePercent,
            muteAction,
            captureRestore,
            operationId,
            restoreAudio: audio,
            skipSession: skipSession,
            duck: duck, fadeMilliseconds: fadeMilliseconds, ramps: ramps, returnFadeMilliseconds: returnFadeMilliseconds);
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
        Func<string, bool>? skipSession = null)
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
            skipSession: skipSession);
    }

    internal static RoutineAppAudioApplicationResult ApplyToSessions(
        Func<IReadOnlyList<IRoutineAppAudioSession>> getMatchingSessions,
        Logger? logger,
        decimal? volumePercent,
        RoutineMuteAction muteAction,
        bool captureRestore,
        string operationId,
        Func<IReadOnlyList<IRoutineAppAudioSession>>? getRestoreSessions = null,
        bool createOwnedChange = true,
        Func<string, bool>? skipSession = null,
        bool duck = false,
        int fadeMilliseconds = 0,
        RoutineVolumeRamps? ramps = null,
        AudioDeviceService? restoreAudio = null,
        int? returnFadeMilliseconds = null)
    {
        if (!volumePercent.HasValue && muteAction == RoutineMuteAction.Unchanged)
        {
            return new RoutineAppAudioApplicationResult(true);
        }

        using var localRamps = ramps == null && fadeMilliseconds > 0 ? new RoutineVolumeRamps(logger) : null;
        ramps ??= localRamps;
        var result = ComThreadingHelper.RunOnCoreAudioThread(() =>
        {
            IReadOnlyList<IRoutineAppAudioSession> sessions = [];
            try
            {
                sessions = getMatchingSessions();
                List<IRoutineAppAudioSession> liveSessions =
                [
                    .. sessions.Where(session =>
                        !session.IsExpired
                        && (skipSession == null || !skipSession(GetOwnershipKey(session.ProcessId, session.InstanceId)))),
                ];
                if (liveSessions.Count == 0)
                {
                    logger?.Debug("RoutineAppAudio", () => $"routine-app-audio-deferred-no-session | opId={operationId}");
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
                    // A PID-only snapshot cannot identify its original session among siblings.
                    // Count even sessions skipped by another rule before making a temporary change.
                    if (captureRestore && string.IsNullOrEmpty(session.InstanceId) && HasMultipleLiveSessions(sessions, session.ProcessId))
                    {
                        anyFailed = true;
                        continue;
                    }

                    float? originalVolume = null;
                    float? appliedVolume = null;
                    RoutineVolumeProgress? progress = null;
                    bool? originalMute = null;
                    bool? appliedMute = null;
                    try
                    {
                        if (targetVolume.HasValue)
                        {
                            originalVolume = session.Volume;
                            float target = duck ? originalVolume.Value * (1f - targetVolume.Value) : targetVolume.Value;
                            if (ShouldFade(originalVolume.Value, target, fadeMilliseconds))
                            {
                                progress = ramps!.Add(session, originalVolume.Value, target, fadeMilliseconds);
                                appliedVolume = target;
                            }
                            else
                            {
                                session.Volume = target;
                                // A subsequent read can fail independently. Preserve a conditional
                                // restore only after the setter has returned successfully.
                                appliedVolume = target;
                                appliedVolume = session.Volume;
                            }
                            if (Math.Abs(appliedVolume.Value - originalVolume.Value) > VolumeTolerance)
                            {
                                anyChanged = true;
                            }
                        }

                        if (targetMute.HasValue)
                        {
                            originalMute = session.Mute;
                            session.Mute = targetMute.Value;
                            appliedMute = targetMute.Value;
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
                        logger?.Debug("RoutineAppAudio", () => $"routine-app-audio-session-write-failed | pid={LogPrivacy.Id(session.ProcessId.ToString())} opId={operationId} error={ex.GetType().Name}");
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
                                    appliedMute,
                                    returnFadeMilliseconds ?? fadeMilliseconds,
                                    progress, DuckPercent: duck ? volumePercent : null, AttackMilliseconds: fadeMilliseconds));
                            }
                        }
                    }
                }

                if (!anyApplied)
                {
                    return new RoutineAppAudioApplicationResult(false, FailureDetail: "Failed to apply per-app playback volume or mute.");
                }

                logger?.Debug("RoutineAppAudio", () => $"routine-app-audio-applied | sessions={liveSessions.Count} changed={anyChanged} partialFailure={anyFailed} opId={operationId}");
                AppSessionAudioChange? change = createOwnedChange && captureRestore && snapshots.Count > 0
                    ? new AppSessionAudioChange(restoreAudio == null ? getRestoreSessions ?? getMatchingSessions : null,
                        snapshots, logger, operationId, duck && targetMute == null, restoreAudio)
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
                logger?.Warning("RoutineAppAudio", $"routine-app-audio-failed | opId={operationId}", nameof(ApplyToSessions), ex);
                return new RoutineAppAudioApplicationResult(false, FailureDetail: "Failed to apply per-app playback volume or mute.");
            }
            finally
            {
                foreach (IRoutineAppAudioSession session in sessions)
                {
                    if (ramps?.Owns(session) == true) continue;
                    try { session.Dispose(); }
                    catch { }
                }
            }
        });
        return localRamps?.Play() == false ? result with { Success = false, FailureDetail = "Per-app volume fade failed." } : result;
    }

    internal static void RestoreSnapshots(
        AudioDeviceService audio,
        Logger? logger,
        IReadOnlyList<RoutineAppSessionRestoreRecord> snapshots,
        string operationId,
        RoutineRestoreReport? report = null,
        RoutineVolumeRamps? ramps = null)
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
            operationId, ramps, report);
    }

    private static bool HasMultipleLiveSessions(IReadOnlyList<IRoutineAppAudioSession> sessions, uint processId)
    {
        bool found = false;
        foreach (var session in sessions)
        {
            if (session.ProcessId != processId || session.IsExpired) continue;
            if (found) return true;
            found = true;
        }
        return false;
    }

    internal static void RestoreToSessions(
        Func<IReadOnlyList<IRoutineAppAudioSession>> getMatchingSessions,
        IReadOnlyList<RoutineAppSessionRestoreRecord> snapshots,
        Logger? logger,
        string operationId,
        RoutineVolumeRamps? ramps = null,
        RoutineRestoreReport? report = null)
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
                // Avoid a native state read per record/session pair during a large release.
                Dictionary<string, IRoutineAppAudioSession>? byInstance = null;
                if (snapshots.Count > 1 && sessions.Count > 0)
                {
                    byInstance = new(sessions.Count, StringComparer.OrdinalIgnoreCase);
                    foreach (var session in sessions)
                        if (!string.IsNullOrEmpty(session.InstanceId) && !session.IsExpired)
                            byInstance.TryAdd(session.InstanceId, session);
                }
                foreach (RoutineAppSessionRestoreRecord record in snapshots)
                {
                    // The process can gain or lose sessions between activation and release.
                    // Never fan a PID-only record out to multiple sessions or guess which record survived.
                    if (string.IsNullOrEmpty(record.SessionInstanceId) &&
                        (HasMultipleLiveSessions(sessions, record.ProcessId) || snapshots.Count(item => item.ProcessId == record.ProcessId) > 1))
                    {
                        if (report != null) report.Unavailable++;
                        logger?.Debug("RoutineAppAudio", () => $"routine-app-audio-restore-skipped | opId={operationId} reason=ambiguous-session");
                        continue;
                    }

                    IRoutineAppAudioSession? match = null;
                    if (byInstance != null && !string.IsNullOrEmpty(record.SessionInstanceId))
                    {
                        byInstance.TryGetValue(record.SessionInstanceId, out match);
                    }
                    else
                    {
                        foreach (var session in sessions)
                        {
                            bool same = string.IsNullOrEmpty(record.SessionInstanceId)
                                ? session.ProcessId == record.ProcessId
                                : string.Equals(session.InstanceId, record.SessionInstanceId, StringComparison.OrdinalIgnoreCase);
                            if (!same || session.IsExpired) continue;
                            match = session;
                            break;
                        }
                    }
                    if (match == null)
                    {
                        if (report != null) report.Unavailable++;
                        continue;
                    }

                    try
                    {
                        float? expectedVolume = record.Progress == null ? record.AppliedVolume : record.Progress.Expected;
                        if (record.OriginalVolume.HasValue && !expectedVolume.HasValue && record.Progress != null && report != null)
                            report.Changed++;
                        if (record.OriginalVolume.HasValue && expectedVolume.HasValue)
                        {
                            float current = match.Volume;
                            if (Math.Abs(current - expectedVolume.Value) <= VolumeTolerance)
                            {
                                if (ramps?.PreparingDuckReturn == true)
                                    ramps.AddDuckReturn(match, current, record.OriginalVolume.Value, record);
                                else if (record.FadeMilliseconds > 0 && ramps != null && Math.Abs(current - record.OriginalVolume.Value) > VolumeTolerance)
                                    ramps.Add(match, current, record.OriginalVolume.Value, record.FadeMilliseconds, record.Resume);
                                else
                                {
                                    match.Volume = record.OriginalVolume.Value;
                                    record.Resume?.Expected = match.Volume;
                                }
                            }
                            else
                            {
                                if (report != null) report.Changed++;
                                logger?.Debug("RoutineAppAudio", () => $"routine-app-audio-volume-restore-skipped | pid={LogPrivacy.Id(record.ProcessId.ToString())} opId={operationId} reason=newer-change");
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
                                if (report != null) report.Changed++;
                                logger?.Debug("RoutineAppAudio", () => $"routine-app-audio-mute-restore-skipped | pid={LogPrivacy.Id(record.ProcessId.ToString())} opId={operationId} reason=newer-change");
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        if (report != null) report.Failed++;
                        logger?.Debug("RoutineAppAudio", () => $"routine-app-audio-restore-session-failed | pid={LogPrivacy.Id(record.ProcessId.ToString())} opId={operationId} error={ex.GetType().Name}");
                    }
                }
            }
            catch (Exception ex)
            {
                if (report != null) report.Failed++;
                logger?.Warning("RoutineAppAudio", $"routine-app-audio-restore-failed | opId={operationId}", nameof(RestoreToSessions), ex);
            }
            finally
            {
                foreach (IRoutineAppAudioSession session in sessions)
                {
                    if (ramps?.Owns(session) == true) continue;
                    try { session.Dispose(); }
                    catch { }
                }
            }
        });
    }

    internal static HashSet<uint> CollectCandidateProcessIds(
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

    internal static HashSet<uint> CollectCandidateProcessIdsForAppPath(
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

    // Keep all native objects on the Core Audio thread. The preview retains only immutable values.
    // A snapshot needs every session, including inactive sessions that a rule would change.
    // Explicitly request all sessions here. Normal rule execution always passes a PID filter.
    internal static IReadOnlyList<RoutineSessionLevel> ReadMixLevels(AudioDeviceService audio, Logger logger) =>
        ReadLevels(audio, null, logger, null);

    internal static IReadOnlyList<RoutineSessionLevel> ReadLevels(AudioDeviceService audio, HashSet<uint>? pids,
        Logger logger, string? outputId) => ComThreadingHelper.RunOnCoreAudioThread(() =>
    {
        List<IRoutineAppAudioSession> sessions = EnumerateMatchingRenderSessions(audio, pids, logger, outputId);
        List<RoutineSessionLevel> levels = [with(sessions.Count)];
        try
        {
            foreach (var session in sessions)
            {
                if (session.IsExpired) continue;
                string key = GetOwnershipKey(session.ProcessId, session.InstanceId);
                try
                {
                    levels.Add(new(session.ProcessId, key, (decimal)session.Volume * 100m, session.Mute));
                }
                catch (Exception) { levels.Add(new(session.ProcessId, key, null, null)); }
            }
            return levels;
        }
        finally
        {
            foreach (var session in sessions)
            {
                try { session.Dispose(); }
                catch (Exception) { }
            }
        }
    });

    internal static List<IRoutineAppAudioSession> EnumerateMatchingRenderSessions(
        AudioDeviceService audio,
        HashSet<uint>? targetProcessIds,
        Logger? logger,
        string? preferredOutputDeviceId = null)
    {
        List<IRoutineAppAudioSession> matched = [];
        if (targetProcessIds?.Count == 0)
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
                            if (targetProcessIds?.Contains(pid) == false || control.State == AudioSessionState.AudioSessionStateExpired)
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
                            // An incomplete enumeration can make a mixed value look uniform.
                            if (targetProcessIds == null) throw;
                        }
                    }
                }
                catch (Exception ex) when (targetProcessIds != null)
                {
                    logger?.Trace("RoutineAppAudio", () => $"routine-app-audio-endpoint-skipped | deviceIndex={deviceIndex} error={ex.GetType().Name}");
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

            logger?.Warning("RoutineAppAudio", $"routine-app-audio-enumerate-failed | error={ex.GetType().Name}", nameof(EnumerateMatchingRenderSessions), ex);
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
                    next?.LinkPreviousDuck(key, previous);
                    Owners.Remove(key);
                }

                if (next != null)
                {
                    Owners[key] = next;
                }
            }
        }
    }

    internal static bool DescribeOwned(IRoutineAudioChange change, List<RoutineOwnedLevel>? destination) =>
        change is AppSessionAudioChange batch && batch.DescribeOwned(destination);

    internal static bool TryCombine(IRoutineAudioChange previous, IRoutineAudioChange next) =>
        previous is AppSessionAudioChange batch && next is AppSessionAudioChange addition && batch.TryAppend(addition);

    internal static void PrepareDuckReturn(IRoutineAudioChange change, RoutineVolumeRamps ramps)
    {
        if (change is AppSessionAudioChange sessions) sessions.PrepareDuckReturn(ramps);
    }

    private sealed class AppSessionAudioChange(
        Func<IReadOnlyList<IRoutineAppAudioSession>>? getMatchingSessions,
        List<RoutineAppSessionRestoreRecord> snapshots,
        Logger? logger,
        string operationId,
        bool temporaryDuck,
        AudioDeviceService? restoreAudio) : IRoutineFadeChange
    {
        private readonly AudioDeviceService? _audio = restoreAudio;
        private readonly Func<IReadOnlyList<IRoutineAppAudioSession>>? _read = getMatchingSessions;
        private readonly bool _duck = temporaryDuck;
        private List<RoutineAppSessionRestoreRecord> _records = snapshots;
        private bool _combined;
        private Dictionary<string, AppSessionAudioChange>? _previous;
        private int _disposed;

        // Keep the original ownership chain and duck baseline intact until quiet
        // is confirmed. The ordinary restoration path still handles final release.
        internal void PrepareDuckReturn(RoutineVolumeRamps ramps)
        {
            if (!_duck) return;
            List<RoutineAppSessionRestoreRecord>? owned = null;
            lock (OwnershipLock)
            {
                if (_disposed != 0) return;
                for (int i = 0; i < _records.Count; i++)
                {
                    var record = _records[i];
                    if (record.FadeMilliseconds <= 0 || record.AppliedVolume is not float applied ||
                        !ReferenceEquals(Owners.GetValueOrDefault(GetOwnershipKey(record.ProcessId, record.SessionInstanceId)), this))
                        continue;
                    if (record.Progress == null)
                        _records[i] = record = record with { Progress = new(applied) };
                    (owned ??= []).Add(record);
                }
            }
            if (owned == null) return;
            if (_audio != null) RestoreSnapshots(_audio, logger, owned, operationId, ramps: ramps);
            else RestoreToSessions(_read!, owned, logger, operationId, ramps);
        }

        // A newer owner may have superseded an older layer. Never expose the session
        // identifier outside the engine or read a COM object while holding this lock.
        internal bool DescribeOwned(List<RoutineOwnedLevel>? destination)
        {
            bool ducking = false;
            lock (OwnershipLock)
            {
                foreach (var record in _records)
                {
                    if (destination == null && record.DuckPercent == null) continue;
                    if (!ReferenceEquals(Owners.GetValueOrDefault(GetOwnershipKey(record.ProcessId, record.SessionInstanceId)), this))
                        continue;
                    if (destination == null)
                    {
                        float? applied = record.Progress == null ? record.AppliedVolume : record.Progress.Expected;
                        if (applied < record.OriginalVolume) return true;
                    }
                    else if (RoutineOwnedLevel.Read(record) is { } level)
                    {
                        ducking |= level.Reduction.HasValue;
                        destination.Add(level);
                    }
                }
            }
            return ducking;
        }

        private int Find(string key)
        {
            for (int i = 0; i < _records.Count; i++)
                if (string.Equals(_records[i].SessionInstanceId, key, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        // Late sessions usually arrive one at a time. Bound lookup work and avoid keeping
        // a process snapshot or performing a separate endpoint scan for every arrival.
        internal bool TryAppend(AppSessionAudioChange next)
        {
            if (_audio != next._audio || _read != next._read || _duck != next._duck) return false;
            lock (OwnershipLock)
            {
                if (_disposed != 0 || next._disposed != 0 || _records.Count >= 128 || next._records.Count != 1 ||
                    next._previous != null || ReferenceEquals(this, next)) return false;
                var record = next._records[0];
                string key = record.SessionInstanceId;
                if (string.IsNullOrEmpty(key) || !ReferenceEquals(Owners.GetValueOrDefault(key), next) || Find(key) >= 0)
                    return false;
                if (!_combined)
                {
                    // The initial list is also exposed on the original application result.
                    if (_records.Exists(static item => string.IsNullOrEmpty(item.SessionInstanceId))) return false;
                    _records = [.. _records];
                    _combined = true;
                }
                _records.Add(record);
                Owners[key] = this;
                next._disposed = 1;
                return true;
            }
        }

        // Link only unmodified, uniquely identified volume-only ducks. Permanent writes, manual
        // edits, mute changes and ambiguous PID-only sessions still supersede earlier ownership.
        internal void LinkPreviousDuck(string key, AppSessionAudioChange previous)
        {
            if (!_duck || !previous._duck) return;
            int current = Find(key);
            int prior = previous.Find(key);
            if (current < 0 || prior < 0) return;
            var before = previous._records[prior];
            var after = _records[current];
            float? expected = before.Progress == null ? before.AppliedVolume : before.Progress.Expected;
            if (before.ProcessId != after.ProcessId || expected == null || after.OriginalVolume == null ||
                Math.Abs(expected.Value - after.OriginalVolume.Value) > VolumeTolerance) return;
            (_previous ??= [with(StringComparer.OrdinalIgnoreCase)])[key] = previous;
        }

        // Called only under OwnershipLock. If the older duck ends first, pass its unducked
        // baseline to the next layer without touching audio. Otherwise reveal the prior owner.
        private bool Release(string key, RoutineAppSessionRestoreRecord record, bool restore)
        {
            if (!Owners.TryGetValue(key, out var owner)) return false;
            var previous = _previous?.GetValueOrDefault(key);
            if (ReferenceEquals(owner, this))
            {
                if (restore && previous != null)
                {
                    // Rearm the older layer only after the release has actually written its final
                    // frame. A manual change to the older level must not look like our own write.
                    var resume = new RoutineVolumeProgress(0) { Expected = null };
                    int previousIndex = previous.Find(key);
                    previous._records[previousIndex] = previous._records[previousIndex] with { Progress = resume };
                    _records[Find(key)] = record with { Resume = resume };
                    Owners[key] = previous;
                }
                else Owners.Remove(key);
                return true;
            }
            while (owner._previous != null && owner._previous.TryGetValue(key, out var older))
            {
                if (ReferenceEquals(older, this))
                {
                    if (restore)
                    {
                        int index = owner.Find(key);
                        owner._records[index] = owner._records[index] with { OriginalVolume = record.OriginalVolume };
                    }
                    if (restore && previous != null) owner._previous[key] = previous;
                    else owner._previous.Remove(key);
                    break;
                }
                owner = older;
            }
            return false;
        }

        public void Restore(RoutineRestoreReport? report = null)
        {
            using var ramps = new RoutineVolumeRamps(logger, report);
            Restore(ramps);
            if (!ramps.Play() && report != null) report.Failed++;
        }

        public void Restore(RoutineVolumeRamps ramps)
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            List<RoutineAppSessionRestoreRecord> owned;
            int superseded = 0;
            lock (OwnershipLock)
            {
                List<RoutineAppSessionRestoreRecord>? partial = null;
                for (int index = 0; index < _records.Count; index++)
                {
                    var record = _records[index];
                    string key = GetOwnershipKey(record.ProcessId, record.SessionInstanceId);
                    if (!Release(key, record, true)) superseded++;
                    else if (record.Progress is { ReturnedTo: float target } progress && target == record.OriginalVolume)
                    {
                        // The provisional return already wrote the final frame. Hand back the
                        // readback to any older duck without a second scan or volume write.
                        _records[index].Resume?.Expected = progress.Expected;
                    }
                    else
                    {
                        partial?.Add(_records[index]);
                        continue;
                    }
                    partial ??= _records.GetRange(0, index);
                }
                owned = partial ?? _records;
                _previous = null;
            }
            ramps.Report?.Superseded += superseded;
            if (owned.Count == 0) return;
            if (_audio != null) RestoreSnapshots(_audio, logger, owned, operationId, ramps.Report, ramps);
            else RestoreToSessions(_read!, owned, logger, operationId, ramps, ramps.Report);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (OwnershipLock)
            {
                foreach (var record in _records)
                    Release(GetOwnershipKey(record.ProcessId, record.SessionInstanceId), record, false);
                _previous = null;
            }
        }
    }
}
