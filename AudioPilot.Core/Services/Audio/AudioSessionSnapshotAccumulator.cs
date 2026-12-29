using AudioPilot.Models;
using NAudio.CoreAudioApi.Interfaces;

namespace AudioPilot.Services.Audio;

/// <summary>
/// Groups live process sessions, displaying active state when available and idle state otherwise.
/// </summary>
internal sealed class AudioSessionSnapshotAccumulator(List<AudioSessionSnapshot> snapshots)
{
    private readonly Dictionary<uint, (int Index, AudioSessionState State)> _processes = [];

    // Observe before grouping by PID. An app using two inputs can share either one
    // even though its row can only carry one representative endpoint.
    private Dictionary<string, uint>? _captureOwners;

    internal void ObserveActiveInput(string endpointId, uint pid)
    {
        if (pid == 0 || string.IsNullOrWhiteSpace(endpointId)) return;
        _captureOwners ??= [with(StringComparer.OrdinalIgnoreCase)];
        if (!_captureOwners.TryAdd(endpointId, pid) && _captureOwners[endpointId] != pid)
            _captureOwners[endpointId] = 0;
    }

    internal void MarkSharedInputs()
    {
        if (_captureOwners == null) return;
        for (int i = 0; i < snapshots.Count; ++i)
        {
            var row = snapshots[i];
            if (row.ActiveDeviceUse == AudioSessionDeviceUse.One && row.ProcessId is > 0
                && _captureOwners.TryGetValue(row.EndpointId, out uint owner) && owner == 0)
                snapshots[i] = row with { SharesInput = true };
        }
    }

    internal bool Add(AudioSessionSnapshot snapshot, AudioSessionState state)
    {
        if (snapshot.ProcessId is not uint pid || state == AudioSessionState.AudioSessionStateExpired)
        {
            return false;
        }

        bool active = state == AudioSessionState.AudioSessionStateActive;
        if (active) snapshot = snapshot with { ActiveDeviceUse = AudioSessionDeviceUse.One };
        if (!_processes.TryGetValue(pid, out var existing))
        {
            _processes.Add(pid, (snapshots.Count, state));
            snapshots.Add(snapshot);
            return true;
        }

        AudioSessionSnapshot previous = snapshots[existing.Index];
        bool preferIncoming = active && existing.State != AudioSessionState.AudioSessionStateActive;
        AudioSessionSnapshot representative = preferIncoming ? snapshot : previous;
        bool combineState = state == existing.State;
        snapshots[existing.Index] = representative with
        {
            Volume = combineState ? Math.Max(previous.Volume, snapshot.Volume) : representative.Volume,
            IsMuted = combineState ? previous.IsMuted && snapshot.IsMuted : representative.IsMuted,
            SessionCount = previous.SessionCount + snapshot.SessionCount,
            ActiveDeviceUse = active && combineState && !string.Equals(previous.EndpointId, snapshot.EndpointId, StringComparison.OrdinalIgnoreCase)
                ? AudioSessionDeviceUse.Multiple : representative.ActiveDeviceUse,
        };
        if (preferIncoming)
        {
            _processes[pid] = (existing.Index, state);
        }
        return true;
    }
}
