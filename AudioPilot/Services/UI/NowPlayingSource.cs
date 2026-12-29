using System.Windows.Media.Imaging;
using AudioPilot.Services.Browser;
using AudioPilot.ViewModels;
using Windows.Media.Control;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Status = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace AudioPilot.Services.UI;

internal sealed record PlayerChoice(string? Id, string Name);
internal sealed record PlayerCard(string Source, string Title, string Artist, bool Playing,
    BrowserControls Controls, double Position, double Duration, BitmapSource? Artwork = null, Session? Session = null);
internal sealed record PlayerView(long Revision, string? Pin, PlayerChoice[] Choices, PlayerCard? Card);

/// <summary>Lives only for the lifetime of the explicit media panel. No synthetic media keys.</summary>
internal sealed class NowPlayingSource
{
    private static readonly MediaOverlayMetadataReader<Session, GlobalSystemMediaTransportControlsSessionMediaProperties> Metadata =
        new(static player => player.TryGetMediaPropertiesAsync().AsTask(), TimeSpan.FromMilliseconds(250));
    private Session? _seekTarget;
    private MediaSeekService? _seek;
    private static int _reading;

    internal static PlayerCard FromTab(BrowserTab tab)
    {
        var controls = tab.Controls ?? (tab.HasDirectPlayer ? BrowserControls.Playback : BrowserControls.None);
        if (tab.CanSeek) controls |= BrowserControls.Seek;
        return new(tab.Id, tab.Title, Caption(tab), tab.Playing, controls, tab.Position, tab.Duration);
    }

    private static string Caption(BrowserTab tab) => tab.Browser.Length == 0 ? tab.Site : $"{tab.Site} · {tab.Browser}";

    internal static void AddWindowsChoices(List<PlayerChoice> choices, IEnumerable<string> ids, CancellationToken token)
    {
        var apps = ids.Where(MediaPlayerPreference.IsValid)
            .GroupBy(id => id, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);
        foreach (var app in apps)
        {
            token.ThrowIfCancellationRequested();
            // Resolve the caption even when Windows can show a current session but its app ID is ambiguous for pinning.
            string name = MediaPlayerOption.NameFor(app.Key, allowDiscovery: true);
            if (app.Count() == 1) choices.Add(new("app:" + app.Key, name));
        }
    }

    internal static async Task<PlayerView?> ReadAsync(MediaPlayerPreference preferred, CancellationToken token)
    {
        // Do not pile up native workers if Windows stalls, including across open/close cycles.
        if (Interlocked.Exchange(ref _reading, 1) != 0) return null;
        try
        {
            var (pin, revision) = BrowserHub.CapturePin();
            var target = BrowserMedia.Resolve(preferred.Source, preferred.AllowFallback, pin);
            var choices = new List<PlayerChoice>();
            Session? selected = null;
            try
            {
                var manager = await MediaKeyHelper.GetSharedSessionManagerAsync(token).ConfigureAwait(false);
                var sessions = manager.GetSessions();
                AddWindowsChoices(choices, sessions.Select(s => s.SourceAppUserModelId), token);
                if (!target.IsTab()) selected = target.Select(sessions, manager.GetCurrentSession()).Player;
            }
            catch (Exception) when (!token.IsCancellationRequested) { selected = null; }

            PlayerCard? card = null;
            if (target.IsTab())
            {
                try { await BrowserMedia.SnapshotAsync(target, true, token).ConfigureAwait(false); }
                catch (Exception) when (!token.IsCancellationRequested) { target = default; }
            }
            foreach (var tab in BrowserHub.Tabs)
            {
                choices.Add(new(tab.Id, tab.Title.Length == 0 ? Caption(tab) : $"{Caption(tab)} · {tab.Title}"));
                if (target.IsTab() && target.Source == "tab:" + tab.Id) card = FromTab(tab);
            }

            if (selected != null)
            {
                try { card = await ReadWindowsAsync(selected, token).ConfigureAwait(false); }
                catch (Exception) when (!token.IsCancellationRequested) { card = null; }
            }
            token.ThrowIfCancellationRequested();
            return BrowserHub.CapturePin().Revision == revision ? new(revision, pin, choices.ToArray(), card) : null;
        }
        finally { Volatile.Write(ref _reading, 0); }
    }

