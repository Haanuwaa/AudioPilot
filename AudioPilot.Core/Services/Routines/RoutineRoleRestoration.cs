using AudioPilot.Logging;
using NAudio.CoreAudioApi;

namespace AudioPilot.Services.Routines;

internal readonly record struct RoutineRoleSwitchResult(bool Success, string? DeviceName, IRoutineAudioChange? Change = null, bool Changed = false);

/// <summary>Restores only role assignments still owned by a routine, including protection against external A-B-A changes.</summary>
internal sealed class RoutineRoleRestoration : IRoutineAudioChange
{
    private static readonly Lock OwnersLock = new();
    private static readonly Dictionary<(bool Playback, Role Role), RoutineRoleRestoration> Owners = [];
    private readonly bool _playback;
    private readonly string _targetId;
    private readonly Dictionary<Role, string?> _previous;
    private readonly HashSet<Role> _invalid = [];
    private readonly Func<Role, string?> _read;
    private readonly Action<string, Role> _apply;
    private readonly Action<Action<DataFlow, Role, string?>> _unsubscribe;
    private readonly Func<string, bool>? _isEndpointActive;
    private readonly Action<string>? _beforeApply;
    private readonly Action<bool, Role, string>? _roleRestored;
    private readonly Logger _logger;
    private bool _claimed;
    private int _disposed;
    internal RoutineRoleRestoration(bool playback, string targetId, IEnumerable<Role> roles,
        Func<Role, string?> read, Action<string, Role> apply,
        Action<Action<DataFlow, Role, string?>> subscribe, Action<Action<DataFlow, Role, string?>> unsubscribe, Logger logger,
        Func<string, bool>? isEndpointActive = null, Action<string>? beforeApply = null,
        Action<bool, Role, string>? roleRestored = null)
    {
        _playback = playback;
        _targetId = targetId;
        _read = read;
        _apply = apply;
        _unsubscribe = unsubscribe;
        _isEndpointActive = isEndpointActive;
        _beforeApply = beforeApply;
        _roleRestored = roleRestored;
        _logger = logger;
        _previous = roles.ToDictionary(role => role, role => DeviceRoleSwitchEngine.ReadDefaultDeviceId(read, role));
        subscribe(OnChanged);
    }

    internal bool Playback => _playback;
    internal string? RestoredDeviceId { get; private set; }
    internal bool AlreadySelected => _previous.Values.All(id => string.Equals(id, _targetId, StringComparison.OrdinalIgnoreCase));

    internal void Claim()
    {
        lock (OwnersLock)
        {
            _claimed = true;
            foreach (Role role in _previous.Keys)
            {
                var key = (_playback, role);
                if (Owners.TryGetValue(key, out var previous) && !ReferenceEquals(previous, this)) previous._invalid.Add(role);
                Owners[key] = this;
            }
        }
    }

    private void OnChanged(DataFlow flow, Role role, string? id)
    {
        if (flow != (_playback ? DataFlow.Render : DataFlow.Capture) || !_previous.ContainsKey(role)) return;
        if (!string.Equals(id, _targetId, StringComparison.OrdinalIgnoreCase))
        {
            lock (OwnersLock)
            {
                if (!_claimed) return;
                _invalid.Add(role);
            }
        }
    }

    private bool IsOwner(Role role, bool afterWrite = false)
    {
        // Our own restore can invalidate the original assignment via OnChanged.
        // After a write, still require that no other routine has taken ownership.
        lock (OwnersLock)
            return Volatile.Read(ref _disposed) == 0 && (afterWrite || !_invalid.Contains(role))
                && Owners.TryGetValue((_playback, role), out var owner) && ReferenceEquals(owner, this);
    }

    private void RollBackIfStillOwned(Role role)
    {
        var current = DeviceRoleSwitchEngine.ReadDefaultDeviceId(_read, role);
        if (!string.Equals(current, _previous[role], StringComparison.OrdinalIgnoreCase) || !IsOwner(role, afterWrite: true)) return;
        _apply(_targetId, role);
        _roleRestored?.Invoke(_playback, role, _targetId);
    }

    private bool TryReadSelection(Role role, RoutineRestoreReport? report, out string? current)
    {
        try
        {
            current = DeviceRoleSwitchEngine.ReadDefaultDeviceId(_read, role);
            if (string.IsNullOrWhiteSpace(current))
            {
                current = null;
                if (report != null) report.Unavailable++;
            }
            return true;
        }
        catch (Exception ex)
        {
            current = null;
            if (report != null) report.Failed++;
            _logger.Warning("RoutineRoles", $"routine-role-read-failed | playback={_playback} role={role}", nameof(Restore), ex);
            return false;
        }
    }

