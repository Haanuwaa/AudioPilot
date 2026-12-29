using AudioPilot.Logging;
using AudioPilot.Models;
using Windows.Storage.Streams;

namespace AudioPilot.Services.Audio
{
    public sealed record MediaSeekResult(bool Success, string Code, string Message, double? TargetPositionSeconds = null, double? PreviousPositionSeconds = null)
    {
        internal MediaSeekTrackIdentity? Track { get; init; }
        internal IRandomAccessStreamReference? Artwork { get; init; }
        internal string? SourceAppUserModelId { get; init; }
        internal bool ShowFractionalPosition { get; init; }

        internal string? PositionChangeText => Success && PreviousPositionSeconds is double previous && TargetPositionSeconds is double target
            ? FormatPositionChange(previous, target, ShowFractionalPosition) : null;

        private static string FormatPositionChange(double previous, double target, bool fractional)
        {
            string positions = $"{FormatPosition(previous, fractional)} → {FormatPosition(target, fractional)}";
            return fractional
                ? positions + FormattableString.Invariant($" ({Math.Round(target - previous, 1, MidpointRounding.AwayFromZero):+0.#;-0.#;0}s)")
                : positions;
        }

        private static string FormatPosition(double seconds, bool fractional)
        {
            long tenths = fractional ? (long)Math.Round(seconds * 10, MidpointRounding.AwayFromZero) : 0;
            long totalSeconds = fractional ? tenths / 10 : (long)seconds;
            string position = totalSeconds >= 3600
                ? FormattableString.Invariant($"{totalSeconds / 3600}:{totalSeconds / 60 % 60:00}:{totalSeconds % 60:00}")
                : FormattableString.Invariant($"{totalSeconds / 60}:{totalSeconds % 60:00}");
            return fractional ? position + FormattableString.Invariant($".{tenths % 10}") : position;
        }

        internal static string DescribeAcceptedSeek(string direction, double previous, double target, bool fractional) =>
            $"Seek {direction}: {FormatPositionChange(previous, target, fractional)}";
    }

    internal sealed record MediaSeekTrackIdentity(string Title, string Artist, string Album, int TrackNumber);

    internal static class MediaTimelinePosition
    {
        internal static double ProjectSeconds(TimeSpan position, double rate, DateTimeOffset updatedAt, DateTimeOffset now)
        {
            if (updatedAt <= DateTimeOffset.UnixEpoch || updatedAt >= now || rate <= 0 || !double.IsFinite(rate))
                return position.TotalSeconds;

            return position.TotalSeconds + (now - updatedAt).TotalSeconds * rate;
        }

        // A live stream or DVR window need not have a fixed, zero-based clock.
        internal static long DisplaySeconds(TimeSpan position, TimeSpan start, TimeSpan end, double rate,
            DateTimeOffset updatedAt, DateTimeOffset now)
        {
            if (start != TimeSpan.Zero || end <= position || end == TimeSpan.MaxValue)
                return position.Ticks / TimeSpan.TicksPerSecond;

            double projected = ProjectSeconds(position, rate, updatedAt, now);
            return (long)Math.Min(projected, end.TotalSeconds);
        }
    }

    internal readonly record struct MediaSeekTimeline(
        bool CanSeek, bool IsPlaying, double PlaybackRate, TimeSpan Position,
        TimeSpan Minimum, TimeSpan Maximum, DateTimeOffset UpdatedAt, MediaSeekTrackIdentity? TrackIdentity)
    {
        internal IRandomAccessStreamReference? Artwork { get; init; }
        internal string? SourceAppUserModelId { get; init; }
    }

    internal interface IMediaSeekSession
    {
        Task<bool> IsPresentAsync(CancellationToken cancellationToken);
        object Identity { get; }
        Task<MediaSeekTimeline> ReadAsync(CancellationToken cancellationToken);
        Task<bool> SeekAsync(long positionTicks);
    }

