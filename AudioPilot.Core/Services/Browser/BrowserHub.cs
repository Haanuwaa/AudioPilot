using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32.SafeHandles;

namespace AudioPilot.Services.Browser;

internal enum BrowserPinState { None, Desktop, Tab, MissingTab }

internal readonly record struct BrowserStatus(
    bool Listening, int Connections, int SharedDocuments, int FullConnections, BrowserPinState Pin)
{
    internal BrowserControls? PinnedControls { get; init; }
}

/// <summary>
/// Current-session tab inventory. The browser never supplies desktop identities
/// or commands. A vanished pin deliberately remains unavailable until cleared.
/// </summary>
public static partial class BrowserHub
{
    private static readonly Lock Gate = new();
    private static readonly List<BrowserPeer> Peers = [];
    private static CancellationTokenSource? _server;
    private static string? _host;
    private static long _lifecycle;
    internal static bool Listening { get { lock (Gate) return _server != null; } }
    private static IReadOnlyList<BrowserTab> _tabs = [];
    private static string? _pin;
    private static long _pinRevision;
    private static BrowserPeer? _owner;
    public static event Action? Changed;

    internal static BrowserStatus CaptureStatus()
    {
        lock (Gate)
        {
            int full = 0;
            foreach (var peer in Peers)
                if (peer.Tabs.Length == BrowserProtocol.DocumentLimit) full++;
            // A site grant alone is not a pin. Keep a vanished target distinct from automatic routing.
            var pin = _pin == null ? BrowserPinState.None :
                _pin.StartsWith("app:", StringComparison.Ordinal) ? BrowserPinState.Desktop :
                FindPeer(_pin) != null ? BrowserPinState.Tab : BrowserPinState.MissingTab;
            BrowserControls? controls = null;
            if (pin == BrowserPinState.Tab && _owner != null)
                foreach (var tab in _owner.Tabs)
                    if (tab.Id == _pin) { controls = tab.Controls; break; }
            return new(_server != null, Peers.Count, _tabs.Count, full, pin) { PinnedControls = controls };
        }
    }

    public static IReadOnlyList<BrowserTab> Tabs => Volatile.Read(ref _tabs);
    public static string? Pin
    {
        get { lock (Gate) return _pin; }
        set
        {
            lock (Gate)
            {
                if (_pin == value)
                {
                    // Clearing an already empty pin still supersedes pending discovery.
                    _pinRevision++;
                }
                else SetPin(value, value == null ? null : FindPeer(value));
            }
            Notify();
        }
    }

    public static (string? Pin, long Revision) CapturePin()
    {
        lock (Gate) return (_pin, _pinRevision);
    }

    public static bool TrySetTabPin(long revision, string? target) =>
        TrySetPin(revision, target, false, CancellationToken.None);

    internal static bool TryCycle(long revision, string target, CancellationToken token) =>
        TrySetPin(revision, target, true, token);

    private static bool TrySetPin(long revision, string? target, bool allowApp, CancellationToken token)
    {
        lock (Gate)
        {
            if (token.IsCancellationRequested || _pinRevision != revision) return false;
            var owner = target == null ? null : FindPeer(target);
            if (target != null && owner == null && (!allowApp || !target.StartsWith("app:", StringComparison.Ordinal))) return false;
            SetPin(target, owner);
        }
        Notify();
        return true;
    }

    public static bool IsValidSite(string site) => BrowserProtocol.IsValidSite(site);

    internal static bool? ReadSiteActivity(string site)
    {
        lock (Gate)
        {
            bool full = false;
            foreach (var peer in Peers)
                if (peer.Tabs.Length == BrowserProtocol.DocumentLimit) full = true;
            return SharedSiteActivity(site, _tabs, full);
        }
    }

    // A missing grant, closed tab or incomplete inventory is not evidence of silence.
    internal static bool? SharedSiteActivity(string site, IReadOnlyList<BrowserTab> tabs, bool full)
    {
        bool found = false;
        for (int i = 0; i < tabs.Count; i++)
        {
            var tab = tabs[i];
            if (tab.Site != site) continue;
            if (tab.Audible && !tab.Muted) return true;
            found = true;
        }
        return found && !full ? false : null;
    }

    public static bool IsSiteActive(string site)
    {
        var snapshot = Tabs;
        for (int i = 0; i < snapshot.Count; i++)
        {
            var tab = snapshot[i];
            if (tab.Site == site && tab.Audible && !tab.Muted) return true;
        }
        return false;
    }

    public static void Start()
    {
        long lifecycle;
        lock (Gate) lifecycle = _lifecycle;
        string? path = AppDataPaths.TryGetInstalledDataRoot(out _) ? BrowserTransport.PairedImage(isHost: false) : null;
        bool changed;
        lock (Gate)
        {
            // A registration lookup that spans a disconnect cannot restart the old listener.
            if (lifecycle != _lifecycle || string.Equals(path, _host, StringComparison.OrdinalIgnoreCase)) return;
            changed = _server != null;
            if (changed) StopLocked(keepNativePin: true);
            if (path != null) StartLocked(path);
        }
        if (changed) Notify();
    }

