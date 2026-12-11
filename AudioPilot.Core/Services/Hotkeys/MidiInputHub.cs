using AudioPilot.Logging;

namespace AudioPilot.Services.Hotkeys;

/// <summary>
/// Reference-counted MIDI input hub that shares a single <see cref="IMidiInputBackend"/> across multiple consumers
/// (e.g., <see cref="MidiHotkeyService"/> for triggers and <see cref="MidiVolumeControlService"/> for continuous faders/knobs).
/// Prevents opening the same single-client WinMM MIDI port twice while staying 100% dormant when no consumer is active.
/// </summary>
public sealed class MidiInputHub : IDisposable
{
    private sealed class ClientBackend(MidiInputHub hub) : IMidiInputBackend
    {
        private volatile bool _active;
        private volatile bool _disposed;

        public event Action<int, uint>? ShortMessageReceived;
        public event Action<int>? PortClosed;

        public bool IsActive => !_disposed && _active;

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
    private bool _disposed;

    public MidiInputHub(IMidiInputBackend? backend = null, Logger? logger = null)
    {
        _ownsBackend = backend == null;
        _backend = backend ?? new WinMmMidiInputBackend(logger);
        _logger = logger ?? Logger.Instance;

        _backend.ShortMessageReceived += OnShortMessageReceived;
        _backend.PortClosed += OnPortClosed;
    }

    public bool IsActive
    {
        get { lock (_stateSync) return !_disposed && _backendActive; }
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

    private void SyncBackendActivation()
    {
        lock (_activationSync)
        {
            bool shouldBeActive;
            lock (_stateSync)
            {
                shouldBeActive = !_disposed && _activeClients.Count > 0;
            }

            if (_backendActive == shouldBeActive)
            {
                return;
            }

            try
            {
                _backend.SetActive(shouldBeActive);
                lock (_stateSync)
                {
                    _backendActive = shouldBeActive;
                }
            }
            catch (Exception ex)
            {
                _logger.Warning("MidiInputHub", () => $"midi-hub-activation-failed | active={shouldBeActive} error={ex.GetType().Name}", nameof(SyncBackendActivation), ex);
            }
        }
    }

    private void OnShortMessageReceived(int portId, uint rawMessage)
    {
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
