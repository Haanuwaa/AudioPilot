using System.IO.Pipes;

namespace AudioPilot.Platform;

public partial class SingleInstanceHelper
{
    /// <summary>
    /// Cancels abandoned or expired requests without releasing serialization while an accepted operation is still running.
    /// The response can finish before native work drains; in that case its outcome is explicitly unknown.
    /// </summary>
    private async Task ExecuteCommandConnectionAsync(
        NamedPipeServerStream server,
        string payload,
        SemaphoreSlim gate,
        int commandTimeoutMs,
        CancellationToken shutdownToken,
        bool rejectWhenGateBusy = false)
    {
        using var lifetime = new PipeDeadline(commandTimeoutMs, _timeProvider, shutdownToken);
        using var stopWatching = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken);
        Task disconnect = CancelOnDisconnectAsync(server, lifetime.Source, stopWatching.Token);
        Task<SingleInstanceCommandResult>? execution = null;
        Action? afterResponse = null;
        bool entered = false;
        string requestId = Guid.NewGuid().ToString("N")[..8];
        try
        {
            SingleInstanceCommandResult response;
            try
            {
                if (rejectWhenGateBusy)
                {
                    entered = gate.Wait(0);
                }
                else
                {
                    await gate.WaitAsync(lifetime.Token).ConfigureAwait(false);
                    entered = true;
                }
                lifetime.Token.ThrowIfCancellationRequested();
                var handler = CommandRequested;
                if (!entered)
                {
                    response = new(4, ErrorCode: "device-wait-limit-reached",
                        ErrorMessage: $"Too many concurrent device waits are active (limit: {MaxConcurrentDeviceWaits}). Retry after an existing wait finishes.",
                        ProtocolVersion: ResponseProtocolVersion);
                }
                else if (handler == null)
                {
                    response = _isHeadless ? HeadlessBusyResponse
                        : new(3, ErrorCode: "ui-host-unavailable", ErrorMessage: "No command handler is available.", ProtocolVersion: ResponseProtocolVersion);
                }
                else
                {
                    _logger.Debug("SingleInstanceHelper", () => $"forwarded-command-start | requestId={requestId} action={ParseRequestMetadata(payload).Action}");
                    execution = Task.Run(async () =>
                    {
                        lifetime.Token.ThrowIfCancellationRequested();
                        return await handler(payload, lifetime.Token).ConfigureAwait(false);
                    }, CancellationToken.None);
                    response = await execution.WaitAsync(lifetime.Token).ConfigureAwait(false);
                    afterResponse = response.AfterResponse;
                }
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
            {
                bool dispatched = execution != null;
                response = new(4, ErrorCode: dispatched ? "forwarded-command-outcome-unknown" : "forwarded-command-expired",
                    ErrorMessage: dispatched
                        ? "The request expired or was canceled after dispatch; its outcome is unknown. Check current state before retrying."
                        : "The request expired or was canceled before execution began; no command was executed.",
                    ProtocolVersion: ResponseProtocolVersion);
                _logger.Info("SingleInstanceHelper", $"forwarded-command-canceled | requestId={requestId} dispatched={dispatched} shutdown={shutdownToken.IsCancellationRequested}");
            }
            catch (Exception ex)
            {
                _logger.Warning("SingleInstanceHelper", $"forwarded-command-failed | requestId={requestId}", nameof(ExecuteCommandConnectionAsync), ex);
                response = new(7, ErrorCode: "forwarded-runtime-failed", ErrorMessage: "Command execution failed in the running UI host.", ProtocolVersion: ResponseProtocolVersion);
            }

            using var writeDeadline = new PipeDeadline(_responseWriteTimeoutMs, _timeProvider, shutdownToken);
            try
            {
                await WriteResponseAsync(server, response, writeDeadline.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!shutdownToken.IsCancellationRequested)
            {
                _responseWriteTimedOutSource?.TrySetResult();
                _logger.Warning("SingleInstanceHelper", $"forwarded-response-timeout | requestId={requestId}");
            }
            catch (IOException)
            {
                _logger.Debug("SingleInstanceHelper", $"forwarded-response-disconnected | requestId={requestId}");
            }
        }
        finally
        {
            try
            {
                await stopWatching.CancelAsync().ConfigureAwait(false);
                await disconnect.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.Debug("SingleInstanceHelper", $"forwarded-disconnect-watch-failed | requestId={requestId} error={ex.GetType().Name}");
            }
            if (execution != null)
            {
                try
                {
                    SingleInstanceCommandResult completed = await execution.ConfigureAwait(false);
                    afterResponse ??= completed.AfterResponse;
                    _logger.Debug("SingleInstanceHelper", $"forwarded-command-drained | requestId={requestId}");
                }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
                catch (Exception ex)
                {
                    _logger.Debug("SingleInstanceHelper", $"forwarded-command-drain-failed | requestId={requestId} error={ex.GetType().Name}");
                }
            }
            if (entered) gate.Release();
            // An accepted exit must not cancel its own acknowledgement. The callback
            // queues shutdown without waiting on this connection's disposal.
            try { afterResponse?.Invoke(); }
            catch (Exception ex) { _logger.Warning("SingleInstanceHelper", "forwarded-after-response-failed", nameof(ExecuteCommandConnectionAsync), ex); }
        }
    }

    // Call only after the complete request or subscription. Any further input ends the exchange.
    internal static async Task CancelOnDisconnectAsync(NamedPipeServerStream server, CancellationTokenSource lifetime, CancellationToken stopToken)
    {
        try
        {
            _ = await server.ReadAsync(new byte[1], stopToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stopToken.IsCancellationRequested)
        {
            return;
        }
        catch (IOException) { }
        if (!stopToken.IsCancellationRequested)
        {
            await lifetime.CancelAsync().ConfigureAwait(false);
        }
    }
}
