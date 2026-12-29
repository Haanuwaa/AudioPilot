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
        bool deafen = vm.Deafen;
        var output = Read(true, deafen);
        var input = Read(false, deafen);
        bool partial = deafen && (output?.ScopeMute != "muted" || input?.ScopeMute != "muted");
        _last = new(output, input, deafen, active, vm.AutomaticRoutinesPaused, ducking,
            vm.GetSeekStepFromCli(SeekStepOperation.Current), vm.MixOffset, partial);
        _updated = Environment.TickCount64;
        return _last;
    }, token);

    private WatchEndpoint? Read(bool output, bool deafen)
    {
        try
        {
            WatchEndpoint? endpoint = null;
            var observation = audio.ReadMuteObservation(output, deafen, device =>
            {
                bool ok = EndpointVolumeOperations.TryGetEndpointVolumeState(logger, device, "watch", out float volume, out bool muted);
                endpoint = (output ? _playback : _capture).Read(device.ID, device.FriendlyName,
                    ok && float.IsFinite(volume) ? (int)Math.Round(volume) : null, ok ? muted : null);
            });
            return endpoint == null ? null : endpoint with { ScopeMute = observation.Label };
        }
        catch (Exception) { return null; }
    }
}