    public void Restore(RoutineRestoreReport? report = null)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        ComThreadingHelper.RunOnCoreAudioThread(() =>
        {
            List<RoleEdit> toRestore = [];
            foreach (var (role, previousId) in _previous)
            {
                if (string.IsNullOrWhiteSpace(previousId) || string.Equals(previousId, _targetId, StringComparison.OrdinalIgnoreCase)) continue;
                if (!IsOwner(role))
                {
                    if (report != null) report.Superseded++;
                    continue;
                }
                if (_isEndpointActive != null && !_isEndpointActive(previousId))
                {
                    if (report != null) report.Unavailable++;
                    _logger.Debug("RoutineRoles", () => $"routine-role-restore-skipped | playback={_playback} role={role} reason=endpoint-inactive");
                    continue;
                }

                if (!TryReadSelection(role, report, out var current)) return;
                if (current == null) continue;
                if (!string.Equals(current, _targetId, StringComparison.OrdinalIgnoreCase))
                {
                    if (report != null) report.Changed++;
                    continue;
                }
                toRestore.Add(new(role, previousId));
            }

            if (toRestore.Count == 0) return;

            if (_beforeApply != null)
            {
                HashSet<string> prepared = [with(StringComparer.OrdinalIgnoreCase)];
                foreach (var (_, previousId) in toRestore)
                {
                    if (!prepared.Add(previousId)) continue;
                    try { _beforeApply(previousId); }
                    catch (Exception ex)
                    {
                        // A required mute could not be confirmed. Abort before any
                        // role write, including one that would also move a linked role.
                        if (report != null) report.Failed++;
                        _logger.Warning("RoutineRoles", $"routine-role-restore-prepare-failed | playback={_playback}", nameof(Restore), ex);
                        return;
                    }
                }
            }

            List<Role> attemptedRoles = [];
            RoleEdit? regularWrite = null;
            Role? linkedRole = null;
            foreach (var assignment in toRestore)
            {
                var (role, previousId) = assignment;
                // A read error stops further writes. Only a failed setter can
                // require rollback of assignments already made by this pass.
                if (!TryReadSelection(role, report, out var current)) break;
                if (current == null) continue;
                if (!string.Equals(current, _targetId, StringComparison.OrdinalIgnoreCase))
                {
                    if (assignment.RestoredByPair(regularWrite, current) && IsOwner(role, afterWrite: true))
                    {
                        linkedRole = role;
                        _roleRestored?.Invoke(_playback, role, previousId);
                    }
                    else if (report != null) report.Changed++;
                    continue;
                }
                if (!IsOwner(role))
                {
                    if (report != null) report.Superseded++;
                    continue;
                }
                attemptedRoles.Add(role);
                try
                {
                    _apply(previousId, role);
                }
                catch (Exception ex)
                {
                    if (report != null) report.Failed++;
                    _logger.Warning("RoutineRoles", $"routine-role-restore-failed | playback={_playback} role={role}", nameof(Restore), ex);
                    // A setter can report failure after applying. Only undo assignments
                    // that still match this attempt, including the failing role.
                    foreach (Role rollbackRole in attemptedRoles)
                    {
                        try { RollBackIfStillOwned(rollbackRole); }
                        catch (Exception rollbackEx) { _logger.Warning("RoutineRoles", $"routine-role-restore-rollback-failed | playback={_playback} role={rollbackRole}", nameof(Restore), rollbackEx); }
                    }

                    return;
                }
                _roleRestored?.Invoke(_playback, role, previousId);
                if (role != Role.Communications) regularWrite = assignment;
            }

            // A later write can move an earlier role. Verify the final selections
            // outside the rollback path so a read failure cannot trigger more writes.
            foreach (var (role, previousId) in toRestore)
            {
                if (role != linkedRole && !attemptedRoles.Contains(role)) continue;
                if (!TryReadSelection(role, report, out var current) || current == null) continue;
                if (string.Equals(current, previousId, StringComparison.OrdinalIgnoreCase))
                {
                    if (role != linkedRole) RestoredDeviceId = previousId;
                    _logger.Debug("RoutineRoles", () => $"routine-role-restored | playback={_playback} role={role}");
                }
                else if (report != null)
                {
                    if (string.Equals(current, _targetId, StringComparison.OrdinalIgnoreCase)) report.Failed++;
                    else report.Changed++;
                }
            }
        });
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _unsubscribe(OnChanged); }
        finally
        {
            lock (OwnersLock)
                foreach (Role role in _previous.Keys)
                    if (Owners.TryGetValue((_playback, role), out var owner) && ReferenceEquals(owner, this)) Owners.Remove((_playback, role));
        }
    }
}
