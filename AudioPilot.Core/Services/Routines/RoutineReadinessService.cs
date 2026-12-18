using AudioPilot.Cli;
using AudioPilot.Localization;
using AudioPilot.Models;

namespace AudioPilot.Services.Routines;

internal sealed record RoutineReadinessItem(string Area, string Status, string Code, string Message, string? Target = null)
{
    internal LocalizedText? UiMessage { get; init; }
}

internal sealed record RoutineReadinessResult(DateTimeOffset CheckedUtc, bool Ready, string RoutingState,
    IReadOnlyList<RoutineReadinessItem> Checks)
{
    internal IReadOnlyList<RoutinePreviewChange> Changes { get; init; } = [];
    internal bool Unavailable => Checks.Any(static check => check.Status == "unknown");

    internal string FormatForUi(LocalizationService localization)
    {
        string heading = Unavailable ? "Routine_ReadinessUnavailable" : Ready ? "Routine_Ready" : "Routine_NotReady";
        string summary = string.Join(Environment.NewLine, new[] { localization[heading] }.Concat(
            Checks.Where(static check => check.Status != "ready" || check.Area == "application-routing").Select(check =>
                $"• {(check.UiMessage == null ? AppMessages.Translate(check.Message, localization) : localization.Format(check.UiMessage))}{(check.Target == null ? "" : $" ({check.Target})")}")));
        if (Changes.Count == 0) return summary;
        return summary + Environment.NewLine + localization["RoutinePreview_Heading"] + Environment.NewLine
            + string.Join(Environment.NewLine, Changes.Select(change => $"• {change.Format(localization)}"));
    }
}

/// <summary>Inspects current manual-run readiness using only read operations, without changing routine state.</summary>
internal sealed class RoutineReadinessService(RoutineReadOperations operations, IRoutineProcessSnapshotProvider processes)
{
    internal async Task<RoutineReadinessResult> CheckAsync(AudioRoutine routine, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(routine);
        var results = await CheckAllAsync([routine], cancellationToken).ConfigureAwait(false);
        return results[0].Result;
    }

