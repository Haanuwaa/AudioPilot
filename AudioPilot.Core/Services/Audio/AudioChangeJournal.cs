using NAudio.CoreAudioApi;

namespace AudioPilot.Services.Audio;

internal enum AudioEditKind { OutputVolume, Sessions, Route, Device, OutputMute, AppMute }
internal enum AudioEditSource { Unspecified, Mixer, Shortcut, Tray, Controller }
// Only a verified transition is recorded, so the earlier state is always the inverse.
internal readonly record struct MuteEdit(uint Pid, string Instance, bool Applied, float Level)
{
    internal bool Matches(bool muted, float level) =>
        muted == Applied && (!Applied || (level is >= 0 and <= 1 && level <= Level + 0.0001f));
}
internal readonly record struct VolumeEdit(uint Pid, string Instance, float Before, float Applied);
internal readonly record struct RoleEdit(Role Role, string Previous)
{
    // Windows can move both regular defaults with one write. Only accept the
    // observed destination when this pass actually wrote it to the other role.
    internal bool RestoredByPair(RoleEdit? written, string? current) =>
        written is { } other && (Role, other.Role) is (Role.Console, Role.Multimedia) or (Role.Multimedia, Role.Console)
        && string.Equals(Previous, other.Previous, StringComparison.OrdinalIgnoreCase)
        && string.Equals(Previous, current, StringComparison.OrdinalIgnoreCase);
}
internal sealed record AudioEdit(AudioEditKind Kind, bool Playback, string? Destination = null,
    VolumeEdit[]? Levels = null, RoleEdit[]? Roles = null, uint ProcessId = 0, long Started = 0, string? Previous = null,
    string? OperationId = null, AudioEditSource Source = AudioEditSource.Unspecified, MuteEdit[]? Mutes = null)
{
    internal DateTimeOffset At { get; } = DateTimeOffset.Now;
    internal bool Includes(uint pid) => ProcessId == pid || Levels?.Any(level => level.Pid == pid) == true || Mutes?.Any(mute => mute.Pid == pid) == true;
}

// Session-only receipts. No delegates, UI rows, audio objects, or references to running processes.
internal sealed class AudioChangeJournal(TimeProvider? clock = null)
{
    private readonly TimeProvider _time = clock ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private readonly List<(AudioEdit Edit, long At, bool Claimed)> _entries = [];
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    internal AudioEdit[] Snapshot(bool latestOnly = false)
    {
        lock (_gate)
        {
            Prune();
            if (_entries.Count == 0) return [];
            var results = new AudioEdit[_entries.Count];
            int count = 0;
            for (int i = 0; i < _entries.Count; i++)
                if (!_entries[i].Claimed && (!latestOnly || IsLatest(i))) results[count++] = _entries[i].Edit;
            if (count != results.Length) Array.Resize(ref results, count);
            return results;
        }
    }

    internal bool HasOperation(string id)
    {
        lock (_gate)
        {
            Prune();
            for (int i = 0; i < _entries.Count; i++)
                if (_entries[i].Edit.OperationId == id) return IsLatest(i);
            return false;
        }
    }

    // Matching a current scalar alone is insufficient after A → B → C → B.
    // A group must still be the latest edit for every member.
    private bool IsLatest(int index)
    {
        if (_entries[index].Claimed) return false;
        var edit = _entries[index].Edit;
        for (int i = 0; i < index; i++)
        {
            var newer = _entries[i].Edit;
            if (newer.Kind != edit.Kind || newer.Playback != edit.Playback) continue;
            if (edit.Kind == AudioEditKind.Route)
            {
                if (newer.ProcessId == edit.ProcessId && newer.Started == edit.Started) return false;
            }
            else if (edit.Mutes is { } mutes)
            {
                foreach (var mute in mutes)
                    foreach (var other in newer.Mutes!)
                        if (mute.Pid == other.Pid && string.Equals(mute.Instance, other.Instance, StringComparison.OrdinalIgnoreCase)) return false;
            }
            else if (edit.Kind == AudioEditKind.Device)
            {
                foreach (var role in edit.Roles!)
                    foreach (var other in newer.Roles!)
                        if (role.Role == other.Role) return false;
            }
            else
            {
                foreach (var level in edit.Levels!)
                    foreach (var other in newer.Levels!)
                        if (level.Pid == other.Pid && string.Equals(level.Instance, other.Instance, StringComparison.OrdinalIgnoreCase)) return false;
            }
        }
        return true;
    }

    internal bool IsCurrent(AudioEdit edit)
    {
        lock (_gate)
        {
            Prune();
            int index = _entries.FindIndex(entry => ReferenceEquals(entry.Edit, edit));
            return index >= 0 && IsLatest(index);
        }
    }

    // While restoring, and after a failed or partial restore, keep older overlapping
    // changes hidden. Only a verified restoration can expose the previous change.
    internal bool TryClaim(AudioEdit edit)
    {
        lock (_gate)
        {
            Prune();
            int i = _entries.FindIndex(entry => ReferenceEquals(entry.Edit, edit));
            if (i < 0 || !IsLatest(i)) return false;
            _entries[i] = (edit, _entries[i].At, true);
            return true;
        }
    }

    internal void ConfirmRestored(AudioEdit edit)
    {
        lock (_gate)
        {
            int i = _entries.FindIndex(entry => entry.Claimed && ReferenceEquals(entry.Edit, edit));
            if (i >= 0) _entries.RemoveAt(i);
        }
    }

    private void Prune()
    {
        while (_entries.Count > 0 && _time.GetElapsedTime(_entries[^1].At) >= Lifetime)
            _entries.RemoveAt(_entries.Count - 1);
    }

    internal void Clear()
    {
        lock (_gate) _entries.Clear();
    }

