using System.Runtime.InteropServices;
using AudioPilot.Models;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace AudioPilot.Services.Routines;

/// <summary>One read-only check or observation pass. No COM objects, titles or audio samples survive discovery.</summary>
internal sealed partial class RoutineStateReader
{
    private readonly Func<bool, ActivitySnapshot?> _capture;
    private readonly Func<bool, IReadOnlyList<CycleDevice>> _inventory;
    private readonly Func<bool, string?> _defaultId;
    private readonly IRoutineProcessSnapshotProvider? _processes;
    private readonly Func<int?>? _foreground;
    private readonly Func<string?>? _readTitle;
    private nint _foregroundWindow;
    private Direction? _output;
    private Direction? _input;
    private Dictionary<(int, RoutineProcessSnapshotCaptureOptions), RoutineProcessSnapshot?>? _identities;
    private int? _foregroundPid;
    private bool _foregroundRead;

    internal RoutineStateReader(AudioDeviceService audio) : this(() => audio, null) { }

    internal RoutineStateReader(Func<AudioDeviceService> getAudio, IRoutineProcessSnapshotProvider? processes)
        : this(
            playback => ComThreadingHelper.RunOnCoreAudioThread(() => Capture(getAudio(), playback)),
            playback => ComThreadingHelper.RunOnCoreAudioThread(() => getAudio().ReadActiveDeviceInventory(playback)),
            playback => ComThreadingHelper.RunOnCoreAudioThread(() =>
            {
                var audio = getAudio();
                using var device = playback ? audio.TryGetPlaybackDeviceForRoutine(null) : audio.TryGetRecordingDeviceForRoutine(null);
                return device?.ID;
            }),
            processes,
            foreground: null)
    { }

    internal RoutineStateReader(Func<bool, ActivitySnapshot?> capture, Func<bool, IReadOnlyList<CycleDevice>> inventory,
        Func<bool, string?> defaultId, IRoutineProcessSnapshotProvider? processes, Func<int?>? foreground, Func<string?>? readTitle = null)
    {
        _capture = capture;
        _inventory = inventory;
        _defaultId = defaultId;
        _processes = processes;
        _foreground = foreground;
        _readTitle = readTitle;
    }

    internal sealed class ActivitySnapshot
    {
        internal Dictionary<string, bool?> Devices { get; } = [with(StringComparer.OrdinalIgnoreCase)];
        internal HashSet<int> Pids { get; } = [];
        internal bool Complete { get; set; } = true;
        internal bool EnumerationFailed { get; set; }
    }

    private sealed class Direction(ActivitySnapshot? snapshot)
    {
        internal ActivitySnapshot? Snapshot { get; } = snapshot;
        internal IReadOnlyList<CycleDevice>? Inventory;
        internal bool DefaultRead;
        internal string? DefaultId;
    }

    private Direction Read(bool playback) => playback ? _output ??= new(_capture(true)) : _input ??= new(_capture(false));

    // A disappearing endpoint can invalidate its COM handle between the session and
    // identity reads. Keep observations of other endpoints and applications usable.
    private static T? ReadEndpoint<T>(Func<bool, T?> lookup, bool playback) where T : class
    {
        try { return lookup(playback); }
        catch (Exception ex) when (ex is COMException or InvalidComObjectException) { return null; }
    }

    // The monitor can still follow identifiable processes when another stream has no PID.
    // A partial enumeration is different: do not use it to infer an existing stream ended.
    internal HashSet<int>? MonitoredProcessIds(bool playback) => Read(playback).Snapshot is { EnumerationFailed: false } snapshot ? snapshot.Pids : null;

    internal bool? IsDeviceActive(RoutineDeviceActivity activity, bool missingIsInactive = false)
        => IsDeviceActive(activity, missingIsInactive, out _);

    internal bool? IsDeviceActive(RoutineDeviceActivity activity, bool missingIsInactive, out bool removed)
    {
        removed = false;
        if (!activity.IsValid) return null;
        var direction = Read(activity.Playback);
        if (direction.Snapshot is not { } snapshot) return null;
        if (activity.Device is { } device)
        {
            if (!string.IsNullOrWhiteSpace(device.Id) && snapshot.Devices.TryGetValue(device.Id, out bool? active)) return active;
            // Only materialize stable IDs when an exact match has disappeared.
            if (string.IsNullOrEmpty(device.StableId))
            {
                removed = !snapshot.EnumerationFailed;
                return missingIsInactive && removed ? false : null;
            }
            var inventory = direction.Inventory ??= ReadEndpoint(_inventory, activity.Playback) ?? new AudioDeviceInventory([], false);
            var (resolved, ambiguous) = device.Resolve(inventory);
            if (resolved != null) return snapshot.Devices.GetValueOrDefault(resolved.Id);
            removed = !ambiguous && inventory is not AudioDeviceInventory { IsComplete: false };
            return missingIsInactive && removed ? false : null;
        }
        removed = snapshot.Complete && snapshot.Devices.Count == 0;
        if (activity.DefaultOnly)
        {
            // An empty, successful scan confirms that no active default stream can remain.
            if (missingIsInactive && removed) return false;
            if (!direction.DefaultRead)
            {
                direction.DefaultId = ReadEndpoint(_defaultId, activity.Playback);
                direction.DefaultRead = true;
            }
            return direction.DefaultId == null ? null : snapshot.Devices.GetValueOrDefault(direction.DefaultId);
        }
        if (snapshot.Pids.Count != 0) return true;
        return snapshot.Complete ? false : null;
    }

