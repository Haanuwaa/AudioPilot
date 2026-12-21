using AudioPilot.Coordinators;
using AudioPilot.Models;

namespace AudioPilot.Services.Routines;

internal sealed partial class RoutineLifetimeService
{
    // Configuration can change before a queued deactivation reaches the audio gate.
    // Check under _sync both when scheduling and immediately before writing.
    private bool IsLaunchOwner(RoutineStatefulSession session) =>
        session.AppAudioRuleTracker.LaunchRoutes != null &&
        (_configuredRoutines == null || AppRoutineStatefulCoordinator.IsSessionConfigurationCurrent(session, _configuredRoutines));

    internal RoutineProcessSnapshotCaptureOptions? LaunchCaptureOptions
    {
        get
        {
            lock (_sync)
            {
                RoutineProcessSnapshotCaptureOptions? options = null;
                foreach (var session in _sessions.Values)
                {
                    if (!IsLaunchOwner(session) || session.AppAudioRuleTracker.LaunchRoutes is not { } routes) continue;
                    foreach (var route in routes)
                    {
                        if (!route.Enabled) continue;
                        if (route.NeedsAppId) return RoutineProcessSnapshotCaptureOptions.IncludeAppUserModelId;
                        options = RoutineProcessSnapshotCaptureOptions.None;
                    }
                }
                return options;
            }
        }
    }

    internal (bool Output, bool Input) PendingLaunchDirections(int? processId = null)
    {
        lock (_sync)
        {
            bool output = false, input = false;
            foreach (var session in _sessions.Values)
            {
                if (!IsLaunchOwner(session)) continue;
                foreach (var route in session.AppAudioRuleTracker.LaunchRoutes!)
                {
                    if (processId != null && processId != route.ProcessId) continue;
                    output |= route.PendingOutput;
                    input |= route.PendingInput;
                    if (output && input) return (true, true);
                }
            }
            return (output, input);
        }
    }

    // A start normally costs only a single PID lookup. Confirm the preferred root
    // against the current tree only for a matching start or the activation handoff.
    internal async Task<int> ApplyLaunchRoutesAsync(RoutineProcessSnapshot? started, long? activation,
        IRoutineProcessSnapshotProvider processes, Func<bool, IReadOnlyList<CycleDevice>> devices,
        Func<RoutineProcessSnapshot, bool, string, bool, RoutineAppAudioApplicationResult> apply,
        Func<bool> current, CancellationToken cancellationToken)
    {
        // With neither a start nor an activation, retry only the exact processes
        // whose preferences Windows could not yet read. Never discover new apps here.
        bool retry = started == null && activation == null;
        lock (_sync)
        {
            if (_stopping || _automaticPaused || !_sessions.Values.Any(Matches)) return 0;
        }

        bool Matches(RoutineStatefulSession session) =>
            (activation == null || session.ActivationSequence == activation) &&
            IsLaunchOwner(session) && session.AppAudioRuleTracker.LaunchRoutes!.Any(route => started is { } app ? route.Matches(app) : retry ? route.Pending : route.Enabled);

        int failures = 0;
        await ApplyRoutingAsync(current, () => Task.Run(() =>
        {
            RoutineStatefulSession[] owners;
            lock (_sync)
            {
                if (_stopping || _automaticPaused || !_sessions.Values.Any(Matches)) return false;
                owners = [.. _sessions.Values.Where(IsLaunchOwner)
                    .DistinctBy(s => s.ActivationSequence).OrderByDescending(s => s.ActivationSequence)];
            }
            var options = LaunchCaptureOptions;
            if (options == null) return false;
            var all = retry ? null : processes.CaptureAll(options.Value | RoutineProcessSnapshotCaptureOptions.IncludeParentProcessId);
            IReadOnlyList<CycleDevice>? outputs = null, inputs = null;
            HashSet<(int Pid, long? Started, bool Playback)> claimed = [];
            foreach (var owner in owners)
            {
                foreach (var route in owner.AppAudioRuleTracker.LaunchRoutes!)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!route.Enabled || started is { } signal && !route.Matches(signal)) continue;
                    if (all == null)
                    {
                        // A newer rule can have settled already. Reserve its exact
                        // process identity too, so an older wait cannot replace it.
                        if (route.ProcessId <= 0) continue;
                        bool retryOutput = route.Output != null && claimed.Add((route.ProcessId, route.StartTimeUtcTicks, true));
                        bool retryInput = route.Input != null && claimed.Add((route.ProcessId, route.StartTimeUtcTicks, false));
                        if (!route.Pending) continue;
                        var captured = processes.TryCapture(route.ProcessId, options.Value);
                        if (captured is not { } waiting || !route.IsSameLaunch(waiting))
                        {
                            route.StopWaitingForProcess();
                            continue;
                        }
                        if (route.PendingOutput && retryOutput) Write(owner, route, waiting, route.Output!);
                        else route.SetPending(true, false);
                        if (route.PendingInput && retryInput) Write(owner, route, waiting, route.Input!);
                        else route.SetPending(false, false);
                        continue;
                    }
                    if (RoutineApplicationRouting.FindRunningProcessId(route.AppPath, all) is not int pid) continue;
                    var process = all.First(p => p.ProcessId == pid);
                    if (started is { } observed && (observed.ProcessId != pid || observed.StartTimeUtcTicks != process.StartTimeUtcTicks)) continue;
                    bool output = route.Output != null && claimed.Add((pid, process.StartTimeUtcTicks, true));
                    bool input = route.Input != null && claimed.Add((pid, process.StartTimeUtcTicks, false));
                    if (activation != null && owner.ActivationSequence != activation) continue;
                    if (!route.Begin(process, all)) continue;
                    if (output) Write(owner, route, process, route.Output!);
                    if (input) Write(owner, route, process, route.Input!);
                }
            }
            return true;

            void Write(RoutineStatefulSession owner, RoutineLaunchRoute route, RoutineProcessSnapshot process, RoutineDeviceReference target)
            {
                try
                {
                    bool playback = target.Playback;
                    var inventory = playback ? outputs ??= devices(true) : inputs ??= devices(false);
                    var (device, _) = target.Resolve(inventory);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!current()) return;
                    lock (_sync)
                        if (_stopping || _automaticPaused || !IsLaunchOwner(owner)) return;
                    if (device == null)
                    {
                        route.SetPending(playback, false);
                        failures++;
                        return;
                    }
                    var result = apply(process, playback, device.Id, route.Restore);
                    route.SetPending(playback, result.DeferredNoAudio);
                    if (result.DeferredNoAudio) return;
                    if (result.Change != null) route.Own(playback, result.Change);
                    if (!result.Success) failures++;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception)
                {
                    route.SetPending(target.Playback, false);
                    failures++;
                }
            }
        }, cancellationToken), cancellationToken).ConfigureAwait(false);
        return failures;
    }
}
