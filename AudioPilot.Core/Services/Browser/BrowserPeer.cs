namespace AudioPilot.Services.Browser;

internal enum BrowserReply { NotSent, Accepted, Rejected, Unconfirmed }

/// <summary>One browser port. Each accepted command has at most one outstanding reply.</summary>
internal sealed class BrowserPeer(Stream pipe, CancellationToken lifetime)
{
    private readonly SemaphoreSlim _sender = new(1, 1);
    private readonly Lock _selectionGate = new();
    private string? _selection;
    private bool _publishing;
    private volatile Pending? _pending;
    private volatile Dictionary<string, BrowserTab> _ids = [];
    private int _queued;
    private sealed record Pending(string Request, TaskCompletionSource<BrowserReply> Reply);

    internal BrowserTab[] Tabs { get; set; } = [];
    internal bool HasTab(string id) => LocalId(id) != null;

    private string? LocalId(string id)
    {
        foreach (var (local, tab) in _ids)
            if (tab.Id == id) return local;
        return null;
    }

    internal void QueueSelection(string? id)
    {
        lock (_selectionGate)
        {
            _selection = id ?? "";
            if (_publishing) return;
            _publishing = true;
            _ = Task.Run(FlushSelectionAsync);
        }
    }

    private async Task FlushSelectionAsync()
    {
        try
        {
            while (true)
            {
                await _sender.WaitAsync(lifetime).ConfigureAwait(false);
                try
                {
                    string selection;
                    lock (_selectionGate)
                    {
                        selection = _selection!;
                        _selection = null;
                    }
                    using var write = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
                    write.CancelAfter(2000);
                    await pipe.WriteAsync(BrowserProtocol.Selection(LocalId(selection) ?? ""), write.Token).ConfigureAwait(false);
                }
                finally { _sender.Release(); }
                lock (_selectionGate)
                {
                    if (_selection != null) continue;
                    _publishing = false;
                    return;
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // A lost unpin must invalidate any temporary grants for this port.
            pipe.Dispose();
        }
    }

    internal async Task ReadAsync(byte[] prefix)
    {
        byte[] buffer = new byte[4096];
        bool active = false;
        bool announced = false;
        while (true)
        {
            int size = BrowserTransport.Size(prefix, BrowserTransport.MaxPayload);
            if (buffer.Length < size) buffer = new byte[size];
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime))
            {
                deadline.CancelAfter(5000);
                await pipe.ReadExactlyAsync(buffer.AsMemory(0, size), deadline.Token).ConfigureAwait(false);
            }
            var message = BrowserProtocol.Decode(buffer.AsSpan(0, size));
            if (message.Tabs is { } tabs)
            {
                // Older extensions ignore unknown messages. A preceding empty
                // snapshot can already have queued an unpin acknowledgement.
                if (!announced && tabs.Length != 0)
                {
                    using var write = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
                    write.CancelAfter(2000);
                    await _sender.WaitAsync(write.Token).ConfigureAwait(false);
                    try { await pipe.WriteAsync(BrowserProtocol.Capabilities(), write.Token).ConfigureAwait(false); }
                    finally { _sender.Release(); }
                    announced = true;
                }
                var ids = new Dictionary<string, BrowserTab>(tabs.Length);
                string? pin = message.Pin;
                string browser = message.Browser is "Edge" or "Chrome" or "Firefox" or "Floorp" ? message.Browser : "";
                var previous = _ids;
                active = false;
                for (int i = 0; i < tabs.Length; i++)
                {
                    var tab = tabs[i];
                    string local = tab.Id;
                    string id = previous.TryGetValue(local, out var old) && old.Site == tab.Site
                        ? old.Id : Guid.NewGuid().ToString("N");
                    tabs[i] = tab with { Id = id, Browser = browser };
                    ids.Add(local, tabs[i]);
                    if (message.Pin == local) pin = id;
                    active |= tab.Audible && !tab.Muted;
                }
                _ids = ids;
                string? expected = message.Expected is { } localId && previous.TryGetValue(localId, out var prior) ? prior.Id : null;
                BrowserHub.Publish(this, tabs, pin, expected);
            }
            else if (_pending is { } pending && message.Request == pending.Request)
            {
                pending.Reply.TrySetResult(message.Ok switch
                {
                    true => BrowserReply.Accepted,
                    false => BrowserReply.Rejected,
                    null => BrowserReply.Unconfirmed,
                });
            }

            using var wait = active ? CancellationTokenSource.CreateLinkedTokenSource(lifetime) : null;
            wait?.CancelAfter(45000);
            await pipe.ReadExactlyAsync(prefix, wait?.Token ?? lifetime).ConfigureAwait(false);
        }
    }

    internal async Task<BrowserReply> SendAsync(string id, string action, double value, CancellationToken token)
    {
        if (Interlocked.Increment(ref _queued) > 16)
        {
            Interlocked.Decrement(ref _queued);
            return BrowserReply.NotSent;
        }
        bool submitted = false;
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime, token);
            // The extension and renderer can each be suspended independently of this
            // process. Include time spent waiting for the sender in the wire deadline.
            const int commandTimeoutMs = 2000;
            long expiresAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + commandTimeoutMs;
            deadline.CancelAfter(commandTimeoutMs);
            await _sender.WaitAsync(deadline.Token).ConfigureAwait(false);
            try
            {
                if (LocalId(id) is not { } local) return BrowserReply.NotSent;
                var pending = new Pending(Guid.NewGuid().ToString("N"), new(TaskCreationOptions.RunContinuationsAsynchronously));
                _pending = pending;
                byte[] command = BrowserProtocol.Encode(pending.Request, local, action, value, expiresAt);
                deadline.Token.ThrowIfCancellationRequested();
                // A failed or canceled pipe write may already have delivered the frame.
                submitted = true;
                await pipe.WriteAsync(command, deadline.Token).ConfigureAwait(false);
                return await pending.Reply.Task.WaitAsync(deadline.Token).ConfigureAwait(false);
            }
            finally
            {
                _pending = null;
                _sender.Release();
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
        {
            return submitted ? BrowserReply.Unconfirmed : BrowserReply.NotSent;
        }
        finally { Interlocked.Decrement(ref _queued); }
    }
}
