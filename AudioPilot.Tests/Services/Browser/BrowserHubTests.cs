using System.IO.Pipes;
using System.Text.Json;
using AudioPilot.Services.Browser;

namespace AudioPilot.Tests.Services.Browser;

[Collection("RuntimeTuningConfigIsolation")]
public sealed class BrowserHubTests
{
    [Theory]
    [InlineData("music.example.com", true)]
    [InlineData("xn--e1afmkfd.xn--p1ai", true)]
    [InlineData("localhost", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("EXAMPLE.com", false)]
    [InlineData(".test", false)]
    [InlineData("*.example.com", false)]
    [InlineData("example.com.", false)]
    [InlineData("test..example", false)]
    [InlineData("a.-test", false)]
    [InlineData("test-.example", false)]
    [InlineData("https://example.com/", false)]
    [InlineData("example.com?query", false)]
    [InlineData("example.com:7000", false)]
    [InlineData("example.com\n", false)]
    public void Site_IsCanonicalExactHostname(string host, bool valid)
    {
        Assert.Equal(valid, BrowserHub.IsValidSite(host));
    }

    [Fact]
    public void Host_RejectsUnknownExtensionAndInvalidLength()
    {
        Assert.True(BrowserTransport.ValidCaller([BrowserTransport.ChromiumOrigin, "--parent-window=0"]));
        Assert.True(BrowserTransport.ValidCaller([@"C:\Example\audiopilot.gecko.json", BrowserTransport.GeckoId]));
        Assert.False(BrowserTransport.ValidCaller(["chrome-extension://unknown/"]));
        Assert.False(BrowserTransport.ValidCaller(["chrome-extension://iapagabphibacncnbnijoiommcjmoggp/"]));
        Assert.False(BrowserTransport.ValidCaller([@"C:\Example\audiopilot.gecko.json", "unknown@example.com"]));
        Assert.False(BrowserTransport.ValidCaller([@"C:\Example\audiopilot.gecko.json", "audiopilot-browser@haanuwaa.github.io"]));
        Assert.False(BrowserTransport.ValidCaller([@"C:\Example\audiopilot.gecko.json", "browser@audiopilot.local"]));
        Assert.False(BrowserTransport.ValidCaller([]));
        Assert.Throws<InvalidDataException>(() => BrowserTransport.Size(new byte[4], BrowserTransport.MaxPayload));
        Assert.Throws<InvalidDataException>(() => BrowserTransport.Size(BitConverter.GetBytes(-1), BrowserTransport.MaxPayload));
        Assert.Throws<InvalidDataException>(() => BrowserTransport.Size(BitConverter.GetBytes(BrowserTransport.MaxPayload + 1), BrowserTransport.MaxPayload));
    }

    [Fact]
    public void Peer_MustMatchPairedPathEvenForSameFileName()
    {
        string image = Environment.ProcessPath!;
        uint pid = (uint)Environment.ProcessId;
        Assert.True(BrowserTransport.MatchesProcess(pid, image));
        Assert.False(BrowserTransport.MatchesProcess(pid, Path.Combine(Path.GetDirectoryName(image)!, "other", Path.GetFileName(image))));
        Assert.False(BrowserTransport.MatchesProcess(0, image));
    }

    [Fact]
    public void Messages_RejectOverbroadDataAndUnknownOperations()
    {
        var tab = Sample();
        static byte[] State(params BrowserTab[] tabs) =>
            JsonSerializer.SerializeToUtf8Bytes(new { type = "state", tabs }, JsonSerializerOptions.Web);
        Assert.Equal(tab, Assert.Single(BrowserProtocol.Decode(State(tab)).Tabs!));
        foreach (var controls in new[] { (BrowserControls)19, BrowserControls.Next, BrowserControls.Playback, BrowserControls.Seek })
            Assert.Throws<InvalidDataException>(() => BrowserProtocol.Decode(State(tab with { Controls = controls })));
        var limited = tab with { Controls = BrowserControls.None, Playing = false, CanSeek = false, Volume = -1 };
        Assert.Equal(limited, Assert.Single(BrowserProtocol.Decode(State(limited)).Tabs!));
        Assert.Throws<InvalidDataException>(() => BrowserProtocol.Decode(State(limited with { Playing = true })));
        Assert.Throws<InvalidDataException>(() => BrowserProtocol.Decode(State(limited with { Controls = BrowserControls.Playback | BrowserControls.Next })));
        Assert.Throws<InvalidDataException>(() => BrowserProtocol.Decode(State(tab, tab)));
        Assert.Throws<InvalidDataException>(() => BrowserProtocol.Decode(State(tab with { Id = "app:spotify" })));
        Assert.Throws<InvalidDataException>(() => BrowserProtocol.Decode(State(tab with { Volume = -0.2 })));
        Assert.Throws<InvalidDataException>(() => BrowserProtocol.Decode(State(tab with { Title = "a\nb" })));
        Assert.Throws<InvalidDataException>(() => BrowserProtocol.Decode(State(tab with { Title = new string('x', 257) })));
        Assert.Throws<InvalidDataException>(() => BrowserProtocol.Decode(State([.. Enumerable.Range(0, 33).Select(i => tab with { Id = $"id{i}" })])));
        Assert.Throws<InvalidDataException>(() => BrowserProtocol.Decode("""{"type":"state","tabs":[],"pin":"app:spotify"}"""u8));
        Assert.Throws<InvalidDataException>(() => BrowserProtocol.Decode("""{"type":"unconfirmed","request":"abc","ok":true}"""u8));
        Assert.Throws<InvalidDataException>(() => BrowserProtocol.Decode("""{"type":"unconfirmed","request":"abc","tabs":[]}"""u8));
        Assert.Throws<InvalidDataException>(() => BrowserProtocol.Decode("""{"type":"unconfirmed"}"""u8));
        Assert.Throws<InvalidDataException>(() => BrowserProtocol.Decode("""{"type":"state","tabs":[],"pin":""}"""u8));
        Assert.Throws<InvalidDataException>(() => BrowserProtocol.Decode("""{"type":"state","tabs":[],"expected":"test_1"}"""u8));
        Assert.Throws<InvalidDataException>(() => BrowserProtocol.Decode("""{"type":"state","tabs":[],"pin":"","expected":"tab:1"}"""u8));
        Assert.Throws<JsonException>(() => BrowserProtocol.Decode("""{"type":"state","type":"result","tabs":[]}"""u8));
        Assert.Throws<JsonException>(() => BrowserProtocol.Decode("""{"type":"state","tabs":[],"url":"https://example.test/"}"""u8));
        Assert.False(BrowserProtocol.Allowed("volume", 0.5));
        Assert.False(BrowserProtocol.Allowed("restoreVolume", 0));
        Assert.False(BrowserProtocol.Allowed("restoreVolume", 0.5));
        Assert.False(BrowserProtocol.Allowed("seek", double.NaN));
        Assert.False(BrowserProtocol.Allowed("activate", 0));
    }

    private static BrowserTab Sample() => new("test_1", "video.example", "Example", true, true, false, 5, 50, true, 0.5);

    [Fact]
    public void IndirectTrackButtons_RequireActivePlaybackWithoutTimelineOrSeek()
    {
        static BrowserTab Decode(BrowserTab tab) => Assert.Single(BrowserProtocol.Decode(
            JsonSerializer.SerializeToUtf8Bytes(new { type = "state", tabs = new[] { tab } }, JsonSerializerOptions.Web)).Tabs!);
        var player = Sample() with
        {
            Volume = -1,
            Position = 0,
            Duration = 0,
            CanSeek = false,
            Controls = BrowserControls.Playback | BrowserControls.Next | BrowserControls.Previous,
        };
        Assert.Equal(player, Decode(player));
        Assert.Throws<InvalidDataException>(() => Decode(player with { Playing = false }));
        Assert.Throws<InvalidDataException>(() => Decode(player with { Duration = 60 }));
        Assert.Throws<InvalidDataException>(() => Decode(player with { Position = 3 }));
        Assert.Throws<InvalidDataException>(() => Decode(player with { CanSeek = true, Controls = player.Controls | BrowserControls.Seek }));
        Assert.Throws<InvalidDataException>(() => Decode(player with { Controls = BrowserControls.Next }));
    }

    [Fact]
    public async Task CommandReply_IsOrderedAndBoundToOneDocument()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var token = timeout.Token;
        string name = $"AudioPilot.Tests.{Guid.NewGuid():N}";
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
        using var browser = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);

