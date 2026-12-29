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
        private bool _muteInputBackingField;
        private bool _muteOutputBackingField;
        private long _muteStateRevision;
        private long _muteIntentRevision;
        private readonly Lock _muteApplyLock = new();
        private PendingMuteStateApply? _pendingMuteStateApply;
        private readonly Queue<PendingMuteStateApply> _muteBarriers = new();
        private bool _hasScopeObservation;
        internal ScopeMute OutputMuteState { get; private set; }
        internal ScopeMute InputMuteState { get; private set; }
        public bool IsOutputPartiallyMuted => OutputMuteState == ScopeMute.Partial;
        public bool IsInputPartiallyMuted => InputMuteState == ScopeMute.Partial;
        public bool IsOutputMuteUnavailable => _hasScopeObservation && OutputMuteState == ScopeMute.Unavailable;
        public bool IsInputMuteUnavailable => _hasScopeObservation && InputMuteState == ScopeMute.Unavailable;
        public bool DeafenPartial => Deafen && _hasScopeObservation &&
            (OutputMuteState != ScopeMute.Muted || InputMuteState != ScopeMute.Muted);
        private bool _muteApplyProcessorRunning;
        private Task<MuteStateApplyOutcome>? _lastMuteStateApplyTask;
        private string? _lastMuteContext;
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
        private static readonly string[] MuteStatePropertyNames = [nameof(Deafen), nameof(MuteInput), nameof(MuteOutput)];

        private readonly record struct PendingMuteStateApply(
            long Revision,
            bool? MuteMicrophone,
            bool? MutePlayback,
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

        private volatile bool _pushToTalkOwnsInput;
        public bool PushToTalkOwnsInput
        {
            get => _pushToTalkOwnsInput;
            internal set
            {
                if (_pushToTalkOwnsInput == value) return;
                _pushToTalkOwnsInput = value;
                OnPropertyChanged(nameof(PushToTalkOwnsInput));
            }
        }

        internal event Action<bool>? MicrophoneMuteChangeRequested;
        internal event Action<bool>? DeafenChangeRequested;
        internal event Action<bool>? PushToTalkModeChanged;

        public bool Deafen
        {
            get => _deafenBackingField;
            set
            {
                if (_deafenBackingField == value) return;

                MuteStateChangePlan plan = AppMuteStateCoordinator.ResolveDeafenChange(value);
                bool previousDeafen = _deafenBackingField;
                bool previousMuteInput = _muteInputBackingField;
                bool previousMuteOutput = _muteOutputBackingField;
                long operationRevision = ++_muteStateRevision;
                ++_muteIntentRevision;

                _deafenBackingField = plan.NewDeafen;
                _muteInputBackingField = plan.NewMuteInput;
                _muteOutputBackingField = plan.NewMuteOutput;
                DeafenChangeRequested?.Invoke(value);
                if (value) ApplyEndpointMuteStateToInitializedMixers(true, true);
                OnPropertyChanged(nameof(DeafenPartial));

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
                    previousMuteInput,
                    previousMuteOutput,
                    nameof(Deafen)));
            }
        }

        public bool MuteInput
        {
            get => _muteInputBackingField;
            set
            {
                if (PushToTalkOwnsInput || _deafenBackingField || (_muteInputBackingField == value && !NeedsMuteVerification(nameof(MuteInput)))) return;
                MuteStateChangePlan plan = AppMuteStateCoordinator.ResolveMuteInputChange(value, _deafenBackingField, _muteOutputBackingField);
                MicrophoneMuteChangeRequested?.Invoke(plan.DeviceMuteMicrophone);
                bool previousDeafen = _deafenBackingField;
                bool previousMuteInput = _muteInputBackingField;
                bool previousMuteOutput = _muteOutputBackingField;
                long operationRevision = ++_muteStateRevision;
                ++_muteIntentRevision;

                _deafenBackingField = plan.NewDeafen;
                _muteInputBackingField = plan.NewMuteInput;
                _muteOutputBackingField = plan.NewMuteOutput;
                ApplyEndpointMuteStateToInitializedMixers(null, plan.DeviceMuteMicrophone);

                _logger.Trace("AppViewModel", () => plan.LogMessage);
                foreach (string propertyName in plan.PropertyNamesToNotify)
                {
                    OnPropertyChanged(propertyName);
                }

                QueueMuteStateApply(new PendingMuteStateApply(
                    operationRevision,
                    plan.DeviceMuteMicrophone,
                    null,
                    previousDeafen,
                    previousMuteInput,
                    previousMuteOutput,
                    nameof(MuteInput)));
            }
        }

        public bool MuteOutput
        {
            get => _muteOutputBackingField;
            set
            {
                if (_deafenBackingField || (_muteOutputBackingField == value && !NeedsMuteVerification(nameof(MuteOutput)))) return;
                MuteStateChangePlan plan = AppMuteStateCoordinator.ResolveMuteOutputChange(value, _deafenBackingField, _muteInputBackingField);
                bool previousDeafen = _deafenBackingField;
                bool previousMuteInput = _muteInputBackingField;
                bool previousMuteOutput = _muteOutputBackingField;
                long operationRevision = ++_muteStateRevision;
                ++_muteIntentRevision;

                _deafenBackingField = plan.NewDeafen;
                _muteInputBackingField = plan.NewMuteInput;
                _muteOutputBackingField = plan.NewMuteOutput;
                ApplyEndpointMuteStateToInitializedMixers(plan.DeviceMutePlayback, null);

                _logger.Trace("AppViewModel", () => plan.LogMessage);
                foreach (string propertyName in plan.PropertyNamesToNotify)
                {
                    OnPropertyChanged(propertyName);
                }

                QueueMuteStateApply(new PendingMuteStateApply(
                    operationRevision,
                    null,
                    plan.DeviceMutePlayback,
                    previousDeafen,
                    previousMuteInput,
                    previousMuteOutput,
                    nameof(MuteOutput)));
            }
        }

        // Explicit CLI on/off must still verify Windows if the last observation is stale.
        private bool NeedsMuteVerification(string context) => _muteRequestSource == "cli" &&
            (_lastMuteContext != context || _lastMuteStateApplyTask is not { IsCompleted: false });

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
            _lastMuteContext = request.Context;
            lock (_muteApplyLock)
            {
                // A toggle and an explicit command for different devices must retain
                // their own source, interpretation and undo policy.
                if (_pendingMuteStateApply is { } barrier && (request.Context != barrier.Context ||
                    IsExplicitMute(request) != IsExplicitMute(barrier)))
                    _muteBarriers.Enqueue(barrier);
                else if (_pendingMuteStateApply is { } pending)
                {
                    request = request with
                    {
                        PreviousDeafen = pending.PreviousDeafen,
                        PreviousMuteMicrophone = pending.PreviousMuteMicrophone,
                        PreviousMutePlayback = pending.PreviousMutePlayback,
                    };
                    pending.Completion?.TrySetResult(default);
                }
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

        private void CancelQueuedMutes()
        {
            while (_muteBarriers.TryDequeue(out var barrier)) barrier.Completion?.TrySetResult(default);
            _pendingMuteStateApply?.Completion?.TrySetResult(default);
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

                        if (!_muteBarriers.TryDequeue(out request))
                        {
                            request = pendingRequest;
                            _pendingMuteStateApply = null;
                        }
                        activeRequest = request;
                    }

                    using var traceContext = OperationTrace.Attach(request.TraceId);
                    MuteOperationResult result = default;
                    bool applyThrew = false;
                    bool applyFailed = false;
                    bool changedEndpointSucceeded = false;
                    bool alreadyApplied = false;
                    bool deafenCommand = request.Context == nameof(Deafen);
                    bool requireMicrophone = request.MuteMicrophone.HasValue;
                    bool requirePlayback = request.MutePlayback.HasValue;
                    (MuteObservation Output, MuteObservation Input)? inlineReconciledStates = null;
                    bool inlineReconcileSkippedForRevision = false;
                    try
                    {
                        result = await ComThreadingHelper.RunOnCoreAudioThreadAsync(() =>
                        {
                            MuteOperationResult microphoneResult = default;
                            MuteOperationResult playbackResult = default;
                            try
                            {
                                if (request.MuteMicrophone is bool muteInput)
                                {
                                    if (deafenCommand) microphoneResult = _audio.ApplyDeafen(false, muteInput);
                                    else if (!PushToTalkOwnsInput)
                                    {
                                        microphoneResult = ApplyMuteIntent(request, false, ref muteInput, null, out alreadyApplied);
                                        request = request with { MuteMicrophone = muteInput };
                                    }
                                }
                            }
                            catch (Exception ex)
                            {
                                applyThrew = true;
                                _logger.Error("AppViewModel", "microphone-mute-apply-failed", request.Context, ex);
                            }
                            shutdownToken.ThrowIfCancellationRequested();
                            try
                            {
                                var capture = request.Context == nameof(MuteOutput) && !request.PreviousDeafen
                                    && request.Source is "hotkey" or "tray" ? new MuteEditCapture() : null;
                                if (request.MutePlayback is bool muteOutput)
                                {
                                    if (deafenCommand) playbackResult = _audio.ApplyDeafen(true, muteOutput);
                                    else
                                    {
                                        playbackResult = ApplyMuteIntent(request, true, ref muteOutput, capture, out alreadyApplied);
                                        request = request with { MutePlayback = muteOutput };
                                    }
                                }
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
                            applyFailed = !alreadyApplied && ((requireMicrophone && microphoneResult.HasFailures)
                                || (requirePlayback && playbackResult.HasFailures));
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
                                        inlineReconciledStates = ReadMuteStatesAfterApply(request);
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
                            ApplyMuteObservations(
                                authoritative.Output,
                                authoritative.Input,
                                $"mute-apply:{request.Context}");
                        }
                        bool current = _muteIntentRevision == request.IntentRevision && !shutdownToken.IsCancellationRequested && !_isCleaningUp;
                        if (!reconciled && (applyThrew || result.SucceededEndpointCount == 0) && !deafenCommand)
                            RollbackMuteStateIfCurrent(request.Revision, request.PreviousDeafen,
                                request.PreviousMuteMicrophone, request.PreviousMutePlayback, MuteStatePropertyNames);
                        bool matches = deafenCommand
                            ? Deafen == request.MutePlayback && !DeafenPartial
                            : (!requireMicrophone || Matches(InputMuteState, request.MuteMicrophone))
                                && (!requirePlayback || Matches(OutputMuteState, request.MutePlayback));
                        bool succeeded = reconciled && !applyThrew && !applyFailed && (alreadyApplied || result.FullySucceeded) && matches;
                        RecordMuteHistory(request, succeeded && current, skipped: !current, !succeeded && changedEndpointSucceeded,
                            alreadyApplied && succeeded && current);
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
                            CancelQueuedMutes();
                            _pendingMuteStateApply = null;
                        }
                        else if (_pendingMuteStateApply != null && !_isCleaningUp)
                        {
                            _muteApplyProcessorRunning = true;
                            if (!TryRunBackgroundWork(ProcessPendingMuteStateAppliesAsync, "MuteStateApplyRecovery"))
                            {
                                CancelQueuedMutes();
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
                    var (isPlaybackMuted, isMicMuted) =
                        await ComThreadingHelper.RunOnCoreAudioThreadAsync(
                            () => ReadMuteStatesAfterApply(request),
                            shutdownToken);

                    await InvokeOnDispatcherAsync(() =>
                    {
                        if (_muteStateRevision == request.Revision)
                        {
                            ApplyMuteObservations(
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

        private static bool Matches(ScopeMute actual, bool? expected) =>
            actual == (expected == true ? ScopeMute.Muted : ScopeMute.Unmuted);

        private static bool IsExplicitMute(PendingMuteStateApply request) =>
            request.Source == "cli" && request.Action?.EndsWith("-toggle", StringComparison.Ordinal) != true;

        private MuteOperationResult ApplyMuteIntent(PendingMuteStateApply request, bool playback, ref bool requested,
            MuteEditCapture? capture, out bool alreadyApplied)
        {
            bool previous = playback ? request.PreviousMutePlayback : request.PreviousMuteMicrophone;
            if (IsExplicitMute(request))
            {
                // A matching cached flag can also represent a partially muted group.
                alreadyApplied = previous == requested && (requested
                    ? _audio.ConfirmExplicitMute(playback)
                    : _audio.ReadScopeMute(playback) == ScopeMute.Unmuted);
                if (alreadyApplied) return default;
                return playback ? _audio.SetPlaybackMute(requested, capture) : _audio.SetMicrophoneMute(requested);
            }
            // Opposite pending toggles cancel without touching any endpoint.
            alreadyApplied = previous == requested;
            return alreadyApplied ? default : _audio.ToggleScopeMute(playback, capture, out requested);
        }

        private (MuteObservation Output, MuteObservation Input) ReadMuteStatesAfterApply(PendingMuteStateApply request)
        {
            var states = ReadAuthoritativeMuteStates();
            if (request.Context == nameof(Deafen)) return states;
            if ((request.MutePlayback.HasValue && states.Output.Muted == null) ||
                (request.MuteMicrophone.HasValue && states.Input.Muted == null))
                throw new InvalidOperationException("The requested mute state is unavailable.");
            return states;
        }

        private (MuteObservation Output, MuteObservation Input) ReadAuthoritativeMuteStates() =>
            (_audio.ReadMuteObservation(true, Deafen), _audio.ReadMuteObservation(false, Deafen));

        private void RollbackMuteStateIfCurrent(
            long operationRevision,
            bool previousDeafen,
            bool previousMuteInput,
            bool previousMuteOutput,
            IReadOnlyList<string> propertyNamesToNotify)
        {
            if (_muteStateRevision != operationRevision)
            {
                return;
            }

            _muteStateRevision++;
            _deafenBackingField = previousDeafen;
            OnPropertyChanged(nameof(DeafenPartial));
            _muteInputBackingField = previousMuteInput;
            _muteOutputBackingField = previousMuteOutput;
            ApplyEndpointMuteStateToInitializedMixers(
                previousDeafen || previousMuteOutput,
                previousDeafen || previousMuteInput);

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
