using Windows.Media.Control;

namespace AudioPilot.Platform
{
    public static partial class MediaKeyHelper
    {
        internal static async Task<IMediaPlaybackSession?> GetPlaybackSessionAsync(MediaPlayerPreference preference, CancellationToken cancellationToken)
        {
            var (session, _) = await GetSingleMediaSessionAsync("media-playback", preference, cancellationToken).ConfigureAwait(false);
            return session == null ? null : new NativePlaybackSession(session);
        }

        private static async Task<(GlobalSystemMediaTransportControlsSession? Session, bool RequirePlaying)> GetSingleMediaSessionAsync(string operation, MediaPlayerPreference preference, CancellationToken cancellationToken)
        {
            SystemMediaManagerLease lease = await GetSystemMediaManagerAsync(cancellationToken).ConfigureAwait(false);
            SystemMediaSessionState state = ReadSystemMediaSessionState(lease);
            try
            {
                var (selected, reason) = preference.Select(state.Sessions, state.Current);
                GetLogger()?.Debug("MediaKeyHelper", () => $"{operation}-selection | reason={reason} sessions={state.Sessions.Count} source={(selected == null ? "none" : GetSafeSessionSourceForLog(selected))}");
                return (selected, reason == "only-playing");
            }
            catch (NotSupportedException)
            {
                GetLogger()?.Info("MediaKeyHelper", $"{operation}-selection-unavailable | reason=ambiguous-session sessions={state.Sessions.Count}");
                throw;
            }
        }

        /// <summary>Preserves the current target even when another session supports more controls; ambiguous fallbacks are rejected.</summary>
        internal static (T? Session, string Reason) SelectSingleMediaSession<T>(IReadOnlyList<T> sessions, T? current, Func<T, bool> isPlaying) where T : class
            => current != null ? (current, "current") : SelectWithoutCurrent(sessions, isPlaying);

        internal static (T? Session, string Reason) SelectWithoutCurrent<T>(IReadOnlyList<T> sessions, Func<T, bool> isPlaying)
        {
            if (sessions.Count == 0) return (default, "none");
            if (sessions.Count == 1) return (sessions[0], "only-session");

            T? selected = default;
            bool found = false;
            foreach (T candidate in sessions)
            {
                if (!isPlaying(candidate)) continue;
                if (found) throw new NotSupportedException("Multiple playing sessions have no designated current session.");
                selected = candidate;
                found = true;
            }

            return found ? (selected, "only-playing") : throw new NotSupportedException("No unambiguous media session.");
        }

        private static async Task<bool> IsSessionPresentAsync(GlobalSystemMediaTransportControlsSession session, CancellationToken cancellationToken)
        {
            SystemMediaManagerLease lease = await GetSystemMediaManagerAsync(cancellationToken).ConfigureAwait(false);
            var state = ReadSystemMediaSessionState(lease);
            return IsSessionPresent(session, state.Current, state.Sessions);
        }

        // GetCurrentSession can return a different WinRT object from GetSessions for
        // the same player. An in-flight operation must remain guarded in either view.
        internal static bool IsSessionPresent<T>(T target, T? current, IReadOnlyList<T> sessions) where T : class
        {
            if (Equals(target, current)) return true;
            for (int i = 0; i < sessions.Count; i++)
                if (Equals(target, sessions[i])) return true;
            return false;
        }

        private sealed class NativePlaybackSession(GlobalSystemMediaTransportControlsSession session) : IMediaPlaybackSession
        {
            public Task<bool> IsPresentAsync(CancellationToken cancellationToken) => IsSessionPresentAsync(session, cancellationToken);

            public MediaPlaybackState ReadState()
            {
                var info = session.GetPlaybackInfo();
                return new(info.PlaybackStatus, info.Controls.IsPlayEnabled, info.Controls.IsPauseEnabled, info.Controls.IsPlayPauseToggleEnabled);
            }

            public Task<bool> SetPlayingAsync(bool playing) => playing ? session.TryPlayAsync().AsTask() : session.TryPauseAsync().AsTask();

            public Task<bool> TogglePlayPauseAsync() => session.TryTogglePlayPauseAsync().AsTask();
        }
    }
}
