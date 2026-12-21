using NAudio.Wave;

namespace AudioPilot.Services.Audio.Testing;

internal sealed class AudioTestChimeWaveProvider : IWaveProvider
{
    internal const int SampleRate = 48_000;
    internal const double DurationSeconds = 1.7;
    internal const float DefaultPlaybackGain = 0.45f;
    private const double AttackSeconds = 0.008;
    private const double ReleaseSeconds = 0.045;
    private const float Amplitude = 0.34f;
    private const double CenterGain = 0.7071067811865476; // 1 / sqrt(2) constant-power pan balance

    private readonly record struct ChimeNote(
        double Start,
        double Duration,
        double Frequency,
        double LeftGain,
        double RightGain,
        double MonoGain);

    // 60 ms leading silence lets Bluetooth/HDMI/USB DACs wake before Left plays;
    // Left (G4) and Right (B4) stay strictly separated, then D5 blooms into G5 at Center,
    // followed by a 50 ms silent tail so playback buffers flush cleanly.
    private static readonly ChimeNote[] Notes =
    [
        new(0.06, 0.36, 392.00, LeftGain: 1.0, RightGain: 0.0, MonoGain: 1.0),
        new(0.46, 0.36, 493.88, LeftGain: 0.0, RightGain: 1.0, MonoGain: 1.0),
        new(0.86, 0.56, 587.33, LeftGain: CenterGain * 0.80, RightGain: CenterGain * 0.80, MonoGain: 0.62),
        new(0.98, 0.67, 783.99, LeftGain: CenterGain * 0.96, RightGain: CenterGain * 0.96, MonoGain: 0.74),
    ];

    private readonly int _sampleRate;
    private readonly float _gain;
    private readonly int _channels;
    private readonly long _totalFrames;
    private long _positionFrames;

    public AudioTestChimeWaveProvider(bool stereo, int sampleRate = SampleRate, float gain = 1.0f)
    {
        _sampleRate = sampleRate > 0 ? sampleRate : SampleRate;
        _gain = float.IsFinite(gain) ? Math.Clamp(gain, 0f, 1f) : 0f;
        _channels = stereo ? 2 : 1;
        _totalFrames = (long)Math.Round(_sampleRate * DurationSeconds);
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(_sampleRate, _channels);
    }

    public WaveFormat WaveFormat { get; }

    public int Read(Span<byte> buffer)
    {
        int requestedFrames = buffer.Length / WaveFormat.BlockAlign;
        int availableFrames = (int)Math.Min(requestedFrames, _totalFrames - _positionFrames);
        Span<float> samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(
            buffer[..(availableFrames * WaveFormat.BlockAlign)]);

        int sampleOffset = 0;
        for (int frame = 0; frame < availableFrames; frame++)
        {
            long absoluteFrame = _positionFrames + frame;
            double time = absoluteFrame / (double)_sampleRate;
            GetFrame(time, out float left, out float right);

            samples[sampleOffset++] = left;
            if (_channels == 2)
            {
                samples[sampleOffset++] = right;
            }
        }

        _positionFrames += availableFrames;
        return availableFrames * WaveFormat.BlockAlign;
    }

    private void GetFrame(double time, out float left, out float right)
    {
        double leftSum = 0;
        double rightSum = 0;

        for (int noteIndex = 0; noteIndex < Notes.Length; noteIndex++)
        {
            ChimeNote note = Notes[noteIndex];
            double localTime = time - note.Start;
            if (localTime < 0 || localTime >= note.Duration)
            {
                continue;
            }

            double attack = Math.Min(localTime / AttackSeconds, 1);
            double release = Math.Min((note.Duration - localTime) / ReleaseSeconds, 1);
            double fade = 0.5 - (0.5 * Math.Cos(Math.PI * Math.Min(attack, release)));
            double progress = localTime / note.Duration;
            double decay = Math.Exp(-4.2 * progress);
            double harmonicDecay = Math.Exp(-6.5 * progress);
            double phase = 2 * Math.PI * note.Frequency * localTime;
            double tone = (0.82 * Math.Sin(phase))
                + (0.14 * Math.Sin(2 * phase) * harmonicDecay)
                + (0.04 * Math.Sin(3 * phase) * harmonicDecay * harmonicDecay);
            double sample = tone * Amplitude * _gain * fade * decay;

            if (_channels == 1)
            {
                leftSum += sample * note.MonoGain;
            }
            else
            {
                leftSum += sample * note.LeftGain;
                rightSum += sample * note.RightGain;
            }
        }

        left = (float)leftSum;
        right = (float)rightSum;
    }
}
