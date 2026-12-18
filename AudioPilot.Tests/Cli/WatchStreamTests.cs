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
    public void EqualDeviceNamesStillEmitSwitchesWithoutDisclosingEndpointIds()
    {
        var tracker = new WatchEndpointTracker();
        var first = Start with { Output = tracker.Read("secret-a", "USB", 43, true) };
        var repeat = first with { Output = tracker.Read("SECRET-A", "USB", 43, true) };
        var switched = first with { Output = tracker.Read("secret-b", "USB", 43, true) };
        Assert.Empty(WatchStream.Changes(first, repeat));
        Assert.Equal(["device"], WatchStream.Changes(repeat, switched));
        Assert.DoesNotContain("secret", WatchStream.Encode(switched), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("watch")]
    [InlineData("watch --json --events bad")]
    [InlineData("watch --json --events volume,")]
    [InlineData("watch --json --events")]
    [InlineData("watch --json --json")]
    public async Task RejectsInvalidOptionsBeforeConnecting(string command)
    {
        Assert.Equal(2, await WatchStream.ListenAsync("unused", command.Split(' '), TextWriter.Null, CancellationToken.None));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(9000)]
    public async Task NamedPipeSubscribesFiltersAndStops(int nameLength)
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
            _ => Start with { Output = new(device, 42, true) },
        }), stop.Token);
        Assert.Equal(0, calls);
        string[] args = nameLength == 4
            ? ["watch", "--events", "mute", "--json"]
            : ["WATCH", "--JSON", "--EVENTS", " Mute, Routine "];
        var listen = WatchStream.ListenAsync(name, args, received, stop.Token);
        try
        {
            await received.Both.Task.WaitAsync(stop.Token);
            Assert.Equal(["snapshot", "mute"], received.Events);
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

    [Fact]
    public async Task InvalidHandshakeNeverSamplesAudio()
    {
        string name = "AudioPilot.Tests." + Guid.NewGuid().ToString("N");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var serve = WatchStream.ServeAsync(name, _ => throw new InvalidOperationException("Unexpected read"), stop.Token);
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await client.ConnectAsync(1500, stop.Token);
            await client.WriteAsync(new byte[] { 0 }, stop.Token);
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
        internal TaskCompletionSource Both { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override Task WriteLineAsync(ReadOnlyMemory<char> value, CancellationToken cancellationToken = default)
        {
            using var message = JsonDocument.Parse(value);
            Events.Add(message.RootElement.GetProperty("event").GetString()!);
            Assert.Equal(Events.Count, message.RootElement.GetProperty("sequence").GetInt32());
            if (Events.Count == 2) Both.TrySetResult();
            return Task.CompletedTask;
        }
    }
}
