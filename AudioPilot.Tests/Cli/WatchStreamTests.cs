using System.IO.Pipes;
using System.Text.Json;
using AudioPilot.Cli;
using AudioPilot.Logging;

namespace AudioPilot.Tests.Cli;

public sealed class WatchStreamTests
{
    private static readonly WatchState Start = new(new("Desk", 44, false), new("Mic", 12, true), false, ["one"]);

    [Fact]
    public void DetectsOnlyChangedFieldsIncludingMissingDevices()
    {
        Assert.Equal(["snapshot"], WatchStream.Changes(null, Start));
        Assert.Empty(WatchStream.Changes(Start, Start with { Routines = ["one"] }));
        Assert.Equal(["device", "volume", "mute", "deafen", "routine"],
            WatchStream.Changes(Start, Start with { Output = null, Deafen = true, Routines = [] }));
    }

    [Fact]
    public void AutomaticPauseAndTemporaryDuckingAreRoutineEventsWithoutNewIdentifiers()
    {
        var paused = Start with { AutomaticPaused = true };
        Assert.Equal(["routine"], WatchStream.Changes(Start, paused));
        var reduced = Start with { DuckingRoutines = ["one"] };
        Assert.Equal(["routine"], WatchStream.Changes(Start, reduced));
        Assert.Equal(["routine"], WatchStream.Changes(reduced, Start));
        Assert.Empty(WatchStream.Changes(reduced, WatchStream.Decode(WatchStream.Encode(reduced))));
        Assert.Empty(WatchStream.Changes(Start, Start with { DuckingRoutines = [] }));
        Assert.Throws<JsonException>(() => WatchStream.Decode(WatchStream.Encode(Start with { DuckingRoutines = ["unknown"] })));
        Assert.Throws<JsonException>(() => WatchStream.Decode(WatchStream.Encode(Start with { DuckingRoutines = ["one", "ONE"] })));
    }

    [Fact]
    public void ActiveSeekStepIsIndependentOfVolumeAndRoutineEvents()
    {
        var state = Start with { SeekStepSeconds = 0.1m };
        var decoded = WatchStream.Decode(WatchStream.Encode(state));
        Assert.Equal(0.1m, decoded.SeekStepSeconds);
        Assert.Empty(WatchStream.Changes(state, decoded));
        Assert.Equal(["seek-step"], WatchStream.Changes(decoded, state with { SeekStepSeconds = 3600 }));
        Assert.Equal(["deafen", "seek-step"], WatchStream.Changes(decoded, state with { SeekStepSeconds = 15, Deafen = true }));
        foreach (decimal value in new[] { 0, 0.19m, 3600.1m })
            Assert.Throws<JsonException>(() => WatchStream.Decode(WatchStream.Encode(state with { SeekStepSeconds = value })));
    }

