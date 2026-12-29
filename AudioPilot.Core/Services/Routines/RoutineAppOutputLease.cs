using AudioPilot.Models;
using RoutineAppStartProcessSnapshot = AudioPilot.Platform.RoutineProcessSnapshot;

namespace AudioPilot.Services.Routines;

internal readonly record struct RoutineOwnedRoute(uint ProcessId, bool Playback, string DeviceName);

internal sealed class RoutineAppOutputLease(
    string leaseKey,
    string routineId,
    string routineName,
    int rootProcessId,
    string triggerAppPath,
    string outputDeviceId,
    string outputDeviceName,
    string inputDeviceId = "",
    string inputDeviceName = "")
{
    public RoutineAppStartProcessSnapshot? ProcessIdentity { get; init; }
    public long? AutomaticActivationSequence { get; set; }
    public bool IsManual { get; init; }
    public Guid Generation { get; set; } = Guid.NewGuid();
    public string LeaseKey { get; } = leaseKey;
    public string RoutineId { get; set; } = routineId;
    public string RoutineName { get; set; } = routineName;
    public int RootProcessId { get; } = rootProcessId;
    public string TriggerAppPath { get; set; } = triggerAppPath;
    public string OutputDeviceId { get; set; } = outputDeviceId;
    public string? OutputDeviceStableId { get; set; }
    public string? InputDeviceStableId { get; set; }
    public string OutputDeviceName { get; set; } = outputDeviceName;
    public string InputDeviceId { get; set; } = inputDeviceId;
    public string InputDeviceName { get; set; } = inputDeviceName;
    public bool CompletionOverlayShown { get; set; }
    public bool SuppressCompletionOverlay { get; set; }
    internal RoutineDeferredSound? PendingSound { get; set; }
    public bool OutputManuallyOverridden { get; set; }
    public bool InputManuallyOverridden { get; set; }
    public decimal? AppVolumePercent { get; set; }
    public bool AppVolumeLowerOnly { get; set; }
    public RoutineMuteAction AppMuteAction { get; set; }
    public bool CaptureAppAudioRestore { get; set; }
    public bool AppAudioManuallyOverridden { get; set; }
    public bool HasAppAudioTarget => AppVolumePercent.HasValue || AppMuteAction != RoutineMuteAction.Unchanged;
    public DateTime CreatedUtc { get; init; } = DateTime.UtcNow;
    public HashSet<uint> AppliedOutputProcessIds { get; } = [];
    public HashSet<uint> AppliedInputProcessIds { get; } = [];
    public HashSet<uint> AppliedAppAudioProcessIds { get; } = [];
    internal List<RoutineAppSessionRestoreRecord> RestorableAppAudioSnapshots { get; } = [];

    // Most writes use the configured ID. Keep only exceptions for endpoints
    // reidentified by stable identity, which can differ across child processes.
    private Dictionary<(uint Pid, bool Output), string>? _remapped;
    internal string AppliedDevice(uint pid, bool output) =>
        _remapped?.GetValueOrDefault((pid, output)) ?? (output ? OutputDeviceId : InputDeviceId);

    internal void RecordDevice(uint pid, bool output, string? applied)
    {
        if (string.IsNullOrEmpty(applied) || string.Equals(applied, output ? OutputDeviceId : InputDeviceId, StringComparison.OrdinalIgnoreCase))
            _remapped?.Remove((pid, output));
        else
            (_remapped ??= [])[(pid, output)] = applied;
    }

    internal void ClearDevices(bool output)
    {
        var pids = output ? AppliedOutputProcessIds : AppliedInputProcessIds;
        if (_remapped != null)
            foreach (var pid in pids) _remapped.Remove((pid, output));
        pids.Clear();
    }

    internal void InheritDevices(RoutineAppOutputLease previous, bool output)
    {
        var pids = output ? previous.AppliedOutputProcessIds : previous.AppliedInputProcessIds;
        (output ? AppliedOutputProcessIds : AppliedInputProcessIds).UnionWith(pids);
        if (previous._remapped != null)
            foreach (var pid in pids) RecordDevice(pid, output, previous.AppliedDevice(pid, output));
    }

    internal CycleDevice? ResolveTarget(bool playback, IReadOnlyList<CycleDevice> activeDevices) =>
        AudioPilot.Helpers.PersistedAudioDeviceResolver.TryResolveMatch(new CycleDevice
        {
            Id = playback ? OutputDeviceId : InputDeviceId,
            Name = playback ? OutputDeviceName : InputDeviceName,
            StableId = playback ? OutputDeviceStableId : InputDeviceStableId,
        }, activeDevices);

    public RoutineAppOutputLease Clone()
    {
        var clone = new RoutineAppOutputLease(LeaseKey, RoutineId, RoutineName, RootProcessId, TriggerAppPath, OutputDeviceId, OutputDeviceName, InputDeviceId, InputDeviceName)
        {
            OutputDeviceStableId = OutputDeviceStableId,
            InputDeviceStableId = InputDeviceStableId,
            CompletionOverlayShown = CompletionOverlayShown,
            SuppressCompletionOverlay = SuppressCompletionOverlay,
            PendingSound = PendingSound,
            OutputManuallyOverridden = OutputManuallyOverridden,
            InputManuallyOverridden = InputManuallyOverridden,
            AppVolumePercent = AppVolumePercent,
            AppVolumeLowerOnly = AppVolumeLowerOnly,
            AppMuteAction = AppMuteAction,
            CaptureAppAudioRestore = CaptureAppAudioRestore,
            AppAudioManuallyOverridden = AppAudioManuallyOverridden,
            CreatedUtc = CreatedUtc,
            _remapped = _remapped == null ? null : new(_remapped),
            Generation = Generation,
            AutomaticActivationSequence = AutomaticActivationSequence,
            IsManual = IsManual,
            ProcessIdentity = ProcessIdentity,
        };
        clone.AppliedOutputProcessIds.UnionWith(AppliedOutputProcessIds);
        clone.AppliedInputProcessIds.UnionWith(AppliedInputProcessIds);
        clone.AppliedAppAudioProcessIds.UnionWith(AppliedAppAudioProcessIds);
        clone.RestorableAppAudioSnapshots.AddRange(RestorableAppAudioSnapshots);
        return clone;
    }
}

// Lease snapshots share this state until routing completes or the lease is retired.
internal sealed class RoutineDeferredSound(bool alreadyChanged)
{
    private const int Waiting = 0;
    private const int Changed = 1;
    private const int Consumed = 2;
    private int _state = alreadyChanged ? Changed : Waiting;

    internal void RecordChange() => Interlocked.CompareExchange(ref _state, Changed, Waiting);

    internal bool TryConsume() => Interlocked.Exchange(ref _state, Consumed) == Changed;

    internal void Cancel() => Interlocked.Exchange(ref _state, Consumed);
}

internal readonly record struct RoutineAppStartMatch(AudioRoutine Routine, int ProcessId);
internal readonly record struct RoutineAppStartSnapshotSet(
    IReadOnlyList<RoutineAppStartProcessSnapshot> Snapshots,
    Dictionary<int, RoutineAppStartProcessSnapshot> SnapshotsByPid);
