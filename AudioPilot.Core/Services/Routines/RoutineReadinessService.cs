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
    internal bool Unavailable => Checks.Any(static check => check.Status == "unknown");

    internal string FormatForUi(LocalizationService localization)
    {
        string heading = Unavailable ? "Routine_ReadinessUnavailable" : Ready ? "Routine_Ready" : "Routine_NotReady";
        return string.Join(Environment.NewLine, new[] { localization[heading] }.Concat(
            Checks.Where(static check => check.Status != "ready" || check.Area == "application-routing").Select(check =>
                $"• {(check.UiMessage == null ? AppMessages.Translate(check.Message, localization) : localization.Format(check.UiMessage))}{(check.Target == null ? "" : $" ({check.Target})")}")));
    }
}

/// <summary>Inspects current manual-run readiness using only read operations, without changing routine state.</summary>
internal sealed class RoutineReadinessService(RoutineReadOperations operations, IRoutineProcessSnapshotProvider processes)
{
    internal Task<RoutineReadinessResult> CheckAsync(AudioRoutine routine, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(routine);
        AudioRoutine snapshot = routine.Clone();
        return Task.Run(() =>
        {
            var scope = new RoutineProcessSnapshotScope(processes, CaptureOptions([snapshot]));
            return Check(snapshot, ReadsFor(scope), scope, cancellationToken);
        }, cancellationToken);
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
            RoutineReadOperations reads = sourceReads with
            {
                UtcNow = () => now,
                GetActiveDevices = playback =>
                {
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
                IsApplicationRunning = sourceReads.IsApplicationRunning == null ? null : target =>
                {
                    if (!apps.TryGetValue(target, out var value))
                        apps[target] = value = new(() => sourceReads.IsApplicationRunning(target));
                    return value.Value;
                },
            };
            var results = new List<(AudioRoutine, RoutineReadinessResult)>(snapshots.Length);
            foreach (AudioRoutine routine in snapshots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                results.Add((routine, Check(routine, reads, scope, cancellationToken, devicesAlreadyCached: true)));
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

    private static RoutineReadinessResult Check(AudioRoutine routine, RoutineReadOperations operations, RoutineProcessSnapshotScope processes, CancellationToken token, bool devicesAlreadyCached = false)
    {
        token.ThrowIfCancellationRequested();
        DateTimeOffset now = operations.UtcNow();
        List<RoutineReadinessItem> checks = [];
        Dictionary<bool, Lazy<IReadOnlyList<CycleDevice>>>? devices = devicesAlreadyCached ? null : [];
        IReadOnlyList<CycleDevice> Devices(bool playback)
        {
            token.ThrowIfCancellationRequested();
            if (devices == null) return operations.GetActiveDevices(playback);
            if (!devices.TryGetValue(playback, out var result)) devices[playback] = result = new(() => operations.GetActiveDevices(playback));
            return result.Value;
        }
        RoutineReadOperations reads = operations with { GetActiveDevices = Devices, UtcNow = () => now };
        string routingState = routine.RouteToApplication ? "unknown" : "not-required";
        checks.Add(new("enabled", routine.Enabled ? "ready" : "blocked", routine.Enabled ? "routine-enabled" : "routine-disabled",
            routine.Enabled ? "The routine is enabled." : "The routine is disabled."));
        if (!routine.HasExecutionTarget) checks.Add(new("actions", "blocked", "routine-has-no-targets", "The routine has no configured actions."));
        if (routine.ValidateCommunicationsTargetsMessage() is { } communicationsError)
            checks.Add(new("actions", "blocked", "routine-invalid-communications", LocalizationService.English.Format(communicationsError)) { UiMessage = communicationsError });
        if (!Enum.IsDefined(routine.OutputMuteAction) || !Enum.IsDefined(routine.InputMuteAction) || !Enum.IsDefined(routine.AppMuteAction))
            checks.Add(new("actions", "blocked", "routine-invalid-mute", "The routine contains an unknown mute action."));
        if (!Enum.IsDefined(routine.InputMonitoringAction))
            checks.Add(new("actions", "blocked", "routine-invalid-input-monitoring", "The routine contains an unknown input monitoring action."));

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

        CycleDevice? explicitMonitorOutput = routine.InputMonitoringAction == RoutineInputMonitoringAction.Enable
            ? reads.GetListenMonitorOutput?.Invoke()
            : null;
        bool hasExplicitMonitorOutput = explicitMonitorOutput != null
            && (!string.IsNullOrWhiteSpace(explicitMonitorOutput.Id)
                || !string.IsNullOrWhiteSpace(explicitMonitorOutput.Name)
                || !string.IsNullOrEmpty(explicitMonitorOutput.StableId));

        if (!string.IsNullOrWhiteSpace(routine.OutputDeviceId)) Target("output", true, new() { Id = routine.OutputDeviceId, Name = routine.OutputDeviceName, StableId = routine.OutputDeviceStableId });
        else if (routine.MasterVolumePercent.HasValue || routine.OutputMuteAction != RoutineMuteAction.Unchanged || (routine.InputMonitoringAction == RoutineInputMonitoringAction.Enable && !hasExplicitMonitorOutput)) DefaultTarget("output", true);
        if (hasExplicitMonitorOutput) Target("input-monitoring-output", true, explicitMonitorOutput!);
        else if (routine.RouteToApplication && !string.IsNullOrWhiteSpace(routine.OutputDeviceId) && routine.InputMonitoringAction == RoutineInputMonitoringAction.Enable)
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
                    bool running = CliRoutineExecutionPolicy.TryResolveManualRunProcessId(routine, processes, out _, out string? resolutionCode, out _);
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
        return new(now, checks.All(static check => check.Status == "ready"), routingState, checks);

        void Requirement(string area, RoutineConditions requirement, string? target = null) => Inspect(area, () =>
        {
            var failure = RoutineConditionEvaluator.Evaluate(requirement, reads, token);
            return failure is { } failed ? new(area, failed.Code == "routine-condition-unavailable" ? "unknown" : "blocked", failed.Code, failed.Reason, target)
                : new(area, "ready", "routine-condition-met", "The requirement is met.", target);
        });

        void Target(string area, bool playback, CycleDevice configured) => Inspect(area, () =>
        {
            var inventory = Devices(playback);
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