    [Fact]
    public void EqualDeviceNamesStillEmitSwitchesWithoutDisclosingEndpointIds()
    {
        var tracker = new WatchEndpointTracker();
        var first = Start with { Output = tracker.Read("secret-a", "USB", 43, true) };
        var repeat = first with { Output = tracker.Read("SECRET-A", "USB", 43, true) };
        var switched = first with { Output = tracker.Read("secret-b", "USB", 43, true) };
        Assert.Empty(WatchStream.Changes(first, repeat));
        Assert.Equal(["device"], WatchStream.Changes(repeat, switched));
        var key = LogPrivacy.GetSessionHashKeyForTests();
        Assert.Equal(["device"], WatchStream.Changes(
            CliOutputFormatter.RedactWatchState(repeat, key), CliOutputFormatter.RedactWatchState(switched, key)));
        Assert.DoesNotContain("secret", WatchStream.Encode(switched), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("watch")]
    [InlineData("watch --json --events bad")]
    [InlineData("watch --json --events volume,")]
    [InlineData("watch --json --events")]
    [InlineData("watch --json --json")]
    [InlineData("watch --redact")]
    [InlineData("watch --events volume --redact")]
    [InlineData("watch --json --redact --REDACT")]
    [InlineData("watch --json --redact --events")]
    [InlineData("watch --json --events --redact")]
    [InlineData("watch --json --redact --events routine,unknown")]
    [InlineData("watch --json --events mute --events volume")]
    public async Task RejectsInvalidOptionsBeforeConnecting(string command)
    {
        Assert.Equal(2, await WatchStream.ListenAsync("unused", command.Split(' '), TextWriter.Null, CancellationToken.None));
    }

    [Theory]
    [InlineData("watch --json --redact", true, false)]
    [InlineData("watch --redact --events device,routine --json", true, true)]
    [InlineData("WATCH --EVENTS DEVICE,ROUTINE --JSON --REDACT", true, true)]
    [InlineData("watch --json", false, false)]
    public async Task WatchProtectsTheEntirePrintedStateWithoutChangingEvents(string command, bool redact, bool filtered)
    {
        var initial = new WatchState(new("PrivateDesk\n\"左\"", 45, true, 1), new("PrivateMic", null, null, 2),
            false, ["PrivateFirst", "PrivateSecond"], true, ["privateSECOND"], 2.5m);
        var volume = initial with { Output = initial.Output! with { Volume = 30 } };
        var next = volume with { Input = null, Output = volume.Output! with { Generation = 3, Muted = false }, DuckingRoutines = [] };
        var name = "AudioPilot.Tests." + Guid.NewGuid().ToString("N");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var output = new StringWriter();
        var listen = WatchStream.ListenAsync(name, command.Split(' '), output, stop.Token);
        await server.WaitForConnectionAsync(stop.Token);
        byte[] subscription = new byte[1];
        await server.ReadExactlyAsync(subscription, stop.Token);
        Assert.Equal(redact ? 0x81 : 1, subscription[0]);
        var key = LogPrivacy.GetSessionHashKeyForTests();
        string Encode(WatchState state) => WatchStream.Encode(redact ? CliOutputFormatter.RedactWatchState(state, key) : state);
        string first = Encode(initial);
        // An ordinary snapshot is valid JSON but must still stop a redacted stream mid-connection.
        string rejected = redact ? WatchStream.Encode(initial) : "PrivateMalformed";
        string records = $"{first}\n{first}\n{Encode(volume)}\n{Encode(next)}\n{rejected}\n";
        await server.WriteAsync(System.Text.Encoding.UTF8.GetBytes(records), stop.Token);
        Assert.Equal(3, await listen.WaitAsync(stop.Token));
        string text = output.ToString();
        Assert.DoesNotContain("PrivateMalformed", text);
        if (redact) Assert.DoesNotContain("private", text, StringComparison.OrdinalIgnoreCase);
        string[] lines = text.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        string[] events = filtered ? ["snapshot", "device", "routine"] : ["snapshot", "volume", "device", "mute", "routine"];
        Assert.Equal(events.Length, lines.Length);
        for (int i = 0; i < lines.Length; i++)
        {
            using var json = JsonDocument.Parse(lines[i]);
            var root = json.RootElement;
            Assert.Equal(1, root.GetProperty("schema").GetInt32());
            Assert.Equal(i + 1, root.GetProperty("sequence").GetInt32());
            Assert.Equal(events[i], root.GetProperty("event").GetString());
            var actual = WatchStream.Decode(root.GetProperty("state").GetRawText());
            var expected = events[i] switch { "snapshot" => initial, "volume" => volume, _ => next };
            Assert.Equal(expected.Output! with { Device = CliOutputFormatter.FormatDeviceName(initial.Output!.Device, redact) }, actual.Output);
            Assert.Equal(expected.Input == null ? null : expected.Input with { Device = CliOutputFormatter.FormatDeviceName(initial.Input!.Device, redact) }, actual.Input);
            Assert.Equal(expected.Deafen, actual.Deafen);
            Assert.Equal(expected.AutomaticPaused, actual.AutomaticPaused);
            Assert.Equal(expected.SeekStepSeconds, actual.SeekStepSeconds);
            if (!redact)
            {
                Assert.True(expected.SameAutomation(actual));
                continue;
            }
            Assert.Equal(initial.Routines.Select(id => $"routine-id[{LogPrivacy.RedactedLabel(id)}]"), actual.Routines);
            if (expected.DuckingRoutines!.Length == 0) Assert.Empty(actual.DuckingRoutines!);
            else Assert.Equal(actual.Routines[1], Assert.Single(actual.DuckingRoutines!));
        }
    }

    [Fact]
    public async Task SubscriberPrivacyIsIndependentOnTheWireAndStableAcrossChanges()
    {
        string name = "AudioPilot.Tests." + Guid.NewGuid().ToString("N");
        var current = Start with { DuckingRoutines = ["ONE"] };
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var workers = WatchPublisher.RunListenersAsync(name, _ => Task.FromResult(Volatile.Read(ref current)), Logger.Instance, stop.Token);
        async Task<StreamReader> Subscribe(byte request)
        {
            var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                await client.ConnectAsync(stop.Token);
                await client.WriteAsync(new byte[] { request }, stop.Token);
                return new StreamReader(client);
            }
            catch { client.Dispose(); throw; }
        }

        async Task<WatchState> ReadMasked(StreamReader client)
        {
            string? line = await client.ReadLineAsync(stop.Token);
            Assert.NotNull(line);
            Assert.DoesNotContain("Desk", line);
            Assert.DoesNotContain("Mic", line);
            Assert.DoesNotContain("one", line, StringComparison.OrdinalIgnoreCase);
            var state = WatchStream.Decode(line);
            Assert.Equal(Assert.Single(state.Routines), Assert.Single(state.DuckingRoutines!));
            return state;
        }

        try
        {
            using var first = await Subscribe(0x81);
            using var second = await Subscribe(0x81);
            using var plain = await Subscribe(1);
            var initial = await ReadMasked(first);
            var independent = await ReadMasked(second);
            Assert.NotEqual(initial.Output!.Device, independent.Output!.Device);
            Assert.NotEqual(initial.Routines[0], independent.Routines[0]);
            Assert.Equal(WatchStream.Encode(current), await plain.ReadLineAsync(stop.Token));

            // A shorter record must replace the complete previous frame, including its newline.
            Volatile.Write(ref current, current with { Input = null, Output = current.Output! with { Volume = 22 } });
            WatchState changed;
            do { changed = await ReadMasked(first); } while (changed.Input != null);
            Assert.Equal(initial.Output with { Volume = 22 }, changed.Output);
            Assert.True(initial.SameAutomation(changed));
        }
        finally
        {
            await stop.CancelAsync();
            await workers;
        }
    }

