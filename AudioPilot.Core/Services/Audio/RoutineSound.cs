using System.Runtime.InteropServices;
using AudioPilot.Logging;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace AudioPilot.Services.Audio;

internal sealed class RoutineSoundWaveProvider : IWaveProvider
{
    internal const int DefaultSampleRate = 48_000;
    internal const double DurationSeconds = 0.42;
    private const double AttackSeconds = 0.006;
    private const double ReleaseSeconds = 0.018;
    private const float Amplitude = 0.105f;

    // 60 ms leading silence lets Bluetooth/HDMI/USB DACs wake after a routine device switch;
    // warm G4 -> B4 -> D5 glass-chime confirmation cue with gentle overlap into the final bloom,
    // followed by a 50 ms silent tail so playback buffers flush cleanly.
    private static readonly (double Start, double Duration, double Frequency, double Weight)[] Notes =
    [
        (0.060, 0.070, 392.00, 0.90),
        (0.142, 0.080, 493.88, 0.95),
        (0.210, 0.160, 587.33, 0.92),
    ];

    private readonly int _sampleRate;
    private readonly int _totalFrames;
    private int _position;

    public RoutineSoundWaveProvider(int sampleRate = DefaultSampleRate)
    {
        _sampleRate = sampleRate > 0 ? sampleRate : DefaultSampleRate;
        _totalFrames = (int)Math.Round(_sampleRate * DurationSeconds);
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(_sampleRate, 1);
    }

    public WaveFormat WaveFormat { get; }

    public int Read(Span<byte> buffer)
    {
        Span<float> samples = MemoryMarshal.Cast<byte, float>(buffer);
        int count = Math.Min(samples.Length, _totalFrames - _position);
        for (int index = 0; index < count; index++, _position++)
        {
            double time = _position / (double)_sampleRate;
            samples[index] = RenderFrame(time);
        }

        return count * sizeof(float);
    }

    private static float RenderFrame(double time)
    {
        double sum = 0;
        for (int noteIndex = 0; noteIndex < Notes.Length; noteIndex++)
        {
            var (start, duration, frequency, weight) = Notes[noteIndex];
            double localTime = time - start;
            if (localTime < 0 || localTime >= duration)
            {
                continue;
            }

            double attack = Math.Min(localTime / AttackSeconds, 1);
            double release = Math.Min((duration - localTime) / ReleaseSeconds, 1);
            double fade = 0.5 - (0.5 * Math.Cos(Math.PI * Math.Min(attack, release)));
            double progress = localTime / duration;
            double decay = Math.Exp(-3.0 * progress);
            double harmonicDecay = Math.Exp(-6.0 * progress);
            double phase = Math.Tau * frequency * localTime;
            double tone = (0.84 * Math.Sin(phase))
                + (0.13 * Math.Sin(2 * phase) * harmonicDecay)
                + (0.03 * Math.Sin(3 * phase) * harmonicDecay * harmonicDecay);
            sum += tone * weight * fade * decay;
        }

        return (float)(sum * Amplitude);
    }
}

internal static class RoutineSoundPlayer
{
    internal static Task PlayAsync(Func<bool> canPlay, CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            if (!canPlay()) return;
            ComThreadingHelper.ThrowIfComInitializationFailed(nameof(PlayAsync));
            MMDeviceEnumerator? enumerator = null;
            MMDevice? device = null;
            WasapiPlayer? player = null;
            EventHandler<StoppedEventArgs>? onStopped = null;
            try
            {
                enumerator = new MMDeviceEnumerator();
                device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console);
                if (device.State != DeviceState.Active || device.DataFlow != DataFlow.Render) return;

                if (!IsEndpointAudible(device) || !canPlay()) return;

                int sampleRate = RoutineSoundWaveProvider.DefaultSampleRate;
                using (AudioClient audioClient = device.CreateAudioClient())
                {
                    if (audioClient.MixFormat.SampleRate > 0)
                    {
                        sampleRate = audioClient.MixFormat.SampleRate;
                    }
                }

                player = new WasapiPlayerBuilder().WithDevice(device).WithSharedMode()
                    .WithEventSync().WithLatency(50).WithCategory(AudioStreamCategory.Media).Build();
                var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                onStopped = (_, args) =>
                {
                    if (args.Exception is { } error) completion.TrySetException(error);
                    else completion.TrySetResult();
                };
                player.PlaybackStopped += onStopped;
                player.Init(new RoutineSoundWaveProvider(sampleRate));
                cancellationToken.ThrowIfCancellationRequested();
                if (!canPlay() || !IsEndpointAudible(device)) return;
                player.Play();
                await completion.Task.WaitAsync(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                try
                {
                    if (player != null)
                    {
                        if (onStopped != null) player.PlaybackStopped -= onStopped;
                        await player.DisposeAsync().ConfigureAwait(false);
                    }
                }
                finally
                {
                    ComThreadingHelper.EnsureComInitialized();
                    try { device?.Dispose(); }
                    finally { enumerator?.Dispose(); }
                }
            }
        }, cancellationToken);

    private static bool IsEndpointAudible(MMDevice device)
    {
        if (!AudioDeviceHelper.TryGetEndpointVolume(Logger.Instance, device, out AudioEndpointVolume? endpointVolume, "routine-sound"))
        {
            return true;
        }

        // MMDevice caches AudioEndpointVolume and disposes it when device.Dispose() runs in PlayAsync's finally block.
        return !endpointVolume.Mute && endpointVolume.MasterVolumeLevelScalar > 0;
    }
}
