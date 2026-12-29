using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AudioPilot.Services.Obs;

// obs-websocket v5. The only requests are the two status reads below.
// Never surface event payloads (recording paths, errors, etc.) or credentials.
internal sealed class ObsProtocol : IDisposable
{
    private readonly ClientWebSocket _socket = new();
    private readonly byte[] _buffer = new byte[32768];
    private static readonly byte[] StreamRequest = """{"op":6,"d":{"requestType":"GetStreamStatus","requestId":"s"}}"""u8.ToArray();
    private static readonly byte[] RecordRequest = """{"op":6,"d":{"requestType":"GetRecordStatus","requestId":"r"}}"""u8.ToArray();

    public void Dispose()
    {
        _socket.Dispose();
        Array.Clear(_buffer);
    }

    private async ValueTask<JsonDocument> ReceiveAsync(CancellationToken token)
    {
        // The preceding document has been disposed before the next read.
        // Do not retain recording paths in the idle receive buffer.
        Array.Clear(_buffer);
        int offset = 0;
        while (offset < _buffer.Length)
        {
            var frame = await _socket.ReceiveAsync(_buffer.AsMemory(offset), token).ConfigureAwait(false);
            if (frame.MessageType == WebSocketMessageType.Close)
                throw CloseError((int?)_socket.CloseStatus);
            if (frame.MessageType != WebSocketMessageType.Text) throw new EndOfStreamException();
            offset += frame.Count;
            if (frame.EndOfMessage)
                return JsonDocument.Parse(_buffer.AsMemory(0, offset), new JsonDocumentOptions { MaxDepth = 16 });
        }
        throw new InvalidDataException();
    }

    // OBS's Kick action explicitly forbids automatic reconnection. Never include
    // the remote close description in a diagnostic or a user-facing error.
    internal sealed class SessionInvalidatedException : Exception;

    internal static Exception CloseError(int? code) => code switch
    {
        4009 => new AuthenticationException(),
        4010 or 4012 => new NotSupportedException(),
        4011 => new SessionInvalidatedException(),
        _ => new EndOfStreamException(),
    };

    private ValueTask SendAsync(ReadOnlyMemory<byte> message, CancellationToken token) =>
        _socket.SendAsync(message, WebSocketMessageType.Text, true, token);

    internal static string Authenticate(string password, string salt, string challenge)
    {
        // Avoid making a second immutable copy of the password when appending the salt.
        static string Digest(string first, string second)
        {
            byte[] bytes = new byte[Encoding.UTF8.GetByteCount(first) + Encoding.UTF8.GetByteCount(second)];
            try
            {
                int written = Encoding.UTF8.GetBytes(first, bytes);
                Encoding.UTF8.GetBytes(second, bytes.AsSpan(written));
                return Convert.ToBase64String(SHA256.HashData(bytes));
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        return Digest(Digest(password, salt), challenge);
    }

    internal static string Identify(JsonElement hello, string password)
    {
        if (hello.GetProperty("rpcVersion").GetInt32() < 1) throw new NotSupportedException();
        if (!hello.TryGetProperty("authentication", out var auth)) throw new AuthenticationException();
        return Authenticate(password, auth.GetProperty("salt").GetString() ?? throw new InvalidDataException(),
            auth.GetProperty("challenge").GetString() ?? throw new InvalidDataException());
    }

    internal async Task ObserveAsync(int port, string password, int pid, Action<ObsSnapshot> publish, CancellationToken token)
    {
        _socket.Options.Proxy = null;
        _socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
        _socket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(6);
        using var http = new HttpMessageInvoker(new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            ConnectCallback = async (_, ct) =>
            {
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    await socket.ConnectAsync(IPAddress.Loopback, port, ct).ConfigureAwait(false);
                    if (!ObsProcess.OwnsConnection(pid, port, ((IPEndPoint)socket.LocalEndPoint!).Port))
                        throw new IOException();
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch { socket.Dispose(); throw; }
            },
        });

        ObsSnapshot current;
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            deadline.CancelAfter(TimeSpan.FromSeconds(6));
            var ct = deadline.Token;
            await _socket.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/"), http, ct).ConfigureAwait(false);
            using (var hello = await ReceiveAsync(ct).ConfigureAwait(false))
            {
                var body = Expect(hello, 0);
                string proof = Identify(body, password);
                byte[] identify = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    op = 1,
                    d = new { rpcVersion = 1, authentication = proof, eventSubscriptions = 64 },
                });
                try { await SendAsync(identify, ct).ConfigureAwait(false); }
                finally { CryptographicOperations.ZeroMemory(identify); }
            }
            using (var identified = await ReceiveAsync(ct).ConfigureAwait(false))
                if (Expect(identified, 2).GetProperty("negotiatedRpcVersion").GetInt32() != 1)
                    throw new NotSupportedException();

