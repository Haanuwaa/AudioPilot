using System.Diagnostics;
using System.Globalization;
using AudioPilot.Logging;
using AudioPilot.Models;

namespace AudioPilot.Coordinators
{
    internal sealed partial class AppAudioCommandCoordinator
    {
        private readonly MediaSeekService _mediaSeekService = mediaSeekService ?? new(logger: logger);
        private int _queuedSeeks;
        private decimal? _sessionSeekStep;
        private decimal[]? _effectiveSeekCycle;
        private decimal _savedSeekStep;
        private string? _savedSeekCycle;
        private string? _cycleShortcut;

        // The same lock protects both the session choice and the offset captured by each queued seek.
        private decimal ResolveSeekStep(HotkeysMediaSettings? media, SeekStepOperation operation = SeekStepOperation.Current)
        {
            decimal saved = MediaSeekStep.Normalize(media?.SeekStepSeconds ?? MediaSeekStep.DefaultSeconds);
            string cycle = media?.SeekCycleSteps ?? MediaSeekStep.DefaultCycle;
            if (_savedSeekStep != saved || _savedSeekCycle != cycle || _cycleShortcut != media?.CycleSeekStep ||
                operation == SeekStepOperation.Reset)
            {
                _sessionSeekStep = null;
                _effectiveSeekCycle = null;
                _savedSeekStep = saved;
                _savedSeekCycle = cycle;
                _cycleShortcut = media?.CycleSeekStep;
            }

            if (operation == SeekStepOperation.Cycle)
            {
                var steps = _effectiveSeekCycle ??= MediaSeekStep.EffectiveCycle(cycle, saved);
                int index = Array.IndexOf(steps, _sessionSeekStep ?? saved);
                _sessionSeekStep = steps[(index + 1) % steps.Length];
            }
            return _sessionSeekStep ?? saved;
        }

        // Observe each commit even if the user changes a setting back before the next seek.
        internal void ApplySeekSettings(HotkeysMediaSettings media)
        {
            lock (_mediaLifecycleLock)
            {
                if (_sessionSeekStep.HasValue) ResolveSeekStep(media);
            }
        }

        internal decimal? GetSeekStep(SeekStepOperation operation, bool showOverlay = false)
        {
            int version;
            decimal seconds;
            lock (_mediaLifecycleLock)
            {
                if (_mediaShutdownStarted != 0) return null;
                seconds = ResolveSeekStep(currentSettingsProvider()?.Hotkeys.Media, operation);
                if (!showOverlay || !overlay.IsOverlayEnabled()) return seconds;
                version = BeginMediaFeedbackRequest();
            }

            ShowSeekStepOverlay(seconds, version);
            return seconds;
        }

        // Keep the captured callback off the CLI and overlay-disabled paths.
        private void ShowSeekStepOverlay(decimal seconds, int version) =>
            overlay.ShowMediaTrack("Seek step", MediaSeekStep.Format(seconds), null,
                isCurrent: () => IsMediaFeedbackCurrent(version));

