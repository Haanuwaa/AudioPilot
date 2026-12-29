using System.Diagnostics;
using AudioPilot.Constants;
using AudioPilot.Logging;
using Windows.Media.Control;
using SessionSnapshot = AudioPilot.Services.UI.MediaOverlay.MediaOverlaySessionSnapshot;

namespace AudioPilot.Services.UI.MediaOverlay
{
    internal sealed partial class MediaOverlayEngine
    {
        private readonly MediaOverlayStateStore _state = new();
        private readonly MediaOverlayMetadataReader<GlobalSystemMediaTransportControlsSession, GlobalSystemMediaTransportControlsSessionMediaProperties> _metadataReader = new(
            static session => session.TryGetMediaPropertiesAsync().AsTask(),
            TimeSpan.FromMilliseconds(AppConstants.MediaOverlay.SessionMetadataTimeoutMs));
        private readonly MediaOverlayCommandSnapshotCache _commandSnapshotCache = new();
        private readonly MediaOverlaySessionTrackingCoordinator _sessionTracker;
        private readonly MediaOverlaySourceMemoryFacade _sourceMemory;
        private readonly MediaOverlayPreferredSourceResolver _preferredSourceResolver;
        private readonly MediaOverlayPlayPauseResolver _playPauseResolver;
        private readonly MediaOverlayTrackNavigationRecoveryCoordinator _trackNavigationRecoveryCoordinator;
        private readonly MediaOverlayTimingProfile _timingProfile;
        private readonly Func<string?, long, CancellationToken, Task<SessionSnapshot>>? _currentSnapshotOverride;
        private readonly Func<long, CancellationToken, Task<Dictionary<string, SessionSnapshot>>>? _snapshotsBySourceOverride;
        private readonly Func<long, CancellationToken, Task<List<SessionSnapshot>>>? _sessionSnapshotsOverride;
        private readonly Func<string?, int, long, CancellationToken, Task<MediaEventAssistOutcome>>? _eventWaitOverride;
        private readonly Func<long?>? _navigationEventVersionOverride;
        private readonly Action<MediaOverlayTrackNavigationDiagnostics>? _trackNavigationDiagnosticsSink;
        private readonly Action<MediaOverlayPlayPauseDiagnostics>? _playPauseDiagnosticsSink;
        private readonly Func<DateTimeOffset> _utcNow;
        private readonly bool _usesExternalClock;
        private readonly AsyncLocal<MediaOverlayCommandDiagnosticsCapture?> _activeCommandDiagnosticsCapture = new();
        private readonly AsyncLocal<MediaOverlayCommandObservability?> _activeCommandObservability = new();
        private readonly Lock _eventWaiterLock = new();
        private readonly Dictionary<long, GsmtcEventWaiterRegistration> _eventWaitersByCommandSequence = [];
        public MediaOverlayEngine()
            : this(null, null, null)
        {
        }

        internal MediaOverlayEngine(
            Func<string?, long, CancellationToken, Task<SessionSnapshot>>? currentSnapshotOverride,
            Func<long, CancellationToken, Task<Dictionary<string, SessionSnapshot>>>? snapshotsBySourceOverride,
            Func<long, CancellationToken, Task<List<SessionSnapshot>>>? sessionSnapshotsOverride,
            Func<string?, int, long, CancellationToken, Task<MediaEventAssistOutcome>>? eventWaitOverride = null,
            MediaOverlayTimingProfile? timingProfile = null,
            Action<MediaOverlayTrackNavigationDiagnostics>? trackNavigationDiagnosticsSink = null,
            Action<MediaOverlayPlayPauseDiagnostics>? playPauseDiagnosticsSink = null,
            Func<DateTimeOffset>? utcNow = null,
            Func<long?>? navigationEventVersionOverride = null)
        {
            _currentSnapshotOverride = currentSnapshotOverride;
            _snapshotsBySourceOverride = snapshotsBySourceOverride;
            _sessionSnapshotsOverride = sessionSnapshotsOverride;
            _eventWaitOverride = eventWaitOverride;
            _navigationEventVersionOverride = navigationEventVersionOverride;
            _timingProfile = timingProfile ?? MediaOverlayTimingProfile.Default;
            _trackNavigationDiagnosticsSink = trackNavigationDiagnosticsSink;
            _playPauseDiagnosticsSink = playPauseDiagnosticsSink;
            _usesExternalClock = utcNow != null;
            _utcNow = utcNow ?? (static () => DateTimeOffset.UtcNow);
            _sessionTracker = new MediaOverlaySessionTrackingCoordinator(_state, _utcNow);
            _sourceMemory = new MediaOverlaySourceMemoryFacade(_state);
            _preferredSourceResolver = new MediaOverlayPreferredSourceResolver(
                _sourceMemory.HasRecentSignalForSource,
                new MediaOverlayPreferredSourceTraceLimiter(),
                RecordPreferredSourceObservation);
            _playPauseResolver = new MediaOverlayPlayPauseResolver(
                DelayWithEventAssistOutcomeIfWithinBudgetAsync,
                TryGetTargetedSnapshotAsync,
                _timingProfile,
                _utcNow);
            _trackNavigationRecoveryCoordinator = new MediaOverlayTrackNavigationRecoveryCoordinator(
                new MediaOverlayTrackNavigationRecoveryOperations
                {
                    DelayWithEventAssistIfWithinBudgetAsync = DelayWithEventAssistOutcomeIfWithinBudgetAsync,
                    CaptureCurrentSnapshotAsync = TryGetCurrentSnapshotAsync,
                    CaptureCommandTargetSignalSnapshotAsync = TryGetRawCommandTargetSignalSnapshotAsync,
                    FindChangedAlternateSnapshotAsync = TryFindChangedAlternateSnapshotAsync,
                    EvaluateTrackNavigationStreakDecision = EvaluateTrackNavigationStreakDecision,
                    ResetStreakIfChanged = _sessionTracker.ResetStreakIfChanged,
                    HasRecentSignalForSource = _sourceMemory.HasRecentSignalForSource,
                    HasTrustedTrackNavigationSource = _sourceMemory.HasTrustedTrackNavigationSource,
                    GetBrowserSameSourceCommandSummary = _preferredSourceResolver.GetBrowserSameSourceCommandSummary,
                    HasCommittedBrowserConvergenceForSnapshot = snapshot => _activeCommandObservability.Value?.HasCommittedBrowserConvergenceForSnapshot(snapshot) == true,
                    RecordDiagnostics = RecordTrackNavigationDiagnostics,
                    UtcNow = _utcNow,
                },
                _timingProfile);
        }