    private static async Task<PlayerCard> ReadWindowsAsync(Session session, CancellationToken token)
    {
        var id = session.SourceAppUserModelId;
        var playback = session.GetPlaybackInfo();
        bool playing = playback.PlaybackStatus == Status.Playing;
        BrowserControls controls = BrowserControls.None;
        if (MediaKeyHelper.SupportsSystemMediaCommand(playback, MediaKeyHelper.SystemMediaCommand.PlayPause)) controls |= BrowserControls.Playback;
        if (playback.Controls.IsNextEnabled) controls |= BrowserControls.Next;
        if (playback.Controls.IsPreviousEnabled) controls |= BrowserControls.Previous;
        double position = 0, duration = 0;
        try
        {
            var time = session.GetTimelineProperties();
            if (time.StartTime == TimeSpan.Zero && time.EndTime > TimeSpan.Zero && time.EndTime != TimeSpan.MaxValue)
            {
                duration = time.EndTime.TotalSeconds;
                position = MediaTimelinePosition.DisplaySeconds(time.Position, time.StartTime, time.EndTime,
                    playing ? playback.PlaybackRate ?? 1 : 0, time.LastUpdatedTime, DateTimeOffset.UtcNow);
            }
            var (minimum, maximum) = MediaKeyHelper.ResolveSeekBounds(time.StartTime, time.EndTime, time.MinSeekTime, time.MaxSeekTime);
            if (playback.Controls.IsPlaybackPositionEnabled && maximum > minimum && minimum >= TimeSpan.Zero)
                controls |= BrowserControls.Seek;
        }
        catch (Exception) { /* Optional timeline. */ }

        string title = "", artist = "";
        BitmapSource? art = null;
        try
        {
            var info = await Metadata.ReadAsync(session, token).ConfigureAwait(false);
            title = info?.Title ?? "";
            artist = info?.Artist ?? "";
            if (MediaOverlayThumbnail.Get(info) is { } thumbnail)
                art = await MediaOverlayArtwork.LoadAsync(thumbnail, title, artist, token, id, info?.AlbumTitle).ConfigureAwait(false);
        }
        catch (Exception) when (!token.IsCancellationRequested) { /* Transport can work without metadata. */ }
        return new("app:" + id, title, artist, playing, controls, position, duration, art, session);
    }

    internal async Task<bool> SendAsync(PlayerView shown, BrowserControls action, decimal seconds, CancellationToken token)
    {
        if (shown.Card is not { } card || (card.Controls & action) == 0 || BrowserHub.CapturePin().Revision != shown.Revision)
            return false;
        token.ThrowIfCancellationRequested();
        if (action is not (BrowserControls.Playback or BrowserControls.Previous or BrowserControls.Next or BrowserControls.Seek))
            return false;
        var command = action switch
        {
            BrowserControls.Previous => MediaKeyHelper.SystemMediaCommand.PreviousTrack,
            BrowserControls.Next => MediaKeyHelper.SystemMediaCommand.NextTrack,
            _ => MediaKeyHelper.SystemMediaCommand.PlayPause,
        };
        if (card.Session is not { } session)
        {
            var tab = BrowserHub.Tabs.FirstOrDefault(t => t.Id == card.Source);
            if (tab == null || (FromTab(tab).Controls & action) == 0) return false;
            var bound = BrowserMedia.Resolve(null, false, tab.Id);
            return action == BrowserControls.Seek
                ? (await BrowserMedia.SeekAsync(bound, seconds, token).ConfigureAwait(false)).Success
                : (await BrowserMedia.SendAsync(bound, command, token).ConfigureAwait(false)).Sent;
        }
        var target = new MediaKeyHelper.NativeSeekSession(session, false);
        if (!await target.IsPresentAsync(token).ConfigureAwait(false) || BrowserHub.CapturePin().Revision != shown.Revision)
            return false;
        if (action != BrowserControls.Seek)
        {
            _seek?.InvalidatePosition();
            return await MediaKeyHelper.SendBoundAsync(session, command, token).ConfigureAwait(false);
        }
        if (!Equals(session, _seekTarget))
        {
            _seekTarget = session;
            _seek = new(_ => Task.FromResult<IMediaSeekSession?>(target));
        }
        return (await _seek!.SeekAsync(seconds, token).ConfigureAwait(false)).Success;
    }
}
