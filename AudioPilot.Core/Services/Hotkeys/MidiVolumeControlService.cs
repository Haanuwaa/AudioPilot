using System.Runtime.InteropServices;
using AudioPilot.Logging;
using AudioPilot.Models;

namespace AudioPilot.Services.Hotkeys;

/// <summary>Represents one coalesced continuous MIDI volume write.</summary>
public readonly record struct MidiVolumeWrite(
    MidiVolumeTargetKind TargetKind,
    string TargetAppName,
    bool IsRelative,
    float ValuePercent,
    float MinPercent,
    float MaxPercent);

/// <summary>Executes coalesced continuous volume writes for MIDI faders and rotary encoders.</summary>
public interface IMidiVolumeTargetApplier
{
    void ApplyAbsoluteVolume(MidiVolumeTargetKind targetKind, string targetAppName, float percent);
    void ApplyRelativeVolume(MidiVolumeTargetKind targetKind, string targetAppName, float deltaPercent, float minPercent, float maxPercent);

    void ApplyBatch(ReadOnlySpan<MidiVolumeWrite> writes, Action<MidiVolumeWrite, Exception>? onError = null)
    {
        for (int i = 0; i < writes.Length; i++)
        {
            MidiVolumeWrite write = writes[i];
            try
            {
                if (write.IsRelative)
                {
                    ApplyRelativeVolume(write.TargetKind, write.TargetAppName, write.ValuePercent, write.MinPercent, write.MaxPercent);
                }
                else
                {
                    ApplyAbsoluteVolume(write.TargetKind, write.TargetAppName, write.ValuePercent);
                }
            }
            catch (Exception ex) when (onError != null)
            {
                onError(write, ex);
            }
        }
    }
}

/// <summary>
/// Batches MIDI volume writes by audio target. Absolute controls keep the latest level,
/// while consecutive relative encoder movements accumulate their deltas until the next flush.
/// Soft takeover and feedback share a separate endpoint sampler so the input callback
/// never waits for a device read.
/// </summary>
public sealed class MidiVolumeControlService : IDisposable
{
    internal static readonly TimeSpan FlushInterval = TimeSpan.FromMilliseconds(25);
    internal static readonly TimeSpan AbsoluteDeadbandWindow = TimeSpan.FromMilliseconds(250);
    internal static readonly TimeSpan PostLearnSuppressionWindow = TimeSpan.FromMilliseconds(350);
    internal const float AbsoluteDeadbandPercent = 0.4f;

    private CancellationTokenSource? _feedbackStop;
    private MidiIndicator[] _indicators = [];
    internal Func<MidiIndicator, bool>? ReadIndicator { get; init; }
    internal Func<string, IMidiFeedbackPort> OpenFeedback { get; init; } = static name => new MidiOutputPort(name);
    private volatile bool _feedbackUnavailable;
    internal bool FeedbackUnavailable => _feedbackUnavailable;
    private sealed record Feedback(bool Pickup, string? Port, int? MuteNote, MidiPickup State);

    private readonly record struct CompiledMapping(
        MidiContinuousControl Control,
        TargetKey TargetKey,
        MidiVolumeTargetKind TargetKind,
        string TargetAppName,
        MidiVolumeControlMode Mode,
        float MinPercent,
        float MaxPercent,
        float RelativeStepPercent, Feedback? Feedback);

    private readonly record struct TargetKey(MidiVolumeTargetKind TargetKind, string NormalizedAppName);
    private readonly record struct LearnJitterSample(int FirstValue, int LastValue, int ConsecutiveSameCount);

    private readonly bool _ownsBackend;
    private readonly IMidiInputBackend _backend;
    private readonly IMidiVolumeTargetApplier _applier;
    private readonly Logger _logger;
    private readonly TimeProvider _timeProvider;
    private readonly Func<bool> _isSuspended;
    private readonly Func<bool>? _isInputDesktopActive;
    private readonly Lock _sync = new();
    private readonly Lock _backendActivationSync = new();
    private readonly Dictionary<TargetKey, MidiVolumeWrite> _pendingWrites = [];
    private float _balanceRemainder;
    private readonly Dictionary<TargetKey, (float Percent, long Timestamp)> _lastAppliedAbsolute = [];
    private readonly List<MidiVolumeWrite> _flushBatchBuffer = [];
    private readonly List<TargetKey> _flushTargetKeys = [];
    private readonly List<MidiVolumeWrite> _flushFailedWrites = [];
    private readonly Action<MidiVolumeWrite, Exception> _onBatchWriteError;

