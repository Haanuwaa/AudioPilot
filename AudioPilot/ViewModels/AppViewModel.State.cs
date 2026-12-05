using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using AudioPilot.Coordinators;
using AudioPilot.Logging;
using AudioPilot.Models;

namespace AudioPilot.ViewModels
{
    public partial class AppViewModel
    {
        private bool _runAtStartup;
        private bool _isInitializing;
        private bool _deafenBackingField;
        private bool _muteMicBackingField;
        private bool _muteSoundBackingField;
        private long _muteStateRevision;
        private long _muteIntentRevision;
        private readonly Lock _muteApplyLock = new();
        private PendingMuteStateApply? _pendingMuteStateApply;
        private bool _muteApplyProcessorRunning;
        private Task<MuteStateApplyOutcome>? _lastMuteStateApplyTask;
        private string _muteRequestSource = "ui";
        private string? _muteRequestAction;
        private bool _preserveAudioLevelsBackingField;
        private bool _overlayEnabledBackingField = true;
        private OverlayPosition _overlayPositionBackingField = OverlayPosition.TopRight;
        private string _overlayDurationSecondsTextBackingField = FormatOverlayDuration(AudioPilot.Constants.AppConstants.Timing.OverlayAutoHideSeconds);
        private bool _settingsAutoSaveEnabledDraft;
        private bool _settingsPlayAppSoundsDraft = true;
        private bool _settingsRunAtStartupDraft;
        private bool _settingsUseScheduledStartupDraft;
        private StartupTrayBehavior _settingsStartInTrayDraft = StartupTrayBehavior.WindowsStartupOnly;
        private bool _settingsCheckForUpdatesDraft;
        private AppTheme _settingsThemeDraft = AppTheme.System;
        private bool _settingsPreserveAudioLevelsDraft = true;
        private bool _settingsKeepMuteStateWhenSwitchingDraft = true;
        private bool _settingsAutoScrollToMixerOnRestoreDraft = true;
        private CloseButtonBehavior _settingsCloseButtonBehaviorDraft = CloseButtonBehavior.Exit;
        private MinimizeButtonBehavior _settingsMinimizeButtonBehaviorDraft = MinimizeButtonBehavior.HideToTray;
        private TrayLeftClickAction _settingsTrayLeftClickActionDraft = TrayLeftClickAction.ToggleWindow;
        private TrayLeftClickAction _settingsTrayDoubleClickActionDraft = TrayLeftClickAction.None;
        private bool _settingsSuppressDeviceStartupWarningsDraft;
        private bool _settingsOverlayEnabledDraft = true;
        private bool _settingsOverlayHotplugEnabledDraft = true;
        private OverlayMonitorMode _settingsOverlayMonitorModeDraft = OverlayMonitorMode.Cursor;
        private bool _settingsBluetoothReconnectEnabledDraft = true;
        private DeviceReferenceFileMode _settingsDeviceReferenceFileModeDraft = DeviceReferenceFileMode.Off;
        private LogLevel _settingsLogLevelDraft = LogLevel.Info;
        private bool _settingsRedactLogContentDraft = true;
        private bool _settingsOutputRoleMultimediaDraft = true;
        private bool _settingsOutputRoleCommunicationsDraft = true;
        private bool _settingsOutputRoleConsoleDraft = true;
        private bool _settingsInputRoleMultimediaDraft = true;
        private bool _settingsInputRoleCommunicationsDraft = true;
        private bool _settingsInputRoleConsoleDraft = true;
        private OverlayPosition _settingsOverlayPositionDraft = OverlayPosition.TopRight;
        private string _settingsOverlayDurationSecondsDraft = FormatOverlayDuration(AudioPilot.Constants.AppConstants.Timing.OverlayAutoHideSeconds);
        private string _settingsMasterVolumeStepPercentDraft = "5";
        private string _settingsSeekStepSecondsDraft = "10s";
        private string _settingsMicVolumeStepPercentDraft = "5";
        private string _settingsForegroundVolumeStepPercentDraft = "5";
        private string _settingsListenMonitorOutputDeviceIdDraft = string.Empty;
        private string _settingsListenMonitorOutputDeviceNameDraft = string.Empty;
        private string? _settingsListenMonitorOutputDeviceStableIdDraft;
        private bool _settingsSeekControlsExpanded;
        private bool _settingsMasterVolumeControlsExpanded;
        private bool _settingsMicVolumeControlsExpanded;
        private bool _settingsForegroundVolumeControlsExpanded;
        private bool _settingsMicrophoneHoldControlsExpanded;
        private bool _isApplyingSettings;
        private bool _outputHotkeysEnabledBackingField = true;
        private bool _inputHotkeysEnabledBackingField = true;
        private long _outputHotkeysEnabledEditRevision;
        private long _inputHotkeysEnabledEditRevision;
        private readonly HashSet<string> _hotkeyConflictKeys = [with(StringComparer.OrdinalIgnoreCase)];
        private CancellationTokenSource? _autoSaveDebounceCts;
        private CancellationTokenSource? _startupDebounceCts;
        private bool _startupTogglePending;
        private CancellationTokenSource? _sessionRefreshDebounceCts;
        private CancellationTokenSource? _visibleMixerActivationRefreshDebounceCts;
        private int _autoSaveSuppressionCount;
        private long _autoSaveDirtyRevision;
        private bool _isResettingSettings;

        public bool IsResettingSettings
        {
            get => _isResettingSettings;
            private set
            {
                if (_isResettingSettings == value) return;
                _isResettingSettings = value;
                OnPropertyChanged(nameof(IsResettingSettings));
            }
        }
        private int _pendingOutputSessionCreatedSignals;
        private int _pendingInputSessionCreatedSignals;
        private int _pendingOutputSessionLifecycleSignals;
        private int _pendingInputSessionLifecycleSignals;
        private int _pendingShowWindowMixerRefreshSignals;
        private int _pendingSteamBigPictureSignals;
        private DateTime _lastSettingsWriteTime;
        private MixerRefreshTarget? _mixerSessionMonitoringTarget;
        private bool _hasHandledWindowVisibilityChange;
        private static readonly string[] MuteStatePropertyNames = [nameof(Deafen), nameof(MuteMic), nameof(MuteSound)];

        private readonly record struct PendingMuteStateApply(
            long Revision,
            bool MuteMicrophone,
            bool MutePlayback,
            bool PreviousDeafen,
            bool PreviousMuteMicrophone,
            bool PreviousMutePlayback,
            string Context,
            TaskCompletionSource<MuteStateApplyOutcome>? Completion = null,
            long IntentRevision = 0,
            string Source = "ui", string? Action = null, long StartedTimestamp = 0,
            string? OperationId = null, string? TraceId = null);

        internal readonly record struct MuteStateApplyOutcome(long Revision, bool IsCurrent, bool Succeeded, bool PartiallySucceeded);

        internal long MuteIntentRevision => Interlocked.Read(ref _muteIntentRevision);

        internal Task<MuteStateApplyOutcome> ChangeMuteStateAsync(Action change)
        {
            long revision = _muteIntentRevision;
            string previous = _muteRequestSource;
            string? previousAction = _muteRequestAction;
            try { _muteRequestSource = "hotkey"; _muteRequestAction = null; change(); }
            finally { _muteRequestSource = previous; _muteRequestAction = previousAction; }
            return revision != _muteIntentRevision && _lastMuteStateApplyTask != null
                ? _lastMuteStateApplyTask : Task.FromResult(default(MuteStateApplyOutcome));
        }

        private string GetSettingsPath() => _settings.GetSettingsPath();

        internal event Action<bool>? MicrophoneMuteChangeRequested;
        internal event Action<bool>? PushToTalkModeChanged;

        private bool _settingsPushToTalkEnabledDraft;
        public bool SettingsPushToTalkEnabledDraft
        {
            get => _settingsPushToTalkEnabledDraft;
            set
            {
                if (_settingsPushToTalkEnabledDraft == value) return;
                _settingsPushToTalkEnabledDraft = value;
                OnPropertyChanged(nameof(SettingsPushToTalkEnabledDraft));
            }
        }

