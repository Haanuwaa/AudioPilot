using System.Diagnostics;
using System.Windows.Threading;

namespace AudioPilot.Services.UI;

/// <summary>
/// Explorer reports clicks by tray icon, and can stop reporting clicks for earlier banners
/// as soon as a second notification is submitted. Keep only one in flight per icon.
/// </summary>
internal sealed class TrayBalloonQueue(Dispatcher dispatcher, Func<TimeSpan> fallbackDelay)
{
    private const int MaxPending = 8;
    private readonly Queue<(MainWindowOpenTarget Target, Func<bool> Send, TaskCompletionSource<bool> Result)> _pending = new();
    private MainWindowOpenTarget? _active;
    private long _sentAt;
    private DispatcherTimer? _timer;

    public Task<bool> ShowAsync(MainWindowOpenTarget target, Func<bool> send)
    {
        dispatcher.VerifyAccess();
        // A fresh request can recover after a lost shell callback. Keep the old click
        // target until a replacement actually succeeds, even after a long hover.
        if (_pending.Count == 0 && _active == null)
            return Task.FromResult(TrySend(target, send));

        if (_pending.Count >= MaxPending) return Task.FromResult(false);
        TimeSpan delay = _pending.Count == 0 ? fallbackDelay() : TimeSpan.Zero;
        if (_pending.Count == 0 && Stopwatch.GetElapsedTime(_sentAt) >= delay + TimeSpan.FromMinutes(5))
            return Task.FromResult(TrySend(target, send));

        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending.Enqueue((target, send, result));
        if (_pending.Count == 1) Schedule(delay);
        return result.Task;
    }

    public MainWindowOpenTarget Finish()
    {
        dispatcher.VerifyAccess();
        MainWindowOpenTarget target = _active ?? MainWindowOpenTarget.Default;
        _active = null;
        // Leave the native callback before rechecking visibility and sending the next banner.
        if (_pending.Count > 0) Schedule(TimeSpan.Zero);
        return target;
    }

    public void Clear()
    {
        _timer?.Stop();
        _active = null;
        RejectPending();
    }

    private void RejectPending()
    {
        while (_pending.TryDequeue(out var item)) item.Result.TrySetResult(false);
    }

    private bool TrySend(MainWindowOpenTarget target, Func<bool> send)
    {
        if (!send()) return false;
        _active = target;
        _sentAt = Stopwatch.GetTimestamp();
        return true;
    }

    private void Schedule(TimeSpan delay)
    {
        if (_timer == null)
        {
            _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher);
            _timer.Tick += Drain;
        }
        _timer.Stop();
        _timer.Interval = delay > TimeSpan.Zero ? delay : TimeSpan.Zero;
        _timer.Start();
    }

    private void Drain(object? sender, EventArgs e)
    {
        _timer!.Stop();
        if (_active != null)
        {
            // A timeout is not proof that the banner disappeared. Submitting the next
            // notification here would disable clicks on a still-visible banner.
            RejectPending();
            return;
        }
        while (_pending.TryDequeue(out var item))
        {
            bool sent;
            try { sent = TrySend(item.Target, item.Send); }
            catch (Exception ex)
            {
                item.Result.TrySetException(ex);
                continue;
            }
            item.Result.TrySetResult(sent);
            if (!sent) continue;
            if (_pending.Count > 0) Schedule(fallbackDelay());
            break;
        }
    }
}
