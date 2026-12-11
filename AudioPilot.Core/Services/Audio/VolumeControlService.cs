using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using AudioPilot.Constants;
using AudioPilot.Logging;
using AudioPilot.Models;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace AudioPilot.Services.Audio
{
    public sealed class SessionVolumeSnapshot
    {
        public float? MasterVolumePercent { get; init; }
        public float? MicVolumePercent { get; init; }
        public float? SystemSoundsVolumePercent { get; init; }
        public Dictionary<uint, float> ByPid { get; init; } = [];
        public Dictionary<string, float> ByProcess { get; init; } = [with(StringComparer.OrdinalIgnoreCase)];
        internal long CapturedAtTimestampTicks { get; init; } = VolumeCacheStore.GetMonotonicTimestampTicks();
        public Dictionary<string, float> ByName { get; init; } = [with(StringComparer.OrdinalIgnoreCase)];
        public Dictionary<string, HashSet<string>> WordIndex { get; init; } = [with(StringComparer.OrdinalIgnoreCase)];
        public DateTime SnapshotTime { get; init; } = DateTime.UtcNow;
    }

    public partial class VolumeControlService : IDisposable
    {
        internal readonly record struct PendingSessionRestore(
            SessionVolumeSnapshot Snapshot,
            string TargetDeviceId,
            DateTime ExpiresAtUtc);

        internal readonly record struct PendingSessionRestoreResolution(
            SessionVolumeSnapshot? Snapshot,
            bool ShouldClearPending);

        internal readonly record struct SessionVolumeApplicationCandidate(
            uint Pid,
            string? DisplayName,
            string? ProcessName,
            float CurrentVolumePercent,
            bool IsSystemSounds = false);

        internal enum SessionVolumeApplicationAction
        {
            None,
            Skip,
            Apply,
        }

        internal readonly record struct SessionVolumeApplicationPlan(
            SessionVolumeApplicationAction Action,
            string? SessionLabel,
            string? MatchMethod,
            float? CurrentVolumePercent,
            float? TargetVolumePercent,
            bool ShouldTraceFuzzyMatch);

        private readonly IAudioDeviceEnumerator _deviceEnumerator;
        private readonly Logger _logger;
        private readonly AudioDeviceSessionProcessResolver _processResolver;
        private readonly ConcurrentDictionary<string, string> _normalizedNameCache = new(StringComparer.Ordinal);
        private readonly ConcurrentBag<HashSet<string>> _wordSetPool = [];
        private readonly TimeSpan _retryStateTtl = TimeSpan.FromMinutes(AppConstants.Timing.RetryStateTtlMinutes);
        private readonly TimeSpan _volumeCacheTtl = TimeSpan.FromMinutes(AppConstants.Timing.VolumeCacheTtlMinutes);
        private const int MaxVolumeCacheEntries = AppConstants.Limits.MaxVolumeCacheEntries;
        private const int MaxNormalizedNameCacheEntries = AppConstants.Limits.MaxNormalizedVolumeNameCacheEntries;
        private readonly Func<uint, (string ProcessName, string? DisplayName, string? MainWindowTitle, long TimestampTicks)?> _lookupProcessInfo;
        private readonly Func<long, bool> _isCacheEntryExpired;
        private readonly VolumeSnapshotMatcher _snapshotMatcher;
        private readonly VolumeRetryStateTracker _retryStateTracker;
        private readonly VolumeCacheStore _cacheStore;
        private readonly Lock _pendingRestoreLock = new();
        private PendingSessionRestore? _pendingRestore;
        private long _pendingRestoreGeneration;
        private bool _postSwitchRestorationActive;
        private ITimer? _pendingRestoreTimer;
        private DateTime _pendingRestoreExpiresAtUtc;
        private readonly TimeProvider _timeProvider;
        internal event Action? PostSwitchRestorationChanged;
        private static readonly TimeSpan s_pendingRestoreTtl = TimeSpan.FromSeconds(AppConstants.Timing.PendingRestoreTtlSeconds);
        private static readonly TimeSpan s_pidFallbackFreshness = TimeSpan.FromSeconds(AppConstants.Timing.PidFallbackFreshnessSeconds);
        private const int MaxSessionApplyFailureDetails = 3;
        private volatile bool _disposed;
        private long _volumeChoiceRevision;

        public VolumeControlService(
            IAudioDeviceEnumerator deviceEnumerator,
            Func<uint, (string ProcessName, string? DisplayName, string? MainWindowTitle, long TimestampTicks)?> lookupProcessInfo,
            Func<long, bool> isCacheEntryExpired,
            TimeProvider? timeProvider = null)
        {
            _timeProvider = timeProvider ?? TimeProvider.System;
            _deviceEnumerator = deviceEnumerator;
            _lookupProcessInfo = lookupProcessInfo;
            _isCacheEntryExpired = isCacheEntryExpired;
            _logger = Logger.Instance;
            _processResolver = new AudioDeviceSessionProcessResolver(_logger, lookupProcessInfo, isCacheEntryExpired);
            _snapshotMatcher = new VolumeSnapshotMatcher(
                _logger,
                _normalizedNameCache,
                _wordSetPool,
                MaxNormalizedNameCacheEntries,
                s_pidFallbackFreshness);
            _retryStateTracker = new VolumeRetryStateTracker(
                _retryStateTtl,
                TimeSpan.FromSeconds(AppConstants.Timing.CircuitBreakerCooldownSeconds));
            _cacheStore = new VolumeCacheStore(
                _logger,
                _normalizedNameCache,
                _snapshotMatcher.NormalizeForMatching,
                _volumeCacheTtl,
                MaxVolumeCacheEntries,
                MaxNormalizedNameCacheEntries);
            _logger.Info("VolumeControlService", "service-init");
        }

        /// <summary>
        /// Restores playback sessions only; capture-session volume can change a shared microphone level.
        /// </summary>
        public void ApplySavedVolume(AudioSessionControl session, string processName, string displayName, AudioMixerMode mixerMode, string endpointId)
        {
            if (session == null || _disposed || mixerMode != AudioMixerMode.Output) return;

            long revision = Volatile.Read(ref _volumeChoiceRevision);
            string lookupName = displayName;
            uint pid;
            try { pid = session.GetProcessID; }
            catch { return; }
            SessionVolumeSnapshot? pendingSnapshot = GetPendingSnapshotForPlaybackDeviceId(endpointId, _timeProvider.GetUtcNow().UtcDateTime);
            float? savedVolume = ResolvePlaybackRestoreVolume(pendingSnapshot, pid, processName, displayName);

            if (savedVolume.HasValue)
            {
                try
                {
                    if (AudioDeviceHelper.TryGetSessionVolume(_logger, session, out float currentVol))
                    {
                        float currentVolPercent = currentVol * 100f;
                        if (Math.Abs(currentVolPercent - savedVolume.Value) > 0.05f &&
                            revision == Volatile.Read(ref _volumeChoiceRevision) && !_disposed)
                        {
                            if (AudioDeviceHelper.TrySetSessionVolume(_logger, session, savedVolume.Value / 100f))
                            {
                                if (_logger.IsEnabled(LogLevel.Info))
                                {
                                    _logger.Info("VolumeControlService", () => $"{AppConstants.Audio.LogEvents.Volume.RestoreSavedVolumeSuccess} | mode={mixerMode} endpoint={LogPrivacy.Id(endpointId)} displayName={LogPrivacy.Session(lookupName)} processName={LogPrivacy.Process(processName)} targetVolume={savedVolume.Value:F0}%");
                                }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.Error("VolumeControlService", () => $"{AppConstants.Audio.LogEvents.Volume.RestoreSavedVolumeFailed} | displayName={LogPrivacy.Session(lookupName)} processName={LogPrivacy.Process(processName)}", nameof(ApplySavedVolume), ex);
                }
            }
        }

        internal bool IsPostSwitchRestorationActive
        {
            get { lock (_pendingRestoreLock) return !_disposed && _postSwitchRestorationActive; }
        }

        /// <summary>Invalidates older session restoration and bounds discovery while the new switch is in flight.</summary>
        internal long BeginPostSwitchRestoration(bool preserveAudioLevels)
        {
            long generation;
            lock (_pendingRestoreLock)
            {
                generation = ++_pendingRestoreGeneration;
                _pendingRestore = null;
                _postSwitchRestorationActive = preserveAudioLevels && !_disposed;
                _pendingRestoreExpiresAtUtc = _timeProvider.GetUtcNow().UtcDateTime.Add(s_pendingRestoreTtl);
                _pendingRestoreTimer?.Dispose();
                _pendingRestoreTimer = _postSwitchRestorationActive
                    ? _timeProvider.CreateTimer(_ => EndPostSwitchRestoration(generation), null, s_pendingRestoreTtl, Timeout.InfiniteTimeSpan)
                    : null;
                Interlocked.Increment(ref _volumeChoiceRevision);
            }
            NotifyPostSwitchRestorationChanged();
            return generation;
        }

        internal void EndPostSwitchRestoration(long generation)
        {
            lock (_pendingRestoreLock)
            {
                if (generation != _pendingRestoreGeneration || !_postSwitchRestorationActive) return;
                _postSwitchRestorationActive = false;
                _pendingRestore = null;
                _pendingRestoreTimer?.Dispose();
                _pendingRestoreTimer = null;
                Interlocked.Increment(ref _volumeChoiceRevision);
            }
            NotifyPostSwitchRestorationChanged();
        }

        internal bool RegisterPostSwitchSnapshot(SessionVolumeSnapshot snapshot, string targetDeviceId, long generation)
        {
            bool hasSessions = !string.IsNullOrWhiteSpace(targetDeviceId) &&
                (snapshot.ByProcess.Count != 0 || snapshot.ByPid.Count != 0 || snapshot.ByName.Count != 0);
            lock (_pendingRestoreLock)
            {
                if (_disposed || generation != _pendingRestoreGeneration || !_postSwitchRestorationActive) return false;
                if (hasSessions)
                {
                    _pendingRestore = new(snapshot, targetDeviceId, _pendingRestoreExpiresAtUtc);
                }
                else
                {
                    _pendingRestore = null;
                    _postSwitchRestorationActive = false;
                    _pendingRestoreTimer?.Dispose();
                    _pendingRestoreTimer = null;
                }
                Interlocked.Increment(ref _volumeChoiceRevision);
            }
            NotifyPostSwitchRestorationChanged();
            return hasSessions;
        }

        private void NotifyPostSwitchRestorationChanged()
        {
            try { PostSwitchRestorationChanged?.Invoke(); }
            catch (Exception ex) { _logger.Warning("VolumeControlService", "post-switch-monitoring-update-failed", nameof(NotifyPostSwitchRestorationChanged), ex); }
        }

        internal float? ResolvePlaybackRestoreVolume(SessionVolumeSnapshot? snapshot, uint pid, string? processName, string? displayName)
        {
            float? cached = _cacheStore.TryGetApplicationVolume(processName, displayName, out long updatedAt);
            if (snapshot == null || (cached.HasValue && updatedAt > snapshot.CapturedAtTimestampTicks)) return cached;
            if (TryResolveSnapshotTarget(snapshot, pid,
                _snapshotMatcher.NormalizeForMatching(displayName ?? string.Empty),
                VolumeCacheStore.NormalizeProcessIdentity(processName), null, out float target, out _)) return target;
            return cached;
        }

        internal SessionVolumeSnapshot? GetPendingSnapshotForPlaybackDeviceId(string? currentPlaybackDeviceId, DateTime nowUtc)
        {
            lock (_pendingRestoreLock)
            {
                PendingSessionRestoreResolution resolution = ResolvePendingSnapshotForPlaybackDevice(
                    _pendingRestore,
                    currentPlaybackDeviceId,
                    nowUtc);

                if (resolution.ShouldClearPending)
                {
                    _pendingRestore = null;
                }

                return resolution.Snapshot;
            }
        }

        internal static PendingSessionRestoreResolution ResolvePendingSnapshotForPlaybackDevice(
            PendingSessionRestore? pending,
            string? currentPlaybackDeviceId,
            DateTime nowUtc)
        {
            if (!pending.HasValue)
            {
                return new PendingSessionRestoreResolution(null, ShouldClearPending: false);
            }

            if (nowUtc > pending.Value.ExpiresAtUtc)
            {
                return new PendingSessionRestoreResolution(null, ShouldClearPending: true);
            }

            if (string.IsNullOrWhiteSpace(currentPlaybackDeviceId) ||
                !string.Equals(currentPlaybackDeviceId, pending.Value.TargetDeviceId, StringComparison.OrdinalIgnoreCase))
            {
                return new PendingSessionRestoreResolution(null, ShouldClearPending: false);
            }

            return new PendingSessionRestoreResolution(pending.Value.Snapshot, ShouldClearPending: false);
        }

        internal static string BuildSessionApplyFailureDetail(
            string? displayName,
            uint pid,
            string? matchMethod,
            float? currentVolume,
            float? targetVolume,
            string reason)
        {
            string method = string.IsNullOrWhiteSpace(matchMethod) ? "unknown" : matchMethod;
            string current = currentVolume.HasValue ? $"{currentVolume.Value:F1}%" : "unknown";
            string target = targetVolume.HasValue ? $"{targetVolume.Value:F1}%" : "unknown";
            return $"session={LogPrivacy.Session(displayName ?? pid.ToString())} pid={LogPrivacy.Id(pid.ToString(System.Globalization.CultureInfo.InvariantCulture))} method={method} current={current} target={target} reason={reason}";
        }

        internal static string BuildSessionApplyFailureSummary(IReadOnlyList<string> failureDetails, int suppressedFailureCount)
        {
            if (failureDetails.Count == 0 && suppressedFailureCount <= 0)
            {
                return "failureDetails=none";
            }

            string detailText = failureDetails.Count == 0
                ? "none"
                : string.Join(" || ", failureDetails);
            return $"failureDetails={detailText} suppressedFailureDetails={suppressedFailureCount}";
        }

        internal SessionVolumeApplicationPlan BuildSessionVolumeApplicationPlan(
            SessionVolumeSnapshot snapshot,
            SessionVolumeApplicationCandidate candidate)
        {
            ArgumentNullException.ThrowIfNull(snapshot);

            string? sessionLabel = candidate.DisplayName ?? candidate.ProcessName;
            string normalizedDisplayName = string.IsNullOrWhiteSpace(candidate.DisplayName)
                ? string.Empty
                : _snapshotMatcher.NormalizeForMatching(candidate.DisplayName);
            string normalizedProcessName = string.IsNullOrWhiteSpace(candidate.ProcessName)
                ? string.Empty
                : VolumeCacheStore.NormalizeProcessIdentity(candidate.ProcessName);

            if (candidate.IsSystemSounds || candidate.Pid == 0)
            {
                if (!snapshot.SystemSoundsVolumePercent.HasValue)
                {
                    return new SessionVolumeApplicationPlan(
                        SessionVolumeApplicationAction.None,
                        sessionLabel,
                        MatchMethod: null,
                        candidate.CurrentVolumePercent,
                        TargetVolumePercent: null,
                        ShouldTraceFuzzyMatch: false);
                }
                sessionLabel ??= "System Sounds";

                float targetVolume = snapshot.SystemSoundsVolumePercent.Value;
                bool requiresApply = Math.Abs(candidate.CurrentVolumePercent - targetVolume) > 0.05f;
                return new SessionVolumeApplicationPlan(
                    requiresApply ? SessionVolumeApplicationAction.Apply : SessionVolumeApplicationAction.Skip,
                    sessionLabel,
                    "SystemSounds",
                    candidate.CurrentVolumePercent,
                    targetVolume,
                    ShouldTraceFuzzyMatch: false);
            }

            float? newerChoice = _cacheStore.TryGetApplicationVolume(candidate.ProcessName, candidate.DisplayName, out long updatedAt);
            if (newerChoice.HasValue && updatedAt > snapshot.CapturedAtTimestampTicks)
            {
                return new SessionVolumeApplicationPlan(
                    Math.Abs(candidate.CurrentVolumePercent - newerChoice.Value) > 0.05f
                        ? SessionVolumeApplicationAction.Apply : SessionVolumeApplicationAction.Skip,
                    sessionLabel, "NewerChoice", candidate.CurrentVolumePercent, newerChoice.Value, false);
            }

            if (TryResolveSnapshotTarget(
                snapshot,
                candidate.Pid,
                normalizedDisplayName,
                normalizedProcessName,
                nowUtc: null,
                out float resolvedVolume,
                out string resolvedMethod))
            {
                bool requiresApply = Math.Abs(candidate.CurrentVolumePercent - resolvedVolume) > 0.05f;
                return new SessionVolumeApplicationPlan(
                    requiresApply ? SessionVolumeApplicationAction.Apply : SessionVolumeApplicationAction.Skip,
                    sessionLabel,
                    resolvedMethod,
                    candidate.CurrentVolumePercent,
                    resolvedVolume,
                    ShouldTraceFuzzyMatch: resolvedMethod.StartsWith("Fuzzy", StringComparison.OrdinalIgnoreCase));
            }

            return new SessionVolumeApplicationPlan(
                SessionVolumeApplicationAction.None,
                sessionLabel,
                MatchMethod: null,
                candidate.CurrentVolumePercent,
                TargetVolumePercent: null,
                ShouldTraceFuzzyMatch: false);
        }

        public void UpdateSessionVolume(string displayName, string? processName, float volume, AudioMixerMode mixerMode = AudioMixerMode.Output)
        {
            if (_disposed || mixerMode != AudioMixerMode.Output) return;
            _cacheStore.UpdateCache(displayName, processName, volume);
            Interlocked.Increment(ref _volumeChoiceRevision);
        }

        /// <summary>
        /// Resolves the best target volume for a session from a captured snapshot.
        /// </summary>
        /// <remarks>
        /// Exact process-name matching takes precedence over fresh PID and display-name fallbacks.
        /// Ambiguous fuzzy matches and stale PID-only matches are rejected.
        /// </remarks>
        internal bool TryResolveSnapshotTarget(
            SessionVolumeSnapshot snapshot,
            uint pid,
            string? normalizedDisplayName,
            string? normalizedProcessName,
            DateTime? nowUtc,
            out float targetVolume,
            out string matchMethod)
        {
            return _snapshotMatcher.TryResolveSnapshotTarget(
                snapshot,
                pid,
                normalizedDisplayName,
                normalizedProcessName,
                nowUtc,
                out targetVolume,
                out matchMethod);
        }

        public Task ApplySessionVolumesSimpleAsync(
            SessionVolumeSnapshot snapshot,
            string targetDeviceId,
            string? recordingDeviceId,
            Func<bool> shouldContinue,
            bool applyMasterVolume = true,
            bool applyMicVolume = true,
            Func<bool>? canRestoreMasterVolume = null,
            decimal? maxMasterVolumePercent = null,
            int? stereoBalancePercent = null,
            IReadOnlySet<string>? excludedProcessIdentities = null)
        {
            try
            {
                ApplySessionVolumesSimple(
                    snapshot,
                    targetDeviceId,
                    recordingDeviceId,
                    shouldContinue,
                    applyMasterVolume,
                    applyMicVolume,
                    canRestoreMasterVolume,
                    maxMasterVolumePercent,
                    stereoBalancePercent,
                    excludedProcessIdentities);
                return Task.CompletedTask;
            }
            catch (Exception ex)
            {
                return Task.FromException(ex);
            }
        }

        private void ApplySessionVolumesSimple(
            SessionVolumeSnapshot snapshot,
            string targetDeviceId,
            string? recordingDeviceId,
            Func<bool> shouldContinue,
            bool applyMasterVolume,
            bool applyMicVolume,
            Func<bool>? canRestoreMasterVolume,
            decimal? maxMasterVolumePercent,
            int? stereoBalancePercent,
            IReadOnlySet<string>? excludedProcessIdentities)
        {
            CleanupExpiredRetryStates();
            if ((!applyMasterVolume || !snapshot.MasterVolumePercent.HasValue) && (!applyMicVolume || !snapshot.MicVolumePercent.HasValue) &&
                !snapshot.SystemSoundsVolumePercent.HasValue &&
                snapshot.ByProcess.Count == 0 &&
                snapshot.ByPid.Count == 0 && snapshot.ByName.Count == 0)
            {
                if (_logger.IsEnabled(LogLevel.Debug))
                    _logger.Debug("VolumeControlService", () => $"{AppConstants.Audio.LogEvents.Volume.ApplySessionVolumesSimpleSkip} | reason=empty-snapshot");
                return;
            }

            if (!shouldContinue() || _retryStateTracker.IsCircuitOpen(targetDeviceId))
            {
                return;
            }

            ComThreadingHelper.ThrowIfComInitializationFailed(nameof(ApplySessionVolumesSimpleAsync));
            using var enumerator = new MMDeviceEnumerator();
            MMDevice? playbackDevice = TryAcquireActivePlaybackDevice(enumerator, targetDeviceId);
            if (playbackDevice == null)
            {
                return;
            }

            MMDevice? recordingDevice = null;
            bool operationSuccess = false;

            try
            {
                var telemetry = new SessionApplyTelemetry(Math.Max(1, AppConstants.Timing.VolumeSessionTraceLogEveryN));

                if (!shouldContinue()) return;
                bool masterApplied = applyMasterVolume && snapshot.MasterVolumePercent.HasValue
                    && TryApplyMasterVolume(playbackDevice, snapshot.MasterVolumePercent.Value, canRestoreMasterVolume, maxMasterVolumePercent, stereoBalancePercent, ref telemetry);

                if (!shouldContinue()) return;
                bool micApplied = applyMicVolume && snapshot.MicVolumePercent.HasValue && !string.IsNullOrEmpty(recordingDeviceId)
                    && TryApplyRecordingVolume(enumerator, recordingDeviceId, snapshot.MicVolumePercent.Value, out recordingDevice, ref telemetry);

                if (!ApplyPlaybackSessions(playbackDevice, snapshot, shouldContinue, excludedProcessIdentities, ref telemetry))
                {
                    return;
                }

                operationSuccess = true;
                LogSessionApplySummary(snapshot, masterApplied, micApplied, ref telemetry);
            }
            catch (COMException ex)
            {
                AudioDeviceHelper.LogComException(_logger, nameof(ApplySessionVolumesSimpleAsync), ex);
            }
            catch (Exception ex)
            {
                AudioDeviceHelper.LogException(_logger, nameof(ApplySessionVolumesSimpleAsync), ex);
            }
            finally
            {
                if (operationSuccess && playbackDevice != null)
                {
                    _retryStateTracker.Reset(playbackDevice.ID);
                }
                playbackDevice?.Dispose();
                recordingDevice?.Dispose();
            }
        }

        private MMDevice? TryAcquireActivePlaybackDevice(MMDeviceEnumerator enumerator, string targetDeviceId)
        {
            MMDevice? playbackDevice = null;
            try
            {
                playbackDevice = enumerator.GetDevice(targetDeviceId);
                if (playbackDevice == null || playbackDevice.State != DeviceState.Active || playbackDevice.DataFlow != DataFlow.Render)
                {
                    playbackDevice?.Dispose();
                    if (_logger.IsEnabled(LogLevel.Warning))
                        _logger.Warning("VolumeControlService", () => $"{AppConstants.Audio.LogEvents.Volume.ApplySessionVolumesSimpleSkip} | reason=playback-device-unavailable");
                    return null;
                }
                return playbackDevice;
            }
            catch (Exception ex)
            {
                playbackDevice?.Dispose();
                _logger.Debug("VolumeControlService", () => $"{AppConstants.Audio.LogEvents.Volume.ApplySessionVolumesSimpleSkip} | reason=target-unavailable exception={ex.GetType().Name}");
                return null;
            }
        }

        private bool TryApplyMasterVolume(
            MMDevice playbackDevice,
            float snapshotMasterPercent,
            Func<bool>? canRestoreMasterVolume,
            decimal? maxMasterVolumePercent,
            int? stereoBalancePercent,
            ref SessionApplyTelemetry telemetry)
        {
            if (!AudioDeviceHelper.TryGetEndpointVolume(_logger, playbackDevice, out var playbackVolume, "apply-session-volumes-simple:playback-endpoint"))
            {
                return false;
            }

            try
            {
                float currentMaster = playbackVolume.MasterVolumeLevelScalar * 100f;
                float targetMaster = OutputVolumeCapPolicy.ClampPercent(snapshotMasterPercent, maxMasterVolumePercent);

                if (canRestoreMasterVolume?.Invoke() == false)
                {
                    telemetry.SessionsSkipped++;
                    return false;
                }

                if (Math.Abs(currentMaster - targetMaster) > 0.05f)
                {
                    uint? speakerMask = stereoBalancePercent is int sb && sb != 0
                        ? AudioEndpointIdentity.TryGetPhysicalSpeakerMask(playbackDevice)
                        : null;
                    bool wasMuted = playbackVolume.Mute;
                    OutputStereoBalancePolicy.ApplyMasterVolumeWithBalance(
                        playbackVolume,
                        Math.Clamp(targetMaster / 100f, 0f, 1f),
                        stereoBalancePercent,
                        speakerMask);
                    if (wasMuted && !playbackVolume.Mute)
                    {
                        playbackVolume.Mute = true;
                    }
                    if (_logger.IsEnabled(LogLevel.Trace))
                        _logger.Trace("VolumeControlService",
                            () => $"Master volume updated: {currentMaster:F1}% -> {targetMaster:F1}%");
                    return true;
                }

                telemetry.SessionsSkipped++;
                if (_logger.IsEnabled(LogLevel.Trace))
                    _logger.Trace("VolumeControlService",
                        () => $"Master volume already matches: {currentMaster:F1}% (skipped)");
                return true;
            }
            catch (COMException ex)
            {
                AudioDeviceHelper.LogComException(_logger, nameof(ApplySessionVolumesSimpleAsync), ex);
                _retryStateTracker.RecordFailure(playbackDevice.ID);
                throw;
            }
        }

        private bool TryApplyRecordingVolume(
            MMDeviceEnumerator enumerator,
            string recordingDeviceId,
            float targetMicPercent,
            out MMDevice? recordingDevice,
            ref SessionApplyTelemetry telemetry)
        {
            recordingDevice = null;
            try
            {
                recordingDevice = enumerator.GetDevice(recordingDeviceId);
                if (recordingDevice == null ||
                    !AudioDeviceHelper.TryGetEndpointVolume(_logger, recordingDevice, out var recordingVolume, "apply-session-volumes-simple:recording-endpoint"))
                {
                    return false;
                }

                float currentMic = recordingVolume.MasterVolumeLevelScalar * 100f;
                if (Math.Abs(currentMic - targetMicPercent) > 0.05f)
                {
                    bool wasMuted = recordingVolume.Mute;
                    recordingVolume.MasterVolumeLevelScalar = Math.Clamp(targetMicPercent / 100f, 0f, 1f);
                    if (wasMuted && !recordingVolume.Mute)
                    {
                        recordingVolume.Mute = true;
                    }
                    if (_logger.IsEnabled(LogLevel.Trace))
                        _logger.Trace("VolumeControlService",
                            () => $"Mic volume updated: {currentMic:F1}% -> {targetMicPercent:F1}%");
                    return true;
                }

                telemetry.SessionsSkipped++;
                if (_logger.IsEnabled(LogLevel.Trace))
                    _logger.Trace("VolumeControlService",
                        () => $"Mic volume already matches: {currentMic:F1}% (skipped)");
                return true;
            }
            catch (COMException ex)
            {
                AudioDeviceHelper.LogComException(_logger, nameof(ApplySessionVolumesSimpleAsync), ex);
                if (recordingDevice != null)
                {
                    _retryStateTracker.RecordFailure(recordingDevice.ID);
                }
                throw;
            }
        }

        private bool ApplyPlaybackSessions(
            MMDevice playbackDevice,
            SessionVolumeSnapshot snapshot,
            Func<bool> shouldContinue,
            IReadOnlySet<string>? excludedProcessIdentities,
            ref SessionApplyTelemetry telemetry)
        {
            using AudioSessionManager sessionManager = playbackDevice.AudioSessionManager;
            using SessionCollection sessions = sessionManager.Sessions;
            int sessionCount = sessions.Count;

            if (_logger.IsEnabled(LogLevel.Trace))
                _logger.Trace("VolumeControlService", () => $"{AppConstants.Audio.LogEvents.Volume.ApplySessionVolumesSimpleScan} | sessionCount={sessionCount}");

            for (int i = 0; i < sessionCount; i++)
            {
                if (!shouldContinue()) return false;
                AudioSessionControl? session = null;
                try
                {
                    session = sessions[i];
                }
                catch
                {
                    continue;
                }

                if (session == null) continue;

                try
                {
                    ApplySinglePlaybackSession(session, snapshot, excludedProcessIdentities, ref telemetry);
                }
                finally
                {
                    try { session.Dispose(); }
                    catch (Exception ex) { _logger.Debug("VolumeControlService", () => $"session-control-release-failed | error={ex.GetType().Name}"); }
                }
            }

            return true;
        }

        private void ApplySinglePlaybackSession(
            AudioSessionControl session,
            SessionVolumeSnapshot snapshot,
            IReadOnlySet<string>? excludedProcessIdentities,
            ref SessionApplyTelemetry telemetry)
        {
            uint pid = 0;
            float? targetVol = null;
            string? matchMethod = null;
            string? sessionLabel = null;

            try
            {
                AudioSessionState sessionState;
                try
                {
                    sessionState = session.State;
                    pid = session.GetProcessID;
                }
                catch (Exception ex)
                {
                    _logger.Trace("AudioDeviceService", () => $"IsSessionValid failed: {ex.GetType().Name}");
                    return;
                }
                if (sessionState == AudioSessionState.AudioSessionStateExpired) return;

                if (pid == 0)
                {
                    ApplySystemSoundsSession(session, snapshot, ref telemetry);
                    return;
                }

                string? displayName = session.DisplayName;
                string? normalizedProcessName = null;
                sessionLabel = displayName;

                long choiceRevision = Volatile.Read(ref _volumeChoiceRevision);
                if (_processResolver.TryResolveProcessName(pid, out string executableName))
                {
                    normalizedProcessName = VolumeCacheStore.NormalizeProcessIdentity(executableName);
                    sessionLabel ??= executableName;
                }
                if (excludedProcessIdentities != null
                    && normalizedProcessName != null
                    && excludedProcessIdentities.Contains(normalizedProcessName))
                {
                    telemetry.SessionsSkipped++;
                    return;
                }

                SessionVolumeApplicationPlan sessionPlan = BuildSessionVolumeApplicationPlan(
                    snapshot,
                    new SessionVolumeApplicationCandidate(
                        pid,
                        displayName,
                        normalizedProcessName,
                        session.SimpleAudioVolume.Volume * 100f));

                targetVol = sessionPlan.TargetVolumePercent;
                matchMethod = sessionPlan.MatchMethod;

                if (sessionPlan.ShouldTraceFuzzyMatch &&
                    _logger.IsEnabled(LogLevel.Trace) &&
                    telemetry.ShouldLogDetailedSessionTrace())
                {
                    _logger.Trace("VolumeControlService",
                        () => $"{AppConstants.Audio.LogEvents.Volume.FuzzyMatchSession} | session={LogPrivacy.Session(displayName)} method={sessionPlan.MatchMethod}");
                }

                if (choiceRevision != Volatile.Read(ref _volumeChoiceRevision))
                {
                    telemetry.SessionsSkipped++;
                    return;
                }

                if (sessionPlan.Action == SessionVolumeApplicationAction.Apply)
                {
                    float currentSessionVol = sessionPlan.CurrentVolumePercent!.Value;
                    if (AudioDeviceHelper.TrySetValidatedSessionVolume(_logger, session, sessionPlan.TargetVolumePercent!.Value / 100f))
                    {
                        telemetry.SessionsApplied++;
                        if (_logger.IsEnabled(LogLevel.Trace) && telemetry.ShouldLogDetailedSessionTrace())
                        {
                            _logger.Trace("VolumeControlService",
                                () => $"{AppConstants.Audio.LogEvents.Volume.SessionVolumeApply} | method={matchMethod} session={LogPrivacy.Session(displayName ?? pid.ToString())} from={currentSessionVol:F1}% to={sessionPlan.TargetVolumePercent.Value:F1}%");
                        }
                    }
                    else
                    {
                        telemetry.RecordFailure(sessionLabel, pid, matchMethod, currentSessionVol, sessionPlan.TargetVolumePercent, reason: "set-failed");
                    }
                }
                else if (sessionPlan.Action == SessionVolumeApplicationAction.Skip)
                {
                    telemetry.SessionsSkipped++;
                    if (_logger.IsEnabled(LogLevel.Trace) && telemetry.ShouldLogDetailedSessionTrace())
                    {
                        _logger.Trace("VolumeControlService",
                            () => $"{AppConstants.Audio.LogEvents.Volume.SessionVolumeSkip} | method={matchMethod} session={LogPrivacy.Session(session.DisplayName ?? pid.ToString())} volume={sessionPlan.CurrentVolumePercent:F1}");
                    }
                }
            }
            catch (COMException ex)
            {
                telemetry.RecordFailure(sessionLabel, pid, matchMethod, currentVolume: null, targetVolume: targetVol, reason: $"com:{ex.HResult:X8}");
                _logger.Trace("VolumeControlService",
                    () => $"COM exception applying session volume: {ex.HResult:X8}");
            }
        }

        private void ApplySystemSoundsSession(
            AudioSessionControl session,
            SessionVolumeSnapshot snapshot,
            ref SessionApplyTelemetry telemetry)
        {
            if (!session.IsSystemSoundsSession || !snapshot.SystemSoundsVolumePercent.HasValue || telemetry.SystemSoundsApplied)
            {
                return;
            }

            float currentSystemSounds = session.SimpleAudioVolume.Volume * 100f;
            SessionVolumeApplicationPlan systemPlan = BuildSessionVolumeApplicationPlan(
                snapshot,
                new SessionVolumeApplicationCandidate(
                    0,
                    DisplayName: "System Sounds",
                    ProcessName: "System",
                    currentSystemSounds,
                    IsSystemSounds: true));

            if (systemPlan.Action == SessionVolumeApplicationAction.Apply)
            {
                if (AudioDeviceHelper.TrySetValidatedSessionVolume(_logger, session, systemPlan.TargetVolumePercent!.Value / 100f))
                {
                    telemetry.SystemSoundsApplied = true;
                    telemetry.SessionsApplied++;
                    if (_logger.IsEnabled(LogLevel.Trace))
                        _logger.Trace("VolumeControlService",
                            () => $"System Sounds volume updated: {currentSystemSounds:F1}% -> {systemPlan.TargetVolumePercent.Value:F1}%");
                }
                else
                {
                    telemetry.RecordFailure(
                        displayName: "System Sounds",
                        pid: 0,
                        matchMethod: systemPlan.MatchMethod,
                        currentVolume: currentSystemSounds,
                        targetVolume: systemPlan.TargetVolumePercent,
                        reason: "set-failed");
                }
            }
            else if (systemPlan.Action == SessionVolumeApplicationAction.Skip)
            {
                telemetry.SystemSoundsApplied = true;
                telemetry.SessionsSkipped++;
                if (_logger.IsEnabled(LogLevel.Trace))
                    _logger.Trace("VolumeControlService",
                        () => $"System Sounds volume already matches: {currentSystemSounds:F1}% (skipped)");
            }
        }

        private void LogSessionApplySummary(
            SessionVolumeSnapshot snapshot,
            bool masterApplied,
            bool micApplied,
            ref SessionApplyTelemetry telemetry)
        {
            if (telemetry.SessionApplyFailures > 0 && _logger.IsEnabled(LogLevel.Warning))
            {
                int failures = telemetry.SessionApplyFailures;
                int applied = telemetry.SessionsApplied;
                int skipped = telemetry.SessionsSkipped;
                string summary = BuildSessionApplyFailureSummary(telemetry.FailureDetails, telemetry.SuppressedFailureDetails);
                _logger.Warning(
                    "VolumeControlService",
                    () => $"apply-session-volumes-simple-partial-failure | sessionApplyFailures={failures} sessionsApplied={applied} sessionsSkipped={skipped} {summary}");
            }

            if (_logger.IsEnabled(LogLevel.Debug))
            {
                bool systemSoundsApplied = telemetry.SystemSoundsApplied;
                int applied = telemetry.SessionsApplied;
                int skipped = telemetry.SessionsSkipped;
                int failures = telemetry.SessionApplyFailures;
                int suppressed = telemetry.DetailedSessionTraceSuppressed;
                _logger.Debug("VolumeControlService",
                    () => $"{AppConstants.Audio.LogEvents.Volume.ApplySessionVolumesSimpleComplete} | masterApplied={masterApplied} micApplied={micApplied} systemSoundsApplied={systemSoundsApplied} sessionsApplied={applied} snapshotPidCount={snapshot.ByPid.Count} sessionsSkipped={skipped} sessionApplyFailures={failures} detailedTraceSuppressed={suppressed}");
            }
        }

        private struct SessionApplyTelemetry(int traceInterval)
        {
            public bool SystemSoundsApplied;
            public int SessionsApplied;
            public int SessionsSkipped;
            public int SessionApplyFailures;
            public int SuppressedFailureDetails;
            public int DetailedSessionTraceEvents;
            public int DetailedSessionTraceSuppressed;
            public readonly List<string> FailureDetails = [];

            public void RecordFailure(
                string? displayName,
                uint pid,
                string? matchMethod,
                float? currentVolume,
                float? targetVolume,
                string reason)
            {
                SessionApplyFailures++;
                if (FailureDetails.Count < MaxSessionApplyFailureDetails)
                {
                    FailureDetails.Add(BuildSessionApplyFailureDetail(
                        displayName, pid, matchMethod, currentVolume, targetVolume, reason));
                }
                else
                {
                    SuppressedFailureDetails++;
                }
            }

            public bool ShouldLogDetailedSessionTrace()
            {
                DetailedSessionTraceEvents++;
                bool shouldLog = DetailedSessionTraceEvents == 1 || (DetailedSessionTraceEvents % traceInterval) == 0;
                if (!shouldLog) DetailedSessionTraceSuppressed++;
                return shouldLog;
            }
        }

        internal void CleanupExpiredRetryStates()
        {
            _ = _retryStateTracker.CleanupExpiredStates();
            int expiredEntries = _cacheStore.CleanupExpiredEntries();

            if (expiredEntries > 0 && _logger.IsEnabled(LogLevel.Debug))
            {
                _logger.Debug("VolumeControlService", () => $"{AppConstants.Audio.LogEvents.Volume.CleanupCacheComplete} | expiredVolumeEntries={expiredEntries}");
            }
        }

        public void Dispose()
        {
            lock (_pendingRestoreLock)
            {
                if (_disposed) return;
                _disposed = true;
                _postSwitchRestorationActive = false;
                _pendingRestore = null;
                _pendingRestoreTimer?.Dispose();
                _pendingRestoreTimer = null;
                Interlocked.Increment(ref _volumeChoiceRevision);
            }
            NotifyPostSwitchRestorationChanged();

            if (_logger.IsEnabled(LogLevel.Info))
                _logger.Info("VolumeControlService", "dispose-start");

            _retryStateTracker.Clear();
            _cacheStore.Clear();

            GC.SuppressFinalize(this);
        }
    }
}