    private CompiledMapping[] _mappings = [];
    private int _mappingsGeneration;
    private ITimer? _flushTimer;
    private bool _flushScheduled;
    private bool _flushInFlight;
    private bool _desiredBackendActive;
    private bool _backendActive;
    private bool _reportedBackendActive;
    private bool _disposed;

    private Action<MidiContinuousControl>? _learnCallback;
    private Action? _learnUnsupportedCallback;
    private bool _learnContinuous;
    private bool _learnFilterJitter;
    private Dictionary<MidiContinuousControl, LearnJitterSample>? _learnJitterBaselines;
    private MidiContinuousControl? _postLearnSuppressedControl;
    private long _postLearnSuppressedStartTimestamp;

    public MidiVolumeControlService(
        IMidiInputBackend? backend,
        IMidiVolumeTargetApplier applier,
        Logger? logger = null,
        TimeProvider? timeProvider = null,
        Func<bool>? isSuspended = null,
        Func<bool>? isInputDesktopActive = null)
    {
        ArgumentNullException.ThrowIfNull(applier);
        _ownsBackend = backend == null;
        _backend = backend ?? new WinMmMidiInputBackend(logger);
        _applier = applier;
        _logger = logger ?? Logger.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _isSuspended = isSuspended ?? (static () => false);
        _isInputDesktopActive = isInputDesktopActive;
        _onBatchWriteError = OnBatchWriteError;

        _backend.ShortMessageReceived += OnShortMessageReceived;
    }

    public bool IsActive
    {
        get { lock (_sync) return !_disposed && _reportedBackendActive; }
    }

    public int ActiveMappingCount
    {
        get { lock (_sync) return _disposed ? 0 : _mappings.Length; }
    }

    /// <summary>Reads cached MIDI volume control status without waking a dormant backend.</summary>
    public (bool Active, int MappingCount, int? OpenPortCount, int BusyPortCount) CapturePassiveStatus()
    {
        bool active;
        int mappingCount;
        lock (_sync)
        {
            if (_disposed)
            {
                return (false, 0, null, 0);
            }

            active = _reportedBackendActive;
            mappingCount = _mappings.Length;
        }

        if (!active || _backend.State != MidiInputState.Running)
        {
            return (false, mappingCount, null, 0);
        }

        (int openPorts, int busyPorts) = _backend.CapturePassiveStatus();
        return (true, mappingCount, openPorts, busyPorts);
    }

    public void UpdateMappings(IReadOnlyList<MidiVolumeMapping>? mappings) => UpdateMappings(mappings, null);

