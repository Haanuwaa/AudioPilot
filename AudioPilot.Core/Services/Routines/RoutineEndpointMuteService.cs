using AudioPilot.Logging;
using NAudio.CoreAudioApi;

namespace AudioPilot.Services.Routines;

internal interface IRoutineMuteEndpoint : IDisposable
{
    string Id { get; }
    bool Mute { get; set; }
    bool CanUnmute => true;
    Guid NotificationGuid { get; set; }
    event Action<Guid, bool>? Changed;
}

/// <summary>Applies endpoint mute actions and retains restoration ownership until another writer intervenes.</summary>
internal static class RoutineEndpointMuteService
{
    private static readonly Lock OwnershipLock = new();
    private static readonly Dictionary<string, EndpointChange> Owners = [with(StringComparer.OrdinalIgnoreCase)];

    // A manual mute can be a no-op or fail after reaching Windows. Neither guarantees
    // a notification. Never cancel a pending re-mute on the strength of a failed write.
    internal static void CancelPendingUnmute(string id)
    {
        lock (OwnershipLock)
            if (Owners.TryGetValue(id, out var owner) && owner.WouldUnmute) owner.Invalidate();
    }

    private static void ReplaceOwner(string id, EndpointChange? owner)
    {
        lock (OwnershipLock)
        {
            if (Owners.Remove(id, out EndpointChange? previous)) previous.Invalidate();
            if (owner != null) Owners[id] = owner;
        }
    }

    internal static RoutineMuteApplicationResult Apply(AudioDeviceService audio, Logger logger, bool playback,
        string? deviceId, bool muted, bool captureRestore, string operationId, Func<bool, bool, string?>? guard)
    {
        return Apply(() =>
        {
            MMDevice? device = playback ? audio.TryGetPlaybackDeviceForRoutine(deviceId) : audio.TryGetRecordingDeviceForRoutine(deviceId);
            if (device == null) return null;
            try
            {
                return new NativeEndpoint(device, playback ? audio : null);
            }
            catch { device.Dispose(); throw; }
        }, logger, playback, muted, captureRestore, operationId, guard, () => audio.RecordEndpointMuteIntent(playback));
    }

    internal static RoutineMuteApplicationResult Apply(Func<IRoutineMuteEndpoint?> getEndpoint, Logger logger,
        bool playback, bool muted, bool captureRestore, string operationId, Func<bool, bool, string?>? guard = null,
        Action? recordMuteIntent = null)
    {
        return ComThreadingHelper.RunOnCoreAudioThread(() =>
        {
            string? blocked = guard?.Invoke(playback, muted);
            if (blocked != null) return new RoutineMuteApplicationResult(false, FailureDetail: blocked, BlockedByMuteSafeguard: true);
            IRoutineMuteEndpoint? device = getEndpoint();
            if (device == null) return new RoutineMuteApplicationResult(false, FailureDetail: "The audio endpoint is unavailable.");
            EndpointChange? change = null;
            try
            {
                IRoutineMuteEndpoint endpoint = device;
                if (muted && !captureRestore) CancelPendingUnmute(endpoint.Id);
                bool original = endpoint.Mute;
                if (original == muted)
                {
                    // An explicit choice still supersedes delayed switch preservation
                    // when the endpoint already has the requested value.
                    recordMuteIntent?.Invoke();
                    if (!captureRestore) ReplaceOwner(endpoint.Id, null);
                    return new RoutineMuteApplicationResult(true);
                }
                if (!muted && !endpoint.CanUnmute)
                    return new RoutineMuteApplicationResult(false, FailureDetail: "The endpoint mute action failed.", BlockedByMuteSafeguard: true);
                change = new EndpointChange(endpoint, original, muted, () => guard?.Invoke(playback, original), logger, operationId, recordMuteIntent);
                device = null;
                recordMuteIntent?.Invoke();
                try
                {
                    change.Apply();
                    // An ignored write cannot own a later manual change to the same state.
                    if (endpoint.Mute != muted)
                        return new RoutineMuteApplicationResult(false, FailureDetail: "The endpoint mute action failed.");
                }
                catch when (!muted)
                {
                    // An unmute may have reached Windows before the setter or verification
                    // failed. Recheck ownership before re-muting. Never reopen a failed mute.
                    try { change.Restore(); }
                    catch (Exception ex) { logger.Warning("RoutineMute", "routine-remute-failed", nameof(Apply), ex); }
                    throw;
                }
                ReplaceOwner(endpoint.Id, captureRestore ? change : null);
                logger.Debug("RoutineMute", () => $"routine-mute-applied | flow={(playback ? "output" : "input")} muted={muted} opId={operationId}");
                if (!captureRestore) return new RoutineMuteApplicationResult(true, Changed: true);
                EndpointChange owned = change;
                change = null;
                return new RoutineMuteApplicationResult(true, owned, Changed: true);
            }
            finally { change?.Dispose(); device?.Dispose(); }
        });
    }

