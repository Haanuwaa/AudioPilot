using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using AudioPilot.Logging;
using AudioPilot.Models;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace AudioPilot.Services.Audio
{
    [ExcludeFromCodeCoverage(Justification = "Hardware-dependent Core Audio session enumeration is exercised by opt-in integration and soak tests.")]
    internal sealed partial class AudioSessionSnapshotCollector(
        IAudioDeviceEnumerator deviceEnumerator,
        Logger logger,
        Func<DeviceCacheHelper?> deviceCacheAccessor,
        AudioSessionProcessCacheCoordinator processCacheCoordinator,
        AudioSessionRecentSnapshotCache recentSnapshotCache,
        Func<MMDevice?> getDefaultPlaybackDevice,
        Func<MMDevice?> getDefaultRecordingDevice,
        Func<Role> getPlaybackDetectionRole,
        Func<Role> getRecordingDetectionRole,
        Action<double, int> recordSnapshotMetric)
    {
        private const int SelectivePlaybackScanLimit = 6;
        private readonly IAudioDeviceEnumerator _deviceEnumerator = deviceEnumerator;
        private readonly Logger _logger = logger;
        private readonly Func<DeviceCacheHelper?> _deviceCacheAccessor = deviceCacheAccessor;
        private readonly AudioSessionProcessCacheCoordinator _processCacheCoordinator = processCacheCoordinator;
        private readonly AudioSessionRecentSnapshotCache _recentSnapshotCache = recentSnapshotCache;
        private readonly Func<MMDevice?> _getDefaultPlaybackDevice = getDefaultPlaybackDevice;
        private readonly Func<MMDevice?> _getDefaultRecordingDevice = getDefaultRecordingDevice;
        private readonly Func<Role> _getPlaybackDetectionRole = getPlaybackDetectionRole;
        private readonly Func<Role> _getRecordingDetectionRole = getRecordingDetectionRole;
        private readonly Action<double, int> _recordSnapshotMetric = recordSnapshotMetric;

        internal IReadOnlyList<AudioSessionSnapshot> Collect(AudioMixerMode mixerMode, CancellationToken cancellationToken)
        {
            long generation = _recentSnapshotCache.CaptureGeneration;
            return mixerMode == AudioMixerMode.Input
                ? CollectInputSnapshots(generation, cancellationToken)
                : CollectOutputSnapshots(generation, cancellationToken);
        }

        private IReadOnlyList<AudioSessionSnapshot> CollectOutputSnapshots(long generation, CancellationToken cancellationToken)
        {
            Role playbackDetectionRole = _getPlaybackDetectionRole();
            Role recordingDetectionRole = _getRecordingDetectionRole();
            var snapshotStopwatch = Stopwatch.StartNew();
            var allSessions = new List<AudioSessionSnapshot>(64);
            string currentPlaybackFingerprint = string.Empty;
            bool useSelectivePlaybackScan = false;
            HashSet<string> sessionBearingPlaybackDeviceIds = [with(StringComparer.OrdinalIgnoreCase)];
            IReadOnlySet<string>? preferredPlaybackDeviceIds = null;

            MMDevice? defaultDevice = null;
            string? defaultDeviceId = null;
            MMDevice? recordingDevice = null;
            List<MMDevice>? playbackDevices = null;

            try
            {
                if (_recentSnapshotCache.TryGetCachedPrimaryEndpointSnapshot(playbackDetectionRole, isPlayback: true, _deviceCacheAccessor, out var playbackEndpointSnapshot))
                {
                    defaultDeviceId = playbackEndpointSnapshot.DeviceId;
                    allSessions.Add(new AudioSessionSnapshot(
                        "Master Volume",
                        playbackEndpointSnapshot.VolumePercent,
                        playbackEndpointSnapshot.DeviceName,
                        null,
                        null,
                        null,
                        playbackEndpointSnapshot.IsMuted,
                        EndpointId: playbackEndpointSnapshot.DeviceId, EndpointRole: playbackDetectionRole, EndpointStableId: playbackEndpointSnapshot.StableId));
                }
                else
                {
                    defaultDevice = TryGetPrimaryPlaybackDeviceForSnapshot(playbackDetectionRole);
                    if (defaultDevice == null)
                    {
                        if (_logger.IsEnabled(LogLevel.Warning))
                        {
                            _logger.Warning("AudioSessionService", "No default playback device available");
                        }
                    }
                    else
                    {
                        try { defaultDeviceId = defaultDevice.ID; }
                        catch { }

                        if (AudioDeviceHelper.TryGetEndpointVolume(_logger, defaultDevice, out var masterVolume, "session-snapshot:playback-endpoint"))
                        {
                            float masterVolumePercent = masterVolume.MasterVolumeLevelScalar * 100f;
                            bool isPlaybackMuted = masterVolume.Mute;
                            string defaultDeviceName = ReadEndpointName(defaultDevice, true, playbackDetectionRole);
                            string? defaultStableId = AudioEndpointIdentity.TryGetStableId(defaultDevice);

                            allSessions.Add(new AudioSessionSnapshot(
                                "Master Volume",
                                masterVolumePercent,
                                defaultDeviceName,
                                null,
                                null,
                                null,
                                isPlaybackMuted,
                                EndpointId: defaultDevice.ID, EndpointRole: playbackDetectionRole, EndpointStableId: defaultStableId));

                            _recentSnapshotCache.UpdatePrimaryEndpointSnapshot(generation, isPlayback: true, defaultDevice.ID, defaultDeviceName, masterVolumePercent, isPlaybackMuted, defaultStableId);
                        }
                    }
                }

                try
                {
                    if (_recentSnapshotCache.TryGetCachedPrimaryEndpointSnapshot(recordingDetectionRole, isPlayback: false, _deviceCacheAccessor, out var recordingEndpointSnapshot))
                    {
                        allSessions.Add(new AudioSessionSnapshot(
                            "Microphone Volume",
                            recordingEndpointSnapshot.VolumePercent,
                            recordingEndpointSnapshot.DeviceName,
                            null,
                            null,
                            null,
                            recordingEndpointSnapshot.IsMuted,
                            EndpointId: recordingEndpointSnapshot.DeviceId, EndpointRole: recordingDetectionRole));
                    }
                    else
                    {
                        recordingDevice = TryGetPrimaryRecordingDeviceForSnapshot(recordingDetectionRole);
                        if (recordingDevice != null &&
                            AudioDeviceHelper.TryGetEndpointVolume(_logger, recordingDevice, out var micVolume, "session-snapshot:recording-endpoint"))
                        {
                            float micVolumePercent = micVolume.MasterVolumeLevelScalar * 100f;
                            bool isMicMuted = micVolume.Mute;
                            string recordingDeviceName = ReadEndpointName(recordingDevice, false, recordingDetectionRole);

                            allSessions.Add(new AudioSessionSnapshot(
                                "Microphone Volume",
                                micVolumePercent,
                                recordingDeviceName,
                                null,
                                null,
                                null,
                                isMicMuted,
                                EndpointId: recordingDevice.ID, EndpointRole: recordingDetectionRole));

                            _recentSnapshotCache.UpdatePrimaryEndpointSnapshot(generation, isPlayback: false, recordingDevice.ID, recordingDeviceName, micVolumePercent, isMicMuted);
                        }
                    }
                }
                catch (COMException ex)
                {
                    AudioDeviceHelper.LogComException(_logger, nameof(CollectOutputSnapshots), ex);
                }

                try
                {
                    using MMDeviceCollection allDevices = _deviceEnumerator.GetActivePlaybackDevices();
                    playbackDevices = AudioDeviceCollectionHelper.MaterializeDevicesStrict(allDevices);
                    currentPlaybackFingerprint = AudioDeviceCollectionHelper.BuildDeviceFingerprint(playbackDevices);
                }
                catch (Exception ex)
                {
                    _logger.Error("AudioSessionService",
                        "Failed to enumerate active playback devices",
                        nameof(CollectOutputSnapshots), ex);
                    defaultDevice ??= TryGetPrimaryPlaybackDeviceForSnapshot(playbackDetectionRole);
                    if (TryGetSystemSoundsSnapshot(defaultDevice, out AudioSessionSnapshot fallbackSystemSounds))
                    {
                        allSessions.Add(fallbackSystemSounds);
                    }
                    return allSessions;
                }

                AudioSessionRecentSnapshotCache.OutputSnapshotScanState scanState = _recentSnapshotCache.GetOutputScanState();
                useSelectivePlaybackScan = AudioSessionService.ShouldUseSelectivePlaybackDeviceScan(
                    currentPlaybackFingerprint,
                    scanState.PlaybackFingerprint,
                    scanState.SessionBearingPlaybackDeviceIds?.Count ?? 0,
                    scanState.SelectivePlaybackScanStreak,
                    SelectivePlaybackScanLimit);

                preferredPlaybackDeviceIds = useSelectivePlaybackScan && scanState.SessionBearingPlaybackDeviceIds != null
                    ? scanState.SessionBearingPlaybackDeviceIds
                    : null;

                if (playbackDevices.Count == 0)
                {
                    defaultDevice ??= TryGetPrimaryPlaybackDeviceForSnapshot(playbackDetectionRole);
                    if (TryGetSystemSoundsSnapshot(defaultDevice, out AudioSessionSnapshot emptyListSystemSounds))
                    {
                        allSessions.Add(emptyListSystemSounds);
                    }
                    return allSessions;
                }

                var sessionList = new List<AudioSessionSnapshot>(Math.Max(16, playbackDevices.Count * 4));
                var selectedSessions = new AudioSessionSnapshotAccumulator(sessionList);
                var windowPidMap = new AudioSessionService.DeferredWindowPidMap();
                bool defaultDeviceVisitedForSystemSounds = false;
                bool foundSystemSounds = false;
                int bestSystemSoundsScore = -1;
                AudioSessionSnapshot systemSoundsSnapshot = default;

                for (int deviceIndex = 0; deviceIndex < playbackDevices.Count; deviceIndex++)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        break;
                    }

                    MMDevice? device = playbackDevices[deviceIndex];
                    try
                    {
                        string? deviceId = null;
                        try
                        {
                            deviceId = device?.ID;
                        }
                        catch (Exception ex)
                        {
                            if (_logger.IsEnabled(LogLevel.Trace))
                            {
                                _logger.Trace("AudioSessionService", () => $"Failed to read playback device id at index {deviceIndex}: {ex.GetType().Name}");
                            }
                        }

                        if (useSelectivePlaybackScan &&
                            (string.IsNullOrWhiteSpace(deviceId) || preferredPlaybackDeviceIds == null || !preferredPlaybackDeviceIds.Contains(deviceId)))
                        {
                            continue;
                        }

                        if (device == null)
                        {
                            continue;
                        }

                        using AudioSessionManager sessionManager = device.AudioSessionManager;
                        using SessionCollection sessions = sessionManager.Sessions;
                        bool isDefaultPlaybackDevice = !string.IsNullOrWhiteSpace(defaultDeviceId)
                            && string.Equals(deviceId, defaultDeviceId, StringComparison.OrdinalIgnoreCase);
                        if (isDefaultPlaybackDevice)
                        {
                            defaultDeviceVisitedForSystemSounds = true;
                        }

                        int sessionCount = sessions.Count;
                        if (sessionCount == 0)
                        {
                            continue;
                        }

                        string deviceFriendlyName = ReadEndpointName(device, true, playbackDetectionRole);
                        bool deviceProducedSession = false;

                        for (int sessionIndex = 0; sessionIndex < sessionCount; sessionIndex++)
                        {
                            if (cancellationToken.IsCancellationRequested)
                            {
                                break;
                            }

                            AudioSessionControl? session = null;
                            try
                            {
                                session = sessions[sessionIndex];
                            }
                            catch (Exception ex)
                            {
                                if (_logger.IsEnabled(LogLevel.Trace))
                                {
                                    _logger.Trace("AudioSessionService", () => $"Failed to get session at index {sessionIndex}: {ex.GetType().Name}");
                                }

                                continue;
                            }

                            if (session == null)
                            {
                                continue;
                            }

                            try
                            {
                                AudioSessionState sessionState;
                                try
                                {
                                    sessionState = session.State;
                                }
                                catch (COMException)
                                {
                                    continue;
                                }

                                if (sessionState == AudioSessionState.AudioSessionStateExpired)
                                {
                                    continue;
                                }

                                if (isDefaultPlaybackDevice && TryUpdateSystemSoundsCandidate(session, sessionState, deviceFriendlyName, deviceId ?? string.Empty, ref bestSystemSoundsScore, ref systemSoundsSnapshot))
                                {
                                    foundSystemSounds = true;
                                }
                                else if (ProcessSnapshotSession(session, deviceFriendlyName, deviceId ?? string.Empty, windowPidMap, selectedSessions, includeSystemSounds: false, knownState: sessionState))
                                {
                                    deviceProducedSession = true;
                                }
                            }
                            finally
                            {
                                session.Dispose();
                            }
                        }

                        if (deviceProducedSession && !string.IsNullOrWhiteSpace(deviceId))
                        {
                            sessionBearingPlaybackDeviceIds.Add(deviceId);
                        }
                    }
                    catch (Exception ex)
                    {
                        if (_logger.IsEnabled(LogLevel.Trace))
                        {
                            _logger.Trace("AudioSessionService", () => $"Skipped playback device snapshot at index {deviceIndex}: {ex.GetType().Name}");
                        }
                    }
                    finally
                    {
                        playbackDevices[deviceIndex] = null!;
                        try
                        {
                            device?.Dispose();
                        }
                        catch (Exception ex)
                        {
                            if (_logger.IsEnabled(LogLevel.Trace))
                            {
                                _logger.Trace("AudioSessionService", () => $"Failed to dispose playback device snapshot: {ex.GetType().Name}");
                            }
                        }
                    }
                }

                if (foundSystemSounds)
                {
                    allSessions.Add(systemSoundsSnapshot);
                }
                else if (!defaultDeviceVisitedForSystemSounds)
                {
                    defaultDevice ??= TryGetPrimaryPlaybackDeviceForSnapshot(playbackDetectionRole);
                    if (TryGetSystemSoundsSnapshot(defaultDevice, out AudioSessionSnapshot unvisitedSystemSounds))
                    {
                        allSessions.Add(unvisitedSystemSounds);
                    }
                }

                DeduplicateSnapshotNames(sessionList);
                sessionList.Sort(static (a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
                allSessions.AddRange(sessionList);
            }
            finally
            {
                if (playbackDevices != null)
                {
                    AudioDeviceCollectionHelper.DisposeDevices(playbackDevices,
                        (_, ex) => _logger.Trace("AudioSessionService", () => $"Failed to dispose remaining playback device snapshot: {ex.GetType().Name}"));
                }
                defaultDevice?.Dispose();
                recordingDevice?.Dispose();

                snapshotStopwatch.Stop();
                _recordSnapshotMetric(snapshotStopwatch.Elapsed.TotalMilliseconds, allSessions.Count);
            }

            cancellationToken.ThrowIfCancellationRequested();

            return _recentSnapshotCache.UpdateRecentNoControlsSnapshot(
                generation,
                AudioMixerMode.Output,
                allSessions,
                currentPlaybackFingerprint,
                sessionBearingPlaybackDeviceIds,
                useSelectivePlaybackScan);
        }

        private IReadOnlyList<AudioSessionSnapshot> CollectInputSnapshots(long generation, CancellationToken cancellationToken)
        {
            Role playbackDetectionRole = _getPlaybackDetectionRole();
            Role recordingDetectionRole = _getRecordingDetectionRole();
            List<AudioSessionSnapshot> inputSessions = GetSharedMixerSnapshotsForRecordingMixer(generation, playbackDetectionRole, recordingDetectionRole);
            var selectedSessions = new AudioSessionSnapshotAccumulator(inputSessions);

            if (_deviceEnumerator is not AudioDeviceService audioDeviceService)
            {
                return inputSessions;
            }

            List<MMDevice> captureDevices;
            try
            {
                using MMDeviceCollection activeCaptureDevices = audioDeviceService.GetActiveCaptureDevices();
                captureDevices = AudioDeviceCollectionHelper.MaterializeDevices(activeCaptureDevices);
            }
            catch (Exception ex)
            {
                _logger.Error(
                    "AudioSessionService",
                    "Failed to enumerate active capture devices",
                    nameof(CollectInputSnapshots),
                    ex);
                return inputSessions;
            }

            if (captureDevices.Count == 0)
            {
                return inputSessions;
            }

            var windowPidMap = new AudioSessionService.DeferredWindowPidMap();
            try
            {
                for (int deviceIndex = 0; deviceIndex < captureDevices.Count; deviceIndex++)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        break;
                    }

                    MMDevice? device = captureDevices[deviceIndex];
                    try
                    {
                        if (device == null)
                        {
                            continue;
                        }

                        using AudioSessionManager sessionManager = device.AudioSessionManager;
                        using SessionCollection sessions = sessionManager.Sessions;
                        int sessionCount = sessions.Count;
                        if (sessionCount == 0)
                        {
                            continue;
                        }

                        string deviceFriendlyName = ReadEndpointName(device, false, recordingDetectionRole);
                        string captureDeviceId = device.ID;
                        for (int sessionIndex = 0; sessionIndex < sessionCount; sessionIndex++)
                        {
                            if (cancellationToken.IsCancellationRequested)
                            {
                                break;
                            }

                            AudioSessionControl? session = null;
                            try
                            {
                                session = sessions[sessionIndex];
                            }
                            catch (Exception ex)
                            {
                                if (_logger.IsEnabled(LogLevel.Trace))
                                {
                                    _logger.Trace("AudioSessionService", () => $"Failed to get capture session at index {sessionIndex}: {ex.GetType().Name}");
                                }

                                continue;
                            }

                            if (session == null)
                            {
                                continue;
                            }

                            try
                            {
                                ProcessSnapshotSession(session, deviceFriendlyName, captureDeviceId, windowPidMap, selectedSessions, includeSystemSounds: false);
                            }
                            finally
                            {
                                session.Dispose();
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        if (_logger.IsEnabled(LogLevel.Trace))
                        {
                            _logger.Trace("AudioSessionService", () => $"Skipped capture device snapshot at index {deviceIndex}: {ex.GetType().Name}");
                        }
                    }
                    finally
                    {
                        captureDevices[deviceIndex] = null!;
                        try { device?.Dispose(); }
                        catch (Exception ex)
                        {
                            if (_logger.IsEnabled(LogLevel.Trace))
                            {
                                _logger.Trace("AudioSessionService", () => $"Failed to dispose capture device snapshot: {ex.GetType().Name}");
                            }
                        }
                    }
                }
            }
            finally
            {
                AudioDeviceCollectionHelper.DisposeDevices(captureDevices,
                    (_, ex) => _logger.Trace("AudioSessionService", () => $"Failed to dispose remaining capture device snapshot: {ex.GetType().Name}"));
            }

            cancellationToken.ThrowIfCancellationRequested();

            return _recentSnapshotCache.UpdateRecentNoControlsSnapshot(generation, AudioMixerMode.Input, inputSessions);
        }

        private List<AudioSessionSnapshot> GetSharedMixerSnapshotsForRecordingMixer(long generation, Role playbackDetectionRole, Role recordingDetectionRole)
        {
            var sharedSessions = new List<AudioSessionSnapshot>(3);
            MMDevice? playbackDevice = null;
            MMDevice? recordingDevice = null;

            try
            {
                if (_recentSnapshotCache.TryGetCachedPrimaryEndpointSnapshot(playbackDetectionRole, isPlayback: true, _deviceCacheAccessor, out var playbackEndpointSnapshot))
                {
                    sharedSessions.Add(new AudioSessionSnapshot(
                        "Master Volume",
                        playbackEndpointSnapshot.VolumePercent,
                        playbackEndpointSnapshot.DeviceName,
                        null,
                        null,
                        null,
                        playbackEndpointSnapshot.IsMuted,
                        EndpointId: playbackEndpointSnapshot.DeviceId, EndpointRole: playbackDetectionRole, EndpointStableId: playbackEndpointSnapshot.StableId));
                }
                else
                {
                    playbackDevice = TryGetPrimaryPlaybackDeviceForSnapshot(playbackDetectionRole);
                    if (playbackDevice != null &&
                        AudioDeviceHelper.TryGetEndpointVolume(_logger, playbackDevice, out var masterVolume, "session-snapshot:recording-shared-playback-endpoint"))
                    {
                        float masterVolumePercent = masterVolume.MasterVolumeLevelScalar * 100f;
                        bool isPlaybackMuted = masterVolume.Mute;
                        string playbackDeviceName = ReadEndpointName(playbackDevice, true, playbackDetectionRole);
                        string? playbackStableId = AudioEndpointIdentity.TryGetStableId(playbackDevice);

                        sharedSessions.Add(new AudioSessionSnapshot(
                            "Master Volume",
                            masterVolumePercent,
                            playbackDeviceName,
                            null,
                            null,
                            null,
                            isPlaybackMuted,
                            EndpointId: playbackDevice.ID, EndpointRole: playbackDetectionRole, EndpointStableId: playbackStableId));

                        _recentSnapshotCache.UpdatePrimaryEndpointSnapshot(generation, isPlayback: true, playbackDevice.ID, playbackDeviceName, masterVolumePercent, isPlaybackMuted, playbackStableId);
                    }
                }

                try
                {
                    if (_recentSnapshotCache.TryGetCachedPrimaryEndpointSnapshot(recordingDetectionRole, isPlayback: false, _deviceCacheAccessor, out var recordingEndpointSnapshot))
                    {
                        sharedSessions.Add(new AudioSessionSnapshot(
                            "Microphone Volume",
                            recordingEndpointSnapshot.VolumePercent,
                            recordingEndpointSnapshot.DeviceName,
                            null,
                            null,
                            null,
                            recordingEndpointSnapshot.IsMuted,
                            EndpointId: recordingEndpointSnapshot.DeviceId, EndpointRole: recordingDetectionRole));
                    }
                    else
                    {
                        recordingDevice = TryGetPrimaryRecordingDeviceForSnapshot(recordingDetectionRole);
                        if (recordingDevice != null &&
                            AudioDeviceHelper.TryGetEndpointVolume(_logger, recordingDevice, out var micVolume, "session-snapshot:recording-shared-capture-endpoint"))
                        {
                            float micVolumePercent = micVolume.MasterVolumeLevelScalar * 100f;
                            bool isMicMuted = micVolume.Mute;
                            string recordingDeviceName = ReadEndpointName(recordingDevice, false, recordingDetectionRole);

                            sharedSessions.Add(new AudioSessionSnapshot(
                                "Microphone Volume",
                                micVolumePercent,
                                recordingDeviceName,
                                null,
                                null,
                                null,
                                isMicMuted,
                                EndpointId: recordingDevice.ID, EndpointRole: recordingDetectionRole));

                            _recentSnapshotCache.UpdatePrimaryEndpointSnapshot(generation, isPlayback: false, recordingDevice.ID, recordingDeviceName, micVolumePercent, isMicMuted);
                        }
                    }
                }
                catch (COMException ex)
                {
                    AudioDeviceHelper.LogComException(_logger, nameof(GetSharedMixerSnapshotsForRecordingMixer), ex);
                }

                playbackDevice ??= TryGetPrimaryPlaybackDeviceForSnapshot(playbackDetectionRole);
                if (TryGetSystemSoundsSnapshot(playbackDevice, out AudioSessionSnapshot systemSoundsSnapshot))
                {
                    sharedSessions.Add(systemSoundsSnapshot);
                }
            }
            finally
            {
                playbackDevice?.Dispose();
                recordingDevice?.Dispose();
            }

            return sharedSessions;
        }

        private string ReadEndpointName(MMDevice device, bool playback, Role role)
        {
            try { return _deviceCacheAccessor()?.GetEndpointNameWithoutRefresh(playback, role, device.ID) ?? device.FriendlyName; }
            catch (Exception ex)
            {
                _logger.Debug("AudioSessionSnapshotCollector", () => $"endpoint-name-read-failed | error={ex.GetType().Name}");
                return string.Empty;
            }
        }

        private bool TryUpdateSystemSoundsCandidate(
            AudioSessionControl session,
            AudioSessionState state,
            string deviceFriendlyName,
            string endpointId,
            ref int bestCandidateScore,
            ref AudioSessionSnapshot snapshot)
        {
            try
            {
                if (state == AudioSessionState.AudioSessionStateExpired || !session.IsSystemSoundsSession)
                {
                    return false;
                }

                if (!AudioDeviceHelper.TryGetValidatedSessionVolumeAndMute(_logger, session, out float volume, out bool muted))
                {
                    return false;
                }

                int candidateScore = state == AudioSessionState.AudioSessionStateActive ? 2 : 1;
                if (candidateScore <= bestCandidateScore)
                {
                    return true;
                }

                snapshot = new AudioSessionSnapshot(
                    "System Sounds",
                    volume * 100f,
                    deviceFriendlyName,
                    "System",
                    null,
                    0,
                    muted,
                    TryGetSessionInstanceId(session),
                    endpointId);
                bestCandidateScore = candidateScore;
                return true;
            }
            catch (COMException ex)
            {
                if (_logger.IsEnabled(LogLevel.Trace))
                {
                    _logger.Trace("AudioSessionService", () => $"COM exception processing system-sounds snapshot: {ex.HResult:X8}");
                }

                return false;
            }
            catch (Exception ex)
            {
                if (_logger.IsEnabled(LogLevel.Trace))
                {
                    _logger.Trace("AudioSessionService", () => $"Failed to inspect system-sounds session: {ex.GetType().Name}");
                }

                return false;
            }
        }

        private bool TryGetSystemSoundsSnapshot(MMDevice? playbackDevice, out AudioSessionSnapshot snapshot)
        {
            snapshot = default;

            if (playbackDevice == null)
            {
                return false;
            }

            string deviceFriendlyName;
            string endpointId;
            try
            {
                deviceFriendlyName = playbackDevice.FriendlyName;
                endpointId = playbackDevice.ID;
            }
            catch
            {
                deviceFriendlyName = string.Empty;
                endpointId = string.Empty;
            }

            AudioSessionManager sessionManager;
            try
            {
                sessionManager = playbackDevice.AudioSessionManager;
            }
            catch (Exception ex)
            {
                if (_logger.IsEnabled(LogLevel.Trace))
                {
                    _logger.Trace("AudioSessionService", () => $"Failed to enumerate system-sounds session collection: {ex.GetType().Name}");
                }

                return false;
            }

            SessionCollection sessions;
            try
            {
                sessions = sessionManager.Sessions;
            }
            catch (Exception ex)
            {
                sessionManager.Dispose();
                if (_logger.IsEnabled(LogLevel.Trace))
                {
                    _logger.Trace("AudioSessionService", () => $"Failed to enumerate system-sounds session collection: {ex.GetType().Name}");
                }

                return false;
            }

            using AudioSessionManager ownedSessionManager = sessionManager;
            using SessionCollection ownedSessions = sessions;

            bool foundCandidate = false;
            int bestCandidateScore = -1;

            for (int index = 0; index < sessions.Count; index++)
            {
                AudioSessionControl? session = null;
                try
                {
                    session = sessions[index];
                    if (session == null)
                    {
                        continue;
                    }

                    AudioSessionState state = session.State;
                    if (state == AudioSessionState.AudioSessionStateExpired || !session.IsSystemSoundsSession)
                    {
                        continue;
                    }

                    if (!AudioDeviceHelper.TryGetSessionVolumeAndMute(_logger, session, out float volume, out bool muted))
                    {
                        continue;
                    }

                    int candidateScore = state == AudioSessionState.AudioSessionStateActive ? 2 : 1;
                    if (candidateScore <= bestCandidateScore)
                    {
                        continue;
                    }

                    snapshot = new AudioSessionSnapshot(
                        "System Sounds",
                        volume * 100f,
                        deviceFriendlyName,
                        "System",
                        null,
                        0,
                        muted,
                        TryGetSessionInstanceId(session),
                        endpointId);
                    bestCandidateScore = candidateScore;
                    foundCandidate = true;
                }
                catch (COMException ex)
                {
                    if (_logger.IsEnabled(LogLevel.Trace))
                    {
                        _logger.Trace("AudioSessionService", () => $"COM exception processing system-sounds snapshot: {ex.HResult:X8}");
                    }
                }
                catch (Exception ex)
                {
                    if (_logger.IsEnabled(LogLevel.Trace))
                    {
                        _logger.Trace("AudioSessionService", () => $"Failed to inspect system-sounds session at index {index}: {ex.GetType().Name}");
                    }
                }
                finally
                {
                    session?.Dispose();
                }
            }

            return foundCandidate;
        }

        private bool ProcessSnapshotSession(
            AudioSessionControl session,
            string deviceFriendlyName,
            string endpointId,
            AudioSessionService.DeferredWindowPidMap windowPidMap,
            AudioSessionSnapshotAccumulator selectedSessions,
            bool includeSystemSounds = true,
            AudioSessionState? knownState = null)
        {
            try
            {
                AudioSessionState state = knownState ?? session.State;
                if (state == AudioSessionState.AudioSessionStateExpired)
                {
                    return false;
                }

                uint processId = session.GetProcessID;
                if (AudioSessionProcessCacheCoordinator.ShouldSkipSelfSession(processId, Environment.ProcessId) ||
                    (processId == 0 && !includeSystemSounds))
                {
                    return false;
                }

                if (!AudioDeviceHelper.TryGetValidatedSessionVolumeAndMute(_logger, session, out float volume, out bool sessionMuted))
                {
                    return false;
                }

                AudioSessionSnapshot snapshot;
                if (processId == 0)
                {
                    snapshot = new AudioSessionSnapshot(
                        "System Sounds", volume * 100f, deviceFriendlyName, "System", null, 0,
                        sessionMuted, TryGetSessionInstanceId(session), endpointId);
                }
                else
                {
                    if (!_processCacheCoordinator.TryGetSessionProcessMetadata(processId, session, windowPidMap, out var processMetadata))
                    {
                        return false;
                    }

                    snapshot = new AudioSessionSnapshot(
                        processMetadata.DisplayName,
                        volume * 100f,
                        deviceFriendlyName,
                        processMetadata.ProcessName,
                        processMetadata.MainWindowTitle,
                        processId,
                        sessionMuted,
                        TryGetSessionInstanceId(session),
                        endpointId);
                }

                return selectedSessions.Add(snapshot, state);
            }
            catch (COMException ex)
            {
                _logger.Trace("AudioSessionService",
                    () => $"COM exception processing snapshot session: {ex.HResult:X8}");
                return false;
            }
        }

        private static string TryGetSessionInstanceId(AudioSessionControl session)
        {
            try
            {
                string? instanceId = session.GetSessionInstanceIdentifier;
                if (!string.IsNullOrWhiteSpace(instanceId))
                {
                    return instanceId;
                }
            }
            catch
            {
            }

            try
            {
                return session.GetSessionIdentifier ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private MMDevice? TryGetPrimaryPlaybackDeviceForSnapshot(Role detectionRole)
        {
            DeviceCacheHelper? deviceCache = _deviceCacheAccessor();
            if (deviceCache != null)
            {
                try
                {
                    var cachedDevice = deviceCache.GetPlaybackDevice(detectionRole);
                    if (cachedDevice != null)
                    {
                        return cachedDevice;
                    }
                }
                catch (Exception ex)
                {
                    if (_logger.IsEnabled(LogLevel.Trace))
                    {
                        _logger.Trace("AudioSessionService", () => $"Primary playback cache lookup failed: {ex.GetType().Name}");
                    }
                }
            }

            return _getDefaultPlaybackDevice();
        }

        private MMDevice? TryGetPrimaryRecordingDeviceForSnapshot(Role detectionRole)
        {
            DeviceCacheHelper? deviceCache = _deviceCacheAccessor();
            if (deviceCache != null)
            {
                try
                {
                    var cachedDevice = deviceCache.GetRecordingDevice(detectionRole);
                    if (cachedDevice != null)
                    {
                        return cachedDevice;
                    }
                }
                catch (Exception ex)
                {
                    if (_logger.IsEnabled(LogLevel.Trace))
                    {
                        _logger.Trace("AudioSessionService", () => $"Primary recording cache lookup failed: {ex.GetType().Name}");
                    }
                }
            }

            return _getDefaultRecordingDevice();
        }

        internal static void DeduplicateSnapshotNames(List<AudioSessionSnapshot> sessions)
        {
            if (sessions.Count <= 1) return;
            string[] names = AudioSessionNameDisambiguator.GetUniqueNames(sessions,
                static session => session.DisplayName,
                static session => session.ProcessName,
                static session => session.MainWindowTitle);
            for (int index = 0; index < sessions.Count; index++)
            {
                if (!string.Equals(sessions[index].DisplayName, names[index], StringComparison.Ordinal))
                    sessions[index] = sessions[index] with { DisplayName = names[index] };
            }
        }
    }
}
