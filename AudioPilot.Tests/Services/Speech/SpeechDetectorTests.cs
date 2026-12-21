using AudioPilot.Services.Speech;

namespace AudioPilot.Tests.Services.Speech;

public sealed class SpeechDetectorTests
{
    [Fact]
    public void PreviewReadsPeakAndDetectionTogetherAndClearsStaleDeviceData()
    {
        var gate = new SpeechGate(new(), null) { Meter = new() };
        float peak = SpeechMicrophoneMeter.Peak([.0001f, -.005f, .001f]);
        gate.Observe(0, 0, peak, "Headset");
        gate.Observe(0, 32, .001f, "Headset");
        var (state, input) = gate.ReadPreview(32);
        Assert.False(state);
        Assert.Equal(new MicrophoneReading("Headset", -46, false), input);
        gate.Observe(0, 64, .001f, "Headset");
        Assert.Equal(-60, gate.ReadPreview(64).Input?.Decibels);
        gate.Observe(0, 96, .5f, "Headset");
        Assert.Null(gate.ReadPreview(397).Input);
        gate.Observe(0, 398, 0, "Webcam");
        Assert.Equal(new MicrophoneReading("Webcam", null, false), gate.ReadPreview(398).Input);
        gate.Reset();
        Assert.Null(gate.ReadPreview(399).Input);

        var routine = new SpeechGate(new(), null);
        routine.Observe(0, 0);
        Assert.Null(routine.ReadPreview(0).Input);
    }

    [Fact]
    public void QuietHintRequiresSustainedLowInputAndClearsOnLouderSoundOrDetection()
    {
        var gate = new SpeechGate(new(), null) { Meter = new() };
        long now = 0;
        void Send(int frames, float peak, float score = 0)
        {
            for (int i = 0; i < frames; i++) gate.Observe(score, now += 32, peak, "Mic");
        }
        Send(63, 0);
        Assert.False(gate.ReadPreview(now).Input?.Quiet);
        Send(1, .005f);
        Send(62, 0);
        Assert.False(gate.ReadPreview(now).Input?.Quiet);
        Send(62, .002f);
        Assert.False(gate.ReadPreview(now).Input?.Quiet);
        Send(1, .002f);
        Assert.True(gate.ReadPreview(now).Input?.Quiet);
        Send(1, .01f);
        Assert.False(gate.ReadPreview(now).Input?.Quiet);
        Send(63, .002f);
        Assert.True(gate.ReadPreview(now).Input?.Quiet);
        Send(3, .002f, .9f);
        Assert.True(gate.ReadPreview(now).State);
        Assert.False(gate.ReadPreview(now).Input?.Quiet);
        Send(1, .002f, float.NaN);
        Assert.Null(gate.ReadPreview(now).Input);
    }

    [Fact]
    public void ManagedScoresTrackThePinnedOnnxModelAcrossFramesAndResets()
    {
        // Microsoft ONNX Runtime 1.32 CPU, silero_vad_16k_op15 (6.3), with this
        // synthetic harmonic signal, zero initial state and 64 samples of context.
        ReadOnlySpan<float> reference =
        [
            0.60407269f, 0.39528489f, 0.39674935f, 0.36644888f, 0.68468821f,
            0.76331645f, 0.49578166f, 0.53177369f, 0.42840785f, 0.71287507f,
        ];
        Assert.True(SpeechDetector.IsAvailable);
        using var detector = SpeechDetector.TryCreate();
        Assert.NotNull(detector);
        using var other = SpeechDetector.TryCreate();
        Assert.NotNull(other);
        var silence = new float[512];
        var frame = new float[512];
        for (int pass = 0; pass < 2; pass++)
        {
            double phase = 0;
            for (int f = 0; f < reference.Length; f++)
            {
                for (int i = 0; i < frame.Length; i++)
                {
                    int n = f * frame.Length + i;
                    phase += Math.Tau * (70 + 12 * Math.Sin(n * .002)) / 16000;
                    frame[i] = (float)((.10 * Math.Sin(phase) + .25 * Math.Sin(6 * phase) +
                        .10 * Math.Sin(14 * phase) + .1 * Math.Sin(17 * phase)) * (.6 + .4 * Math.Sin(.0025 * n)));
                }
                Assert.InRange(other.Process(silence), 0f, .05f);
                Assert.InRange(Math.Abs(detector.Process(frame) - reference[f]), 0f, .0002f);
            }
            detector.Reset();
        }
    }

    [Fact]
    public void DigitalSilencePreservesContextAndContinuesAdvancingRecurrentState()
    {
        // Reference from the uncached encoder. A pulse in the final sample also affects the next window.
        ReadOnlySpan<float> expected =
        [
            .01408701f, .00270724f, .00595283f, .00507619f, .00589748f, .00677427f,
            .00714432f, .00619906f, .00563342f, .01766764f, .00552260f, .00984785f,
        ];
        using var detector = SpeechDetector.TryCreate();
        Assert.NotNull(detector);
        var frame = new float[SpeechDetector.FrameSamples];
        for (int i = 0; i < expected.Length; i++)
        {
            frame[^1] = i is 0 or 9 ? .5f : 0f;
            Assert.InRange(Math.Abs(detector.Process(frame) - expected[i]), 0f, .0002f);
        }
        detector.Reset();
        Assert.InRange(detector.Process(frame), .0108f, .0109f);
    }

    [Fact]
    public void InvalidPcmCannotPoisonRecurrentState()
    {
        using var detector = SpeechDetector.TryCreate();
        Assert.NotNull(detector);
        var frame = new float[512];
        frame[0] = float.NaN;
        frame[96] = float.PositiveInfinity;
        frame[^1] = float.NegativeInfinity;
        Assert.InRange(detector.Process(frame), .0108f, .0109f);
        Assert.Throws<ArgumentException>(() => detector.Process(frame.AsSpan(1)));
        Assert.Throws<ArgumentException>(() => detector.Process(new float[513]));
        detector.Dispose();
        Assert.Throws<ObjectDisposedException>(() => detector.Process(frame));
    }
}
