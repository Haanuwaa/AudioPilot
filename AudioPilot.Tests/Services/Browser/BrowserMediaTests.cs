using AudioPilot.Models;
using AudioPilot.Services.Browser;

namespace AudioPilot.Tests.Services.Browser;

[Collection("RuntimeTuningConfigIsolation")]
public sealed class BrowserMediaTests
{
    [Theory]
    [InlineData("site:music.example", true)]
    [InlineData("site:music.example/path", false)]
    [InlineData("site:music.example?playlist=123", false)]
    [InlineData("tab:temporary", false)]
    [InlineData("SITE:", false)]
    [InlineData("Spotify", true)]
    public void OnlyPersistentPlayerIdentitiesCanBeSaved(string id, bool valid) =>
        Assert.Equal(valid, MediaPlayerPreference.IsValid(id));

    [Fact]
    public void CycleAdvancesFromTheSelectedPlayerAndSkipsAmbiguousApplications()
    {
        BrowserTab[] tabs = [new("one", "music.example", "Synthetic", true, true, false, 12, 30, true, 0.5)];
        string[] targets = ["app:Spotify", "app:Browser", "app:browser"];
        Assert.Equal("one", BrowserMedia.NextTarget("app:spotify", targets, tabs));
        Assert.Equal("app:Spotify", BrowserMedia.NextTarget("one", targets, tabs));
        Assert.Equal("app:Spotify", BrowserMedia.NextTarget("closed", targets, tabs));
        Assert.Null(BrowserMedia.NextTarget(null, [], [tabs[0] with { Volume = -1 }]));
        Assert.Null(BrowserMedia.NextTarget(null, [], []));
    }

    [Fact]
    public void CycleCannotOverrideNewerPinChangesOrShutdown()
    {
        var token = TestContext.Current.CancellationToken;
        try
        {
            BrowserHub.Pin = null;
            var (_, revision) = BrowserHub.CapturePin();
            BrowserHub.Pin = "app:Spotify";
            Assert.False(BrowserHub.TrySetTabPin(revision, null));
            BrowserHub.Pin = null;
            Assert.False(BrowserHub.TryCycle(revision, "app:Other", token));
            revision = BrowserHub.CapturePin().Revision;
            Assert.False(BrowserHub.TrySetTabPin(revision, "app:Other"));
            Assert.False(BrowserHub.TrySetTabPin(revision, "missing"));
            BrowserHub.Stop();
            Assert.False(BrowserHub.TryCycle(revision, "app:Other", token));
            Assert.Null(BrowserHub.Pin);
        }
        finally { BrowserHub.Stop(); }
    }

    [Fact]
    public async Task CycleReturnsOnTimeoutAndDoesNotApplyLateDiscovery()
    {
        var token = TestContext.Current.CancellationToken;
        var discovery = new TaskCompletionSource<(string? Current, List<string> Targets)>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            BrowserHub.Pin = "app:Spotify";
            var cycling = BrowserMedia.CycleAsync(null, token, (_, _, _) => discovery.Task, 100);
            Assert.False(await cycling.WaitAsync(TimeSpan.FromSeconds(5), token));
            discovery.SetResult((null, ["app:Other"]));
            Assert.Equal("app:Spotify", BrowserHub.Pin);
        }
        finally
        {
            discovery.TrySetCanceled(token);
            BrowserHub.Stop();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ToggleOnlyAnnouncesPlaybackStateForADirectPlayer(bool playing)
    {
        var tab = new BrowserTab("one", "radio.example", "Live", playing, false, false, 0, 0, false, -1);
        try
        {
            var player = BrowserMedia.Resolve(null, false, tab.Id);
            BrowserHub.SetPreview(tab);
            var button = await BrowserMedia.OverlayAsync(player, MediaOverlayCommand.PlayPause, () => Task.FromResult(true));
            Assert.Equal("Play/pause command sent", button.Overlay.Message);
            Assert.Null(button.Overlay.Title);

            BrowserHub.SetPreview(tab with { Volume = .5 });
            var direct = await BrowserMedia.OverlayAsync(player, MediaOverlayCommand.PlayPause, () => Task.FromResult(true));
            Assert.Equal(playing ? "Currently playing" : "Currently paused", direct.Overlay.Header);
            Assert.Equal("Live", direct.Overlay.Title);
        }
        finally { BrowserHub.SetPreview(); }
    }

    [Theory]
    [InlineData(MediaOverlayCommand.NextTrack)]
    [InlineData(MediaOverlayCommand.PreviousTrack)]
    public async Task NavigationDoesNotAnnounceThePreviousTitleAsTheNewTrack(MediaOverlayCommand command)
    {
        var tab = new BrowserTab("one", "music.example", "Old title", true, true, false, 12, 30, true, 0.5);
        try
        {
            BrowserHub.SetPreview(tab);
            var player = BrowserMedia.Resolve(null, false, tab.Id);
            var unchanged = await BrowserMedia.OverlayAsync(player, command, () => Task.FromResult(true));
            Assert.Equal(MediaOverlayResultKind.PlainMessage, unchanged.Overlay.Kind);
            Assert.Null(unchanged.Overlay.Title);
            var changed = await BrowserMedia.OverlayAsync(player, command, () =>
            {
                BrowserHub.SetPreview(tab with { Title = "New title" });
                return Task.FromResult(true);
            });
            Assert.Equal("New title", changed.Overlay.Title);
        }
        finally { BrowserHub.SetPreview(); }
    }

    [Fact]
    public async Task StalePinAndDuplicateSitesNeverSendToOtherPlayers()
    {
        var settings = new Settings();
        settings.Hotkeys.Media.PreferredPlayer = "site:music.example";
        settings.Hotkeys.Media.AllowPlayerFallback = true;
        var tab = new BrowserTab("one", "music.example", "Synthetic", true, true, false, 12, 30, true, 0.5);
        var second = tab with { Id = "two" };
        var token = TestContext.Current.CancellationToken;
        try
        {
            BrowserHub.SetPreview(tab);
            var first = MediaPlayerPreference.From(settings);
            Assert.True(first.IsTab());
            Assert.False(first.AllowFallback);
            Assert.Equal("tab:one", first.Source);
            BrowserHub.SetPreview(tab, second);
            var duplicate = MediaPlayerPreference.From(settings);
            Assert.True(duplicate.IsTab());
            Assert.NotEqual(first, duplicate);
            BrowserHub.Pin = tab.Id;
            Assert.Equal(first, MediaPlayerPreference.From(settings));
            BrowserHub.SetPreview(second);
            var closed = MediaPlayerPreference.From(settings);
            Assert.Equal(first, closed);
            foreach (var target in new[] { closed, duplicate })
            {
                var outcome = await MediaKeyHelper.TryPressPlayPauseDetailedAsync(target, token);
                Assert.False(outcome.Sent);
                Assert.True(outcome.SuppressFallback);
                Assert.False((await new MediaSeekService().SeekAsync(5, target, token)).Success);
                Assert.False((await new MediaPlaybackService().SetPlayingAsync(true, target, token)).Success);
                var status = await new MediaOverlayCommandService().GetPlayerSnapshotAsync(target, false, token);
                Assert.Null(status.Title);
            }
            BrowserHub.Pin = "app:Spotify";
            Assert.Equal("Spotify", MediaPlayerPreference.From(settings).Source);
            BrowserHub.Pin = null;
            Assert.Equal("tab:two", MediaPlayerPreference.From(settings).Source);
        }
        finally
        {
            BrowserHub.SetPreview();
            BrowserHub.Pin = null;
        }
    }
}
