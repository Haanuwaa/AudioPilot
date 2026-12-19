using System.Windows.Threading;
using AudioPilot.Logging;
using AudioPilot.Models;

namespace AudioPilot.Coordinators;

/// <summary>Coalesces session notifications until the UI can project them onto existing mixer rows.</summary>
internal sealed class MixerSessionProjectionQueue(Dispatcher dispatcher, Logger logger, Action<AudioMixerMode, string, float, bool> apply)
{
    private readonly record struct SessionKey(AudioMixerMode Mode, string Endpoint, string Instance)
    {
        public bool Equals(SessionKey other) => Mode == other.Mode
            && StringComparer.OrdinalIgnoreCase.Equals(Endpoint, other.Endpoint)
            && StringComparer.OrdinalIgnoreCase.Equals(Instance, other.Instance);

        public override int GetHashCode() => HashCode.Combine(Mode,
            StringComparer.OrdinalIgnoreCase.GetHashCode(Endpoint),
            StringComparer.OrdinalIgnoreCase.GetHashCode(Instance));
    }

    private readonly Lock _sync = new();
    private Dictionary<SessionKey, (float Volume, bool Muted)> _pending = [];
    private Dictionary<SessionKey, (float Volume, bool Muted)> _batch = [];
    private bool _scheduled;
    private volatile bool _stopped;

    internal void Enqueue(AudioSessionLifecycleSignal signal)
    {
        if (signal.VolumePercent is not float volume || signal.IsMuted is not bool muted || string.IsNullOrWhiteSpace(signal.SessionInstanceId)) return;

        lock (_sync)
        {
            if (_stopped) return;
            _pending[new(signal.MixerMode, signal.EndpointId ?? "", signal.SessionInstanceId)] = (volume, muted);
            if (_scheduled) return;
            _scheduled = true;
        }

        if (dispatcher.CheckAccess()) Drain();
        else Post(DispatcherPriority.DataBind);
    }

    internal void Stop()
    {
        lock (_sync)
        {
            _stopped = true;
            _pending.Clear();
        }
    }

    private void Post(DispatcherPriority priority)
    {
        try
        {
            if (dispatcher.InvokeAsync(Drain, priority).Status == DispatcherOperationStatus.Aborted) Stop();
        }
        catch (InvalidOperationException) when (AppDispatcherHelper.IsDispatcherUnavailable(dispatcher))
        {
            Stop();
        }
    }

    private void Drain()
    {
        // Only the dispatcher touches the detached batch. Producers can fill the other buffer during callbacks.
        lock (_sync)
        {
            if (_stopped) return;
            (_pending, _batch) = (_batch, _pending);
        }

        foreach (var (key, state) in _batch)
        {
            if (_stopped) break;
            try { apply(key.Mode, key.Instance, state.Volume, state.Muted); }
            catch (Exception ex)
            {
                logger.Warning(nameof(MixerSessionProjectionQueue), "Failed to project mixer session state", nameof(Drain), ex);
            }
        }
        _batch.Clear();

        lock (_sync)
        {
            _scheduled = _pending.Count != 0;
            if (!_scheduled) return;
        }

        // Continuous changes must yield to input and rendering between batches.
        Post(DispatcherPriority.Background);
    }
}
