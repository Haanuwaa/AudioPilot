using AudioPilot.Models;

namespace AudioPilot.Services.Routines;

/// <summary>
/// Captures the previous default device state for a stateful routine activation.
/// </summary>
/// <remarks>
/// Stateful routines keep enough activation context to restore prior defaults when the last active session
/// for a trigger path ends, without treating device-change routines as sticky sessions.
/// </remarks>
internal readonly record struct RoutineAudioRestoreSnapshot(
    string PreviousOutputDeviceId,
    string PreviousOutputDeviceName,
    string PreviousInputDeviceId,
    string PreviousInputDeviceName,
    float? PreviousOutputVolumePercent = null,
    bool? PreviousOutputMuted = null,
    float? PreviousInputVolumePercent = null,
    bool? PreviousInputMuted = null,
    RoutineAudioRestoration? AudioRestoration = null);

internal sealed class RoutineAppAudioRuleSessionTracker
{
    private readonly Lock _sync = new();
    internal IReadOnlyList<RoutineLaunchRoute>? LaunchRoutes { get; set; }
    private readonly HashSet<string> _appliedKeys = [with(StringComparer.OrdinalIgnoreCase)];

    internal RoutineAppAudioRuleSessionTracker(IEnumerable<string>? initialKeys = null)
    {
        if (initialKeys != null)
        {
            _appliedKeys.UnionWith(initialKeys);
        }
    }

    internal HashSet<string> Snapshot()
    {
        lock (_sync)
        {
            return new HashSet<string>(_appliedKeys, StringComparer.OrdinalIgnoreCase);
        }
    }

    internal bool Contains(string key)
    {
        lock (_sync) return _appliedKeys.Contains(key);
    }

    internal void Record(IEnumerable<string>? keys)
    {
        if (keys == null) return;
        lock (_sync)
        {
            _appliedKeys.UnionWith(keys);
        }
    }
}

// One refresh owns this list. Query live audio keys against higher-priority trackers
// instead of copying every historical instance ID for every pass and pending lease.
internal sealed class RoutineAppAudioClaims
{
    private readonly List<(RoutineAppAudioRuleSessionTracker Tracker, long Sequence)> _claims = [];

    internal void Add(RoutineAppAudioRuleSessionTracker tracker, long sequence) => _claims.Add((tracker, sequence));

    internal bool Contains(string key, long? newerThan = null)
    {
        foreach (var (tracker, sequence) in _claims)
        {
            if ((!newerThan.HasValue || sequence > newerThan.Value) && tracker.Contains(key)) return true;
        }

        return false;
    }
}

internal sealed class RoutineStatefulSession(
    string sessionKey,
    string routineId,
    string routineName,
    RoutineTriggerKind triggerKind,
    long activationSequence,
    bool restorePreviousAudioOnDeactivate,
    RoutineAudioRestoreSnapshot? restoreSnapshot,
    int? rootProcessId = null,
    string routineConfigurationFingerprint = "",
    RoutineProcessSnapshot? processIdentity = null,
    RoutineAppAudioRuleSessionTracker? appAudioRuleTracker = null)
{
    public RoutineProcessSnapshot? ProcessIdentity { get; } = processIdentity;
    public RoutineAppOutputLease? RoutingLease { get; init; }
    internal RoutineTrigger? ActiveTrigger { get; init; }
    public string TriggerKey { get; init; } = routineId;
    public string ActionFingerprint { get; init; } = string.Empty;
    public IReadOnlyList<RoutineAppAudioRule> AppAudioRules { get; init; } = [];
    internal RoutineAppAudioRuleSessionTracker AppAudioRuleTracker { get; } = appAudioRuleTracker ?? new();
    public string SessionKey { get; } = sessionKey;
    public string RoutineId { get; } = routineId;
    public string RoutineName { get; } = routineName;
    public RoutineTriggerKind TriggerKind { get; } = triggerKind;
    public long ActivationSequence { get; } = activationSequence;
    public bool RestorePreviousAudioOnDeactivate { get; } = restorePreviousAudioOnDeactivate;
    public RoutineAudioRestoreSnapshot? RestoreSnapshot { get; } = restoreSnapshot;
    public int? RootProcessId { get; } = rootProcessId;
    public string RoutineConfigurationFingerprint { get; } = routineConfigurationFingerprint;

    internal HashSet<string> SnapshotAppliedAppAudioRuleSessionKeys() => AppAudioRuleTracker.Snapshot();

    internal void RecordAppliedAppAudioRuleSessionKeys(IEnumerable<string>? keys) => AppAudioRuleTracker.Record(keys);
}