        public Task<MediaOverlayResult> SendWithBestEffortOverlayAsync(MediaOverlayCommand command, Func<bool> sendCommand)
        {
            ArgumentNullException.ThrowIfNull(sendCommand);

            return SendWithBestEffortOverlayAsync(command, () => Task.FromResult(sendCommand()));
        }

        public async Task<MediaOverlayResult> SendWithBestEffortOverlayAsync(MediaOverlayCommand command, Func<Task<bool>> sendCommandAsync)
        {
            MediaOverlayCommandResult result = await SendWithDetailedResultAsync(command, sendCommandAsync);
            return result.Overlay;
        }

        internal Task<MediaOverlayCommandResult> SendWithDetailedResultAsync(MediaOverlayCommand command, Func<bool> sendCommand)
        {
            ArgumentNullException.ThrowIfNull(sendCommand);

            return SendWithDetailedResultAsync(command, () => Task.FromResult(sendCommand()));
        }

        internal Task<MediaOverlayCommandResult> SendWithDetailedResultAsync(MediaOverlayCommand command, Func<Task<bool>> sendCommandAsync)
        {
            return SendWithDetailedResultAsync(command, sendCommandAsync, commandTargetSourceProvider: null);
        }

        internal Task<MediaOverlayCommandResult> SendWithDetailedResultAsync(
            MediaOverlayCommand command,
            Func<Task<bool>> sendCommandAsync,
            Func<string?>? commandTargetSourceProvider)
        {
            return SendWithDetailedResultAsync(
                command,
                sendCommandAsync,
                commandTargetSourceProvider,
                CancellationToken.None);
        }

        internal async Task<MediaOverlayCommandResult> SendWithDetailedResultAsync(
            MediaOverlayCommand command,
            Func<Task<bool>> sendCommandAsync,
            Func<string?>? commandTargetSourceProvider,
            CancellationToken cancellationToken,
            Func<MediaKeyHelper.MediaCommandSendOutcome?>? commandOutcomeProvider = null,
            MediaPlayerPreference preference = default)
        {
            ArgumentNullException.ThrowIfNull(sendCommandAsync);

            var capture = new MediaOverlayCommandDiagnosticsCapture { Preference = preference };
            var observability = new MediaOverlayCommandObservability();
            MediaOverlayCommandDiagnosticsCapture? previousCapture = _activeCommandDiagnosticsCapture.Value;
            MediaOverlayCommandObservability? previousObservability = _activeCommandObservability.Value;
            _activeCommandDiagnosticsCapture.Value = capture;
            _activeCommandObservability.Value = observability;

            try
            {
                MediaOverlayResult overlay = await SendWithBestEffortOverlayCoreAsync(
                    command,
                    sendCommandAsync,
                    commandTargetSourceProvider,
                    commandOutcomeProvider,
                    cancellationToken);
                var navigation = capture.TrackNavigationDiagnostics;
                if (navigation is { } measured)
                    navigation = measured with { ElapsedMs = Stopwatch.GetElapsedTime(capture.StartedTimestamp).TotalMilliseconds };
                return MediaOverlayCommandResult.From(
                    command,
                    overlay,
                    navigation,
                    capture.PlayPauseDiagnostics,
                    capture.DiagCodeOverride);
            }
            finally
            {
                _activeCommandDiagnosticsCapture.Value = previousCapture;
                _activeCommandObservability.Value = previousObservability;
            }
        }

        /// <summary>
        /// Resolves feedback within a logical recovery deadline, with slightly later hard cancellation so recovery
        /// can classify its final snapshot instead of racing the cancellation timer.
        /// </summary>
        private async Task<MediaOverlayResult> SendWithBestEffortOverlayCoreAsync(
            MediaOverlayCommand command,
            Func<Task<bool>> sendCommandAsync,
            Func<string?>? commandTargetSourceProvider,
            Func<MediaKeyHelper.MediaCommandSendOutcome?>? commandOutcomeProvider,
            CancellationToken callerCancellationToken)
        {
            ArgumentNullException.ThrowIfNull(sendCommandAsync);

            long commandSequence = _sessionTracker.BeginCommand();
            long commandStartTimestamp = Stopwatch.GetTimestamp();
            string? preferredSourceForCleanup = null;
            bool commandSent = false;

            using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(callerCancellationToken);
            CancellationToken cancellationToken = timeoutCts.Token;

            try
            {
                var (baseline, snapshots) = await CapturePreCommandSnapshotsAsync(commandSequence, callerCancellationToken);
                _sessionTracker.ThrowIfSuperseded(commandSequence, callerCancellationToken);
                DateTimeOffset deadlineUtc = _utcNow().AddMilliseconds(_timingProfile.MaxCaptureDurationMs);
                if (!_usesExternalClock)
                {
                    timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(
                        _timingProfile.MaxCaptureDurationMs + AppConstants.MediaOverlay.CaptureCancellationGraceMs));
                }

                async Task<bool> SendAsync()
                {
                    _sessionTracker.ThrowIfSuperseded(commandSequence, callerCancellationToken);
                    commandSent = await sendCommandAsync().ConfigureAwait(false);
                    return commandSent;
                }

                return command == MediaOverlayCommand.PlayPause
                    ? await ResolvePlayPauseOverlayAsync(
                        command,
                        SendAsync,
                        commandTargetSourceProvider,
                        baseline,
                        snapshots,
                        commandSequence,
                        commandStartTimestamp,
                        deadlineUtc,
                        source => preferredSourceForCleanup = source,
                        cancellationToken)
                    : await ResolveTrackNavigationOverlayAsync(
                        command,
                        SendAsync,
                        commandTargetSourceProvider,
                        commandOutcomeProvider,
                        baseline,
                        snapshots,
                        commandSequence,
                        deadlineUtc,
                        source => preferredSourceForCleanup = source,
                        cancellationToken);
            }
            catch (OperationCanceledException)
            {
                if (commandSent && timeoutCts.IsCancellationRequested && !callerCancellationToken.IsCancellationRequested
                    && _state.IsCommandSequenceCurrent(commandSequence))
                {
                    RecordOverlayTelemetry(MediaOverlayTelemetryEvent.PlainShown, MediaOverlayTelemetryOutcomeClass.None);
                    Logger.Instance?.Debug("MediaOverlayHelper", $"media-overlay-capture-timeout | command={command} commandSent=True confirmation=unconfirmed");
                    SetDetailedDiagCodeOverride("media-overlay-timeout");
                    return MediaOverlayResult.Plain("Media command sent; track information unavailable");
                }
                RecordOverlayTelemetry(MediaOverlayTelemetryEvent.HiddenCanceled, MediaOverlayTelemetryOutcomeClass.None);
                Logger.Instance?.Trace(
                    "MediaOverlayHelper",
                    $"media-overlay-capture-canceled | command={command}",
                    nameof(SendWithBestEffortOverlayAsync));
                SetDetailedDiagCodeOverride("media-overlay-canceled");
                return MediaOverlayResult.Hidden;
            }
            finally
            {
                ClearGsmtcEventWaiter(commandSequence);
                _preferredSourceResolver.ClearCommandState(preferredSourceForCleanup, commandSequence);
                _commandSnapshotCache.Clear(commandSequence);
            }
        }

