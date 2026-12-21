using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using AudioPilot.UpdateProtocol;

namespace AudioPilot.Updater;

internal sealed record PackageIdentity(Uri Url, long Length, string Sha256)
{
    // Temporary signed CDN redirects belong only to the in-flight HTTP request.
    internal static bool IsPersistableUrl(Uri url) => url.IsAbsoluteUri && url.Scheme == Uri.UriSchemeHttps &&
        url.UserInfo.Length == 0 && url.Query.Length == 0 && url.Fragment.Length == 0 && OwnedWorkspace.FitsSource(url.AbsoluteUri);

    public void Validate()
    {
        if (!IsPersistableUrl(Url) || Length is <= 0 or > 1024L * 1024 * 1024 ||
            Sha256.Length != 64 || !Sha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("Invalid package identity.");
    }
}

internal enum DownloadOutcome { Verified, Paused, Cancelled }
internal sealed record DownloadCheckpoint(PackageIdentity Package, string? ETag, bool Paused);

/// <summary>One streaming transfer per workspace. A pause retains bytes; cancel discards them.</summary>
internal sealed class ResumableDownload(HttpClient client, OwnedWorkspace workspace, Func<long, CancellationToken, Task>? transferCheckpoint = null,
    TimeProvider? timeProvider = null, TimeSpan? inactivityTimeout = null)
{
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly TimeSpan _inactivityTimeout = inactivityTimeout is { } requested &&
        (requested <= TimeSpan.Zero || requested.TotalMilliseconds > uint.MaxValue - 1)
        ? throw new ArgumentOutOfRangeException(nameof(inactivityTimeout)) : inactivityTimeout ?? TimeSpan.FromSeconds(30);

    public async Task<DownloadOutcome> RunAsync(PackageIdentity package, CancellationToken pauseToken,
        IProgress<long>? progress, CancellationToken cancellationToken, Action? verifying = null)
    {
        package.Validate();
        using var ownership = workspace.Lock();
        string partial = workspace.Resolve("package.partial");
        string checkpointPath = workspace.Resolve("download.json");
        File.Delete(workspace.Resolve("package.verified"));
        using var transfer = CancellationTokenSource.CreateLinkedTokenSource(pauseToken, cancellationToken);
        CancellationToken transferToken = transfer.Token;
        DownloadCheckpoint? checkpoint = null;
        try
        {
            if (File.Exists(checkpointPath))
                checkpoint = OwnedWorkspace.ReadJson<DownloadCheckpoint>(checkpointPath);
        }
        // This is disposable transfer state. Never use a malformed validator in a request.
        catch (Exception error) when (error is System.Text.Json.JsonException or InvalidDataException) { }
        long offset = File.Exists(partial) ? new FileInfo(partial).Length : 0;
        if (checkpoint?.Package != package || checkpoint.ETag is { } saved && !IsUsableTag(saved) || offset > package.Length)
        {
            File.Delete(partial);
            File.Delete(checkpointPath);
            checkpoint = null;
            offset = 0;
        }
        progress?.Report(offset);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (pauseToken.IsCancellationRequested)
            {
                OwnedWorkspace.WriteJson(checkpointPath, new DownloadCheckpoint(package, checkpoint?.ETag, true));
                return DownloadOutcome.Paused;
            }

            if (offset < package.Length)
            {
                using var initial = await ReadPackageHeadersAsync(package.Url, offset, checkpoint?.ETag, transferToken).ConfigureAwait(false);
                bool restart = offset > 0 && initial.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable;
                if (restart)
                {
                    transferToken.ThrowIfCancellationRequested();
                    initial.Dispose();
                    File.Delete(partial);
                    File.Delete(checkpointPath);
                    checkpoint = null;
                    offset = 0;
                    progress?.Report(0);
                }
                using var fresh = restart
                    ? await ReadPackageHeadersAsync(package.Url, 0, null, transferToken).ConfigureAwait(false)
                    : null;
                var response = fresh ?? initial;
                if (response.Content.Headers.ContentEncoding.Count != 0)
                    throw new InvalidDataException("Encoded package transfers cannot be resumed safely.");
                bool append = response.StatusCode == HttpStatusCode.PartialContent;
                if (append)
                {
                    var range = response.Content.Headers.ContentRange;
                    if (range?.Unit != "bytes" || range.From != offset || range.To != package.Length - 1 || range.Length != package.Length)
                        throw new InvalidDataException("Server returned an inconsistent byte range.");
                }
                else
                {
                    response.EnsureSuccessStatusCode();
                    if (response.StatusCode != HttpStatusCode.OK) throw new InvalidDataException("Expected a complete package response.");
                    if (offset != 0)
                    {
                        File.Delete(partial);
                        offset = 0;
                        progress?.Report(0);
                    }
                }
                if (response.Content.Headers.ContentLength is long length && length != package.Length - offset)
                    throw new InvalidDataException("Package response length does not match its identity.");
                string? tag = response.Headers.ETag is { IsWeak: false } etag && IsUsableTag(etag.Tag) ? etag.Tag : null;
                if (append && checkpoint?.ETag is string prior && tag != prior)
                    throw new InvalidDataException("Package changed while resuming.");
                checkpoint = new DownloadCheckpoint(package, tag, false);
                OwnedWorkspace.WriteJson(checkpointPath, checkpoint);
                using var stalled = new CancellationTokenSource(Timeout.InfiniteTimeSpan, _time);
                using var reading = CancellationTokenSource.CreateLinkedTokenSource(transferToken, stalled.Token);
                await using var input = await response.Content.ReadAsStreamAsync(transferToken).ConfigureAwait(false);
                OwnedWorkspace.CheckAncestors(partial);
                bool resume = offset > 0;
                if (!resume) File.Delete(partial);
                await using var output = new FileStream(partial, resume ? FileMode.Open : FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
                UpdateFileIdentity.RequireUnlinked(output);
                if (output.Length != offset) throw new InvalidDataException("The partial package changed before resuming.");
                output.Position = offset;
                byte[] buffer = new byte[65536];
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int count;
                    stalled.CancelAfter(_inactivityTimeout);
                    try { count = await input.ReadAsync(buffer, reading.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (stalled.IsCancellationRequested && !transferToken.IsCancellationRequested)
                    { throw new TimeoutException("The package download stopped receiving data; partial bytes were retained."); }
                    finally { stalled.CancelAfter(Timeout.InfiniteTimeSpan); }
                    if (count == 0) break;
                    if (offset + count > package.Length) throw new InvalidDataException("Package exceeds the declared length.");
                    await output.WriteAsync(buffer.AsMemory(0, count), transferToken).ConfigureAwait(false);
                    offset += count;
                    progress?.Report(offset);
                    if (transferCheckpoint != null) await transferCheckpoint(offset, transferToken).ConfigureAwait(false);
                }
                await output.FlushAsync(transferToken).ConfigureAwait(false);
                output.Flush(true);
                if (offset != package.Length) throw new EndOfStreamException("Package transfer was interrupted; partial bytes were retained.");
            }
            transferToken.ThrowIfCancellationRequested();
            verifying?.Invoke();
            await VerifyAsync(partial, package.Length, package.Sha256, transferToken).ConfigureAwait(false);
            transferToken.ThrowIfCancellationRequested();
            OwnedWorkspace.MoveFileWithRetry(partial, workspace.Resolve("package.verified"), overwrite: true);
            File.Delete(checkpointPath);
            return DownloadOutcome.Verified;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            File.Delete(partial);
            File.Delete(checkpointPath);
            return DownloadOutcome.Cancelled;
        }
        catch (OperationCanceledException) when (pauseToken.IsCancellationRequested)
        {
            if (File.Exists(partial))
            {
                OwnedWorkspace.CheckAncestors(partial);
                using var durable = new FileStream(partial, FileMode.Open, FileAccess.Write, FileShare.Read);
                UpdateFileIdentity.RequireUnlinked(durable);
                durable.Flush(true);
            }
            OwnedWorkspace.WriteJson(checkpointPath, new DownloadCheckpoint(package, checkpoint?.ETag, true));
            return DownloadOutcome.Paused;
        }
        catch (InvalidDataException)
        {
            File.Delete(partial);
            File.Delete(checkpointPath);
            progress?.Report(0);
            throw;
        }
    }

    private static bool IsUsableTag(string value)
    {
        // Only persist strong validators that can be replayed in an ASCII If-Range header.
        if (value.Length is < 2 or > 256 || value[0] != '"' || value[^1] != '"') return false;
        foreach (char c in value.AsSpan(1, value.Length - 2))
            if (c is < '!' or > '~' or '"') return false;
        return true;
    }

    private async Task<HttpResponseMessage> ReadPackageHeadersAsync(Uri url, long offset, string? etag, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.AcceptEncoding.ParseAdd("identity");
        if (offset > 0)
        {
            request.Headers.Range = new RangeHeaderValue(offset, null);
            if (etag != null) request.Headers.IfRange = new RangeConditionHeaderValue(etag);
        }
        using var deadline = new CancellationTokenSource(_inactivityTimeout, _time);
        using var reading = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
        try
        {
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, reading.Token).ConfigureAwait(false);
            if (response.RequestMessage?.RequestUri?.Scheme == Uri.UriSchemeHttps) return response;
            response.Dispose();
            throw new InvalidDataException("Package transfer left HTTPS.");
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !token.IsCancellationRequested)
        { throw new TimeoutException("The package server did not send response headers; partial bytes were retained."); }
    }

    public static async Task VerifyAsync(string path, long length, string sha256, CancellationToken token)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        UpdateFileIdentity.RequireUnlinked(stream);
        if (stream.Length != length || !Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false)).Equals(sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Package verification failed.");
    }
}
