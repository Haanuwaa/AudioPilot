using AudioPilot.Models;
using NAudio.CoreAudioApi;

namespace AudioPilot.Services.Routines;

/// <summary>
/// Caches each audio read on first use across a batch of independent previews.
/// A routine's predicted changes never become the next routine's starting values.
/// Windows can change between reads of different endpoints.
/// </summary>
internal sealed class RoutineSimulator(RoutineSimulationReads reads, RoutineProcessSnapshotScope processes,
    IEnumerable<AudioRoutine> routines, CancellationToken token)
{
    private readonly Dictionary<(bool, Role), CycleDevice?> _roles = [];
    private readonly Dictionary<(bool, string), RoutineEndpointLevel?> _levels = [];
    private readonly Dictionary<string, InputListenPropertiesSnapshot?> _monitoring = [];
    private readonly Dictionary<(uint, bool), ApplicationDevicePreference?> _routes = [];
    private readonly Dictionary<(uint, string, string?), IReadOnlyList<RoutineSessionLevel>?> _primarySessions = [];
    private Dictionary<string, HashSet<uint>?>? _ruleTargets;
    private IReadOnlyList<RoutineSessionLevel>? _ruleSessions;

    private ApplicationDevicePreference? Route(uint pid, bool playback) =>
        Cached(_routes, (pid, playback), () => reads.GetRoute?.Invoke(pid, playback));

    // Per-rule writes need a single, readable baseline. Share the same read with the preview.
    internal RoutineReadinessItem? CheckRuleRoute(uint pid, bool playback, string app)
    {
        if (reads.GetRoute == null) return null;
        if (Route(pid, playback) is not { Available: true } route)
            return new("app-route", "unknown", "routine-check-unavailable", "This part of the routine could not be checked.", app);
        return route.Mixed
            ? new("app-route", "blocked", "routine-app-route-mixed", "Different devices by audio role", app) { UiMessage = new("Mixer_MixedDevices") }
            : null;
    }

    internal IReadOnlyList<RoutinePreviewChange> Preview(AudioRoutine routine, IReadOnlyDictionary<string, CycleDevice> targets,
        int? processId, Func<bool, IReadOnlyList<CycleDevice>> devices)
    {
        List<RoutinePreviewChange> changes = [];
        var output = targets.GetValueOrDefault("output");
        var input = targets.GetValueOrDefault("input");
        if (routine.HasOutputTarget) Device("output", true, output);
        if (routine.HasInputTarget) Device("input", false, input);
        Device("communications-output", true, targets.GetValueOrDefault("communications-output"), true);
        Device("communications-input", false, targets.GetValueOrDefault("communications-input"), true);

        Levels(true, output, routine.OutputVolumePercent, routine.OutputMuteAction, routine.OutputVolumeLowerOnly);
        Levels(false, input, routine.InputVolumePercent, routine.InputMuteAction);
        if (routine.InputMonitoringAction != RoutineInputMonitoringAction.Unchanged)
        {
            var mic = targets.GetValueOrDefault("input-monitoring-default-input") ?? input;
            var state = mic == null ? null : Cached(_monitoring, mic.Id, () => reads.GetMonitoring?.Invoke(mic.Id));
            bool? current = state is { EnabledRead: true } value ? value.Enabled : null;
            Change("input-monitoring", mic?.Name, current, routine.InputMonitoringAction == RoutineInputMonitoringAction.Enable);
            var monitorOutput = targets.GetValueOrDefault("input-monitoring-output");
            bool known = state is { RenderTargetRead: true };
            string? id = state?.RenderTargetId;
            bool wasDefault = known && string.IsNullOrWhiteSpace(id);
            if (routine.InputMonitoringAction == RoutineInputMonitoringAction.Enable && (monitorOutput != null || !wasDefault))
            {
                CycleDevice? before = null;
                if (known && !wasDefault)
                {
                    // A default-output check may not have enumerated devices yet. A failed name
                    // lookup should leave this row unknown without discarding the rest of the batch.
                    try { before = devices(true).FirstOrDefault(device => Same(device.Id, id)); }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                    catch (Exception) { }
                }
                string status = wasDefault ? "change" : before == null ? "unknown"
                    : monitorOutput != null && Same(before.Id, monitorOutput.Id) ? "unchanged" : "change";
                changes.Add(new("input-monitoring-output", mic?.Name, before?.Name, monitorOutput?.Name, status,
                    WasDefault: wasDefault, UsesDefault: monitorOutput == null));
            }
        }

        if (routine.HasAppAudioTarget && processId is > 0)
        {
            var pid = (uint)processId.Value;
            string? preferred = routine.HasOutputTarget ? output?.Id : null;
            var sessions = Cached(_primarySessions, (pid, routine.TargetAppPath, preferred), () =>
                reads.GetSessions?.Invoke(RoutineAppSessionAudioService.CollectCandidateProcessIds(processes, pid, routine.TargetAppPath), preferred));
            Sessions(routine.TargetAppPath, routine.AppVolumePercent, routine.AppMuteAction, false, 0, sessions, lowerOnly: routine.AppVolumeLowerOnly);
        }

        if (routine.HasAppAudioRules)
        {
            HashSet<string> used = [with(StringComparer.OrdinalIgnoreCase)];
            foreach (RoutineAppAudioRule rule in routine.EnumerateValidAppAudioRules())
            {
                token.ThrowIfCancellationRequested();
                if (rule.HasRoute)
                {
                    var (process, closed) = processes.ResolveRuleProcess(rule.AppPath);
                    if (process == null)
                    {
                        changes.Add(new("app", AppName(rule.AppPath), null, null, closed ? "skipped" : "unknown"));
                        continue;
                    }
                    int root = process.Value.ProcessId;
                    if (rule.Output != null) Device("output", true, rule.Output.Resolve(devices(true)).Device, rulePid: root, app: rule.AppPath);
                    if (rule.Input != null) Device("input", false, rule.Input.Resolve(devices(false)).Device, rulePid: root, app: rule.AppPath);
                }
                if (!rule.HasSessionAction) continue;
                CaptureRuleSessions();
                _ruleTargets!.TryGetValue(rule.AppPath, out var pids);
                if (pids is not { Count: > 0 })
                {
                    changes.Add(new("app", AppName(rule.AppPath), null, null, pids == null ? "unknown" : "skipped"));
                    continue;
                }
                var matching = _ruleSessions?.Where(s => pids.Contains(s.ProcessId) && !used.Contains(s.Key)).ToArray();
                if (matching is { Length: 0 } && _ruleSessions!.Any(s => pids.Contains(s.ProcessId)))
                {
                    changes.Add(new("app", AppName(rule.AppPath), null, null, "overlap"));
                    continue;
                }
                Sessions(rule.AppPath, rule.VolumePercent, rule.MuteAction, rule.Duck, rule.FadeMilliseconds, matching,
                    routine.RestorePreviousAudioOnDeactivate ? rule.ReturnFadeMilliseconds : null, rule.LowerOnly);
                if (matching != null) foreach (var session in matching) used.Add(session.Key);
            }
        }
        token.ThrowIfCancellationRequested();
        return changes;

        void Device(string area, bool playback, CycleDevice? target, bool communications = false, int? rulePid = null, string? app = null)
        {
            if (target == null) return;
            int? applicationPid = rulePid ?? (!communications && routine.RouteToApplication ? processId : null);
            if (applicationPid is > 0)
            {
                var pid = (uint)applicationPid.Value;
                var route = Route(pid, playback);
                var before = route is { Available: true, Mixed: false, DeviceId: { Length: > 0 } id }
                    ? devices(playback).FirstOrDefault(device => Same(device.Id, id)) : null;
                bool systemDefault = route is { Available: true, Mixed: false } && string.IsNullOrEmpty(route.Value.DeviceId);
                changes.Add(new(area, AppName(app ?? routine.TargetAppPath), before?.Name, target.Name,
                    systemDefault ? "change" : DeviceStatus(before), WasDefault: systemDefault));
                return;
            }

            CycleDevice? first = Current(communications ? Role.Communications : Role.Console);
            CycleDevice? media = communications ? first : Current(Role.Multimedia);
            bool split = !ReferenceEquals(first, media) && !Same(first?.Id, media?.Id);
            changes.Add(new(area, null, first?.Name, target.Name, DeviceStatus(first), Role: split ? "console" : null));
            if (split) changes.Add(new(area, null, media?.Name, target.Name, DeviceStatus(media), Role: "multimedia"));

            string DeviceStatus(CycleDevice? before) => before == null ? "unknown" : Same(before.Id, target.Id) ? "unchanged" : "change";
            CycleDevice? Current(Role role) => Cached(_roles, (playback, role), () => reads.GetRole?.Invoke(playback, role));
        }

        void Levels(bool playback, CycleDevice? device, decimal? volume, RoutineMuteAction mute, bool lowerOnly = false)
        {
            if (device == null || (!volume.HasValue && mute == RoutineMuteAction.Unchanged)) return;
            var level = Cached(_levels, (playback, device.Id), () => reads.GetLevel?.Invoke(playback, device.Id));
            if (volume.HasValue)
            {
                decimal target = OutputVolumeCapPolicy.ClampPercent(volume.Value, level?.Cap);
                Change(playback ? "output-volume" : "input-volume", device.Name, level?.Volume,
                    PlaybackLevel(level?.Volume, target, lowerOnly), ceiling: lowerOnly ? target : null);
            }
            if (mute != RoutineMuteAction.Unchanged)
                Change(playback ? "output-mute" : "input-mute", device.Name, level?.Muted, mute == RoutineMuteAction.Mute);
        }

        static decimal? PlaybackLevel(decimal? current, decimal target, bool lowerOnly) =>
            !lowerOnly ? target : current is >= 0 and <= 100 ? Math.Min(current.Value, target) : null;

        void Sessions(string path, decimal? volume, RoutineMuteAction mute, bool duck, int fade, IReadOnlyList<RoutineSessionLevel>? sessions, int? returnFade = null, bool lowerOnly = false)
        {
            string app = AppName(path);
            if (sessions is not { Count: > 0 })
            {
                changes.Add(new("app", app, null, null, sessions == null ? "unknown" : "waiting"));
                return;
            }
            int index = 0;
            foreach (var session in sessions)
            {
                token.ThrowIfCancellationRequested();
                string label = sessions.Count > 1 ? $"{app} (#{++index})" : app;
                if (volume.HasValue)
                {
                    decimal? after = duck ? session.Volume * (1 - volume.Value / 100m) : PlaybackLevel(session.Volume, volume.Value, lowerOnly);
                    bool ramp = session.Volume is decimal current && after is decimal next
                        && RoutineAppSessionAudioService.ShouldFade((float)current / 100f, (float)next / 100f, fade);
                    Change("app-volume", label, session.Volume, after, ramp ? fade : 0, returnFade,
                        ceiling: lowerOnly ? volume : null, duck: duck ? volume : null);
                }
                if (mute != RoutineMuteAction.Unchanged)
                    Change("app-mute", label, session.Muted, mute == RoutineMuteAction.Mute);
            }
        }

        void Change(string area, string? label, object? before, object? after, int fade = 0, int? returnFade = null,
            decimal? ceiling = null, decimal? duck = null)
        {
            if (before is decimal value) before = Math.Round(value, 2);
            if (after is decimal expected) after = Math.Round(expected, 2);
            string status = before == null || after == null ? "unknown" : Equals(before, after) ? "unchanged" : "change";
            changes.Add(new(area, label, before, after, status, status == "change" ? fade : 0,
                ReturnFadeMilliseconds: status == "change" ? returnFade : null,
                MaximumPercent: ceiling, DuckPercent: duck));
        }
    }

    private void CaptureRuleSessions()
    {
        if (_ruleTargets != null) return;
        _ruleTargets = [with(StringComparer.OrdinalIgnoreCase)];
        try
        {
            var all = processes.ReadAll(RoutineProcessSnapshotCaptureOptions.IncludeParentProcessId);
            var set = RoutineApplicationRouting.CreateRoutineAppStartSnapshotSet(all);
            HashSet<uint> union = [];
            foreach (AudioRoutine routine in routines)
            {
                foreach (var rule in routine.EnumerateValidAppAudioRules())
                {
                    token.ThrowIfCancellationRequested();
                    if (!rule.HasSessionAction || _ruleTargets.ContainsKey(rule.AppPath)) continue;
                    var pids = RoutineAppSessionAudioService.CollectCandidateProcessIdsForAppPath(processes, rule.AppPath, all, set);
                    bool unknown = pids.Count == 0 && RoutineApplicationRouting.GetApplicationPresence(rule.AppPath, all) != false;
                    _ruleTargets.Add(rule.AppPath, unknown ? null : pids);
                    union.UnionWith(pids);
                }
            }
            token.ThrowIfCancellationRequested();
            if (union.Count != 0) _ruleSessions = reads.GetSessions?.Invoke(union, null);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { _ruleSessions = null; }
    }

    private TValue Cached<TKey, TValue>(Dictionary<TKey, TValue> cache, TKey key, Func<TValue> read) where TKey : notnull
    {
        token.ThrowIfCancellationRequested();
        if (cache.TryGetValue(key, out var value)) return value;
        try { value = read(); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { value = default!; }
        cache.Add(key, value);
        return value;
    }

    private static string AppName(string path) => RoutineTriggerPathHelper.GetTriggerDisplayName(path);
    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