        /// <summary>Metadata preparation has its own budget so an unavailable player cannot cancel command delivery.</summary>
        private async Task<(SessionSnapshot Baseline, Dictionary<string, SessionSnapshot> Snapshots)> CapturePreCommandSnapshotsAsync(
            long commandSequence, CancellationToken callerCancellationToken)
        {
            using var preparation = CancellationTokenSource.CreateLinkedTokenSource(callerCancellationToken);
            preparation.CancelAfter(Math.Clamp(_timingProfile.MaxCaptureDurationMs, 1, AppConstants.MediaOverlay.SessionMetadataTimeoutMs));
            SessionSnapshot baseline = SessionSnapshot.Empty;
            try
            {
                _sessionTracker.ThrowIfSuperseded(commandSequence, callerCancellationToken);
                if (_currentSnapshotOverride != null || _snapshotsBySourceOverride != null)
                {
                    baseline = await TryGetCurrentSnapshotAsync(commandSequence, preparation.Token);
                    var overrideSnapshots = await TryGetSnapshotsBySourceAsync(commandSequence, preparation.Token);
                    return (baseline, overrideSnapshots);
                }

                // Materialize all SMTC sessions once for this command sequence and derive baseline from
                // the cached snapshots so pre-command prep avoids two sequential TryGetMediaPropertiesAsync passes.
                var snapshots = await TryGetSnapshotsBySourceAsync(commandSequence, preparation.Token);
                _sessionTracker.ThrowIfSuperseded(commandSequence, callerCancellationToken);
                GlobalSystemMediaTransportControlsSessionManager manager = await _commandSnapshotCache.GetManagerAsync(commandSequence, preparation.Token);
                GlobalSystemMediaTransportControlsSession? currentSession = ResolveCommandPlayer(manager);
                if (currentSession != null)
                {
                    if (!_commandSnapshotCache.TryGetMaterializedSnapshot(commandSequence, currentSession, out baseline))
                    {
                        baseline = await TryBuildSnapshotAsync(currentSession, preparation.Token);
                    }

                    if (IsSessionMissing(baseline))
                    {
                        string? currentSourceId = CleanValue(currentSession.SourceAppUserModelId);
                        if (!string.IsNullOrWhiteSpace(currentSourceId))
                        {
                            baseline = await TryResolvePreferredSourceSnapshotAsync(
                                currentSourceId,
                                preferredReferenceSnapshot: null,
                                allowSingleCandidateMetadataChangeFallback: false,
                                commandSequence,
                                preparation.Token);
                        }
                    }
                }
                return (baseline, snapshots);
            }
            catch (OperationCanceledException) when (callerCancellationToken.IsCancellationRequested || !_state.IsCommandSequenceCurrent(commandSequence))
            {
                throw;
            }
            catch (Exception ex)
            {
                _commandSnapshotCache.Clear(commandSequence);
                Logger.Instance?.Debug("MediaOverlayHelper",
                    $"media-overlay-preparation-unavailable | outcome={(preparation.IsCancellationRequested ? "timeout" : "failed")} error={ex.GetType().Name} commandSequence={commandSequence}");
                return (baseline, new Dictionary<string, SessionSnapshot>(StringComparer.OrdinalIgnoreCase));
            }
        }

