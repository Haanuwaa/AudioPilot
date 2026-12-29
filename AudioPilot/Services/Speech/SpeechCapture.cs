using System.Diagnostics;
using System.Runtime.InteropServices;
using AudioPilot.Models;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace AudioPilot.Services.Speech;

/// <summary>Timing counts contiguous 32 ms frames. Missing frames must never complete an attack.</summary>
internal sealed class SpeechGate(SpeechSettings settings, Action? wake)
{
    internal const float ReleaseMargin = .15f;
    private readonly float _threshold = Threshold(settings.Sensitivity);
    internal static float Threshold(SpeechSensitivity sensitivity) => sensitivity switch
    {
        SpeechSensitivity.Sensitive => .35f,
        SpeechSensitivity.Strict => .7f,
        _ => .5f,
    };
    private readonly Lock _lock = new();
    private int _elapsed;
    private bool _open;
    private long _rearm;
    private long? _last;
    internal SpeechMicrophoneMeter? Meter { get; init; }
    internal SpeechCalibration? Calibration { get; init; }

    internal (bool? State, MicrophoneReading? Input) ReadPreview(long now)
    {
        lock (_lock) return _last is { } last && now - last <= 300 ? (_open, Meter?.Take()) : default;
    }

    internal bool? Read(long now)
    {
        lock (_lock) return _last is { } last && now - last <= 300 ? _open : null;
    }

    internal void Reset()
    {
        bool changed;
        lock (_lock)
        {
            changed = _open;
            _open = false;
            _last = null;
            _elapsed = 0;
            Meter?.Reset();
            Calibration?.Interrupt();
        }
        if (changed) wake?.Invoke();
    }

    internal void Observe(float score, long now, float peak = 0, string? name = null)
    {
        if (!float.IsFinite(score)) { Reset(); return; }
        bool changed;
        lock (_lock)
        {
            bool before = _open;
            if (_last is { } last && now - last > 300)
            {
                _open = false;
                _elapsed = 0;
                Meter?.Reset();
                Calibration?.Interrupt();
            }
            _last = now;
            bool crossing = _open ? score < _threshold - ReleaseMargin : now >= _rearm && score >= _threshold;
            if (!crossing) _elapsed = 0;
            else if ((_elapsed += 32) >= (_open ? settings.QuietMilliseconds : settings.MinimumActiveMilliseconds))
            {
                _open = !_open;
                _elapsed = 0;
                if (!_open) _rearm = now + settings.CooldownMilliseconds;
            }
            Meter?.Observe(name, peak, _open);
            Calibration?.Observe(score);
            changed = _open != before;
        }
        if (changed) wake?.Invoke();
    }
}

/// <summary>Bounded PCM queue shared only by the WASAPI callback and one inference worker.</summary>
internal sealed class SpeechFrames
{
    private readonly short[] _samples = new short[SpeechDetector.FrameSamples * 6];
    private readonly Lock _lock = new();
    private int _count;
    private bool _discontinuity;
    private long? _last;
    private bool _closed;

    // One consumer drains all complete frames. Signal the transition to ready, or a
    // discontinuity even when there is no frame yet, so stale speech closes promptly.
    internal bool Push(ReadOnlySpan<short> samples, bool silent, bool gap, long now)
    {
        lock (_lock)
        {
            if (_closed) return false;
            if (gap || now - _last > 250 || samples.Length > _samples.Length - _count)
            {
                _count = 0;
                _discontinuity = true;
                Array.Clear(_samples);
            }
            if (samples.Length > _samples.Length) return true;
            _last = now;
            int previous = _count;
            var destination = _samples.AsSpan(_count, samples.Length);
            if (silent) destination.Clear();
            else samples.CopyTo(destination);
            _count += samples.Length;
            return _discontinuity || previous < SpeechDetector.FrameSamples && _count >= SpeechDetector.FrameSamples;
        }
    }

    internal bool Take(Span<float> frame, long now, out bool gap)
    {
        lock (_lock)
        {
            // Even a fully consumed queue can have live recurrent state in the detector.
            // Report the gap once without waiting for the next audio packet.
            if (now - _last > 250) Clear();
            gap = _discontinuity;
            _discontinuity = false;
            if (_count < frame.Length) return false;
            for (int i = 0; i < frame.Length; i++) frame[i] = _samples[i] / 32768f;
            _count -= frame.Length;
            _samples.AsSpan(frame.Length, _count).CopyTo(_samples);
            _samples.AsSpan(_count, frame.Length).Clear();
            return true;
        }
    }

    internal void Clear(bool close = false)
    {
        lock (_lock)
        {
            _count = 0;
            _last = null;
            _closed |= close;
            _discontinuity = true;
            Array.Clear(_samples);
        }
    }
}

/// <summary>One worker per source. No UI callbacks, inference or blocking I/O on the capture thread.</summary>
internal sealed class SpeechCapture(SpeechInput input)
{
    internal SpeechInput Input => input;
    private readonly SpeechFrames _frames = new();
    private readonly AutoResetEvent _ready = new(false);
    private volatile SpeechGate[] _gates = [];
    private volatile bool _stop;
    private volatile bool _ended;
    private volatile bool _capturing;
    internal bool Capturing => _capturing;

    // Subscription changes are serialized by SpeechAnalysis. Consumers read immutable snapshots.
    internal void Add(SpeechGate gate) => _gates = [.. _gates, gate];
    internal bool RemoveLast(SpeechGate gate)
    {
        _gates = [.. _gates.Where(x => x != gate)];
        return _gates.Length == 0;
    }
    internal void Start() => Task.Factory.StartNew(Run, CancellationToken.None,
        TaskCreationOptions.LongRunning, TaskScheduler.Default);

