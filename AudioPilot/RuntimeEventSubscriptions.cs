namespace AudioPilot;

/// <summary>Owns one group of startup subscriptions with a common shutdown point.</summary>
internal sealed class RuntimeEventSubscriptions : IDisposable
{
    private readonly Stack<Action> _detach = new(6);
    private readonly Action<Exception> _report;

    private RuntimeEventSubscriptions(Action<Exception> report) => _report = report;

    internal static RuntimeEventSubscriptions Register(Action<RuntimeEventSubscriptions> register, Action<Exception> report)
    {
        var events = new RuntimeEventSubscriptions(report);
        try
        {
            register(events);
            return events;
        }
        catch
        {
            events.Dispose();
            throw;
        }
    }

    internal void Subscribe(Action subscribe, Action unsubscribe)
    {
        subscribe();
        _detach.Push(unsubscribe);
    }

    internal void Own(IDisposable registration) => _detach.Push(registration.Dispose);

    public void Dispose()
    {
        while (_detach.TryPop(out var unsubscribe))
        {
            try { unsubscribe(); }
            catch (Exception error)
            {
                // Neither a failed unsubscribe nor a failing logger should strand other hooks.
                try { _report(error); }
                catch (Exception) { }
            }
        }
    }
}