        /// <summary>
        /// Restricts feedback to the successful command's target when available, so another player's
        /// simultaneous state change cannot confirm the command or replace the target's metadata.
        /// </summary>
        private async Task<MediaOverlayResult> ResolvePlayPauseOverlayAsync(
            MediaOverlayCommand command,
            Func<Task<bool>> sendCommandAsync,
            Func<string?>? commandTargetSourceProvider,
            SessionSnapshot baselinePlayPause,
            Dictionary<string, SessionSnapshot> playPausePreCommandSnapshots,
            long commandSequence,
            long commandStartTimestamp,
            DateTimeOffset deadlineUtc,
            Action<string?> setPreferredSourceForCleanup,
            CancellationToken cancellationToken)
        {
            string playPauseCommandGroupKey = GetCommandGroupKey(command);
            string? playPauseStickySource = _sourceMemory.TryGetStickySource(playPauseCommandGroupKey);
            string? validatedPlayPauseStickySource = MediaOverlaySourceSelector.ValidateStickySourceForPlayPauseSampling(
                playPauseStickySource,
                baselinePlayPause,
                playPausePreCommandSnapshots);
            TryPrewarmGsmtcEventWaiter(commandSequence, cancellationToken);
            if (!await TrySendCommandAsync(sendCommandAsync, command).ConfigureAwait(false))
            {
                SetDetailedDiagCodeOverride("media-command-send-failed");
                return BuildCommandSendFailureResult(command);
            }

            _sessionTracker.ThrowIfSuperseded(commandSequence, cancellationToken);
            _commandSnapshotCache.InvalidateSnapshots(commandSequence);

            string? commandTargetSource = TryResolveCommandTargetSource(
                command,
                commandTargetSourceProvider);
            if (commandTargetSource is not null)
            {
                baselinePlayPause = playPausePreCommandSnapshots.TryGetValue(commandTargetSource, out SessionSnapshot targetBaseline)
                    ? targetBaseline
                    : string.Equals(commandTargetSource, baselinePlayPause.SourceAppUserModelId, StringComparison.OrdinalIgnoreCase)
                        ? baselinePlayPause
                        : SessionSnapshot.Empty with { SourceAppUserModelId = commandTargetSource };
                playPausePreCommandSnapshots = new Dictionary<string, SessionSnapshot>(StringComparer.OrdinalIgnoreCase)
                {
                    [commandTargetSource] = baselinePlayPause,
                };
                validatedPlayPauseStickySource = commandTargetSource;
            }

            Dictionary<string, SessionSnapshot> immediatePostSnapshotsBySource = commandTargetSource is null
                ? await TryGetSnapshotsBySourceAsync(commandSequence, cancellationToken)
                : [with(StringComparer.OrdinalIgnoreCase)];

            if (MediaOverlayPlayPauseResolver.TryResolveChangedPlayPauseSnapshot(
                playPausePreCommandSnapshots,
                immediatePostSnapshotsBySource,
                baselinePlayPause.SourceAppUserModelId,
                validatedPlayPauseStickySource,
                out PlayPauseSnapshotResolution immediatePlayPauseResolution))
            {
                if (!IsSessionMissing(immediatePlayPauseResolution.Snapshot)
                    && !string.IsNullOrWhiteSpace(immediatePlayPauseResolution.Snapshot.SourceAppUserModelId))
                {
                    _sourceMemory.UpdateStickySource(playPauseCommandGroupKey, immediatePlayPauseResolution.Snapshot.SourceAppUserModelId!);
                }

                MediaOverlayResult immediateResolutionResult = MediaOverlayMessageFormatter.BuildPlayPauseMessage(
                    immediatePlayPauseResolution.Snapshot,
                    immediatePlayPauseResolution.Baseline);
                EmitPlayPauseDiagnostics(new MediaOverlayPlayPauseDiagnostics(
                    FinalPath: "changed-by-source-snapshots",
                    Outcome: "changed",
                    UsedEventAssist: false,
                    UsedChangedBySourceSnapshots: true,
                    UsedImmediateCurrentEvidence: false,
                    ReusedBaselineMetadata: false,
                    CommandSequence: commandSequence,
                    ElapsedMs: Stopwatch.GetElapsedTime(commandStartTimestamp).TotalMilliseconds),
                    immediatePlayPauseResolution.Baseline, immediatePlayPauseResolution.Snapshot, immediateResolutionResult);
                RecordOverlayTelemetry(
                    MapTelemetryEvent(immediateResolutionResult),
                    MediaOverlayTelemetryOutcomeClass.DirectChange);
                return immediateResolutionResult;
            }

            string? preferredPlayPauseSource = MediaOverlaySourceSelector.SelectPreferredSourceForPlayPauseSampling(
                baselinePlayPause.SourceAppUserModelId,
                validatedPlayPauseStickySource);
            setPreferredSourceForCleanup(preferredPlayPauseSource);

            SessionSnapshot immediatePostPlayPause =
                commandTargetSource is null
                && _currentSnapshotOverride is null
                && !string.IsNullOrWhiteSpace(preferredPlayPauseSource)
                && immediatePostSnapshotsBySource.TryGetValue(preferredPlayPauseSource, out SessionSnapshot alreadyMaterializedPostPlayPause)
                    ? alreadyMaterializedPostPlayPause
                    : await TryGetTargetedSnapshotAsync(
                        preferredPlayPauseSource,
                        commandSequence,
                        baselinePlayPause,
                        allowSingleCandidateMetadataChangeFallback: true,
                        cancellationToken);
            bool hasOtherSessionContext = playPausePreCommandSnapshots.Count > 0 || immediatePostSnapshotsBySource.Count > 0;
            if (IsSessionMissing(baselinePlayPause) && IsSessionMissing(immediatePostPlayPause) && !hasOtherSessionContext)
            {
                RecordOverlayTelemetry(MediaOverlayTelemetryEvent.NoSession, MediaOverlayTelemetryOutcomeClass.None);
                Logger.Instance?.Debug(
                    "MediaOverlayHelper",
                    "media-overlay-playpause-unavailable | reason=no-session-detected commandSent=True",
                    nameof(SendWithBestEffortOverlayAsync));
                EmitPlayPauseDiagnostics(new MediaOverlayPlayPauseDiagnostics(
                    FinalPath: "no-session-context",
                    Outcome: "no-session",
                    UsedEventAssist: false,
                    UsedChangedBySourceSnapshots: false,
                    UsedImmediateCurrentEvidence: true,
                    ReusedBaselineMetadata: false,
                    CommandSequence: commandSequence,
                    ElapsedMs: Stopwatch.GetElapsedTime(commandStartTimestamp).TotalMilliseconds));
                return MediaOverlayResult.Plain(MediaOverlayMessageFormatter.NoSessionMessage);
            }

            if (!IsSessionMissing(immediatePostPlayPause) && MediaOverlayMessageFormatter.IsSnapshotEvidenceForPlayPause(immediatePostPlayPause, baselinePlayPause))
            {
                MediaOverlayResult immediateResult = MediaOverlayMessageFormatter.BuildPlayPauseMessage(immediatePostPlayPause, baselinePlayPause);
                EmitPlayPauseDiagnostics(new MediaOverlayPlayPauseDiagnostics(
                    FinalPath: "immediate-current-snapshot",
                    Outcome: "changed",
                    UsedEventAssist: false,
                    UsedChangedBySourceSnapshots: false,
                    UsedImmediateCurrentEvidence: true,
                    ReusedBaselineMetadata: false,
                    CommandSequence: commandSequence,
                    ElapsedMs: Stopwatch.GetElapsedTime(commandStartTimestamp).TotalMilliseconds),
                    baselinePlayPause, immediatePostPlayPause, immediateResult);
                RecordOverlayTelemetry(
                    MapTelemetryEvent(immediateResult),
                    MediaOverlayMessageFormatter.HasConfirmedPlayPauseChange(immediatePostPlayPause, baselinePlayPause)
                        ? MediaOverlayTelemetryOutcomeClass.DirectChange : MediaOverlayTelemetryOutcomeClass.None);
                return immediateResult;
            }

            MediaOverlayPlayPauseResolutionResult playPauseResolutionResult = await _playPauseResolver.ResolveSnapshotAsync(
                baselinePlayPause,
                playPausePreCommandSnapshots,
                validatedPlayPauseStickySource,
                preferredPlayPauseSource,
                commandSequence,
                deadlineUtc,
                cancellationToken);
            PlayPauseSnapshotResolution resolvedPlayPause = playPauseResolutionResult.Resolution;

            if (!IsSessionMissing(resolvedPlayPause.Snapshot) && !string.IsNullOrWhiteSpace(resolvedPlayPause.Snapshot.SourceAppUserModelId))
            {
                _sourceMemory.UpdateStickySource(playPauseCommandGroupKey, resolvedPlayPause.Snapshot.SourceAppUserModelId!);
            }

            MediaOverlayResult resolvedResult = MediaOverlayMessageFormatter.BuildPlayPauseMessage(resolvedPlayPause.Snapshot, resolvedPlayPause.Baseline, hasOtherSessionContext);
            EmitPlayPauseDiagnostics(playPauseResolutionResult.Diagnostics with
            {
                Outcome = hasOtherSessionContext && playPauseResolutionResult.Diagnostics.Outcome == "no-session"
                    ? "unconfirmed"
                    : playPauseResolutionResult.Diagnostics.Outcome,
                CommandSequence = commandSequence,
                ElapsedMs = Stopwatch.GetElapsedTime(commandStartTimestamp).TotalMilliseconds,
            }, resolvedPlayPause.Baseline, resolvedPlayPause.Snapshot, resolvedResult);
            RecordOverlayTelemetry(
                MapTelemetryEvent(resolvedResult),
                MediaOverlayMessageFormatter.HasConfirmedPlayPauseChange(resolvedPlayPause.Snapshot, resolvedPlayPause.Baseline)
                    ? MediaOverlayTelemetryOutcomeClass.DirectChange
                    : MediaOverlayTelemetryOutcomeClass.None);
            return resolvedResult;
        }

