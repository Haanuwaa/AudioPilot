using AudioPilot.Models;
using AudioPilot.Services.Audio.Metering;

namespace AudioPilot.Services.Routines;

internal readonly record struct SignalPreviewReading(float? Level, SignalStage Stage, double Progress);

/// <summary>Match the runtime's per-process timing even when several helpers play at once.</summary>
internal sealed class SignalPreviewState
{
    private readonly Dictionary<int, PlaybackSignalGate> _gates = [];
    private readonly Dictionary<int, float> _levels = [];
    private readonly HashSet<int> _unavailable = [];
    private PlaybackSignalSettings? _settings;

    internal SignalPreviewReading Observe(AudioMeterSnapshot snapshot, PlaybackSignalSettings? settings, long now)
    {
        if (_settings != settings)
        {
            _settings = settings;
            _gates.Clear();
        }
        if (settings is not { IsValid: true })
            return new(PlaybackSignalLevels.PeakDb(snapshot), SignalStage.Invalid, 0);

        PlaybackSignalLevels.GroupByProcess(snapshot, _levels, _unavailable);
        float? peak = null;
        foreach (var (pid, db) in _levels)
        {
            if (peak == null || db > peak) peak = db;
            if (!_gates.ContainsKey(pid)) _gates.Add(pid, new(settings));
        }

        SignalStage stage = SignalStage.Unavailable;
        double progress = 0;
        foreach (var (pid, gate) in _gates)
        {
            bool available = _levels.TryGetValue(pid, out float db);
            // A failed meter is unknown. A confirmed end of a stream observes quiet time.
            bool absent = !available && !_unavailable.Contains(pid);
            bool ended = absent && !snapshot.Batch.Truncated &&
                (snapshot.Batch.CompleteModes & AudioMeterModes.Output) != 0;
            gate.Update(available ? db : ended ? -96 : null, now);
            // A present but unreliable reader can alternate success and failure on
            // every sample. Reset its attack without rebuilding the gate each time.
            if (absent && gate.CanForget(now))
            {
                _gates.Remove(pid);
                continue;
            }
            // An active source takes precedence over another helper's quiet tail.
            var current = gate.Stage;
            if (current > stage || current == stage && gate.Progress > progress)
            {
                stage = current;
                progress = gate.Progress;
            }
        }
        return new(peak, stage, progress);
    }
}

/// <summary>Independent read-only preview. Closing the editor does not affect running automation.</summary>
internal sealed class PlaybackSignalPreview : IDisposable
{
    private readonly AudioMeterSampler _sampler;
    private readonly IDisposable _lease;
    private long _discovered = Environment.TickCount64;

    private readonly SignalPreviewState _state = new();
    private readonly Lock _sync = new();
    private PlaybackSignalSettings? _settings;
    private SignalPreviewReading _reading;
    private long _sample;

    internal PlaybackSignalPreview(string appPath, PlaybackSignalSettings? settings)
    {
        _settings = settings;
        var provider = new RoutineProcessSnapshotProvider();
        var options = RoutineTriggerPathHelper.LooksLikePackagedAppId(appPath)
            ? RoutineProcessSnapshotCaptureOptions.IncludeAppUserModelId : RoutineProcessSnapshotCaptureOptions.None;
        bool Matches(int pid) => provider.TryCapture(pid, options) is { IdentityUnavailable: false } snapshot
            && RoutineApplicationRouting.IsRoutineAppDirectMatch(appPath, snapshot);
        _sampler = new(() => new CoreAudioMeterBackend(includeOutputSessionControls: false, sessionFilter: Matches),
            interval: PlaybackSignalMonitor.SampleInterval, sampleReady: OnSample);
        _lease = _sampler.AcquireVisibility(AudioMixerMode.Output);
    }

    internal void Configure(PlaybackSignalSettings? settings)
    {
        lock (_sync)
        {
            if (_settings == settings) return;
            _settings = settings;
            _reading = default;
        }
    }

    private void OnSample()
    {
        if (!_sampler.TryGetLatest(AudioMixerMode.Output, out var snapshot) || snapshot == null) return;
        long now = TimeProvider.System.GetElapsedTime(0, snapshot.SampleStarted).Ticks / TimeSpan.TicksPerMillisecond;
        lock (_sync)
        {
            _reading = _state.Observe(snapshot, _settings, now);
            _sample = snapshot.SampleStarted;
        }
    }

    internal SignalPreviewReading Read()
    {
        // The draft has no session notifications. Pick up apps that start during editing.
        if (Environment.TickCount64 - _discovered >= 1500)
        {
            _discovered = Environment.TickCount64;
            _sampler.RequestRefresh();
        }
        lock (_sync)
            return TimeProvider.System.GetElapsedTime(_sample).TotalMilliseconds <= 250 ? _reading : default;
    }

    public void Dispose()
    {
        _lease.Dispose();
        _sampler.Dispose();
    }
}

internal static class PlaybackSignalLevels
{
    private static bool IsPlayback(AudioMeterReading reading) =>
        !reading.Source.IsEndpoint && reading.Source.Mode == AudioMixerMode.Output && reading.Source.ProcessId is > 0 and <= int.MaxValue
        && reading.Status == AudioMeterStatus.Available && reading.Peak is >= 0 and <= 1;

    internal static float? PeakDb(AudioMeterSnapshot? snapshot, int? pid = null)
    {
        if (snapshot == null) return null;
        float maximum = -1;
        foreach (var reading in snapshot.Batch.Readings)
        {
            if (!IsPlayback(reading) || pid.HasValue && reading.Source.ProcessId != pid.Value) continue;
            maximum = Math.Max(maximum, reading.Peak!.Value);
        }
        return maximum < 0 ? null : ToDb(maximum);
    }

    internal static void GroupByProcess(AudioMeterSnapshot? snapshot, Dictionary<int, float> levels, HashSet<int>? unavailable = null)
    {
        levels.Clear();
        unavailable?.Clear();
        if (snapshot == null) return;
        foreach (var reading in snapshot.Batch.Readings)
        {
            if (!IsPlayback(reading))
            {
                // Track failed reads in one pass so a device loss does not require
                // rescanning the entire batch for every previously active process.
                if (unavailable != null && !reading.Source.IsEndpoint && reading.Source.Mode == AudioMixerMode.Output
                    && reading.Source.ProcessId is > 0 and <= int.MaxValue)
                    unavailable.Add((int)reading.Source.ProcessId.Value);
                continue;
            }
            int pid = (int)reading.Source.ProcessId!.Value;
            float db = ToDb(reading.Peak!.Value);
            if (!levels.TryGetValue(pid, out var previous) || db > previous) levels[pid] = db;
        }
    }

    private static float ToDb(float maximum)
    {
        // The mixer display floor is -60. The gate must still distinguish silence
        // from that lowest selectable threshold and its release level.
        return maximum == 0 ? -96 : Math.Max(-96, 20 * MathF.Log10(maximum));
    }
}
