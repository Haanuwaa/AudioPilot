using AudioPilot.Logging;

namespace AudioPilot.Services.Hotkeys;

internal interface IMidiFeedbackEchoSink
{
    void Sending(uint message);
}

/// <summary>
/// Reference-counted MIDI input hub that shares a single <see cref="IMidiInputBackend"/> across multiple consumers
/// (e.g., <see cref="MidiHotkeyService"/> for triggers and <see cref="MidiVolumeControlService"/> for continuous faders/knobs).
/// Prevents opening the same single-client WinMM MIDI port twice while staying 100% dormant when no consumer is active.
/// </summary>
public sealed class MidiInputHub : IDisposable
{
    private sealed class ClientBackend(MidiInputHub hub) : IMidiInputBackend, IMidiFeedbackEchoSink
    {
        public void Sending(uint message) => hub.Sending(message);

        private volatile bool _active;
        private volatile bool _disposed;

        public event Action<int, uint>? ShortMessageReceived;
        public event Action<int>? PortClosed;

        public bool IsActive => !_disposed && _active;
        public MidiInputState State => IsActive ? hub.State : MidiInputState.Idle;
        public Task InitialScan => IsActive ? hub._backend.InitialScan : Task.CompletedTask;

        public void SetActive(bool active)
        {
            bool changed = false;
            lock (hub._stateSync)
            {
                bool desired = !_disposed && active;
                if (_active != desired)
                {
                    _active = desired;
                    changed = true;
                    hub.UpdateClientMembershipLocked(this, desired);
                }
            }

            if (changed)
            {
                hub.SyncBackendActivation();
            }
        }

        public (int OpenPortCount, int BusyPortCount) CapturePassiveStatus() =>
            IsActive ? hub.CapturePassiveStatus() : (0, 0);

        public void SetPortFilter(IReadOnlyList<string>? includedPorts, IReadOnlyList<string>? excludedPorts) =>
            hub.SetPortFilter(includedPorts, excludedPorts);

        internal void ForwardShortMessage(int portId, uint rawMessage)
        {
            if (!IsActive)
            {
                return;
            }

            try
            {
                ShortMessageReceived?.Invoke(portId, rawMessage);
            }
            catch (Exception ex)
            {
                hub._logger.Warning("MidiInputHub", () => $"midi-hub-client-message-failed | error={ex.GetType().Name}", nameof(ForwardShortMessage), ex);
            }
        }

        internal void ForwardPortClosed(int portId)
        {
            if (!IsActive)
            {
                return;
            }

            try
            {
                PortClosed?.Invoke(portId);
            }
            catch (Exception ex)
            {
                hub._logger.Warning("MidiInputHub", () => $"midi-hub-client-port-closed-failed | error={ex.GetType().Name}", nameof(ForwardPortClosed), ex);
            }
        }

        public void Dispose()
        {
            bool changed = false;
            lock (hub._stateSync)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                if (_active)
                {
                    _active = false;
                    changed = true;
                    hub.UpdateClientMembershipLocked(this, active: false);
                }
            }