        public Task<MediaSeekResult> MediaSeekAsync(bool backward, decimal? seconds = null, string source = CliSource, CancellationToken cancellationToken = default)
        {
            lock (_mediaLifecycleLock)
            {
                if (Volatile.Read(ref _mediaShutdownStarted) != 0 || cancellationToken.IsCancellationRequested)
                {
                    return Task.FromResult(new MediaSeekResult(false, "media-seek-canceled", "Seek canceled"));
                }

                var settings = currentSettingsProvider();
                decimal step = seconds ?? ResolveSeekStep(settings?.Hotkeys.Media);
                if (!MediaSeekStep.IsValid(step))
                {
                    return Task.FromResult(new MediaSeekResult(false, "media-seek-invalid-step", MediaSeekStep.InputHelp));
                }

                if (_queuedSeeks >= 16)
                {
                    logger.Info("MediaSeekService", () => $"media-seek-queue-full | capacity=16 source={NormalizeMediaCommandSource(source)}");
                    return Task.FromResult(new MediaSeekResult(false, "media-seek-busy", "Seeking is busy"));
                }

                _queuedSeeks++;
                int version = BeginMediaFeedbackRequest();
                Task predecessor = _mediaSendOrderTail;
                Task<MediaSeekResult> operation = ProcessSeekAsync(predecessor, backward ? -step : step, version, NormalizeMediaCommandSource(source), MediaPlayerPreference.From(settings), cancellationToken);
                _mediaSendOrderTail = Task.WhenAll(predecessor, operation).ContinueWith(static _ => { }, CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                TrackMediaOperation(operation);
                return operation;
            }
        }

        private async Task<MediaSeekResult> ProcessSeekAsync(Task predecessor, decimal offset, int version, string source, MediaPlayerPreference preference, CancellationToken cancellationToken)
        {
            long started = Stopwatch.GetTimestamp();
            using var queueTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(3), _mediaTimeProvider);
            using var queueDeadline = CancellationTokenSource.CreateLinkedTokenSource(_mediaShutdownCts.Token, cancellationToken, queueTimeout.Token);
            await Task.Yield();
            MediaSeekResult result;
            try
            {
                await predecessor.WaitAsync(queueDeadline.Token).ConfigureAwait(false);
                queueDeadline.Token.ThrowIfCancellationRequested();
                result = await _mediaSeekService.SeekAsync(offset, preference, queueDeadline.Token).ConfigureAwait(false);
                if (result.Code == "media-seek-canceled"
                    && !_mediaShutdownCts.IsCancellationRequested
                    && !cancellationToken.IsCancellationRequested
                    && queueTimeout.IsCancellationRequested)
                {
                    result = result with { Code = "media-seek-timeout", Message = "Seeking timed out" };
                }
            }
            catch (OperationCanceledException)
            {
                result = _mediaShutdownCts.IsCancellationRequested || cancellationToken.IsCancellationRequested
                    ? new(false, "media-seek-canceled", "Seek canceled")
                    : new(false, "media-seek-timeout", "Seeking timed out");
            }
            catch (Exception ex)
            {
                logger.Warning("MediaSeekService", "media-seek-operation-failed", nameof(ProcessSeekAsync), ex);
                result = new(false, "media-seek-failed", "Seeking failed");
            }
            finally
            {
                lock (_mediaLifecycleLock) _queuedSeeks--;
            }

            try
            {
                if (Volatile.Read(ref _mediaShutdownStarted) == 0)
                {
                    if (!cancellationToken.IsCancellationRequested && version == Volatile.Read(ref _latestMediaOverlayRequestVersion))
                    {
                        if (result.PositionChangeText is { } positionChange)
                        {
                            string header = result.Code == "media-seek-limit" ? result.Message : offset > 0 ? "Seek forward" : "Seek backward";
                            overlay.ShowMediaTrack(header, result.Track?.Title ?? "Track information unavailable", result.Track?.Artist, positionChange,
                                () => !cancellationToken.IsCancellationRequested && IsMediaFeedbackCurrent(version),
                                icon: offset > 0 ? OverlayIcon.SeekForward : OverlayIcon.SeekBackward,
                                artwork: result.Artwork,
                                sourceAppUserModelId: result.SourceAppUserModelId,
                                albumTitle: result.Track?.Album);
                        }
                        else
                        {
                            overlay.Show(result.Message, isCurrent: () => !cancellationToken.IsCancellationRequested && IsMediaFeedbackCurrent(version), icon: OverlayIcon.Information);
                        }
                    }
                    logger.Log(result.Success ? LogLevel.Debug : LogLevel.Info, "MediaSeekService",
                        () => FormattableString.Invariant($"media-seek-result | code={result.Code} offsetSeconds={offset} previousSeconds={result.PreviousPositionSeconds?.ToString("F3", CultureInfo.InvariantCulture) ?? "none"} targetSeconds={result.TargetPositionSeconds?.ToString("F3", CultureInfo.InvariantCulture) ?? "none"} elapsedMs={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1} source={source}"));
                    mediaHistoryRecorder?.Invoke(new ExecutionHistoryEntry(
                        OpId: $"media-seek:{Guid.NewGuid():N}", TimestampUtc: DateTimeOffset.UtcNow,
                        Kind: ExecutionHistoryKind.Media, Source: source,
                        Action: offset > 0 ? "media-seek-forward" : "media-seek-backward",
                        Success: result.Success, Skipped: false, Summary: result.Message,
                        Reason: result.Success ? null : result.Message, DiagCode: result.Code,
                        ElapsedMs: Stopwatch.GetElapsedTime(started).TotalMilliseconds));
                }
            }
            catch (Exception ex)
            {
                logger.Warning("MediaSeekService", "media-seek-feedback-failed", nameof(ProcessSeekAsync), ex);
            }

            return result;
        }
    }
}
