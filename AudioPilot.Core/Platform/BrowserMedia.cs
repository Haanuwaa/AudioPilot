using AudioPilot.Services.Browser;
using Status = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace AudioPilot.Platform;

internal static class BrowserMedia
{
    internal const string SitePrefix = "site:";
    private const string TabPrefix = "tab:";

    // Bind once at enqueue time. A replacement document, a new connection or a new pin
    // must never inherit commands that were queued for the previous player.
    internal static MediaPlayerPreference Resolve(string? source, bool fallback, string? pin)
    {
        if (pin != null)
            return pin.StartsWith("app:", StringComparison.Ordinal)
                ? new(pin[4..], false) : new(TabPrefix + pin, false);

        if (source?.StartsWith(SitePrefix, StringComparison.OrdinalIgnoreCase) != true)
            return new(source, fallback);

        string site = source[SitePrefix.Length..];
        BrowserTab? match = null;
        foreach (var tab in BrowserHub.Tabs)
        {
            if (!site.Equals(tab.Site, StringComparison.OrdinalIgnoreCase)) continue;
            if (match != null) return new(TabPrefix, false);
            match = tab;
        }
        return new(TabPrefix + match?.Id, false);
    }

    private static int _discovering;

    private static async Task<(string? Current, List<string> Targets)> DiscoverAsync(
        bool automatic, bool hasTabs, CancellationToken token)
    {
        // A stalled synchronous WinRT call cannot be canceled. Allow cycling
        // through shared tabs without starting more discovery workers behind it.
        if (Interlocked.Exchange(ref _discovering, 1) != 0) return (null, []);
        try
        {
            token.ThrowIfCancellationRequested();
            var manager = await MediaKeyHelper.GetSharedSessionManagerAsync(token).ConfigureAwait(false);
            string? current = automatic && manager.GetCurrentSession() is { } session
                ? "app:" + session.SourceAppUserModelId : null;
            var targets = new List<string>();
            token.ThrowIfCancellationRequested();
            foreach (var entry in manager.GetSessions())
            {
                token.ThrowIfCancellationRequested();
                var id = entry.SourceAppUserModelId;
                if (MediaPlayerPreference.IsValid(id) && (!hasTabs || !BrowserMediaSourceResolver.Installed.IsBrowserSource(id)))
                    targets.Add("app:" + id);
            }
            return (current, targets);
        }
        finally { Volatile.Write(ref _discovering, 0); }
    }

    internal static async Task<bool> CycleAsync(string? preferredSource, CancellationToken token,
        Func<bool, bool, CancellationToken, Task<(string? Current, List<string> Targets)>>? discover = null,
        int timeoutMs = 2000)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(timeoutMs);
        var limit = deadline.Token;
        var (previous, revision) = BrowserHub.CapturePin();
        List<string> targets = [];
        var preference = Resolve(preferredSource, false, previous);
        string? current = preference.Automatic ? null :
            preference.IsTab() ? preference.Source![TabPrefix.Length..] : "app:" + preference.Source;
        bool hasTabs = BrowserHub.Tabs.Any(static tab => tab.HasDirectPlayer);
        try
        {
            var work = Task.Run(() => (discover ?? DiscoverAsync)(preference.Automatic, hasTabs, limit), limit);
            _ = work.ContinueWith(t => _ = t.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            var (active, discovered) = await work.WaitAsync(limit).ConfigureAwait(false);
            current ??= active;
            targets = discovered;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or OperationCanceledException or UnauthorizedAccessException or TimeoutException)
        {
            // Tabs remain useful when the Windows session manager is unavailable.
        }
        if (limit.IsCancellationRequested) return false;
        string? next = NextTarget(current, targets, BrowserHub.Tabs);
        return next != null && BrowserHub.TryCycle(revision, next, limit);
    }

