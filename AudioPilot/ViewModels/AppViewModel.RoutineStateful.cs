using System.IO;
using AudioPilot.Constants;
using AudioPilot.Coordinators;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using NAudio.CoreAudioApi;
using static AudioPilot.Services.Routines.RoutineApplicationRouting;
using RoutineAppStartProcessSnapshot = AudioPilot.Platform.RoutineProcessSnapshot;

namespace AudioPilot.ViewModels
{
    public partial class AppViewModel
    {
        internal string[] ActiveWatchRoutines(out string[] ducking)
        {
            // Take one session snapshot. A routine can own several stateful triggers.
            var sessions = _routineRuntime.Lifetime.Sessions;
            ducking = [];
            if (sessions.Count == 0) return [];
            if (sessions.Count == 1)
            {
                var session = sessions[0];
                if (session.ActiveTrigger?.Speech != null) return [];
                string[] ids = [session.RoutineId];
                if (session.RestoreSnapshot?.AudioRestoration?.HasTemporaryDuck == true) ducking = ids;
                return ids;
            }

            HashSet<string> active = [with(StringComparer.OrdinalIgnoreCase)];
            HashSet<string>? reduced = null;
            foreach (var session in sessions)
            {
                if (session.ActiveTrigger?.Speech != null) continue;
                active.Add(session.RoutineId);
                if (session.RestoreSnapshot?.AudioRestoration?.HasTemporaryDuck == true)
                    (reduced ??= [with(StringComparer.OrdinalIgnoreCase)]).Add(session.RoutineId);
            }
            if (reduced != null) ducking = [.. active.Where(reduced.Contains).Order(StringComparer.OrdinalIgnoreCase)];
            return [.. active.Order(StringComparer.OrdinalIgnoreCase)];
        }

        private static readonly HashSet<string> SteamProcessNames =
        [
            with(StringComparer.OrdinalIgnoreCase),
            "steam",
            "steamwebhelper",
            "steamui",
        ];
        private const string SteamBigPictureTitleTokenBig = "big";
        private const string SteamBigPictureTitleTokenPicture = "picture";
        private const string SteamBigPictureWindowClassSdl = "SDL_app";
        private const string SteamBigPictureWindowClassCui = "CUIEngineWin32";
        private const string SteamProcessNameRoot = "steam";

        private readonly HashSet<nint> _activeSteamBigPictureWindows = [];
        private bool _steamBigPictureMonitorRunning;
        private bool _steamBigPictureMonitorStartPending;
        private bool _steamBigPictureUsingFallbackRevalidation;
        private bool _steamBigPictureDetected;

        private RoutineAudioRestoreSnapshot? CaptureRoutineRestoreSnapshotIfNeeded(AudioRoutine routine)
        {
            return AppRoutineRestoreSnapshotCoordinator.CaptureSnapshot(
                routine,
                GetDefaultPlaybackDeviceInfo,
                GetDefaultRecordingDeviceInfo,
                _logger);
        }

        private void RegisterRoutineStatefulSession(AudioRoutine routine, int? rootProcessId, RoutineAudioRestoreSnapshot? restoreSnapshot, RoutineAppStartProcessSnapshot? processIdentity = null, RoutineAppOutputLease? routingLease = null, IReadOnlyCollection<string>? appliedAppAudioRuleSessionKeys = null, IReadOnlyList<RoutineLaunchRoute>? launchRoutes = null, CancellationToken cancellationToken = default)
        {
            if (routine == null || !routine.IsStatefulTrigger)
            {
                return;
            }

            RoutineStatefulSession session = _routineRuntime.Lifetime.Register(routine, rootProcessId, restoreSnapshot, processIdentity, routingLease, appliedAppAudioRuleSessionKeys, launchRoutes, cancellationToken);

            if (routine.Speech == null)
                _logger.Info("AppViewModel",
                    () => $"routine-stateful-session-registered | {BuildRoutineStatefulSessionLogContext(session, shouldRestore: null)}");

            UpdateRoutineAppStartMonitorState();
            UpdateSteamBigPictureMonitorState();
            if (launchRoutes != null)
            {
                // Cover starts between execution's process snapshot and the monitor baseline.
                long generation = _routineRuntime.AutomationGeneration;
                _routineRuntime.QueueWork(token => ApplyLaunchRoutesAsync(null, session.ActivationSequence, generation, token),
                    nameof(RegisterRoutineStatefulSession));
            }
            if (session.AppAudioRules.Count > 0)
            {
                QueueRoutineAppOutputLeaseRefresh(AudioMixerMode.Output);
            }
        }

        private async Task DeactivateEndedAppStartSessionsAsync(
            IReadOnlyList<RoutineAppStartProcessSnapshot> processSnapshots,
            CancellationToken cancellationToken)
        {
            foreach (RoutineLifetimeService.Deactivation deactivation in _routineRuntime.Lifetime.CaptureEnded(processSnapshots))
            {
                cancellationToken.ThrowIfCancellationRequested();
                await DeactivateRoutineStatefulSessionAsync(deactivation);
            }
        }

        private async Task DeactivateSteamBigPictureSessionsAsync()
        {
            _routineRuntime.Lifetime.CancelTrigger(RoutineTriggerKind.SteamBigPicture);
            foreach (RoutineLifetimeService.Deactivation deactivation in _routineRuntime.Lifetime.CaptureDeactivations(
                static session => session.TriggerKind == RoutineTriggerKind.SteamBigPicture))
                await DeactivateRoutineStatefulSessionAsync(deactivation);
        }

        private async Task DeactivateAllRoutineStatefulSessionsForCleanupAsync()
        {
            _routineRuntime.BeginShutdown();
            if (_audio != null)
                await ExecuteCleanupTaskAsync(_audio.StopMixBalanceAsync, "restore-mix-balance", "routine-shutdown");
            await _routineRuntime.DrainWorkAsync();
            await _routineRuntime.Lifetime.DrainAsync();
            foreach (RoutineLifetimeService.Deactivation deactivation in _routineRuntime.Lifetime.CaptureDeactivations(static _ => true))
                await DeactivateRoutineStatefulSessionAsync(deactivation);
        }

        private async Task DeactivateRoutineStatefulSessionAsync(string sessionKey, long? restoreActivationSequence = null)
        {
            foreach (RoutineLifetimeService.Deactivation deactivation in _routineRuntime.Lifetime.CaptureDeactivations(
                session => string.Equals(session.SessionKey, sessionKey, StringComparison.OrdinalIgnoreCase)))
                await DeactivateRoutineStatefulSessionAsync(restoreActivationSequence.HasValue
                    ? deactivation with { LatestSequence = restoreActivationSequence.Value } : deactivation);
        }

