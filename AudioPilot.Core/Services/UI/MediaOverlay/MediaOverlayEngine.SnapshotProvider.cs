using System.Diagnostics;
using System.Globalization;
using AudioPilot.Logging;
using Windows.Media.Control;
using Windows.Storage.Streams;
using SessionSnapshot = AudioPilot.Services.UI.MediaOverlay.MediaOverlaySessionSnapshot;

namespace AudioPilot.Services.UI.MediaOverlay
{
    internal sealed partial class MediaOverlayEngine
    {
        public Task<SessionSnapshot> GetCurrentMediaSnapshotAsync(bool throwOnCaptureFailure = false, CancellationToken cancellationToken = default)
        {
            return GetCurrentMediaSnapshotAsync(null, throwOnCaptureFailure, cancellationToken);
        }

        internal async Task<SessionSnapshot> GetCurrentMediaSnapshotAsync(string? commandTargetSource, bool throwOnCaptureFailure, CancellationToken cancellationToken, MediaPlayerPreference preference = default)
        {
            long commandSequence = _sessionTracker.BeginReadOnlySnapshot();
            long started = Stopwatch.GetTimestamp();

            using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(_timingProfile.MaxCaptureDurationMs));

            try
            {
                (SessionSnapshot snapshot, bool hasCurrentSession, int? fallbackCandidateCount) =
                    string.IsNullOrWhiteSpace(commandTargetSource)
                        ? await TryGetCurrentMediaSnapshotAsync(commandSequence, throwOnCaptureFailure, preference, timeoutCts.Token)
                        : (await TryGetTargetedSnapshotAsync(commandTargetSource, commandSequence, null, true, timeoutCts.Token), false, null);
                _sessionTracker.ThrowIfSuperseded(commandSequence, timeoutCts.Token);
                if (throwOnCaptureFailure && IsSessionMissing(snapshot) && (hasCurrentSession || fallbackCandidateCount > 0))
                    throw new MediaSnapshotUnavailableException();
                long elapsedMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                Logger.Instance.Debug("MediaOverlayHelper", () => BuildCurrentMediaSnapshotLog(
                    snapshot, hasCurrentSession, fallbackCandidateCount, elapsedMs)
                    + $" commandTarget={LogPrivacy.Id(commandTargetSource)}");
                return snapshot;
            }
            catch (OperationCanceledException ex)
            {
                string outcome = timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested
                    ? "timeout"
                    : "canceled";
                Logger.Instance.Debug("MediaOverlayHelper", () =>
                    $"media-current-snapshot | outcome={outcome} elapsedMs={(long)Stopwatch.GetElapsedTime(started).TotalMilliseconds}");
                if (throwOnCaptureFailure && !cancellationToken.IsCancellationRequested) throw new MediaSnapshotUnavailableException(ex);
                throw;
            }
            catch (Exception ex)
            {
                Logger.Instance.Debug("MediaOverlayHelper", () =>
                    $"media-current-snapshot | outcome=capture-failed exceptionType={ex.GetType().Name} hresult=0x{ex.HResult:X8} elapsedMs={(long)Stopwatch.GetElapsedTime(started).TotalMilliseconds}");
                if (throwOnCaptureFailure)
                {
                    if (ex is MediaSnapshotUnavailableException) throw;
                    throw new MediaSnapshotUnavailableException(ex);
                }
                return SessionSnapshot.Empty;
            }
            finally
            {
                _preferredSourceResolver.ClearCommandState(commandTargetSource, commandSequence);
                _commandSnapshotCache.Clear(commandSequence);
            }
        }

        internal static string BuildCurrentMediaSnapshotLog(
            SessionSnapshot snapshot, bool hasCurrentSession, int? fallbackCandidateCount, long elapsedMs)
        {
            string outcome = IsSessionMissing(snapshot)
                ? hasCurrentSession || fallbackCandidateCount > 0 ? "session-unavailable" : "no-session"
                : HasTrackData(snapshot) ? "available" : "metadata-unavailable";
            string candidateCount = fallbackCandidateCount?.ToString(CultureInfo.InvariantCulture) ?? "not-enumerated";
            return $"media-current-snapshot | outcome={outcome} currentSession={hasCurrentSession} fallbackCandidates={candidateCount} source={LogPrivacy.Id(snapshot.SourceAppUserModelId)} playbackStatus={snapshot.PlaybackStatus?.ToString() ?? "unknown"} hasTitle={!string.IsNullOrWhiteSpace(snapshot.Title)} hasArtist={!string.IsNullOrWhiteSpace(snapshot.Artist)} hasAlbum={!string.IsNullOrWhiteSpace(snapshot.AlbumTitle)} elapsedMs={elapsedMs}";
        }

