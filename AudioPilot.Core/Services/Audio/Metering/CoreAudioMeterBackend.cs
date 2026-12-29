using System.Runtime.InteropServices;
using AudioPilot.Models;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace AudioPilot.Services.Audio.Metering;

internal sealed record DisplayedMeterEndpoint(AudioMixerMode Mode, string Id)
{
    internal bool Includes(AudioMeterSource source) => !source.IsEndpoint || source.Mode != Mode ||
        string.Equals(Id, source.EndpointId, StringComparison.OrdinalIgnoreCase);
}

// All creation, peak reads and releases run on AudioPilot.MeterCOM. This activates
// only meters/session discovery, never an AudioClient, capture stream or volume setter.
// Signal triggers and their editor preview need raw session peaks only. Apply the
// optional filter during discovery, before opening a meter or subscribing to controls.
internal sealed class CoreAudioMeterBackend(bool includeOutputSessionControls = true, Func<int, bool>? sessionFilter = null,
    Func<DisplayedMeterEndpoint?>? displayedEndpoint = null) : IAudioMeterBackend
{
    internal const int MaximumReaders = 256;
    private const int MaximumEndpoints = 32;
    private const int MaximumSessionsScanned = 1024;
    private readonly MMDeviceEnumerator _enumerator = new();
    private readonly List<MMDevice> _devices = [];
    private readonly List<AudioSessionControl> _sessions = [];
    private readonly List<Reader> _readers = [];
    private readonly List<Reader> _visibleReaders = [];
    private DisplayedMeterEndpoint? _selected;
    private AudioMeterModes _completeModes;
    private bool _truncated;

    public AudioMeterBatch Read(AudioMeterModes modes, bool refresh, CancellationToken cancellationToken)
    {
        if (refresh) Discover(modes, cancellationToken);
        // Keep all discovered readers so switching the displayed endpoint takes
        // effect on the next sample, even if its Windows notification was lost.
        var selected = displayedEndpoint?.Invoke();
        if (selected != null && !ReferenceEquals(selected, _selected))
        {
            _visibleReaders.Clear();
            foreach (var reader in _readers)
                if (selected.Includes(reader.Source)) _visibleReaders.Add(reader);
            _selected = selected;
        }
        var readers = selected == null ? _readers : _visibleReaders;
        int count = readers.Count;
        AudioMeterReading[] readings = count == 0 ? [] : new AudioMeterReading[count];
        bool needsRediscovery = false;
        for (int index = 0; index < count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Reader reader = readers[index];
            readings[index] = reader.Read();
            needsRediscovery |= reader.NeedsRediscovery;
        }
        return new(ImmutableCollectionsMarshal.AsImmutableArray(readings), _completeModes, _truncated, needsRediscovery);
    }

    private void Discover(AudioMeterModes modes, CancellationToken cancellationToken)
    {
        try { ReleaseReaders(); }
        catch (AggregateException) { /* Lists are cleared; continue discovering healthy remaining endpoints. */ }
        _completeModes = AudioMeterModes.None;
        _truncated = false;
        int share = modes == AudioMeterModes.Both ? 2 : 1;
        if ((modes & AudioMeterModes.Output) != 0) DiscoverMode(AudioMixerMode.Output, share, cancellationToken);
        if ((modes & AudioMeterModes.Input) != 0) DiscoverMode(AudioMixerMode.Input, share, cancellationToken);
    }

    private void DiscoverMode(AudioMixerMode mode, int share, CancellationToken cancellationToken)
    {
        bool complete = true;
        int readerLimit = _readers.Count + MaximumReaders / share;
        int deviceLimit = _devices.Count + MaximumEndpoints / share;
        try
        {
            using var devices = _enumerator.EnumerateAudioEndPoints(mode == AudioMixerMode.Output ? DataFlow.Render : DataFlow.Capture, DeviceState.Active);
            int count = devices.Count;
            for (int index = 0; index < count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_devices.Count >= deviceLimit || _readers.Count >= readerLimit) { _truncated = true; complete = false; break; }
                try
                {
                    MMDevice device = devices[index];
                    _devices.Add(device); // Establish ownership before any fallible property read.
                    var source = new AudioMeterSource(mode, device.ID);
                    if (sessionFilter == null) _readers.Add(Reader.Create(source, () => device.AudioMeterInformation));
                    using SessionCollection sessions = device.AudioSessionManager.Sessions;
                    int sessionCount = sessions.Count;
                    for (int sessionIndex = 0; sessionIndex < sessionCount; sessionIndex++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (sessionIndex >= MaximumSessionsScanned || _readers.Count >= readerLimit)
                        { _truncated = true; complete = false; break; }
                        AudioSessionControl? session = null;
                        try
                        {
                            session = sessions[sessionIndex];
                            var state = session.State;
                            if (state == AudioSessionState.AudioSessionStateExpired) continue;
                            uint pid = session.GetProcessID;
                            if (sessionFilter != null && (state != AudioSessionState.AudioSessionStateActive ||
                                pid is 0 or > int.MaxValue || session.IsSystemSoundsSession || !sessionFilter((int)pid))) continue;
                            string sessionId = session.GetSessionInstanceIdentifier;
                            if (string.IsNullOrEmpty(sessionId)) { complete = false; continue; }
                            var sessionSource = new AudioMeterSource(mode, source.EndpointId, sessionId, pid);
                            Reader reader = Reader.Create(sessionSource, () => session.AudioMeterInformation,
                                mode == AudioMixerMode.Output && includeOutputSessionControls ? session : null);
                            _readers.Add(reader);
                            if (reader.HasNativeMeter)
                            {
                                _sessions.Add(session);
                                session = null; // The backend now owns this session until refresh/hide.
                            }
                        }
                        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                        catch { complete = false; } // Unknown absence, not an empty inventory.
                        finally
                        {
                            try { session?.Dispose(); } catch { complete = false; }
                        }
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch { complete = false; }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch { complete = false; }
        if (complete) _completeModes |= mode == AudioMixerMode.Output ? AudioMeterModes.Output : AudioMeterModes.Input;
    }

    private void ReleaseReaders()
    {
        _selected = null;
        _visibleReaders.Clear();
        List<Exception>? failures = null;
        // Borrowed session meters are owned by their session; endpoint meters and
        // session managers are owned by MMDevice. Release children before parents.
        foreach (Reader reader in _readers)
        {
            try { reader.Dispose(); } catch (Exception ex) { (failures ??= []).Add(ex); }
        }
        _readers.Clear();
        foreach (AudioSessionControl session in _sessions)
        {
            try { session.Dispose(); } catch (Exception ex) { (failures ??= []).Add(ex); }
        }
        _sessions.Clear();
        foreach (MMDevice device in _devices)
        {
            try { device.Dispose(); } catch (Exception ex) { (failures ??= []).Add(ex); }
        }
        _devices.Clear();
        if (failures != null) throw new AggregateException("Meter resource cleanup failed.", failures);
    }

    public void Dispose()
    {
        try { ReleaseReaders(); }
        finally { _enumerator.Dispose(); }
    }

    private sealed class Reader(AudioMeterSource source, AudioMeterInformation? meter, AudioMeterStatus status,
        int? error, OutputSessionControls? controls = null) : IDisposable
    {
        internal AudioMeterSource Source => source;
        internal bool HasNativeMeter => meter != null;
        internal bool NeedsRediscovery => meter == null && status == AudioMeterStatus.Unavailable;
        internal static Reader Create(AudioMeterSource source, Func<AudioMeterInformation> activate, AudioSessionControl? session = null)
        {
            try
            {
                AudioMeterInformation information = activate();
                return new(source, information, AudioMeterStatus.Available, null, session == null ? null : new(session));
            }
            catch (NotSupportedException ex) { return new(source, null, AudioMeterStatus.Unsupported, ex.HResult); }
            catch (Exception ex) { return new(source, null, AudioMeterStatus.Unavailable, ex.HResult); }
        }

        internal AudioMeterReading Read()
        {
            if (meter == null) return new(source, status, null, error);
            try
            {
                float peak = meter.MasterPeakValue;
                if (controls == null) return AudioMeterReading.FromPeak(source, peak);
                if (controls.Read() is { } state) return AudioMeterReading.FromPeak(source, peak, state.Volume, state.Muted);
                return MarkUnavailable(null);
            }
            catch (Exception ex)
            {
                // A lost reader stays unknown and requests the shorter discovery retry.
                return MarkUnavailable(ex.HResult);
            }
        }

        private AudioMeterReading MarkUnavailable(int? errorCode)
        {
            meter = null;
            status = AudioMeterStatus.Unavailable;
            error = errorCode;
            return new(source, status, null, error);
        }

        public void Dispose() => controls?.Dispose();
    }

    private sealed class OutputSessionControls : IAudioSessionEventsHandler, IDisposable
    {
        private readonly AudioSessionControl _session;
        private readonly SimpleAudioVolume _volume;
        private readonly AudioMeterControlCache _cache;
        private readonly bool _subscribed;

        internal OutputSessionControls(AudioSessionControl session)
        {
            _session = session;
            _volume = session.SimpleAudioVolume;
            _cache = new(ReadNative);
            try
            {
                session.RegisterEventClient(this);
                _subscribed = true;
            }
            catch (Exception) { /* Keep direct reads if Windows cannot register the callback. */ }
        }

        internal (float Volume, bool Muted)? Read() => _subscribed ? _cache.Read() : ReadNative();

        private (float Volume, bool Muted) ReadNative() => (_volume.Volume, _volume.Mute);

        public void OnVolumeChanged(float volume, bool isMuted) => _cache.Invalidate();
        public void OnSessionDisconnected(AudioSessionDisconnectReason disconnectReason) => _cache.Disconnect();
        public void OnStateChanged(AudioSessionState state)
        {
            if (state == AudioSessionState.AudioSessionStateExpired) _cache.Disconnect();
        }

        public void OnDisplayNameChanged(string displayName) { }
        public void OnIconPathChanged(string iconPath) { }
        public void OnChannelVolumeChanged(uint channelCount, nint newVolumes, uint channelIndex) { }
        public void OnGroupingParamChanged(ref Guid groupingId) { }

        public void Dispose()
        {
            _cache.Disconnect();
            if (_subscribed)
            {
                try { _session.UnRegisterEventClient(this); }
                catch (Exception) { /* Stale or invalidated endpoints can fail COM unregister during hotplug/shutdown. */ }
            }
        }
    }
}
