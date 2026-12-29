using System.Diagnostics;
using AudioPilot.Logging;
using AudioPilot.Models;

namespace AudioPilot.Services.Routines;

/// <summary>Executes a snapshot of a routine without owning UI state or application-trigger lifetimes.</summary>
internal sealed class RoutineExecutionService(RoutineExecutionOperations operations, Logger logger)
{
    private readonly record struct DeviceSwitchResult(
        bool Success, string? DeviceName, bool AwaitingAppCompletion = false, bool AppRouteApplied = false,
        string? FailureDetail = null, bool ReconnectAttempted = false, bool ReconnectSucceeded = false, IRoutineAudioChange? Change = null,
        bool TargetUnavailable = false, bool Changed = false, string? TargetDeviceId = null);

    internal async Task<RoutineExecutionResult> ExecuteAsync(
        AudioRoutine routine, RoutineExecutionOptions options, int? processId = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(routine);
        cancellationToken.ThrowIfCancellationRequested();
        AudioRoutine snapshot = routine.Clone();
        // Device lookup and COM-backed actions can block even when a switch completes synchronously.
        // Capture the caller's draft before dispatch; keep all execution stages off its UI context.
        return await Task.Run(() => ExecuteCoreAsync(snapshot, options, processId, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<RoutineExecutionResult> ExecuteCoreAsync(
        AudioRoutine snapshot, RoutineExecutionOptions options, int? processId, CancellationToken cancellationToken)
    {
        using var trace = snapshot.Speech == null ? OperationTrace.Start("routine-execution", logger) : null;
        cancellationToken.ThrowIfCancellationRequested();
        long started = Stopwatch.GetTimestamp();
        if (TryValidatePreconditions(snapshot, processId, trace, cancellationToken) is { } earlyResult)
            return earlyResult;

        var changes = new List<IRoutineAudioChange>(6);
        bool handedOff = false;
        try
        {
            DeviceSwitchResult? output = snapshot.HasOutputTarget
                ? await ExecuteDeviceAsync(snapshot, true, options, processId, false, cancellationToken) : null;
            if (output?.Change != null) changes.Add(output.Value.Change);
            cancellationToken.ThrowIfCancellationRequested();

            DeviceSwitchResult? input = snapshot.HasInputTarget
                ? await ExecuteDeviceAsync(snapshot, false, options, processId, false, cancellationToken) : null;
            if (input?.Change != null) changes.Add(input.Value.Change);
            cancellationToken.ThrowIfCancellationRequested();

            string? preferredAppAudioOutputDeviceId = snapshot.RouteToApplication
                && output is { Success: true, AppRouteApplied: true, TargetDeviceId: { Length: > 0 } routedOutputId }
                ? routedOutputId
                : null;
            RoutineAppAudioApplicationResult? appAudio = snapshot.HasAppAudioTarget && processId is > 0
                ? ApplyAppAudio((uint)processId.Value, snapshot.TargetAppPath, snapshot.AppVolumePercent, snapshot.AppMuteAction, preferredAppAudioOutputDeviceId, options, changes, snapshot.AppVolumeLowerOnly, cancellationToken) : null;
            cancellationToken.ThrowIfCancellationRequested();

            DeviceSwitchResult? communicationsOutput = snapshot.CommunicationsOutput != null
                ? await ExecuteDeviceAsync(snapshot, true, options, null, true, cancellationToken) : null;
            if (communicationsOutput?.Change != null) changes.Add(communicationsOutput.Value.Change);
            cancellationToken.ThrowIfCancellationRequested();

            DeviceSwitchResult? communicationsInput = snapshot.CommunicationsInput != null
                ? await ExecuteDeviceAsync(snapshot, false, options, null, true, cancellationToken) : null;
            if (communicationsInput?.Change != null) changes.Add(communicationsInput.Value.Change);
            cancellationToken.ThrowIfCancellationRequested();

            RoutineVolumeApplicationResult? outputVolume = snapshot.OutputVolumePercent is decimal master
                ? ApplyVolume(true, snapshot.OutputDeviceId, master, options.CaptureAudioRestoration, changes, cancellationToken, snapshot.OutputVolumeLowerOnly) : null;
            cancellationToken.ThrowIfCancellationRequested();

            RoutineVolumeApplicationResult? inputVolume = snapshot.InputVolumePercent is decimal mic
                ? ApplyVolume(false, snapshot.InputDeviceId, mic, options.CaptureAudioRestoration, changes, cancellationToken) : null;
            cancellationToken.ThrowIfCancellationRequested();

            RoutineMuteApplicationResult? outputMute = ApplyMute(true, snapshot.OutputDeviceId, snapshot.OutputMuteAction, output?.Success, options, changes, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            RoutineMuteApplicationResult? inputMute = ApplyMute(false, snapshot.InputDeviceId, snapshot.InputMuteAction, input?.Success, options, changes, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            string? inputMonitoringDeviceId = !snapshot.RouteToApplication && !string.IsNullOrWhiteSpace(snapshot.InputDeviceId)
                ? snapshot.InputDeviceId
                : null;
            RoutineInputMonitoringApplicationResult? inputMonitoring = ApplyInputMonitoring(snapshot.InputMonitoringAction, inputMonitoringDeviceId, snapshot.RouteToApplication ? null : input?.Success, options, changes, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            RoutineAppAudioApplicationResult? appAudioRulesResult = ApplyAppAudioRules(snapshot, options, changes, out var launchRoutes, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            RoutineExecutionResult result = BuildExecutionResult(
                snapshot, options, processId, started, changes,
                output, input, communicationsOutput, communicationsInput,
                outputVolume, inputVolume, outputMute, inputMute, inputMonitoring, appAudio, appAudioRulesResult);
            handedOff = true;
            trace?.Complete(result.Success ? "success" : "partial-or-failed");
            return result with { LaunchRoutes = launchRoutes };
        }
        finally { if (!handedOff) new RoutineAudioRestoration(changes, snapshot.Speech == null ? logger : null).Complete(options.CaptureAudioRestoration); }
    }

    private RoutineExecutionResult? TryValidatePreconditions(
        AudioRoutine snapshot, int? processId, OperationTrace? trace, CancellationToken cancellationToken)
    {
        if (snapshot.ValidateCommunicationsTargets() is { } targetError)
        {
            return new RoutineExecutionResult(false, Communications: new(FailureDetail: targetError));
        }
        if (snapshot.AppAudioRules?.Exists(static r => r is { HasRoute: true }) == true
            && (snapshot.Speech != null || !RoutineValidator.ValidateAppAudioRules(snapshot.AppAudioRules, RoutineValidator.GetPrimaryAppAudioTargetKey(snapshot)).IsValid))
        {
            return new RoutineExecutionResult(false, AppAudio: new(Succeeded: false, FailureDetail: "Invalid application routing rules."));
        }
        if (!Enum.IsDefined(snapshot.OutputMuteAction) || !Enum.IsDefined(snapshot.InputMuteAction) || !Enum.IsDefined(snapshot.AppMuteAction)
            || (snapshot.AppAudioRules != null && snapshot.AppAudioRules.Any(static rule => rule != null && !Enum.IsDefined(rule.MuteAction))))
        {
            return new RoutineExecutionResult(false, Mute: new(FailureDetail: "Unknown routine mute action."));
        }
        if (!Enum.IsDefined(snapshot.InputMonitoringAction))
        {
            return new RoutineExecutionResult(false, InputMonitoring: new(FailureDetail: "Unknown routine input monitoring action."));
        }
        if (snapshot.Conditions.HasRequirements)
        {
            (string Code, string Reason)? condition = CheckConditions(snapshot.Conditions, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (condition is { } failure)
            {
                if (snapshot.Speech == null)
                    logger.Info("RoutineExecutionService", () => $"routine-condition-skipped | routineId={LogPrivacy.Id(snapshot.Id)} code={failure.Code}");
                trace?.Complete(failure.Code);
                return new RoutineExecutionResult(false, Skipped: true, SkipCode: failure.Code, SkipReason: failure.Reason);
            }
        }
        if (snapshot.RouteToApplication && processId is not > 0)
        {
            trace?.Complete("target-app-unavailable");
            return new RoutineExecutionResult(
                false,
                Output: snapshot.HasOutputTarget ? new(Succeeded: false, FailureDetail: "Target application is not running.") : default,
                Input: snapshot.HasInputTarget ? new(Succeeded: false, FailureDetail: "Target application is not running.") : default,
                AppAudio: snapshot.HasAppAudioTarget ? new(Succeeded: false, FailureDetail: "Target application is not running.") : default,
                Skipped: true);
        }

        return null;
    }

    private RoutineExecutionResult BuildExecutionResult(
        AudioRoutine snapshot,
        RoutineExecutionOptions options,
        int? processId,
        long started,
        List<IRoutineAudioChange> changes,
        DeviceSwitchResult? output,
        DeviceSwitchResult? input,
        DeviceSwitchResult? communicationsOutput,
        DeviceSwitchResult? communicationsInput,
        RoutineVolumeApplicationResult? outputVolume,
        RoutineVolumeApplicationResult? inputVolume,
        RoutineMuteApplicationResult? outputMute,
        RoutineMuteApplicationResult? inputMute,
        RoutineInputMonitoringApplicationResult? inputMonitoring,
        RoutineAppAudioApplicationResult? appAudio,
        RoutineAppAudioApplicationResult? appAudioRulesResult)
    {
        bool primaryAppAudioSuccess = appAudio == null || (appAudio.Value.Success && (appAudio.Value.Applied || (options.AllowDeferredRouting && appAudio.Value.DeferredNoAudio)));
        bool rulesAppAudioSuccess = appAudioRulesResult == null || appAudioRulesResult.Value.Success;
        bool appAudioSuccess = primaryAppAudioSuccess && rulesAppAudioSuccess;
        bool appAudioDeferred = options.AllowDeferredRouting && appAudio?.DeferredNoAudio == true;
        RoutineAudioRestoration? restoration = changes.Count > 0 || (options.CaptureAudioRestoration && snapshot.HasAppAudioRules)
            ? new RoutineAudioRestoration(changes, snapshot.Speech == null ? logger : null)
            : null;
        string? primaryAppAudioFailure = primaryAppAudioSuccess ? null : appAudio?.FailureDetail ?? (appAudio?.DeferredNoAudio == true ? "Per-app audio control is pending until the application produces audio." : "Failed to apply per-app playback volume or mute.");
        string? rulesAppAudioFailure = rulesAppAudioSuccess ? null : appAudioRulesResult?.FailureDetail ?? "Failed to apply per-app playback volume or mute.";

        bool allSucceeded = (communicationsOutput?.Success ?? true) && (communicationsInput?.Success ?? true)
            && (output?.Success ?? true) && (input?.Success ?? true)
            && (outputVolume?.Success ?? true) && (inputVolume?.Success ?? true)
            && (outputMute?.Success ?? true) && (inputMute?.Success ?? true)
            && (inputMonitoring?.Success ?? true) && appAudioSuccess;

        bool audioChanged = output?.Changed == true || input?.Changed == true
            || communicationsOutput?.Changed == true || communicationsInput?.Changed == true
            || outputVolume?.Changed == true || inputVolume?.Changed == true
            || outputMute?.Changed == true || inputMute?.Changed == true
            || inputMonitoring?.Changed == true || appAudio?.Changed == true || appAudioRulesResult?.Changed == true;

        return new RoutineExecutionResult(
            Success: allSucceeded,
            Output: ToDeviceStageResult(output),
            Input: ToDeviceStageResult(input),
            Communications: new RoutineCommunicationsStageResult(
                communicationsOutput?.Success,
                communicationsInput?.Success,
                CombineFailureDetails(communicationsOutput?.FailureDetail, communicationsInput?.FailureDetail)),
            Volume: new RoutineVolumeStageResult(outputVolume?.Success, inputVolume?.Success)
            {
                HasPendingRestore = outputVolume?.Change != null || inputVolume?.Change != null,
            },
            Mute: new RoutineMuteStageResult(
                outputMute?.Success,
                inputMute?.Success,
                CombineFailureDetails(outputMute?.FailureDetail, inputMute?.FailureDetail)),
            InputMonitoring: new RoutineInputMonitoringStageResult(inputMonitoring?.Success, inputMonitoring?.FailureDetail),
            AppAudio: new RoutineAppAudioStageResult(
                Succeeded: appAudio == null && appAudioRulesResult == null ? null : appAudioSuccess,
                Applied: appAudio?.Applied ?? false,
                FailureDetail: CombineFailureDetails(primaryAppAudioFailure, rulesAppAudioFailure),
                AppliedProcessIds: appAudio?.AppliedProcessIds,
                RulesApplied: appAudioRulesResult?.Applied ?? false,
                AppliedRuleSessionKeys: appAudioRulesResult?.AppliedSessionKeys),
            AwaitingAppCompletion: (output?.AwaitingAppCompletion ?? false) || (input?.AwaitingAppCompletion ?? false) || appAudioDeferred,
            RoutingProcessId: snapshot.RouteToApplication ? processId : null,
            ElapsedMs: Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            AudioRestoration: restoration,
            OwnsRoleRestoration: operations.OwnsRoleRestoration && !snapshot.RouteToApplication,
            OwnsVolumeRestoration: operations.OwnsVolumeRestoration,
            OnlyExpectedActionsFailed: AreOnlyExpectedActionsFailed(output, input, communicationsOutput, communicationsInput, outputVolume, inputVolume, outputMute, inputMute, inputMonitoring, appAudioSuccess),
            AudioChanged: audioChanged);
    }

    private static RoutineDeviceStageResult ToDeviceStageResult(DeviceSwitchResult? stage) => stage is { } value
        ? new RoutineDeviceStageResult(
            Succeeded: value.Success,
            DeviceName: value.Success ? value.DeviceName : null,
            FailureDetail: value.FailureDetail,
            AppRouteApplied: value.AppRouteApplied,
            ReconnectAttempted: value.ReconnectAttempted,
            ReconnectSucceeded: value.ReconnectSucceeded)
        {
            AppliedRouteId = value.AppRouteApplied ? value.TargetDeviceId : null,
        }
        : default;

    private static bool AreOnlyExpectedActionsFailed(
        DeviceSwitchResult? output,
        DeviceSwitchResult? input,
        DeviceSwitchResult? communicationsOutput,
        DeviceSwitchResult? communicationsInput,
        RoutineVolumeApplicationResult? outputVolume,
        RoutineVolumeApplicationResult? inputVolume,
        RoutineMuteApplicationResult? outputMute,
        RoutineMuteApplicationResult? inputMute,
        RoutineInputMonitoringApplicationResult? inputMonitoring,
        bool appAudioSuccess)
    {
        bool missingOutput = MissingTarget(output);
        bool missingInput = MissingTarget(input);
        if (!missingOutput && !missingInput && !MissingTarget(communicationsOutput) && !MissingTarget(communicationsInput)
            && outputMute?.BlockedByMuteSafeguard != true && inputMute?.BlockedByMuteSafeguard != true)
            return false;

        // A volume or mute action on the same missing endpoint cannot succeed independently.
        return !AvailableTargetFailed(output) && !AvailableTargetFailed(input)
            && !AvailableTargetFailed(communicationsOutput) && !AvailableTargetFailed(communicationsInput)
            && (missingOutput || (outputVolume?.Success != false && !MuteFailed(outputMute)))
            && (missingInput || (inputVolume?.Success != false && !MuteFailed(inputMute) && inputMonitoring?.Success != false))
            && appAudioSuccess;

        static bool MissingTarget(DeviceSwitchResult? result) => result is { Success: false, TargetUnavailable: true };
        static bool AvailableTargetFailed(DeviceSwitchResult? result) => result is { Success: false, TargetUnavailable: false };
        static bool MuteFailed(RoutineMuteApplicationResult? result) => result is { Success: false, BlockedByMuteSafeguard: false };
    }

    private RoutineMuteApplicationResult? ApplyMute(
        bool playback, string? id, RoutineMuteAction action, bool? switched,
        RoutineExecutionOptions options, List<IRoutineAudioChange> changes, CancellationToken cancellationToken)
    {
        if (action == RoutineMuteAction.Unchanged) return null;
        string opId = $"routine-mute:{Guid.NewGuid():N}";
        RoutineMuteApplicationResult applied;
        try
        {
            applied = switched == false
                ? new(false, FailureDetail: "The target device could not be selected.")
                : options.Deafen && action == RoutineMuteAction.Unmute
                    ? new(false, FailureDetail: "Unmute is blocked while deafen is active.", BlockedByMuteSafeguard: true)
                    : operations.ApplyMute?.Invoke(new RoutineMuteRequest(
                        playback,
                        string.IsNullOrWhiteSpace(id) ? null : id,
                        action == RoutineMuteAction.Mute,
                        options.CaptureAudioRestoration,
                        opId))
                        ?? new(false, FailureDetail: "Endpoint mute control is unavailable.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.Warning("RoutineExecutionService", $"routine-mute-apply-failed | opId={opId}", nameof(ApplyMute), ex);
            applied = new(false, FailureDetail: "The endpoint mute action failed.");
        }
        if (applied.Change != null) changes.Add(applied.Change);
        if (!applied.Success)
            logger.Warning("RoutineExecutionService", () => $"routine-mute-action-blocked | flow={(playback ? "output" : "input")} action={action} reason={applied.FailureDetail} opId={opId}");
        return applied;
    }

    private RoutineInputMonitoringApplicationResult? ApplyInputMonitoring(
        RoutineInputMonitoringAction action, string? targetInputDeviceId, bool? inputSwitched,
        RoutineExecutionOptions options, List<IRoutineAudioChange> changes, CancellationToken cancellationToken)
    {
        if (action == RoutineInputMonitoringAction.Unchanged) return null;
        string opId = $"routine-input-monitoring:{Guid.NewGuid():N}";
        RoutineInputMonitoringApplicationResult applied;
        try
        {
            applied = inputSwitched == false
                ? new(false, FailureDetail: "The target microphone could not be selected.")
                : operations.ApplyInputMonitoring?.Invoke(new RoutineInputMonitoringRequest(
                    targetInputDeviceId,
                    action == RoutineInputMonitoringAction.Enable,
                    options.CaptureAudioRestoration,
                    opId))
                    ?? new(false, FailureDetail: "Input monitoring control is unavailable.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.Warning("RoutineExecutionService", $"routine-input-monitoring-apply-failed | opId={opId}", nameof(ApplyInputMonitoring), ex);
            applied = new(false, FailureDetail: "The input monitoring action failed.");
        }
        if (applied.Change != null) changes.Add(applied.Change);
        return applied;
    }

    private RoutineAppAudioApplicationResult? ApplyAppAudio(
        uint pid, string targetAppPath, decimal? volumePercent, RoutineMuteAction muteAction, string? preferredOutputDeviceId,
        RoutineExecutionOptions options, List<IRoutineAudioChange> changes, bool lowerOnly, CancellationToken cancellationToken)
    {
        if (!volumePercent.HasValue && muteAction == RoutineMuteAction.Unchanged) return null;
        string opId = $"routine-app-audio:{Guid.NewGuid():N}";
        RoutineAppAudioApplicationResult applied;
        try
        {
            applied = operations.ApplyAppAudio?.Invoke(new RoutineAppAudioRequest(
                pid, targetAppPath, volumePercent, muteAction, options.CaptureAudioRestoration, opId, preferredOutputDeviceId, lowerOnly))
                ?? new(false, FailureDetail: "Per-app audio control is unavailable.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.Warning("RoutineExecutionService", $"routine-app-audio-apply-failed | opId={opId}", nameof(ApplyAppAudio), ex);
            applied = new(false, FailureDetail: "Failed to apply per-app playback volume or mute.");
        }
        if (applied.Change != null) changes.Add(applied.Change);
        return applied;
    }

    private RoutineAppAudioApplicationResult? ApplyAppAudioRules(
        AudioRoutine routineSnapshot, RoutineExecutionOptions options, List<IRoutineAudioChange> changes,
        out List<RoutineLaunchRoute>? launchRoutes, CancellationToken cancellationToken)
    {
        launchRoutes = null;
        if (!routineSnapshot.HasAppAudioRules) return null;
        // Session writes, skipped targets and restoration can all disclose the timing
        // of speech, even when the routine name and application path are redacted.
        Logger? activityLogger = routineSnapshot.Speech == null ? logger : null;
        List<RoutineAppAudioRule> validRules = [.. routineSnapshot.EnumerateValidAppAudioRules()];
        if (validRules.Count == 0) return null;

        IReadOnlyList<RoutineProcessSnapshot>? preCapturedSnapshots = null;
        RoutineAppStartSnapshotSet? preCapturedSnapshotSet = null;
        if ((operations.ApplyAppAudioRule != null || operations.ApplyAppRoute != null) && operations.CaptureAppAudioRuleSnapshots != null)
        {
            try
            {
                (preCapturedSnapshots, preCapturedSnapshotSet) = operations.CaptureAppAudioRuleSnapshots(validRules);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                activityLogger?.Warning("RoutineExecutionService", "routine-app-audio-rule-snapshot-capture-failed", nameof(ApplyAppAudioRules), ex);
                preCapturedSnapshots = null;
                preCapturedSnapshotSet = null;
            }
        }

        bool anySucceeded = true;
        bool anyApplied = false;
        bool anyChanged = false;
        string? failureDetail = null;
        HashSet<string>? appliedSessionKeys = null;
        using var ramps = new RoutineVolumeRamps(activityLogger);
        IReadOnlyList<CycleDevice>? outputs = null, inputs = null;
        HashSet<(int Pid, bool Playback)>? routed = null;

        void ApplyRoute(RoutineDeviceReference? target, RoutineProcessSnapshot process, RoutineLaunchRoute? launch)
        {
            if (target == null) return;
            cancellationToken.ThrowIfCancellationRequested();
            bool playback = target.Playback;
            try
            {
                var inventory = playback ? (outputs ??= operations.GetActiveDevices(true)) : (inputs ??= operations.GetActiveDevices(false));
                var (device, _) = target.Resolve(inventory);
                routed ??= [];
                if (device != null && process.StartTimeUtcTicks is > 0 && routed.Add((process.ProcessId, playback))
                    && operations.ApplyAppRoute?.Invoke(process, playback, device.Id, options.CaptureAudioRestoration) is { } result)
                {
                    if (launch != null && result.DeferredNoAudio)
                    {
                        launch.SetPending(playback, true);
                        return;
                    }
                    if (result.Change != null)
                    {
                        if (launch != null) launch.Own(playback, result.Change);
                        else changes.Add(result.Change);
                    }
                    anyChanged |= result.Changed;
                    anyApplied |= result.Applied;
                    if (result.Success) return;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                activityLogger?.Warning("RoutineExecutionService", $"routine-rule-route-failed | error={ex.GetType().Name}");
            }
            anySucceeded = false;
            failureDetail ??= playback ? "Failed to apply per-app output routing." : "Failed to apply per-app input routing.";
        }

        foreach (RoutineAppAudioRule rule in validRules)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (rule.HasRoute)
            {
                // A closed app is optional. Never pass a missing process to system-default switching.
                RoutineProcessSnapshot? running = preCapturedSnapshots != null &&
                    RoutineApplicationRouting.FindRunningProcessId(rule.AppPath, preCapturedSnapshots) is int pid
                    ? preCapturedSnapshots.First(p => p.ProcessId == pid) : null;
                bool closed = running == null && preCapturedSnapshots != null &&
                    RoutineApplicationRouting.GetApplicationPresence(rule.AppPath, preCapturedSnapshots) == false;
                RoutineLaunchRoute? launch = null;
                if (rule.RouteOnLaunch && options.TrackLaunchRoutes && routineSnapshot.IsStatefulTrigger &&
                    (closed || running is { StartTimeUtcTicks: > 0, IdentityUnavailable: false }))
                {
                    launch = new(rule, running, options.CaptureAudioRestoration ? changes : null);
                    (launchRoutes ??= []).Add(launch);
                }
                if (running is { } process)
                {
                    ApplyRoute(rule.Output, process, launch);
                    ApplyRoute(rule.Input, process, launch);
                }
                else if (!closed)
                {
                    anySucceeded = false;
                    failureDetail ??= "The target application's running state could not be determined.";
                }
            }
            if (!rule.HasSessionAction) continue;
            string opId = activityLogger == null ? string.Empty : $"routine-app-audio-rule:{Guid.NewGuid():N}";
            RoutineAppAudioApplicationResult applied;
            try
            {
                applied = operations.ApplyAppAudioRule?.Invoke(new RoutineAppAudioRuleRequest(
                    rule.AppPath,
                    rule.VolumePercent,
                    rule.MuteAction,
                    options.CaptureAudioRestoration,
                    opId,
                    activityLogger,
                    preCapturedSnapshots,
                    preCapturedSnapshotSet,
                    rule.Duck,
                    rule.FadeMilliseconds,
                    ramps,
                    // Different app paths can resolve to overlapping process trees. As during
                    // live catch-up, only the first matching rule may write a given session.
                    appliedSessionKeys,
                    rule.ReturnFadeMilliseconds, rule.LowerOnly))
                    ?? new(false, FailureDetail: "Per-app audio control is unavailable.");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                activityLogger?.Warning("RoutineExecutionService", $"routine-app-audio-rule-apply-failed | opId={opId}", nameof(ApplyAppAudioRules), ex);
                applied = new(false, FailureDetail: "Failed to apply per-app playback volume or mute.");
            }

            if (applied.Change != null) changes.Add(applied.Change);
            if (applied.Applied) anyApplied = true;
            if (applied.Changed) anyChanged = true;
            if (applied.AppliedSessionKeys is { Count: > 0 } keys)
            {
                appliedSessionKeys ??= [with(StringComparer.OrdinalIgnoreCase)];
                appliedSessionKeys.UnionWith(keys);
            }
            if (!applied.Success)
            {
                anySucceeded = false;
                failureDetail = CombineFailureDetails(failureDetail, applied.FailureDetail ?? "Failed to apply per-app playback volume or mute.");
            }
        }

        if (!ramps.Play(cancellationToken))
        {
            anySucceeded = false;
            failureDetail ??= "Per-app volume fade failed.";
        }
        return new RoutineAppAudioApplicationResult(anySucceeded, Applied: anyApplied, Changed: anyChanged, FailureDetail: failureDetail, AppliedSessionKeys: appliedSessionKeys);
    }

    private async Task<DeviceSwitchResult> ExecuteDeviceAsync(
        AudioRoutine routine, bool playback, RoutineExecutionOptions options, int? processId, bool communications, CancellationToken cancellationToken)
    {
        string flow = (communications ? "communications-" : string.Empty) + (playback ? "output" : "input");
        string opId = $"routine-{flow}:{Guid.NewGuid():N}";
        BluetoothReconnectAttemptResult reconnect = default;
        bool reconnectReady = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            RoutineDeviceReference? communication = communications ? (playback ? routine.CommunicationsOutput : routine.CommunicationsInput) : null;
            CycleDevice target = new()
            {
                Id = communication?.Id ?? (playback ? routine.OutputDeviceId : routine.InputDeviceId),
                Name = communication?.Name ?? (playback ? routine.OutputDeviceName : routine.InputDeviceName),
                StableId = communication != null ? communication.StableId : (playback ? routine.OutputDeviceStableId : routine.InputDeviceStableId),
            };
            IReadOnlyList<CycleDevice> active = operations.GetActiveDevices(playback);
            target = ResolveTarget(active);
            if (active is AudioDeviceInventory { IsComplete: false } && !active.Any(device => string.Equals(device.Id, target.Id, StringComparison.OrdinalIgnoreCase)))
                return new(false, null, FailureDetail: "The target device could not be checked because discovery was incomplete.");
            bool perApp = !communications && routine.RouteToApplication;
            string Context() => $"routineId={LogPrivacy.Id(routine.Id)} routineName={LogPrivacy.Label(routine.Name)} flow={flow} opId={opId} applicationProcessId={(processId is > 0 ? LogPrivacy.Id(processId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)) : "none")} perAppRouting={perApp} targetDeviceId={LogPrivacy.Id(target.Id)} targetDevice={LogPrivacy.Device(target.Name)}";
            if (!string.IsNullOrWhiteSpace(target.Id) && operations.FindActiveDevice(playback, target) == null)
            {
                string reconnectOpId = $"routine-{flow}-reconnect:{Guid.NewGuid():N}";
                logger.Debug("RoutineExecutionService", () => $"routine-target-reconnect-started | {Context()} reconnectOpId={reconnectOpId}");
                reconnect = await operations.ReconnectAsync(playback, target, active, reconnectOpId, cancellationToken);
                logger.Debug("RoutineExecutionService", () => $"routine-target-reconnect-completed | {Context()} reconnectOpId={reconnectOpId} attempted={reconnect.Attempted} requestAccepted={reconnect.RequestAccepted} connected={reconnect.Connected} attempts={reconnect.Attempts} cooldownSkips={reconnect.CooldownSkips}");
                if (reconnect.Attempted)
                {
                    await operations.WaitForReconnectAsync(playback, target, reconnect, reconnectOpId, cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    active = operations.GetActiveDevices(playback);
                    target = ResolveTarget(active);
                    if (active is AudioDeviceInventory { IsComplete: false } && !active.Any(device => string.Equals(device.Id, target.Id, StringComparison.OrdinalIgnoreCase)))
                        return new(false, null, FailureDetail: "The target device could not be checked because discovery was incomplete.", ReconnectAttempted: true);
                    reconnectReady = active.Any(device => string.Equals(device.Id, target.Id, StringComparison.OrdinalIgnoreCase));
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            logger.Debug("RoutineExecutionService", () => $"routine-{flow}-switch-started | {Context()}");
            DeviceSwitchResult result;
            if (perApp)
            {
                ProcessAudioDeviceSwitchResult routed = await operations.SwitchApplicationAsync(
                    new RoutineApplicationSwitchRequest(playback, target, (uint)processId!.Value, opId, DetectChange: routine.PlaySoundAfterApplying));
                bool applied = routed.Result == ProcessAudioRoutingResult.Applied;
                bool deferred = routed.Result == ProcessAudioRoutingResult.DeferredNoAudio;
                result = new(applied || (options.AllowDeferredRouting && deferred && routed.Success), routed.DeviceName,
                    options.AllowDeferredRouting && deferred, applied,
                    applied ? null : deferred ? $"Per-app {flow} routing is pending until the application produces audio." : $"Failed to apply per-app {flow} routing.",
                    Changed: routed.Changed);
            }
            else
            {
                HashSet<string>? excludedProcesses = playback && !communications ? BuildExcludedPostSwitchProcessIdentities(routine) : null;
                var request = new RoutineDeviceSwitchRequest(playback, target, communications ? options with { PreserveAudioLevels = false } : options,
                    playback && !communications && !routine.OutputVolumePercent.HasValue, !playback && !communications && !routine.InputVolumePercent.HasValue, opId, communications,
                    ExcludedProcessIdentities: excludedProcesses,
                    AwaitPostSwitchCompletion: excludedProcesses != null,
                    CancellationToken: cancellationToken);
                RoutineRoleSwitchResult switched = await operations.SwitchRolesAsync(request);
                result = new(switched.Success, switched.DeviceName, FailureDetail: switched.Success ? null : $"Failed to switch the default {flow} device.",
                    Change: switched.Change, Changed: switched.Changed);
            }
            logger.Debug("RoutineExecutionService", () => $"routine-{flow}-switch-completed | {Context()} success={result.Success} applied={result.AppRouteApplied} awaitingAudio={result.AwaitingAppCompletion} deviceName={LogPrivacy.Device(result.DeviceName)}");
            return result with
            {
                ReconnectAttempted = reconnect.Attempted,
                ReconnectSucceeded = reconnectReady,
                TargetUnavailable = (!string.IsNullOrWhiteSpace(target.Id) || !string.IsNullOrEmpty(target.StableId)) && ResolveConfiguredMatch(active) == null,
                TargetDeviceId = target.Id,
            };

            CycleDevice? ResolveConfiguredMatch(IReadOnlyList<CycleDevice> devices) =>
                string.IsNullOrWhiteSpace(target.Id) && !string.IsNullOrEmpty(target.StableId)
                    ? new RoutineDeviceReference { Id = target.Id, Name = target.Name, StableId = target.StableId, Playback = playback }.Resolve(devices).Device
                    : PersistedAudioDeviceResolver.TryResolveMatch(target, devices);

            CycleDevice ResolveTarget(IReadOnlyList<CycleDevice> devices)
            {
                CycleDevice? matched = ResolveConfiguredMatch(devices);
                matched ??= target;
                var resolved = new CycleDevice { Id = matched.Id, Name = matched.Name, StableId = matched.StableId ?? target.StableId };
                if (communications) return resolved;
                if (playback)
                {
                    routine.OutputDeviceId = resolved.Id;
                    routine.OutputDeviceName = resolved.Name;
                }
                else
                {
                    routine.InputDeviceId = resolved.Id;
                    routine.InputDeviceName = resolved.Name;
                }
                return resolved;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.Error("RoutineExecutionService", $"routine-{flow}-switch-failed | opId={opId}", nameof(ExecuteDeviceAsync), ex);
            return new(false, null, FailureDetail: $"{char.ToUpperInvariant(flow[0])}{flow[1..]} switch threw {ex.GetType().Name}.",
                ReconnectAttempted: reconnect.Attempted, ReconnectSucceeded: reconnectReady);
        }
    }

    internal (string Code, string Reason)? CheckConditions(RoutineConditions conditions, CancellationToken cancellationToken)
    {
        try { return RoutineConditionEvaluator.Evaluate(conditions, operations, cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.Warning("RoutineExecutionService", "routine-condition-check-failed", nameof(CheckConditions), ex);
            return ("routine-condition-unavailable", "A required condition could not be checked.");
        }
    }

    private RoutineVolumeApplicationResult ApplyVolume(
        bool playback, string? deviceId, decimal percent, bool captureRestore, List<IRoutineAudioChange> changes, CancellationToken cancellationToken, bool lowerOnly = false)
    {
        string flow = playback ? "output" : "input";
        string opId = $"routine-volume-{flow}:{Guid.NewGuid():N}";
        try
        {
            string? targetId = string.IsNullOrWhiteSpace(deviceId) ? null : deviceId;
            RoutineVolumeApplicationResult result = operations.ApplyVolume(new RoutineVolumeRequest(playback, targetId, percent, captureRestore, opId, lowerOnly));
            if (result.Change != null) changes.Add(result.Change);
            if (!result.Success)
                logger.Warning("RoutineExecutionService", () => $"routine-volume-apply-failed | flow={flow} targetId={LogPrivacy.Id(deviceId)} opId={opId}");
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.Warning("RoutineExecutionService", $"routine-volume-apply-failed | flow={flow} opId={opId}", nameof(ApplyVolume), ex);
            return default;
        }
    }

    private static HashSet<string>? BuildExcludedPostSwitchProcessIdentities(AudioRoutine routine)
    {
        HashSet<string>? excluded = null;
        foreach (RoutineAppAudioRule rule in routine.EnumerateValidAppAudioRules())
        {
            if (rule.VolumePercent.HasValue || rule.Output != null)
            {
                AddNormalizedProcessIdentity(rule.AppPath, ref excluded);
            }
        }

        if (routine.HasAppVolumeTarget && !string.IsNullOrWhiteSpace(routine.TargetAppPath))
        {
            AddNormalizedProcessIdentity(routine.TargetAppPath, ref excluded);
        }

        return excluded;
    }

    private static void AddNormalizedProcessIdentity(string? appPath, ref HashSet<string>? set)
    {
        if (string.IsNullOrWhiteSpace(appPath))
        {
            return;
        }

        string fileName = Path.GetFileName(appPath.Trim());
        string normalized = VolumeCacheStore.NormalizeProcessIdentity(fileName);
        if (normalized.Length == 0)
        {
            return;
        }

        set ??= [with(StringComparer.OrdinalIgnoreCase)];
        set.Add(normalized);
    }

    private static string? CombineFailureDetails(string? first, string? second)
    {
        if (string.IsNullOrWhiteSpace(first)) return second;
        if (string.IsNullOrWhiteSpace(second)) return first;
        return string.Equals(first, second, StringComparison.OrdinalIgnoreCase) ? first : $"{first} {second}";
    }
}