        private Task<SessionSnapshot> TryGetCurrentSnapshotAsync(long commandSequence, CancellationToken cancellationToken)
        {
            return TryGetCurrentSnapshotAsync(null, commandSequence, null, false, cancellationToken);
        }

        private async Task<(SessionSnapshot Snapshot, bool HasCurrentSession, int? FallbackCandidateCount)> TryGetCurrentMediaSnapshotAsync(
            long commandSequence, bool throwOnCaptureFailure, MediaPlayerPreference preference, CancellationToken cancellationToken)
        {
            _sessionTracker.ThrowIfSuperseded(commandSequence, cancellationToken);

            if (_currentSnapshotOverride != null)
            {
                SessionSnapshot overrideSnapshot = await _currentSnapshotOverride(
                    null,
                    commandSequence,
                    cancellationToken);
                if (!IsSessionMissing(overrideSnapshot))
                {
                    return (overrideSnapshot, true, null);
                }

                if (_sessionSnapshotsOverride != null)
                {
                    List<SessionSnapshot> overrideSnapshots = await TryGetSessionSnapshotsAsync(commandSequence, throwOnCaptureFailure, cancellationToken);
                    _sessionTracker.ThrowIfSuperseded(commandSequence, cancellationToken);
                    return (SelectBestCurrentMediaSnapshot(overrideSnapshots), false, overrideSnapshots.Count);
                }
            }

            GlobalSystemMediaTransportControlsSessionManager manager = await _commandSnapshotCache.GetManagerAsync(commandSequence, cancellationToken);
            GlobalSystemMediaTransportControlsSession? session = manager.GetCurrentSession();
            if (!preference.Automatic)
            {
                var (player, automatic) = preference.Resolve(manager.GetSessions(), session);
                if (!automatic && player == null) return (SessionSnapshot.Empty, false, 0);
                if (!automatic) session = player;
            }
            if (session != null)
            {
                SessionSnapshot currentSnapshot = await TryGetCurrentMaterializedSnapshotAsync(
                    session,
                    commandSequence,
                    cancellationToken,
                    estimatePosition: true);
                _sessionTracker.ThrowIfSuperseded(commandSequence, cancellationToken);
                return (currentSnapshot, true, null);
            }

            List<SessionSnapshot> materializedSnapshots = await TryGetSessionSnapshotsAsync(commandSequence, throwOnCaptureFailure, cancellationToken);
            _sessionTracker.ThrowIfSuperseded(commandSequence, cancellationToken);
            return (SelectBestCurrentMediaSnapshot(materializedSnapshots), false, materializedSnapshots.Count);
        }

