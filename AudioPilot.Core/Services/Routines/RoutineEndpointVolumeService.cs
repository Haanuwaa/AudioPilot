using AudioPilot.Logging;
using NAudio.CoreAudioApi;

namespace AudioPilot.Services.Routines;

internal interface IRoutineVolumeEndpoint : IDisposable
{
    string Id { get; }
    float Volume { get; set; }
    Guid NotificationGuid { get; set; }
    event Action<Guid, float>? Changed;
}

internal readonly record struct RoutineVolumeApplicationResult(bool Success, IRoutineAudioChange? Change = null, bool Changed = false);

/// <summary>Restores an explicit volume action on its original endpoint unless a newer volume choice supersedes it.</summary>
internal static class RoutineEndpointVolumeService
{
    private static readonly Lock OwnershipLock = new();
    private static readonly Dictionary<string, VolumeChange> Owners = [with(StringComparer.OrdinalIgnoreCase)];

    internal static RoutineVolumeApplicationResult Apply(AudioDeviceService audio, Logger logger, bool playback,
        string? deviceId, decimal percent, bool captureRestore, string operationId, bool lowerOnly = false)
    {
        string? capturedDeviceId = deviceId;
        string? capturedStableId = null;
        string? capturedName = null;
        return Apply(() =>
        {
            MMDevice? device = playback ? audio.TryGetPlaybackDeviceForRoutine(deviceId) : audio.TryGetRecordingDeviceForRoutine(deviceId);
            if (device == null) return null;
            if (playback)
            {
                try { capturedDeviceId = device.ID; } catch { }
                try { capturedStableId = Helpers.AudioEndpointIdentity.TryGetStableId(device); } catch { }
                try { capturedName = device.FriendlyName; } catch { }
            }
            try { return new NativeEndpoint(device, playback ? () => audio.GetOutputStereoBalance(capturedDeviceId, capturedStableId, capturedName) : null); }
            catch { device.Dispose(); throw; }
        }, logger, percent, captureRestore, operationId,
            playback ? () => audio.GetOutputVolumeCap(capturedDeviceId, capturedStableId, capturedName) : null, playback && lowerOnly);
    }

    internal static RoutineVolumeApplicationResult Apply(Func<IRoutineVolumeEndpoint?> getEndpoint, Logger logger,
        decimal percent, bool captureRestore, string operationId, Func<decimal?>? getMaxVolumePercent = null, bool lowerOnly = false) => ComThreadingHelper.RunOnCoreAudioThread(() =>
        {
            IRoutineVolumeEndpoint? endpoint = getEndpoint();
            if (endpoint == null) return new RoutineVolumeApplicationResult(false);
            VolumeChange? change = null;
            try
            {
                decimal? capPercent = getMaxVolumePercent?.Invoke();
                decimal clampedPercent = OutputVolumeCapPolicy.ClampPercent(percent, capPercent);
                change = new VolumeChange(endpoint, logger, operationId, getMaxVolumePercent);
                endpoint = null;
                if (!change.HasValidReading) return new RoutineVolumeApplicationResult(false);
                bool? changed;
                try { changed = change.Apply((float)clampedPercent / 100f, lowerOnly); }
                catch when (captureRestore)
                {
                    // Restore checks that the requested level is still present and
                    // honors external notifications and the current device cap.
                    try { change.Restore(); }
                    catch (Exception ex) { logger.Warning("RoutineVolume", "routine-level-rollback-failed", nameof(Apply), ex); }
                    throw;
                }
                lock (OwnershipLock)
                {
                    if (changed != false || (!captureRestore && !lowerOnly))
                    {
                        if (Owners.Remove(change.EndpointId, out VolumeChange? previous)) previous.Invalidate();
                        if (captureRestore) Owners[change.EndpointId] = change;
                    }
                }
                logger.Debug("RoutineVolume", () => $"routine-volume-applied | percent={clampedPercent} changed={changed} opId={operationId}");
                if (!captureRestore || changed == false) return new RoutineVolumeApplicationResult(changed.HasValue, Changed: changed == true);
                VolumeChange owned = change;
                change = null;
                return new RoutineVolumeApplicationResult(changed.HasValue, owned, changed == true);
            }
            finally { change?.Dispose(); endpoint?.Dispose(); }
        });

