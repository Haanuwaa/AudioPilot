using AudioPilot.Models;

namespace AudioPilot.Services.Routines;

// Only the two device IDs can cross a restart. Every process-bound callback
// is released with the old instance, including when the next launch is silent.
internal readonly record struct RoutineRouteBaseline(string Applied, string? Original);

internal interface IRoutineRouteChange : IRoutineAudioChange
{
    RoutineRouteBaseline? DetachForRestart();
    void Inherit(RoutineRouteBaseline prior);
}

/// <summary>One app per activation. Access is serialized by the lifetime audio gate.</summary>
internal sealed class RoutineLaunchRoute
{
    private readonly Slot? _output;
    private readonly Slot? _input;
    private volatile int _pid;
    private long _started;
    private bool _exactIdentity;
    internal int ProcessId => _pid;
    internal long StartTimeUtcTicks => _started;
    // Session callbacks consult demand outside the serialized audio operation.
    private volatile bool _pendingOutput;
    private volatile bool _pendingInput;
    internal bool PendingOutput => _pendingOutput;
    internal bool PendingInput => _pendingInput;
    internal bool Pending => PendingOutput || PendingInput;
    internal string AppPath { get; }
    internal bool NeedsAppId { get; }
    internal bool Enabled => Output != null || Input != null;
    internal RoutineDeviceReference? Output { get; private set; }
    internal RoutineDeviceReference? Input { get; private set; }

    internal RoutineLaunchRoute(RoutineAppAudioRule rule, RoutineProcessSnapshot? initial, List<IRoutineAudioChange>? restoration)
    {
        AppPath = rule.AppPath;
        NeedsAppId = RoutineTriggerPathHelper.LooksLikePackagedAppId(AppPath);
        Output = rule.Output;
        Input = rule.Input;
        _pid = initial?.ProcessId ?? 0;
        _started = initial?.StartTimeUtcTicks ?? 0;
        _exactIdentity = initial is { } process && IsExactIdentity(process);
        // Each slot owns at most one live process, even across many restarts.
        if (restoration == null) return;
        if (Output != null) restoration.Add(_output = new());
        if (Input != null) restoration.Add(_input = new());
    }

    internal bool Matches(RoutineProcessSnapshot process) =>
        Enabled && RoutineApplicationRouting.IsRoutineAppDirectMatch(AppPath, process);

    // Normal routing also recognizes launcher children and package families.
    // Those broader matches are insufficient to transfer a saved preference.
    private bool IsExactIdentity(RoutineProcessSnapshot process) =>
        !process.IdentityUnavailable && string.Equals(AppPath, NeedsAppId ? process.AppUserModelId : process.ExecutablePath,
            StringComparison.OrdinalIgnoreCase);

    internal void Override(bool playback, uint? pid, IReadOnlyList<RoutineProcessSnapshot> processes)
    {
        if (pid != null && pid != _pid && !processes.Any(p => p.ProcessId == pid && Matches(p))) return;
        SetPending(playback, false);
        if (playback) Output = null;
        else Input = null;
    }

    internal void SetPending(bool playback, bool pending)
    {
        if ((playback ? _output : _input) is { } slot) slot.DeferredWithoutWrite = pending;
        if (playback) _pendingOutput = pending;
        else _pendingInput = pending;
    }

    // Stop listening for the dead process. A launch that never opened audio
    // did not replace the saved preference, so the slot can still verify it.
    internal void StopWaitingForProcess() => _pendingOutput = _pendingInput = false;

    internal bool IsSameLaunch(RoutineProcessSnapshot process) =>
        process.ProcessId == _pid && process.StartTimeUtcTicks == _started && _started > 0 && Matches(process);

    internal void Own(bool playback, IRoutineAudioChange change)
    {
        var slot = playback ? _output : _input;
        if (slot == null) change.Dispose();
        else slot.Own(change);
    }

    internal bool Restore => _output != null || _input != null;

    // Consume a launch before touching Windows. Repeated notifications, helper
    // processes and a later manual change must never cause a second write.
    internal bool Begin(RoutineProcessSnapshot process, IReadOnlyList<RoutineProcessSnapshot> all)
    {
        if (!Matches(process) || process.StartTimeUtcTicks is not > 0 || process.StartTimeUtcTicks <= _started) return false;
        if (_pid > 0 && all.Any(p => p.ProcessId == _pid &&
            (p.IdentityUnavailable || p.StartTimeUtcTicks == null || p.StartTimeUtcTicks == _started))) return false;
        bool exact = IsExactIdentity(process);
        _output?.Begin(_exactIdentity && exact);
        _input?.Begin(_exactIdentity && exact);
        _exactIdentity = exact;
        StopWaitingForProcess();
        _pid = process.ProcessId;
        _started = process.StartTimeUtcTicks.Value;
        return true;
    }

    private sealed class Slot : IRoutineAudioChange
    {
        private IRoutineAudioChange? _change;
        private RoutineRouteBaseline? _prior;
        internal bool DeferredWithoutWrite { get; set; }

        internal void Begin(bool sameApp)
        {
            bool carry = sameApp && DeferredWithoutWrite && _change == null;
            DeferredWithoutWrite = false;
            if (sameApp && _change is IRoutineRouteChange route)
            {
                _prior = route.DetachForRestart();
                _change = null;
            }
            else if (!carry) Dispose();
        }

        internal void Own(IRoutineAudioChange change)
        {
            _change = change;
            if (_prior is { } prior && change is IRoutineRouteChange route) route.Inherit(prior);
            _prior = null;
        }

        public void Restore(RoutineRestoreReport? report = null)
        {
            if (_change != null) _change.Restore(report);
            else if (DeferredWithoutWrite && _prior != null && report != null) report.Unavailable++;
        }

        public void Dispose()
        {
            _change?.Dispose();
            _change = null;
            _prior = null;
        }
    }
}