    internal void Stop()
    {
        _stop = true;
        _frames.Clear(close: true);
        Wake();
    }

    private void Run()
    {
        try
        {
            while (!_stop)
            {
                try { Capture(); }
                // Device loss, privacy denials and process exit are local unavailability.
                // Native exception messages may contain device names. Never log them.
                catch (Exception) { }
                _frames.Clear();
                foreach (var gate in _gates) gate.Reset();
                // A packet or RecordingStopped can signal while the worker is draining.
                // Discard that retired recorder's signal before checking for shutdown,
                // otherwise a failing device can skip the retry delay on every attempt.
                _ready.Reset();
                if (!_stop) _ready.WaitOne(2000);
            }
        }
        finally { _ready.Dispose(); }
    }

    private void Capture()
    {
        if (_stop || !SpeechDetector.IsAvailable) return;
        bool microphone = input.Pid == 0;
        using var process = microphone ? null : Process.GetProcessById(input.Pid);
        if (process != null && (process.HasExited || SpeechInput.Resolve(input.App, input.Pid) != input.Started)) return;
        using var enumerator = microphone ? new MMDeviceEnumerator() : null;
        using var device = enumerator == null ? null : input.MicrophoneId.Length == 0
            ? enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console)
            : enumerator.GetDevice(input.MicrophoneId);
        if (microphone && (device == null || device.DataFlow != DataFlow.Capture ||
            device.State != NAudio.CoreAudioApi.DeviceState.Active || device.AudioEndpointVolume.Mute)) return;
        if (_stop) return;
        using var detector = SpeechDetector.TryCreate();
        if (detector == null || _stop) return;
        string? defaultId = microphone && input.MicrophoneId.Length == 0 ? device!.ID : null;
        string? microphoneName = null;

        // Request conversion in the shared audio engine. Never open a system loopback as fallback.
        var builder = new WasapiRecorderBuilder().WithSharedMode().WithEventSync()
            .WithBufferLength(32).WithFormat(new WaveFormat(16000, 16, 1));
        using var recorder = device != null ? builder.WithDevice(device).Build()
            : builder.WithProcessLoopback((uint)input.Pid, ProcessLoopbackMode.IncludeTargetProcessTree)
                .BuildAsync().GetAwaiter().GetResult();
        if (_stop || process?.HasExited == true || recorder.WaveFormat is not { SampleRate: 16000, Channels: 1, BitsPerSample: 16 }) return;

        _ended = false;
        recorder.DataAvailable += OnData;
        recorder.RecordingStopped += OnStopped;
        Span<float> frame = stackalloc float[SpeechDetector.FrameSamples];
        try
        {
            recorder.StartRecording();
            _capturing = true;
            SpeechAnalysis.CaptureChanged();
            long check = 0;
            while (!_stop && !_ended)
            {
                long now = Environment.TickCount64;
                if (now >= check)
                {
                    check = now + 200;
                    if (process?.HasExited == true || device?.AudioEndpointVolume.Mute == true) break;
                    if (defaultId != null)
                    {
                        using var current = enumerator!.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console);
                        if (current.ID != defaultId) break;
                    }
                    if (_stop || _ended) break;
                    now = Environment.TickCount64;
                }
                bool received = _frames.Take(frame, now, out bool gap);
                if (gap)
                {
                    detector.Reset();
                    foreach (var gate in _gates) gate.Reset();
                }
                if (!received)
                {
                    // Keep the stall watchdog and mute/default-device checks independent
                    // of packet size. Check again between frames even under sustained load.
                    _ready.WaitOne((int)Math.Clamp(check - now, 1, 100));
                    continue;
                }
                float score = detector.Process(frame);
                float? peak = null;
                foreach (var gate in _gates)
                {
                    if (_stop) break;
                    if (gate.Meter != null && device != null && peak == null)
                    {
                        if (microphoneName == null)
                        {
                            // A label lookup failure must not interrupt other consumers.
                            try { microphoneName = device.FriendlyName ?? ""; }
                            catch (Exception) { microphoneName = ""; }
                        }
                        peak = SpeechMicrophoneMeter.Peak(frame);
                    }
                    gate.Observe(score, now, peak.GetValueOrDefault(), microphoneName);
                }
                if (peak == null) microphoneName = null;
                frame.Clear();
            }
        }
        finally
        {
            _capturing = false;
            recorder.DataAvailable -= OnData;
            recorder.RecordingStopped -= OnStopped;
            frame.Clear();
            SpeechAnalysis.CaptureChanged();
        }
    }

    private void OnData(ReadOnlySpan<byte> buffer, AudioClientBufferFlags flags, long devicePosition, long qpcPosition)
    {
        if (_stop) return;
        if (_frames.Push(MemoryMarshal.Cast<byte, short>(buffer), (flags & AudioClientBufferFlags.Silent) != 0,
            (flags & AudioClientBufferFlags.DataDiscontinuity) != 0, Environment.TickCount64)) Wake();
    }

    private void OnStopped(object? sender, StoppedEventArgs args)
    {
        _ended = true;
        Wake();
    }

    private void Wake()
    {
        // An in-flight WASAPI callback may complete after the worker has exited.
        try { _ready.Set(); }
        catch (ObjectDisposedException) when (_stop) { }
    }
}
