using System.Runtime.InteropServices;
using AudioPilot.Constants;
using AudioPilot.Logging;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace AudioPilot.Services.Audio
{
    public partial class VolumeControlService
    {
        public SessionVolumeSnapshot CaptureSessionVolumes()
        {
            return CaptureSessionVolumesCore(
                () => _deviceEnumerator.GetDefaultPlaybackDevice(),
                () => _deviceEnumerator.GetDefaultRecordingDevice(),
                includeRecordingVolume: true,
                nameof(CaptureSessionVolumes));
        }

        public SessionVolumeSnapshot CaptureSessionVolumesWithLocalEnumerator(Role playbackRole, Role recordingRole, bool includeRecordingVolume = true)
        {
            using var localEnumerator = new MMDeviceEnumerator();

            return CaptureSessionVolumesCore(
                () => localEnumerator.GetDefaultAudioEndpoint(DataFlow.Render, playbackRole),
                () => localEnumerator.GetDefaultAudioEndpoint(DataFlow.Capture, recordingRole),
                includeRecordingVolume,
                nameof(CaptureSessionVolumesWithLocalEnumerator));
        }

        public SessionVolumeSnapshot CapturePlaybackSessionVolumesForDeviceId(string playbackDeviceId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(playbackDeviceId);
            using var localEnumerator = new MMDeviceEnumerator();
            return CaptureSessionVolumesCore(
                () => localEnumerator.GetDevice(playbackDeviceId),
                static () => null,
                includeRecordingVolume: false,
                nameof(CapturePlaybackSessionVolumesForDeviceId));
        }

        public SessionVolumeSnapshot CaptureRecordingEndpointVolumeForDeviceId(string recordingDeviceId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(recordingDeviceId);
            float? inputVolumePercent = null;
            using var localEnumerator = new MMDeviceEnumerator();
            using MMDevice? recordingDevice = localEnumerator.GetDevice(recordingDeviceId);
            if (recordingDevice != null &&
                AudioDeviceHelper.TryGetEndpointVolume(_logger, recordingDevice, out AudioEndpointVolume? recordingVolume, nameof(CaptureRecordingEndpointVolumeForDeviceId)))
            {
                inputVolumePercent = recordingVolume.MasterVolumeLevelScalar * 100f;
            }

            return new SessionVolumeSnapshot { InputVolumePercent = inputVolumePercent };
        }

        private SessionVolumeSnapshot CaptureSessionVolumesCore(
            Func<MMDevice?> getPlaybackDevice,
            Func<MMDevice?> getRecordingDevice,
            bool includeRecordingVolume,
            string operationName)
        {
            CleanupExpiredRetryStates();
            long capturedAt = VolumeCacheStore.GetMonotonicTimestampTicks();
            var byProcess = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
            var byPid = new Dictionary<uint, float>();
            var byName = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
            var wordIndex = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            float? outputVolumePercent = null;
            float? inputVolumePercent = null;
            float? systemSoundsVolumePercent = null;

            MMDevice? playbackDevice = null;
            MMDevice? recordingDevice = null;

            try
            {
                playbackDevice = getPlaybackDevice();
                if (playbackDevice == null)
                {
                    if (_logger.IsEnabled(LogLevel.Warning))
                        _logger.Warning("VolumeControlService", () => $"{AppConstants.Audio.LogEvents.Volume.CaptureSessionVolumesSkip} | reason=playback-device-unavailable");
                    return new SessionVolumeSnapshot
                    {
                        OutputVolumePercent = null,
                        InputVolumePercent = null,
                        SystemSoundsVolumePercent = null,
                        ByProcess = byProcess,
                        CapturedAtTimestampTicks = capturedAt,
                        ByPid = byPid,
                        ByName = byName,
                        WordIndex = wordIndex
                    };
                }

                if (AudioDeviceHelper.TryGetEndpointVolume(_logger, playbackDevice, out var playbackVolume, $"{operationName}:playback-endpoint"))
                {
                    try
                    {
                        outputVolumePercent = playbackVolume.MasterVolumeLevelScalar * 100f;
                    }
                    catch (COMException ex)
                    {
                        AudioDeviceHelper.LogComException(_logger, nameof(CaptureSessionVolumes), ex);
                    }
                }

                if (includeRecordingVolume)
                {
                    try
                    {
                        recordingDevice = getRecordingDevice();
                        if (recordingDevice != null &&
                            AudioDeviceHelper.TryGetEndpointVolume(_logger, recordingDevice, out var recordingVolume, $"{operationName}:recording-endpoint"))
                        {
                            inputVolumePercent = recordingVolume.MasterVolumeLevelScalar * 100f;
                        }
                    }
                    catch (COMException ex)
                    {
                        AudioDeviceHelper.LogComException(_logger, operationName, ex);
                    }
                }

                using AudioSessionManager sessionManager = playbackDevice.AudioSessionManager;
                using SessionCollection sessions = sessionManager.Sessions;
                int sessionCount = sessions.Count;

                byPid.EnsureCapacity(sessionCount);
                byName.EnsureCapacity(sessionCount);

                for (int i = 0; i < sessionCount; i++)
                {
                    AudioSessionControl? session = null;
                    try
                    {
                        session = sessions[i];
                    }
                    catch
                    {
                        continue;
                    }

                    if (session == null)
                        continue;

                    try
                    {
                        AudioSessionState state = session.State;
                        if (state == AudioSessionState.AudioSessionStateExpired)
                            continue;

                        bool isActive = state == AudioSessionState.AudioSessionStateActive;
                        uint pid = session.GetProcessID;

                        if (!AudioDeviceHelper.TryGetSessionVolume(_logger, session, out float vol))
                            continue;

                        float volPercent = vol * 100f;

                        if (pid == 0)
                        {
                            if (session.IsSystemSoundsSession && (!systemSoundsVolumePercent.HasValue || isActive))
                            {
                                systemSoundsVolumePercent = volPercent;
                            }
                        }
                        else if (isActive || !byPid.ContainsKey(pid))
                        {
                            byPid[pid] = volPercent;
                        }

                        string? name = session.DisplayName;
                        var cachedEntry = _lookupProcessInfo(pid);
                        if (string.IsNullOrWhiteSpace(name))
                        {
                            if (cachedEntry.HasValue)
                            {
                                if (!_isCacheEntryExpired(cachedEntry.Value.TimestampTicks))
                                {
                                    name = cachedEntry.Value.DisplayName ?? cachedEntry.Value.ProcessName;
                                }
                            }
                        }

                        if (pid != 0 && _processResolver.TryResolveProcessName(pid, out string processName))
                        {
                            string normalizedProc = VolumeCacheStore.NormalizeProcessIdentity(processName);
                            if (isActive || !byProcess.ContainsKey(normalizedProc))
                            {
                                byProcess[normalizedProc] = volPercent;
                            }
                        }

                        if (!string.IsNullOrWhiteSpace(name))
                        {
                            string normalizedAppName = _snapshotMatcher.NormalizeForMatching(name);
                            bool existed = byName.ContainsKey(normalizedAppName);
                            if (!existed || isActive)
                            {
                                byName[normalizedAppName] = volPercent;
                                if (!existed)
                                {
                                    VolumeSnapshotMatcher.IndexNormalizedWords(normalizedAppName, wordIndex);
                                }
                            }
                        }
                    }
                    catch (COMException ex)
                    {
                        _logger.Trace("VolumeControlService",
                            () => $"COM exception capturing session volume: {ex.HResult:X8}");
                    }
                    finally
                    {
                        try { session.Dispose(); }
                        catch (Exception ex) { _logger.Debug("VolumeControlService", () => $"session-control-release-failed | error={ex.GetType().Name}"); }
                    }
                }

                if (_logger.IsEnabled(LogLevel.Debug))
                    _logger.Debug("VolumeControlService",
                        () => $"{AppConstants.Audio.LogEvents.Volume.CaptureSessionVolumesComplete} | sessionCount={byPid.Count} output={outputVolumePercent}% input={inputVolumePercent}% systemSounds={systemSoundsVolumePercent}%");
            }
            catch (COMException ex)
            {
                AudioDeviceHelper.LogComException(_logger, operationName, ex);
            }
            catch (Exception ex)
            {
                AudioDeviceHelper.LogException(_logger, operationName, ex);
            }
            finally
            {
                playbackDevice?.Dispose();
                recordingDevice?.Dispose();
            }

            return new SessionVolumeSnapshot
            {
                OutputVolumePercent = outputVolumePercent,
                InputVolumePercent = inputVolumePercent,
                SystemSoundsVolumePercent = systemSoundsVolumePercent,
                ByProcess = byProcess,
                CapturedAtTimestampTicks = capturedAt,
                ByPid = byPid,
                ByName = byName,
                WordIndex = wordIndex
            };
        }
    }
}