    internal static string? NextTarget(string? current, IEnumerable<string> targets, IReadOnlyList<BrowserTab> tabs)
    {
        // Exclude ambiguous Windows IDs. Ordering must remain stable as playback focus moves.
        var players = targets.GroupBy(x => x, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() == 1)
            .Select(g => g.Key).Order(StringComparer.OrdinalIgnoreCase)
            .Concat(tabs.Where(t => t.HasDirectPlayer).Select(t => t.Id)).ToList();
        if (players.Count == 0) return null;
        int index = current?.StartsWith("app:", StringComparison.Ordinal) == true
            ? players.FindIndex(id => string.Equals(id, current, StringComparison.OrdinalIgnoreCase))
            : players.IndexOf(current ?? "");
        return players[(index + 1) % players.Count];
    }

    internal static bool IsTab(this MediaPlayerPreference player) =>
        player.Source?.StartsWith(TabPrefix, StringComparison.OrdinalIgnoreCase) == true;

    private static BrowserTab? Find(MediaPlayerPreference player)
    {
        foreach (var tab in BrowserHub.Tabs)
            if (player.Source.AsSpan(TabPrefix.Length).SequenceEqual(tab.Id)) return tab;
        return null;
    }

    internal static async Task<MediaOverlaySessionSnapshot> SnapshotAsync(MediaPlayerPreference player, bool strict, CancellationToken token)
    {
        var tab = Find(player);
        if (tab == null) return MediaOverlaySessionSnapshot.Empty;
        if (!await BrowserHub.SendAsync(tab.Id, "status", 0, token).ConfigureAwait(false) || Find(player) is not { } updated)
        {
            if (strict) throw new MediaSnapshotUnavailableException();
            return MediaOverlaySessionSnapshot.Empty;
        }
        return new(updated.Playing ? Status.Playing : Status.Paused, Title(updated), Caption(updated), null, "BrowserTab", (long)updated.Position);
    }

    private static string Caption(BrowserTab tab) => string.IsNullOrEmpty(tab.Browser) ? tab.Site : $"{tab.Site} · {tab.Browser}";

    private static string Title(BrowserTab tab) => string.IsNullOrWhiteSpace(tab.Title) ? tab.Site : tab.Title;

    internal static async Task<MediaKeyHelper.MediaCommandSendOutcome> SendAsync(MediaPlayerPreference player,
        MediaKeyHelper.SystemMediaCommand command, CancellationToken token)
    {
        string action = command switch
        {
            MediaKeyHelper.SystemMediaCommand.NextTrack => "next",
            MediaKeyHelper.SystemMediaCommand.PreviousTrack => "previous",
            _ => "toggle",
        };
        var tab = Find(player);
        var reply = tab == null ? BrowserReply.NotSent : await BrowserHub.SendDetailedAsync(tab.Id, action, 0, token).ConfigureAwait(false);
        return new(reply == BrowserReply.Accepted, MediaKeyHelper.MediaCommandRouteKind.BrowserTab, SuppressFallback: true,
            FailureReason: reply switch
            {
                BrowserReply.Accepted => null,
                BrowserReply.Unconfirmed => "browser-command-unconfirmed",
                _ => tab == null ? "preferred-player-unavailable" : "browser-command-failed",
            });
    }

    internal static async Task<MediaOverlayCommandResult> OverlayAsync(MediaPlayerPreference player,
        MediaOverlayCommand command, Func<Task<bool>> send)
    {
        string? previousTitle = command == MediaOverlayCommand.PlayPause ? null : Find(player)?.Title;
        if (!await send().ConfigureAwait(false))
            return new(command, MediaOverlayResult.Plain(Find(player) == null ? "Preferred player unavailable" : "Browser command unavailable"), "media-browser-failed");
        if (Find(player) is not { } tab)
            return new(command, MediaOverlayResult.Plain("Track information unavailable"), "media-browser-disconnected");
        // A site button can change without its off-document stream following it.
        // Use the same acknowledgement standard as explicit Play and Pause.
        if (command == MediaOverlayCommand.PlayPause && !tab.HasDirectPlayer)
            return new(command, MediaOverlayResult.Plain("Play/pause command sent"), "media-browser-sent");
        string label = command switch
        {
            MediaOverlayCommand.NextTrack => "Next track",
            MediaOverlayCommand.PreviousTrack => "Previous track",
            _ => tab.Playing ? "Currently playing" : "Currently paused",
        };
        // A page may acknowledge its navigation button before updating the title.
        // Confirm the command without presenting the old track as the new one.
        if (command != MediaOverlayCommand.PlayPause && (tab.Title == previousTitle || string.IsNullOrWhiteSpace(tab.Title)))
            return new(command, MediaOverlayResult.Plain(label), "media-browser-sent");
        return new(command, MediaOverlayResult.Track(label, Title(tab), Caption(tab)), "media-browser-sent");
    }

