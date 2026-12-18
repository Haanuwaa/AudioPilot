using System.IO.Pipes;
using System.Text.Json;

namespace AudioPilot.Cli;

internal sealed record WatchEndpoint(string Device, int? Volume, bool? Muted, long Generation = 0);

// Distinguish equally named devices without sending a persistent hardware identifier to subscribers.
internal sealed class WatchEndpointTracker
{
    private string? _lastId;
    private long _generation;

    public WatchEndpoint Read(string id, string name, int? volume, bool? muted)
    {
        if (!string.Equals(_lastId, id, StringComparison.OrdinalIgnoreCase))
        {
            _lastId = id;
            _generation++;
        }
        return new(name, volume, muted, _generation);
    }
}
internal sealed record WatchState(WatchEndpoint? Output, WatchEndpoint? Input, bool Deafen, string[] Routines,
    bool AutomaticPaused = false, string[]? DuckingRoutines = null)
{
    internal bool SameAutomation(WatchState other) => AutomaticPaused == other.AutomaticPaused
        && Routines.AsSpan().SequenceEqual(other.Routines)
        && DuckingRoutines.AsSpan().SequenceEqual(other.DuckingRoutines);
}

internal static class WatchStream
{
    internal const int ListenerCount = 4;
    internal static string Name => SingleInstanceScope.Current.Qualify("AudioPilot.watch.v1");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
    };
    internal static string Encode(WatchState state) => JsonSerializer.Serialize(state, Json);

    internal static WatchState Decode(ReadOnlySpan<char> record)
    {
        static bool Invalid(WatchEndpoint? endpoint) => endpoint is { Volume: < 0 or > 100 } or { Generation: < 0 };

        var state = JsonSerializer.Deserialize<WatchState>(record, Json);
        if (state == null || Invalid(state.Input) || Invalid(state.Output) ||
            Array.Exists(state.Routines, string.IsNullOrWhiteSpace)) throw new JsonException();
        if (state.DuckingRoutines is { Length: > 0 } ducking)
        {
            var active = new HashSet<string>(state.Routines, StringComparer.OrdinalIgnoreCase);
            foreach (string id in ducking)
                if (!active.Remove(id)) throw new JsonException();
        }
        return state;
    }

    internal static async Task ServeAsync(string name, Func<CancellationToken, Task<WatchState>> sample, CancellationToken token)
    {
        // The version byte is the only input from a subscriber. Each connection occupies one
        // listener slot until disconnect or timeout. Event filtering happens on the CLI side.
        while (!token.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(name, PipeDirection.InOut, ListenerCount,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(token).ConfigureAwait(false);
                using (var handshake = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    handshake.CancelAfter(TimeSpan.FromSeconds(2));
                    byte[] version = new byte[1];
                    if (await server.ReadAsync(version, handshake.Token).ConfigureAwait(false) != 1 ||
                        version[0] != 1 || !SingleInstanceHelper.VerifyClientIntegrity(server)) continue;
                }
                WatchState? previous = null;
                byte[]? record = null;
                int ticks = 0;
                while (!token.IsCancellationRequested)
                {
                    var current = await sample(token).ConfigureAwait(false);
                    // Repeat a quiet snapshot before the client's read deadline. Changes compares
                    // consecutive states so these keepalives never increment the CLI event sequence.
                    bool changed = previous == null || current.Output != previous.Output || current.Input != previous.Input ||
                        current.Deafen != previous.Deafen || !current.SameAutomation(previous);
                    if (changed || ++ticks >= 8)
                    {
                        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                        deadline.CancelAfter(TimeSpan.FromSeconds(3));
                        if (changed || record == null) record = System.Text.Encoding.UTF8.GetBytes(Encode(current) + "\n");
                        await server.WriteAsync(record, deadline.Token).ConfigureAwait(false);
                        previous = current;
                        ticks = 0;
                    }
                    await Task.Delay(250, token).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException or ObjectDisposedException)
            {
                if (token.IsCancellationRequested) return;
                await Task.Delay(250, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    internal static IEnumerable<string> Changes(WatchState? before, WatchState next)
    {
        if (before == null) { yield return "snapshot"; yield break; }
        if (before.Input?.Generation != next.Input?.Generation || before.Output?.Generation != next.Output?.Generation ||
            before.Input?.Device != next.Input?.Device || before.Output?.Device != next.Output?.Device) yield return "device";
        if (before.Input?.Volume != next.Input?.Volume || before.Output?.Volume != next.Output?.Volume) yield return "volume";
        if (before.Input?.Muted != next.Input?.Muted || before.Output?.Muted != next.Output?.Muted) yield return "mute";
        if (before.Deafen != next.Deafen) yield return "deafen";
        if (!before.SameAutomation(next)) yield return "routine";
    }

    internal static bool TryParseOptions(string[] args, out string[] filter)
    {
        static bool Is(string token, string expected) => token.AsSpan().Trim().Equals(expected, StringComparison.OrdinalIgnoreCase);
        filter = [];
        if (args.Length is not (2 or 4) || !Is(args[0], "watch")) return false;
        if (args.Length == 2) return Is(args[1], "--json");

        string events;
        if (Is(args[1], "--json") && Is(args[2], "--events")) events = args[3];
        else if (Is(args[1], "--events") && Is(args[3], "--json")) events = args[2];
        else return false;
        filter = events.ToLowerInvariant().Split(',', StringSplitOptions.TrimEntries);
        return Array.TrueForAll(filter, s => s is "volume" or "mute" or "device" or "deafen" or "routine");
    }

    internal static async Task<int> ListenAsync(string name, string[] args, TextWriter output, CancellationToken token)
    {
        if (!TryParseOptions(args, out string[] filter)) return 2;
        try
        {
            await using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, System.Security.Principal.TokenImpersonationLevel.Identification);
            await client.ConnectAsync(2000, token).ConfigureAwait(false);
            await client.WriteAsync(new byte[] { 1 }, token).ConfigureAwait(false);
            using var reader = new StreamReader(client);
            WatchState? previous = null;
            long sequence = 0;
            const int maxRecordChars = 65536;
            char[] buffer = new char[4096];
            int count = 0;
            while (true)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                // Bound the time to complete a record, even when a peer sends one fragment at a time.
                int end;
                do
                {
                    if (count == maxRecordChars) return 3;
                    if (count == buffer.Length) Array.Resize(ref buffer, buffer.Length * 2);
                    int n = await reader.ReadAsync(buffer.AsMemory(count), timeout.Token).ConfigureAwait(false);
                    if (n == 0) return 3;
                    end = Array.IndexOf(buffer, '\n', count, n);
                    count += n;
                } while (end < 0);

                int start = 0;
                do
                {
                    var state = Decode(buffer.AsSpan(start, end - start));
                    foreach (string kind in Changes(previous, state))
                    {
                        if (previous != null && filter.Length != 0 && !filter.Contains(kind)) continue;
                        await output.WriteLineAsync(JsonSerializer.Serialize(new { schema = 1, sequence = ++sequence, @event = kind, state }, Json).AsMemory(), token).ConfigureAwait(false);
                    }
                    previous = state;
                    start = end + 1;
                } while ((end = Array.IndexOf(buffer, '\n', start, count - start)) >= 0);
                count -= start;
                if (count != 0) Array.Copy(buffer, start, buffer, 0, count);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return 0; }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or TimeoutException or JsonException or UnauthorizedAccessException) { return 3; }
    }
}
