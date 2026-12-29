using System.Buffers.Binary;
using System.Diagnostics;
using AudioPilot.Services.Audio.Metering;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace AudioPilot.Services.Audio.Testing;

internal sealed class AudioInputLevelMeter
{
    private const double AttackSeconds = 0.008;
    private const double ReleaseSeconds = 0.10;
    private const double StaleGraceSeconds = 0.15;
    private const double FloorSnapThresholdDb = 0.05;
    private readonly Func<long> _getTimestamp;
    private readonly long _timestampFrequency;
    private readonly AudioPeakEnvelope _peakEnvelope;
    private readonly Lock _lock = new();
    private AudioInputLevelSnapshot _snapshot = AudioInputLevelSnapshot.Silence;
    private double _smoothedLevelDb = AudioMeterPresentation.FloorDb;
    private long _levelTimestamp;
    private long _revision;

    public AudioInputLevelMeter()
        : this(Stopwatch.GetTimestamp, Stopwatch.Frequency)
    {
    }

    internal AudioInputLevelMeter(Func<long> getTimestamp, long timestampFrequency)
    {
        _getTimestamp = getTimestamp ?? throw new ArgumentNullException(nameof(getTimestamp));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timestampFrequency);
        _timestampFrequency = timestampFrequency;
        _peakEnvelope = new(timestampFrequency);
    }

    public void Process(ReadOnlySpan<byte> buffer, WaveFormat format, AudioClientBufferFlags flags)
    {
        (double rms, double peak) = flags.HasFlag(AudioClientBufferFlags.Silent)
            ? (0, 0)
            : CalculateLinearLevels(buffer, format);

        double levelDb = AudioMeterPresentation.ToDb(rms);
        double peakDb = AudioMeterPresentation.ToDb(peak);
        long now = _getTimestamp();

        lock (_lock)
        {
            if (_revision == 0)
            {
                _smoothedLevelDb = levelDb;
            }
            else
            {
                double elapsedSeconds = Math.Max(0, now - _levelTimestamp) / (double)_timestampFrequency;
                double timeConstant = levelDb >= _smoothedLevelDb ? AttackSeconds : ReleaseSeconds;
                double blend = elapsedSeconds <= 0 ? 1 : 1 - Math.Exp(-Math.Min(elapsedSeconds, 1) / timeConstant);
                _smoothedLevelDb += (levelDb - _smoothedLevelDb) * blend;
                if (levelDb <= AudioMeterPresentation.FloorDb
                    && _smoothedLevelDb - AudioMeterPresentation.FloorDb < FloorSnapThresholdDb)
                {
                    _smoothedLevelDb = AudioMeterPresentation.FloorDb;
                }
            }
            _levelTimestamp = now;

            _snapshot = new AudioInputLevelSnapshot(
                AudioMeterPresentation.DbToPercent(_smoothedLevelDb),
                AudioMeterPresentation.DbToPercent(_peakEnvelope.Update(peakDb, now)),
                _smoothedLevelDb,
                ++_revision);
        }
    }

    public AudioInputLevelSnapshot Read()
    {
        long now = _getTimestamp();
        lock (_lock)
        {
            if (_revision == 0)
            {
                return _snapshot;
            }

            double staleSeconds = Math.Max(0, now - _levelTimestamp) / (double)_timestampFrequency;
            if (staleSeconds <= StaleGraceSeconds)
            {
                return _snapshot;
            }

            double decaySeconds = staleSeconds - StaleGraceSeconds;
            double blend = 1 - Math.Exp(-Math.Min(decaySeconds, 5) / ReleaseSeconds);
            double decayedLevelDb = _smoothedLevelDb + (AudioMeterPresentation.FloorDb - _smoothedLevelDb) * blend;
            if (decayedLevelDb - AudioMeterPresentation.FloorDb < FloorSnapThresholdDb)
            {
                decayedLevelDb = AudioMeterPresentation.FloorDb;
            }

            return new AudioInputLevelSnapshot(
                AudioMeterPresentation.DbToPercent(decayedLevelDb),
                AudioMeterPresentation.DbToPercent(_peakEnvelope.Peek(now)),
                decayedLevelDb,
                _revision);
        }
    }

    internal static (double Rms, double Peak) CalculateLinearLevels(ReadOnlySpan<byte> buffer, WaveFormat format)
    {
        ArgumentNullException.ThrowIfNull(format);
        if (buffer.IsEmpty) return (0, 0);

        bool ieeeFloat = format.Encoding == WaveFormatEncoding.IeeeFloat ||
            format is WaveFormatExtensible { SubFormat: var floatSubtype } && floatSubtype == AudioMediaSubtypes.MEDIASUBTYPE_IEEE_FLOAT;
        bool pcm = format.Encoding == WaveFormatEncoding.Pcm ||
            format is WaveFormatExtensible { SubFormat: var pcmSubtype } && pcmSubtype == AudioMediaSubtypes.MEDIASUBTYPE_PCM;
        int bits = format.BitsPerSample;
        if (!(ieeeFloat && bits == 32) && !(pcm && bits is 16 or 24 or 32))
            throw new AudioEndpointTestException(AudioEndpointTestFailureKind.UnsupportedFormat,
                $"The microphone format ({bits}-bit {format.Encoding}) is not supported for metering.");

        int channels = Math.Max(1, format.Channels);
        int bytesPerSample = bits / 8;
        int sampleCount = buffer.Length / bytesPerSample;
        if (sampleCount == 0)
        {
            return (0, 0);
        }

        if (channels == 1)
        {
            double sumSquares = 0;
            double peak = 0;
            int validSamples = 0;

            for (int offset = 0; offset + bytesPerSample <= buffer.Length; offset += bytesPerSample)
            {
                double sample = ReadNormalizedSample(buffer.Slice(offset, bytesPerSample), bits, ieeeFloat);
                if (!double.IsFinite(sample))
                {
                    continue;
                }

                sample = Math.Clamp(sample, -1, 1);
                peak = Math.Max(peak, Math.Abs(sample));
                sumSquares += sample * sample;
                validSamples++;
            }

            return validSamples == 0
                ? (0, 0)
                : (Math.Sqrt(sumSquares / validSamples), peak);
        }

        Span<double> channelSumSquares = channels <= 16 ? stackalloc double[channels] : new double[channels];
        Span<int> channelValidSamples = channels <= 16 ? stackalloc int[channels] : new int[channels];
        channelSumSquares.Clear();
        channelValidSamples.Clear();
        double maxPeak = 0;
        int channelIndex = 0;

        for (int offset = 0; offset + bytesPerSample <= buffer.Length; offset += bytesPerSample)
        {
            double sample = ReadNormalizedSample(buffer.Slice(offset, bytesPerSample), bits, ieeeFloat);
            if (double.IsFinite(sample))
            {
                sample = Math.Clamp(sample, -1, 1);
                maxPeak = Math.Max(maxPeak, Math.Abs(sample));
                channelSumSquares[channelIndex] += sample * sample;
                channelValidSamples[channelIndex]++;
            }

            if (++channelIndex == channels)
            {
                channelIndex = 0;
            }
        }

        double maxRms = 0;
        for (int i = 0; i < channels; i++)
        {
            if (channelValidSamples[i] > 0)
            {
                maxRms = Math.Max(maxRms, Math.Sqrt(channelSumSquares[i] / channelValidSamples[i]));
            }
        }

        return (maxRms, maxPeak);
    }

    private static double ReadNormalizedSample(ReadOnlySpan<byte> sample, int bits, bool ieeeFloat)
    {
        if (ieeeFloat)
        {
            return BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(sample));
        }

        return bits switch
        {
            16 => BinaryPrimitives.ReadInt16LittleEndian(sample) / 32768.0,
            24 => ReadInt24(sample) / 8388608.0,
            32 => BinaryPrimitives.ReadInt32LittleEndian(sample) / 2147483648.0,
            _ => throw new ArgumentOutOfRangeException(nameof(bits)),
        };
    }

    private static int ReadInt24(ReadOnlySpan<byte> sample)
    {
        int value = sample[0] | (sample[1] << 8) | (sample[2] << 16);
        return (value & 0x00800000) != 0 ? value | unchecked((int)0xFF000000) : value;
    }

}