    [Theory]
    [InlineData(4, "mute", false)]
    [InlineData(9000, "mute", false)]
    [InlineData(9000, "mute", true)]
    [InlineData(4, "seek-step", false)]
    public async Task NamedPipeSubscribesFiltersAndStops(int nameLength, string category, bool redact)
    {
        string device = new('X', nameLength);
        string name = "AudioPilot.Tests." + Guid.NewGuid().ToString("N");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        int calls = 0;
        var received = new Records();
        var serve = WatchStream.ServeAsync(name, _ => Task.FromResult(++calls switch
        {
            1 => Start with { Output = new(device, 44, false) },
            2 => Start with { Output = new(device, 42, false) },
            _ when category == "seek-step" => Start with { Output = new(device, 42, false), SeekStepSeconds = 2.5m },
            _ => Start with { Output = new(device, 42, true) },
        }), stop.Token);
        Assert.Equal(0, calls);
        string[] args = redact
            ? ["WATCH", "--JSON", "--EVENTS", " Mute, Routine ", "--REDACT"]
            : ["watch", "--events", category, "--json"];
        var listen = WatchStream.ListenAsync(name, args, received, stop.Token);
        try
        {
            await received.Both.Task.WaitAsync(stop.Token);
            Assert.Equal(["snapshot", category], received.Events);
        }
        finally
        {
            await stop.CancelAsync();
            await serve;
        }
        Assert.True(await listen is 0 or 3);
    }

