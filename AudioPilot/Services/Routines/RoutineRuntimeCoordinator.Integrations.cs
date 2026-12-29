using System.Threading.Channels;
using AudioPilot.Models;
using AudioPilot.Services.Browser;

namespace AudioPilot.Services.Routines;

internal sealed partial class RoutineRuntimeCoordinator
{
    private AudioRoutine[] _obsRoutines = [];
    private Obs.ObsSnapshot ReadObs() => _callbacks.ReadObs?.Invoke() ?? Obs.ObsIntegration.Current;
    private ChannelWriter<bool>? _integrationSignal;

    private void SignalIntegrationActivity() => Volatile.Read(ref _integrationSignal)?.TryWrite(true);

    private static bool IsWebsiteTrigger(AudioRoutine routine) =>
        routine.HasExecutionTarget && routine.ApplicationTriggerMode == ApplicationTriggerMode.WebsiteActive;

    private void EnsureIntegrationMonitoring()
    {
        lock (Sync)
        {
            if (_integrationSignal != null || _stopping || !MonitoringEnabled || (_obsRoutines.Length == 0 && !ApplicationRoutines.Any(IsWebsiteTrigger))) return;
            var signals = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { SingleReader = true });
            Volatile.Write(ref _integrationSignal, signals.Writer);
            if (!QueueMonitor(token => MonitorIntegrationsAsync(signals.Reader, token), "routine-integration-activity"))
                Volatile.Write(ref _integrationSignal, null);
        }
    }

    // Integrations provide their own activity notifications, independent of Core Audio.
    // Reconcile the latest snapshots on one bounded queue, without polling audio sessions.
    private async Task MonitorIntegrationsAsync(ChannelReader<bool> signals, CancellationToken token)
    {
        using var monitor = new RoutineActivityMonitor(_callbacks.ExecuteFocused, _callbacks.DeactivateFocused,
            Lifetime.IsApplicationTriggerActive,
            ex => _logger.Warning("RoutineActivity", $"integration-operation-failed | error={ex.GetType().Name}"));
        BrowserHub.Changed += SignalIntegrationActivity;
        Obs.ObsIntegration.Changed += SignalIntegrationActivity;
        try
        {
            IReadOnlyList<AudioRoutine>? previous = null;
            AudioRoutine[]? lastObs = null;
            RoutineActivityMonitor.Target[] targets = [];
            Dictionary<RoutineActivityMonitor.Key, RoutineActivityMonitor.Observation> matches = [];
            do
            {
                IReadOnlyList<AudioRoutine> configured;
                AudioRoutine[] obs;
                lock (Sync)
                {
                    if (_stopping || !MonitoringEnabled) return;
                    configured = ApplicationRoutines;
                    obs = _obsRoutines;
                }
                if (!ReferenceEquals(previous, configured) || !ReferenceEquals(lastObs, obs))
                {
                    targets = [.. configured.Where(IsWebsiteTrigger).Concat(obs).Select(static routine => new RoutineActivityMonitor.Target(routine))];
                    previous = configured;
                    lastObs = obs;
                }
                matches.Clear();
                HashSet<(string Trigger, string Fingerprint)>? unreadable = null;
                var snapshot = obs.Length == 0 ? null : ReadObs();
                foreach (var target in targets)
                {
                    if (target.Routine.TriggerKind == RoutineTriggerKind.ObsStudio)
                    {
                        bool? active = snapshot?.IsActive(target.Routine.RuntimeTrigger.Obs);
                        if (active == true) matches[new(target.Trigger, 0)] = new(target, null, true);
                        else if (active == null) (unreadable ??= []).Add((target.Trigger, target.Fingerprint));
                    }
                    else if (target.Routine.TriggerWebsite is { } site && BrowserHub.IsSiteActive(site))
                        matches[new(target.Trigger, 0)] = new(target, null, true);
                }
                await monitor.ReconcileAsync(matches, AutomaticPaused, AutomationGeneration, token, unreadable);
                if (targets.Length == 0) return;
            }
            while (await signals.ReadAsync(token));
        }
        finally
        {
            BrowserHub.Changed -= SignalIntegrationActivity;
            Obs.ObsIntegration.Changed -= SignalIntegrationActivity;
            await monitor.StopAsync();
            lock (Sync) Volatile.Write(ref _integrationSignal, null);
            if (!token.IsCancellationRequested) EnsureIntegrationMonitoring();
        }
    }
}
