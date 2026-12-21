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
    private readonly Logger _logger;
    private bool _claimed;
    private int _disposed;
    internal RoutineRoleRestoration(bool playback, string targetId, IEnumerable<Role> roles,
        Func<Role, string?> read, Action<string, Role> apply,
        Action<Action<DataFlow, Role, string?>> subscribe, Action<Action<DataFlow, Role, string?>> unsubscribe, Logger logger,
        Func<string, bool>? isEndpointActive = null, Action<string>? beforeApply = null)
    {
        _playback = playback;
        _targetId = targetId;
        _read = read;
        _apply = apply;
        _unsubscribe = unsubscribe;
        _isEndpointActive = isEndpointActive;
        _beforeApply = beforeApply;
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

    public void Restore(RoutineRestoreReport? report = null)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        ComThreadingHelper.RunOnCoreAudioThread(() =>
        {
            List<(Role Role, string PreviousId)> toRestore = [];
            foreach (var (role, previousId) in _previous)
            {
                if (string.IsNullOrWhiteSpace(previousId) || string.Equals(previousId, _targetId, StringComparison.OrdinalIgnoreCase)) continue;
                lock (OwnersLock)
                {
                    if (!_claimed || _invalid.Contains(role) || !Owners.TryGetValue((_playback, role), out var owner) || !ReferenceEquals(owner, this))
                    {
                        if (report != null) report.Superseded++;
                        continue;
                    }
                }
                if (_isEndpointActive != null && !_isEndpointActive(previousId))
                {
                    if (report != null) report.Unavailable++;
                    _logger.Debug("RoutineRoles", () => $"routine-role-restore-skipped | playback={_playback} role={role} reason=endpoint-inactive");
                    continue;
                }

                if (!string.Equals(DeviceRoleSwitchEngine.ReadDefaultDeviceId(_read, role), _targetId, StringComparison.OrdinalIgnoreCase))
                {
                    if (report != null) report.Changed++;
                    continue;
                }
                toRestore.Add((role, previousId));
            }

            if (toRestore.Count == 0) return;

            if (_beforeApply != null)
            {
                HashSet<string> prepared = [with(StringComparer.OrdinalIgnoreCase)];
                foreach (var (_, previousId) in toRestore)
                {
                    if (!prepared.Add(previousId)) continue;
                    try { _beforeApply(previousId); }
                    catch (Exception ex) { _logger.Warning("RoutineRoles", $"routine-role-restore-prepare-failed | playback={_playback}", nameof(Restore), ex); }
                }
            }

            List<Role> appliedRoles = [];
            string? lastRestoredId = null;
            foreach (var (role, previousId) in toRestore)
            {
                try
                {
                    _apply(previousId, role);
                    appliedRoles.Add(role);
                    lastRestoredId = previousId;
                    _logger.Debug("RoutineRoles", () => $"routine-role-restored | playback={_playback} role={role} verified={string.Equals(DeviceRoleSwitchEngine.ReadDefaultDeviceId(_read, role), previousId, StringComparison.OrdinalIgnoreCase)}");
                }
                catch (Exception ex)
                {
                    if (report != null) report.Failed++;
                    _logger.Warning("RoutineRoles", $"routine-role-restore-failed | playback={_playback} role={role}", nameof(Restore), ex);
                    foreach (Role rollbackRole in appliedRoles)
                    {
                        try { _apply(_targetId, rollbackRole); }
                        catch (Exception rollbackEx) { _logger.Warning("RoutineRoles", $"routine-role-restore-rollback-failed | playback={_playback} role={rollbackRole}", nameof(Restore), rollbackEx); }
                    }

                    lastRestoredId = null;
                    break;
                }
            }

            if (lastRestoredId != null)
            {
                RestoredDeviceId = lastRestoredId;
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