    private sealed class NativeEndpoint : IRoutineVolumeEndpoint
    {
        private readonly MMDevice _device;
        private readonly AudioEndpointVolume _volume;
        private readonly Func<int?>? _getStereoBalancePercent;
        internal NativeEndpoint(MMDevice device, Func<int?>? getStereoBalancePercent = null)
        {
            _device = device;
            _volume = device.AudioEndpointVolume;
            _getStereoBalancePercent = getStereoBalancePercent;
            _volume.OnVolumeNotification += OnChanged;
        }
        public string Id => _device.ID;
        public float Volume
        {
            get => _volume.MasterVolumeLevelScalar;
            set
            {
                int? balance = _getStereoBalancePercent?.Invoke();
                uint? speakerMask = balance is int b && b != 0 ? AudioEndpointIdentity.TryGetPhysicalSpeakerMask(_device) : null;
                OutputStereoBalancePolicy.ApplyMasterVolumeWithBalance(_volume, value, balance, speakerMask);
            }
        }
        public Guid NotificationGuid { get => _volume.NotificationGuid; set => _volume.NotificationGuid = value; }
        public event Action<Guid, float>? Changed;
        private void OnChanged(AudioVolumeNotificationData data) => Changed?.Invoke(data.EventContext, data.MasterVolume);
        public void Dispose()
        {
            try { _volume.OnVolumeNotification -= OnChanged; }
            finally { _device.Dispose(); }
        }
    }

    private sealed class VolumeChange : IRoutineAudioChange
    {
        private readonly IRoutineVolumeEndpoint _endpoint;
        private readonly Logger _logger;
        private readonly string _operationId;
        private readonly float _original;
        private readonly Func<decimal?>? _getMaxVolumePercent;
        private readonly Guid _context = Guid.NewGuid();
        private readonly Guid _previousContext;
        private volatile float _applied;
        private int _invalidated;
        private int _disposed;
        internal string EndpointId { get; }

        internal VolumeChange(IRoutineVolumeEndpoint endpoint, Logger logger, string operationId, Func<decimal?>? getMaxVolumePercent = null)
        {
            _endpoint = endpoint;
            EndpointId = endpoint.Id;
            _original = endpoint.Volume;
            _getMaxVolumePercent = getMaxVolumePercent;
            _previousContext = endpoint.NotificationGuid;
            _logger = logger;
            _operationId = operationId;
            endpoint.NotificationGuid = _context;
            endpoint.Changed += OnChanged;
        }

        internal bool HasValidReading => _original is >= 0 and <= 1;

        // Null means the setter returned but the new level could not be confirmed.
        internal bool? Apply(float value, bool lowerOnly)
        {
            if ((lowerOnly && _original <= value) || Math.Abs(value - _original) <= 0.0001f)
            {
                _applied = _original;
                return false;
            }

            _applied = value;
            _endpoint.Volume = value;
            // Keep the requested level for conditional release. A failed read is
            // not a failed setter and must not immediately raise the volume again.
            float observed;
            try { observed = _endpoint.Volume; }
            catch (Exception ex)
            {
                _logger.Debug("RoutineVolume", () => $"routine-volume-unverified | opId={_operationId} error={ex.GetType().Name}");
                return null;
            }
            if (observed is not (>= 0 and <= 1)) return null;
            _applied = observed;
            return Math.Abs(_applied - _original) > 0.0001f;
        }

        internal void Invalidate() => Interlocked.Exchange(ref _invalidated, 1);

        private void OnChanged(Guid context, float volume)
        {
            if (context != _context && Math.Abs(volume - _applied) > 0.0001f) Invalidate();
        }

        public void Restore(RoutineRestoreReport? report = null)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            ComThreadingHelper.RunOnCoreAudioThread(() =>
            {
                if (Volatile.Read(ref _disposed) != 0) return;
                if (Volatile.Read(ref _invalidated) != 0 || !StillOwnsLevel(_endpoint.Volume))
                {
                    if (report != null) report.Changed++;
                    _logger.Debug("RoutineVolume", () => $"routine-volume-restore-skipped | opId={_operationId} reason=newer-volume-change");
                    return;
                }
                decimal? liveCap = _getMaxVolumePercent?.Invoke();
                float targetRestore = liveCap.HasValue
                    ? Math.Min(_original, (float)OutputVolumeCapPolicy.NormalizeCap(liveCap.Value)!.Value / 100f)
                    : _original;
                _endpoint.Volume = targetRestore;
                _logger.Debug("RoutineVolume", () => $"routine-volume-restored | opId={_operationId}");
            });
        }

        private bool StillOwnsLevel(float current) =>
            current is >= 0 and <= 1 && _applied is >= 0 and <= 1 && Math.Abs(current - _applied) <= 0.0001f;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (OwnershipLock)
                if (Owners.TryGetValue(EndpointId, out VolumeChange? owner) && ReferenceEquals(owner, this)) Owners.Remove(EndpointId);
            void DisposeEndpoint()
            {
                try { _endpoint.Changed -= OnChanged; _endpoint.NotificationGuid = _previousContext; }
                finally { _endpoint.Dispose(); }
            }
            try { ComThreadingHelper.RunOnCoreAudioThread(DisposeEndpoint); }
            catch (ObjectDisposedException) { DisposeEndpoint(); }
        }
    }
}