        private async Task<MediaOverlayResult> ResolveTrackNavigationOverlayAsync(
            MediaOverlayCommand command,
            Func<Task<bool>> sendCommandAsync,
            Func<string?>? commandTargetSourceProvider,
            Func<MediaKeyHelper.MediaCommandSendOutcome?>? commandOutcomeProvider,
            SessionSnapshot baseline,
            Dictionary<string, SessionSnapshot> preCommandSnapshots,
            long commandSequence,
            DateTimeOffset deadlineUtc,
            Action<string?> setPreferredSourceForCleanup,
            CancellationToken cancellationToken)
        {
            MediaOverlayCommandPolicy commandPolicy = MediaOverlayCommandPolicy.For(command);
            string commandGroupKey = GetCommandGroupKey(command);
            string? stickySource = _sourceMemory.TryGetStickySource(commandGroupKey);
            string? recoveredSource = _sourceMemory.TryGetRecoveredSource(commandGroupKey);

            TryPrewarmGsmtcEventWaiter(commandSequence, cancellationToken);
            if (!await TrySendCommandAsync(sendCommandAsync, command).ConfigureAwait(false))
            {
                SetDetailedDiagCodeOverride("media-command-send-failed");
                return BuildCommandSendFailureResult(command);
            }

            Logger.Instance?.Debug(
                "MediaOverlayHelper",
                () => $"media-track-command-dispatched | command={command} commandSequence={commandSequence} commandSent=True confirmation=metadata-pending",
                nameof(SendWithBestEffortOverlayAsync));

            _sessionTracker.ThrowIfSuperseded(commandSequence, cancellationToken);
            _commandSnapshotCache.InvalidateSnapshots(commandSequence);

            SessionSnapshot postCommandCurrent = await TryGetCurrentSnapshotAsync(commandSequence, cancellationToken);
            string? commandTargetSource = TryResolveCommandTargetSource(command, commandTargetSourceProvider);
            (MediaOverlayResult? unsupportedOverlay, bool attemptedUnsupportedObservation) = await TryResolveUnsupportedNavigationAsync(
                command, commandOutcomeProvider, baseline, postCommandCurrent, preCommandSnapshots,
                commandSequence, deadlineUtc, cancellationToken);
            if (unsupportedOverlay.HasValue) return unsupportedOverlay.Value;
            if (attemptedUnsupportedObservation)
            {
                _commandSnapshotCache.InvalidateSnapshots(commandSequence);
                postCommandCurrent = await TryGetCurrentSnapshotAsync(commandSequence, cancellationToken);
            }
            _sessionTracker.ThrowIfSuperseded(commandSequence, cancellationToken);
            if (commandTargetSource is null && IsSessionMissing(baseline)
                && IsSessionMissing(postCommandCurrent)
                && preCommandSnapshots.Count == 0)
            {
                RecordOverlayTelemetry(MediaOverlayTelemetryEvent.NoSession, MediaOverlayTelemetryOutcomeClass.None);
                Logger.Instance?.Debug(
                    "MediaOverlayHelper",
                    $"media-overlay-command-unavailable | command={command} reason=no-session-detected commandSent=True",
                    nameof(SendWithBestEffortOverlayAsync));
                SetDetailedDiagCodeOverride("media-overlay-no-session");
                return MediaOverlayResult.Plain(MediaOverlayMessageFormatter.NoSessionMessage);
            }

            MediaOverlaySourceMemorySelection sourceMemorySelection = ResolveValidatedSourceMemory(
                commandGroupKey,
                stickySource,
                recoveredSource,
                baseline,
                postCommandCurrent,
                preCommandSnapshots,
                commandPolicy.AllowRecoveredSourceOverride);

            string? preferredSourceForCommand = MediaOverlaySourceSelector.SelectPreferredSourceForSampling(
                baseline.SourceAppUserModelId,
                IsUsableForSampling(baseline),
                postCommandCurrent.SourceAppUserModelId,
                IsUsablePlayingSnapshot(postCommandCurrent),
                commandTargetSource,
                sourceMemorySelection.StickySource,
                sourceMemorySelection.RecoveredSource,
                commandPolicy);
            setPreferredSourceForCleanup(preferredSourceForCommand);
            SessionSnapshot effectiveBaseline = MediaOverlaySourceSelector.ResolveEffectiveBaselineForSampling(
                baseline,
                preferredSourceForCommand,
                preCommandSnapshots,
                commandPolicy);
            if (commandTargetSource is not null
                && !string.Equals(effectiveBaseline.SourceAppUserModelId, commandTargetSource, StringComparison.OrdinalIgnoreCase))
            {
                effectiveBaseline = SessionSnapshot.Empty with { SourceAppUserModelId = commandTargetSource };
            }

            if (!string.Equals(preferredSourceForCommand, baseline.SourceAppUserModelId, StringComparison.OrdinalIgnoreCase))
            {
                Logger.Instance?.Debug(
                    "MediaOverlayHelper",
                    $"media-overlay-sampling-retargeted | command={command} fromSource={LogPrivacy.Id(baseline.SourceAppUserModelId)} toSource={LogPrivacy.Id(preferredSourceForCommand)} commandTarget={LogPrivacy.Id(commandTargetSource)} baseline={FormatSnapshot(baseline)} postCommandCurrent={FormatSnapshot(postCommandCurrent)} sticky={LogPrivacy.Id(sourceMemorySelection.StickySource)}",
                    nameof(SendWithBestEffortOverlayAsync));
            }

            if (!string.Equals(effectiveBaseline.SourceAppUserModelId, baseline.SourceAppUserModelId, StringComparison.OrdinalIgnoreCase))
            {
                Logger.Instance?.Debug(
                    "MediaOverlayHelper",
                    $"media-overlay-baseline-rebased | command={command} fromSource={LogPrivacy.Id(baseline.SourceAppUserModelId)} toSource={LogPrivacy.Id(effectiveBaseline.SourceAppUserModelId)} baseline={FormatSnapshot(baseline)} effectiveBaseline={FormatSnapshot(effectiveBaseline)}",
                    nameof(SendWithBestEffortOverlayAsync));
            }

            bool isInGraceWindow = IsInFirstCommandGraceWindow(commandGroupKey, baseline.SourceAppUserModelId);
            bool preferredSourceIsCommandTarget = !string.IsNullOrWhiteSpace(commandTargetSource)
                && string.Equals(preferredSourceForCommand, commandTargetSource, StringComparison.OrdinalIgnoreCase);

            SnapshotCaptureResult capture = await CaptureSnapshotWithRetryAsync(
                command,
                baseline,
                effectiveBaseline,
                preferredSourceForCommand,
                preCommandSnapshots,
                isInGraceWindow,
                commandSequence,
                deadlineUtc,
                preferredSourceIsCommandTarget,
                cancellationToken);

            if (capture.Outcome == TrackNavigationRecoveryOutcome.Changed
                && capture.ChangeKind == TrackNavigationChangeKind.TrackChanged
                && capture.Snapshot.BrowserSession is { } browser
                && MediaOverlayBrowserSameSourcePolicy.IsBrowserLikeSameSource(effectiveBaseline, capture.Snapshot))
            {
                var settled = await ConfirmBrowserTrackAsync(
                    browser, effectiveBaseline, capture.Snapshot, commandSequence, deadlineUtc, cancellationToken);
                capture = capture with { Snapshot = settled };
            }

            if (!IsSessionMissing(capture.Snapshot) && !string.IsNullOrWhiteSpace(capture.Snapshot.SourceAppUserModelId))
            {
                _sourceMemory.UpdateStickySource(commandGroupKey, capture.Snapshot.SourceAppUserModelId!);
            }

            _sourceMemory.RecordRecoveredSourceOutcome(command, commandGroupKey, baseline, capture.Snapshot);
            RecordTrustedTrackNavigationSourceOutcome(effectiveBaseline, capture);

            MediaOverlayResult trackResult = MediaOverlayMessageFormatter.BuildOverlayMessage(command, effectiveBaseline, capture);
            if (IsTrackNavigationCommand(command))
            {
                RecordOverlayTelemetry(
                    MapTelemetryEvent(trackResult),
                    ClassifyTrackTelemetryOutcome(trackResult, capture),
                    trackResult.IsTrackMessage ? capture.ChangeKind : null);
            }

            return trackResult;
        }

