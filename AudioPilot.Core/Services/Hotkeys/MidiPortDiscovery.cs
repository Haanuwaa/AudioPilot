namespace AudioPilot.Services.Hotkeys;

internal readonly record struct MidiPortScan(IReadOnlyList<string> Ports, string? Error = null);

/// <summary>A timeout releases the caller, never the ownership of a blocked native enumeration.</summary>
internal sealed class MidiPortDiscovery(Func<IReadOnlyList<string>> enumerate)
{
    private readonly Lock _sync = new();
    private Task<MidiPortScan>? _inFlight;

    // The first WinMM query may start Windows MIDI Services. Allow the same
    // cold-start budget for both directions without launching another worker.
    internal static readonly TimeSpan ColdStartTimeout = TimeSpan.FromSeconds(6);
    internal Task<MidiPortScan> ScanAsync() => ScanAsync(ColdStartTimeout);

    internal async Task<MidiPortScan> ScanAsync(TimeSpan timeout)
    {
        Task<MidiPortScan> task;
        lock (_sync)
        {
            task = _inFlight ??= Task.Factory.StartNew(Scan, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        try { return await task.WaitAsync(timeout).ConfigureAwait(false); }
        catch (TimeoutException) { return new([], "midi-discovery-timeout"); }
    }

    private MidiPortScan Scan()
    {
        try { return new(enumerate()); }
        catch (Exception) { return new([], "midi-discovery-unavailable"); }
        finally
        {
            // Only the native worker can release ownership. Do not retain its port names between scans.
            lock (_sync) _inFlight = null;
        }
    }
}