    internal void DefaultChanged(DataFlow flow, Role role, string? id)
    {
        lock (_gate)
        {
            if (_entries.Count == 0) return;
            _entries.RemoveAll(entry => entry.Edit.Kind == AudioEditKind.Device
                && entry.Edit.Playback == (flow == DataFlow.Render)
                && entry.Edit.Roles!.Any(r => r.Role == role)
                && !string.Equals(entry.Edit.Destination, id, StringComparison.OrdinalIgnoreCase));
        }
    }

    internal void Record(AudioEdit edit)
    {
        // Only retain receipts that can be compared for overlap and restored.
        if (edit.Kind switch
        {
            AudioEditKind.Device => string.IsNullOrEmpty(edit.Destination) || edit.Roles is not { Length: > 0 },
            AudioEditKind.OutputVolume => edit.Levels is not { Length: 1 },
            AudioEditKind.Sessions => edit.Levels == null,
            AudioEditKind.Route => edit.ProcessId == 0 || edit.Started <= 0,
            AudioEditKind.OutputMute or AudioEditKind.AppMute => false,
            _ => true,
        }) return;

        lock (_gate)
        {
            Prune();
            if (edit.Kind is AudioEditKind.OutputMute or AudioEditKind.AppMute)
            {
                if (!edit.Playback || edit.Mutes is not { Length: > 0 and <= 128 } mutes || edit.Levels != null) return;
                bool output = edit.Kind == AudioEditKind.OutputMute;
                HashSet<string>? seen = mutes.Length > 1 ? new(StringComparer.OrdinalIgnoreCase) : null;
                foreach (var mute in mutes)
                    if ((mute.Pid == 0) != output || string.IsNullOrWhiteSpace(mute.Instance)
                        || mute.Level is not (>= 0 and <= 1) || seen?.Add(mute.Instance) == false) return;
            }
            else if (edit.Mutes != null) return;
            if (edit.Levels is { } levels)
            {
                if (levels.Length is 0 or > 128 || levels.Any(static l => string.IsNullOrEmpty(l.Instance)
                    || !(l.Before is >= 0 and <= 1) || !(l.Applied is >= 0 and <= 1))) return;
                if (_entries.Count > 0 && !_entries[0].Claimed && _entries[0].Edit.Levels is { } last && last.Length == levels.Length
                    && _entries[0].Edit.Kind == edit.Kind && _entries[0].Edit.Playback == edit.Playback
                    && _entries[0].Edit.Source == edit.Source
                    && _time.GetElapsedTime(_entries[0].At).TotalMilliseconds <= 900
                    && CanCombine(last, levels))
                {
                    for (int i = 0; i < levels.Length; i++) levels[i] = levels[i] with { Before = last[i].Before };
                    _entries.RemoveAt(0);
                }
                if (!levels.Any(static l => Math.Abs(l.Before - l.Applied) > 0.0001f)) return;
            }
            _entries.Insert(0, (edit, _time.GetTimestamp(), false));
            if (_entries.Count > 20) _entries.RemoveAt(20);
        }
    }

    private static bool CanCombine(VolumeEdit[] last, VolumeEdit[] next)
    {
        for (int i = 0; i < last.Length; i++)
            if (last[i].Instance != next[i].Instance || last[i].Pid != next[i].Pid ||
                Math.Abs(last[i].Applied - next[i].Before) > 0.0001f) return false;
        return true;
    }
}

// The role engine already reads each original assignment for rollback. Only explicit
// desktop switches enter this scope, and failed or cancelled requests never publish it.
internal sealed class ManualSwitchReceipt(bool playback, string operationId) : IDisposable
{
    private static readonly AsyncLocal<ManualSwitchReceipt?> Current = new();
    private readonly ManualSwitchReceipt? _parent = Current.Value;
    private AudioEdit? _pending;
    internal static ManualSwitchReceipt Begin(bool output, string id) => Current.Value = new(output, id);

    internal readonly record struct SwitchScope(bool CommunicationsExcluded, string? PreviousDevice, string? Destination);
    private SwitchScope _scope;

    // The verified switch owns the scope. A reconnect confirmation without a write
    // must not inherit a previous observation, even within the same async operation.
    internal static SwitchScope TakeScope(bool output)
    {
        if (Current.Value is not { } receipt || receipt.Playback != output) return default;
        var scope = receipt._scope;
        receipt._scope = default;
        return scope;
    }

    internal static void Capture(bool output, string destination, Dictionary<Role, string?> originals)
    {
        if (Current.Value is not { } receipt || output != receipt.Playback) return;
        bool excluded = originals.Count > 0 && !originals.ContainsKey(Role.Communications);
        // A split console/media default has no unambiguous previous device.
        receipt._scope = !excluded && originals.TryGetValue(Role.Multimedia, out string? previous)
            && !string.IsNullOrEmpty(previous) && originals.TryGetValue(Role.Console, out string? console)
            && string.Equals(console, previous, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(previous, destination, StringComparison.OrdinalIgnoreCase)
            ? new(false, previous, destination) : new(excluded, null, null);

        if (originals.Values.Any(string.IsNullOrEmpty)) return;
        RoleEdit[] changed = [.. originals.Where(p => !string.Equals(p.Value, destination, StringComparison.OrdinalIgnoreCase))
            .Select(static p => new RoleEdit(p.Key, p.Value!))];
        if (changed.Length > 0)
            receipt._pending = new(AudioEditKind.Device, output, destination, Roles: changed, OperationId: receipt.Id);
    }

    private bool Playback => playback;
    private string Id => operationId;
    internal void Commit(AudioChangeJournal journal)
    {
        if (_pending != null) journal.Record(_pending);
    }
    public void Dispose() => Current.Value = _parent;
}