        private static string? TryResolveCommandTargetSource(
            MediaOverlayCommand command,
            Func<string?>? commandTargetSourceProvider)
        {
            if (commandTargetSourceProvider is null)
            {
                return null;
            }

            string? commandTargetSource;
            try
            {
                commandTargetSource = commandTargetSourceProvider();
            }
            catch (Exception ex)
            {
                Logger.Instance?.Trace(
                    "MediaOverlayHelper",
                    $"media-overlay-command-target-source-provider-failed | command={command} error={ex.GetType().Name}",
                    nameof(SendWithBestEffortOverlayAsync));
                return null;
            }

            if (string.IsNullOrWhiteSpace(commandTargetSource))
            {
                return null;
            }

            return commandTargetSource;
        }

        internal static MediaOverlayResult BuildCommandSendFailureResult(MediaOverlayCommand command)
        {
            return MediaOverlayResult.Plain(command switch
            {
                MediaOverlayCommand.PlayPause => "Play/pause failed",
                MediaOverlayCommand.NextTrack => "Next track failed",
                MediaOverlayCommand.PreviousTrack => "Previous track failed",
                _ => "Media command failed",
            });
        }

        internal static async Task<bool> TrySendCommandAsync(Func<Task<bool>> sendCommandAsync, MediaOverlayCommand command)
        {
            ArgumentNullException.ThrowIfNull(sendCommandAsync);

            try
            {
                if (await sendCommandAsync().ConfigureAwait(false))
                {
                    return true;
                }

                Logger.Instance?.Warning(
                    "MediaOverlayHelper",
                    () => $"media-command-send-failed | command={command}",
                    nameof(SendWithBestEffortOverlayAsync));
                return false;
            }
            catch (Exception ex)
            {
                Logger.Instance?.Warning(
                    "MediaOverlayHelper",
                    $"media-command-send-threw | command={command} error={ex.GetType().Name}",
                    nameof(SendWithBestEffortOverlayAsync),
                    ex);
                return false;
            }
        }

        internal static string FormatSnapshot(SessionSnapshot snapshot)
        {
            string title = LogPrivacy.Label(snapshot.Title);
            string artist = LogPrivacy.Label(snapshot.Artist);
            string album = LogPrivacy.Label(snapshot.AlbumTitle);
            string source = LogPrivacy.Id(snapshot.SourceAppUserModelId);
            string position = snapshot.PositionSeconds?.ToString() ?? "<null>";
            return $"title='{title}', artist='{artist}', album='{album}', source='{source}', positionSec='{position}', status='{snapshot.PlaybackStatus}'";
        }

        internal static bool HasTrackData(SessionSnapshot snapshot)
        {
            return !string.IsNullOrWhiteSpace(snapshot.Title)
                || !string.IsNullOrWhiteSpace(snapshot.Artist)
                || !string.IsNullOrWhiteSpace(snapshot.AlbumTitle);
        }

        private static bool IsUsableForSampling(SessionSnapshot snapshot)
        {
            return !IsSessionMissing(snapshot) && HasTrackData(snapshot);
        }

        private static bool IsUsablePlayingSnapshot(SessionSnapshot snapshot)
        {
            return IsUsableForSampling(snapshot)
                && snapshot.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        }