    /// <summary>Serializes relative seeks and briefly retains accepted positions while a player's timeline catches up.</summary>
    internal sealed class MediaSeekService(
        Func<CancellationToken, Task<IMediaSeekSession?>>? sessionProvider = null,
        TimeProvider? timeProvider = null,
        Logger? logger = null,
        int timeoutMs = 2000)
    {
        private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private Task<bool>? _submittedCommand;
        private IMediaSeekSession? _submittedSession;
        private PendingPosition? _submittedPosition;
        private PendingPosition? _pending;
        private int _generation;

        private sealed record PendingPosition(object Session, MediaSeekTimeline Timeline, TimeSpan Target, DateTimeOffset SentAt, DateTimeOffset EvidenceExpiresAt, int Generation);

        internal void InvalidatePosition()
        {
            Interlocked.Increment(ref _generation);
            Interlocked.Exchange(ref _pending, null);
        }

        public Task<MediaSeekResult> SeekAsync(decimal offsetSeconds, CancellationToken cancellationToken = default) =>
            SeekAsync(offsetSeconds, default, cancellationToken);

        internal async Task<MediaSeekResult> SeekAsync(decimal offsetSeconds, MediaPlayerPreference preference, CancellationToken cancellationToken)
        {
            if (!MediaSeekStep.IsValid(Math.Abs(offsetSeconds)))
            {
                return new(false, "media-seek-invalid-step", MediaSeekStep.InputHelp);
            }

            bool fractional = decimal.Truncate(offsetSeconds) != offsetSeconds;
            using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(timeoutMs), _time);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            bool entered = false;
            bool submitted = false;
            MediaSeekResult result;
            try
            {
                await _gate.WaitAsync(deadline.Token).ConfigureAwait(false);
                entered = true;
                if (preference.IsTab()) return await BrowserMedia.SeekAsync(preference, offsetSeconds, deadline.Token).ConfigureAwait(false);
                if (_submittedCommand is { IsCompleted: false })
                {
                    if (_submittedSession == null || await _submittedSession.IsPresentAsync(deadline.Token).WaitAsync(deadline.Token).ConfigureAwait(false))
                    {
                        return new(false, "media-seek-busy", "Previous seek is still pending");
                    }

                    _submittedCommand = null;
                    _submittedPosition = null;
                    InvalidatePosition();
                    logger?.Info("MediaSeekService", "media-seek-pending-retired | reason=session-removed");
                }
                _submittedSession = null;

                if (_submittedCommand is { IsCompletedSuccessfully: true, Result: true } &&
                    _submittedPosition is { } completedPosition && completedPosition.Generation == Volatile.Read(ref _generation))
                {
                    _pending = completedPosition;
                }
                _submittedCommand = null;
                _submittedPosition = null;
                IMediaSeekSession? session = await (sessionProvider?.Invoke(deadline.Token) ?? MediaKeyHelper.GetSeekSessionAsync(preference, deadline.Token))
                    .WaitAsync(deadline.Token).ConfigureAwait(false);
                if (session == null)
                {
                    _pending = null;
                    return new(false, "media-seek-no-session", preference.Automatic ? "No media session detected" : "Preferred player unavailable");
                }

                MediaSeekTimeline timeline = await session.ReadAsync(deadline.Token).WaitAsync(deadline.Token).ConfigureAwait(false);
                deadline.Token.ThrowIfCancellationRequested();
                if (!timeline.CanSeek)
                {
                    _pending = null;
                    logger?.Info("MediaSeekService", "media-seek-unavailable | reason=position-control-disabled");
                    return new(false, "media-seek-unavailable", "Seeking unavailable");
                }

                if (timeline.Minimum < TimeSpan.Zero || timeline.Maximum <= timeline.Minimum)
                {
                    _pending = null;
                    logger?.Info("MediaSeekService", () => FormattableString.Invariant(
                        $"media-seek-timeline-unavailable | positionSeconds={timeline.Position.TotalSeconds:F3} minimumSeconds={timeline.Minimum.TotalSeconds:F3} maximumSeconds={timeline.Maximum.TotalSeconds:F3}"));
                    return new(false, "media-seek-timeline-unavailable", "Player timeline unavailable");
                }

                DateTimeOffset now = _time.GetUtcNow();
                int generation = Volatile.Read(ref _generation);
                double position = ProjectPosition(timeline.Position, timeline, timeline.UpdatedAt, now);
                PendingPosition? previous = _pending;
                _pending = null;
                DateTimeOffset evidenceExpiresAt = now.AddSeconds(2);
                if (previous is { } pending && Equals(pending.Session, session.Identity)
                    && pending.Generation == generation && timeline.TrackIdentity != null
                    && timeline.TrackIdentity == pending.Timeline.TrackIdentity
                    && timeline.Minimum == pending.Timeline.Minimum && timeline.Maximum == pending.Timeline.Maximum
                    && timeline.IsPlaying == pending.Timeline.IsPlaying && timeline.PlaybackRate == pending.Timeline.PlaybackRate
                    && timeline.Position == pending.Timeline.Position && timeline.UpdatedAt == pending.Timeline.UpdatedAt
                    && now >= pending.SentAt)
                {
                    _pending = pending;
                    if (now >= pending.EvidenceExpiresAt)
                    {
                        return new(false, "media-seek-position-pending", "Waiting for player position");
                    }

                    // Repeated seeks must not extend how long we trust an unchanged player timeline.
                    evidenceExpiresAt = pending.EvidenceExpiresAt;
                    position = ProjectPosition(pending.Target, timeline, pending.SentAt, now);
                }

                double targetSeconds = Math.Clamp(position + (double)offsetSeconds, timeline.Minimum.TotalSeconds, timeline.Maximum.TotalSeconds);
                TimeSpan target = targetSeconds >= timeline.Maximum.TotalSeconds ? timeline.Maximum
                    : targetSeconds <= timeline.Minimum.TotalSeconds ? timeline.Minimum : TimeSpan.FromSeconds(targetSeconds);
                if (Math.Abs(target.TotalSeconds - position) < 0.001)
                {
                    return new(true, "media-seek-limit", offsetSeconds > 0 ? "End of seekable media" : "Start of seekable media", target.TotalSeconds, position)
                    {
                        Track = timeline.TrackIdentity,
                        Artwork = timeline.Artwork,
                        SourceAppUserModelId = timeline.SourceAppUserModelId,
                        ShowFractionalPosition = fractional,
                    };
                }

                deadline.Token.ThrowIfCancellationRequested();
                _submittedSession = session;
                _submittedPosition = new(session.Identity, timeline with { Artwork = null }, target, now, evidenceExpiresAt, generation);
                submitted = true;
                _submittedCommand = session.SeekAsync(target.Ticks);
                // Our deadline stops waiting, not the player request; observe faults that arrive after we return.
                _ = _submittedCommand.ContinueWith(static task => _ = task.Exception, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                bool accepted = await _submittedCommand.WaitAsync(deadline.Token).ConfigureAwait(false);
                deadline.Token.ThrowIfCancellationRequested();
                if (accepted) _pending = _submittedPosition;
                _submittedSession = null;
                _submittedCommand = null;
                _submittedPosition = null;
                string direction = offsetSeconds > 0 ? "forward" : "backward";
                result = accepted
                    ? new(true, "media-seek-accepted", MediaSeekResult.DescribeAcceptedSeek(direction, position, target.TotalSeconds, fractional), target.TotalSeconds, position)
                    {
                        Track = timeline.TrackIdentity,
                        Artwork = timeline.Artwork,
                        SourceAppUserModelId = timeline.SourceAppUserModelId,
                        ShowFractionalPosition = fractional,
                    }
                    : new(false, "media-seek-rejected", "Player could not seek");
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested)
            {
                if (entered) _pending = null;
                result = new(false, submitted ? "media-seek-unconfirmed" : cancellationToken.IsCancellationRequested ? "media-seek-canceled" : "media-seek-timeout",
                    submitted ? "Seek result unknown" : cancellationToken.IsCancellationRequested ? "Seek canceled" : "Seeking timed out");
            }
            catch (NotSupportedException ex) when (!submitted || MediaKeyHelper.IsDefiniteMediaCommandRejection(ex))
            {
                if (entered) _pending = null;
                result = new(false, "media-seek-unavailable", "Seeking unavailable");
            }
            catch (Exception ex)
            {
                if (entered) _pending = null;
                bool uncertain = submitted && !MediaKeyHelper.IsDefiniteMediaCommandRejection(ex);
                logger?.Warning("MediaSeekService", uncertain ? "media-seek-unconfirmed" : "media-seek-failed", nameof(SeekAsync), ex);
                result = uncertain ? new(false, "media-seek-unconfirmed", "Seek result unknown")
                    : submitted ? new(false, "media-seek-rejected", "Player could not seek")
                    : new(false, "media-seek-failed", "Seeking failed");
            }
            finally
            {
                if (entered)
                {
                    if (_submittedCommand is null || (_submittedCommand.IsCompleted &&
                        (!_submittedCommand.IsCompletedSuccessfully || !_submittedCommand.Result)))
                    {
                        _submittedCommand = null;
                        _submittedSession = null;
                        _submittedPosition = null;
                    }
                    _gate.Release();
                }
            }

            return result;
        }

        private static double ProjectPosition(TimeSpan position, MediaSeekTimeline timeline, DateTimeOffset updatedAt, DateTimeOffset now)
        {
            double seconds = MediaTimelinePosition.ProjectSeconds(position, timeline.IsPlaying ? timeline.PlaybackRate : 0, updatedAt, now);
            return Math.Clamp(seconds, timeline.Minimum.TotalSeconds, timeline.Maximum.TotalSeconds);
        }
    }
}