        async Task WriteAsync(object message)
        {
            byte[] data = JsonSerializer.SerializeToUtf8Bytes(message, JsonSerializerOptions.Web);
            await browser.WriteAsync(BitConverter.GetBytes(data.Length), token);
            await browser.WriteAsync(data, token);
        }
        async Task<JsonElement> ReadAsync()
        {
            byte[] prefix = new byte[4];
            await browser.ReadExactlyAsync(prefix, token);
            byte[] body = new byte[BrowserTransport.Size(prefix, BrowserTransport.MaxCommand)];
            await browser.ReadExactlyAsync(body, token);
            return JsonSerializer.Deserialize<JsonElement>(body);
        }
        async Task WaitAsync(Func<bool> condition)
        {
            while (!condition()) await Task.Delay(10, token);
        }
        async Task ServeAsync()
        {
            byte[] header = new byte[4];
            await server.ReadExactlyAsync(header, token);
            await BrowserHub.ServeAsync(server, header, token);
        }

        try
        {
            Task accept = server.WaitForConnectionAsync(token);
            await browser.ConnectAsync(token);
            await accept;
            var tab = Sample() with { Controls = BrowserControls.Playback | BrowserControls.Seek };
            Task serve = ServeAsync();
            await WriteAsync(new { type = "state", tabs = new[] { tab }, pin = tab.Id, browser = "Floorp" });
            // Read the greeting immediately, as the bidirectional native relay does.
            // An unbuffered pipe may wait for its reader before completing the write.
            var greeting = await ReadAsync();
            Assert.Equal("capabilities", greeting.GetProperty("type").GetString());
            Assert.Equal(1, greeting.GetProperty("version").GetInt32());
            Assert.True(greeting.GetProperty("indirectTracks").GetBoolean());
            Assert.True(greeting.GetProperty("unconfirmed").GetBoolean());
            await WaitAsync(() => BrowserHub.Pin != null);
            string target = Assert.Single(BrowserHub.Tabs).Id;
            Assert.Equal("Floorp", BrowserHub.Tabs[0].Browser);
            var (_, connections, sharedDocuments, fullConnections, pin) = BrowserHub.CaptureStatus();
            Assert.Equal(BrowserPinState.Tab, pin);
            Assert.Equal(1, connections);
            Assert.Equal(1, sharedDocuments);
            Assert.Equal(0, fullConnections);
            Assert.NotEqual(tab.Id, target);
            Assert.Equal(target, BrowserHub.Pin);
            Assert.True(BrowserHub.IsSiteActive(tab.Site));
            Assert.False(BrowserHub.IsSiteActive("example"));
            Assert.Equal(tab.Controls, BrowserHub.CaptureStatus().PinnedControls);
            var selected = await ReadAsync();
            Assert.Equal("pin", selected.GetProperty("type").GetString());
            Assert.Equal(tab.Id, selected.GetProperty("id").GetString());
            // A snapshot without capabilities must clear the previously advertised controls.
            tab = Sample();
            await WriteAsync(new { type = "state", tabs = new[] { tab } });
            await WaitAsync(() => BrowserHub.CaptureStatus().PinnedControls == null);
            Assert.Equal(target, BrowserHub.Pin);
            BrowserHub.Pin = "app:private";
            Assert.Equal(BrowserPinState.Desktop, BrowserHub.CaptureStatus().Pin);
            Assert.Equal("", (await ReadAsync()).GetProperty("id").GetString());
            BrowserHub.Pin = target;
            Assert.Equal(tab.Id, (await ReadAsync()).GetProperty("id").GetString());

            // A stale unpin from the first tab must not clear the new selection on the same port.
            var other = tab with { Id = "test_2" };
            var both = new[] { tab, other };
            await WriteAsync(new { type = "state", tabs = both });
            await WaitAsync(() => BrowserHub.Tabs.Count == 2);
            string second = BrowserHub.Tabs[1].Id;
            var (_, revision) = BrowserHub.CapturePin();
            Assert.True(BrowserHub.TrySetTabPin(revision, second));
            Assert.False(BrowserHub.TrySetTabPin(revision, target));
            Assert.Equal(other.Id, (await ReadAsync()).GetProperty("id").GetString());
            await WriteAsync(new { type = "state", tabs = both, pin = "", expected = tab.Id });
            Assert.Equal(other.Id, (await ReadAsync()).GetProperty("id").GetString());
            Assert.Equal(second, BrowserHub.Pin);
            await WriteAsync(new { type = "state", tabs = both, pin = "", expected = other.Id });
            Assert.Equal("", (await ReadAsync()).GetProperty("id").GetString());
            Assert.Null(BrowserHub.Pin);
            Assert.Equal(BrowserPinState.None, BrowserHub.CaptureStatus().Pin);
            BrowserHub.Pin = target;
            Assert.Equal(tab.Id, (await ReadAsync()).GetProperty("id").GetString());

            var preference = BrowserMedia.Resolve(null, false, target);
            foreach (var (volume, playing, expectedCode) in new[]
            {
                (-1d, true, "media-playback-accepted"),
                (0.5, false, "media-playback-accepted"),
                (0d, true, "media-playback-confirmed"),
            })
            {
                var request = BrowserMedia.PlayAsync(preference, true, token);
                var command = await ReadAsync();
                Assert.Equal("play", command.GetProperty("action").GetString());
                await WriteAsync(new { type = "state", tabs = new[] { tab with { Volume = volume, Playing = playing } } });
                await WriteAsync(new { type = "result", request = command.GetProperty("request").GetString(), ok = true });
                var result = await request;
                Assert.True(result.Success);
                Assert.Equal(expectedCode, result.Code);
                Assert.Equal(expectedCode == "media-playback-confirmed", result.Confirmed);
                Assert.Equal(playing ? "Playing" : "Paused", result.ObservedState);
            }
            var starting = BrowserMedia.PlayAsync(preference, true, token);
            var start = await ReadAsync();
            var muteOnly = tab with { Volume = -1, Playing = false, CanSeek = false, Controls = BrowserControls.None };
            await WriteAsync(new { type = "state", tabs = new[] { muteOnly } });
            await WriteAsync(new { type = "result", request = start.GetProperty("request").GetString(), ok = true });
            var accepted = await starting;
            Assert.True(accepted.Success);
            Assert.Null(accepted.ObservedState);
            var skip = BrowserMedia.SendAsync(preference, MediaKeyHelper.SystemMediaCommand.NextTrack, token);
            var next = await ReadAsync();
            Assert.Equal("next", next.GetProperty("action").GetString());
            await WriteAsync(new { type = "unconfirmed", request = next.GetProperty("request").GetString() });
            var uncertain = await skip;
            Assert.True(uncertain.IsUnconfirmed);
            Assert.True(uncertain.SuppressFallback);
            using (var cancel = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                var toggle = MediaKeyHelper.TryPressPlayPauseDetailedAsync(preference, cancel.Token);
                Assert.Equal("toggle", (await ReadAsync()).GetProperty("action").GetString());
                await cancel.CancelAsync();
                var outcome = await toggle;
                Assert.True(outcome.IsUnconfirmed);
                Assert.True(outcome.SuppressFallback);
                var notSent = await BrowserMedia.PlayAsync(preference, true, cancel.Token);
                Assert.False(notSent.RequestSent);
            }
            var rejected = BrowserMedia.PlayAsync(preference, false, token);
            var pause = await ReadAsync();
            await WriteAsync(new { type = "state", tabs = new[] { tab with { Volume = -1, Playing = false, Audible = true } } });
            await WriteAsync(new { type = "result", request = pause.GetProperty("request").GetString(), ok = false });
            var response = await rejected;
            Assert.True(response.RequestSent);
            Assert.Equal("media-playback-rejected", response.Code);
            Assert.Null(response.ObservedState);
            using (var cancel = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                var play = BrowserMedia.PlayAsync(preference, true, cancel.Token);
                Assert.Equal("play", (await ReadAsync()).GetProperty("action").GetString());
                await cancel.CancelAsync();
                response = await play;
                Assert.True(response.RequestSent);
                Assert.False(response.Success);
                Assert.Equal("media-playback-unconfirmed", response.Code);
            }
            long beforeMute = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            Task<bool> mute = BrowserHub.SendAsync(target, "mute", 0, token);
            Task<bool> pending = BrowserHub.SendAsync(target, "status", 0, token);
            JsonElement message = await ReadAsync();
            Assert.Equal("mute", message.GetProperty("action").GetString());
            Assert.InRange(message.GetProperty("expiresAt").GetInt64(),
                beforeMute + 2000, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 2000);
            Assert.Equal(tab.Id, message.GetProperty("id").GetString());
            await WriteAsync(new { type = "result", request = "different", ok = false });
            await WriteAsync(new { type = "state", tabs = new[] { tab with { Muted = true } }, browser = "Unknown" });
            await WriteAsync(new { type = "result", request = message.GetProperty("request").GetString(), ok = true });
            Assert.True(await mute);
            Assert.Equal("", BrowserHub.Tabs[0].Browser);
            Assert.False(BrowserHub.IsSiteActive(tab.Site));
            JsonElement status = await ReadAsync();
            Assert.Equal("status", status.GetProperty("action").GetString());
            var queued = BrowserHub.SendDetailedAsync(target, "play", 0, token);
            await WriteAsync(new { type = "state", tabs = Array.Empty<BrowserTab>() });
            await WaitAsync(() => BrowserHub.Tabs.Count == 0);
            await WriteAsync(new { type = "state", tabs = new[] { tab } });
            await WaitAsync(() => BrowserHub.Tabs.Count == 1);
            Assert.NotEqual(target, BrowserHub.Tabs[0].Id);
            Assert.Equal(BrowserPinState.MissingTab, BrowserHub.CaptureStatus().Pin);
            Assert.Equal(target, BrowserHub.Pin);
            // The browser reused the local ID. A queued action must still belong to the old document.
            await WriteAsync(new { type = "result", request = status.GetProperty("request").GetString(), ok = false });
            Assert.False(await pending);
            Assert.Equal(BrowserReply.NotSent, await queued);
            Assert.False(await BrowserHub.SendAsync(target, "play", 0, token));
            var sent = BrowserHub.SendDetailedAsync(BrowserHub.Tabs[0].Id, "pause", 0, token);
            Assert.Equal("pause", (await ReadAsync()).GetProperty("action").GetString());
            browser.Dispose();
            await Assert.ThrowsAnyAsync<IOException>(() => serve);
            Assert.Equal(BrowserReply.Unconfirmed, await sent);
            Assert.Empty(BrowserHub.Tabs);
            Assert.Equal(target, BrowserHub.Pin);
        }
        finally
        {
            await timeout.CancelAsync();
            BrowserHub.Stop();
        }
    }
}