    internal void UpdateMappings(IReadOnlyList<MidiVolumeMapping>? mappings, IReadOnlyList<MidiIndicator>? indicators)
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _mappings = CompileMappings(mappings);
            _indicators = ReadIndicator != null && indicators is { Count: > 0 } && MidiIndicator.ValidSet(indicators, mappings)
                ? [.. indicators.Select(static led => led with { Port = led.Port.Trim() })] : [];
            if (_feedbackStop != null) _feedbackStop.Cancel();
            else StartFeedbackLocked();
            _mappingsGeneration++;
            _balanceRemainder = 0;
            _lastAppliedAbsolute.Clear();
            _pendingWrites.Clear();
            _postLearnSuppressedControl = null;
            DisarmFlushTimerLocked();
            _desiredBackendActive = _mappings.Length > 0 || _learnCallback != null;
        }

        SyncBackendActivation();
    }

    public void BeginLearn(
        Action<MidiContinuousControl> onControlLearned,
        bool continuous = false,
        bool filterJitter = false,
        Action? onUnsupportedMessage = null)
    {
        ArgumentNullException.ThrowIfNull(onControlLearned);
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _learnCallback = onControlLearned;
            _learnUnsupportedCallback = onUnsupportedMessage;
            _learnContinuous = continuous;
            _learnFilterJitter = filterJitter;
            _learnJitterBaselines?.Clear();
            _postLearnSuppressedControl = null;
            _desiredBackendActive = true;
        }

        SyncBackendActivation();
    }

    public void EndLearn()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _learnCallback = null;
            _learnUnsupportedCallback = null;
            _learnContinuous = false;
            _learnFilterJitter = false;
            _learnJitterBaselines?.Clear();
            _postLearnSuppressedControl = null;
            _desiredBackendActive = _mappings.Length > 0;
        }

        SyncBackendActivation();
    }

    internal void FlushNowForTests() => FlushPendingWrites();

    public void Dispose()
    {
        ITimer? flushTimer;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _desiredBackendActive = false;
            _feedbackStop?.Cancel();
            _feedbackStop = null;
            _mappings = [];
            _mappingsGeneration++;
            _learnCallback = null;
            _learnUnsupportedCallback = null;
            _learnContinuous = false;
            _learnFilterJitter = false;
            _learnJitterBaselines?.Clear();
            _postLearnSuppressedControl = null;
            _pendingWrites.Clear();
            _lastAppliedAbsolute.Clear();
            _flushScheduled = false;
            flushTimer = _flushTimer;
            _flushTimer = null;
        }

        _backend.ShortMessageReceived -= OnShortMessageReceived;
        flushTimer?.Dispose();
        SyncBackendActivation();

        if (_ownsBackend)
        {
            _backend.Dispose();
        }
    }

    private void OnShortMessageReceived(int portId, uint rawMessage)
    {
        _ = portId;
        if (!MidiContinuousControlSyntax.TryDecodeMessage(
            rawMessage,
            out MidiContinuousKind kind,
            out byte channel,
            out byte number,
            out int rawValue,
            out float normalized))
        {
            if (IsUnsupportedLearnChannelVoiceMessage(rawMessage))
            {
                Action? unsupportedCallback = null;
                lock (_sync)
                {
                    if (!_disposed && _learnCallback != null)
                    {
                        unsupportedCallback = _learnUnsupportedCallback;
                    }
                }

                if (unsupportedCallback != null)
                {
                    try
                    {
                        unsupportedCallback();
                    }
                    catch (Exception ex)
                    {
                        _logger.Warning("MidiVolumeControl", () => $"midi-learn-unsupported-callback-failed | error={ex.GetType().Name}", nameof(BeginLearn), ex);
                    }
                }
            }

            return;
        }

        Action<MidiContinuousControl>? learnCallback = null;
        MidiContinuousControl learnedControl = default;
        bool deactivateAfterLearn = false;

        lock (_sync)
        {
            if (_disposed || (!_desiredBackendActive && _learnCallback == null))
            {
                return;
            }

            if (_learnCallback != null)
            {
                MidiContinuousControl candidate = new(kind, channel, number);
                if (_learnFilterJitter && !ShouldCommitFilteredLearnSampleLocked(candidate, rawValue))
                {
                    return;
                }

                learnCallback = _learnCallback;
                learnedControl = candidate;
                if (!_learnContinuous)
                {
                    _learnCallback = null;
                    _learnUnsupportedCallback = null;
                    _learnFilterJitter = false;
                    _learnJitterBaselines?.Clear();
                    _postLearnSuppressedControl = learnedControl;
                    _postLearnSuppressedStartTimestamp = _timeProvider.GetTimestamp();
                    _desiredBackendActive = _mappings.Length > 0;
                    deactivateAfterLearn = !_desiredBackendActive;
                }
                else
                {
                    _learnJitterBaselines?.Clear();
                }

                goto PostLock;
            }

            if (_postLearnSuppressedControl is { } suppressed)
            {
                if (_timeProvider.GetElapsedTime(_postLearnSuppressedStartTimestamp) < PostLearnSuppressionWindow)
                {
                    if (suppressed.Matches(kind, channel, number))
                    {
                        return;
                    }
                }
                else
                {
                    _postLearnSuppressedControl = null;
                }
            }

            if (_mappings.Length == 0 || _isSuspended())
            {
                return;
            }

            if (_isInputDesktopActive != null && !_isInputDesktopActive())
            {
                return;
            }

            bool matchedExact = false;
            for (int i = 0; i < _mappings.Length; i++)
            {
                ref readonly CompiledMapping mapping = ref _mappings[i];
                if (!mapping.Control.IsAnyChannel && mapping.Control.Matches(kind, channel, number))
                {
                    matchedExact = true;
                    QueueMappingUpdateLocked(in mapping, kind, rawValue, normalized);
                }
            }

            if (!matchedExact)
            {
                for (int i = 0; i < _mappings.Length; i++)
                {
                    ref readonly CompiledMapping mapping = ref _mappings[i];
                    if (mapping.Control.IsAnyChannel && mapping.Control.Matches(kind, channel, number))
                    {
                        QueueMappingUpdateLocked(in mapping, kind, rawValue, normalized);
                    }
                }
            }
        }

    PostLock:
        if (learnCallback != null)
        {
            try
            {
                learnCallback(learnedControl);
            }
            catch (Exception ex)
            {
                _logger.Warning("MidiVolumeControl", () => $"midi-learn-callback-failed | error={ex.GetType().Name}", nameof(BeginLearn), ex);
            }
        }

        if (deactivateAfterLearn)
        {
            // Marshal deactivation off the WinMM callback thread to avoid self-join stalls and AB-BA deadlocks.
            ThreadPool.UnsafeQueueUserWorkItem(static svc => svc.SyncBackendActivation(), this, preferLocal: false);
        }
    }

    // A blocked native call must not spawn an additional worker for each settings edit.
    // The previous worker closes its output ports before starting the latest mapping set.
    private void StartFeedbackLocked()
    {
        if (_disposed || _applier is not IMidiEndpointReader reader || (_indicators.Length == 0 && !_mappings.Any(m => m.Feedback != null))) return;
        var stop = new CancellationTokenSource();
        var active = _mappings.Where(m => m.Feedback != null).ToArray();
        _feedbackStop = stop;
        var indicators = _indicators;
        _ = Task.Run(() => RunFeedbackAsync(reader, active, indicators, stop));
    }

    private async Task RunFeedbackAsync(IMidiEndpointReader reader, CompiledMapping[] mappings, MidiIndicator[] indicators, CancellationTokenSource stop)
    {
        var ports = new Dictionary<string, IMidiFeedbackPort>(StringComparer.OrdinalIgnoreCase);
        var token = stop.Token;
        bool warned = false;
        try
        {
            var groups = mappings.GroupBy(m => m.TargetKind).Select(group =>
                (Playback: group.Key == MidiVolumeTargetKind.MainOutput, Controls: group.ToArray())).ToArray();
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
            do
            {
                try
                {
                    bool suspended = _isSuspended() || _isInputDesktopActive?.Invoke() == false;
                    bool failed = false;
                    foreach (var (playback, controls) in groups)
                    {
                        token.ThrowIfCancellationRequested();
                        MidiEndpointState? state = null;
                        if (!suspended && !MidiFeedbackMessages.TryRead(reader, playback, out state)) failed = true;
                        long now = Environment.TickCount64;
                        foreach (var mapping in controls)
                        {
                            Feedback feedback = mapping.Feedback!;
                            lock (_sync)
                            {
                                if (token.IsCancellationRequested) return;
                                var limited = state is { } sample
                                    ? sample with { Level = Math.Clamp(sample.Level, Math.Min(mapping.MinPercent, mapping.MaxPercent), Math.Max(mapping.MinPercent, mapping.MaxPercent)) }
                                    : state;
                                if (feedback.State.Observe(limited, now)) _lastAppliedAbsolute.Remove(mapping.TargetKey);
                            }
                            if (state == null || string.IsNullOrEmpty(feedback.Port)) continue;
                            if (!ports.TryGetValue(feedback.Port, out var port))
                                ports[feedback.Port] = port = OpenFeedback(feedback.Port);
                            if (!port.Connect(now)) { failed = true; continue; }
                            var (raw, message) = MidiFeedbackMessages.Volume(mapping.Control, mapping.MinPercent, mapping.MaxPercent, state.Value.Level);
                            if (port.Changed(message))
                            {
                                lock (_sync)
                                {
                                    if (token.IsCancellationRequested) return;
                                    feedback.State.Sent(raw, now);
                                }
                                (_backend as IMidiFeedbackEchoSink)?.Sending(message);
                                if (!port.Send(message)) { failed = true; continue; }
                            }
                            if (feedback.MuteNote is int note)
                            {
                                uint led = MidiFeedbackMessages.Led(mapping.Control.Channel, note, state.Value.Muted);
                                if (port.Changed(led)) (_backend as IMidiFeedbackEchoSink)?.Sending(led);
                                if (!port.Send(led)) failed = true;
                            }
                        }
                    }
                    foreach (var led in indicators)
                    {
                        token.ThrowIfCancellationRequested();
                        if (suspended)
                        {
                            ClearIndicator(led);
                            continue;
                        }
                        if (!ports.TryGetValue(led.Port, out var port))
                            ports[led.Port] = port = OpenFeedback(led.Port);
                        if (!port.Connect(Environment.TickCount64)) { failed = true; continue; }
                        uint message = led.Message(ReadIndicator!(led));
                        if (!port.Changed(message)) continue;
                        token.ThrowIfCancellationRequested();
                        (_backend as IMidiFeedbackEchoSink)?.Sending(message);
                        if (!port.Send(message)) failed = true;
                    }
                    _feedbackUnavailable = failed;
                    if (failed && !warned) _logger.Warning("MidiFeedback", "MIDI feedback endpoint or port unavailable. Retrying.");
                    warned = failed;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                catch (Exception ex)
                {
                    _feedbackUnavailable = true;
                    if (!warned) _logger.Warning("MidiFeedback", $"MIDI feedback unavailable ({ex.GetType().Name}).");
                    warned = true;
                }
            } while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            foreach (var led in indicators) ClearIndicator(led);
            foreach (var port in ports.Values) port.Dispose();
            _feedbackUnavailable = false;
            lock (_sync)
            {
                if (_feedbackStop == stop)
                {
                    _feedbackStop = null;
                    if (token.IsCancellationRequested) StartFeedbackLocked();
                }
                stop.Dispose();
            }
        }

        void ClearIndicator(MidiIndicator led)
        {
            // Clear only lights we actually switched on. Never reconnect while suspended or stopping.
            if (ports.TryGetValue(led.Port, out var port) && !port.Changed(led.Message(true)))
                _ = port.Send(led.Message(false));
        }
    }

    private void QueueMappingUpdateLocked(in CompiledMapping mapping, MidiContinuousKind kind, int rawValue, float normalized)
    {
        TargetKey targetKey = mapping.TargetKey;

        if (mapping.Mode == MidiVolumeControlMode.Absolute)
        {
            float targetPercent = Math.Clamp(
                mapping.MinPercent + ((mapping.MaxPercent - mapping.MinPercent) * normalized),
                0f,
                100f);
            // Both center positions on a 7-bit fader restore neutral mix. Snap
            // before combining encoder deltas so a small relative tick survives.
            if (mapping.TargetKind == MidiVolumeTargetKind.MixBalance && Math.Abs(targetPercent - 50f) <= 0.4f)
                targetPercent = 50f;
            if (mapping.Feedback is { } feedback && !feedback.State.Accept(feedback.Pickup, rawValue, targetPercent, Environment.TickCount64)) return;
            if (mapping.TargetKind == MidiVolumeTargetKind.MixBalance) _balanceRemainder = 0;
            bool isEndpoint = normalized <= 0f || normalized >= 1f;
            float deadband = isEndpoint ? 0.001f : AbsoluteDeadbandPercent;
            // Coalesce by audio target. A second fader can change the same level, or a sweep
            // can return to the last applied level before the timer fires. During a write the
            // target is uncertain, so always queue the latest correction.
            // An endpoint or app can disappear, change externally or be replaced. A completed
            // batch is only a short-lived jitter hint, never an authoritative volume reading.
            if (!_flushInFlight && _lastAppliedAbsolute.TryGetValue(targetKey, out var last)
                && Math.Abs(targetPercent - last.Percent) < deadband
                && _timeProvider.GetElapsedTime(last.Timestamp) < AbsoluteDeadbandWindow)
            {
                _pendingWrites.Remove(targetKey);
                return;
            }

            _pendingWrites[targetKey] = new MidiVolumeWrite(
                mapping.TargetKind,
                mapping.TargetAppName,
                IsRelative: false,
                ValuePercent: targetPercent,
                MinPercent: Math.Min(mapping.MinPercent, mapping.MaxPercent),
                MaxPercent: Math.Max(mapping.MinPercent, mapping.MaxPercent));
            ArmFlushTimerLocked();
            return;
        }

        if (kind != MidiContinuousKind.ControlChange)
        {
            return;
        }

        int steps = MidiContinuousControlSyntax.DecodeRelativeSteps(mapping.Mode, rawValue);
        if (steps == 0)
        {
            return;
        }

        float valuePercent = steps * mapping.RelativeStepPercent;
        if (mapping.TargetKind == MidiVolumeTargetKind.MixBalance)
        {
            // The balance slider works in whole points. Carry fractional ticks
            // across flushes so encoder speed does not change the total movement.
            float total = valuePercent + _balanceRemainder;
            valuePercent = MathF.Truncate(total);
            _balanceRemainder = total - valuePercent;
            if (valuePercent == 0) return;
        }
        const float minBound = 0f;
        const float maxBound = 100f;
        bool relative = true;
        if (_pendingWrites.TryGetValue(targetKey, out MidiVolumeWrite existing))
        {
            // A fader and an encoder can share a target. Apply ticks to the pending fader
            // level when present, since the endpoint still has the previous batch's level.
            relative = existing.IsRelative;
            if (!relative && mapping.TargetKind == MidiVolumeTargetKind.MixBalance)
            {
                // An absolute fader covers the whole -100..100 range. Each encoder
                // point spans half as much fader travel, including at the center detent.
                valuePercent = Math.Clamp(existing.ValuePercent + valuePercent / 2f, minBound, maxBound);
            }
            else if (relative && mapping.TargetKind == MidiVolumeTargetKind.MixBalance)
            {
                // Unlike a level, a balance offset has 200 points of travel.
                valuePercent = Math.Clamp(existing.ValuePercent + valuePercent, -200f, 200f);
            }
            else valuePercent = Math.Clamp(existing.ValuePercent + valuePercent, relative ? -100f : minBound, maxBound);
        }

        _pendingWrites[targetKey] = new MidiVolumeWrite(
            mapping.TargetKind,
            mapping.TargetAppName,
            IsRelative: relative,
            ValuePercent: valuePercent,
            MinPercent: minBound,
            MaxPercent: maxBound);
        ArmFlushTimerLocked();
    }

    private static bool IsUnsupportedLearnChannelVoiceMessage(uint rawMessage)
    {
        byte statusType = (byte)(rawMessage & 0xF0);
        if (statusType == 0x90)
        {
            byte velocity = (byte)((rawMessage >> 16) & 0x7F);
            return velocity > 0;
        }

        // Program Change (0xC0), Polyphonic Aftertouch (0xA0), Channel Pressure (0xD0).
        // Ignore Note Off (0x80) and System Realtime/Clock/Active Sensing (>= 0xF0).
        return statusType is 0xC0 or 0xA0 or 0xD0;
    }

    private bool ShouldCommitFilteredLearnSampleLocked(MidiContinuousControl candidate, int rawValue)
    {
        _learnJitterBaselines ??= [];
        if (!_learnJitterBaselines.TryGetValue(candidate, out LearnJitterSample sample))
        {
            _learnJitterBaselines[candidate] = new LearnJitterSample(rawValue, rawValue, ConsecutiveSameCount: 1);
            return false;
        }

        int movementThreshold = candidate.Kind == MidiContinuousKind.PitchBend ? 128 : 2;
        if (Math.Abs(rawValue - sample.FirstValue) >= movementThreshold)
        {
            return true;
        }

        int consecutiveSame = rawValue == sample.LastValue ? sample.ConsecutiveSameCount + 1 : 1;
        if (candidate.Kind == MidiContinuousKind.ControlChange && rawValue != 0 && consecutiveSame >= 2)
        {
            return true;
        }

        _learnJitterBaselines[candidate] = sample with { LastValue = rawValue, ConsecutiveSameCount = consecutiveSame };
        return false;
    }

    private void OnFlushTimerTick(object? state) => FlushPendingWrites();

    private void OnBatchWriteError(MidiVolumeWrite write, Exception ex)
    {
        _flushFailedWrites.Add(write);
        _logger.Warning("MidiVolumeControl", () => $"midi-volume-apply-failed | target={write.TargetKind} error={ex.GetType().Name}", nameof(FlushPendingWrites), ex);
    }

    private void FlushPendingWrites()
    {
        int generation;
        lock (_sync)
        {
            if (_disposed || _flushInFlight || _pendingWrites.Count == 0)
            {
                if (!_flushInFlight)
                {
                    _flushScheduled = false;
                }

                return;
            }

            _flushInFlight = true;
            generation = _mappingsGeneration;
            _flushBatchBuffer.Clear();
            _flushTargetKeys.Clear();
            _flushFailedWrites.Clear();
            foreach (var (target, write) in _pendingWrites)
            {
                _flushBatchBuffer.Add(write);
                _flushTargetKeys.Add(target);
            }

            _pendingWrites.Clear();
            _flushScheduled = false;
        }

        bool applied = false;
        try
        {
            if (_isSuspended() || (_isInputDesktopActive != null && !_isInputDesktopActive()))
            {
                return;
            }

            _applier.ApplyBatch(CollectionsMarshal.AsSpan(_flushBatchBuffer), _onBatchWriteError);
            applied = true;
        }
        catch (Exception ex)
        {
            _logger.Warning("MidiVolumeControl", () => $"midi-volume-flush-failed | error={ex.GetType().Name}", nameof(FlushPendingWrites), ex);
        }
        finally
        {
            lock (_sync)
            {
                if (!_disposed && _mappingsGeneration == generation)
                {
                    long timestamp = _timeProvider.GetTimestamp();
                    for (int i = 0; i < _flushBatchBuffer.Count; i++)
                    {
                        MidiVolumeWrite write = _flushBatchBuffer[i];
                        // The foreground process is resolved afresh on each flush. Two consecutive
                        // writes to this logical target may address entirely different sessions.
                        if (write.TargetKind == MidiVolumeTargetKind.ForegroundApp) continue;

                        TargetKey target = _flushTargetKeys[i];
                        if (!applied || write.IsRelative || (_flushFailedWrites.Count > 0 && _flushFailedWrites.Contains(write)))
                        {
                            _lastAppliedAbsolute.Remove(target);
                            continue;
                        }

                        _lastAppliedAbsolute[target] = (write.ValuePercent, timestamp);
                    }
                }

                _flushBatchBuffer.Clear();
                _flushTargetKeys.Clear();
                _flushFailedWrites.Clear();
                _flushInFlight = false;
                if (!_disposed && _pendingWrites.Count > 0)
                {
                    ArmFlushTimerLocked();
                }
            }
        }
    }

    private void ArmFlushTimerLocked()
    {
        if (_disposed || _flushScheduled || _flushInFlight)
        {
            return;
        }

        _flushScheduled = true;
        if (_flushTimer == null)
        {
            _flushTimer = _timeProvider.CreateTimer(OnFlushTimerTick, null, FlushInterval, Timeout.InfiniteTimeSpan);
        }
        else
        {
            _flushTimer.Change(FlushInterval, Timeout.InfiniteTimeSpan);
        }
    }

    private void DisarmFlushTimerLocked()
    {
        _flushScheduled = false;
        _flushTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    private void SyncBackendActivation()
    {
        lock (_backendActivationSync)
        {
            bool shouldBeActive;
            lock (_sync)
            {
                shouldBeActive = !_disposed && _desiredBackendActive;
            }

            if (_backendActive == shouldBeActive)
            {
                return;
            }

            try
            {
                _backend.SetActive(shouldBeActive);
                _backendActive = shouldBeActive;
                lock (_sync)
                {
                    _reportedBackendActive = !_disposed && shouldBeActive;
                }
            }
            catch (Exception ex)
            {
                _logger.Warning("MidiVolumeControl", () => $"midi-volume-backend-activation-failed | active={shouldBeActive} error={ex.GetType().Name}", nameof(SyncBackendActivation), ex);
            }
        }
    }

    private static CompiledMapping[] CompileMappings(IReadOnlyList<MidiVolumeMapping>? mappings)
    {
        if (mappings == null || mappings.Count == 0)
        {
            return [];
        }

        List<CompiledMapping> compiled = [with(mappings.Count)];
        for (int i = 0; i < mappings.Count; i++)
        {
            MidiVolumeMapping? raw = mappings[i];
            if (raw == null || !raw.Enabled)
            {
                continue;
            }

            if (!MidiContinuousControlSyntax.TryParse(raw.Control, out MidiContinuousControl control))
            {
                continue;
            }

            string appName = NormalizeTarget(raw.TargetKind, raw.TargetAppName);
            if (raw.TargetKind == MidiVolumeTargetKind.ApplicationGroup &&
                (raw.Mode == MidiVolumeControlMode.Absolute || control.Kind != MidiContinuousKind.ControlChange ||
                 !SpecificAppHotkeys.ValidGroupId(appName))) continue;
            if (raw.TargetKind == MidiVolumeTargetKind.Application && appName.Length == 0)
            {
                continue;
            }

            float min = float.IsFinite(raw.MinPercent) ? Math.Clamp(raw.MinPercent, 0f, 100f) : 0f;
            float max = float.IsFinite(raw.MaxPercent) ? Math.Clamp(raw.MaxPercent, 0f, 100f) : 100f;
            float step = float.IsFinite(raw.RelativeStepPercent) ? Math.Clamp(raw.RelativeStepPercent, 0.5f, 25f) : 2f;
            var targetKey = new TargetKey(
                raw.TargetKind,
                raw.TargetKind is MidiVolumeTargetKind.Application or MidiVolumeTargetKind.ApplicationGroup
                    ? appName.ToUpperInvariant()
                    : string.Empty);

            if (!raw.ValidFeedback() || (raw.Mode == MidiVolumeControlMode.Absolute && Math.Abs(max - min) < 0.01f)) continue;
            if (!string.IsNullOrWhiteSpace(raw.FeedbackPort) && compiled.Any(m => MidiVolumeMapping.FeedbackOverlaps(
                control, raw.FeedbackPort, raw.MuteNote, m.Control, m.Feedback?.Port, m.Feedback?.MuteNote))) continue;
            Feedback? feedback = raw.SoftTakeover || !string.IsNullOrWhiteSpace(raw.FeedbackPort)
                ? new(raw.SoftTakeover, raw.FeedbackPort?.Trim(), raw.MuteNote, new()) : null;
            compiled.Add(new CompiledMapping(control, targetKey, raw.TargetKind, appName, raw.Mode, min, max, step, feedback));
        }

        return [.. compiled];
    }

    internal static string NormalizeTarget(MidiVolumeTargetKind target, string? value) => target switch
    {
        MidiVolumeTargetKind.Application => NormalizeAppName(value),
        MidiVolumeTargetKind.ApplicationGroup => value?.Trim() ?? string.Empty,
        _ => string.Empty,
    };

    private static readonly char[] InvalidNameChars = Path.GetInvalidFileNameChars();

    internal static string NormalizeAppName(string? appName)
    {
        if (string.IsNullOrWhiteSpace(appName))
        {
            return string.Empty;
        }

        string trimmed = appName.Trim().Trim('"').Trim();
        // A verified path or packaged identity must never broaden into a process-name match.
        if (RoutineTriggerPathHelper.TryClassifyTriggerTarget(trimmed, out string exact, out _)) return exact;
        if (trimmed.IndexOfAny(InvalidNameChars) >= 0 || trimmed.Any(char.IsControl)) return string.Empty;

        return trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? trimmed[..^4].Trim()
            : trimmed;
    }
}