    internal Task<IReadOnlyList<(AudioRoutine Routine, RoutineReadinessResult Result)>> CheckAllAsync(
        IReadOnlyList<AudioRoutine> routines, CancellationToken cancellationToken)
    {
        AudioRoutine[] snapshots = [.. routines.Select(static routine => routine.Clone())];
        return Task.Run<IReadOnlyList<(AudioRoutine Routine, RoutineReadinessResult Result)>>(() =>
        {
            DateTimeOffset now = operations.UtcNow();
            var scope = new RoutineProcessSnapshotScope(processes, CaptureOptions(snapshots));
            RoutineReadOperations sourceReads = ReadsFor(scope);
            var devices = new Dictionary<bool, Lazy<IReadOnlyList<CycleDevice>>>();
            var defaults = new Dictionary<bool, Lazy<CycleDevice?>>();
            var apps = new Dictionary<string, Lazy<bool?>>(StringComparer.OrdinalIgnoreCase);
            var networks = new Lazy<IReadOnlyCollection<string>?>(() => operations.GetConnectedNetworks!());
            var monitorOutput = operations.GetListenMonitorOutput == null ? null : new Lazy<CycleDevice?>(operations.GetListenMonitorOutput);
            RoutineReadOperations reads = sourceReads with
            {
                UtcNow = () => now,
                GetActiveDevices = playback =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!devices.TryGetValue(playback, out var value))
                        devices[playback] = value = new(() => AudioDeviceInventory.Capture(operations.GetActiveDevices(playback)));
                    return value.Value;
                },
                GetDefaultDevice = operations.GetDefaultDevice == null ? null : playback =>
                {
                    if (!defaults.TryGetValue(playback, out var value))
                        defaults[playback] = value = new(() => operations.GetDefaultDevice(playback));
                    return value.Value;
                },
                GetConnectedNetworks = operations.GetConnectedNetworks == null ? null : () => networks.Value,
                GetListenMonitorOutput = monitorOutput == null ? null : () => monitorOutput.Value,
                IsApplicationRunning = sourceReads.IsApplicationRunning == null ? null : target =>
                {
                    if (!apps.TryGetValue(target, out var value))
                        apps[target] = value = new(() => sourceReads.IsApplicationRunning(target));
                    return value.Value;
                },
            };
            var results = new List<(AudioRoutine Routine, RoutineReadinessResult Result)>(snapshots.Length);
            List<(int Index, IReadOnlyDictionary<string, CycleDevice> Targets, int? ProcessId)> pending = [];
            foreach (AudioRoutine routine in snapshots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (result, targets, processId) = Check(routine, reads, scope, cancellationToken);
                if (result.Ready && operations.Simulation != null) pending.Add((results.Count, targets, processId));
                results.Add((routine, result));
            }
            // Resolve the full ready set before capturing shared sessions. Blocked routines must
            // not widen the set of applications whose volume and mute state we read.
            if (operations.Simulation is { } simulation && pending.Count != 0)
            {
                var simulator = new RoutineSimulator(simulation, scope, pending.Select(item => snapshots[item.Index]), cancellationToken);
                foreach (var (index, targets, processId) in pending)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var (routine, result) = results[index];
                    var changes = simulator.Preview(routine, targets, processId, reads.GetActiveDevices);
                    results[index] = (routine, result with { Changes = changes });
                }
            }
            return results;
        }, cancellationToken);
    }

    private static RoutineProcessSnapshotCaptureOptions CaptureOptions(AudioRoutine[] routines)
    {
        var options = RoutineProcessSnapshotCaptureOptions.None;
        foreach (var routine in routines)
        {
            if (routine.RouteToApplication) options |= CliRoutineExecutionPolicy.GetCaptureOptionsForTriggerTarget(routine.TargetAppPath);
            options |= CliRoutineExecutionPolicy.GetCaptureOptionsForTriggerTarget(routine.Conditions.RunningAppPath);
            if (routine.HasAppAudioTarget || routine.HasAppAudioRules) options |= RoutineProcessSnapshotCaptureOptions.IncludeParentProcessId;
            foreach (var rule in routine.EnumerateValidAppAudioRules())
                options |= CliRoutineExecutionPolicy.GetCaptureOptionsForTriggerTarget(rule.AppPath);
        }
        return options;
    }

    private RoutineReadOperations ReadsFor(RoutineProcessSnapshotScope scope) => ReferenceEquals(operations.ProcessSnapshots, processes)
        ? operations with
        {
            IsApplicationRunning = target => RoutineApplicationRouting.GetApplicationPresence(target,
            scope.CaptureAll(CliRoutineExecutionPolicy.GetCaptureOptionsForTriggerTarget(target)))
        }
        : operations;

    private static (RoutineReadinessResult Result, IReadOnlyDictionary<string, CycleDevice> Targets, int? ProcessId) Check(
        AudioRoutine routine, RoutineReadOperations reads, RoutineProcessSnapshotScope processes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        DateTimeOffset now = reads.UtcNow();
        List<RoutineReadinessItem> checks = [];
        Dictionary<string, CycleDevice> targets = [];
        int? processId = null;
        string routingState = routine.RouteToApplication ? "unknown" : "not-required";
        checks.Add(new("enabled", routine.Enabled ? "ready" : "blocked", routine.Enabled ? "routine-enabled" : "routine-disabled",
            routine.Enabled ? "The routine is enabled." : "The routine is disabled."));
        RoutineValidator.AddReadinessActionChecks(routine, checks);

        RoutineConditions conditions = routine.Conditions;
        if (conditions.ValidateMessage() is { } conditionError)
            checks.Add(new("requirements", "blocked", "routine-condition-invalid", LocalizationService.English.Format(conditionError)) { UiMessage = conditionError });
        else
        {
            if (conditions.TimeWindow != null) Requirement("time", new() { TimeWindow = conditions.TimeWindow });
            if (conditions.Device != null) Requirement("required-device", new() { Device = conditions.Device, DeviceAvailable = conditions.DeviceAvailable, DeviceMustBeDefault = conditions.DeviceMustBeDefault }, conditions.Device.Name);
            if (!string.IsNullOrWhiteSpace(conditions.RunningAppPath)) Requirement("required-app", new() { RunningAppPath = conditions.RunningAppPath, ApplicationMustBeRunning = conditions.ApplicationMustBeRunning }, conditions.RunningAppPath);
            if (!string.IsNullOrWhiteSpace(conditions.ConnectedNetwork)) Requirement("required-network", new() { ConnectedNetwork = conditions.ConnectedNetwork, NetworkMustBeConnected = conditions.NetworkMustBeConnected }, conditions.ConnectedNetwork);
        }

        bool needsMonitorOutput = routine.InputMonitoringAction == RoutineInputMonitoringAction.Enable;
        CycleDevice? explicitMonitorOutput = null;
        if (needsMonitorOutput)
        {
            try { explicitMonitorOutput = reads.GetListenMonitorOutput?.Invoke(); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception)
            {
                // An unreadable configured target is not an instruction to use the default output.
                needsMonitorOutput = false;
                checks.Add(new("input-monitoring-output", "unknown", "routine-check-unavailable", "This part of the routine could not be checked."));
            }
        }
        bool hasExplicitMonitorOutput = explicitMonitorOutput != null
            && (!string.IsNullOrWhiteSpace(explicitMonitorOutput.Id)
                || !string.IsNullOrWhiteSpace(explicitMonitorOutput.Name)
                || !string.IsNullOrEmpty(explicitMonitorOutput.StableId));

        if (!string.IsNullOrWhiteSpace(routine.OutputDeviceId)) Target("output", true, new() { Id = routine.OutputDeviceId, Name = routine.OutputDeviceName, StableId = routine.OutputDeviceStableId });
        else if (routine.MasterVolumePercent.HasValue || routine.OutputMuteAction != RoutineMuteAction.Unchanged || (needsMonitorOutput && !hasExplicitMonitorOutput)) DefaultTarget("output", true);
        if (hasExplicitMonitorOutput) Target("input-monitoring-output", true, explicitMonitorOutput!);
        else if (routine.RouteToApplication && !string.IsNullOrWhiteSpace(routine.OutputDeviceId) && needsMonitorOutput)
            DefaultTarget("input-monitoring-default-output", true);
        if (!string.IsNullOrWhiteSpace(routine.InputDeviceId)) Target("input", false, new() { Id = routine.InputDeviceId, Name = routine.InputDeviceName, StableId = routine.InputDeviceStableId });
        else if (routine.MicVolumePercent.HasValue || routine.InputMuteAction != RoutineMuteAction.Unchanged || routine.InputMonitoringAction != RoutineInputMonitoringAction.Unchanged) DefaultTarget("input", false);
        if (routine.RouteToApplication && !string.IsNullOrWhiteSpace(routine.InputDeviceId) && routine.InputMonitoringAction != RoutineInputMonitoringAction.Unchanged)
            DefaultTarget("input-monitoring-default-input", false);
        if (routine.CommunicationsOutput is { } output) Target("communications-output", true, new() { Id = output.Id, Name = output.Name, StableId = output.StableId });
        if (routine.CommunicationsInput is { } input) Target("communications-input", false, new() { Id = input.Id, Name = input.Name, StableId = input.StableId });
        MuteAction("output-mute", true, routine.OutputMuteAction);
        MuteAction("input-mute", false, routine.InputMuteAction);
        if (routine.RouteToApplication)
        {
            if (!RoutineTriggerPathHelper.LooksLikeSupportedStartupTarget(routine.TargetAppPath))
            {
                routingState = "blocked";
                checks.Add(new("application-routing", "blocked", "routine-target-app-invalid",
                    "Application audio routing requires a target .exe path or packaged app.", routine.TargetAppPath));
            }
            else
            {
                Inspect("application-routing", () =>
                {
                    bool running = CliRoutineExecutionPolicy.TryResolveManualRunProcessId(routine, processes, out processId, out string? resolutionCode, out _);
                    if (!running && resolutionCode == CliRoutineExecutionPolicy.TargetAppUnavailableCode)
                    {
                        routingState = "unknown";
                        return new("application-routing", "unknown", "routine-condition-unavailable",
                            "The target application's running state could not be determined.", routine.TargetAppPath);
                    }
                    routingState = running ? "app-running-audio-not-checked" : "waiting-for-app";
                    return new("application-routing", running ? "ready" : "waiting", running ? "routine-target-app-running" : "routine-target-app-not-running",
                        running ? "The target application is running. Routing may still wait for its audio session; this check does not test or change routes."
                            : "Manual execution requires the target application to be running.", routine.TargetAppPath);
                });
            }
        }
        token.ThrowIfCancellationRequested();
        bool ready = checks.All(static check => check.Status == "ready");
        return (new(now, ready, routingState, checks), targets, processId);

        void Requirement(string area, RoutineConditions requirement, string? target = null) => Inspect(area, () =>
        {
            var failure = RoutineConditionEvaluator.Evaluate(requirement, reads, token);
            return failure is { } failed ? new(area, failed.Code == "routine-condition-unavailable" ? "unknown" : "blocked", failed.Code, failed.Reason, target)
                : new(area, "ready", "routine-condition-met", "The requirement is met.", target);
        });

        void Target(string area, bool playback, CycleDevice configured) => Inspect(area, () =>
        {
            var inventory = reads.GetActiveDevices(playback);
            (CycleDevice? Device, bool Ambiguous) resolved;
            if (string.IsNullOrWhiteSpace(configured.Id) && !string.IsNullOrEmpty(configured.StableId))
            {
                resolved = new RoutineDeviceReference { Id = configured.Id, Name = configured.Name, StableId = configured.StableId, Playback = playback }.Resolve(inventory);
            }
            else if (string.IsNullOrWhiteSpace(configured.Id) && string.IsNullOrEmpty(configured.StableId) && !string.IsNullOrWhiteSpace(configured.Name))
            {
                if (inventory is AudioDeviceInventory { IsComplete: false })
                {
                    resolved = (null, false);
                }
                else
                {
                    CycleDevice? named = PersistedAudioDeviceResolver.TryResolveUniqueBestNameMatch(configured.Name, inventory, out bool nameAmbiguous);
                    resolved = (named, nameAmbiguous);
                }
            }
            else
            {
                resolved = PersistedAudioDeviceResolver.ResolveMatch(configured, inventory);
            }

            var (Device, Ambiguous) = resolved;
            if (Device != null) targets[area] = Device;
            if (Device == null && inventory is AudioDeviceInventory { IsComplete: false })
                return new(area, "unknown", "routine-check-unavailable", "The target device could not be checked because discovery was incomplete.", configured.Name);
            return new(area, Device == null ? "blocked" : "ready",
                Device != null ? "routine-target-available" : Ambiguous ? "routine-target-ambiguous" : "routine-target-unavailable",
                Device != null ? "The target device is currently available."
                    : Ambiguous ? "Multiple devices match this target; it cannot be resolved uniquely." : "The target device is currently unavailable. Reconnect was not attempted.",
                Device?.Name ?? configured.Name);
        });

        void DefaultTarget(string area, bool playback) => Inspect(area, () =>
        {
            if (reads.GetDefaultDevice == null) return new(area, "unknown", "routine-default-device-unavailable", "The current default device could not be checked.");
            CycleDevice? device = reads.GetDefaultDevice(playback);
            if (device != null) targets[area] = device;
            return new(area, device == null ? "blocked" : "ready", device == null ? "routine-default-device-missing" : "routine-default-device-available",
                device == null ? "A current default device is not available for the action." : "The action targets the current default device.", device?.Name);
        });

        void MuteAction(string area, bool playback, RoutineMuteAction action)
        {
            if (action == RoutineMuteAction.Unchanged || !Enum.IsDefined(action) || reads.GetMuteBlockReason == null) return;
            Inspect(area, () =>
            {
                string? blocked = reads.GetMuteBlockReason(playback, action == RoutineMuteAction.Mute);
                return new(area, blocked == null ? "ready" : "blocked", blocked == null ? "routine-mute-allowed" : "routine-mute-blocked",
                    blocked ?? "The mute action is allowed by the current runtime controls.");
            });
        }

        void Inspect(string area, Func<RoutineReadinessItem> inspect)
        {
            token.ThrowIfCancellationRequested();
            try { checks.Add(inspect()); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception) { checks.Add(new(area, "unknown", "routine-check-unavailable", "This part of the routine could not be checked.")); }
        }
    }
}