    [Fact]
    public void MalformedStateNeverLooksLikeADeviceOrRoutineTransition()
    {
        foreach (var record in new[]
        {
            """{"routines":[]}""",
            """{"output":null,"input":null,"deafen":false,"routines":[null]}""",
            """{"output":null,"input":null,"deafen":false,"routines":null}""",
            """{"output":null,"input":null,"deafen":true,"deafen":false,"routines":[]}""",
            """{"output":{"device":"Desk","volume":101,"muted":false},"input":null,"deafen":false,"routines":[]}""",
            """{"output":{"device":null,"volume":45,"muted":false},"input":null,"deafen":false,"routines":[]}""",
            """{"output":{"device":"Desk","volume":null,"muted":null,"generation":-1},"input":null,"deafen":false,"routines":[]}""",
        })
        {
            Assert.Throws<JsonException>(() => WatchStream.Decode(record));
        }
        var quiet = Start with { Input = null, Output = new("Desk", null, null), Routines = [] };
        Assert.Empty(WatchStream.Changes(quiet, WatchStream.Decode(WatchStream.Encode(quiet))));
    }

    [Fact]
    public async Task QuietListenerCanReconnectWithDifferentPrivacyBeforeTheConnectTimeout()
    {
        string name = "AudioPilot.Tests." + Guid.NewGuid().ToString("N");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var serve = WatchStream.ServeAsync(name, _ => Task.FromResult(Start), stop.Token);
        try
        {
            // A single listener models the last available slot. Close immediately after the
            // snapshot so the old connection cannot rely on a volume change to release it.
            using (var client = new NamedPipeClientStream(".", name, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
            {
                await client.ConnectAsync(stop.Token);
                await client.WriteAsync(new byte[] { 1 }, stop.Token);
                using var reader = new StreamReader(client);
                Assert.Equal(WatchStream.Encode(Start), await reader.ReadLineAsync(stop.Token));
            }

            var received = new Records();
            var listener = WatchStream.ListenAsync(name, ["watch", "--json", "--redact"], received, stop.Token);
            await Task.WhenAny(received.First.Task, listener).WaitAsync(stop.Token);
            Assert.Equal(["snapshot"], received.Events);
            await stop.CancelAsync();
            Assert.True(await listener is 0 or 3);
        }
        finally
        {
            await stop.CancelAsync();
            await serve;
        }
    }

    [Theory]
    [InlineData("routine-id[len=4 hash=01234567]", "routine-id[len=3 hash=01234567]")]
    [InlineData("device[len=4 hash=01234567]", "device[len=3 hash=01234567]")]
    [InlineData("device[len=4 hash=01234567]", "routine-id[<empty>]")]
    public async Task RedactedWatchRejectsLabelsFromTheWrongField(string device, string routine)
    {
        string name = "AudioPilot.Tests." + Guid.NewGuid().ToString("N");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var output = new StringWriter();
        var listen = WatchStream.ListenAsync(name, ["watch", "--json", "--redact"], output, stop.Token);
        await server.WaitForConnectionAsync(stop.Token);
        await server.ReadExactlyAsync(new byte[1], stop.Token);
        var invalid = Start with { Input = null, Output = new(device, 42, false), Routines = [routine] };
        await server.WriteAsync(System.Text.Encoding.UTF8.GetBytes(WatchStream.Encode(invalid) + "\n"), stop.Token);
        server.Close();
        Assert.Equal(3, await listen.WaitAsync(stop.Token));
        Assert.Empty(output.ToString());
    }

    [Fact]
    public async Task InvalidUtf8DoesNotPublishAnInventedDeviceLabel()
    {
        string name = "AudioPilot.Tests." + Guid.NewGuid().ToString("N");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var output = new StringWriter();
        // Use the ordinary stream so masked-label validation cannot hide a permissive UTF-8 decoder.
        var listen = WatchStream.ListenAsync(name, ["watch", "--json"], output, stop.Token);
        await server.WaitForConnectionAsync(stop.Token);
        await server.ReadExactlyAsync(new byte[1], stop.Token);
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(WatchStream.Encode(Start) + "\n");
        bytes[Array.IndexOf(bytes, (byte)'D')] = 0xff;
        await server.WriteAsync(bytes, stop.Token);
        server.Close();
        Assert.Equal(3, await listen.WaitAsync(stop.Token));
        Assert.Empty(output.ToString());
    }

    [Fact]
    public async Task BatchedRecordsAndFragmentsPreserveOrderAndRejectAnOversizedRecord()
    {
        string name = "AudioPilot.Tests." + Guid.NewGuid().ToString("N");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var received = new Records();
        var client = WatchStream.ListenAsync(name, ["watch", "--json"], received, stop.Token);
        await server.WaitForConnectionAsync(stop.Token);
        Assert.Equal(1, await server.ReadAsync(new byte[1], stop.Token));
        var line = WatchStream.Encode(Start);
        var change = WatchStream.Encode(Start with { Deafen = true });
        await server.WriteAsync(System.Text.Encoding.UTF8.GetBytes($"{line}\n{line}\n{change[..5]}"), stop.Token);
        await server.WriteAsync(System.Text.Encoding.UTF8.GetBytes(change[5..] + "\n"), stop.Token);
        await received.Both.Task.WaitAsync(stop.Token);
        await server.WriteAsync(new byte[65536], stop.Token);
        Assert.Equal(3, await client.WaitAsync(stop.Token));
        Assert.Equal(["snapshot", "deafen"], received.Events);
    }

    [Fact]
    public async Task ShutdownDrainsActiveAndWaitingListenersBeforeReleasingThePipe()
    {
        string name = "AudioPilot.Tests." + Guid.NewGuid().ToString("N");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var workers = WatchPublisher.RunListenersAsync(name, async token =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return Start;
        }, Logger.Instance, stop.Token);
        try
        {
            using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await client.ConnectAsync(3000, stop.Token);
            await client.WriteAsync(new byte[] { 1 }, stop.Token);
            await started.Task.WaitAsync(stop.Token);
        }
        finally
        {
            await stop.CancelAsync();
            await workers.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        }
        await using var replacement = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(0x80)]
    [InlineData(0x82)]
    public async Task InvalidHandshakeNeverSamplesAudio(byte subscription)
    {
        string name = "AudioPilot.Tests." + Guid.NewGuid().ToString("N");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var serve = WatchStream.ServeAsync(name, _ => throw new InvalidOperationException("Unexpected read"), stop.Token);
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await client.ConnectAsync(1500, stop.Token);
            await client.WriteAsync(new byte[] { subscription }, stop.Token);
            Assert.Equal(0, await client.ReadAsync(new byte[64], stop.Token));
        }
        finally
        {
            await stop.CancelAsync();
            await serve;
        }
    }

    private sealed class Records : StringWriter
    {
        internal List<string> Events { get; } = [];
        internal TaskCompletionSource First { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Both { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override Task WriteLineAsync(ReadOnlyMemory<char> value, CancellationToken cancellationToken = default)
        {
            using var message = JsonDocument.Parse(value);
            Events.Add(message.RootElement.GetProperty("event").GetString()!);
            Assert.Equal(Events.Count, message.RootElement.GetProperty("sequence").GetInt32());
            if (Events.Count == 1) First.TrySetResult();
            if (Events.Count == 2) Both.TrySetResult();
            return Task.CompletedTask;
        }
    }
}