        private Task DeactivateRoutineStatefulSessionAsync(RoutineLifetimeService.Deactivation deactivation)
        {
            return _routineRuntime.Lifetime.DeactivateAsync(deactivation, async (session, shouldRestoreSystem, shouldRestoreOwned) =>
            {
                var report = shouldRestoreOwned ? session.RestoreSnapshot?.AudioRestoration?.Report ?? new RoutineRestoreReport() : null;
                try
                {
                    try
                    {
                        await ReleaseRoutineApplicationRoutingAsync(session, shouldRestoreOwned, report);
                    }
                    catch (Exception ex)
                    {
                        if (report != null) report.Failed++;
                        _logger.Error("AppViewModel", "routine-routing-restore-failed", nameof(DeactivateRoutineStatefulSessionAsync), ex);
                    }
                    await AppViewModelRoutineStatefulDeactivationHelper.ApplyAsync(
                        session, shouldRestoreSystem, _logger, current => RestoreRoutineAudioSnapshotAsync(current, report!),
                        UpdateRoutineAppStartMonitorState, UpdateSteamBigPictureMonitorState);
                    if (session.ActiveTrigger?.Speech == null && shouldRestoreOwned && !shouldRestoreSystem)
                    {
                        ShowOwnedRoleRestoreOverlayIfNeeded(session);
                    }
                }
                finally
                {
                    CompletePendingAppAudioWaitIfNeeded(session);
                    RecordRoutineRelease(session, shouldRestoreSystem, report);
                }
            });
        }

        private async Task ReleaseRoutineApplicationRoutingAsync(RoutineStatefulSession session, bool shouldRestore, RoutineRestoreReport? report)
        {
            foreach (var (Lease, ResetOutput, ResetInput, RestoreAppAudio) in _routineRuntime.Lifetime.ReleaseSessionRouting(session, shouldRestore))
            {
                CompletePendingAppAudioWaitForRemovedLease(Lease);
                _routineRuntime.UpdateRoutingSessionMonitoring();
                if (RestoreAppAudio)
                {
                    try
                    {
                        await Task.Run(() => RoutineAppSessionAudioService.RestoreSnapshots(_audio, _logger, Lease.RestorableAppAudioSnapshots, $"routine-app-audio-deactivate:{session.RoutineId}", report));
                    }
                    catch (Exception ex)
                    {
                        if (report != null) report.Failed++;
                        _logger.Warning("AppViewModel", $"routine-app-audio-restore-failed | routineId={LogPrivacy.Id(session.RoutineId)} processId={FormatRoutineLogProcessId(Lease.RootProcessId)}", nameof(ReleaseRoutineApplicationRoutingAsync), ex);
                    }
                }
                if (!ResetOutput && !ResetInput) continue;
                try
                {
                    bool? reset = await Task.Run(() => ResetOwnedRoutineRouting(Lease, ResetOutput, ResetInput, $"routine-routing-deactivate:{session.RoutineId}"));
                    if (reset == false && report != null) report.Failed++;
                    if (reset == false) _logger.Warning("AppViewModel", () => $"routine-routing-restore-failed | routineId={LogPrivacy.Id(session.RoutineId)} processId={FormatRoutineLogProcessId(Lease.RootProcessId)}");
                }
                catch (Exception ex)
                {
                    if (report != null) report.Failed++;
                    _logger.Error("AppViewModel", $"routine-routing-restore-failed | routineId={LogPrivacy.Id(session.RoutineId)} processId={FormatRoutineLogProcessId(Lease.RootProcessId)}", nameof(ReleaseRoutineApplicationRoutingAsync), ex);
                }
                finally { _routineRuntime.Lifetime.CompleteRoutingRestoration(Lease); }
            }
        }

        private bool? ResetOwnedRoutineRouting(RoutineAppOutputLease lease, bool output, bool input, string operationId)
        {
            if (lease.ProcessIdentity is not { IdentityUnavailable: false } expected) return null;
            (HashSet<uint> outputPids, HashSet<uint> inputPids) = _routineRuntime.Lifetime.GetOwnedRoutingResetProcessIds(lease, output, input);
            if (outputPids.Count == 0 && inputPids.Count == 0) return true;

            var root = _routineRuntime.ProcessSnapshots.TryCapture(lease.RootProcessId);
            if (root is not { IdentityUnavailable: false } current || !RoutineLifetimeService.IsSameProcess(expected, current))
                root = null;
            HashSet<uint> allPids = [.. outputPids];
            allPids.UnionWith(inputPids);

            bool anyReset = false;
            bool allSucceeded = true;
            foreach (uint pid in allPids.OrderBy(static id => id))
            {
                if (pid == 0 || pid > int.MaxValue) continue;
                bool eligible;
                if (pid == (uint)lease.RootProcessId)
                {
                    eligible = root.HasValue;
                }
                else
                {
                    eligible = _routineRuntime.ProcessSnapshots.TryCapture((int)pid) is { IdentityUnavailable: false } child
                        && ((root is { } verified && IsDescendantProcess(child, verified, _routineRuntime.ProcessSnapshots))
                            || IsRoutineAppDirectMatch(lease.TriggerAppPath, child));
                }

                if (!eligible) continue;
                bool resetOut = outputPids.Contains(pid);
                bool resetIn = inputPids.Contains(pid);
                if (!resetOut && !resetIn) continue;

                anyReset = true;
                bool succeeded = ResetRoutineRoutingForTests?.Invoke(pid, resetOut, resetIn)
                    ?? _audio.TryResetApplicationDeviceRouting(pid, resetOut ? lease.AppliedDevice(pid, true) : null,
                        resetIn ? lease.AppliedDevice(pid, false) : null, operationId);
                allSucceeded &= succeeded;
            }

            return anyReset ? allSucceeded : null;
        }

