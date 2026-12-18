using System.Threading.Channels;
using AudioPilot.Models;
using AudioPilot.Services.Browser;

namespace AudioPilot.Services.Routines;

internal sealed partial class RoutineRuntimeCoordinator
{
    private ChannelWriter<bool>? _websiteSignal;

    private void SignalWebsiteActivity() => Volatile.Read(ref _websiteSignal)?.TryWrite(true);

    private static bool IsWebsiteTrigger(AudioRoutine routine) =>
        routine.HasExecutionTarget && routine.ApplicationTriggerMode == ApplicationTriggerMode.WebsiteActive;

    private void EnsureWebsiteMonitoring()
    {
        lock (Sync)
        {
            if (_websiteSignal != null || _stopping || !MonitoringEnabled || !ApplicationRoutines.Any(IsWebsiteTrigger)) return;
            var signals = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { SingleReader = true });
            Volatile.Write(ref _websiteSignal, signals.Writer);
            if (!QueueMonitor(token => MonitorWebsitesAsync(signals.Reader, token), "routine-website-activity"))
                Volatile.Write(ref _websiteSignal, null);
        }
    }

    // Browser activity is independent of Core Audio. One logical source per trigger
    // remains active until the final authorized, audible, unmuted tab goes away.
    private async Task MonitorWebsitesAsync(ChannelReader<bool> signals, CancellationToken token)
    {
        using var monitor = new RoutineActivityMonitor(_callbacks.ExecuteFocused, _callbacks.DeactivateFocused,
            Lifetime.IsApplicationTriggerActive,
            ex => _logger.Warning("RoutineActivity", $"website-operation-failed | error={ex.GetType().Name}"));
        BrowserHub.Changed += SignalWebsiteActivity;
        try
        {
            IReadOnlyList<AudioRoutine>? previous = null;
            RoutineActivityMonitor.Target[] targets = [];
            Dictionary<RoutineActivityMonitor.Key, RoutineActivityMonitor.Observation> matches = [];
            do
            {
                IReadOnlyList<AudioRoutine> configured;
                lock (Sync)
                {
                    if (_stopping || !MonitoringEnabled) return;
                    configured = ApplicationRoutines;
                }
                if (!ReferenceEquals(previous, configured))
                {
                    targets = [.. configured.Where(IsWebsiteTrigger).Select(static routine => new RoutineActivityMonitor.Target(routine))];
                    previous = configured;
                }
                matches.Clear();
                foreach (var target in targets)
                {
                    if (target.Routine.TriggerWebsite is { } site && BrowserHub.IsSiteActive(site))
                        matches[new(target.Trigger, 0)] = new(target, null, true);
                }
                await monitor.ReconcileAsync(matches, AutomaticPaused, AutomationGeneration, token);
                if (targets.Length == 0) return;
            }
            while (await signals.ReadAsync(token));
        }
        finally
        {
            BrowserHub.Changed -= SignalWebsiteActivity;
            await monitor.StopAsync();
            lock (Sync) Volatile.Write(ref _websiteSignal, null);
            if (!token.IsCancellationRequested) EnsureWebsiteMonitoring();
        }
    }
}