        private async Task<SessionSnapshot> TryGetCurrentSnapshotAsync(
            string? preferredSourceAppUserModelId,
            long commandSequence,
            SessionSnapshot? preferredReferenceSnapshot,
            bool allowSingleCandidateMetadataChangeFallback,
            CancellationToken cancellationToken)
        {
            if (_currentSnapshotOverride != null)
            {
                SessionSnapshot overrideSnapshot = await _currentSnapshotOverride(
                    preferredSourceAppUserModelId,
                    commandSequence,
                    cancellationToken);
                if (!string.IsNullOrWhiteSpace(preferredSourceAppUserModelId))
                {
                    if (preferredReferenceSnapshot is SessionSnapshot reference
                        && overrideSnapshot.PlaybackStatus != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing
                        && !MediaOverlayBrowserSameSourcePolicy.IsBrowserLikeSameSource(reference, overrideSnapshot))
                    {
                        return overrideSnapshot;
                    }

                    return _preferredSourceResolver.ResolvePreferredSourceSnapshots(
                        preferredSourceAppUserModelId,
                        preferredReferenceSnapshot,
                        allowSingleCandidateMetadataChangeFallback,
                        commandSequence,
                        [overrideSnapshot]);
                }

                return overrideSnapshot;
            }

            try
            {
                _sessionTracker.ThrowIfSuperseded(commandSequence, cancellationToken);

                if (!string.IsNullOrWhiteSpace(preferredSourceAppUserModelId))
                {
                    SessionSnapshot preferredSnapshot = await TryResolvePreferredSourceSnapshotAsync(
                        preferredSourceAppUserModelId,
                        preferredReferenceSnapshot,
                        allowSingleCandidateMetadataChangeFallback,
                        commandSequence,
                        cancellationToken);
                    _sessionTracker.ThrowIfSuperseded(commandSequence, cancellationToken);
                    return preferredSnapshot;
                }

                GlobalSystemMediaTransportControlsSessionManager manager = await _commandSnapshotCache.GetManagerAsync(commandSequence, cancellationToken);
                GlobalSystemMediaTransportControlsSession? session = ResolveCommandPlayer(manager);
                if (session == null)
                {
                    return SessionSnapshot.Empty;
                }

                SessionSnapshot snapshot = await TryGetCurrentMaterializedSnapshotAsync(
                    session,
                    commandSequence,
                    cancellationToken);
                _sessionTracker.ThrowIfSuperseded(commandSequence, cancellationToken);
                return snapshot;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Logger.Instance?.Trace(
                    "MediaOverlayHelper",
                    $"Failed to capture current media snapshot for source={LogPrivacy.Id(preferredSourceAppUserModelId)}. {ex.GetType().Name}",
                    nameof(TryGetCurrentSnapshotAsync));
                return SessionSnapshot.Empty;
            }
        }

        private GlobalSystemMediaTransportControlsSession? ResolveCommandPlayer(GlobalSystemMediaTransportControlsSessionManager manager)
        {
            var current = manager.GetCurrentSession();
            var preference = _activeCommandDiagnosticsCapture.Value?.Preference ?? default;
            if (preference.Automatic) return current;
            var (player, automatic) = preference.Resolve(manager.GetSessions(), current);
            return automatic ? current : player;
        }

        private async Task<SessionSnapshot> TryGetCurrentMaterializedSnapshotAsync(
            GlobalSystemMediaTransportControlsSession session,
            long commandSequence,
            CancellationToken cancellationToken,
            bool estimatePosition = false)
        {
            // Read the exact WinRT session Windows designated as current first so multi-tab browsers
            // preserve tab identity instead of re-scoring sibling tabs with the same AUMID.
            SessionSnapshot direct = await TryBuildSnapshotAsync(session, cancellationToken, awaitPendingMetadata: true, estimatePosition: estimatePosition);
            if (!IsSessionMissing(direct))
            {
                return direct;
            }

            string? currentSourceAppUserModelId = CleanValue(session.SourceAppUserModelId);
            if (string.IsNullOrWhiteSpace(currentSourceAppUserModelId))
            {
                return direct;
            }

            return await TryGetTargetedSnapshotAsync(
                currentSourceAppUserModelId,
                commandSequence,
                preferredReferenceSnapshot: null,
                allowSingleCandidateMetadataChangeFallback: false,
                cancellationToken);
        }