    internal static async Task<MediaPlaybackResult> PlayAsync(MediaPlayerPreference player, bool playing, CancellationToken token)
    {
        string requested = playing ? "Playing" : "Paused";
        if (Find(player) is not { } tab)
            return new(false, "media-playback-unavailable", "Preferred player unavailable", requested);
        var reply = await BrowserHub.SendDetailedAsync(tab.Id, playing ? "play" : "pause", 0, token).ConfigureAwait(false);
        if (reply == BrowserReply.Unconfirmed)
            return new(false, "media-playback-unconfirmed", "Playback request submitted. Its outcome is unknown.", requested, RequestSent: true);
        if (reply == BrowserReply.NotSent)
            return new(false, "media-playback-unavailable", "Browser command unavailable", requested);
        bool accepted = reply == BrowserReply.Accepted;
        var updated = Find(player);
        // A site's toggle can still say Playing after Windows has paused its off-page stream.
        // Only confirm the state of a directly observable player. Never retry the toggle.
        if (accepted && updated is { HasDirectPlayer: true } && updated.Playing == playing)
            return new(true, "media-playback-confirmed", "Playback confirmed.", requested, requested, true, true);
        // A detached player may still be acquiring fresh activity evidence
        // after an accepted click. A mute-only snapshot cannot establish a pause.
        string? observed = updated != null && (updated.HasDirectPlayer || (accepted && updated.Controls != BrowserControls.None))
            ? updated.Playing ? "Playing" : "Paused" : null;
        return new(accepted, accepted ? "media-playback-accepted" : "media-playback-rejected",
            accepted ? "Playback request accepted." : "Browser command unavailable", requested,
            observed, RequestSent: true);
    }

    internal static async Task<MediaSeekResult> SeekAsync(MediaPlayerPreference player, decimal seconds, CancellationToken token)
    {
        // The content script applies the relative step against the current seekable ranges.
        // Never extrapolate a browser position from the Windows session or an old tab snapshot.
        var before = await SnapshotAsync(player, false, token).ConfigureAwait(false);
        if (before.PositionSeconds == null || Find(player) is not { CanSeek: true } tab)
            return new(false, "media-seek-unavailable", "Seeking unavailable");
        var reply = await BrowserHub.SendDetailedAsync(tab.Id, "seek", (double)seconds, token).ConfigureAwait(false);
        if (reply == BrowserReply.NotSent) return new(false, "media-seek-unavailable", "Seeking unavailable");
        if (reply == BrowserReply.Rejected) return new(false, "media-seek-rejected", "Seeking unavailable");
        if (reply == BrowserReply.Unconfirmed || Find(player) is not { } updated)
            return new(false, "media-seek-unconfirmed", "Seek result unknown");
        bool fractional = decimal.Truncate(seconds) != seconds;
        return new(true, "media-seek-accepted",
            MediaSeekResult.DescribeAcceptedSeek(seconds > 0 ? "forward" : "backward", tab.Position, updated.Position, fractional),
            updated.Position, tab.Position)
        {
            Track = new(Title(updated), Caption(updated), "", 0),
            ShowFractionalPosition = fractional,
        };
    }
}
