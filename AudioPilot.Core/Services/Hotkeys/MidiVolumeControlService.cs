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
/// Maps continuous MIDI CC (0-127) and 14-bit Pitch Bend (0-16383) faders/knobs to AudioPilot volume targets
/// (Master Output, Default Microphone, Foreground App, or Specific Application) with latest-value coalescing,
/// deadband filtering, rate-limiting (~25 ms), and zero idle threads or timers when unused.
/// </summary>
public sealed class MidiVolumeControlService : IDisposable
{
    internal static readonly TimeSpan FlushInterval = TimeSpan.FromMilliseconds(25);
    internal static readonly TimeSpan PostLearnSuppressionWindow = TimeSpan.FromMilliseconds(350);
    internal const float AbsoluteDeadbandPercent = 0.4f;

    private readonly record struct CompiledMapping(
        string Id,
        MidiContinuousControl Control,
        TargetKey TargetKey,
        MidiVolumeTargetKind TargetKind,
        string TargetAppName,
        MidiVolumeControlMode Mode,
        float MinPercent,
        float MaxPercent,
        float RelativeStepPercent);

    private readonly record struct TargetKey(MidiVolumeTargetKind TargetKind, string NormalizedAppName);
    private readonly record struct PendingWriteEntry(MidiVolumeWrite Write, string? AbsoluteMappingId);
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
    private readonly Dictionary<TargetKey, PendingWriteEntry> _pendingWrites = [];
    private readonly Dictionary<string, float> _lastAppliedAbsoluteByMappingId = [with(StringComparer.Ordinal)];
    private readonly List<MidiVolumeWrite> _flushBatchBuffer = [];
    private readonly List<string?> _flushMappingIdsBuffer = [];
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

        if (!active)
        {
            return (false, mappingCount, null, 0);
        }

        (int openPorts, int busyPorts) = _backend.CapturePassiveStatus();
        return (true, mappingCount, openPorts, busyPorts);
    }

    public void UpdateMappings(IReadOnlyList<MidiVolumeMapping>? mappings)
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _mappings = CompileMappings(mappings);
            _mappingsGeneration++;
            _lastAppliedAbsoluteByMappingId.Clear();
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
            _mappings = [];
            _mappingsGeneration++;
            _learnCallback = null;
            _learnUnsupportedCallback = null;
            _learnContinuous = false;
            _learnFilterJitter = false;
            _learnJitterBaselines?.Clear();
            _postLearnSuppressedControl = null;
            _pendingWrites.Clear();
            _lastAppliedAbsoluteByMappingId.Clear();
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

    private void QueueMappingUpdateLocked(in CompiledMapping mapping, MidiContinuousKind kind, int rawValue, float normalized)
    {
        TargetKey targetKey = mapping.TargetKey;

        if (mapping.Mode == MidiVolumeControlMode.Absolute)
        {
            float targetPercent = Math.Clamp(
                mapping.MinPercent + ((mapping.MaxPercent - mapping.MinPercent) * normalized),
                0f,
                100f);
            bool isEndpoint = normalized <= 0f || normalized >= 1f;
            float deadband = isEndpoint ? 0.001f : AbsoluteDeadbandPercent;
            if (_lastAppliedAbsoluteByMappingId.TryGetValue(mapping.Id, out float lastPercent)
                && Math.Abs(targetPercent - lastPercent) < deadband)
            {
                return;
            }

            _pendingWrites[targetKey] = new PendingWriteEntry(
                new MidiVolumeWrite(
                    mapping.TargetKind,
                    mapping.TargetAppName,
                    IsRelative: false,
                    ValuePercent: targetPercent,
                    MinPercent: Math.Min(mapping.MinPercent, mapping.MaxPercent),
                    MaxPercent: Math.Max(mapping.MinPercent, mapping.MaxPercent)),
                mapping.Id);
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

        float deltaPercent = steps * mapping.RelativeStepPercent;
        const float minBound = 0f;
        const float maxBound = 100f;
        if (_pendingWrites.TryGetValue(targetKey, out PendingWriteEntry existing) && existing.Write.IsRelative)
        {
            deltaPercent = Math.Clamp(existing.Write.ValuePercent + deltaPercent, -100f, 100f);
        }

        _pendingWrites[targetKey] = new PendingWriteEntry(
            new MidiVolumeWrite(
                mapping.TargetKind,
                mapping.TargetAppName,
                IsRelative: true,
                ValuePercent: deltaPercent,
                MinPercent: minBound,
                MaxPercent: maxBound),
            AbsoluteMappingId: null);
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
            _flushMappingIdsBuffer.Clear();
            _flushFailedWrites.Clear();
            foreach (PendingWriteEntry entry in _pendingWrites.Values)
            {
                _flushBatchBuffer.Add(entry.Write);
                _flushMappingIdsBuffer.Add(entry.AbsoluteMappingId);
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
                if (applied && !_disposed && _mappingsGeneration == generation)
                {
                    for (int i = 0; i < _flushBatchBuffer.Count; i++)
                    {
                        string? mappingId = _flushMappingIdsBuffer[i];
                        if (mappingId == null)
                        {
                            continue;
                        }

                        MidiVolumeWrite write = _flushBatchBuffer[i];
                        if (_flushFailedWrites.Count > 0 && _flushFailedWrites.Contains(write))
                        {
                            continue;
                        }

                        _lastAppliedAbsoluteByMappingId[mappingId] = write.ValuePercent;
                    }
                }

                _flushBatchBuffer.Clear();
                _flushMappingIdsBuffer.Clear();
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
        HashSet<string> seenIds = [with(StringComparer.OrdinalIgnoreCase)];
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

            string appName = NormalizeAppName(raw.TargetAppName);
            if (raw.TargetKind == MidiVolumeTargetKind.Application && appName.Length == 0)
            {
                continue;
            }

            float min = float.IsFinite(raw.MinPercent) ? Math.Clamp(raw.MinPercent, 0f, 100f) : 0f;
            float max = float.IsFinite(raw.MaxPercent) ? Math.Clamp(raw.MaxPercent, 0f, 100f) : 100f;
            float step = float.IsFinite(raw.RelativeStepPercent) ? Math.Clamp(raw.RelativeStepPercent, 0.5f, 25f) : 2f;
            string id = string.IsNullOrWhiteSpace(raw.Id) ? $"midi-vol-{i}" : raw.Id.Trim();
            if (!seenIds.Add(id))
            {
                int suffix = 1;
                string candidate;
                do
                {
                    candidate = $"{id}#{i}-{suffix++}";
                }
                while (!seenIds.Add(candidate));
                id = candidate;
            }

            var targetKey = new TargetKey(
                raw.TargetKind,
                raw.TargetKind == MidiVolumeTargetKind.Application
                    ? appName.ToUpperInvariant()
                    : string.Empty);

            compiled.Add(new CompiledMapping(id, control, targetKey, raw.TargetKind, appName, raw.Mode, min, max, step));
        }

        return [.. compiled];
    }

    internal static string NormalizeAppName(string? appName)
    {
        if (string.IsNullOrWhiteSpace(appName))
        {
            return string.Empty;
        }

        string trimmed = appName.Trim().Trim('"').Trim();
        int lastSeparator = trimmed.LastIndexOfAny(['\\', '/']);
        if (lastSeparator >= 0 && lastSeparator < trimmed.Length - 1)
        {
            trimmed = trimmed[(lastSeparator + 1)..].Trim();
        }

        return trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? trimmed[..^4].Trim()
            : trimmed;
    }
}