        private async Task<IReadOnlyList<SessionSnapshot>> GetMaterializedSessionSnapshotsAsync(
            long commandSequence,
            bool throwOnCaptureFailure,
            CancellationToken cancellationToken)
        {
            return await _commandSnapshotCache.GetSessionSnapshotsWithSessionsAsync(
                commandSequence,
                async () =>
                {
                    GlobalSystemMediaTransportControlsSessionManager? manager = null;
                    try
                    {
                        _sessionTracker.ThrowIfSuperseded(commandSequence, cancellationToken);
                        manager = await _commandSnapshotCache.GetManagerAsync(commandSequence, cancellationToken);
                        IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions = manager.GetSessions();
                        var bySession = new Dictionary<GlobalSystemMediaTransportControlsSession, SessionSnapshot>();
                        Lock bySessionLock = new();
                        var materialized = await MediaOverlaySessionMaterializer.MaterializeAsync(
                            sessions,
                            async (session, token) =>
                            {
                                _sessionTracker.ThrowIfSuperseded(commandSequence, token);
                                SessionSnapshot snapshot = await TryBuildSnapshotAsync(session, token);
                                if (!IsSessionMissing(snapshot))
                                {
                                    lock (bySessionLock)
                                    {
                                        bySession[session] = snapshot;
                                    }
                                }

                                return snapshot;
                            },
                            ex => Logger.Instance?.Debug(
                                "MediaOverlayHelper",
                                $"Failed to materialize one media session. {ex.GetType().Name}",
                                nameof(GetMaterializedSessionSnapshotsAsync)),
                            cancellationToken);
                        if (throwOnCaptureFailure && sessions.Count > 0 && materialized.Count == 0) throw new MediaSnapshotUnavailableException();
                        return (materialized, (IReadOnlyDictionary<GlobalSystemMediaTransportControlsSession, SessionSnapshot>)bySession);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        if (manager != null) MediaKeyHelper.InvalidateSharedSessionManager(manager);
                        Logger.Instance?.Debug(
                            "MediaOverlayHelper",
                            $"Failed to enumerate and materialize media sessions. {ex.GetType().Name}",
                            nameof(GetMaterializedSessionSnapshotsAsync));
                        if (throwOnCaptureFailure) throw;
                    }

                    return ((IReadOnlyList<SessionSnapshot>)[], (IReadOnlyDictionary<GlobalSystemMediaTransportControlsSession, SessionSnapshot>)new Dictionary<GlobalSystemMediaTransportControlsSession, SessionSnapshot>());
                });
        }

