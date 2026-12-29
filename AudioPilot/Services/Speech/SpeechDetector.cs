using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace AudioPilot.Services.Speech;

/// <summary>
/// Streaming Silero VAD v6.3, 16 kHz opset 15. This implements only the pinned graph below.
/// The model is data, never interpreted as code. Each source owns a single-threaded instance.
/// </summary>
internal sealed class SpeechDetector : IDisposable
{
    public const int FrameSamples = 512;
    public const int SampleRate = 16000;
    private const int Context = 64;
    private const int Hidden = 128;
    private const string ResourceName = "AudioPilot.SileroV6.3";
    private const int ModelLength = 1250932;
    private const string ModelSha256 = "59892301A48E373121FF29EF512598B4E5FF7EBBA1A461E05D490FB3C21B354B";
    private static readonly bool Included = typeof(SpeechDetector).Assembly.GetManifestResourceInfo(ResourceName) != null;
    private static readonly Lazy<byte[]?> Model = new(LoadModel);

    // Shared immutable weights. The per-stream scratch, input context and recurrent state
    // live in reusable buffers, all cleared on discontinuity or disposal.
    private readonly byte[] _weights;
    private readonly float[] _input = new float[Context + FrameSamples + Context];
    private readonly float[] _features = new float[4 * 129];
    private readonly float[] _encoded = new float[4 * Hidden];
    private readonly float[] _patch = new float[3 * 129];
    private readonly float[] _hidden = new float[Hidden];
    private readonly float[] _cell = new float[Hidden];
    private bool _silentEncoding;
    private bool _disposed;

    private SpeechDetector(byte[] weights) => _weights = weights;

    // Opening the editor must not page in model data. Validate integrity on first use.
    public static bool IsAvailable => Included && (!Model.IsValueCreated || Model.Value != null);

    public static SpeechDetector? TryCreate() => Model.Value is { } weights ? new(weights) : null;

    private static byte[]? LoadModel()
    {
        using var stream = typeof(SpeechDetector).Assembly.GetManifestResourceStream(ResourceName);
        if (stream?.Length != ModelLength || !BitConverter.IsLittleEndian) return null;
        var bytes = new byte[ModelLength];
        stream.ReadExactly(bytes);
        return SHA256.HashData(bytes).AsSpan().SequenceEqual(Convert.FromHexString(ModelSha256)) ? bytes : null;
    }

    public void Reset()
    {
        _silentEncoding = false;
        Array.Clear(_input);
        Array.Clear(_features);
        Array.Clear(_encoded);
        Array.Clear(_patch);
        Array.Clear(_hidden);
        Array.Clear(_cell);
    }

    public void Dispose()
    {
        Reset();
        _disposed = true;
    }

    // Byte offsets into the SHA-256 verified raw_data fields of the ONNX initializers.
    private ReadOnlySpan<float> Weights(int offset, int count) =>
        MemoryMarshal.Cast<byte, float>(_weights.AsSpan(offset, sizeof(float) * count));