        public bool Deafen
        {
            get => _deafenBackingField;
            set
            {
                if (_deafenBackingField == value) return;

                MuteStateChangePlan plan = AppMuteStateCoordinator.ResolveDeafenChange(value);
                MicrophoneMuteChangeRequested?.Invoke(plan.DeviceMuteMicrophone);
                bool previousDeafen = _deafenBackingField;
                bool previousMuteMic = _muteMicBackingField;
                bool previousMuteSound = _muteSoundBackingField;
                long operationRevision = ++_muteStateRevision;
                ++_muteIntentRevision;

                _deafenBackingField = plan.NewDeafen;
                _muteMicBackingField = plan.NewMuteMic;
                _muteSoundBackingField = plan.NewMuteSound;
                ApplyEndpointMuteStateToInitializedMixers(plan.DeviceMutePlayback, plan.DeviceMuteMicrophone);

                foreach (string propertyName in plan.PropertyNamesToNotify)
                {
                    OnPropertyChanged(propertyName);
                }

                _logger.Info("AppViewModel", () => plan.LogMessage);

                QueueMuteStateApply(new PendingMuteStateApply(
                    operationRevision,
                    plan.DeviceMuteMicrophone,
                    plan.DeviceMutePlayback,
                    previousDeafen,
                    previousMuteMic,
                    previousMuteSound,
                    nameof(Deafen)));
            }
        }

        public bool MuteMic
        {
            get => _muteMicBackingField;
            set
            {
                if (_muteMicBackingField == value) return;
                MuteStateChangePlan plan = AppMuteStateCoordinator.ResolveMuteMicChange(value, _deafenBackingField, _muteSoundBackingField);
                MicrophoneMuteChangeRequested?.Invoke(plan.DeviceMuteMicrophone);
                bool previousDeafen = _deafenBackingField;
                bool previousMuteMic = _muteMicBackingField;
                bool previousMuteSound = _muteSoundBackingField;
                long operationRevision = ++_muteStateRevision;
                ++_muteIntentRevision;

                _deafenBackingField = plan.NewDeafen;
                _muteMicBackingField = plan.NewMuteMic;
                _muteSoundBackingField = plan.NewMuteSound;
                ApplyEndpointMuteStateToInitializedMixers(plan.DeviceMutePlayback, plan.DeviceMuteMicrophone);

                _logger.Trace("AppViewModel", () => plan.LogMessage);
                foreach (string propertyName in plan.PropertyNamesToNotify)
                {
                    OnPropertyChanged(propertyName);
                }

                QueueMuteStateApply(new PendingMuteStateApply(
                    operationRevision,
                    plan.DeviceMuteMicrophone,
                    plan.DeviceMutePlayback,
                    previousDeafen,
                    previousMuteMic,
                    previousMuteSound,
                    nameof(MuteMic)));
            }
        }

        public bool MuteSound
        {
            get => _muteSoundBackingField;
            set
            {
                if (_muteSoundBackingField == value) return;
                MuteStateChangePlan plan = AppMuteStateCoordinator.ResolveMuteSoundChange(value, _deafenBackingField, _muteMicBackingField);
                bool previousDeafen = _deafenBackingField;
                bool previousMuteMic = _muteMicBackingField;
                bool previousMuteSound = _muteSoundBackingField;
                long operationRevision = ++_muteStateRevision;
                ++_muteIntentRevision;

                _deafenBackingField = plan.NewDeafen;
                _muteMicBackingField = plan.NewMuteMic;
                _muteSoundBackingField = plan.NewMuteSound;
                ApplyEndpointMuteStateToInitializedMixers(plan.DeviceMutePlayback, plan.DeviceMuteMicrophone);

                _logger.Trace("AppViewModel", () => plan.LogMessage);
                foreach (string propertyName in plan.PropertyNamesToNotify)
                {
                    OnPropertyChanged(propertyName);
                }

                QueueMuteStateApply(new PendingMuteStateApply(
                    operationRevision,
                    plan.DeviceMuteMicrophone,
                    plan.DeviceMutePlayback,
                    previousDeafen,
                    previousMuteMic,
                    previousMuteSound,
                    nameof(MuteSound)));
            }
        }

        private void QueueMuteStateApply(PendingMuteStateApply request)
        {
            string operationId = $"mute:{Guid.NewGuid():N}";
            request = request with
            {
                Completion = new(TaskCreationOptions.RunContinuationsAsynchronously),
                IntentRevision = _muteIntentRevision,
                Source = _muteRequestSource,
                Action = _muteRequestAction,
                StartedTimestamp = System.Diagnostics.Stopwatch.GetTimestamp(),
                OperationId = operationId,
                TraceId = OperationTrace.CurrentId ?? operationId
            };
            _lastMuteStateApplyTask = request.Completion.Task;
            lock (_muteApplyLock)
            {
                _pendingMuteStateApply?.Completion?.TrySetResult(default);
                _pendingMuteStateApply = request;
                if (_muteApplyProcessorRunning)
                {
                    return;
                }

                _muteApplyProcessorRunning = true;
                if (TryRunBackgroundWork(ProcessPendingMuteStateAppliesAsync, "MuteStateApply"))
                {
                    return;
                }

                _muteApplyProcessorRunning = false;
                _pendingMuteStateApply = null;
            }

            RollbackMuteStateIfCurrent(
                request.Revision,
                request.PreviousDeafen,
                request.PreviousMuteMicrophone,
                request.PreviousMutePlayback,
                MuteStatePropertyNames);
            RecordMuteHistory(request, succeeded: false, skipped: false, partial: false);
            request.Completion.TrySetResult(new(_muteIntentRevision, true, false, false));
        }