        private MediaOverlaySourceMemorySelection ResolveValidatedSourceMemory(
            string commandGroupKey,
            string? stickySource,
            string? recoveredSource,
            SessionSnapshot baseline,
            SessionSnapshot postCommandCurrent,
            IReadOnlyDictionary<string, SessionSnapshot> preCommandSnapshots,
            bool allowRecoveredSourceOverride)
        {
            string? validatedStickySource = _sourceMemory.GetValidatedStickySource(
                commandGroupKey,
                stickySource,
                baseline,
                postCommandCurrent,
                preCommandSnapshots);
            string? validatedRecoveredSource = allowRecoveredSourceOverride
                ? _sourceMemory.GetValidatedRecoveredSource(
                    commandGroupKey,
                    recoveredSource,
                    baseline,
                    postCommandCurrent,
                    preCommandSnapshots,
                    _sourceMemory.HasTrustedTrackNavigationSource(recoveredSource))
                : null;

            return new MediaOverlaySourceMemorySelection(validatedStickySource, validatedRecoveredSource);
        }

        internal static bool IsSessionMissing(SessionSnapshot snapshot)
        {
            return snapshot.PlaybackStatus == null
                && string.IsNullOrWhiteSpace(snapshot.Title)
                && string.IsNullOrWhiteSpace(snapshot.Artist)
                && string.IsNullOrWhiteSpace(snapshot.AlbumTitle)
                && string.IsNullOrWhiteSpace(snapshot.SourceAppUserModelId)
                && !snapshot.PositionSeconds.HasValue;
        }

        private TrackNavigationStreakDecision EvaluateTrackNavigationStreakDecision(
            MediaOverlayCommand command,
            SessionSnapshot baseline,
            SessionSnapshot fallback)
        {
            bool forceAlternateAfterStreak = _sessionTracker.ShouldForceAlternateAfterStagnantUnchanged(
                command,
                baseline,
                fallback,
                out int unchangedStreak,
                out int stagnantPositionStreak);
            return new TrackNavigationStreakDecision(forceAlternateAfterStreak, unchangedStreak, stagnantPositionStreak);
        }

        internal static bool HasTimelineTransition(SessionSnapshot baseline, SessionSnapshot latest)
        {
            return IsTimelineTransition(
                baseline.PositionSeconds,
                latest.PositionSeconds,
                AppConstants.MediaOverlay.TimelineJumpThresholdSeconds,
                AppConstants.MediaOverlay.TimelineResetFromSeconds,
                AppConstants.MediaOverlay.TimelineResetToSeconds);
        }

        internal static bool IsTimelineTransition(
            long? baselinePositionSeconds,
            long? latestPositionSeconds,
            int jumpThresholdSeconds,
            int resetFromSeconds,
            int resetToSeconds)
        {
            if (!baselinePositionSeconds.HasValue || !latestPositionSeconds.HasValue)
            {
                return false;
            }

            long baselinePosition = baselinePositionSeconds.Value;
            long latestPosition = latestPositionSeconds.Value;
            long delta = latestPosition - baselinePosition;

            if (delta <= -jumpThresholdSeconds)
            {
                return true;
            }

            bool likelySmallRestart = baselinePosition >= resetFromSeconds
                && latestPosition <= resetToSeconds
                && delta < 0;

            return likelySmallRestart;
        }

        internal static bool IsSameTrack(SessionSnapshot left, SessionSnapshot right)
        {
            return string.Equals(left.Title, right.Title, StringComparison.OrdinalIgnoreCase)
                && string.Equals(left.Artist, right.Artist, StringComparison.OrdinalIgnoreCase)
                && string.Equals(left.AlbumTitle, right.AlbumTitle, StringComparison.OrdinalIgnoreCase)
                && string.Equals(left.SourceAppUserModelId, right.SourceAppUserModelId, StringComparison.OrdinalIgnoreCase);
        }

        private static string GetCommandGroupKey(MediaOverlayCommand command)
        {
            return command switch
            {
                MediaOverlayCommand.NextTrack or MediaOverlayCommand.PreviousTrack => "track-nav",
                _ => command.ToString(),
            };
        }

        private static bool IsTrackNavigationCommand(MediaOverlayCommand command)
        {
            return command is MediaOverlayCommand.NextTrack or MediaOverlayCommand.PreviousTrack;
        }

        private void RecordTrustedTrackNavigationSourceOutcome(
            SessionSnapshot baseline,
            SnapshotCaptureResult capture)
        {
            if (capture.Outcome != TrackNavigationRecoveryOutcome.Changed
                || string.IsNullOrWhiteSpace(capture.Snapshot.SourceAppUserModelId)
                || MediaOverlayBrowserSameSourcePolicy.IsBrowserLikeSource(capture.Snapshot.SourceAppUserModelId))
            {
                return;
            }

            bool sameSource = string.Equals(
                capture.Snapshot.SourceAppUserModelId,
                baseline.SourceAppUserModelId,
                StringComparison.OrdinalIgnoreCase);
            bool trustworthySourceSwitch = capture.ChangeKind == TrackNavigationChangeKind.SourceSwitched;
            bool sameTrackRestart = capture.ChangeKind == TrackNavigationChangeKind.SameTrackRestart;

            if (sameSource || trustworthySourceSwitch || sameTrackRestart)
            {
                _sourceMemory.RecordTrustedTrackNavigationSource(capture.Snapshot.SourceAppUserModelId);
            }
        }

        private bool IsInFirstCommandGraceWindow(string commandGroupKey, string? currentSourceAppUserModelId)
        {
            return _sourceMemory.IsInFirstCommandGraceWindow(
                commandGroupKey,
                currentSourceAppUserModelId,
                _timingProfile.FirstCommandGraceWindowMs);
        }

        private void RecordOverlayTelemetry(
            MediaOverlayTelemetryEvent telemetryEvent,
            MediaOverlayTelemetryOutcomeClass outcomeClass,
            TrackNavigationChangeKind? trackChangeKind = null)
        {
            _sessionTracker.RecordOverlayTelemetry(telemetryEvent, outcomeClass, trackChangeKind);
        }

