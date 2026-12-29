using AudioPilot.Logging;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace AudioPilot.Platform
{
    public static partial class MediaKeyHelper
    {
        private static readonly MediaOverlayMetadataReader<GlobalSystemMediaTransportControlsSession, GlobalSystemMediaTransportControlsSessionMediaProperties> SeekMetadataReader = new(
            static session => session.TryGetMediaPropertiesAsync().AsTask(),
            TimeSpan.FromMilliseconds(150));
        internal static async Task<IMediaSeekSession?> GetSeekSessionAsync(MediaPlayerPreference preference, CancellationToken cancellationToken)
        {
            var (session, requirePlaying) = await GetSingleMediaSessionAsync("media-seek", preference, cancellationToken).ConfigureAwait(false);
            return session == null ? null : new NativeSeekSession(session, requirePlaying);
        }

        private static bool CanUseTimeline(MediaSeekTimeline timeline) => timeline.CanSeek && timeline.Minimum >= TimeSpan.Zero && timeline.Maximum > timeline.Minimum;

        internal static (TimeSpan Minimum, TimeSpan Maximum) ResolveSeekBounds(
            TimeSpan startTime,
            TimeSpan endTime,
            TimeSpan minSeekTime,
            TimeSpan maxSeekTime)
        {
            TimeSpan minimum = minSeekTime > startTime ? minSeekTime : startTime;
            TimeSpan maximum = maxSeekTime <= TimeSpan.Zero
                ? endTime
                : (endTime > TimeSpan.Zero && endTime < maxSeekTime ? endTime : maxSeekTime);
            return (minimum, maximum);
        }

        private static MediaSeekTimeline ReadSeekTimeline(GlobalSystemMediaTransportControlsSession session, bool requirePlaying)
        {
            var playback = session.GetPlaybackInfo();
            bool playing = playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            if (!playback.Controls.IsPlaybackPositionEnabled || (requirePlaying && !playing)) return default;

            var timeline = session.GetTimelineProperties();
            (TimeSpan minimum, TimeSpan maximum) = ResolveSeekBounds(
                timeline.StartTime,
                timeline.EndTime,
                timeline.MinSeekTime,
                timeline.MaxSeekTime);
            return new(true, playing, playback.PlaybackRate ?? 1, timeline.Position, minimum, maximum, timeline.LastUpdatedTime, null)
            {
                SourceAppUserModelId = GetSafeSessionSource(session),
            };
        }

        internal sealed class NativeSeekSession(
            GlobalSystemMediaTransportControlsSession session,
            bool requirePlaying) : IMediaSeekSession
        {
            public object Identity => session;
            public Task<bool> IsPresentAsync(CancellationToken cancellationToken) => IsSessionPresentAsync(session, cancellationToken);

            public async Task<MediaSeekTimeline> ReadAsync(CancellationToken cancellationToken)
            {
                MediaSeekTimeline timeline = ReadSeekTimeline(session, requirePlaying);
                if (!CanUseTimeline(timeline))
                {
                    return timeline;
                }

                MediaSeekTrackIdentity? identity = null;
                IRandomAccessStreamReference? artwork = null;
                try
                {
                    var properties = await SeekMetadataReader.ReadAsync(session, cancellationToken).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(properties?.Title))
                    {
                        identity = new(properties.Title, properties.Artist, properties.AlbumTitle, properties.TrackNumber);
                        artwork = MediaOverlayThumbnail.Get(properties);
                    }
                }
                catch (TimeoutException)
                {
                    GetLogger()?.Debug("MediaKeyHelper", "media-seek-metadata-unavailable | reason=timeout");
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (OperationCanceledException)
                {
                    GetLogger()?.Debug("MediaKeyHelper", "media-seek-metadata-unavailable | reason=timeout");
                }
                catch (Exception ex)
                {
                    GetLogger()?.Debug("MediaKeyHelper", $"media-seek-metadata-unavailable | error={ex.GetType().Name}");
                }

                timeline = ReadSeekTimeline(session, requirePlaying);
                GetLogger()?.Log(CanUseTimeline(timeline) ? LogLevel.Debug : LogLevel.Info,
                    "MediaKeyHelper", () => FormattableString.Invariant(
                        $"media-seek-timeline | source={GetSafeSessionSourceForLog(session)} playing={timeline.IsPlaying} canSeek={timeline.CanSeek} positionSeconds={timeline.Position.TotalSeconds:F3} minimumSeconds={timeline.Minimum.TotalSeconds:F3} maximumSeconds={timeline.Maximum.TotalSeconds:F3} updatedAt={timeline.UpdatedAt:O}"));
                return timeline with { TrackIdentity = identity, Artwork = artwork };
            }

            public Task<bool> SeekAsync(long positionTicks) => session.TryChangePlaybackPositionAsync(positionTicks).AsTask();
        }
    }
}
