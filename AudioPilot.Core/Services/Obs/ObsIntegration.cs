using System.Security.Authentication;

namespace AudioPilot.Services.Obs;

internal static class ObsIntegration
{
    private const int DefaultPort = 4455;
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static CancellationTokenSource? _stop;
    private static Task _worker = Task.CompletedTask;
    // Set by the worker before publishing SessionInvalidated. Only read after draining it.
    private static int _revokedPid;
    private static volatile ObsSnapshot _current = new(ObsStatus.Disabled);
    private static volatile int _port = DefaultPort;
    private static volatile bool _remembered;
    private static string? _password;
    private static bool _stopped;

    internal static ObsSnapshot Current => _current;
    internal static int Port => _port;
    internal static bool Remembered => _remembered;
    internal static event Action? Changed;

    // All configuration changes are serialized. Drain the old observer before
    // publishing a replacement so late events cannot change its snapshot.
    internal static Task InitializeAsync() => ChangeAsync(Command.Load);
    internal static Task RetryAsync() => ChangeAsync(Command.Retry);
    internal static Task ResumeAsync() => ChangeAsync(Command.Resume);
    internal static Task DisconnectAsync() => ChangeAsync(Command.Disconnect);
    internal static Task ShutdownAsync() => ChangeAsync(Command.Shutdown);
    internal static Task ConnectAsync(int port, string password, bool remember)
    {
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        if (string.IsNullOrEmpty(password) || password.Length > 1024 || password.Contains('\0'))
            throw new ArgumentException(null, nameof(password));
        return ChangeAsync(Command.Connect, port, password, remember);
    }

    private enum Command { Load, Connect, Disconnect, Retry, Resume, Shutdown }