        private Task DeactivateRoutineFromApplicationTrigger(
            AudioRoutine routine,
            int processId,
            Func<string, Task>? deactivateSessionAsync = null)
        {
            RoutineLifetimeService.ActivationEnd ending = _routineRuntime.Lifetime.CancelActivation(routine, processId);
            string leaseKey = CreateRoutineAppOutputLeaseKey(routine.Id, processId);
            RoutineAppOutputLease? expectedLease = ending.Lease;
            return _dispatcher.InvokeAsync((Func<Task>)(async () =>
            {
                if (_isCleaningUp || processId < 0 ||
                    (processId == 0 && routine.TriggerKind is not (RoutineTriggerKind.DeviceActivity or RoutineTriggerKind.ObsStudio or RoutineTriggerKind.Scheduled)
                        && routine.Speech == null && routine.ApplicationTriggerMode != ApplicationTriggerMode.WebsiteActive))
                {
                    return;
                }

                bool hasOwnedRouting = ending.Sessions.Any(static item => item.Session.RoutingLease != null);
                bool willRestore = !hasOwnedRouting && routine.RouteToApplication && routine.RestorePreviousAudioOnDeactivate &&
                    string.Equals(routine.TargetAppPath, routine.TriggerAppPath, StringComparison.OrdinalIgnoreCase);
                RoutineAppOutputLease? removedLease = !hasOwnedRouting && expectedLease is { IsManual: false, AutomaticActivationSequence: null }
                    ? _routineRuntime.Lifetime.RemoveLease(leaseKey, expectedLease.Generation, retainForRestore: willRestore)
                    : null;

                if (willRestore && removedLease != null)
                {
                    if (!removedLease.AppAudioManuallyOverridden && removedLease.RestorableAppAudioSnapshots.Count > 0)
                    {
                        try
                        {
                            await Task.Run(() => RoutineAppSessionAudioService.RestoreSnapshots(_audio, _logger, removedLease.RestorableAppAudioSnapshots,
                                $"routine-focus-app-audio-deactivate:{routine.Id}:{processId}"));
                        }
                        catch (Exception ex)
                        {
                            _logger.Warning("AppViewModel", $"routine-app-audio-restore-failed | routineId={LogPrivacy.Id(routine.Id)} processId={FormatRoutineLogProcessId(processId)}", nameof(DeactivateRoutineFromApplicationTrigger), ex);
                        }
                    }

                    try
                    {
                        await _routineRuntime.Lifetime.ApplyRoutingAsync(() =>
                        {
                            lock (_routineRuntime.Sync)
                                return _routineRuntime.Lifetime.FindLease(leaseKey) == null;
                        }, () => Task.Run(() => ResetOwnedRoutineRouting(removedLease, output: true, input: true,
                            $"routine-focus-deactivate:{RoutineTriggerPathHelper.GetTriggerDisplayName(routine.TriggerAppPath)}:{processId}") == true));
                    }
                    finally { _routineRuntime.Lifetime.CompleteRoutingRestoration(removedLease); }
                }

                if (removedLease != null)
                {
                    CompletePendingAppAudioWaitForRemovedLease(removedLease);
                    _routineRuntime.UpdateRoutingSessionMonitoring();
                    UpdateRoutineAppStartMonitorState();
                }

                string sessionKey = CreateRoutineStatefulSessionKey(routine, processId);
                if (deactivateSessionAsync != null)
                    await deactivateSessionAsync(sessionKey);
                else
                    foreach (RoutineLifetimeService.Deactivation deactivation in ending.Sessions)
                        await DeactivateRoutineStatefulSessionAsync(deactivation);
            })).Task.Unwrap();
        }

        private void CompletePendingAppAudioWaitIfNeeded(RoutineStatefulSession? session)
        {
            if (session == null || session.ActiveTrigger?.Speech != null || session.TriggerKind != RoutineTriggerKind.Application)
            {
                return;
            }

            FinishRoutineAudioWait(session.RoutineId, session.RoutineName, AudioWaitOutcome.Ended);
        }

        private async Task RestoreRoutineAudioSnapshotAsync(RoutineStatefulSession session, RoutineRestoreReport report)
        {
            RoutineRestoreResult result;
            if (!session.RestoreSnapshot.HasValue)
            {
                result = await AppViewModelRoutineRestoreHelper.RestoreAsync(
                    session,
                    default,
                    _logger);
                if (session.ActiveTrigger?.Speech == null) ShowRoutineRestoreOverlay(result);
                return;
            }

            result = await AppViewModelRoutineRestoreHelper.RestoreAsync(
                session,
                new AppViewModelRoutineRestoreDependencies(
                    _audio.TryGetActivePlaybackCycleEntry,
                    GetDefaultPlaybackDeviceId,
                    async (currentDeviceId, targetDeviceId, opId) =>
                    {
                        await _audio.SwitchAudioDeviceAsync(
                            targetDeviceId,
                            _muteInputBackingField,
                            _muteOutputBackingField,
                            _deafenBackingField,
                            _preserveAudioLevelsBackingField,
                            opId: opId, preserveEndpointMute: true);
                    },
                    _audio.TryGetActiveRecordingCycleEntry,
                    async (targetDeviceId, targetDeviceName, opId) =>
                    {
                        await _audio.SwitchInputDeviceToAsync(
                            targetDeviceId,
                            targetDeviceName,
                            preserveAudioLevels: _preserveAudioLevelsBackingField,
                            showOverlay: null,
                            opId: opId, preserveEndpointMute: true);
                    },
                    RestoreDefaultPlaybackVolumeAsync,
                    RestoreDefaultRecordingVolumeAsync),
                _logger);
            if (result.Failed) report.Failed++;
            report.Unavailable += result.Unavailable;
            result = MergeOwnedRoleRestoreResult(session, result);
            if (session.ActiveTrigger?.Speech == null) ShowRoutineRestoreOverlay(result);
        }

        private void ShowOwnedRoleRestoreOverlayIfNeeded(RoutineStatefulSession session)
        {
            RoutineRestoreResult result = MergeOwnedRoleRestoreResult(session, default);
            ShowRoutineRestoreOverlay(result);
        }

        private RoutineRestoreResult MergeOwnedRoleRestoreResult(RoutineStatefulSession session, RoutineRestoreResult result)
        {
            if (session.RestoreSnapshot is not { AudioRestoration: { } audioRestoration } snapshot)
            {
                return result;
            }

            var (restoredOutputId, restoredInputId) = audioRestoration.RestoredRoleDeviceIds;
            string? restoredOutputName = result.RestoredOutputDeviceName;
            if (string.IsNullOrWhiteSpace(restoredOutputName) && !string.IsNullOrWhiteSpace(restoredOutputId))
            {
                restoredOutputName = _audio.TryGetActivePlaybackCycleEntry(restoredOutputId, snapshot.PreviousOutputDeviceName)?.Name
                    ?? (string.IsNullOrWhiteSpace(snapshot.PreviousOutputDeviceName) ? null : snapshot.PreviousOutputDeviceName);
            }

            string? restoredInputName = result.RestoredInputDeviceName;
            if (string.IsNullOrWhiteSpace(restoredInputName) && !string.IsNullOrWhiteSpace(restoredInputId))
            {
                restoredInputName = _audio.TryGetActiveRecordingCycleEntry(restoredInputId, snapshot.PreviousInputDeviceName)?.Name
                    ?? (string.IsNullOrWhiteSpace(snapshot.PreviousInputDeviceName) ? null : snapshot.PreviousInputDeviceName);
            }

            return new RoutineRestoreResult(restoredOutputName, restoredInputName);
        }

