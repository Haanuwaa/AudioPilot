using AudioPilot.Cli;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.ViewModels;

namespace AudioPilot.Services.Audio;

internal sealed class WatchPublisher(AudioDeviceService audio, Logger logger, AppViewModel vm)
{
    private readonly WatchEndpointTracker _playback = new();
    private readonly WatchEndpointTracker _capture = new();
    private WatchState? _last;
    private long _updated;

    internal Task RunAsync() => RunListenersAsync(WatchStream.Name, ReadAsync, logger, vm.ShutdownToken);

    internal static Task RunListenersAsync(string name, Func<CancellationToken, Task<WatchState>> read,
        Logger logger, CancellationToken token)
    {
        var workers = new Task[WatchStream.ListenerCount];
        for (int i = 0; i < workers.Length; i++)
            workers[i] = Task.Run(ListenAsync, CancellationToken.None);
        return Task.WhenAll(workers);

        async Task ListenAsync()
        {
            while (!token.IsCancellationRequested)
            {
                try { await WatchStream.ServeAsync(name, read, token).ConfigureAwait(false); }
                catch (Exception) when (token.IsCancellationRequested) { return; }
                catch (Exception ex)
                {
                    logger.Warning("Watch", $"Subscriber stopped ({ex.GetType().Name}). Restarting listener.");
                    try { await Task.Delay(TimeSpan.FromSeconds(2), token).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                }
            }
        }
    }

    private Task<WatchState> ReadAsync(CancellationToken token) => ComThreadingHelper.RunOnCoreAudioThreadAsync(() =>
    {
        if (_last != null && Environment.TickCount64 - _updated < 200) return _last;
        var active = vm.ActiveWatchRoutines(out var ducking);
        _last = new(Read(true), Read(false), vm.Deafen, active, vm.AutomaticRoutinesPaused, ducking,
            vm.GetSeekStepFromCli(SeekStepOperation.Current));
        _updated = Environment.TickCount64;
        return _last;
    }, token);

    private WatchEndpoint? Read(bool output)
    {
        try
        {
            using var device = output ? audio.TryGetDefaultPlaybackDevice() : audio.GetDefaultRecordingDevice();
            if (device == null) return null;
            bool ok = EndpointVolumeOperations.TryGetEndpointVolumeState(logger, device, "watch", out float volume, out bool muted);
            return (output ? _playback : _capture).Read(device.ID, device.FriendlyName,
                ok && float.IsFinite(volume) ? (int)Math.Round(volume) : null, ok ? muted : null);
        }
        catch (Exception) { return null; }
    }
}