        private async Task<Dictionary<string, SessionSnapshot>> TryGetSnapshotsBySourceAsync(
            long commandSequence,
            CancellationToken cancellationToken)
        {
            if (_snapshotsBySourceOverride != null)
            {
                return await _snapshotsBySourceOverride(commandSequence, cancellationToken);
            }

            var snapshots = new Dictionary<string, SessionSnapshot>(StringComparer.OrdinalIgnoreCase);

            try
            {
                IReadOnlyList<SessionSnapshot> materializedSnapshots = await GetMaterializedSessionSnapshotsAsync(commandSequence, false, cancellationToken);
                for (int index = 0; index < materializedSnapshots.Count; index++)
                {
                    _sessionTracker.ThrowIfSuperseded(commandSequence, cancellationToken);
                    SessionSnapshot snapshot = materializedSnapshots[index];
                    if (string.IsNullOrWhiteSpace(snapshot.SourceAppUserModelId))
                    {
                        continue;
                    }

                    if (snapshots.TryGetValue(snapshot.SourceAppUserModelId, out SessionSnapshot existing))
                    {
                        if (MediaOverlayPreferredSourceCandidateEvaluator.ComputeSnapshotSelectionScore(snapshot.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing, HasTrackData(snapshot), !string.IsNullOrWhiteSpace(snapshot.AlbumTitle), snapshot.PositionSeconds)
                            > MediaOverlayPreferredSourceCandidateEvaluator.ComputeSnapshotSelectionScore(existing.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing, HasTrackData(existing), !string.IsNullOrWhiteSpace(existing.AlbumTitle), existing.PositionSeconds))
                        {
                            snapshots[snapshot.SourceAppUserModelId] = snapshot;
                        }

                        continue;
                    }

                    snapshots[snapshot.SourceAppUserModelId] = snapshot;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Logger.Instance?.Debug(
                    "MediaOverlayHelper",
                    $"Failed to enumerate media sessions by source. {ex.GetType().Name}",
                    nameof(TryGetSnapshotsBySourceAsync));
            }

            return snapshots;
        }

        private async Task<List<SessionSnapshot>> TryGetSessionSnapshotsAsync(
            long commandSequence,
            bool throwOnCaptureFailure,
            CancellationToken cancellationToken)
        {
            if (_sessionSnapshotsOverride != null)
            {
                return await _sessionSnapshotsOverride(commandSequence, cancellationToken);
            }

            var snapshots = new List<SessionSnapshot>();

            try
            {
                snapshots.AddRange(await GetMaterializedSessionSnapshotsAsync(commandSequence, throwOnCaptureFailure, cancellationToken));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Logger.Instance?.Debug(
                    "MediaOverlayHelper",
                    $"Failed to enumerate media sessions. {ex.GetType().Name}",
                    nameof(TryGetSessionSnapshotsAsync));
                if (throwOnCaptureFailure) throw;
            }

            return snapshots;
        }

        /// <summary>Samples the requested player's sessions without waiting for unrelated metadata, retaining same-source selection rules.</summary>
        private async Task<SessionSnapshot> TryGetTargetedSnapshotAsync(
            string? preferredSourceAppUserModelId,
            long commandSequence,
            SessionSnapshot? preferredReferenceSnapshot,
            bool allowSingleCandidateMetadataChangeFallback,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(preferredSourceAppUserModelId) || _currentSnapshotOverride is not null)
                return await TryGetCurrentSnapshotAsync(preferredSourceAppUserModelId, commandSequence, preferredReferenceSnapshot,
                    allowSingleCandidateMetadataChangeFallback, cancellationToken);

            GlobalSystemMediaTransportControlsSessionManager? manager = null;
            try
            {
                _sessionTracker.ThrowIfSuperseded(commandSequence, cancellationToken);
                manager = await _commandSnapshotCache.GetManagerAsync(commandSequence, cancellationToken);
                IReadOnlyList<SessionSnapshot> snapshots = await MediaOverlaySessionMaterializer.MaterializeAsync(
                    manager.GetSessions(),
                    async (session, token) =>
                    {
                        _sessionTracker.ThrowIfSuperseded(commandSequence, token);
                        return await TryBuildSnapshotAsync(session, token, awaitPendingMetadata: preferredReferenceSnapshot == null);
                    },
                    ex => Logger.Instance?.Debug("MediaOverlayHelper", $"Failed to sample a play/pause target session. {ex.GetType().Name}"),
                    cancellationToken,
                    session => string.Equals(session.SourceAppUserModelId, preferredSourceAppUserModelId, StringComparison.OrdinalIgnoreCase));
                _sessionTracker.ThrowIfSuperseded(commandSequence, cancellationToken);
                return _preferredSourceResolver.ResolvePreferredSourceSnapshots(preferredSourceAppUserModelId,
                    preferredReferenceSnapshot, allowSingleCandidateMetadataChangeFallback, commandSequence, snapshots);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                if (manager != null) MediaKeyHelper.InvalidateSharedSessionManager(manager);
                Logger.Instance?.Trace("MediaOverlayHelper", $"Failed to sample the play/pause target. {ex.GetType().Name}");
                return SessionSnapshot.Empty;
            }
        }

        private async Task<SessionSnapshot> TryGetRawCommandTargetSignalSnapshotAsync(
            string? preferredSourceAppUserModelId,
            long commandSequence,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(preferredSourceAppUserModelId)
                || _currentSnapshotOverride is not null
                || _sessionSnapshotsOverride is not null)
            {
                return SessionSnapshot.Empty;
            }

            try
            {
                _sessionTracker.ThrowIfSuperseded(commandSequence, cancellationToken);
                IReadOnlyList<SessionSnapshot> materializedSnapshots = await GetMaterializedSessionSnapshotsAsync(commandSequence, false, cancellationToken);
                List<SessionSnapshot> matching = GetSnapshotsForSource(materializedSnapshots, preferredSourceAppUserModelId);
                if (matching.Count == 1)
                {
                    return matching[0];
                }

                // If multiple tabs share the browser AUMID, only promote when a single playing tab exists
                // (no ambiguous rival playing tab).
                SessionSnapshot singlePlaying = SessionSnapshot.Empty;
                int playingCount = 0;
                for (int i = 0; i < matching.Count; i++)
                {
                    if (matching[i].PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                    {
                        singlePlaying = matching[i];
                        playingCount++;
                    }
                }

                return playingCount == 1 ? singlePlaying : SessionSnapshot.Empty;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Logger.Instance?.Trace("MediaOverlayHelper", $"Failed to read command-target signal snapshot. {ex.GetType().Name}");
                return SessionSnapshot.Empty;
            }
        }