    private static async Task ChangeAsync(Command command, int port = DefaultPort, string? password = null, bool remember = false)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_stopped) return;
            if (command == Command.Resume && !Current.CanRetryOnWake) return;
            switch (command)
            {
                case Command.Resume when _password == null && _remembered:
                case Command.Retry when _password == null && _remembered:
                case Command.Load:
                    if (_password != null) return;
                    try
                    {
                        var credentials = await Task.Run(ObsCredentials.Read).ConfigureAwait(false);
                        if (!credentials.HasValue)
                        {
                            if (_remembered)
                            {
                                _remembered = false;
                                Publish(new(ObsStatus.Disabled));
                            }
                            return;
                        }
                        (port, password) = credentials.Value;
                        remember = true;
                    }
                    catch (Exception)
                    {
                        _remembered = true;
                        Publish(new(ObsStatus.Error));
                        return;
                    }
                    break;
                case Command.Connect when remember:
                    await Task.Run(() => ObsCredentials.Save(port, password!)).ConfigureAwait(false);
                    break;
                case Command.Connect:
                case Command.Disconnect:
                    if (_remembered) await Task.Run(ObsCredentials.Delete).ConfigureAwait(false);
                    break;
                case Command.Shutdown:
                    _stopped = true;
                    break;
                case Command.Resume:
                case Command.Retry:
                    if (_password == null) return;
                    (port, password, remember) = (_port, _password, _remembered);
                    break;
            }

            if (_stop != null)
            {
                await _stop.CancelAsync().ConfigureAwait(false);
                await _worker.ConfigureAwait(false);
                _worker = Task.CompletedTask;
                _stop.Dispose();
                _stop = null;
                if (command == Command.Resume && !Current.CanRetryOnWake)
                {
                    // Kick can arrive while wake is cancelling the socket. In that
                    // case resume only the offline wait, never the connection.
                    if (Current is { Status: ObsStatus.SessionInvalidated, ProcessExitConfirmed: false })
                    {
                        _stop = new();
                        _worker = ObserveRevokedExitAsync(_revokedPid, _stop.Token);
                    }
                    return;
                }
            }
            _password = password;
            _port = port;
            _remembered = remember;
            if (_stopped)
            {
                _current = new(ObsStatus.Disabled);
                return;
            }
            Publish(new(password == null ? ObsStatus.Disabled : ObsStatus.Connecting), force: true);
            if (password == null) return;
            _stop = new();
            var token = _stop.Token;
            _worker = Task.Run(() => MonitorAsync(port, password, token));
        }
        finally { Gate.Release(); }
    }

    private static void Publish(ObsSnapshot snapshot, bool force = false)
    {
        if (!force && _current == snapshot) return;
        _current = snapshot;
        Changed?.Invoke();
    }

    private static async Task ObserveRevokedExitAsync(int pid, CancellationToken token)
    {
        try
        {
            await ObsProcess.WaitForExitAsync(pid, token).ConfigureAwait(false);
            Publish(new(ObsStatus.SessionInvalidated) { ProcessExitConfirmed = true });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private static async Task MonitorAsync(int port, string password, CancellationToken token)
    {
        int delay = 1;
        int rejectedPid = 0;
        ObsStatus rejection = default;
        try
        {
            while (!token.IsCancellationRequested)
            {
                int pid = 0;
                try
                {
                    pid = ObsProcess.TryFind() ?? throw new IOException();
                    if (pid <= 0)
                    {
                        if (pid == 0) rejectedPid = 0;
                        Publish(new(pid == 0 ? ObsStatus.Closed : ObsStatus.MultipleInstances));
                        delay = 1;
                        await Task.Delay(TimeSpan.FromSeconds(4), token).ConfigureAwait(false);
                        continue;
                    }
                    // Do not repeatedly send rejected credentials. Still detect
                    // shutdown, so a lost connection cannot pin a claim forever.
                    if (pid == rejectedPid)
                    {
                        Publish(new(rejection));
                        await Task.Delay(TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
                        continue;
                    }
                    using var protocol = new ObsProtocol();
                    using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
                    Task observe = protocol.ObserveAsync(port, password, pid, s => Publish(s), lifetime.Token);
                    try
                    {
                        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
                        while (!observe.IsCompleted)
                        {
                            var tick = timer.WaitForNextTickAsync(lifetime.Token).AsTask();
                            if (await Task.WhenAny(observe, tick).ConfigureAwait(false) == observe) break;
                            await tick.ConfigureAwait(false);
                            if (ObsProcess.TryFind() != pid) break;
                        }
                    }
                    finally
                    {
                        await lifetime.CancelAsync().ConfigureAwait(false);
                        await observe.ConfigureAwait(false);
                    }
                }
                catch (ObsProtocol.SessionInvalidatedException)
                {
                    // The server revoked our session, not necessarily the live output.
                    // Keep claims until a confirmed exit, an explicit disconnect or a
                    // fresh snapshot after the user chooses Retry.
                    _revokedPid = pid;
                    Publish(new(ObsStatus.SessionInvalidated));
                    await ObserveRevokedExitAsync(pid, token).ConfigureAwait(false);
                    return;
                }
                catch (Exception) when (token.IsCancellationRequested) { return; }
                catch (Exception ex) when (ex is AuthenticationException or NotSupportedException)
                {
                    rejectedPid = pid;
                    rejection = ex is AuthenticationException ? ObsStatus.AuthenticationFailed : ObsStatus.Incompatible;
                    Publish(new(rejection));
                }
                catch (Exception)
                {
                    if (Current.Status == ObsStatus.Connected) delay = 1;
                    if (pid > 0 && ObsProcess.TryFind() is int current && current != pid)
                    {
                        Publish(new(current == 0 ? ObsStatus.Closed : current < 0 ? ObsStatus.MultipleInstances : ObsStatus.Connecting));
                        continue;
                    }
                    Publish(new(ObsStatus.Unavailable));
                    await Task.Delay(TimeSpan.FromSeconds(delay), token).ConfigureAwait(false);
                    delay = Math.Min(30, delay * 2);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) { Publish(new(ObsStatus.Error)); }
    }
}
