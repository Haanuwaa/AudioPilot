using System.Runtime.InteropServices;
using AudioPilot.Models;

namespace AudioPilot.Services.Hotkeys;

internal readonly record struct MidiEndpointState(string Id, float Level, bool Muted);
internal interface IMidiEndpointReader
{
    MidiEndpointState? ReadEndpoint(bool playback);
}

// All pickup state is protected by the mapping host's lock. Never call a driver in the input callback.
internal sealed class MidiPickup
{
    private const float PickupTolerance = 1f;
    private const int WriteGraceMs = 200;
    private float? _previous;
    private float? _level;
    private string? _device;
    private bool _latched;
    private long _lastMovement;
    private long _lastRead;
    private int _echo = -1;
    private long _echoUntil;

    public void Sent(int raw, long now)
    {
        _echo = raw;
        _echoUntil = now + 180;
    }

    public bool Observe(MidiEndpointState? state, long now)
    {
        if (state is { } current && !float.IsFinite(current.Level)) state = null;
        _lastRead = now;
        bool switched = state?.Id != _device;
        bool changed = switched || (state != null && Math.Abs(state.Value.Level - (_level ?? -100)) > 0.25f);
        _device = state?.Id;
        _level = state?.Level;
        if (state == null || switched || (!_latched && changed) || MissedTarget(now))
        {
            _latched = false;
            _previous = null;
        }
        return changed;
    }

    // A read during the write grace period can be stale, or it can be an external adjustment.
    // Recheck the last sampled level against the fader even if subsequent reads are identical.
    private bool MissedTarget(long now) => _latched && _lastRead > _lastMovement
        && now - _lastMovement > WriteGraceMs && _previous is float target && _level is float actual
        && Math.Abs(actual - target) > PickupTolerance;

    public bool Accept(bool pickup, int raw, float value, long now)
    {
        if (raw == _echo && now <= _echoUntil) return false;
        if (!pickup) return true;
        if (!_level.HasValue || now - _lastRead > 500)
        {
            _latched = false;
            _previous = null;
            return false;
        }
        if (MissedTarget(now))
        {
            _latched = false;
            _previous = null;
        }
        float delta = value - _level.Value;
        if (Math.Abs(delta) <= PickupTolerance || (_previous is float previous && (previous - _level.Value) * delta <= 0f))
            _latched = true;
        _previous = value;
        if (_latched) _lastMovement = now;
        return _latched;
    }
}

internal static class MidiFeedbackMessages
{
    internal static bool TryRead(IMidiEndpointReader reader, bool playback, out MidiEndpointState? state)
    {
        try
        {
            state = reader.ReadEndpoint(playback);
            if (state is { Level: >= 0 and <= 100 }) return true;
        }
        catch (Exception) { /* A device can disappear between opening the endpoint and reading its level. */ }
        state = null;
        return false;
    }

    internal static (int Raw, uint Message) Volume(MidiContinuousControl control, float min, float max, float level)
    {
        bool cc = control.Kind == MidiContinuousKind.ControlChange;
        float fraction = Math.Clamp((level - min) / (max - min), 0f, 1f);
        int raw = (int)Math.Round(fraction * (cc ? 127 : 16383));
        return (raw, (uint)((cc ? 0xb0 : 0xe0) | (control.Channel - 1)
            | ((cc ? control.Number : raw & 127) << 8) | ((cc ? raw : raw >> 7) << 16)));
    }

    internal static uint Led(byte channel, int note, bool muted) =>
        (uint)(0x90 | (channel - 1) | (note << 8) | ((muted ? 127 : 0) << 16));
}

internal interface IMidiFeedbackPort : IDisposable
{
    bool Connect(long now);
    bool Changed(uint message);
    bool Send(uint message);
}

internal sealed partial class MidiOutputPort(string name) : IMidiFeedbackPort
{
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct Caps
    {
        public ushort Manufacturer, Product;
        public uint Version;
        public fixed char Name[32];
        public ushort Technology, Voices, Notes, Channels;
        public uint Support;
    }

    private nint _handle;
    private uint _index;
    private long _nextCheck;
    private readonly Dictionary<(int Channel, int Number), uint> _sent = [];

    internal static unsafe string? ReadName(uint id)
    {
        Caps caps = default;
        if (GetCaps(id, &caps, (uint)sizeof(Caps)) != 0) return null;
        var name = new ReadOnlySpan<char>(caps.Name, 32);
        int end = name.IndexOf((char)0);
        return new string(end < 0 ? name : name[..end]);
    }

    internal static IEnumerable<string> Names()
    {
        uint count = Count();
        for (uint i = 0; i < count; i++)
            if (ReadName(i) is string value) yield return value;
    }

    public bool Connect(long now)
    {
        if (now < _nextCheck) return _handle != 0;
        _nextCheck = now + 2000;
        uint? selected = null;
        uint count = Count();
        for (uint i = 0; i < count; i++)
        {
            if (!string.Equals(ReadName(i), name, StringComparison.OrdinalIgnoreCase)) continue;
            if (selected != null) { Dispose(); return false; }
            selected = i;
        }
        if (_handle != 0 && selected == _index) return true;
        Dispose();
        if (!selected.HasValue) return false;
        _index = selected.Value;
        if (Open(out var handle, _index, 0, 0, 0) != 0) return false;
        _handle = handle;
        return true;
    }

    public bool Changed(uint message) => !_sent.TryGetValue(Key(message), out uint previous) || previous != message;
    private static (int, int) Key(uint message) => ((int)(message & 255), (message & 240) == 224 ? 0 : (int)((message >> 8) & 127));

    public bool Send(uint message)
    {
        if (_handle == 0) return false;
        if (!Changed(message)) return true;
        if (ShortMessage(_handle, message) != 0) { Dispose(); return false; }
        _sent[Key(message)] = message;
        return true;
    }

    public void Dispose()
    {
        if (_handle != 0) _ = Close(_handle);
        _handle = 0;
        _sent.Clear();
    }

    [LibraryImport("winmm.dll", EntryPoint = "midiOutGetNumDevs")]
    private static partial uint Count();
    [LibraryImport("winmm.dll", EntryPoint = "midiOutGetDevCapsW")]
    private static unsafe partial uint GetCaps(nuint device, Caps* caps, uint size);
    [LibraryImport("winmm.dll", EntryPoint = "midiOutOpen")]
    private static partial uint Open(out nint handle, uint device, nuint callback, nuint instance, uint flags);
    [LibraryImport("winmm.dll", EntryPoint = "midiOutShortMsg")]
    private static partial uint ShortMessage(nint handle, uint message);
    [LibraryImport("winmm.dll", EntryPoint = "midiOutClose")]
    private static partial uint Close(nint handle);
}
