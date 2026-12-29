using System.Runtime.InteropServices;
using AudioPilot.Logging;
using AudioPilot.Models;
using NAudio.CoreAudioApi;
using NDeviceState = NAudio.CoreAudioApi.DeviceState;
using NRole = NAudio.CoreAudioApi.Role;

namespace AudioPilot.Services.Audio
{
    internal sealed class AudioDeviceEndpointQueryHelper(
        MMDeviceEnumerator enumerator,
        ReaderWriterLockSlim enumeratorLock,
        Logger logger,
        Func<bool> isDisposed,
        Func<NRole[]> getConfiguredOutputRolesSnapshot,
        Func<NRole[]> getConfiguredInputRolesSnapshot,
        Action<string, Func<string>> logDebugWithCooldown)
    {
        private readonly MMDeviceEnumerator _enumerator = enumerator;
        private readonly ReaderWriterLockSlim _enumeratorLock = enumeratorLock;
        private readonly Logger _logger = logger;
        private readonly Func<bool> _isDisposed = isDisposed;
        private readonly Func<NRole[]> _getConfiguredOutputRolesSnapshot = getConfiguredOutputRolesSnapshot;
        private readonly Func<NRole[]> _getConfiguredInputRolesSnapshot = getConfiguredInputRolesSnapshot;
        private readonly Action<string, Func<string>> _logDebugWithCooldown = logDebugWithCooldown;

        internal AudioStatusSnapshot GetAudioStatus(bool includeEndpointDetails = true, CancellationToken cancellationToken = default)
        {
            _enumeratorLock.EnterReadLock();
            try
            {
                ObjectDisposedException.ThrowIf(_isDisposed(), typeof(AudioDeviceService));
                return CaptureAudioStatus(
                    () => ReadEndpointStatus(DataFlow.Render, AudioDeviceService.ResolveDetectionRole(_getConfiguredOutputRolesSnapshot(), NRole.Multimedia), includeEndpointDetails),
                    () => ReadEndpointStatus(DataFlow.Capture, AudioDeviceService.ResolveDetectionRole(_getConfiguredInputRolesSnapshot(), NRole.Console), includeEndpointDetails),
                    (target, ex) => _logger.Warning("AudioDeviceService", $"audio-status-read-failed | target={target} error={ex.GetType().Name} hresult=0x{ex.HResult:X8}"),
                    cancellationToken);
            }
            finally
            {
                _enumeratorLock.ExitReadLock();
            }
        }

        private AudioEndpointStatus ReadEndpointStatus(DataFlow flow, NRole role, bool includeEndpointDetails)
        {
            using MMDevice? device = _enumerator.GetDefaultAudioEndpoint(flow, role);
            if (device == null)
            {
                return new(AudioEndpointStatusKind.NoDevice);
            }

            if (!includeEndpointDetails)
                return new(device.State == NDeviceState.Active ? AudioEndpointStatusKind.Available : AudioEndpointStatusKind.NoDevice);

            string name = device.FriendlyName;
            float? volumePercent = null;
            bool? muted = null;
            if (AudioDeviceHelper.TryGetEndpointVolume(_logger, device, out AudioEndpointVolume? endpointVolume, $"audio-status:{flow}"))
            {
                try
                {
                    float percent = endpointVolume.MasterVolumeLevelScalar * 100f;
                    if (float.IsFinite(percent))
                    {
                        volumePercent = Math.Clamp(percent, 0f, 100f);
                    }
                }
                catch (Exception ex)
                {
                    _logger.Trace("AudioDeviceService", $"audio-status-volume-read-failed | flow={flow} error={ex.GetType().Name}");
                }

                try
                {
                    muted = endpointVolume.Mute;
                }
                catch (Exception ex)
                {
                    _logger.Trace("AudioDeviceService", $"audio-status-mute-read-failed | flow={flow} error={ex.GetType().Name}");
                }
            }
            return new(AudioEndpointStatusKind.Available, name, volumePercent, muted);
        }

        /// <summary>Reads endpoints independently so a missing or failing device cannot conceal the other endpoint's state.</summary>
        internal static AudioStatusSnapshot CaptureAudioStatus(
            Func<AudioEndpointStatus> readOutput,
            Func<AudioEndpointStatus> readInput,
            Action<string, Exception> reportFailure,
            CancellationToken cancellationToken = default)
        {
            return new(Read(readOutput, "output"), Read(readInput, "input"));

            AudioEndpointStatus Read(Func<AudioEndpointStatus> read, string target)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    return read();
                }
                catch (COMException ex) when (ex.HResult == unchecked((int)0x80070490))
                {
                    return new(AudioEndpointStatusKind.NoDevice);
                }
                catch (Exception ex)
                {
                    reportFailure(target, ex);
                    return new(AudioEndpointStatusKind.Unavailable);
                }
            }
        }

        internal MMDeviceCollection GetActivePlaybackDevices()
        {
            _enumeratorLock.EnterReadLock();
            try
            {
                ObjectDisposedException.ThrowIf(_isDisposed(), typeof(AudioDeviceService));

                MMDeviceCollection devices = _enumerator.EnumerateAudioEndPoints(DataFlow.Render, NDeviceState.Active);
                _logDebugWithCooldown("EnumeratePlaybackDevices", () => $"Enumerated {devices.Count} active playback devices");
                return devices;
            }
            catch (COMException ex)
            {
                AudioDeviceHelper.LogComException(_logger, nameof(GetActivePlaybackDevices), ex);
                throw;
            }
            catch (Exception ex)
            {
                AudioDeviceHelper.LogException(_logger, nameof(GetActivePlaybackDevices), ex);
                throw;
            }
            finally
            {
                _enumeratorLock.ExitReadLock();
            }
        }

        internal IReadOnlyList<MMDevice> GetPlaybackDevicesById(IReadOnlyCollection<string> deviceIds)
        {
            if (deviceIds == null || deviceIds.Count == 0)
            {
                return [];
            }

            _enumeratorLock.EnterReadLock();
            try
            {
                ObjectDisposedException.ThrowIf(_isDisposed(), typeof(AudioDeviceService));

                List<MMDevice> devices = AudioDevicePlaybackDeviceLookupHelper.ResolveActivePlaybackDevicesById(
                    deviceIds,
                    _enumerator.GetDevice,
                    static device => device.DataFlow == DataFlow.Render,
                    static device => device.State == NDeviceState.Active,
                    static device => device.Dispose(),
                    ex => AudioDeviceHelper.LogComException(_logger, nameof(GetPlaybackDevicesById), ex),
                    ex => AudioDeviceHelper.LogException(_logger, nameof(GetPlaybackDevicesById), ex));

                _logDebugWithCooldown("GetPlaybackDevicesById", () => $"Materialized {devices.Count} playback devices by id");
                return devices;
            }
            finally
            {
                _enumeratorLock.ExitReadLock();
            }
        }

        internal MMDeviceCollection GetActiveCaptureDevices()
        {
            _enumeratorLock.EnterReadLock();
            try
            {
                ObjectDisposedException.ThrowIf(_isDisposed(), typeof(AudioDeviceService));

                MMDeviceCollection devices = _enumerator.EnumerateAudioEndPoints(DataFlow.Capture, NDeviceState.Active);
                _logDebugWithCooldown("EnumerateCaptureDevices", () => $"Enumerated {devices.Count} active capture devices");
                return devices;
            }
            catch (COMException ex)
            {
                AudioDeviceHelper.LogComException(_logger, nameof(GetActiveCaptureDevices), ex);
                throw;
            }
            catch (Exception ex)
            {
                AudioDeviceHelper.LogException(_logger, nameof(GetActiveCaptureDevices), ex);
                throw;
            }
            finally
            {
                _enumeratorLock.ExitReadLock();
            }
        }

        internal MMDevice GetDefaultPlaybackDevice(NRole? role = null)
        {
            _enumeratorLock.EnterReadLock();
            try
            {
                ObjectDisposedException.ThrowIf(_isDisposed(), typeof(AudioDeviceService));
                NRole detectionRole = role ?? AudioDeviceService.ResolveDetectionRole(_getConfiguredOutputRolesSnapshot(), NRole.Multimedia);
                return _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, detectionRole);
            }
            catch (COMException ex)
            {
                AudioDeviceHelper.LogComException(_logger, nameof(GetDefaultPlaybackDevice), ex);
                throw new InvalidOperationException("Unable to retrieve default playback device", ex);
            }
            catch (Exception ex)
            {
                AudioDeviceHelper.LogException(_logger, nameof(GetDefaultPlaybackDevice), ex);
                throw new InvalidOperationException("Unable to retrieve default playback device", ex);
            }
            finally
            {
                _enumeratorLock.ExitReadLock();
            }
        }

        internal MMDevice? TryGetDefaultPlaybackDevice(NRole? role = null)
        {
            if (!TryEnterEnumeratorReadLock())
            {
                return null;
            }

            try
            {
                try
                {
                    NRole detectionRole = role ?? AudioDeviceService.ResolveDetectionRole(_getConfiguredOutputRolesSnapshot(), NRole.Multimedia);
                    return _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, detectionRole);
                }
                catch (COMException ex) when (ex.HResult == unchecked((int)0x80070490))
                {
                    _logger.Trace("AudioDeviceService", "No playback device available (expected in some scenarios)");
                    return null;
                }
            }
            catch (COMException ex)
            {
                AudioDeviceHelper.LogComException(_logger, nameof(TryGetDefaultPlaybackDevice), ex);
                return null;
            }
            catch (Exception ex)
            {
                AudioDeviceHelper.LogException(_logger, nameof(TryGetDefaultPlaybackDevice), ex);
                return null;
            }
            finally
            {
                _enumeratorLock.ExitReadLock();
            }
        }

        private bool TryEnterEnumeratorReadLock()
        {
            if (_isDisposed())
            {
                return false;
            }

            try
            {
                _enumeratorLock.EnterReadLock();
            }
            catch (ObjectDisposedException) when (_isDisposed())
            {
                return false;
            }

            if (_isDisposed())
            {
                _enumeratorLock.ExitReadLock();
                return false;
            }

            return true;
        }

        internal MMDevice? GetDefaultRecordingDevice(NRole? role = null)
        {
            if (!TryEnterEnumeratorReadLock())
            {
                return null;
            }

            try
            {
                try
                {
                    NRole detectionRole = role ?? AudioDeviceService.ResolveDetectionRole(_getConfiguredInputRolesSnapshot(), NRole.Console);
                    return _enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, detectionRole);
                }
                catch (COMException ex) when (ex.HResult == unchecked((int)0x80070490))
                {
                    _logger.Trace("AudioDeviceService", "No recording device available (expected in some scenarios)");
                    return null;
                }
            }
            catch (COMException ex)
            {
                AudioDeviceHelper.LogComException(_logger, nameof(GetDefaultRecordingDevice), ex);
                return null;
            }
            catch (Exception ex)
            {
                AudioDeviceHelper.LogException(_logger, nameof(GetDefaultRecordingDevice), ex);
                return null;
            }
            finally
            {
                _enumeratorLock.ExitReadLock();
            }
        }

        internal AudioDeviceInventory GetActiveCycleInventory(Func<MMDeviceCollection> getDevices, string operationName)
        {
            int failures = 0;
            List<CycleDevice> devices = GetActiveCycleDevices(getDevices, operationName, (_, _) => failures++);
            if (failures != 0)
                _logger.Warning("AudioDeviceService", $"audio-device-inventory-incomplete | operation={operationName} unreadable={failures}");
            return new(devices, failures == 0);
        }

        internal List<CycleDevice> GetActiveCycleDevices(Func<MMDeviceCollection> getDevices, string operationName,
            Action<int, Exception>? onMaterializeFailure = null)
        {
            MMDeviceCollection? devices = null;
            try
            {
                devices = getDevices();
                return AudioDeviceCycleCollectionProjectionHelper.Project<MMDeviceCollection, MMDevice, CycleDevice>(
                    devices,
                    (collection, onDisposeFailure) => AudioDeviceCollectionHelper.ProjectCycleDevices(
                        collection,
                        onMaterializeFailure: onMaterializeFailure,
                        onDisposeFailure: onDisposeFailure),
                    static device => device?.FriendlyName,
                    static device => device?.ID,
                    message =>
                    {
                        if (_logger.IsEnabled(LogLevel.Trace))
                        {
                            _logger.Trace("AudioDeviceService", () => message);
                        }
                    });
            }
            catch (COMException ex)
            {
                AudioDeviceHelper.LogComException(_logger, operationName, ex);
                throw;
            }
            catch (Exception ex)
            {
                AudioDeviceHelper.LogException(_logger, operationName, ex);
                throw;
            }
            finally
            {
                devices?.Dispose();
            }
        }

        // Keep the primary role first, even when it is missing. Shared endpoints are
        // returned once. The caller owns each non-null reference in the list.
        internal List<MMDevice?> GetMuteDevices(DataFlow flow, NRole[] roles, out bool failed)
        {
            failed = true;
            if (!TryEnterEnumeratorReadLock()) return [];
            try
            {
                bool incomplete = false;
                var devices = AudioDeviceDefaultEndpointCollectionHelper.GetDistinctDefaultDevicesForRoles(
                    role => _enumerator.GetDefaultAudioEndpoint(flow, role),
                    static device => device.ID,
                    static device => device.Dispose(),
                    static _ => { },
                    (role, ex, _) =>
                    {
                        incomplete = true;
                        _logger.Warning("AudioDeviceService", () => $"mute-query-failed | flow={flow} role={role} error={ex.GetType().Name}");
                    }, roles, distinctOnly: true);
                failed = incomplete;
                return devices;
            }
            finally { _enumeratorLock.ExitReadLock(); }
        }

        internal List<MMDevice?> GetAllDefaultPlaybackDevices()
        {
            if (!TryEnterEnumeratorReadLock())
            {
                return [];
            }

            try
            {
                return AudioDeviceDefaultEndpointCollectionHelper.GetDistinctDefaultDevicesForRoles(
                    role => _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, role),
                    static device => device.ID,
                    static device => device.Dispose(),
                    role => _logger.Trace("AudioDeviceService", () => $"No playback device available for role {role}"),
                    (role, ex, _) =>
                    {
                        if (ex is COMException comException)
                        {
                            AudioDeviceHelper.LogComException(_logger, nameof(GetAllDefaultPlaybackDevices), comException);
                            return;
                        }

                        _logger.Error("AudioDeviceService", () => $"Unexpected error getting playback device for role {role}", nameof(GetAllDefaultPlaybackDevices), ex);
                    });
            }
            finally
            {
                _enumeratorLock.ExitReadLock();
            }
        }

        internal List<MMDevice?> GetAllDefaultRecordingDevices()
        {
            if (!TryEnterEnumeratorReadLock())
            {
                return [];
            }

            try
            {
                return AudioDeviceDefaultEndpointCollectionHelper.GetDistinctDefaultDevicesForRoles(
                    role => _enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, role),
                    static device => device.ID,
                    static device => device.Dispose(),
                    role => _logger.Trace("AudioDeviceService", () => $"No recording device available for role {role}"),
                    (role, ex, _) =>
                    {
                        if (ex is COMException comException)
                        {
                            AudioDeviceHelper.LogComException(_logger, nameof(GetAllDefaultRecordingDevices), comException);
                            return;
                        }

                        _logger.Error("AudioDeviceService", () => $"Unexpected error getting recording device for role {role}", nameof(GetAllDefaultRecordingDevices), ex);
                    });
            }
            finally
            {
                _enumeratorLock.ExitReadLock();
            }
        }

        internal MMDevice? TryGetDeviceById(string deviceId, DataFlow? expectedFlow = null)
        {
            if (string.IsNullOrWhiteSpace(deviceId) || !TryEnterEnumeratorReadLock())
            {
                return null;
            }

            MMDevice? device = null;
            try
            {
                device = _enumerator.GetDevice(deviceId);
                if (expectedFlow.HasValue && device.DataFlow != expectedFlow.Value)
                {
                    return null;
                }

                MMDevice result = device;
                device = null;
                return result;
            }
            catch (COMException ex)
            {
                if (_logger.IsEnabled(LogLevel.Trace))
                {
                    _logger.Trace("AudioDeviceService", () => $"TryGetDeviceById failed | id={LogPrivacy.Id(deviceId)} reason=com-exception hresult=0x{ex.HResult:X8}");
                }

                return null;
            }
            catch (Exception ex)
            {
                if (_logger.IsEnabled(LogLevel.Trace))
                {
                    _logger.Trace("AudioDeviceService", () => $"TryGetDeviceById failed | id={LogPrivacy.Id(deviceId)} reason={ex.GetType().Name}");
                }

                return null;
            }
            finally
            {
                try { device?.Dispose(); }
                finally { _enumeratorLock.ExitReadLock(); }
            }
        }
    }
}
