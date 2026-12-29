using System.Runtime.InteropServices;
using System.Windows.Threading;
using AudioPilot.Logging;
using NAudio.CoreAudioApi;

namespace AudioPilot.Services.Audio;

internal enum TrayMicrophoneState { Off, Unverified, Unavailable, Split, Muted, Unmuted }

/// <summary>Reads the Windows capture defaults independently of requested mute changes and mixer visibility.</summary>
internal sealed class TrayMicrophoneMonitor(
    Dispatcher dispatcher, Logger logger, Action<TrayMicrophoneState> publish,
    Func<bool> hasDeviceNotifications, Func<Action, TrayMicrophoneMonitor.ISubscription>? subscribe = null) : IAsyncDisposable
{
    internal interface ISubscription : IDisposable
    {
        TrayMicrophoneState Read();
    }

    private readonly Lock _gate = new();
    private bool _enabled;
    private volatile bool _disposed;
    private int _generation;
    private Task _pending = Task.CompletedTask;
    // Rejected rebinds must still release the old subscription, even during shutdown.
    private readonly Lock _subscriptionGate = new();
    private ISubscription? _subscription;

    internal void SetEnabled(bool enabled)
    {
        lock (_gate)
        {
            if (_disposed || enabled == _enabled) return;
            _enabled = enabled;
            Rebind();
        }
    }

    internal void Refresh()
    {
        lock (_gate)
        {
            if (!_disposed && _enabled) Rebind();
        }
    }

    private void Rebind()
    {
        int generation = Interlocked.Increment(ref _generation);
        bool enabled = _enabled;
        int readPending = 0;
        // Cache both delegates for the lifetime of this subscription.
        Action releaseRead = ReleaseRead;
        Action read = Read;
        Post(generation, enabled ? TrayMicrophoneState.Unverified : TrayMicrophoneState.Off);
        _pending = QueueAsync(generation, enabled, () =>
        {
            Unsubscribe();
            if (!enabled || !hasDeviceNotifications()) return;
            _subscription = subscribe != null
                ? subscribe(OnVolumeChanged)
                : NativeSubscription.Open(OnVolumeChanged);
            Read();
        });

        // An endpoint can change while registration is in progress. Re-read on the same worker
        // after subscription instead of trusting the ordering of notification payloads.
        void OnVolumeChanged()
        {
            if (generation == Volatile.Read(ref _generation) && Interlocked.Exchange(ref readPending, 1) == 0)
                _ = QueueAsync(generation, true, read, releaseRead);
        }

        void ReleaseRead() => Volatile.Write(ref readPending, 0);

        void Read()
        {
            if (_subscription != null) Post(generation, _subscription.Read());
        }
    }

    private void Unsubscribe()
    {
        ISubscription? previous = _subscription;
        _subscription = null;
        previous?.Dispose();
    }

    private async Task QueueAsync(int generation, bool enabled, Action action, Action? releaseRead = null)
    {
        bool started = false;
        void Run()
        {
            started = true;
            releaseRead?.Invoke();
            lock (_subscriptionGate)
            {
                if (generation != Volatile.Read(ref _generation)) return;
                try { action(); }
                catch (COMException ex) when (ex.HResult == unchecked((int)0x80070490))
                {
                    if (enabled) Post(generation, TrayMicrophoneState.Unavailable);
                }
                catch (Exception ex) { Failed(ex); }
            }
        }

        try
        {
            // A rejected registration may never receive another event. Keep reads coalesced
            // during a short admission retry, but never replay a started callback or delay disposal.
            for (int retry = 0; generation == Volatile.Read(ref _generation); retry++)
            {
                try
                {
                    await ComThreadingHelper.QueueOnCoreAudioThreadAsync(Run).ConfigureAwait(false);
                    return;
                }
                catch (InvalidOperationException ex) when (enabled && !started && ex is not ObjectDisposedException && retry < 3)
                {
                    if (retry == 0) Failed(ex);
                    await Task.Delay(100 << retry).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex)
        {
            Failed(ex);
            if (!started) releaseRead?.Invoke();
            if (!started && releaseRead == null)
            {
                // Never wait for a read or unregister COM callbacks on a notification thread.
                try
                {
                    await Task.Run(() =>
                    {
                        lock (_subscriptionGate)
                            if (generation == Volatile.Read(ref _generation)) Unsubscribe();
                    }).ConfigureAwait(false);
                }
                catch (Exception cleanupError) { Failed(cleanupError); }
            }
        }

        void Failed(Exception ex)
        {
            logger.Debug("TrayMicrophone", () => $"microphone-status-unverified | hresult=0x{ex.HResult:X8}");
            if (enabled) Post(generation, TrayMicrophoneState.Unverified);
        }
    }

    private void Post(int generation, TrayMicrophoneState state)
    {
        if (dispatcher.HasShutdownStarted) return;
        _ = dispatcher.InvokeAsync(() =>
        {
            if (!_disposed && generation == Volatile.Read(ref _generation)) publish(state);
        });
    }

    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (!_disposed && _enabled)
            {
                _enabled = false;
                Rebind();
            }
            _disposed = true;
            return new(_pending);
        }
    }

    internal static TrayMicrophoneState? CheckDefaults(string? console, string? media, string? calls)
    {
        if (string.IsNullOrWhiteSpace(console) || string.IsNullOrWhiteSpace(media) || string.IsNullOrWhiteSpace(calls))
            return TrayMicrophoneState.Unavailable;
        if (!console.Equals(media, StringComparison.OrdinalIgnoreCase) || !console.Equals(calls, StringComparison.OrdinalIgnoreCase))
            return TrayMicrophoneState.Split;
        return null;
    }

    private sealed class NativeSubscription(MMDevice device, Action changed) : ISubscription
    {
        private AudioEndpointVolume? _volume;
        private TrayMicrophoneState? _unavailable;

        public static NativeSubscription Open(Action changed)
        {
            if (!ComThreadingHelper.TryGetWorkerDeviceEnumerator(out MMDeviceEnumerator? enumerator) || enumerator == null)
                throw new InvalidOperationException("Microphone observation requires the Core Audio worker.");
            using MMDevice media = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
            using MMDevice calls = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
            MMDevice device = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console);
            var subscription = new NativeSubscription(device, changed);
            try
            {
                subscription._unavailable = CheckDefaults(device.ID, media.ID, calls.ID);
                if (subscription._unavailable == null)
                {
                    subscription._volume = device.AudioEndpointVolume;
                    subscription._volume.OnVolumeNotification += subscription.OnChanged;
                }
                return subscription;
            }
            catch { subscription.Dispose(); throw; }
        }

        private void OnChanged(AudioVolumeNotificationData data) => changed();

        public TrayMicrophoneState Read() => _unavailable ?? (device.State != DeviceState.Active
            ? TrayMicrophoneState.Unavailable
            : _volume!.Mute ? TrayMicrophoneState.Muted : TrayMicrophoneState.Unmuted);

        public void Dispose()
        {
            try
            {
                _volume?.OnVolumeNotification -= OnChanged;
            }
            finally
            {
                try { _volume?.Dispose(); }
                finally { device.Dispose(); }
            }
        }
    }
}