        private async Task<SessionSnapshot> TryResolvePreferredSourceSnapshotAsync(
            string preferredSourceAppUserModelId,
            SessionSnapshot? preferredReferenceSnapshot,
            bool allowSingleCandidateMetadataChangeFallback,
            long commandSequence,
            CancellationToken cancellationToken)
        {
            IReadOnlyList<SessionSnapshot> materializedSnapshots = await GetMaterializedSessionSnapshotsAsync(commandSequence, false, cancellationToken);
            List<SessionSnapshot> matchingSnapshots = GetSnapshotsForSource(materializedSnapshots, preferredSourceAppUserModelId);

            return _preferredSourceResolver.ResolvePreferredSourceSnapshots(
                preferredSourceAppUserModelId,
                preferredReferenceSnapshot,
                allowSingleCandidateMetadataChangeFallback,
                commandSequence,
                matchingSnapshots);
        }

        private static List<SessionSnapshot> GetSnapshotsForSource(
            IReadOnlyList<SessionSnapshot> materializedSnapshots,
            string preferredSourceAppUserModelId)
        {
            List<SessionSnapshot> matchingSnapshots = [];
            for (int index = 0; index < materializedSnapshots.Count; index++)
            {
                SessionSnapshot snapshot = materializedSnapshots[index];
                if (string.Equals(snapshot.SourceAppUserModelId, preferredSourceAppUserModelId, StringComparison.OrdinalIgnoreCase))
                {
                    matchingSnapshots.Add(snapshot);
                }
            }

            return matchingSnapshots;
        }

        private static SessionSnapshot SelectBestCurrentMediaSnapshot(List<SessionSnapshot> materializedSnapshots)
        {
            SessionSnapshot best = SessionSnapshot.Empty;
            int bestScore = int.MinValue;

            for (int index = 0; index < materializedSnapshots.Count; index++)
            {
                SessionSnapshot candidate = materializedSnapshots[index];
                if (IsSessionMissing(candidate))
                {
                    continue;
                }

                int candidateScore = MediaOverlayPreferredSourceCandidateEvaluator.ComputeSnapshotSelectionScore(candidate);
                if (candidateScore > bestScore)
                {
                    best = candidate;
                    bestScore = candidateScore;
                }
            }

            return best;
        }

        /// <summary>
        /// Reads playback state after awaiting metadata so a slow provider does not pair a fresh title
        /// with a playback status captured before the command took effect. Optional state reads fail independently
        /// so an unavailable timeline does not discard successfully captured metadata or playback state.
        /// </summary>
        private async Task<SessionSnapshot> TryBuildSnapshotAsync(
            GlobalSystemMediaTransportControlsSession session,
            CancellationToken cancellationToken,
            bool awaitPendingMetadata = false,
            bool estimatePosition = false)
        {
            string? sourceAppUserModelId = null;
            string? title = null;
            string? artist = null;
            string? albumTitle = null;
            IRandomAccessStreamReference? artwork = null;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                sourceAppUserModelId = CleanValue(session.SourceAppUserModelId);
                GlobalSystemMediaTransportControlsSessionMediaProperties? media = await _metadataReader.ReadAsync(session, cancellationToken, awaitPendingMetadata);
                title = CleanValue(media?.Title);
                artist = CleanValue(media?.Artist);
                albumTitle = CleanValue(media?.AlbumTitle);
                artwork = MediaOverlayThumbnail.Get(media);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Logger.Instance?.Debug(
                    "MediaOverlayHelper",
                    $"Failed to read media properties for source={LogPrivacy.Id(sourceAppUserModelId)}. {ex.GetType().Name}",
                    nameof(TryBuildSnapshotAsync));
            }

