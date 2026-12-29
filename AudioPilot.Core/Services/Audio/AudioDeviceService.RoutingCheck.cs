using System.Diagnostics;
using AudioPilot.Models;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace AudioPilot.Services.Audio;

public partial class AudioDeviceService
{
    internal Task<bool> HasStreamOnPreviousDeviceAsync(bool output, string previousId, string targetId, CancellationToken token)
    {
        long revision = Volatile.Read(ref output ? ref _outputSwitchRevision : ref _inputSwitchRevision);
        return RunApplicationPreferenceWorkAsync(() =>
            HasStreamOnPreviousDevice(previousId, targetId,
                visit => VisitRoutingSessions(output, visit, activeOnly: true, token),
                static pid => ProcessEnumerationHelper.TryGetRunningStartTimeUtcTicks(pid, out long ticks, out _) ? ticks : null,
                pid => ReadApplicationPreference(pid, output),
                role => ReadDefaultRole(output, role), token)
            && !_disposed && revision == Volatile.Read(ref output ? ref _outputSwitchRevision : ref _inputSwitchRevision), token);
    }

    // Observe only active streams. Windows cannot tell us whether they are audible
    // or whether an application picked its own endpoint intentionally.
    internal static bool HasStreamOnPreviousDevice(string previousId, string targetId,
        Func<Action<string, uint, bool>, bool> visitSessions, Func<uint, long?> readStart,
        Func<uint, ApplicationDevicePreference> readPreference, Func<Role, string?> readDefault, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(previousId) || string.IsNullOrWhiteSpace(targetId)
            || string.Equals(previousId, targetId, StringComparison.OrdinalIgnoreCase)) return false;

        // A null value excludes a process for the entire pass, independent of
        // endpoint order. A second active endpoint can mean a handoff in progress.
        Dictionary<uint, long?> candidates = [];
        if (!visitSessions((id, pid, active) =>
        {
            if (!active || pid == 0) return;
            if (!string.Equals(id, previousId, StringComparison.OrdinalIgnoreCase)) candidates[pid] = null;
            else if (!candidates.ContainsKey(pid)) candidates[pid] = readStart(pid);
        })) return false;

