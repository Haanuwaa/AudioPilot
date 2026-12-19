using AudioPilot.Models;
using Windows.Media.Control;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;

namespace AudioPilot.Platform;

internal readonly record struct MediaPlayerPreference(string? Source, bool AllowFallback)
{
    internal static MediaPlayerPreference From(Settings? settings) =>
        BrowserMedia.Resolve(settings?.Hotkeys.Media.PreferredPlayer, settings?.Hotkeys.Media.AllowPlayerFallback == true, Services.Browser.BrowserHub.Pin);

    public bool Automatic => string.IsNullOrEmpty(Source);

    public static bool IsValid(string? source) =>
        !string.IsNullOrWhiteSpace(source) && source.Length <= 512 && source == source.Trim()
        && !source.Any(char.IsControl)
        && !source.StartsWith("tab:", StringComparison.OrdinalIgnoreCase)
        && (!source.StartsWith(BrowserMedia.SitePrefix, StringComparison.OrdinalIgnoreCase)
            || Services.Browser.BrowserHub.IsValidSite(source[BrowserMedia.SitePrefix.Length..]))
        && !source.EndsWith(BrowserMediaSourceResolver.PrivateBrowsingSuffix, StringComparison.OrdinalIgnoreCase);

    // App IDs are opaque. In particular, never equate browser tabs by title or by a common executable prefix.
    internal (T? Player, bool UseAutomatic) Resolve<T>(IReadOnlyList<T> sessions, T? current,
        Func<T, string?> source, Func<T, bool> playing) where T : class
    {
        if (Automatic) return (null, true);
        if (current != null && string.Equals(Source, source(current), StringComparison.OrdinalIgnoreCase))
            return (current, false);

        T? match = null;
        T? active = null;
        int count = 0;
        for (int i = 0; i < sessions.Count; i++)
        {
            T item = sessions[i];
            if (!string.Equals(Source, source(item), StringComparison.OrdinalIgnoreCase)) continue;
            if (++count == 1)
            {
                match = item;
                continue;
            }

            // A paused single session is a valid Play target. Only inspect playback for competing sessions.
            if (count == 2 && playing(match!)) active = match;
            if (!playing(item)) continue;
            if (active != null) return (null, false);
            active = item;
        }
        return (count == 1 ? match : active, count == 0 && AllowFallback);
    }

    internal (Session? Player, bool UseAutomatic) Resolve(IReadOnlyList<Session> sessions, Session? current) =>
        Resolve(sessions, current, static s => s.SourceAppUserModelId,
            static s => s.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing);

    internal (Session? Player, string Reason) Select(IReadOnlyList<Session> sessions, Session? current)
    {
        var (player, automatic) = Resolve(sessions, current);
        return automatic ? MediaKeyHelper.SelectSingleMediaSession(sessions, current,
            static session => session.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
            : (player, "preferred");
    }
}