            GlobalSystemMediaTransportControlsSessionPlaybackStatus? playbackStatus = null;
            double? playingRate = null;
            bool? isNextEnabled = null;
            bool? isPreviousEnabled = null;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                GlobalSystemMediaTransportControlsSessionPlaybackInfo? playbackInfo = session.GetPlaybackInfo();
                playbackStatus = playbackInfo?.PlaybackStatus;
                try
                {
                    if (playbackInfo?.Controls is { } controls)
                    {
                        isNextEnabled = controls.IsNextEnabled;
                        isPreviousEnabled = controls.IsPreviousEnabled;
                    }
                }
                catch (Exception ex)
                {
                    Logger.Instance?.Trace("MediaOverlayHelper", $"Failed to read navigation capabilities. {ex.GetType().Name}");
                }
                if (estimatePosition && playbackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                    playingRate = playbackInfo?.PlaybackRate;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Logger.Instance?.Debug(
                    "MediaOverlayHelper",
                    $"Failed to read playback state for source={LogPrivacy.Id(sourceAppUserModelId)}. {ex.GetType().Name}",
                    nameof(TryBuildSnapshotAsync));
            }

            long? positionSeconds = null;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                GlobalSystemMediaTransportControlsSessionTimelineProperties timeline = session.GetTimelineProperties();
                if (timeline?.Position is { } position && position >= TimeSpan.Zero)
                {
                    // Keep the reported position for command evidence and if optional clock reads fail.
                    positionSeconds = position.Ticks / TimeSpan.TicksPerSecond;
                    if (playingRate is > 0)
                    {
                        positionSeconds = MediaTimelinePosition.DisplaySeconds(position, timeline.StartTime, timeline.EndTime,
                            playingRate.Value, timeline.LastUpdatedTime, DateTimeOffset.UtcNow);
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Logger.Instance?.Debug(
                    "MediaOverlayHelper",
                    $"Failed to read media timeline for source={LogPrivacy.Id(sourceAppUserModelId)}. {ex.GetType().Name}",
                    nameof(TryBuildSnapshotAsync));
            }

            return new SessionSnapshot(playbackStatus, title, artist, albumTitle, sourceAppUserModelId, positionSeconds)
            {
                IsNextEnabled = isNextEnabled,
                IsPreviousEnabled = isPreviousEnabled,
                BrowserSession = title != null && BrowserMediaSourceResolver.Installed.IsKnownBrowserSource(sourceAppUserModelId) ? session : null,
                Artwork = artwork,
            };
        }

        // During a playlist change Chromium can briefly expose another playing tab, then
        // update the title, timeline and cover separately. Re-read only the exact session
        // that produced the result, within the command budget. Never resend the command.
        private async Task<SessionSnapshot> ConfirmBrowserTrackAsync(
            GlobalSystemMediaTransportControlsSession session, SessionSnapshot baseline, SessionSnapshot first,
            long commandSequence, DateTimeOffset deadlineUtc, CancellationToken cancellationToken)
        {
            const int settleMs = 200;
            if ((deadlineUtc - _utcNow()).TotalMilliseconds <= settleMs) return first;

            await Task.Delay(settleMs, cancellationToken).ConfigureAwait(false);
            _sessionTracker.ThrowIfSuperseded(commandSequence, cancellationToken);
            var remaining = deadlineUtc - _utcNow();
            if (remaining <= TimeSpan.Zero) return first;

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMilliseconds(Math.Min(150, remaining.TotalMilliseconds)));
            try
            {
                var latest = await TryBuildSnapshotAsync(session, timeout.Token).ConfigureAwait(false);
                _sessionTracker.ThrowIfSuperseded(commandSequence, cancellationToken);
                return SelectSettledBrowserTrack(baseline, first, latest);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                return first;
            }
        }

        internal static SessionSnapshot SelectSettledBrowserTrack(SessionSnapshot baseline, SessionSnapshot first, SessionSnapshot latest)
        {
            if (IsSameTrack(first, latest)) return first with { Artwork = latest.Artwork ?? first.Artwork };
            if (!string.IsNullOrWhiteSpace(latest.Title)
                && latest.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing
                && string.Equals(first.SourceAppUserModelId, latest.SourceAppUserModelId, StringComparison.OrdinalIgnoreCase)
                && !IsSameTrack(baseline, latest)
                && latest.PositionSeconds is >= 0
                && latest.PositionSeconds <= RuntimeTuningConfig.MediaOverlayBrowserSameSourcePlayingNearStartWindowSeconds)
            {
                return latest;
            }

            return first;
        }

        private static string? CleanValue(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            return value.Trim();
        }
    }
}