        foreach (var (pid, started) in candidates)
        {
            token.ThrowIfCancellationRequested();
            if (started is not > 0 || readPreference(pid) is not { Available: true, Mixed: false, DeviceId: null }) continue;
            foreach (Role role in ApplicationPreferenceRoles)
            {
                token.ThrowIfCancellationRequested();
                if (!string.Equals(readDefault(role), targetId, StringComparison.OrdinalIgnoreCase)) return false;
            }
            if (readStart(pid) == started) return true;
        }
        return false;
    }

    // A mixer snapshot can contain only a representative endpoint. Check every active
    // endpoint on demand without opening a stream or reading meters or window titles.
    internal Task<ApplicationRoutingCheck> CheckApplicationRoutingAsync(uint pid, bool output, long? started, CancellationToken token) =>
        RunApplicationPreferenceWorkAsync(() =>
        {
            var process = RoutingIdentity(pid, started);
            var snapshot = ReadRoutingSnapshot(output, token, process);
            var sessions = snapshot.Applications.FirstOrDefault()?.Sessions ?? [];
            var active = sessions.Where(s => s.Active).Select(s => s.DeviceId).Distinct(StringComparer.OrdinalIgnoreCase);
            var roles = ReadRoutingRoles(pid, output);
            ValidateApplicationProcess(pid, process.Started);
            return new ApplicationRoutingCheck(process, output, snapshot.Devices, roles, [.. active], snapshot.Complete)
            { Sessions = sessions };
        }, token);

    internal Task<DeviceRoutingSnapshot> CheckDeviceRoutingAsync(bool output, CancellationToken token) =>
        RunApplicationPreferenceWorkAsync(() => ReadRoutingSnapshot(output, token), token);

    // The app may host audio in a child process. Select only among verified executable or
    // package matches, and never guess between multiple processes producing audio.
    internal Task<ApplicationRoutingCheck?> CheckAppCycleAsync(IReadOnlyDictionary<uint, long?> candidates,
        bool output, CancellationToken token) => RunApplicationPreferenceWorkAsync(() =>
        {
            List<CycleDevice> devices = [];
            HashSet<uint> active = [];
            HashSet<string> endpoints = [with(StringComparer.OrdinalIgnoreCase)];
            bool complete = VisitRoutingSessions(output, (id, pid, _, _) =>
            {
                if (!candidates.ContainsKey(pid)) return;
                active.Add(pid);
                endpoints.Add(id);
            }, activeOnly: true, token, devices, includeStableId: true);
            if (!complete || SelectCycleProcess(candidates, active) is not { } selected) return null;
            var process = RoutingIdentity(selected.Id, selected.Started);
            var roles = ReadRoutingRoles(process.Id, output);
            ValidateApplicationProcess(process.Id, process.Started);
            return new ApplicationRoutingCheck(process, output, devices, roles, [.. endpoints], complete);
        }, token);

    internal static (uint Id, long Started)? SelectCycleProcess(IReadOnlyDictionary<uint, long?> candidates, IReadOnlySet<uint> active)
    {
        uint pid = active.Count == 1 ? active.First() : active.Count == 0 && candidates.Count == 1 ? candidates.Keys.First() : 0;
        return pid != 0 && candidates.TryGetValue(pid, out long? started) && started is > 0 ? (pid, started.Value) : null;
    }

    private DeviceRoutingSnapshot ReadRoutingSnapshot(bool output, CancellationToken token, RoutingProcess? target = null)
    {
        List<CycleDevice> devices = [];
        Dictionary<uint, (RoutingProcess Process, List<RoutingSession> Sessions)> owners = [];
        bool complete = VisitRoutingSessions(output, (id, pid, active, session) =>
        {
            if (target != null && target.Id != pid) return;
            if (!owners.TryGetValue(pid, out var owner))
                owners[pid] = owner = (target ?? RoutingIdentity(pid, null), []);

            float? percent = null;
            bool? muted = null;
            if (output)
            {
                // A vanished volume interface does not invalidate an observed route.
                try
                {
                    var level = session.SimpleAudioVolume;
                    float scalar = level.Volume;
                    if (scalar is >= 0 and <= 1) percent = MathF.Round(scalar * 100, 3);
                    muted = level.Mute;
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { }
            }
            owner.Sessions.Add(new(id, active, percent, muted));
        }, activeOnly: false, token, devices);

        List<RoutingApp> apps = [];
        foreach (var (process, sessions) in owners.Values)
        {
            token.ThrowIfCancellationRequested();
            if (target == null && (!ProcessEnumerationHelper.TryGetRunningStartTimeUtcTicks(process.Id, out long actual, out _)
                || actual != process.Started))
            {
                complete = false;
                continue;
            }
            if (target == null && output && sessions.Any(s => s.Percent == null || s.Muted == null)) complete = false;
            apps.Add(new(process, [.. sessions]));
        }
        List<RoutingRole> defaults = [];
        if (target == null)
        {
            foreach (var role in ApplicationPreferenceRoles)
            {
                token.ThrowIfCancellationRequested();
                string? id;
                try { id = ReadDefaultRole(output, role); }
                catch (Exception ex) when (ex is not OperationCanceledException) { id = null; complete = false; }
                if ((id != null || devices.Count != 0)
                    && !devices.Any(d => string.Equals(id, d.Id, StringComparison.OrdinalIgnoreCase))) complete = false;
                defaults.Add(new(role, id, default));
            }
        }
        return new(output, devices, [.. defaults], [.. apps], complete);
    }

    internal Task<RoutingProcess[]> ListRoutingProcessesAsync(bool output, CancellationToken token) =>
        RunApplicationPreferenceWorkAsync(() =>
        {
            HashSet<uint> ids = [];
            bool complete = VisitRoutingSessions(output, (_, pid, _) => ids.Add(pid), activeOnly: false, token);
            List<RoutingProcess> applications = [];
            foreach (uint pid in ids)
            {
                token.ThrowIfCancellationRequested();
                try { applications.Add(RoutingIdentity(pid, null)); }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // A session can outlive its process or belong to a protected process.
                }
            }
            if (!complete && applications.Count == 0) throw new InvalidOperationException();
            return applications.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Id).ToArray();
        }, token);

    private static RoutingProcess RoutingIdentity(uint pid, long? started)
    {
        long ticks = ValidateApplicationProcess(pid, started);
        using var process = Process.GetProcessById(checked((int)pid));
        return new(pid, ticks, process.ProcessName);
    }

    private RoutingRole[] ReadRoutingRoles(uint pid, bool output)
    {
        DataFlow flow = output ? DataFlow.Render : DataFlow.Capture;
        var roles = new RoutingRole[ApplicationPreferenceRoles.Length];
        for (int i = 0; i < roles.Length; i++)
        {
            Role role = ApplicationPreferenceRoles[i];
            roles[i] = new RoutingRole(role, ReadDefaultRole(output, role),
                _processAudioRouter.ReadProcessPreference(pid, flow, [role]));
        }
        return roles;
    }

    private bool VisitRoutingSessions(bool output, Action<string, uint, bool> visit, bool activeOnly, CancellationToken token) =>
        VisitRoutingSessions(output, (id, pid, active, _) => visit(id, pid, active), activeOnly, token);

    private bool VisitRoutingSessions(bool output, Action<string, uint, bool, AudioSessionControl> visit, bool activeOnly,
        CancellationToken token, List<CycleDevice>? devices = null, bool includeStableId = false)
    {
        using var endpoints = output ? GetActivePlaybackDevices() : GetActiveCaptureDevices();
        bool complete = true;
        int count = endpoints.Count;
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var endpoint = endpoints[i];
                string id = endpoint.ID;
                if (devices != null)
                {
                    string name = endpoint.FriendlyName;
                    if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name)
                        || devices.Any(d => string.Equals(id, d.Id, StringComparison.OrdinalIgnoreCase)))
                    {
                        complete = false;
                        continue;
                    }
                    devices.Add(new() { Id = id, Name = name, StableId = includeStableId ? AudioEndpointIdentity.TryGetStableId(endpoint) : null });
                }
                using var manager = endpoint.AudioSessionManager;
                using var sessions = manager.Sessions;
                int length = sessions.Count;
                for (int j = 0; j < length; j++)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        using var session = sessions[j];
                        var state = session.State;
                        bool active = state == AudioSessionState.AudioSessionStateActive;
                        // The switch hint never needs owner metadata for inactive sessions.
                        if (state == AudioSessionState.AudioSessionStateExpired || (activeOnly && !active) || session.IsSystemSoundsSession) continue;
                        uint pid = session.GetProcessID;
                        if (pid == 0) complete = false;
                        else if (pid != Environment.ProcessId) visit(id, pid, active, session);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception) { complete = false; }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { complete = false; }
        }
        return complete;
    }
}