            // Discard a torn pair when a relevant transition interleaves the reads.
            bool changed;
            do
            {
                var (streaming, reconnecting, streamChanged) = await ReadStatusAsync(true, ct).ConfigureAwait(false);
                var (recording, paused, recordChanged) = await ReadStatusAsync(false, ct).ConfigureAwait(false);
                changed = streamChanged || recordChanged;
                current = new(ObsStatus.Connected, streaming || reconnecting, recording || paused, paused, reconnecting);
            }
            while (changed);
        }
        publish(current);
        while (true)
        {
            using var message = await ReceiveAsync(token).ConfigureAwait(false);
            var next = Transition(current, Expect(message, 5));
            if (next == current) continue;
            publish(current = next);
        }
    }

    private static JsonElement Expect(JsonDocument message, int op) =>
        message.RootElement.GetProperty("op").GetInt32() == op
            ? message.RootElement.GetProperty("d") : throw new InvalidDataException();

    private async Task<(bool Active, bool Held, bool Changed)> ReadStatusAsync(bool streaming, CancellationToken token)
    {
        await SendAsync(streaming ? StreamRequest : RecordRequest, token).ConfigureAwait(false);
        bool changed = false;
        while (true)
        {
            using var message = await ReceiveAsync(token).ConfigureAwait(false);
            if (message.RootElement.GetProperty("op").GetInt32() == 5)
            {
                changed |= IsOutput(Expect(message, 5), out _);
                continue;
            }
            var body = Expect(message, 7);
            if (!body.GetProperty("requestId").ValueEquals(streaming ? "s" : "r") ||
                !body.GetProperty("requestStatus").GetProperty("result").GetBoolean()) throw new InvalidDataException();
            var data = body.GetProperty("responseData");
            return (data.GetProperty("outputActive").GetBoolean(),
                data.GetProperty(streaming ? "outputReconnecting" : "outputPaused").GetBoolean(), changed);
        }
    }

    private static bool IsOutput(JsonElement body, out bool recording)
    {
        var type = body.GetProperty("eventType");
        recording = type.ValueEquals("RecordStateChanged");
        return recording || type.ValueEquals("StreamStateChanged");
    }

    private const string OutputPrefix = "OBS_WEBSOCKET_OUTPUT_";

    internal static ObsSnapshot Transition(ObsSnapshot current, JsonElement body)
    {
        if (!IsOutput(body, out bool recording)) return current;
        // outputActive can be false while reconnecting. Only an explicit
        // STOPPED ends a claim. STARTING by itself never activates one.
        return body.GetProperty("eventData").GetProperty("outputState").GetString() switch
        {
            OutputPrefix + "STOPPED" => recording
                ? current with { Recording = false, Paused = false }
                : current with { Streaming = false, Reconnecting = false },
            OutputPrefix + "STARTED" => recording
                ? current with { Recording = true, Paused = false }
                : current with { Streaming = true, Reconnecting = false },
            OutputPrefix + "RESUMED" when recording => current with { Recording = true, Paused = false },
            OutputPrefix + "RECONNECTED" when !recording => current with { Streaming = true, Reconnecting = false },
            OutputPrefix + "PAUSED" when recording && current.Recording => current with { Paused = true },
            OutputPrefix + "RECONNECTING" when !recording && current.Streaming => current with { Reconnecting = true },
            OutputPrefix + "STARTING" or OutputPrefix + "STOPPING" => current,
            _ => throw new InvalidDataException(),
        };
    }
}