        private void ShowRoutineRestoreOverlay(RoutineRestoreResult result)
        {
            if (_isCleaningUp ||
                IsRuntimeShutdownRequested ||
                !result.HasRestoredDevice ||
                !AppViewModelRoutineOverlayHelper.TryBuildRoutineRestoreOverlayPlan(
                    result.RestoredOutputDeviceName,
                    result.RestoredInputDeviceName,
                    out AppViewModelRoutineOverlayHelper.RoutineSuccessOverlayPlan plan))
            {
                return;
            }

            ShowRoutineSuccessOverlay(plan);
        }

        private string? GetDefaultPlaybackDeviceId()
        {
            using var device = _audio.TryGetDefaultPlaybackDevice();
            return device?.ID;
        }

        private RoutineRestoreDeviceInfo GetDefaultPlaybackDeviceInfo()
        {
            return GetDefaultEndpointRestoreDeviceInfo(() => _audio.TryGetDefaultPlaybackDevice(), "routine-restore-snapshot:playback");
        }

        private RoutineRestoreDeviceInfo GetDefaultRecordingDeviceInfo()
        {
            return GetDefaultEndpointRestoreDeviceInfo(_audio.GetDefaultRecordingDevice, "routine-restore-snapshot:recording");
        }

        private RoutineRestoreDeviceInfo GetDefaultEndpointRestoreDeviceInfo(Func<MMDevice?> getDefaultDevice, string reason)
        {
            using MMDevice? device = getDefaultDevice();
            if (device == null)
            {
                return new RoutineRestoreDeviceInfo(string.Empty, string.Empty);
            }

            float? volumePercent = null;
            bool? isMuted = null;
            if (EndpointVolumeOperations.TryGetEndpointVolumeState(_logger, device, reason, out float currentPercent, out bool muted))
            {
                volumePercent = currentPercent;
                isMuted = muted;
            }
            else
            {
                _logger.Warning("AppViewModel", () => $"routine-restore-snapshot-read-skipped | reason={NormalizeRoutineLogValue(reason)} deviceId={FormatRoutineLogIdentifier(device.ID)} device={FormatRoutineLogLabel(device.FriendlyName)} endpointState=unavailable");
            }

            return new RoutineRestoreDeviceInfo(
                device.ID ?? string.Empty,
                device.FriendlyName ?? string.Empty,
                volumePercent,
                isMuted);
        }

        private Task RestoreDefaultPlaybackVolumeAsync(float targetPercent, bool? muted, string opId)
        {
            ApplyDefaultEndpointVolume(() => _audio.TryGetDefaultPlaybackDevice(), targetPercent, muted, opId, "playback");
            return Task.CompletedTask;
        }

        private Task RestoreDefaultRecordingVolumeAsync(float targetPercent, bool? muted, string opId)
        {
            ApplyDefaultEndpointVolume(_audio.GetDefaultRecordingDevice, targetPercent, muted, opId, "recording");
            return Task.CompletedTask;
        }

        private void ApplyDefaultEndpointVolume(Func<MMDevice?> getDefaultDevice, float targetPercent, bool? muted, string opId, string flow)
        {
            try
            {
                using MMDevice? device = getDefaultDevice();
                if (device == null)
                {
                    _logger.Warning("AppViewModel", () => $"routine-stateful-restore-volume-skipped | flow={flow} opId={NormalizeRoutineLogValue(opId)} reason=no-default-device");
                    return;
                }

                decimal? cap = flow == "playback" ? _audio.GetOutputVolumeCap(device) : null;
                int? balance = flow == "playback" ? _audio.GetOutputStereoBalance(device) : null;
                if (!EndpointVolumeOperations.TryApplyEndpointVolume(_logger, device, targetPercent, opId, muteAtZero: false, unmuteAboveZero: false, out _, maxVolumePercent: cap, stereoBalancePercent: balance))
                {
                    _logger.Warning("AppViewModel", () => $"routine-stateful-restore-volume-skipped | flow={flow} opId={NormalizeRoutineLogValue(opId)} reason=apply-failed");
                    return;
                }

                if (muted.HasValue && GetRoutineMuteBlockReason(flow == "playback", muted.Value) == null && AudioDeviceHelper.TryGetEndpointVolume(_logger, device, out var endpointVolume, opId))
                {
                    endpointVolume.Mute = muted.Value;
                }
            }
            catch (Exception ex)
            {
                _logger.Warning("AppViewModel", $"routine-stateful-restore-volume-failed | flow={flow}", nameof(ApplyDefaultEndpointVolume), ex);
            }
        }

        internal bool BeginRoutineDeviceRecovery() => _routineRuntime.Availability.BeginWake();
        internal bool HasDeviceInventoryFilters => _routineRuntime.Availability.HasInventoryFilters;

        internal async Task ExecuteDeviceChangeTriggeredRoutinesAsync(CancellationToken cancellationToken)
        {
            long generation = _routineRuntime.AutomationGeneration;
            if (_isCleaningUp)
            {
                return;
            }

            IReadOnlyList<AudioRoutine> configured = GetPersistedRoutineSnapshot();
            var observation = _routineRuntime.Availability.ObserveChangesAsync(configured, GetRoutineAvailabilityDevices, cancellationToken);
            bool deferred = !observation.IsCompletedSuccessfully;
            var matches = await observation;
            // Filtered matches carry their own configuration check. Don't replay a broad
            // notification against a routine that was edited during the wake delay.
            List<AudioRoutine> routines = deferred && !AreRoutineListsEquivalent(configured, GetPersistedRoutineSnapshot())
                ? [] : GetDeviceChangeTriggeredRoutinesForExecution(configured);
            routines.AddRange(matches);

            foreach (var group in routines.GroupBy(static routine => routine.Id, StringComparer.OrdinalIgnoreCase))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_routineRuntime.AutomaticPaused || generation != _routineRuntime.AutomationGeneration)
                {
                    foreach (AudioRoutine completed in group) _routineRuntime.Availability.Complete(completed);
                    continue;
                }
                AudioRoutine routine = group.First();
                string source = routine.TriggerKind == RoutineTriggerKind.DeviceAvailability || routine.RuntimeTrigger.DeviceChange != null
                    ? "device-availability" : "device-change";
                if (routine.TriggerDelaySeconds > 0)
                {
                    AudioRoutine[] groupRoutines = [.. group];
                    if (source == "device-availability" && !_routineRuntime.Availability.TryBeginDelayed(groupRoutines))
                    {
                        continue;
                    }

                    _routineRuntime.QueueWork(async delayedToken =>
                    {
                        try
                        {
                            await ExecuteRoutineOnDispatcherAsync(
                                routine,
                                showOverlay: true,
                                applicationProcessId: null,
                                executionSource: source,
                                delayedToken);
                        }
                        finally
                        {
                            foreach (AudioRoutine completed in groupRoutines) _routineRuntime.Availability.Complete(completed);
                        }
                    }, nameof(ExecuteDeviceChangeTriggeredRoutinesAsync), onDiscarded: () =>
                    {
                        foreach (AudioRoutine completed in groupRoutines) _routineRuntime.Availability.Complete(completed);
                    });
                    continue;
                }