    /// <summary>Consumes exactly 32 ms of mono floating-point PCM and returns a speech score in [0, 1].</summary>
    public float Process(ReadOnlySpan<float> samples)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (samples.Length != FrameSamples) throw new ArgumentException("Expected 512 mono samples.", nameof(samples));
        _input.AsSpan(FrameSamples, Context).CopyTo(_input);
        for (int i = 0; i < samples.Length; i++)
        {
            float sample = samples[i];
            _input[Context + i] = float.IsFinite(sample) ? Math.Clamp(sample, -1f, 1f) : 0f;
        }
        // Reuse only the stateless input projection for consecutive all-zero windows.
        // Include the previous 64 samples so the end of speech is never skipped.
        bool silent = !MemoryMarshal.AsBytes(_input.AsSpan(0, Context + FrameSamples)).ContainsAnyExcept((byte)0);
        if (!silent || !_silentEncoding)
        {
            Encode();
            if (silent) ProjectSilence();
        }
        _silentEncoding = silent;
        return Decode();
    }

    private void Encode()
    {
        // Reflect-pad the right edge, excluding the last input sample.
        for (int i = 0; i < Context; i++)
            _input[FrameSamples + Context + i] = _input[FrameSamples + Context - 2 - i];

        Spectrogram();
        // Four encoder convolutions, each with a three-tap kernel and one zero on either side.
        Convolve(_features, _encoded, 4, 129, 128, 1, 275840, 474030);
        Convolve(_encoded, _features, 4, 128, 64, 2, 474596, 572945);
        Convolve(_features, _encoded, 2, 64, 64, 2, 573254, 622451);
        Convolve(_encoded, _features, 1, 64, 128, 1, 622761, 721111);
    }

    private void Spectrogram()
    {
        // The STFT basis already includes the window. Four 256-sample windows, hop 128.
        var basis = Weights(11593, 258 * 256);
        for (int frame = 0; frame < 4; frame++)
        {
            var window = _input.AsSpan(frame * 128, 256);
            for (int bin = 0; bin < 129; bin++)
            {
                float real = Dot(window, basis.Slice(bin * 256, 256));
                float imaginary = Dot(window, basis.Slice((129 + bin) * 256, 256));
                _features[frame * 129 + bin] = MathF.Sqrt(real * real + imaginary * imaginary);
            }
        }
    }

    private void Convolve(ReadOnlySpan<float> input, Span<float> output, int frames, int channels,
        int filters, int stride, int weightOffset, int biasOffset)
    {
        var patch = _patch.AsSpan(0, 3 * channels);
        var weights = Weights(weightOffset, filters * patch.Length);
        var bias = Weights(biasOffset, filters);
        int destination = 0;
        for (int frame = 0; frame < frames; frame += stride)
        {
            // Materialize the ONNX [channel, tap] patch once for all filters.
            for (int channel = 0; channel < channels; channel++)
            {
                int p = frame * channels + channel;
                patch[3 * channel] = frame > 0 ? input[p - channels] : 0;
                patch[3 * channel + 1] = input[p];
                patch[3 * channel + 2] = frame + 1 < frames ? input[p + channels] : 0;
            }
            for (int filter = 0; filter < filters; filter++)
                output[destination++] = MathF.Max(0, bias[filter] + Dot(patch, weights.Slice(filter * patch.Length, patch.Length)));
        }
    }

    // On the first fully silent window, cache the input half of all LSTM gates.
    // The next non-silent window overwrites this scratch buffer in Encode.
    private void ProjectSilence()
    {
        var weights = Weights(721668, 4 * Hidden * Hidden);
        var bias = Weights(1246039, 4 * Hidden);
        var input = _features.AsSpan(0, Hidden);
        for (int i = 0; i < _encoded.Length; i++)
            _encoded[i] = Dot(input, weights.Slice(i * Hidden, Hidden)) + bias[i];
        _encoded.AsSpan().CopyTo(_features);
    }

    private float Decode()
    {
        var stateWeights = Weights(983857, 4 * Hidden * Hidden);
        var stateBias = Weights(1248125, 4 * Hidden);
        // Always advance the recurrent state, even for consecutive silent frames.
        if (_silentEncoding)
        {
            for (int i = 0; i < 4 * Hidden; i++)
                _encoded[i] = _features[i] + (Dot(_hidden, stateWeights.Slice(i * Hidden, Hidden)) + stateBias[i]);
        }
        else
        {
            var inputWeights = Weights(721668, 4 * Hidden * Hidden);
            var inputBias = Weights(1246039, 4 * Hidden);
            var input = _features.AsSpan(0, Hidden);
            for (int i = 0; i < 4 * Hidden; i++)
                _encoded[i] = (Dot(input, inputWeights.Slice(i * Hidden, Hidden)) + inputBias[i]) +
                    (Dot(_hidden, stateWeights.Slice(i * Hidden, Hidden)) + stateBias[i]);
        }
        for (int i = 0; i < Hidden; i++)
        {
            _cell[i] = Sigmoid(_encoded[Hidden + i]) * _cell[i] +
                Sigmoid(_encoded[i]) * MathF.Tanh(_encoded[2 * Hidden + i]);
            _hidden[i] = Sigmoid(_encoded[3 * Hidden + i]) * MathF.Tanh(_cell[i]);
            // This gate has been consumed. Preserve the silence projection in _features.
            _encoded[i] = MathF.Max(0, _hidden[i]);
        }
        return Sigmoid(Dot(_encoded.AsSpan(0, Hidden), Weights(1250220, Hidden)) + Weights(1250770, 1)[0]);
    }

    private static float Sigmoid(float value) => 1f / (1f + MathF.Exp(-value));

    private static float Dot(ReadOnlySpan<float> input, ReadOnlySpan<float> weights)
    {
        var a = MemoryMarshal.Cast<float, Vector<float>>(input);
        var b = MemoryMarshal.Cast<float, Vector<float>>(weights);
        var sum = Vector<float>.Zero;
        for (int i = 0; i < a.Length; i++) sum += a[i] * b[i];
        float result = Vector.Sum(sum);
        for (int i = a.Length * Vector<float>.Count; i < input.Length; i++) result += input[i] * weights[i];
        return result;
    }
}
