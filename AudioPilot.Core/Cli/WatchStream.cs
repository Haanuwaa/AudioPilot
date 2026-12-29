using System.Buffers;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using AudioPilot.Models;

namespace AudioPilot.Cli;

internal sealed record WatchEndpoint(string Device, int? Volume, bool? Muted, long Generation = 0, string? ScopeMute = null);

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
    bool AutomaticPaused = false, string[]? DuckingRoutines = null, decimal? SeekStepSeconds = null, int? MixOffset = null,
    bool DeafenPartial = false)
{
    internal bool SameAutomation(WatchState other) => AutomaticPaused == other.AutomaticPaused
        && Routines.AsSpan().SequenceEqual(other.Routines)
        && DuckingRoutines.AsSpan().SequenceEqual(other.DuckingRoutines);
}

internal static partial class WatchStream
{
    internal const int ListenerCount = 4;
    private const byte Version = 1;
    // A listener that does not understand the flag rejects the entire subscription byte.
    private const byte RedactedVersion = Version | 0x80;
    internal const string Usage = "watch --json [--redact] [--events volume,mute,device,deafen,routine,seek-step,mix]";
    internal static string Name => SingleInstanceScope.Current.Qualify($"{DiagnosticSession.InstanceName}.watch.v1");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
    };
    internal static string Encode(WatchState state) => JsonSerializer.Serialize(state, Json);

    internal static WatchState Decode(ReadOnlySpan<char> record)
    {
        static bool Invalid(WatchEndpoint? endpoint) => endpoint is { Volume: < 0 or > 100 } or { Generation: < 0 }
            or { ScopeMute: not (null or "muted" or "unmuted" or "partial" or "unavailable") };

        var state = JsonSerializer.Deserialize<WatchState>(record, Json);
        if (state == null || Invalid(state.Input) || Invalid(state.Output) ||
            state.MixOffset is < -100 or > 100 ||
            (state.SeekStepSeconds is decimal step && !MediaSeekStep.IsValid(step)) ||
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
        // The subscription byte is the only input from a subscriber. Each connection occupies one
        // listener slot until disconnect or timeout. Event filtering happens on the CLI side.
        while (!token.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(name, PipeDirection.InOut, ListenerCount,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(token).ConfigureAwait(false);
                byte[]? labelKey = null;
                using (var handshake = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    handshake.CancelAfter(TimeSpan.FromSeconds(2));
                    byte[] version = new byte[1];
                    if (await server.ReadAsync(version, handshake.Token).ConfigureAwait(false) != 1 ||
                        version[0] is not (Version or RedactedVersion) || !SingleInstanceHelper.VerifyClientIntegrity(server)) continue;
                    // Do not correlate a subscriber with the desktop log or the next CLI process.
                    if (version[0] == RedactedVersion) labelKey = RandomNumberGenerator.GetBytes(32);
                }
                // A quiet heartbeat can take longer than a new client's connection deadline.
                // Release the slot on disconnect even when the next sample is still pending.
                using var subscription = CancellationTokenSource.CreateLinkedTokenSource(token);
                Task disconnect = SingleInstanceHelper.CancelOnDisconnectAsync(server, subscription, subscription.Token);
                try
                {
                    await PublishAsync(server, sample, labelKey, subscription.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (subscription.IsCancellationRequested) { }
                finally
                {
                    await subscription.CancelAsync().ConfigureAwait(false);
                    await disconnect.ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException or ObjectDisposedException)
            {
                if (token.IsCancellationRequested) return;
                await Task.Delay(250, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private static async Task PublishAsync(NamedPipeServerStream server, Func<CancellationToken, Task<WatchState>> sample,
        byte[]? labelKey, CancellationToken token)
    {
        WatchState? previous = null;
        // Each listener serializes only its own projection. Reuse those bytes for quiet
        // heartbeats, and reset the buffer only after the previous write has completed.
        var record = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(record);
        int ticks = 0;
        while (!token.IsCancellationRequested)
        {
            var current = await sample(token).ConfigureAwait(false);
            bool changed = previous == null || current.Output != previous.Output || current.Input != previous.Input ||
                current.Deafen != previous.Deafen || current.DeafenPartial != previous.DeafenPartial || current.MixOffset != previous.MixOffset || current.SeekStepSeconds != previous.SeekStepSeconds ||
                !current.SameAutomation(previous);
            if (changed || ++ticks >= 8)
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(3));
                if (changed)
                {
                    var state = labelKey == null ? current : CliOutputFormatter.RedactWatchState(current, labelKey);
                    record.Clear();
                    writer.Reset(record);
                    JsonSerializer.Serialize(writer, state, Json);
                    writer.Flush();
                    record.Write("\n"u8);
                }
                await server.WriteAsync(record.WrittenMemory, deadline.Token).ConfigureAwait(false);
                previous = current;
                ticks = 0;
            }
            await Task.Delay(250, token).ConfigureAwait(false);
        }
    }

    internal static IEnumerable<string> Changes(WatchState? before, WatchState next)
    {
        if (before == null) { yield return "snapshot"; yield break; }
        if (before.Input?.Generation != next.Input?.Generation || before.Output?.Generation != next.Output?.Generation ||
            before.Input?.Device != next.Input?.Device || before.Output?.Device != next.Output?.Device) yield return "device";
        if (before.Input?.Volume != next.Input?.Volume || before.Output?.Volume != next.Output?.Volume) yield return "volume";
        if (before.Input?.Muted != next.Input?.Muted || before.Output?.Muted != next.Output?.Muted ||
            before.Input?.ScopeMute != next.Input?.ScopeMute || before.Output?.ScopeMute != next.Output?.ScopeMute) yield return "mute";
        if (before.Deafen != next.Deafen || before.DeafenPartial != next.DeafenPartial) yield return "deafen";
        if (!before.SameAutomation(next)) yield return "routine";
        if (before.MixOffset != next.MixOffset) yield return "mix";
        if (before.SeekStepSeconds != next.SeekStepSeconds) yield return "seek-step";
    }

    internal static bool TryParseOptions(string[] args, out string[] filter, out bool redact)
    {
        static bool Is(string token, string expected) => token.AsSpan().Trim().Equals(expected, StringComparison.OrdinalIgnoreCase);
        filter = [];
        redact = false;
        if (args.Length is < 2 or > 5 || !Is(args[0], "watch")) return false;
        bool json = false;
        for (int i = 1; i < args.Length; i++)
        {
            if (!json && Is(args[i], "--json")) json = true;
            else if (!redact && Is(args[i], "--redact")) redact = true;
            else if (filter.Length == 0 && Is(args[i], "--events") && i + 1 < args.Length)
            {
                filter = args[++i].ToLowerInvariant().Split(',', StringSplitOptions.TrimEntries);
                if (!Array.TrueForAll(filter, s => s is "volume" or "mute" or "device" or "deafen" or "routine" or "seek-step" or "mix"))
                    return false;
            }
            else return false;
        }
        return json;
    }

    // Never copy unexpected free-form labels into a redacted output stream, even on a later record.
    private const string MaskedValue = @"len=[1-9][0-9]{0,9} hash=[0-9A-F]{8}";
    [GeneratedRegex(@"\Adevice\[(?:<empty>|" + MaskedValue + @")\]\z", RegexOptions.CultureInvariant)]
    private static partial Regex MaskedDevice();
    [GeneratedRegex(@"\Aroutine-id\[" + MaskedValue + @"\]\z", RegexOptions.CultureInvariant)]
    private static partial Regex MaskedRoutineId();

    private static bool HasOnlyMaskedLabels(WatchState state) =>
        (state.Input == null || MaskedDevice().IsMatch(state.Input.Device)) &&
        (state.Output == null || MaskedDevice().IsMatch(state.Output.Device)) &&
        Array.TrueForAll(state.Routines, static id => MaskedRoutineId().IsMatch(id)) &&
        (state.DuckingRoutines == null || Array.TrueForAll(state.DuckingRoutines, static id => MaskedRoutineId().IsMatch(id)));

    internal static async Task<int> ListenAsync(string name, string[] args, TextWriter output, CancellationToken token)
    {
        if (!TryParseOptions(args, out string[] filter, out bool redact)) return 2;
        try
        {
            await using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, System.Security.Principal.TokenImpersonationLevel.Identification);
            await client.ConnectAsync(2000, token).ConfigureAwait(false);
            if (!SingleInstanceScope.Current.MatchesServerSession(client)) return 3;
            await client.WriteAsync(new byte[] { redact ? RedactedVersion : Version }, token).ConfigureAwait(false);
            using var reader = new StreamReader(client, SingleInstanceHelper.PipeUtf8, detectEncodingFromByteOrderMarks: false);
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
                    var current = Decode(buffer.AsSpan(start, end - start));
                    if (redact && !HasOnlyMaskedLabels(current)) return 3;
                    foreach (string kind in Changes(previous, current))
                    {
                        if (previous != null && filter.Length != 0 && !filter.Contains(kind)) continue;
                        await output.WriteLineAsync(JsonSerializer.Serialize(new { schema = 1, sequence = ++sequence, @event = kind, state = current }, Json).AsMemory(), token).ConfigureAwait(false);
                    }
                    previous = current;
                    start = end + 1;
                } while ((end = Array.IndexOf(buffer, '\n', start, count - start)) >= 0);
                count -= start;
                if (count != 0) Array.Copy(buffer, start, buffer, 0, count);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return 0; }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or TimeoutException or JsonException
            or System.Text.DecoderFallbackException or UnauthorizedAccessException)
        { return 3; }
    }
}