                RoutineExecutionResult result = await ExecuteRoutineOnDispatcherAsync(
                    routine,
                    showOverlay: true,
                    applicationProcessId: null,
                    executionSource: source,
                    cancellationToken);
                if (!cancellationToken.IsCancellationRequested || !result.Skipped || result.HasPartialSuccess)
                {
                    foreach (AudioRoutine completed in group) _routineRuntime.Availability.Complete(completed);
                }
                cancellationToken.ThrowIfCancellationRequested();
            }
        }

        private IReadOnlyList<CycleDevice> GetRoutineAvailabilityDevices(bool playback) => RoutineExecutionOperationsForTests?.GetActiveDevices(playback)
            ?? _audio.ReadActiveDeviceInventory(playback);

        internal static List<AudioRoutine> GetDeviceChangeTriggeredRoutinesForExecution(IEnumerable<AudioRoutine> routines)
        {
            ArgumentNullException.ThrowIfNull(routines);

            return
            [
                .. routines.Where(static routine => routine.Enabled && routine.HasExecutionTarget)
                    .SelectMany(static routine => routine.ExpandAutomaticTriggers(static trigger =>
                        trigger.Kind == RoutineTriggerKind.DeviceChange && trigger.DeviceChange?.IsUnfiltered != false))
                    .DistinctBy(static routine => routine.Id, StringComparer.OrdinalIgnoreCase)
                    .OrderBy(static routine => routine.DisplayOrder)
                    .ThenBy(static routine => routine.Name, StringComparer.Ordinal)
            ];
        }

        private Task<RoutineExecutionResult> ExecuteRoutineOnDispatcherAsync(AudioRoutine routine, bool showOverlay, int? applicationProcessId, string executionSource, CancellationToken cancellationToken = default)
        {
            long generation = _routineRuntime.AutomationGeneration;
            bool CanExecute() => !_isCleaningUp && !cancellationToken.IsCancellationRequested && !_routineRuntime.AutomaticPaused
                && generation == _routineRuntime.AutomationGeneration
                && (executionSource != "application-exit" || _routineRuntime.ApplicationExits.IsCurrent(routine));
            if (_dispatcher.CheckAccess())
            {
                if (!CanExecute()) return Task.FromResult(BuildSkippedRoutineExecutionResult());
                return ExecuteRoutineForResolvedProcessAsync(routine, applicationProcessId ?? 0, showOverlay, executionSource, trackLifetime: false, cancellationToken: cancellationToken);
            }

            return InvokeOnDispatcherAsync(
                () => !CanExecute() ? Task.FromResult(BuildSkippedRoutineExecutionResult()) :
                    ExecuteRoutineForResolvedProcessAsync(routine, applicationProcessId ?? 0, showOverlay, executionSource, trackLifetime: false, cancellationToken: cancellationToken),
                BuildSkippedRoutineExecutionResult());
        }

        private readonly Lock _steamMonitorTransitionLock = new();

        private void UpdateSteamBigPictureMonitorState()
        {
            lock (_steamMonitorTransitionLock)
            {
                UpdateSteamBigPictureMonitorStateCore();
            }
        }

        private void UpdateSteamBigPictureMonitorStateCore()
        {
            bool startMonitor = false;
            bool stopMonitor = false;
            bool cancelSteamWork = false;
            SteamBigPictureMonitorDecision decision;

            lock (_routineRuntime.Sync)
            {
                decision = AppRoutineStatefulCoordinator.ResolveSteamBigPictureMonitorDecision(
                    _routineRuntime.MonitoringEnabled,
                    _isCleaningUp,
                    _routineRuntime.SteamRoutines.Count,
                    _routineRuntime.Lifetime.Sessions.Any(static session => session.TriggerKind == RoutineTriggerKind.SteamBigPicture),
                    _steamBigPictureMonitorRunning ||
                    _steamBigPictureMonitorStartPending ||
                    _steamBigPictureUsingFallbackRevalidation);

                if (!decision.ShouldMonitor)
                {
                    _steamBigPictureDetected = false;
                    _activeSteamBigPictureWindows.Clear();
                    stopMonitor = _steamBigPictureMonitorRunning;
                    cancelSteamWork = true;
                    _steamBigPictureMonitorRunning = false;
                    _steamBigPictureMonitorStartPending = false;
                    _steamBigPictureUsingFallbackRevalidation = false;
                }
                else if (decision.StartMonitor)
                {
                    _steamBigPictureMonitorStartPending = true;
                    startMonitor = true;
                }
            }

            if (stopMonitor)
            {
                _routineRuntime.SteamMonitor.Stop();
            }

            if (cancelSteamWork)
            {
                _routineRuntime.CancelWork(RoutineRuntimeWork.SteamSignal);
                _routineRuntime.CancelWork(RoutineRuntimeWork.SteamConfirmation);
                _routineRuntime.CancelWork(RoutineRuntimeWork.SteamMaintenance);
            }

            if (!startMonitor)
            {
                return;
            }

            SteamBigPictureSignalMonitorStartResult startResult = _routineRuntime.SteamMonitor.Start();
            bool keepMonitor;
            lock (_routineRuntime.Sync)
            {
                _steamBigPictureMonitorStartPending = false;
                keepMonitor = _routineRuntime.MonitoringEnabled &&
                    !_isCleaningUp &&
                    (_routineRuntime.SteamRoutines.Count > 0 ||
                        _routineRuntime.Lifetime.Sessions.Any(static session => session.TriggerKind == RoutineTriggerKind.SteamBigPicture));

                _steamBigPictureMonitorRunning = startResult.Success && keepMonitor;
                _steamBigPictureUsingFallbackRevalidation = !startResult.Success && keepMonitor;
            }

            if (!keepMonitor)
            {
                if (startResult.Success)
                {
                    _routineRuntime.SteamMonitor.Stop();
                }

                return;
            }

            if (startResult.Success)
            {
                _logger.Info("AppViewModel", () => $"steam-big-picture-monitor-active | watcher={_routineRuntime.SteamMonitor.GetType().Name}");
                QueueSteamBigPictureSignalEvaluation();
                return;
            }

            _logger.Warning("AppViewModel", () => $"steam-big-picture-monitor-fallback-active | reason={startResult.FailureReason ?? startResult.Status} mode=event-revalidation watcher={_routineRuntime.SteamMonitor.GetType().Name}");
            QueueSteamBigPictureSignalEvaluation();
            StartSteamBigPictureFallbackMaintenance();
        }

        private void StartSteamBigPictureFallbackMaintenance()
        {
            lock (_routineRuntime.Sync)
            {
                if (_isCleaningUp || !_steamBigPictureUsingFallbackRevalidation) return;
            }
            _routineRuntime.QueueDebounced(RoutineRuntimeWork.SteamMaintenance, 0, async cancellationToken =>
            {
                int elapsedSinceHookRetryMs = 0;
                while (true)
                {
                    await Task.Delay(AppConstants.Routines.SteamBigPictureFallbackRevalidationIntervalMs, cancellationToken);
                    QueueSteamBigPictureSignalEvaluation();
                    elapsedSinceHookRetryMs += AppConstants.Routines.SteamBigPictureFallbackRevalidationIntervalMs;
                    if (elapsedSinceHookRetryMs < AppConstants.Routines.SteamBigPictureHookRetryIntervalMs) continue;
                    elapsedSinceHookRetryMs = 0;
                    if (TryRecoverSteamBigPictureMonitorFromFallback()) return;
                }
            }, nameof(StartSteamBigPictureFallbackMaintenance), replace: false);
        }

        private bool TryRecoverSteamBigPictureMonitorFromFallback()
        {
            lock (_steamMonitorTransitionLock)
            {
                return TryRecoverSteamBigPictureMonitorFromFallbackCore();
            }
        }

        private bool TryRecoverSteamBigPictureMonitorFromFallbackCore()
        {
            lock (_routineRuntime.Sync)
            {
                if (_isCleaningUp || !_steamBigPictureUsingFallbackRevalidation)
                {
                    return true;
                }

                if (_steamBigPictureMonitorRunning || _steamBigPictureMonitorStartPending)
                {
                    return false;
                }

                _steamBigPictureMonitorStartPending = true;
            }

            SteamBigPictureSignalMonitorStartResult startResult = _routineRuntime.SteamMonitor.Start();
            bool recovered;
            bool stillNeedsMonitor;
            lock (_routineRuntime.Sync)
            {
                _steamBigPictureMonitorStartPending = false;
                stillNeedsMonitor = _routineRuntime.MonitoringEnabled &&
                    !_isCleaningUp &&
                    (_routineRuntime.SteamRoutines.Count > 0 ||
                        _routineRuntime.Lifetime.Sessions.Any(static session => session.TriggerKind == RoutineTriggerKind.SteamBigPicture));
                recovered = startResult.Success && stillNeedsMonitor;
                if (recovered)
                {
                    _steamBigPictureMonitorRunning = true;
                    _steamBigPictureUsingFallbackRevalidation = false;
                }
                else if (startResult.Success || !stillNeedsMonitor)
                {
                    _steamBigPictureMonitorRunning = false;
                    _steamBigPictureUsingFallbackRevalidation = false;
                }
            }

            if (!recovered)
            {
                if (startResult.Success)
                {
                    _routineRuntime.SteamMonitor.Stop();
                }

                _logger.Trace("AppViewModel", () => $"steam-big-picture-monitor-retry-failed | reason={startResult.FailureReason ?? startResult.Status}");
                return !stillNeedsMonitor;
            }

            _logger.Info("AppViewModel", () => $"steam-big-picture-monitor-recovered | watcher={_routineRuntime.SteamMonitor.GetType().Name}");
            QueueSteamBigPictureSignalEvaluation();
            return true;
        }

        private void OnSteamBigPictureMonitorSignaled(SteamBigPictureSignal signal)
        {
            if (_isCleaningUp)
            {
                return;
            }

            if (TryHandleSteamBigPictureSignalDirectly(signal))
            {
                return;
            }

            QueueSteamBigPictureSignalEvaluation();
        }

        private void RequestSteamBigPictureFallbackRevalidation()
        {
            if (_isCleaningUp)
            {
                return;
            }

            lock (_routineRuntime.Sync)
            {
                if (!_steamBigPictureUsingFallbackRevalidation)
                {
                    return;
                }
            }

            QueueSteamBigPictureSignalEvaluation();
        }

        private bool TryHandleSteamBigPictureSignalDirectly(SteamBigPictureSignal signal)
        {
            if (signal.Hwnd == nint.Zero)
            {
                return false;
            }

            SteamBigPictureStateChangeResult transition = default;
            bool handled;
            bool requiresSnapshotEvaluation = false;

            lock (_routineRuntime.Sync)
            {
                if (_steamBigPictureUsingFallbackRevalidation || !_steamBigPictureMonitorRunning)
                {
                    return false;
                }

                bool knownHandle = _activeSteamBigPictureWindows.Contains(signal.Hwnd);
                bool directMatch = TryMatchSteamBigPictureSignal(signal, out _);

                handled = true;
                switch (signal.Kind)
                {
                    case SteamBigPictureSignalKind.Foreground:
                    case SteamBigPictureSignalKind.Create:
                    case SteamBigPictureSignalKind.Show:
                    case SteamBigPictureSignalKind.Unknown:
                        if (directMatch)
                        {
                            _activeSteamBigPictureWindows.Add(signal.Hwnd);
                            transition = AppSteamBigPictureCoordinator.ResolveStateChange(
                                _steamBigPictureDetected,
                                isSteamBigPictureActive: true,
                                _routineRuntime.SteamRoutines);
                            _steamBigPictureDetected = transition.NextDetectedState;
                        }

                        break;

                    case SteamBigPictureSignalKind.Destroy:
                        if (knownHandle)
                        {
                            _activeSteamBigPictureWindows.Remove(signal.Hwnd);
                        }

                        if (knownHandle || directMatch)
                        {
                            requiresSnapshotEvaluation = true;
                            handled = false;
                        }

                        break;

                    case SteamBigPictureSignalKind.Hide:
                    case SteamBigPictureSignalKind.NameChange:
                        if (knownHandle || directMatch)
                        {
                            if (knownHandle)
                            {
                                _activeSteamBigPictureWindows.Remove(signal.Hwnd);
                            }

                            requiresSnapshotEvaluation = true;
                            handled = false;
                        }

                        break;
                }
            }

            if (requiresSnapshotEvaluation)
            {
                return false;
            }

            if (!transition.StateChanged)
            {
                return handled;
            }

            long generation = _routineRuntime.AutomationGeneration;
            _routineRuntime.QueueWork(
                async token => await ApplySteamBigPictureStateChangeAsync(transition, generation, token),
                nameof(OnSteamBigPictureMonitorSignaled));
            return true;
        }

        private static bool TryMatchSteamBigPictureSignal(SteamBigPictureSignal signal, out string matchReason)
        {
            string processName = string.IsNullOrWhiteSpace(signal.ProcessExecutablePath)
                ? string.Empty
                : NormalizeSteamWindowValue(Path.GetFileNameWithoutExtension(signal.ProcessExecutablePath));

            if (!SteamProcessNames.Contains(processName))
            {
                matchReason = string.Empty;
                return false;
            }

            return TryMatchSteamBigPictureWindow(
                new AudioDeviceHelper.VisibleWindowMetadata(signal.Title, signal.ClassName),
                processName,
                out matchReason);
        }

        private void QueueSteamBigPictureSignalEvaluation()
        {
            Interlocked.Increment(ref _pendingSteamBigPictureSignals);
            _routineRuntime.CancelWork(RoutineRuntimeWork.SteamConfirmation);
            _routineRuntime.QueueDebounced(RoutineRuntimeWork.SteamSignal, RuntimeTuningConfig.SteamBigPictureMonitorDebounceMs,
                async token =>
                {
                    Interlocked.Exchange(ref _pendingSteamBigPictureSignals, 0);
                    SteamBigPictureLoopContext context;
                    lock (_routineRuntime.Sync)
                        context = AppSteamBigPictureCoordinator.BuildLoopContext(_routineRuntime.MonitoringEnabled,
                            _isCleaningUp, _routineRuntime.SteamRoutines,
                            _routineRuntime.Lifetime.Sessions.Any(static session => session.TriggerKind == RoutineTriggerKind.SteamBigPicture));
                    if (context.ShouldMonitor)
                        await EvaluateSteamBigPictureMonitorSignalAsync(context.WatchedRoutines, allowConfirmationCheck: true, token);
                }, nameof(OnSteamBigPictureMonitorSignaled));
        }

        private void QueueSteamBigPictureConfirmationEvaluation()
        {
            _routineRuntime.QueueDebounced(RoutineRuntimeWork.SteamConfirmation, RuntimeTuningConfig.SteamBigPictureConfirmationDelayMs,
                async token =>
                {
                    SteamBigPictureLoopContext context;
                    lock (_routineRuntime.Sync)
                        context = AppSteamBigPictureCoordinator.BuildLoopContext(_routineRuntime.MonitoringEnabled,
                            _isCleaningUp, _routineRuntime.SteamRoutines,
                            _routineRuntime.Lifetime.Sessions.Any(static session => session.TriggerKind == RoutineTriggerKind.SteamBigPicture));
                    if (context.ShouldMonitor)
                        await EvaluateSteamBigPictureMonitorSignalAsync(context.WatchedRoutines, allowConfirmationCheck: false, token);
                }, nameof(QueueSteamBigPictureConfirmationEvaluation));
        }

        private async Task EvaluateSteamBigPictureMonitorSignalAsync(
            IReadOnlyList<AudioRoutine> watchedRoutines,
            bool allowConfirmationCheck,
            CancellationToken cancellationToken)
        {
            long generation = _routineRuntime.AutomationGeneration;
            List<RoutineAppStartProcessSnapshot> processSnapshots = await Task.Run(
                () => CaptureProcessSnapshots(RoutineProcessSnapshotCaptureOptions.None),
                cancellationToken);
            IReadOnlyList<AudioDeviceHelper.VisibleWindowHandleMetadata> visibleWindows = AudioDeviceHelper.GetVisibleWindowHandleMetadataByProcessIds(
                processSnapshots.Select(static snapshot => snapshot.ProcessId));
            HashSet<nint> activeWindowHandles = [..
                GetSteamBigPictureWindowHandles(
                    processSnapshots,
                    visibleWindows,
                    message => _logger.Trace("AppViewModel", message))];
            bool isSteamBigPictureActive = activeWindowHandles.Count > 0;
            await EvaluateSteamBigPictureStateChangeAsync(
                isSteamBigPictureActive,
                watchedRoutines,
                allowConfirmationCheck,
                activeWindowHandles, generation, cancellationToken);
        }

        private async Task EvaluateSteamBigPictureStateChangeAsync(
            bool isSteamBigPictureActive,
            IReadOnlyList<AudioRoutine> watchedRoutines,
            bool allowConfirmationCheck,
            IReadOnlySet<nint>? activeWindowHandles = null, long? automaticGeneration = null, CancellationToken cancellationToken = default)
        {
            SteamBigPictureSignalEvaluationDecision decision;
            lock (_routineRuntime.Sync)
            {
                _activeSteamBigPictureWindows.Clear();
                if (activeWindowHandles != null)
                {
                    foreach (nint hwnd in activeWindowHandles)
                    {
                        _activeSteamBigPictureWindows.Add(hwnd);
                    }
                }

                decision = AppSteamBigPictureCoordinator.ResolveSignalEvaluation(
                    _steamBigPictureDetected,
                    isSteamBigPictureActive,
                    watchedRoutines,
                    allowConfirmationCheck);
                _steamBigPictureDetected = decision.StateChange.NextDetectedState;
            }

            if (!decision.StateChange.StateChanged)
            {
                if (decision.ShouldQueueConfirmationCheck)
                {
                    QueueSteamBigPictureConfirmationEvaluation();
                }

                return;
            }

            await ApplySteamBigPictureStateChangeAsync(decision.StateChange, automaticGeneration, cancellationToken);
        }

        private async Task ApplySteamBigPictureStateChangeAsync(SteamBigPictureStateChangeResult transition, long? automaticGeneration = null, CancellationToken cancellationToken = default)
        {
            if (transition.Action == SteamBigPictureStateChangeAction.Activate)
            {
                if (_routineRuntime.AutomaticPaused || (automaticGeneration.HasValue && automaticGeneration != _routineRuntime.AutomationGeneration)) return;
                lock (_routineRuntime.Sync)
                {
                    if (!_steamBigPictureDetected) return;
                }
                foreach (AudioRoutine routine in transition.ActivationRoutines)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (routine.TriggerDelaySeconds > 0)
                    {
                        AudioRoutine delayed = routine;
                        _routineRuntime.QueueWork(token =>
                        {
                            if (_routineRuntime.AutomaticPaused || (automaticGeneration.HasValue && automaticGeneration != _routineRuntime.AutomationGeneration))
                                return Task.CompletedTask;
                            lock (_routineRuntime.Sync)
                            {
                                if (!_steamBigPictureDetected) return Task.CompletedTask;
                            }
                            return ExecuteRoutineForResolvedProcessAsync(delayed, 0, showOverlay: true, executionSource: "steam-big-picture", cancellationToken: token);
                        }, nameof(ApplySteamBigPictureStateChangeAsync));
                        continue;
                    }

                    await ExecuteRoutineForResolvedProcessAsync(routine, 0, showOverlay: true, executionSource: "steam-big-picture", cancellationToken: cancellationToken);
                }

                return;
            }

            if (transition.Action == SteamBigPictureStateChangeAction.Deactivate)
            {
                await DeactivateSteamBigPictureSessionsAsync();
            }
        }

        internal static IReadOnlyList<nint> GetSteamBigPictureWindowHandles(
            IReadOnlyList<RoutineAppStartProcessSnapshot> processSnapshots,
            IReadOnlyList<AudioDeviceHelper.VisibleWindowHandleMetadata> visibleWindows,
            Action<string>? trace)
        {
            ArgumentNullException.ThrowIfNull(processSnapshots);
            ArgumentNullException.ThrowIfNull(visibleWindows);

            Dictionary<int, string> steamProcessNamesById = [];
            foreach (RoutineAppStartProcessSnapshot snapshot in processSnapshots)
            {
                if (snapshot.ProcessId <= 0)
                {
                    continue;
                }

                string processName = Path.GetFileNameWithoutExtension(snapshot.ExecutablePath) ?? string.Empty;
                if (SteamProcessNames.Contains(processName))
                {
                    steamProcessNamesById.TryAdd(snapshot.ProcessId, processName);
                }
            }

            if (steamProcessNamesById.Count == 0)
            {
                trace?.Invoke("steam-big-picture-detect | result=inactive reason=no-steam-processes");
                return [];
            }

            int inspectedWindowCount = 0;
            var matchingHandles = new HashSet<nint>();
            foreach (AudioDeviceHelper.VisibleWindowHandleMetadata window in visibleWindows)
            {
                if (!steamProcessNamesById.TryGetValue(window.ProcessId, out string? processName))
                {
                    continue;
                }

                inspectedWindowCount++;
                AudioDeviceHelper.VisibleWindowMetadata metadata = new(window.Title, window.ClassName);
                if (TryMatchSteamBigPictureWindow(metadata, processName, out string matchReason))
                {
                    matchingHandles.Add(window.WindowHandle);
                    trace?.Invoke($"steam-big-picture-detect | result=active reason={matchReason} processId={FormatRoutineLogProcessId(window.ProcessId)} class={FormatSteamWindowClass(window.ClassName)} title={FormatSteamWindowTitle(window.Title)}");
                    continue;
                }

                trace?.Invoke($"steam-big-picture-window-rejected | processId={FormatRoutineLogProcessId(window.ProcessId)} class={FormatSteamWindowClass(window.ClassName)} title={FormatSteamWindowTitle(window.Title)}");
            }

            if (matchingHandles.Count == 0)
            {
                trace?.Invoke($"steam-big-picture-detect | result=inactive reason=no-matching-window inspectedWindowCount={inspectedWindowCount}");
                return [];
            }

            return [.. matchingHandles];
        }

        internal static bool TryMatchSteamBigPictureWindow(
            AudioDeviceHelper.VisibleWindowMetadata window,
            string? processName,
            out string matchReason)
        {
            string normalizedClassName = NormalizeSteamWindowValue(window.ClassName);
            string normalizedTitle = NormalizeSteamWindowValue(window.Title);
            string normalizedProcessName = NormalizeSteamWindowValue(processName);

            if (normalizedClassName == NormalizeSteamWindowValue(SteamBigPictureWindowClassSdl) &&
                normalizedTitle.Contains(SteamBigPictureTitleTokenBig, StringComparison.Ordinal) &&
                normalizedTitle.Contains(SteamBigPictureTitleTokenPicture, StringComparison.Ordinal))
            {
                matchReason = "sdl-big-picture-title";
                return true;
            }

            if (normalizedTitle == "steam" &&
                normalizedClassName == NormalizeSteamWindowValue(SteamBigPictureWindowClassCui) &&
                normalizedProcessName != SteamProcessNameRoot)
            {
                matchReason = "cui-steam-fallback";
                return true;
            }

            if (normalizedTitle == "sp" && normalizedClassName == NormalizeSteamWindowValue(SteamBigPictureWindowClassSdl))
            {
                matchReason = "sdl-sp-fallback";
                return true;
            }

            matchReason = string.Empty;
            return false;
        }

        private static string NormalizeSteamWindowValue(string? value)
        {
            return string.IsNullOrWhiteSpace(value)
                ? string.Empty
                : value.Trim().ToLowerInvariant();
        }

        private static string FormatSteamWindowTitle(string? title)
        {
            return LogPrivacy.Label(NormalizeSteamWindowValue(title));
        }

        private static string FormatSteamWindowClass(string? className)
        {
            return string.IsNullOrWhiteSpace(className) ? "<empty>" : className.Trim();
        }

        private static string CreateRoutineStatefulSessionKey(AudioRoutine routine, int? rootProcessId)
        {
            return AppRoutineStatefulCoordinator.CreateRoutineStatefulSessionKey(routine, rootProcessId);
        }

        internal static string BuildRoutineStatefulSessionLogContext(RoutineStatefulSession session, bool? shouldRestore)
        {
            ArgumentNullException.ThrowIfNull(session);

            string rootProcessValue = FormatRoutineLogProcessId(session.RootProcessId);
            return $"sessionKey={FormatRoutineLogSession(session.SessionKey)} routineId={FormatRoutineLogIdentifier(session.RoutineId)} routineName={FormatRoutineLogLabel(session.RoutineName)} triggerKind={session.TriggerKind} activationSequence={session.ActivationSequence} rootProcessId={rootProcessValue} restorePreviousAudioOnDeactivate={session.RestorePreviousAudioOnDeactivate} shouldRestore={FormatRoutineLogBool(shouldRestore)} hasRestoreSnapshot={session.RestoreSnapshot.HasValue}";
        }

        internal static string BuildRoutineRestoreSnapshotLogContext(RoutineAudioRestoreSnapshot snapshot)
        {
            return $"hasOutputSnapshot={!string.IsNullOrWhiteSpace(snapshot.PreviousOutputDeviceId)} outputDeviceId={FormatRoutineLogIdentifier(snapshot.PreviousOutputDeviceId)} outputDevice={FormatRoutineLogDevice(snapshot.PreviousOutputDeviceName)} outputVolumePercent={snapshot.PreviousOutputVolumePercent?.ToString() ?? "none"} outputMuted={FormatRoutineLogBool(snapshot.PreviousOutputMuted)} hasInputSnapshot={!string.IsNullOrWhiteSpace(snapshot.PreviousInputDeviceId)} inputDeviceId={FormatRoutineLogIdentifier(snapshot.PreviousInputDeviceId)} inputDevice={FormatRoutineLogDevice(snapshot.PreviousInputDeviceName)} inputVolumePercent={snapshot.PreviousInputVolumePercent?.ToString() ?? "none"} inputMuted={FormatRoutineLogBool(snapshot.PreviousInputMuted)} hasAudioRestoration={snapshot.AudioRestoration != null}";
        }
    }
}
