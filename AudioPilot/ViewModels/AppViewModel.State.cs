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
        private bool _isApplyingSettings;
        private bool _outputHotkeysEnabledBackingField = true;
        private bool _inputHotkeysEnabledBackingField = true;
        private long _outputHotkeysEnabledEditRevision;
        private long _inputHotkeysEnabledEditRevision;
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

        internal Task<MuteStateApplyOutcome> ChangeMuteStateAsync(Action change, string source = "hotkey")
        {
            long revision = _muteIntentRevision;
            string previous = _muteRequestSource;
            string? previousAction = _muteRequestAction;
            try { _muteRequestSource = source; _muteRequestAction = null; change(); }
            finally { _muteRequestSource = previous; _muteRequestAction = previousAction; }
            return revision != _muteIntentRevision && _lastMuteStateApplyTask != null
                ? _lastMuteStateApplyTask : Task.FromResult(default(MuteStateApplyOutcome));
        }

        private string GetSettingsPath() => _settings.GetSettingsPath();

        internal event Action<bool>? MicrophoneMuteChangeRequested;
        internal event Action<bool>? PushToTalkModeChanged;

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
                    (bool IsPlaybackMuted, bool IsMicrophoneMuted)? inlineReconciledStates = null;
                    bool inlineReconcileSkippedForRevision = false;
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
                            try
                            {
                                var capture = request.Context == nameof(MuteSound) && !request.PreviousDeafen
                                    && request.Source is "hotkey" or "tray" ? new MuteEditCapture() : null;
                                playbackResult = _audio.SetPlaybackMute(request.MutePlayback, capture);
                                if (playbackResult.FullySucceeded && !shutdownToken.IsCancellationRequested &&
                                    Interlocked.Read(ref _muteStateRevision) == request.Revision)
                                    capture?.Commit(_audio.RecentChanges, AudioEditKind.OutputMute,
                                        request.Source == "tray" ? AudioEditSource.Tray : AudioEditSource.Shortcut);
                            }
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

                            if (!shutdownToken.IsCancellationRequested)
                            {
                                if (Interlocked.Read(ref _muteStateRevision) != request.Revision)
                                {
                                    inlineReconcileSkippedForRevision = true;
                                }
                                else
                                {
                                    try
                                    {
                                        inlineReconciledStates = ReadAuthoritativeMuteStates($"mute-apply:{request.Context}");
                                    }
                                    catch
                                    {
                                        // Fall back to TryReconcileMuteStateAfterApplyAsync with its delayed retry.
                                    }
                                }
                            }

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

                    bool reconciled;
                    if (inlineReconcileSkippedForRevision)
                    {
                        reconciled = true;
                    }
                    else if (inlineReconciledStates is not null)
                    {
                        reconciled = true;
                    }
                    else
                    {
                        reconciled = await TryReconcileMuteStateAfterApplyAsync(request, shutdownToken);
                    }

                    await InvokeOnDispatcherAsync(() =>
                    {
                        if (inlineReconciledStates is { } authoritative && _muteStateRevision == request.Revision)
                        {
                            ApplyAuthoritativeMuteFlags(
                                authoritative.IsPlaybackMuted,
                                authoritative.IsMicrophoneMuted,
                                $"mute-apply:{request.Context}");
                        }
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

        public bool IsAutoSaveActive => IsPersistedAutoSaveEnabled();

        public bool IsAutoSavePendingActivation =>
            SettingsAutoSaveEnabledDraft && !IsPersistedAutoSaveEnabled();

        public bool ShowAutoSaveActiveBadge =>
            IsAutoSaveActive && SettingsAutoSaveEnabledDraft && SettingsTabSaveState != TabSaveState.NotSaved;

        public bool IsSettingsAutoSaveBlockedByProblem =>
            IsAutoSaveActive && SettingsAutoSaveEnabledDraft && SettingsTabSaveState == TabSaveState.NotSaved;

        private void DetachOwnedEventHandlers()
        {
            SettingsEditor.PropertyChanged -= OnSettingsEditorPropertyChanged;
            SettingsEditor.ErrorsChanged -= OnSettingsEditorErrorsChanged;
            SettingsEditor.DetachOwnedEventHandlers();

            OutputCycleDevices.CollectionChanged -= OnOutputCycleDevicesCollectionChanged;
            InputCycleDevices.CollectionChanged -= OnInputCycleDevicesCollectionChanged;
            Routines.CollectionChanged -= OnRoutinesCollectionChanged;
            DetachRoutinePropertyHandlers();

            _routineLastRunRefreshTimer.Stop();
            _routineLastRunRefreshTimer.Tick -= OnRoutineLastRunRefreshTimerTick;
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
                if (!_isInitializing) RefreshHotkeyConflictIndicators();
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
                if (!_isInitializing) RefreshHotkeyConflictIndicators();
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
        private long _suppressHotplugOutputConnectedUntilMs;
        private long _suppressHotplugInputConnectedUntilMs;
        private int _selectedSettingsTabIndex;

        public async Task RefreshDevicesForHotplugAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await RefreshDevicesAsync(
                RefreshOrigin.Hotplug,
                waitForRerun: cancellationToken.CanBeCanceled ? cancellationToken : ShutdownToken);
            if (!_isCleaningUp && !IsRuntimeShutdownRequested && (_audio.HasOutputPolicies || _audio.HasPendingStereoRecenter))
            {
                RunBackgroundWork(
                    token => ComThreadingHelper.RunOnCoreAudioThreadAsync(() => _audio.TryClampActiveOutputDevicesToCaps("hotplug:output-policy"), token),
                    "clamp-output-volume-caps",
                    coalescingKey: "clamp-output-volume-caps");
            }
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
