using System.Text.Json.Serialization;

namespace AudioPilot.Services.Hotkeys;

[JsonConverter(typeof(JsonStringEnumConverter<MidiInputState>))]
public enum MidiInputState { Idle, Starting, Running, Failed }

/// <summary>
/// Abstraction for listening to incoming MIDI short messages from connected USB/virtual MIDI controllers.
/// Implementations must stay dormant until <see cref="SetActive"/> is called with <c>true</c>.
/// </summary>
public interface IMidiInputBackend : IDisposable
{
    /// <summary>Raised when a connected MIDI input port emits a packed 24-bit MIDI short message.</summary>
    event Action<int, uint>? ShortMessageReceived;

    /// <summary>Raised when an open MIDI input port closes or disconnects so held triggers can be released.</summary>
    event Action<int>? PortClosed;

    /// <summary>Starts or stops MIDI input listening and closes all open MIDI ports when inactive.</summary>
    void SetActive(bool active);

    /// <summary>Cached listener health, independent of how many ports are available.</summary>
    MidiInputState State { get; }

    /// <summary>Completes when the current worker finishes its first scan or exits. Never starts a scan.</summary>
    Task InitialScan => Task.CompletedTask;

    /// <summary>Returns cached open/busy MIDI port counts without opening hardware or waking a dormant backend.</summary>
    (int OpenPortCount, int BusyPortCount) CapturePassiveStatus();

    /// <summary>Updates optional MIDI input port include/exclude substring filters without waking a dormant backend.</summary>
    void SetPortFilter(IReadOnlyList<string>? includedPorts, IReadOnlyList<string>? excludedPorts) { }
}
