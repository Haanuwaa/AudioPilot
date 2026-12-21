using AudioPilot.Services.Speech;
using BenchmarkDotNet.Attributes;

namespace AudioPilot.Benchmarks;

/// <summary>One 32 ms mono frame per invocation. No hardware, capture, or model loading during measurement.</summary>
[MemoryDiagnoser]
public class SpeechDetectorBenchmarks
{
    private readonly float[] _samples = new float[SpeechDetector.FrameSamples];
    private readonly float[] _silence = new float[SpeechDetector.FrameSamples];
    private readonly short[] _pcm = new short[SpeechDetector.FrameSamples];
    private readonly SpeechFrames _queue = new();
    private readonly SpeechGate _gate = new(new(), null);
    private long _clock;
    private SpeechDetector _detector = null!;

    [GlobalSetup]
    public void SetUp()
    {
        _detector = SpeechDetector.TryCreate() ?? throw new InvalidOperationException("Speech model unavailable.");
        for (int i = 0; i < _pcm.Length; i++)
            _pcm[i] = (short)(0.12f * MathF.Sin(MathF.Tau * 7 * i / _pcm.Length) * 32768);

        // Give inference alone the exact samples produced by the queued PCM path.
        var source = new SpeechFrames();
        source.Push(_pcm, false, false, 0);
        if (!source.Take(_samples, 32, out bool gap) || gap) throw new InvalidOperationException("Invalid speech benchmark frame.");
    }

    [Benchmark]
    public float AnalyzeFrame() => _detector.Process(_samples);

    [Benchmark]
    public float AnalyzeDigitalSilence() => _detector.Process(_silence);

    // Approximate shared-mode 10 ms packet boundaries. Keep wall-clock scheduling,
    // process discovery and real WASAPI capture out of the deterministic DSP suite.
    [Benchmark]
    public bool? QueueDetectAndGate()
    {
        for (int offset = 0; offset < _pcm.Length; offset += 160)
            _queue.Push(_pcm.AsSpan(offset, Math.Min(160, _pcm.Length - offset)), false, false, _clock + offset / 16);
        _clock += 32;
        if (!_queue.Take(_samples, _clock, out bool gap) || gap) throw new InvalidOperationException();
        _gate.Observe(_detector.Process(_samples), _clock);
        _samples.AsSpan().Clear();
        return _gate.Read(_clock);
    }

    [GlobalCleanup]
    public void TearDown() => _detector.Dispose();
}