    private sealed class NativeEndpoint : IRoutineMuteEndpoint
    {
        private readonly MMDevice _device;
        private readonly AudioEndpointVolume _volume;
        private readonly AudioDeviceService? _playback;
        internal NativeEndpoint(MMDevice device, AudioDeviceService? playback)
        {
            _playback = playback;
            _device = device;
            _volume = device.AudioEndpointVolume;
            _volume.OnVolumeNotification += OnChanged;
        }
        public string Id => _device.ID;
        public bool Mute { get => _volume.Mute; set => _volume.Mute = value; }
        public bool CanUnmute => _playback?.ExceedsOutputCap(_device) != true;
        public Guid NotificationGuid { get => _volume.NotificationGuid; set => _volume.NotificationGuid = value; }
        public event Action<Guid, bool>? Changed;
        private void OnChanged(AudioVolumeNotificationData data) => Changed?.Invoke(data.EventContext, data.Muted);
        public void Dispose()
        {
            try { _volume.OnVolumeNotification -= OnChanged; }
            finally { _device.Dispose(); }
        }
    }

    private sealed class EndpointChange : IRoutineAudioChange
    {
        private readonly IRoutineMuteEndpoint _endpoint;
        private readonly string _endpointId;
        private readonly bool _original;
        private readonly bool _applied;
        private readonly Func<string?> _guard;
        private readonly Logger _logger;
        private readonly string _operationId;
        private readonly Action? _recordMuteIntent;
        private readonly Guid _context = Guid.NewGuid();
        private readonly Guid _previousContext;
        private int _invalidated;
        private int _disposed;

        internal EndpointChange(IRoutineMuteEndpoint endpoint, bool original, bool applied,
            Func<string?> guard, Logger logger, string operationId, Action? recordMuteIntent = null)
        {
            _endpoint = endpoint;
            _endpointId = endpoint.Id;
            _original = original;
            _applied = applied;
            _guard = guard;
            _logger = logger;
            _operationId = operationId;
            _recordMuteIntent = recordMuteIntent;
            _previousContext = endpoint.NotificationGuid;
            endpoint.NotificationGuid = _context;
            endpoint.Changed += OnChanged;
        }

        private void OnChanged(Guid context, bool muted)
        {
            if (context != _context && muted != _applied)
                Interlocked.Exchange(ref _invalidated, 1);
        }

        internal bool WouldUnmute => !_original;
        internal void Invalidate() => Interlocked.Exchange(ref _invalidated, 1);

        internal void Apply() => _endpoint.Mute = _applied;

        public void Restore(RoutineRestoreReport? report = null)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            ComThreadingHelper.RunOnCoreAudioThread(() =>
            {
                if (Volatile.Read(ref _disposed) != 0) return;
                string? blocked = _guard();
                if (Volatile.Read(ref _invalidated) != 0 || blocked != null || _endpoint.Mute != _applied ||
                    (!_original && !_endpoint.CanUnmute))
                {
                    if (report != null) report.Changed++;
                    _logger.Debug("RoutineMute", () => $"routine-mute-restore-skipped | opId={_operationId} reason={(blocked != null ? "microphone-or-deafen-ownership" : "newer-endpoint-change")}");
                    return;
                }
                _recordMuteIntent?.Invoke();
                _endpoint.Mute = _original;
                if (_endpoint.Mute != _original)
                    throw new InvalidOperationException("The endpoint did not restore its mute state.");
                _logger.Debug("RoutineMute", () => $"routine-mute-restored | opId={_operationId} muted={_original}");
            });
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (OwnershipLock)
                if (Owners.TryGetValue(_endpointId, out EndpointChange? owner) && ReferenceEquals(owner, this)) Owners.Remove(_endpointId);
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