        private async Task ProcessPendingMuteStateAppliesAsync(CancellationToken shutdownToken)
        {
            bool processorOwnershipReleased = false;
            PendingMuteStateApply? activeRequest = null;
            try
            {
                while (!shutdownToken.IsCancellationRequested && !_isCleaningUp)
                {
                    PendingMuteStateApply request;
                    lock (_muteApplyLock)
                    {
                        if (_pendingMuteStateApply is not PendingMuteStateApply pendingRequest)
                        {
                            _muteApplyProcessorRunning = false;
                            processorOwnershipReleased = true;
                            return;
                        }

                        request = pendingRequest;
                        activeRequest = request;
                        _pendingMuteStateApply = null;
                    }

                    using var traceContext = OperationTrace.Attach(request.TraceId);
                    MuteOperationResult result = default;
                    bool applyThrew = false;
                    bool applyFailed = false;
                    bool changedEndpointSucceeded = false;
                    bool requireMicrophone = request.Context != nameof(MuteSound);
                    bool requirePlayback = request.Context != nameof(MuteMic);
                    try
                    {
                        result = await ComThreadingHelper.RunOnCoreAudioThreadAsync(() =>
                        {
                            MuteOperationResult microphoneResult = default;
                            MuteOperationResult playbackResult = default;
                            try { microphoneResult = _audio.SetMicrophoneMute(request.MuteMicrophone); }
                            catch (Exception ex)
                            {
                                applyThrew = true;
                                _logger.Error("AppViewModel", "microphone-mute-apply-failed", request.Context, ex);
                            }
                            shutdownToken.ThrowIfCancellationRequested();
                            try { playbackResult = _audio.SetPlaybackMute(request.MutePlayback); }
                            catch (Exception ex)
                            {
                                applyThrew = true;
                                _logger.Error("AppViewModel", "playback-mute-apply-failed", request.Context, ex);
                            }
                            applyFailed = microphoneResult.FailedEndpointCount > 0 || playbackResult.FailedEndpointCount > 0
                                || (requireMicrophone && !microphoneResult.HasTargets) || (requirePlayback && !playbackResult.HasTargets);
                            changedEndpointSucceeded = (microphoneResult.SucceededEndpointCount > 0
                                    && request.MuteMicrophone != (request.PreviousDeafen || request.PreviousMuteMicrophone))
                                || (playbackResult.SucceededEndpointCount > 0
                                    && request.MutePlayback != (request.PreviousDeafen || request.PreviousMutePlayback));
                            return MuteOperationResult.Combine(microphoneResult, playbackResult);
                        }, shutdownToken);

                        if (applyFailed || applyThrew)
                        {
                            _logger.Warning(
                                "AppViewModel",
                                () => $"mute-state-apply-incomplete | target={request.Context} attempted={result.AttemptedEndpointCount} succeeded={result.SucceededEndpointCount} failed={result.FailedEndpointCount} writeException={applyThrew} incompleteFlow={applyFailed}");
                        }
                    }
                    catch (OperationCanceledException) when (shutdownToken.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (Exception ex)
                    {
                        applyThrew = true;
                        _logger.Error(
                            "AppViewModel",
                            () => $"mute-state-apply-failed | target={request.Context} error={ex.GetType().Name}",
                            request.Context,
                            ex);
                    }

                    bool reconciled = await TryReconcileMuteStateAfterApplyAsync(request, shutdownToken);
                    await InvokeOnDispatcherAsync(() =>
                    {
                        bool current = _muteIntentRevision == request.IntentRevision && !shutdownToken.IsCancellationRequested && !_isCleaningUp;
                        if (!reconciled && (applyThrew || result.SucceededEndpointCount == 0))
                            RollbackMuteStateIfCurrent(request.Revision, request.PreviousDeafen,
                                request.PreviousMuteMicrophone, request.PreviousMutePlayback, MuteStatePropertyNames);
                        bool matches = (!requireMicrophone || (_deafenBackingField || _muteMicBackingField) == request.MuteMicrophone)
                            && (!requirePlayback || (_deafenBackingField || _muteSoundBackingField) == request.MutePlayback);
                        bool succeeded = !applyThrew && !applyFailed && result.FullySucceeded && matches;
                        RecordMuteHistory(request, succeeded && current, skipped: !current, !succeeded && changedEndpointSucceeded);
                        request.Completion?.TrySetResult(new(_muteIntentRevision, current, succeeded,
                            !succeeded && changedEndpointSucceeded));
                    });
                    activeRequest = null;
                }
            }
            finally
            {
                activeRequest?.Completion?.TrySetResult(default);
                if (!processorOwnershipReleased)
                {
                    lock (_muteApplyLock)
                    {
                        _muteApplyProcessorRunning = false;
                        if (shutdownToken.IsCancellationRequested || _isCleaningUp)
                        {
                            _pendingMuteStateApply?.Completion?.TrySetResult(default);
                            _pendingMuteStateApply = null;
                        }
                        else if (_pendingMuteStateApply != null && !_isCleaningUp)
                        {
                            _muteApplyProcessorRunning = true;
                            if (!TryRunBackgroundWork(ProcessPendingMuteStateAppliesAsync, "MuteStateApplyRecovery"))
                            {
                                _pendingMuteStateApply?.Completion?.TrySetResult(default);
                                _muteApplyProcessorRunning = false;
                                _pendingMuteStateApply = null;
                            }
                        }
                    }
                }
            }
        }

        private async Task<bool> TryReconcileMuteStateAfterApplyAsync(
            PendingMuteStateApply request,
            CancellationToken shutdownToken)
        {
            for (int attempt = 1; attempt <= 2; attempt++)
            {
                if (shutdownToken.IsCancellationRequested) return false;
                if (Interlocked.Read(ref _muteStateRevision) != request.Revision)
                {
                    return true;
                }

                try
                {
                    (bool isPlaybackMuted, bool isMicMuted) =
                        await ComThreadingHelper.RunOnCoreAudioThreadAsync(
                            () => ReadAuthoritativeMuteStates($"mute-apply:{request.Context}"),
                            shutdownToken);

                    await InvokeOnDispatcherAsync(() =>
                    {
                        if (_muteStateRevision == request.Revision)
                        {
                            ApplyAuthoritativeMuteFlags(
                                isPlaybackMuted,
                                isMicMuted,
                                $"mute-apply:{request.Context}");
                        }
                    });

                    return true;
                }
                catch (OperationCanceledException) when (shutdownToken.IsCancellationRequested)
                {
                    return false;
                }
                catch (Exception ex) when (attempt == 1 && !shutdownToken.IsCancellationRequested)
                {
                    _logger.Warning(
                        "AppViewModel",
                        () => $"mute-state-reconcile-retry | target={request.Context} error={ex.GetType().Name}");
                    await Task.Delay(TimeSpan.FromMilliseconds(150), shutdownToken);
                }
                catch (Exception ex)
                {
                    _logger.Error(
                        "AppViewModel",
                        () => $"mute-state-reconcile-failed | target={request.Context} error={ex.GetType().Name}",
                        request.Context,
                        ex);
                    return false;
                }
            }

            return false;
        }

        private (bool IsPlaybackMuted, bool IsMicrophoneMuted) ReadAuthoritativeMuteStates(string context)
        {
            if (AudioDeviceService.TryGetMuteStateOverrideForTests(out bool testPlaybackMuted, out bool testMicrophoneMuted))
            {
                return (testPlaybackMuted, testMicrophoneMuted);
            }

            bool playbackRead = _deviceCache.TryGetPlaybackMuteState(
                out bool playbackMuted,
                $"{context}:playback");
            bool microphoneRead = _deviceCache.TryGetRecordingMuteState(
                out bool microphoneMuted,
                $"{context}:recording");

            if (!playbackRead || !microphoneRead)
            {
                throw new InvalidOperationException(
                    $"Mute state unavailable (playbackRead={playbackRead}, microphoneRead={microphoneRead}).");
            }

            return (playbackMuted, microphoneMuted);
        }

        private void RollbackMuteStateIfCurrent(
            long operationRevision,
            bool previousDeafen,
            bool previousMuteMic,
            bool previousMuteSound,
            IReadOnlyList<string> propertyNamesToNotify)
        {
            if (_muteStateRevision != operationRevision)
            {
                return;
            }

            _muteStateRevision++;
            _deafenBackingField = previousDeafen;
            _muteMicBackingField = previousMuteMic;
            _muteSoundBackingField = previousMuteSound;
            ApplyEndpointMuteStateToInitializedMixers(
                previousDeafen || previousMuteSound,
                previousDeafen || previousMuteMic);

            foreach (string propertyName in propertyNamesToNotify)
            {
                OnPropertyChanged(propertyName);
            }
        }

        public bool PreserveAudioLevels
        {
            get => _preserveAudioLevelsBackingField;
            set
            {
                if (_preserveAudioLevelsBackingField == value)
                    return;

                _preserveAudioLevelsBackingField = value;
                OnPropertyChanged(nameof(PreserveAudioLevels));
            }
        }

        public bool KeepMuteStateWhenSwitching
        {
            get => _audio.KeepMuteStateWhenSwitching;
            set
            {
                if (_audio.KeepMuteStateWhenSwitching == value) return;
                _audio.KeepMuteStateWhenSwitching = value;
                OnPropertyChanged(nameof(KeepMuteStateWhenSwitching));
            }
        }

        public OverlayPosition OverlayPosition
        {
            get => _overlayPositionBackingField;
            set
            {
                if (_overlayPositionBackingField == value)
                    return;

                _overlayPositionBackingField = value;
                OnPropertyChanged(nameof(OverlayPosition));
                ApplyOverlayDisplaySettings();
            }
        }

        public bool OverlayEnabled
        {
            get => _overlayEnabledBackingField;
            set
            {
                if (_overlayEnabledBackingField == value)
                    return;

                _overlayEnabledBackingField = value;
                OnPropertyChanged(nameof(OverlayEnabled));
                ApplyOverlayDisplaySettings();
            }
        }

        public string OverlayDurationSecondsText
        {
            get => _overlayDurationSecondsTextBackingField;
            set
            {
                string normalized = value?.Trim() ?? string.Empty;
                if (string.Equals(_overlayDurationSecondsTextBackingField, normalized, StringComparison.Ordinal))
                    return;

                _overlayDurationSecondsTextBackingField = normalized;
                OnPropertyChanged(nameof(OverlayDurationSecondsText));
                ApplyOverlayDisplaySettings();
            }
        }

        public IEnumerable<OverlayPosition> AvailableOverlayPositions => _availableOverlayPositions;

        public bool SettingsRunAtStartupDraft
        {
            get => _settingsRunAtStartupDraft;
            set
            {
                if (_settingsRunAtStartupDraft == value)
                    return;

                _settingsRunAtStartupDraft = value;
                OnPropertyChanged(nameof(SettingsRunAtStartupDraft));
            }
        }

        public bool SettingsCheckForUpdatesDraft
        {
            get => _settingsCheckForUpdatesDraft;
            set
            {
                if (_settingsCheckForUpdatesDraft == value) return;
                _settingsCheckForUpdatesDraft = value;
                OnPropertyChanged(nameof(SettingsCheckForUpdatesDraft));
            }
        }

        public bool SettingsUseScheduledStartupDraft
        {
            get => _settingsUseScheduledStartupDraft;
            set
            {
                if (_settingsUseScheduledStartupDraft == value) return;
                _settingsUseScheduledStartupDraft = value;
                OnPropertyChanged(nameof(SettingsUseScheduledStartupDraft));
            }
        }

        public StartupTrayBehavior SettingsStartInTrayDraft
        {
            get => _settingsStartInTrayDraft;
            set
            {
                if (_settingsStartInTrayDraft == value) return;
                _settingsStartInTrayDraft = value;
                OnPropertyChanged(nameof(SettingsStartInTrayDraft));
            }
        }

        public CloseButtonBehavior SettingsCloseButtonBehaviorDraft
        {
            get => _settingsCloseButtonBehaviorDraft;
            set
            {
                if (_settingsCloseButtonBehaviorDraft == value) return;
                _settingsCloseButtonBehaviorDraft = value;
                OnPropertyChanged(nameof(SettingsCloseButtonBehaviorDraft));
            }
        }

        public MinimizeButtonBehavior SettingsMinimizeButtonBehaviorDraft
        {
            get => _settingsMinimizeButtonBehaviorDraft;
            set
            {
                if (_settingsMinimizeButtonBehaviorDraft == value) return;
                _settingsMinimizeButtonBehaviorDraft = value;
                OnPropertyChanged(nameof(SettingsMinimizeButtonBehaviorDraft));
            }
        }

        public TrayLeftClickAction SettingsTrayLeftClickActionDraft
        {
            get => _settingsTrayLeftClickActionDraft;
            set
            {
                if (_settingsTrayLeftClickActionDraft == value) return;
                _settingsTrayLeftClickActionDraft = value;
                OnPropertyChanged(nameof(SettingsTrayLeftClickActionDraft));
            }
        }

        public TrayLeftClickAction SettingsTrayDoubleClickActionDraft
        {
            get => _settingsTrayDoubleClickActionDraft;
            set
            {
                if (_settingsTrayDoubleClickActionDraft == value) return;
                _settingsTrayDoubleClickActionDraft = value;
                OnPropertyChanged(nameof(SettingsTrayDoubleClickActionDraft));
            }
        }

        public bool SettingsOverlayHotplugEnabledDraft
        {
            get => _settingsOverlayHotplugEnabledDraft;
            set
            {
                if (_settingsOverlayHotplugEnabledDraft == value) return;
                _settingsOverlayHotplugEnabledDraft = value;
                OnPropertyChanged(nameof(SettingsOverlayHotplugEnabledDraft));
            }
        }

        public OverlayMonitorMode SettingsOverlayMonitorModeDraft
        {
            get => _settingsOverlayMonitorModeDraft;
            set
            {
                if (_settingsOverlayMonitorModeDraft == value) return;
                _settingsOverlayMonitorModeDraft = value;
                OnPropertyChanged(nameof(SettingsOverlayMonitorModeDraft));
            }
        }

        public bool SettingsAutoSaveEnabledDraft
        {
            get => _settingsAutoSaveEnabledDraft;
            set
            {
                if (_settingsAutoSaveEnabledDraft == value)
                    return;

                _settingsAutoSaveEnabledDraft = value;
                OnPropertyChanged(nameof(SettingsAutoSaveEnabledDraft));
                OnPropertyChanged(nameof(IsAutoSaveActive));
                OnPropertyChanged(nameof(IsAutoSavePendingActivation));
            }
        }

        public bool SettingsPlayAppSoundsDraft
        {
            get => _settingsPlayAppSoundsDraft;
            set
            {
                if (_settingsPlayAppSoundsDraft == value)
                {
                    return;
                }

                _settingsPlayAppSoundsDraft = value;
                OnPropertyChanged(nameof(SettingsPlayAppSoundsDraft));
            }
        }

        public bool IsAutoSaveActive => IsPersistedAutoSaveEnabled();

        public bool IsAutoSavePendingActivation =>
            SettingsAutoSaveEnabledDraft && !IsPersistedAutoSaveEnabled();

        public AppTheme SettingsThemeDraft
        {
            get => _settingsThemeDraft;
            set
            {
                if (_settingsThemeDraft == value)
                    return;

                _settingsThemeDraft = value;
                OnPropertyChanged(nameof(SettingsThemeDraft));
            }
        }

        public bool SettingsPreserveAudioLevelsDraft
        {
            get => _settingsPreserveAudioLevelsDraft;
            set
            {
                if (_settingsPreserveAudioLevelsDraft == value)
                    return;

                _settingsPreserveAudioLevelsDraft = value;
                OnPropertyChanged(nameof(SettingsPreserveAudioLevelsDraft));
            }
        }

        public bool SettingsKeepMuteStateWhenSwitchingDraft
        {
            get => _settingsKeepMuteStateWhenSwitchingDraft;
            set
            {
                if (_settingsKeepMuteStateWhenSwitchingDraft == value) return;
                _settingsKeepMuteStateWhenSwitchingDraft = value;
                OnPropertyChanged(nameof(SettingsKeepMuteStateWhenSwitchingDraft));
            }
        }

        public bool SettingsAutoScrollToMixerOnRestoreDraft
        {
            get => _settingsAutoScrollToMixerOnRestoreDraft;
            set
            {
                if (_settingsAutoScrollToMixerOnRestoreDraft == value)
                    return;

                _settingsAutoScrollToMixerOnRestoreDraft = value;
                OnPropertyChanged(nameof(SettingsAutoScrollToMixerOnRestoreDraft));
            }
        }

        public bool SettingsSuppressDeviceStartupWarningsDraft
        {
            get => _settingsSuppressDeviceStartupWarningsDraft;
            set
            {
                if (_settingsSuppressDeviceStartupWarningsDraft == value) return;
                _settingsSuppressDeviceStartupWarningsDraft = value;
                OnPropertyChanged(nameof(SettingsSuppressDeviceStartupWarningsDraft));
            }
        }

        public bool SettingsOverlayEnabledDraft
        {
            get => _settingsOverlayEnabledDraft;
            set
            {
                if (_settingsOverlayEnabledDraft == value)
                    return;

                _settingsOverlayEnabledDraft = value;
                OnPropertyChanged(nameof(SettingsOverlayEnabledDraft));
                RefreshSettingsFieldValidation();
            }
        }

        public LogLevel SettingsLogLevelDraft
        {
            get => _settingsLogLevelDraft;
            set
            {
                if (_settingsLogLevelDraft == value)
                    return;

                _settingsLogLevelDraft = value;
                OnPropertyChanged(nameof(SettingsLogLevelDraft));
            }
        }

        public bool SettingsRedactLogContentDraft
        {
            get => _settingsRedactLogContentDraft;
            set
            {
                if (_settingsRedactLogContentDraft == value)
                    return;

                _settingsRedactLogContentDraft = value;
                OnPropertyChanged(nameof(SettingsRedactLogContentDraft));
            }
        }

        public bool SettingsBluetoothReconnectEnabledDraft
        {
            get => _settingsBluetoothReconnectEnabledDraft;
            set
            {
                if (_settingsBluetoothReconnectEnabledDraft == value)
                    return;

                _settingsBluetoothReconnectEnabledDraft = value;
                OnPropertyChanged(nameof(SettingsBluetoothReconnectEnabledDraft));
            }
        }

        public DeviceReferenceFileMode SettingsDeviceReferenceFileModeDraft
        {
            get => _settingsDeviceReferenceFileModeDraft;
            set
            {
                if (_settingsDeviceReferenceFileModeDraft == value)
                    return;

                _settingsDeviceReferenceFileModeDraft = value;
                OnPropertyChanged(nameof(SettingsDeviceReferenceFileModeDraft));
            }
        }

        public string SettingsPlayPauseHotkeyDraft
        {
            get => SettingsPlayPauseHotkeyDraftCapture.ToHotkeyString();
            set => SetSettingsHotkeyDraft(SettingsPlayPauseHotkeyDraftCapture, value, nameof(SettingsPlayPauseHotkeyDraft));
        }

        public string SettingsShowCurrentTrackHotkeyDraft
        {
            get => SettingsShowCurrentTrackHotkeyDraftCapture.ToHotkeyString();
            set => SetSettingsHotkeyDraft(SettingsShowCurrentTrackHotkeyDraftCapture, value, nameof(SettingsShowCurrentTrackHotkeyDraft));
        }

        public string SettingsToggleAppVisibilityHotkeyDraft
        {
            get => SettingsToggleAppVisibilityHotkeyDraftCapture.ToHotkeyString();
            set => SetSettingsHotkeyDraft(SettingsToggleAppVisibilityHotkeyDraftCapture, value, nameof(SettingsToggleAppVisibilityHotkeyDraft));
        }

        public string SettingsShowAudioStatusHotkeyDraft
        {
            get => SettingsShowAudioStatusHotkeyDraftCapture.ToHotkeyString();
            set => SetSettingsHotkeyDraft(SettingsShowAudioStatusHotkeyDraftCapture, value, nameof(SettingsShowAudioStatusHotkeyDraft));
        }

        public string SettingsQuickDevicePickerHotkeyDraft
        {
            get => SettingsQuickDevicePickerHotkeyDraftCapture.ToHotkeyString();
            set => SetSettingsHotkeyDraft(SettingsQuickDevicePickerHotkeyDraftCapture, value, nameof(SettingsQuickDevicePickerHotkeyDraft));
        }
        public string SettingsVolumeMixerHotkeyDraft
        {
            get => SettingsVolumeMixerHotkeyDraftCapture.ToHotkeyString();
            set => SetSettingsHotkeyDraft(SettingsVolumeMixerHotkeyDraftCapture, value, nameof(SettingsVolumeMixerHotkeyDraft));
        }

        public string SettingsNextTrackHotkeyDraft
        {
            get => SettingsNextTrackHotkeyDraftCapture.ToHotkeyString();
            set => SetSettingsHotkeyDraft(SettingsNextTrackHotkeyDraftCapture, value, nameof(SettingsNextTrackHotkeyDraft));
        }

        public string SettingsPreviousTrackHotkeyDraft
        {
            get => SettingsPreviousTrackHotkeyDraftCapture.ToHotkeyString();
            set => SetSettingsHotkeyDraft(SettingsPreviousTrackHotkeyDraftCapture, value, nameof(SettingsPreviousTrackHotkeyDraft));
        }

        public string SettingsSeekForwardHotkeyDraft
        {
            get => SettingsSeekForwardHotkeyDraftCapture.ToHotkeyString();
            set => SetSettingsHotkeyDraft(SettingsSeekForwardHotkeyDraftCapture, value, nameof(SettingsSeekForwardHotkeyDraft));
        }

        public string SettingsSeekBackwardHotkeyDraft
        {
            get => SettingsSeekBackwardHotkeyDraftCapture.ToHotkeyString();
            set => SetSettingsHotkeyDraft(SettingsSeekBackwardHotkeyDraftCapture, value, nameof(SettingsSeekBackwardHotkeyDraft));
        }

        public string SettingsMuteMicHotkeyDraft
        {
            get => SettingsMuteMicHotkeyDraftCapture.ToHotkeyString();
            set => SetSettingsHotkeyDraft(SettingsMuteMicHotkeyDraftCapture, value, nameof(SettingsMuteMicHotkeyDraft));
        }

        public string SettingsMuteSoundHotkeyDraft
        {
            get => SettingsMuteSoundHotkeyDraftCapture.ToHotkeyString();
            set => SetSettingsHotkeyDraft(SettingsMuteSoundHotkeyDraftCapture, value, nameof(SettingsMuteSoundHotkeyDraft));
        }

        public string SettingsDeafenHotkeyDraft
        {
            get => SettingsDeafenHotkeyDraftCapture.ToHotkeyString();
            set => SetSettingsHotkeyDraft(SettingsDeafenHotkeyDraftCapture, value, nameof(SettingsDeafenHotkeyDraft));
        }

        public string SettingsListenToInputHotkeyDraft
        {
            get => SettingsListenToInputHotkeyDraftCapture.ToHotkeyString();
            set => SetSettingsHotkeyDraft(SettingsListenToInputHotkeyDraftCapture, value, nameof(SettingsListenToInputHotkeyDraft));
        }

        public string SettingsMasterVolumeUpHotkeyDraft
        {
            get => SettingsMasterVolumeUpHotkeyDraftCapture.ToHotkeyString();
            set => SetSettingsHotkeyDraft(SettingsMasterVolumeUpHotkeyDraftCapture, value, nameof(SettingsMasterVolumeUpHotkeyDraft));
        }

        public string SettingsMasterVolumeDownHotkeyDraft
        {
            get => SettingsMasterVolumeDownHotkeyDraftCapture.ToHotkeyString();
            set => SetSettingsHotkeyDraft(SettingsMasterVolumeDownHotkeyDraftCapture, value, nameof(SettingsMasterVolumeDownHotkeyDraft));
        }

        public string SettingsMicVolumeUpHotkeyDraft
        {
            get => SettingsMicVolumeUpHotkeyDraftCapture.ToHotkeyString();
            set => SetSettingsHotkeyDraft(SettingsMicVolumeUpHotkeyDraftCapture, value, nameof(SettingsMicVolumeUpHotkeyDraft));
        }

        public string SettingsForegroundVolumeUpHotkeyDraft
        {
            get => SettingsForegroundVolumeUpHotkeyDraftCapture.ToHotkeyString();
            set => SetSettingsHotkeyDraft(SettingsForegroundVolumeUpHotkeyDraftCapture, value, nameof(SettingsForegroundVolumeUpHotkeyDraft));
        }

        public string SettingsForegroundVolumeDownHotkeyDraft
        {
            get => SettingsForegroundVolumeDownHotkeyDraftCapture.ToHotkeyString();
            set => SetSettingsHotkeyDraft(SettingsForegroundVolumeDownHotkeyDraftCapture, value, nameof(SettingsForegroundVolumeDownHotkeyDraft));
        }

        public string SettingsForegroundMuteHotkeyDraft
        {
            get => SettingsForegroundMuteHotkeyDraftCapture.ToHotkeyString();
            set => SetSettingsHotkeyDraft(SettingsForegroundMuteHotkeyDraftCapture, value, nameof(SettingsForegroundMuteHotkeyDraft));
        }

        public string SettingsPushToTalkHotkeyDraft
        {
            get => SettingsPushToTalkHotkeyDraftCapture.ToHotkeyString();
            set => SetSettingsHotkeyDraft(SettingsPushToTalkHotkeyDraftCapture, value, nameof(SettingsPushToTalkHotkeyDraft));
        }

        public string SettingsHoldToMuteHotkeyDraft
        {
            get => SettingsHoldToMuteHotkeyDraftCapture.ToHotkeyString();
            set => SetSettingsHotkeyDraft(SettingsHoldToMuteHotkeyDraftCapture, value, nameof(SettingsHoldToMuteHotkeyDraft));
        }

        public string SettingsMicVolumeDownHotkeyDraft
        {
            get => SettingsMicVolumeDownHotkeyDraftCapture.ToHotkeyString();
            set => SetSettingsHotkeyDraft(SettingsMicVolumeDownHotkeyDraftCapture, value, nameof(SettingsMicVolumeDownHotkeyDraft));
        }

        public bool SettingsAppShortcutsExpanded
        {
            get;
            set { if (field == value) return; field = value; OnPropertyChanged(nameof(SettingsAppShortcutsExpanded)); }
        }

        public bool SettingsMediaShortcutsExpanded
        {
            get;
            set { if (field == value) return; field = value; OnPropertyChanged(nameof(SettingsMediaShortcutsExpanded)); }
        }

        public bool SettingsMuteShortcutsExpanded
        {
            get;
            set { if (field == value) return; field = value; OnPropertyChanged(nameof(SettingsMuteShortcutsExpanded)); }
        }

        public bool SettingsSeekControlsExpanded
        {
            get => _settingsSeekControlsExpanded;
            set
            {
                if (_settingsSeekControlsExpanded == value)
                {
                    return;
                }

                _settingsSeekControlsExpanded = value;
                OnPropertyChanged(nameof(SettingsSeekControlsExpanded));
            }
        }

        public bool SettingsMasterVolumeControlsExpanded
        {
            get => _settingsMasterVolumeControlsExpanded;
            set
            {
                if (_settingsMasterVolumeControlsExpanded == value)
                {
                    return;
                }

                _settingsMasterVolumeControlsExpanded = value;
                OnPropertyChanged(nameof(SettingsMasterVolumeControlsExpanded));
            }
        }

        public bool SettingsMicVolumeControlsExpanded
        {
            get => _settingsMicVolumeControlsExpanded;
            set
            {
                if (_settingsMicVolumeControlsExpanded == value)
                {
                    return;
                }

                _settingsMicVolumeControlsExpanded = value;
                OnPropertyChanged(nameof(SettingsMicVolumeControlsExpanded));
            }
        }
        public bool SettingsForegroundVolumeControlsExpanded
        {
            get => _settingsForegroundVolumeControlsExpanded;
            set
            {
                if (_settingsForegroundVolumeControlsExpanded == value)
                {
                    return;
                }

                _settingsForegroundVolumeControlsExpanded = value;
                OnPropertyChanged(nameof(SettingsForegroundVolumeControlsExpanded));
            }
        }
        public bool SettingsMicrophoneHoldControlsExpanded
        {
            get => _settingsMicrophoneHoldControlsExpanded;
            set
            {
                if (_settingsMicrophoneHoldControlsExpanded == value)
                {
                    return;
                }

                _settingsMicrophoneHoldControlsExpanded = value;
                OnPropertyChanged(nameof(SettingsMicrophoneHoldControlsExpanded));
            }
        }

        public string SettingsSeekStepSecondsDraft
        {
            get => _settingsSeekStepSecondsDraft;
            set
            {
                string normalized = value ?? string.Empty;
                if (string.Equals(_settingsSeekStepSecondsDraft, normalized, StringComparison.Ordinal))
                    return;

                _settingsSeekStepSecondsDraft = normalized;
                OnPropertyChanged(nameof(SettingsSeekStepSecondsDraft));
            }
        }

        public string SettingsMasterVolumeStepPercentDraft
        {
            get => _settingsMasterVolumeStepPercentDraft;
            set
            {
                string normalized = value?.Trim() ?? string.Empty;
                if (string.Equals(_settingsMasterVolumeStepPercentDraft, normalized, StringComparison.Ordinal))
                    return;

                _settingsMasterVolumeStepPercentDraft = normalized;
                OnPropertyChanged(nameof(SettingsMasterVolumeStepPercentDraft));
            }
        }

        public string SettingsMicVolumeStepPercentDraft
        {
            get => _settingsMicVolumeStepPercentDraft;
            set
            {
                string normalized = value?.Trim() ?? string.Empty;
                if (string.Equals(_settingsMicVolumeStepPercentDraft, normalized, StringComparison.Ordinal))
                    return;

                _settingsMicVolumeStepPercentDraft = normalized;
                OnPropertyChanged(nameof(SettingsMicVolumeStepPercentDraft));
            }
        }

        public string SettingsForegroundVolumeStepPercentDraft
        {
            get => _settingsForegroundVolumeStepPercentDraft;
            set
            {
                string normalized = value?.Trim() ?? string.Empty;
                if (string.Equals(_settingsForegroundVolumeStepPercentDraft, normalized, StringComparison.Ordinal))
                    return;

                _settingsForegroundVolumeStepPercentDraft = normalized;
                OnPropertyChanged(nameof(SettingsForegroundVolumeStepPercentDraft));
            }
        }

        public string SettingsListenMonitorOutputDeviceIdDraft
        {
            get => _settingsListenMonitorOutputDeviceIdDraft;
            set
            {
                string normalizedId = value?.Trim() ?? string.Empty;
                CycleDevice? option = string.IsNullOrWhiteSpace(normalizedId)
                    ? null
                    : SettingsListenMonitorOutputDevices.FirstOrDefault(device =>
                        string.Equals(device.Id, normalizedId, StringComparison.OrdinalIgnoreCase));
                SetSettingsListenMonitorOutputDraft(normalizedId, option?.Name, option?.StableId);
            }
        }

        private void DetachOwnedEventHandlers()
        {
            foreach ((HotkeyViewModel Draft, PropertyChangedEventHandler Handler) in _hotkeyDraftHandlers)
            {
                Draft.PropertyChanged -= Handler;
            }

            _hotkeyDraftHandlers.Clear();

            OutputCycleDevices.CollectionChanged -= OnOutputCycleDevicesCollectionChanged;
            InputCycleDevices.CollectionChanged -= OnInputCycleDevicesCollectionChanged;
            Routines.CollectionChanged -= OnRoutinesCollectionChanged;
            DetachRoutinePropertyHandlers();

            _routineLastRunRefreshTimer.Stop();
            _routineLastRunRefreshTimer.Tick -= OnRoutineLastRunRefreshTimerTick;
        }

        public bool OutputHotkeyHasConflict => Hotkey.HasWarning;

        public bool OutputReverseHotkeyHasConflict => OutputReverseHotkey.HasWarning;

        public bool InputHotkeyHasConflict => InputHotkey.HasWarning;

        public bool InputReverseHotkeyHasConflict => InputReverseHotkey.HasWarning;

        public bool SettingsToggleAppVisibilityHotkeyHasConflict => SettingsToggleAppVisibilityHotkeyDraftCapture.HasWarning;
        public bool SettingsShowAudioStatusHotkeyHasConflict => SettingsShowAudioStatusHotkeyDraftCapture.HasWarning;
        public bool SettingsQuickDevicePickerHotkeyHasConflict => SettingsQuickDevicePickerHotkeyDraftCapture.HasWarning;
        public bool SettingsVolumeMixerHotkeyHasConflict => SettingsVolumeMixerHotkeyDraftCapture.HasWarning;

        public bool SettingsShowCurrentTrackHotkeyHasConflict => SettingsShowCurrentTrackHotkeyDraftCapture.HasWarning;

        public bool SettingsPlayPauseHotkeyHasConflict => SettingsPlayPauseHotkeyDraftCapture.HasWarning;

        public bool SettingsNextTrackHotkeyHasConflict => SettingsNextTrackHotkeyDraftCapture.HasWarning;

        public bool SettingsPreviousTrackHotkeyHasConflict => SettingsPreviousTrackHotkeyDraftCapture.HasWarning;
        public bool SettingsSeekForwardHotkeyHasConflict => SettingsSeekForwardHotkeyDraftCapture.HasWarning;
        public bool SettingsSeekBackwardHotkeyHasConflict => SettingsSeekBackwardHotkeyDraftCapture.HasWarning;

        public bool SettingsMuteMicHotkeyHasConflict => SettingsMuteMicHotkeyDraftCapture.HasWarning;

        public bool SettingsMuteSoundHotkeyHasConflict => SettingsMuteSoundHotkeyDraftCapture.HasWarning;

        public bool SettingsDeafenHotkeyHasConflict => SettingsDeafenHotkeyDraftCapture.HasWarning;

        public bool SettingsListenToInputHotkeyHasConflict => SettingsListenToInputHotkeyDraftCapture.HasWarning;

        public bool SettingsMasterVolumeUpHotkeyHasConflict => SettingsMasterVolumeUpHotkeyDraftCapture.HasWarning;

        public bool SettingsMasterVolumeDownHotkeyHasConflict => SettingsMasterVolumeDownHotkeyDraftCapture.HasWarning;

        public bool SettingsMicVolumeUpHotkeyHasConflict => SettingsMicVolumeUpHotkeyDraftCapture.HasWarning;

        public bool SettingsForegroundVolumeUpHotkeyHasConflict => SettingsForegroundVolumeUpHotkeyDraftCapture.HasWarning;
        public bool SettingsForegroundVolumeDownHotkeyHasConflict => SettingsForegroundVolumeDownHotkeyDraftCapture.HasWarning;
        public bool SettingsForegroundMuteHotkeyHasConflict => SettingsForegroundMuteHotkeyDraftCapture.HasWarning;
        public bool SettingsPushToTalkHotkeyHasConflict => SettingsPushToTalkHotkeyDraftCapture.HasWarning;
        public bool SettingsHoldToMuteHotkeyHasConflict => SettingsHoldToMuteHotkeyDraftCapture.HasWarning;
        public bool SettingsMicVolumeDownHotkeyHasConflict => SettingsMicVolumeDownHotkeyDraftCapture.HasWarning;

        public bool SettingsOutputRoleMultimediaDraft
        {
            get => _settingsOutputRoleMultimediaDraft;
            set
            {
                if (_settingsOutputRoleMultimediaDraft == value)
                    return;

                _settingsOutputRoleMultimediaDraft = value;
                OnPropertyChanged(nameof(SettingsOutputRoleMultimediaDraft));
            }
        }

        public bool SettingsOutputRoleCommunicationsDraft
        {
            get => _settingsOutputRoleCommunicationsDraft;
            set
            {
                if (_settingsOutputRoleCommunicationsDraft == value)
                    return;

                _settingsOutputRoleCommunicationsDraft = value;
                OnPropertyChanged(nameof(SettingsOutputRoleCommunicationsDraft));
            }
        }

        public bool SettingsOutputRoleConsoleDraft
        {
            get => _settingsOutputRoleConsoleDraft;
            set
            {
                if (_settingsOutputRoleConsoleDraft == value)
                    return;

                _settingsOutputRoleConsoleDraft = value;
                OnPropertyChanged(nameof(SettingsOutputRoleConsoleDraft));
            }
        }

        public bool SettingsInputRoleMultimediaDraft
        {
            get => _settingsInputRoleMultimediaDraft;
            set
            {
                if (_settingsInputRoleMultimediaDraft == value)
                    return;

                _settingsInputRoleMultimediaDraft = value;
                OnPropertyChanged(nameof(SettingsInputRoleMultimediaDraft));
            }
        }

        public bool SettingsInputRoleCommunicationsDraft
        {
            get => _settingsInputRoleCommunicationsDraft;
            set
            {
                if (_settingsInputRoleCommunicationsDraft == value)
                    return;

                _settingsInputRoleCommunicationsDraft = value;
                OnPropertyChanged(nameof(SettingsInputRoleCommunicationsDraft));
            }
        }

        public bool SettingsInputRoleConsoleDraft
        {
            get => _settingsInputRoleConsoleDraft;
            set
            {
                if (_settingsInputRoleConsoleDraft == value)
                    return;

                _settingsInputRoleConsoleDraft = value;
                OnPropertyChanged(nameof(SettingsInputRoleConsoleDraft));
            }
        }

        public OverlayPosition SettingsOverlayPositionDraft
        {
            get => _settingsOverlayPositionDraft;
            set
            {
                if (_settingsOverlayPositionDraft == value)
                    return;

                _settingsOverlayPositionDraft = value;
                OnPropertyChanged(nameof(SettingsOverlayPositionDraft));
            }
        }

        public string SettingsOverlayDurationSecondsDraft
        {
            get => _settingsOverlayDurationSecondsDraft;
            set
            {
                string normalized = value?.Trim() ?? string.Empty;
                if (string.Equals(_settingsOverlayDurationSecondsDraft, normalized, StringComparison.Ordinal))
                    return;

                _settingsOverlayDurationSecondsDraft = normalized;
                OnPropertyChanged(nameof(SettingsOverlayDurationSecondsDraft));
            }
        }

        public bool IsRoutinesTabActive => SelectedSettingsTabIndex == 2;
        public bool IsSettingsTabActive => SelectedSettingsTabIndex == 3;
        public bool IsDeviceTabsActive => SelectedSettingsTabIndex is 0 or 1;
        public bool IsEditorTabsActive => IsDeviceTabsActive;

        public bool IsApplyingSettings
        {
            get => _isApplyingSettings;
            private set
            {
                if (_isApplyingSettings == value)
                    return;

                _isApplyingSettings = value;
                OnPropertyChanged(nameof(IsApplyingSettings));
            }
        }

        public bool OutputHotkeysEnabled
        {
            get => _outputHotkeysEnabledBackingField;
            set
            {
                if (_outputHotkeysEnabledBackingField == value)
                    return;

                bool previousEnabled = _outputHotkeysEnabledBackingField;
                if (!_isInitializing && Volatile.Read(ref _autoSaveSuppressionCount) == 0) _outputHotkeysEnabledEditRevision++;
                _outputHotkeysEnabledBackingField = value;
                OnPropertyChanged(nameof(OutputHotkeysEnabled));
                ApplySwitchHotkeyRegistrationFromCurrentUiState(output: true, previousEnabled);
            }
        }

        public bool InputHotkeysEnabled
        {
            get => _inputHotkeysEnabledBackingField;
            set
            {
                if (_inputHotkeysEnabledBackingField == value)
                    return;

                bool previousEnabled = _inputHotkeysEnabledBackingField;
                if (!_isInitializing && Volatile.Read(ref _autoSaveSuppressionCount) == 0) _inputHotkeysEnabledEditRevision++;
                _inputHotkeysEnabledBackingField = value;
                OnPropertyChanged(nameof(InputHotkeysEnabled));
                ApplySwitchHotkeyRegistrationFromCurrentUiState(output: false, previousEnabled);
            }
        }

        private AppTheme _themeBackingField;
        public AppTheme Theme
        {
            get => _themeBackingField;
            set
            {
                if (_themeBackingField == value) return;
                if (!_isInitializing && Volatile.Read(ref _autoSaveSuppressionCount) == 0)
                {
                    Interlocked.Increment(ref _themeEditRevision);
                }
                _themeBackingField = value;
                OnPropertyChanged(nameof(Theme));
                SyncMirroredSettingsDraftsFromLiveState(theme: value);

                Application? application = Application.Current;
                if (application == null)
                {
                    return;
                }

                WindowThemeResolver.ApplyApplicationTheme(value);
            }
        }

        public IEnumerable<AppTheme> AvailableThemes => _availableThemes;
        public IEnumerable<LogLevel> AvailableLogLevels => _availableLogLevels;
        public IEnumerable<DeviceReferenceFileMode> AvailableDeviceReferenceFileModes => _availableDeviceReferenceFileModes;
        public IEnumerable<StartupTrayBehavior> AvailableStartupTrayBehaviors => _availableStartupTrayBehaviors;
        public IEnumerable<CloseButtonBehavior> AvailableCloseButtonBehaviors => _availableCloseButtonBehaviors;
        public IEnumerable<MinimizeButtonBehavior> AvailableMinimizeButtonBehaviors => _availableMinimizeButtonBehaviors;
        public IEnumerable<TrayLeftClickAction> AvailableTrayLeftClickActions => _availableTrayLeftClickActions;
        public IEnumerable<OverlayMonitorMode> AvailableOverlayMonitorModes => _availableOverlayMonitorModes;

        public bool IsSaving
        {
            get => _isSaving;
            private set
            {
                if (_isSaving == value) return;
                _isSaving = value;
                OnPropertyChanged(nameof(IsSaving));
            }
        }

        private volatile bool _isSaving;

        public ICommand RefreshDevicesCommand { get; }
        public ICommand SaveSettingsCommand { get; }
        public ICommand SaveCurrentContextCommand { get; }
        public ICommand ApplySettingsCommand { get; }
        public ICommand ImportSettingsCommand { get; }
        public ICommand ExportSettingsCommand { get; }
        public ICommand ResetPerAppAudioRoutingCommand { get; }
        public ICommand ShowCommand { get; }
        public ICommand MinimizeCommand { get; }
        public ICommand ExitCommand { get; }
        public ICommand TaskbarMediaCommand { get; }
        public ICommand ResetToDefaultsCommand { get; }
        public ICommand AddOutputCycleDeviceCommand { get; }
        public ICommand RemoveOutputCycleDeviceCommand { get; }
        public ICommand MoveOutputCycleDeviceUpCommand { get; }
        public ICommand MoveOutputCycleDeviceDownCommand { get; }
        public ICommand ReorderOutputCycleDevicesCommand { get; }
        public ICommand ManageListCommand { get; }
        public ICommand AddInputCycleDeviceCommand { get; }
        public ICommand RemoveInputCycleDeviceCommand { get; }
        public ICommand MoveInputCycleDeviceUpCommand { get; }
        public ICommand MoveInputCycleDeviceDownCommand { get; }
        public ICommand ReorderInputCycleDevicesCommand { get; }
        public ICommand AddRoutineCommand { get; }
        public ICommand EditRoutineCommand { get; }
        public ICommand RunSelectedRoutineCommand { get; }
        public ICommand DuplicateRoutineCommand { get; }
        public ICommand CopyRoutineCommand { get; }
        public ICommand RemoveRoutineCommand { get; }
        public ICommand MoveRoutineUpCommand { get; }
        public ICommand MoveRoutineDownCommand { get; }
        public ICommand ReorderRoutinesCommand { get; }
        public ICommand EnableSelectedRoutinesCommand { get; }
        public ICommand DisableSelectedRoutinesCommand { get; }
        public ICommand SaveRoutinesCommand { get; }
        public ICommand NextSettingsTabCommand { get; }
        public ICommand PreviousSettingsTabCommand { get; }
        public ICommand SelectSettingsTabCommand { get; }

        private bool _isOpeningUpdater;
        public bool IsOpeningUpdater => _isOpeningUpdater;

        internal void SetOpeningUpdater(bool opening)
        {
            if (_isOpeningUpdater == opening) return;
            _isOpeningUpdater = opening;
            OnPropertyChanged(nameof(IsOpeningUpdater));
        }

        private Settings? _cachedSettings;
        private readonly List<CycleDevice> _outputDevices = [];
        private int _selectedAvailableOutputIndex = -1;
        private int _selectedOutputCycleIndex = -1;
        private readonly List<CycleDevice> _inputDevices = [];
        private int _selectedAvailableInputIndex = -1;
        private int _selectedInputCycleIndex = -1;
        private long _suppressHotplugOutputConnectedUntilUtcTicks;
        private long _suppressHotplugInputConnectedUntilUtcTicks;
        private int _selectedSettingsTabIndex;
        private readonly AppTheme[] _availableThemes = Enum.GetValues<AppTheme>();
        private readonly LogLevel[] _availableLogLevels = Enum.GetValues<LogLevel>();
        private readonly OverlayPosition[] _availableOverlayPositions = Enum.GetValues<OverlayPosition>();
        private readonly DeviceReferenceFileMode[] _availableDeviceReferenceFileModes = Enum.GetValues<DeviceReferenceFileMode>();
        private readonly StartupTrayBehavior[] _availableStartupTrayBehaviors = Enum.GetValues<StartupTrayBehavior>();
        private readonly CloseButtonBehavior[] _availableCloseButtonBehaviors = Enum.GetValues<CloseButtonBehavior>();
        private readonly MinimizeButtonBehavior[] _availableMinimizeButtonBehaviors = Enum.GetValues<MinimizeButtonBehavior>();
        private readonly TrayLeftClickAction[] _availableTrayLeftClickActions = Enum.GetValues<TrayLeftClickAction>();
        private readonly OverlayMonitorMode[] _availableOverlayMonitorModes = Enum.GetValues<OverlayMonitorMode>();

        public Task RefreshDevicesForHotplugAsync()
        {
            return RefreshDevicesAsync(
                promptOnPotentialOverwrite: false,
                refreshMixerWhenWindowHidden: false,
                checkSettingsFileChanges: false);
        }

        internal SessionCreatedMixerRefreshDrainResult DrainPendingMixerRefreshSignals(MixerRefreshTarget requestedTarget)
        {
            if (requestedTarget == MixerRefreshTarget.Output)
            {
                int outputTargetSignals = Interlocked.Exchange(ref _pendingOutputSessionCreatedSignals, 0)
                    + Interlocked.Exchange(ref _pendingOutputSessionLifecycleSignals, 0)
                    + Interlocked.Exchange(ref _pendingShowWindowMixerRefreshSignals, 0);
                return new SessionCreatedMixerRefreshDrainResult(outputTargetSignals, MixerRefreshTarget.Output);
            }

            if (requestedTarget == MixerRefreshTarget.Input)
            {
                int inputTargetSignals = Interlocked.Exchange(ref _pendingInputSessionCreatedSignals, 0)
                    + Interlocked.Exchange(ref _pendingInputSessionLifecycleSignals, 0)
                    + Interlocked.Exchange(ref _pendingShowWindowMixerRefreshSignals, 0);
                return new SessionCreatedMixerRefreshDrainResult(inputTargetSignals, MixerRefreshTarget.Input);
            }

            int outputSignals = Interlocked.Exchange(ref _pendingOutputSessionCreatedSignals, 0)
                + Interlocked.Exchange(ref _pendingOutputSessionLifecycleSignals, 0);
            int inputSignals = Interlocked.Exchange(ref _pendingInputSessionCreatedSignals, 0)
                + Interlocked.Exchange(ref _pendingInputSessionLifecycleSignals, 0);
            int showWindowSignals = Interlocked.Exchange(ref _pendingShowWindowMixerRefreshSignals, 0);
            int totalSignals = outputSignals + inputSignals + showWindowSignals;

            MixerRefreshTarget target = showWindowSignals > 0 || (outputSignals > 0 && inputSignals > 0)
                ? MixerRefreshTarget.Both
                : outputSignals > 0
                    ? MixerRefreshTarget.Output
                    : inputSignals > 0
                        ? MixerRefreshTarget.Input
                        : MixerRefreshTarget.Both;

            return new SessionCreatedMixerRefreshDrainResult(totalSignals, target);
        }

        internal static int DrainPendingMixerRefreshSignals(
            ref int pendingSessionCreatedSignals,
            ref int pendingSessionLifecycleSignals,
            ref int pendingShowWindowMixerRefreshSignals)
        {
            int totalSignals = 0;
            totalSignals += Interlocked.Exchange(ref pendingSessionCreatedSignals, 0);
            totalSignals += Interlocked.Exchange(ref pendingSessionLifecycleSignals, 0);
            totalSignals += Interlocked.Exchange(ref pendingShowWindowMixerRefreshSignals, 0);
            return totalSignals;
        }
    }
}