    internal bool? IsApplicationActive(string path, RoutineApplicationState state,
        string? titlePattern = null, ApplicationTriggerTitleMatchMode mode = ApplicationTriggerTitleMatchMode.Contains,
        System.Text.RegularExpressions.Regex? prepared = null)
    {
        if (_processes == null) return null;
        if (state == RoutineApplicationState.Foreground)
        {
            if (!_foregroundRead)
            {
                _foregroundPid = _foreground == null ? ForegroundAudioControlService.CaptureConditionProcessId(out _foregroundWindow) : _foreground();
                _foregroundRead = true;
            }
            if (_foregroundPid is not > 0) return null;
            bool? matched = Matches(_foregroundPid.Value);
            if (matched != true || string.IsNullOrWhiteSpace(titlePattern)) return matched;

            // Only read a caption for an identified match. It never enters the process snapshot.
            var title = _foreground == null ? ForegroundAudioControlService.ReadConditionTitle(_foregroundWindow, _foregroundPid.Value) : _readTitle?.Invoke();
            if (string.IsNullOrEmpty(title)) return null;
            try { return RoutineTitleMatcher.Matches(title, titlePattern, mode, prepared); }
            catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { return null; }
            catch (ArgumentException) { return null; }
        }

        if (state is not (RoutineApplicationState.Playback or RoutineApplicationState.Recording)
            || Read(state == RoutineApplicationState.Playback).Snapshot is not { } snapshot) return null;
        bool? result = snapshot.Complete ? false : null;
        foreach (int pid in snapshot.Pids)
        {
            bool? match = Matches(pid);
            if (match == true) return true;
            if (!match.HasValue) result = null;
        }
        return result;

        bool? Matches(int pid)
        {
            var options = Cli.CliRoutineExecutionPolicy.GetCaptureOptionsForTriggerTarget(path);
            _identities ??= [];
            if (!_identities.TryGetValue((pid, options), out var process))
                _identities[(pid, options)] = process = _processes.TryCapture(pid, options);
            if (process is not { IdentityUnavailable: false } identity || identity.ProcessId != pid) return null;
            if (RoutineApplicationRouting.IsRoutineAppDirectMatch(path, identity)) return true;
            return string.IsNullOrWhiteSpace(identity.ExecutablePath) ? null : false;
        }
    }

    // The process-only scan and the device scan must agree. Ignore our own audio
    // and Windows cues. Zero means a running stream has no usable process identity.
    internal static int? ActiveSessionProcessId(AudioSessionControl session) =>
        session.State != AudioSessionState.AudioSessionStateActive || session.IsSystemSoundsSession
            ? null : ExternalProcessId(session.GetProcessID);

    internal static int? ExternalProcessId(uint pid) =>
        pid == Environment.ProcessId ? null : pid > int.MaxValue ? 0 : (int)pid;

    private static ActivitySnapshot? Capture(AudioDeviceService audio, bool playback)
    {
        try
        {
            using var devices = playback ? audio.GetActivePlaybackDevices() : audio.GetActiveCaptureDevices();
            var result = new ActivitySnapshot();
            int count = devices.Count;
            for (int i = 0; i < count; i++)
            {
                using var device = devices[i];
                string id = device.ID;
                bool? active = false;
                try
                {
                    using AudioSessionManager manager = device.AudioSessionManager;
                    using SessionCollection sessions = manager.Sessions;
                    int sessionCount = sessions.Count;
                    for (int j = 0; j < sessionCount; j++)
                    {
                        using var control = sessions[j];
                        if (ActiveSessionProcessId(control) is not { } pid) continue;
                        if (pid == 0)
                        {
                            result.Complete = false;
                            if (active != true) active = null;
                            continue;
                        }
                        result.Pids.Add(pid);
                        active = true;
                    }
                }
                catch (Exception)
                {
                    result.EnumerationFailed = true;
                    result.Complete = false;
                    if (active != true) active = null;
                }
                result.Devices[id] = active;
            }
            return result;
        }
        catch (Exception) { return null; }
    }

    // SYSTEM_POWER_STATUS has a 12-byte layout, starting with ACLineStatus.
    [StructLayout(LayoutKind.Sequential, Size = 12)]
    private struct PowerStatus
    {
        internal byte ACLineStatus;
        internal byte BatteryFlag;
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemPowerStatus(out PowerStatus status);

    internal static RoutinePowerSource? GetPowerSource() => GetSystemPowerStatus(out var status)
        ? ResolvePowerSource(status.ACLineStatus, status.BatteryFlag) : null;

    internal static RoutinePowerSource? ResolvePowerSource(byte acLineStatus, byte batteryFlag)
    {
        // AC offline cannot mean battery power if Windows explicitly reports no battery.
        // 255 is a separate "unknown" sentinel, not a set of battery flags.
        const byte noSystemBattery = 128;
        return acLineStatus switch
        {
            0 when batteryFlag == byte.MaxValue || (batteryFlag & noSystemBattery) == 0 => RoutinePowerSource.Battery,
            1 => RoutinePowerSource.PluggedIn,
            _ => null,
        };
    }
}