            if (changed)
            {
                hub.SyncBackendActivation();
            }
        }
    }

    private readonly bool _ownsBackend;
    private readonly IMidiInputBackend _backend;
    private readonly Logger _logger;
    private readonly Lock _stateSync = new();
    private readonly Lock _activationSync = new();
    private readonly HashSet<ClientBackend> _activeClients = [];
    private ClientBackend[] _activeSnapshot = [];
    private bool _backendActive;
    private bool _activationFailed;
    private bool _starting;
    private Task? _retry;
    private bool _disposed;

    public MidiInputHub(IMidiInputBackend? backend = null, Logger? logger = null)
    {
        _ownsBackend = backend == null;
        _backend = backend ?? new WinMmMidiInputBackend(logger);
        _logger = logger ?? Logger.Instance;

        _backend.ShortMessageReceived += OnShortMessageReceived;
        try { _backend.PortClosed += OnPortClosed; }
        catch
        {
            _backend.ShortMessageReceived -= OnShortMessageReceived;
            throw;
        }
    }

    public bool IsActive => State == MidiInputState.Running;

    public MidiInputState State
    {
        get { lock (_stateSync) return StateLocked(); }
    }

    private MidiInputState StateLocked()
    {
        if (_disposed || _activeClients.Count == 0) return MidiInputState.Idle;
        if (_starting) return MidiInputState.Starting;
        return _backendActive ? _backend.State : MidiInputState.Failed;
    }

    /// <summary>Only a user refresh can request recovery. Concurrent refreshes share one attempt.</summary>
    internal Task RetryFailedInputAsync()
    {
        lock (_stateSync)
        {
            if (_retry is { IsCompleted: false }) return _retry;
            var state = StateLocked();
            if (state is not (MidiInputState.Failed or MidiInputState.Starting)) return Task.CompletedTask;
            return _retry = Task.Run(async () =>
            {
                if (state == MidiInputState.Failed) SyncBackendActivation(retryFailed: true);
                // SetActive releases the UI as soon as the message window exists.
                // Only an explicit refresh waits for its first port counts.
                Task scan;
                lock (_activationSync)
                {
                    if (State != MidiInputState.Starting) return;
                    scan = _backend.InitialScan;
                }
                try { await scan.WaitAsync(MidiPortDiscovery.ColdStartTimeout).ConfigureAwait(false); }
                catch (TimeoutException) { } // Still starting. Leave the native worker alone.
            });
        }
    }

    /// <summary>Creates a lightweight <see cref="IMidiInputBackend"/> client backed by this shared hub.</summary>
    public IMidiInputBackend CreateClient() => new ClientBackend(this);

    /// <summary>Reads cached open/busy port counts without waking a dormant backend.</summary>
    public (int OpenPortCount, int BusyPortCount) CapturePassiveStatus()
    {
        lock (_stateSync)
        {
            if (_disposed || !_backendActive)
            {
                return (0, 0);
            }
        }

        return _backend.CapturePassiveStatus();
    }

    /// <summary>Updates optional MIDI input port include/exclude substring filters without waking a dormant backend.</summary>
    public void SetPortFilter(IReadOnlyList<string>? includedPorts, IReadOnlyList<string>? excludedPorts)
    {
        lock (_stateSync)
        {
            if (_disposed)
            {
                return;
            }
        }

        _backend.SetPortFilter(includedPorts, excludedPorts);
    }

    private void UpdateClientMembershipLocked(ClientBackend client, bool active)
    {
        if (_disposed)
        {
            return;
        }

        if (active)
        {
            _activeClients.Add(client);
        }
        else
        {
            _activeClients.Remove(client);
        }

        Volatile.Write(ref _activeSnapshot, [.. _activeClients]);
    }

    private void SyncBackendActivation(bool retryFailed = false)
    {
        lock (_activationSync)
        {
            bool shouldBeActive;
            lock (_stateSync)
            {
                shouldBeActive = !_disposed && _activeClients.Count > 0;
                if (retryFailed && StateLocked() != MidiInputState.Failed) return;
                if (!retryFailed && (_backendActive || _activationFailed) == shouldBeActive) return;
                _starting = shouldBeActive;
            }

            try
            {
                _backend.SetActive(shouldBeActive);
                lock (_stateSync)
                {
                    _backendActive = shouldBeActive;
                    _activationFailed = false;
                }
            }
            catch (Exception ex)
            {
                lock (_stateSync)
                {
                    _activationFailed = shouldBeActive;
                    if (shouldBeActive) _backendActive = false;
                }
                _logger.Warning("MidiInputHub", () => $"midi-hub-activation-failed | active={shouldBeActive} error={ex.GetType().Name}", nameof(SyncBackendActivation), ex);
            }
            finally
            {
                lock (_stateSync) _starting = false;
            }
        }
    }

    // A controller may echo a feedback note as a new shortcut. Filter before fan-out, including Learn.
    // WinMM input/output device indices do not identify a physical pair.
    private readonly Lock _echoLock = new();
    private (uint Message, long Time)[]? _recent;
    private int _nextEcho;

    private void Sending(uint message)
    {
        // A velocity-zero Note On cannot start an action. Filtering it could swallow a real
        // button release on another port and leave a microphone hold or repeat running.
        if ((message & 0xff00f0) == 0x90) return;

        lock (_echoLock)
        {
            var recent = _recent ??= new (uint, long)[64];
            recent[_nextEcho] = (message, Environment.TickCount64);
            _nextEcho = (_nextEcho + 1) % recent.Length;
        }
    }

    private void OnShortMessageReceived(int portId, uint rawMessage)
    {
        if (Volatile.Read(ref _recent) is { } recent)
        {
            long now = Environment.TickCount64;
            lock (_echoLock)
            {
                for (int i = 0; i < recent.Length; i++)
                {
                    var (message, time) = recent[(_nextEcho + recent.Length - i - 1) % recent.Length];
                    if (message == 0 || now - time > 180) break;
                    if (message == (rawMessage & 0xffffff)) return;
                }
            }
        }

        ClientBackend[] clients = Volatile.Read(ref _activeSnapshot);
        for (int i = 0; i < clients.Length; i++)
        {
            clients[i].ForwardShortMessage(portId, rawMessage);
        }
    }

    private void OnPortClosed(int portId)
    {
        ClientBackend[] clients = Volatile.Read(ref _activeSnapshot);
        for (int i = 0; i < clients.Length; i++)
        {
            clients[i].ForwardPortClosed(portId);
        }
    }

    public void Dispose()
    {
        lock (_stateSync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _activeClients.Clear();
            Volatile.Write(ref _activeSnapshot, []);
        }

        _backend.ShortMessageReceived -= OnShortMessageReceived;
        _backend.PortClosed -= OnPortClosed;
        SyncBackendActivation();

        if (_ownsBackend)
        {
            _backend.Dispose();
        }
    }
}