    private static void StartLocked(string path)
    {
        _lifecycle++;
        _host = path;
        var server = _server = new CancellationTokenSource();
        CancellationToken token = server.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => ListenAsync(path, token))).ConfigureAwait(false);
            }
            finally
            {
                lock (Gate)
                {
                    if (server == _server)
                    {
                        _server = null;
                        _host = null;
                    }
                    server.Dispose();
                }
            }
        });
    }

    public static void Stop(bool keepNativePin = false)
    {
        lock (Gate) StopLocked(keepNativePin);
        Notify();
    }

    private static void StopLocked(bool keepNativePin)
    {
        _lifecycle++;
        _server?.Cancel();
        _server = null;
        _host = null;
        Peers.Clear();
        _pinRevision++;
        if (!keepNativePin || _pin?.StartsWith("app:", StringComparison.Ordinal) != true) _pin = null;
        _owner = null;
        Volatile.Write(ref _tabs, []);
    }

    public static async Task<bool> SendAsync(string id, string action, double value, CancellationToken token) =>
        await SendDetailedAsync(id, action, value, token).ConfigureAwait(false) == BrowserReply.Accepted;

    internal static Task<BrowserReply> SendDetailedAsync(string id, string action, double value, CancellationToken token)
    {
        if (!BrowserProtocol.Allowed(action, value) || token.IsCancellationRequested) return Task.FromResult(BrowserReply.NotSent);
        BrowserPeer? peer;
        lock (Gate) peer = FindPeer(id);
        return peer?.SendAsync(id, action, value, token) ?? Task.FromResult(BrowserReply.NotSent);
    }

    private static BrowserPeer? FindPeer(string id)
    {
        foreach (var peer in Peers)
            if (peer.HasTab(id)) return peer;
        return null;
    }

    // Called only under Gate, ordering updates from independent browser ports
    // and desktop controls without writing to a slow client on the UI thread.
    private static void SetPin(string? pin, BrowserPeer? owner)
    {
        if (_owner != owner) _owner?.QueueSelection(null);
        _owner = owner;
        _pinRevision++;
        _pin = pin;
        owner?.QueueSelection(pin);
    }

    internal static void Publish(BrowserPeer peer, BrowserTab[] tabs, string? pin, string? expected)
    {
        lock (Gate)
        {
            if (!Peers.Contains(peer)) return;
            if (pin is { Length: > 0 })
            {
                SetPin(pin, peer);
            }
            else if (pin == "")
            {
                // The desktop may have selected a different document on this same port
                // while the popup's request to release the previous tab was in flight.
                if (_owner == peer && _pin == expected) SetPin(null, null);
                else peer.QueueSelection(_owner == peer ? _pin : null);
            }
            if (pin == null && peer.Tabs.AsSpan().SequenceEqual(tabs)) return;
            peer.Tabs = tabs;
            Refresh();
        }
        Notify();
    }

    internal static void SetPreview(params BrowserTab[] tabs)
    {
        lock (Gate)
        {
            if (_server != null) throw new InvalidOperationException();
            Volatile.Write(ref _tabs, Array.AsReadOnly(tabs));
        }
        Notify();
    }

    private static void Refresh() =>
        Volatile.Write(ref _tabs, Array.AsReadOnly(Peers.SelectMany(p => p.Tabs).ToArray()));

    private static void Notify()
    {
        foreach (var handler in Delegate.EnumerateInvocationList(Changed))
        {
            try { handler(); }
            catch (Exception) { /* Keep UI teardown and notification failures out of the reader loop. */ }
        }
    }

    private static async Task ListenAsync(string path, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(BrowserTransport.PipeName, PipeDirection.InOut, 16,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(token).ConfigureAwait(false);
                if (!GetNamedPipeClientProcessId(server.SafePipeHandle, out uint pid) || !BrowserTransport.MatchesProcess(pid, path)) continue;
                byte[] prefix = new byte[4];
                using (var handshake = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    handshake.CancelAfter(5000);
                    await server.ReadExactlyAsync(prefix, handshake.Token).ConfigureAwait(false);
                }
                if (!SingleInstanceHelper.VerifyClientIntegrity(server)) continue;
                await ServeAsync(server, prefix, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                or OperationCanceledException or ObjectDisposedException or System.Text.Json.JsonException
                or SecurityException or ArgumentException or InvalidOperationException)
            {
                if (token.IsCancellationRequested) return;
                await Task.Delay(250, token).ConfigureAwait(false);
            }
        }
    }

    internal static async Task ServeAsync(Stream server, byte[] prefix, CancellationToken token)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        var peer = new BrowserPeer(server, lifetime.Token);
        lock (Gate)
        {
            token.ThrowIfCancellationRequested();
            Peers.Add(peer);
        }
        try
        {
            await peer.ReadAsync(prefix).ConfigureAwait(false);
        }
        finally
        {
            lifetime.Cancel();
            bool notify;
            lock (Gate)
            {
                notify = Peers.Remove(peer) && peer.Tabs.Length != 0;
                if (_owner == peer) _owner = null;
                if (notify) Refresh();
            }
            if (notify) Notify();
        }
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint pid);
}