        private void EmitPlayPauseDiagnostics(MediaOverlayPlayPauseDiagnostics diagnostics,
            SessionSnapshot baseline = default, SessionSnapshot snapshot = default, MediaOverlayResult result = default)
        {
            diagnostics = diagnostics with
            {
                Outcome = diagnostics.Outcome == "changed" && !MediaOverlayMessageFormatter.HasConfirmedPlayPauseChange(snapshot, baseline)
                    ? "unconfirmed" : diagnostics.Outcome,
                ReusedBaselineMetadata = result.IsTrackMessage && !HasTrackData(snapshot) && HasTrackData(baseline),
            };
            Logger.Instance?.Debug(
                "MediaOverlayHelper",
                () => $"media-overlay-playpause-diagnostics | commandSequence={diagnostics.CommandSequence?.ToString() ?? "none"} finalPath={diagnostics.FinalPath} outcome={diagnostics.Outcome} usedEventAssist={diagnostics.UsedEventAssist} changedBySourceSnapshots={diagnostics.UsedChangedBySourceSnapshots} usedImmediateCurrentEvidence={diagnostics.UsedImmediateCurrentEvidence} reusedBaselineMetadata={diagnostics.ReusedBaselineMetadata} elapsedMs={(diagnostics.ElapsedMs.HasValue ? diagnostics.ElapsedMs.Value.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) : "none")}",
                nameof(SendWithBestEffortOverlayAsync));
            _activeCommandDiagnosticsCapture.Value?.Record(diagnostics);
            _playPauseDiagnosticsSink?.Invoke(diagnostics);
        }

        private void RecordPreferredSourceObservation(MediaOverlayPreferredSourceObservation observation)
        {
            _activeCommandObservability.Value?.RecordPreferredSourceObservation(observation);
        }

        private void RecordTrackNavigationDiagnostics(MediaOverlayTrackNavigationDiagnostics diagnostics)
        {
            if (_activeCommandDiagnosticsCapture.Value is { } capture)
            {
                diagnostics = diagnostics with
                {
                    PhaseElapsedMs = diagnostics.ElapsedMs,
                    ElapsedMs = Stopwatch.GetElapsedTime(capture.StartedTimestamp).TotalMilliseconds,
                };
            }
            Logger.Instance?.Debug(
                "MediaOverlayHelper",
                () => $"media-overlay-tracknav-diagnostics | commandSequence={diagnostics.CommandSequence?.ToString() ?? "none"} commandSent=True confirmation={diagnostics.Confirmation} finalPhase={diagnostics.FinalPhase} outcome={diagnostics.Outcome} finalChangeKind={diagnostics.FinalChangeKind} sawSessionDrop={diagnostics.SawSessionDrop} usedSessionDropRecovery={diagnostics.UsedSessionDropRecovery} usedLateTrackLoadRecovery={diagnostics.UsedLateTrackLoadRecovery} usedRecoveredAlternateSource={diagnostics.UsedRecoveredAlternateSource} finalFallbackClassification={diagnostics.FinalFallbackClassification} sameSourceConflictObserved={diagnostics.SameSourceConflictObserved} elapsedMs={(diagnostics.ElapsedMs.HasValue ? diagnostics.ElapsedMs.Value.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) : "none")} phaseElapsedMs={(diagnostics.PhaseElapsedMs.HasValue ? diagnostics.PhaseElapsedMs.Value.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) : "none")}",
                nameof(SendWithBestEffortOverlayAsync));
            _activeCommandDiagnosticsCapture.Value?.Record(diagnostics);
            _activeCommandObservability.Value?.RecordTrackNavigationDiagnostics(diagnostics);
            _trackNavigationDiagnosticsSink?.Invoke(diagnostics);
        }

        private void SetDetailedDiagCodeOverride(string diagCode)
        {
            _activeCommandDiagnosticsCapture.Value?.SetDiagCodeOverride(diagCode);
        }

        private MediaOverlayTelemetryOutcomeClass ClassifyTrackTelemetryOutcome(
            MediaOverlayResult result,
            SnapshotCaptureResult capture)
        {
            return _activeCommandObservability.Value?.ClassifyTrackTelemetryOutcome(result, capture)
                ?? MediaOverlayTelemetryOutcomeClass.None;
        }

        internal int BrowserSameSourceCommandStateCountForTests => _preferredSourceResolver.CommandStateCountForTests;

        private sealed class MediaOverlayCommandDiagnosticsCapture
        {
            public MediaPlayerPreference Preference { get; init; }
            public long StartedTimestamp { get; } = Stopwatch.GetTimestamp();
            public MediaOverlayTrackNavigationDiagnostics? TrackNavigationDiagnostics { get; private set; }
            public MediaOverlayPlayPauseDiagnostics? PlayPauseDiagnostics { get; private set; }
            public string? DiagCodeOverride { get; private set; }

            public void Record(MediaOverlayTrackNavigationDiagnostics diagnostics)
            {
                TrackNavigationDiagnostics = diagnostics;
            }

            public void Record(MediaOverlayPlayPauseDiagnostics diagnostics)
            {
                PlayPauseDiagnostics = diagnostics;
            }

            public void SetDiagCodeOverride(string diagCode)
            {
                DiagCodeOverride = diagCode;
            }
        }

        private async Task<SnapshotCaptureResult> CaptureSnapshotWithRetryAsync(
            MediaOverlayCommand command,
            SessionSnapshot originalBaseline,
            SessionSnapshot baseline,
            string? preferredSourceForCommand,
            Dictionary<string, SessionSnapshot> preCommandSnapshots,
            bool isInGraceWindow,
            long commandSequence,
            DateTimeOffset deadlineUtc,
            bool preferredSourceIsCommandTarget,
            CancellationToken cancellationToken)
        {
            return await _trackNavigationRecoveryCoordinator.CaptureSnapshotWithRetryAsync(
                command: command,
                originalBaseline: originalBaseline,
                baseline: baseline,
                preferredSourceForCommand: preferredSourceForCommand,
                preCommandSnapshots: preCommandSnapshots,
                isInGraceWindow: isInGraceWindow,
                commandSequence: commandSequence,
                deadlineUtc: deadlineUtc,
                preferredSourceIsCommandTarget: preferredSourceIsCommandTarget,
                cancellationToken: cancellationToken);
        }

        private static MediaOverlayTelemetryEvent MapTelemetryEvent(MediaOverlayResult result)
        {
            if (result.Message == MediaOverlayMessageFormatter.NoSessionMessage)
            {
                return MediaOverlayTelemetryEvent.NoSession;
            }

            if (result.IsTrackMessage)
            {
                return MediaOverlayTelemetryEvent.TrackShown;
            }

            if (result.IsPlainMessage)
            {
                return MediaOverlayTelemetryEvent.PlainShown;
            }

            return MediaOverlayTelemetryEvent.HiddenOther;
        }
    }
}
