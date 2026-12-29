using AudioPilot.Coordinators;
using AudioPilot.Models;
using AudioPilot.Services.Speech;
using NAudio.CoreAudioApi;

namespace AudioPilot.Services.Routines;

internal sealed partial class RoutineRuntimeCoordinator
{
    private bool _activityRunning;
    private SemaphoreSlim? _activitySignal;
    private long _activityRevision;
    private PlaybackSignalMonitor? _playbackSignals;
    private SpeechActivityMonitor? _speech;
    private volatile bool _speechPlaybackRequested;
    private volatile bool _speechCaptureRequested;

    // Session notifications normally drive discovery. Limit the missed-event
    // fallback to one second while recording controls permission to analyze.
    private int DiscoveryInterval(bool failed) => _speechCaptureRequested ? 1000 : failed ? 1500 : 3000;

    private void SetSpeechStreamDemand(bool playback, bool capture)
    {
        if (_speechPlaybackRequested == playback && _speechCaptureRequested == capture) return;
        _speechPlaybackRequested = playback;
        _speechCaptureRequested = capture;
        UpdateRoutingSessionMonitoring();
    }

    internal async Task RecheckSpeechAsync(AudioRoutine routine, CancellationToken token)
    {
        var monitor = Volatile.Read(ref _speech);
        if (monitor != null && !_stopping && !AutomaticPaused)
        {
            if (routine.Speech?.RequireAppCapture == true)
            {
                // An activation delay can outlive the call or its recording stream.
                // Playback and recording may use different processes of the same app.
                HashSet<int> recording;
                try { recording = await ReadActivityStreamsAsync(ApplicationTriggerMode.CaptureActive, token).ConfigureAwait(false); }
                catch (RoutineActivityMonitor.RecheckUnavailableException) { SignalAudioActivity(); throw; }
                var target = new RoutineActivityMonitor.Target(routine);
                if (!recording.Any(pid => ProcessSnapshots.TryCapture(pid, target.Executable == null
                    ? RoutineProcessSnapshotCaptureOptions.IncludeAppUserModelId : RoutineProcessSnapshotCaptureOptions.None)
                    is { IdentityUnavailable: false } identity &&
                    target.Matches(identity, RoutineTriggerPathHelper.NormalizeExecutablePath(identity.ExecutablePath))))
                {
                    SignalAudioActivity();
                    throw new RoutineActivityMonitor.SignalBelowThresholdException();
                }
            }
            if (monitor.IsOpen(routine, 0, null))
            {
                // An app rule can address a launcher whose descendants include the conversation source.
                foreach (int pid in monitor.PlaybackSources(routine.RuntimeTriggerKey, openOnly: false))
                    if (ProcessSnapshots.TryCapture(pid) is { IdentityUnavailable: false } snapshot &&
                        PlaybackSignalMonitor.WouldModifySource(routine, snapshot, ProcessSnapshots))
                        throw new RoutineActivityMonitor.SignalBelowThresholdException();
                return;
            }
            foreach (int pid in monitor.PlaybackSources(routine.RuntimeTriggerKey, openOnly: true))
            {
                if (await GetCurrentActivityProcessAsync(routine, pid, token).ConfigureAwait(false) != null) return;
            }
        }
        throw new RoutineActivityMonitor.SignalBelowThresholdException();
    }

    internal void SignalDeviceActivity()
    {
        if (Volatile.Read(ref _deviceTargets).Length != 0) SignalAudioActivity();
    }

    private void SignalAudioActivity()
    {
        Interlocked.Increment(ref _activityRevision);
        WakeActivityMonitor();
    }

    private void WakeActivityMonitor()
    {
        var signal = Volatile.Read(ref _activitySignal);
        if (signal == null || signal.CurrentCount != 0) return;
        try { signal.Release(); }
        catch (SemaphoreFullException) { }
        catch (ObjectDisposedException) { }
    }

    private void OnStreamCreated(AudioMixerMode _) => SignalAudioActivity();

    private void OnStreamChanged(AudioSessionLifecycleSignal signal)
    {
        if (signal.Kind is AudioSessionLifecycleSignalKind.StateChanged or AudioSessionLifecycleSignalKind.Disconnected)
            SignalAudioActivity();
    }

    private static bool IsActivityTrigger(AudioRoutine routine) =>
        routine.HasExecutionTarget && routine.ApplicationTriggerMode is ApplicationTriggerMode.CaptureActive or ApplicationTriggerMode.PlaybackActive;

    private void EnsureAudioActivityMonitoring()
    {
        lock (Sync)
        {
            if (_activityRunning || _stopping || _audio == null || !MonitoringEnabled || (_deviceTargets.Length == 0 && !ApplicationRoutines.Any(IsActivityTrigger))) return;
            _activityRunning = true;
            if (!QueueMonitor(MonitorActivityAsync, "routine-audio-activity")) _activityRunning = false;
        }
    }

    private async Task MonitorActivityAsync(CancellationToken token)
    {
        using var signal = new SemaphoreSlim(0, 1);
        Volatile.Write(ref _activitySignal, signal);
        SpeechAnalysis.Changed += SignalAudioActivity;
        _audio!.AudioSessionCreated += OnStreamCreated;
        _audio.AudioSessionLifecycleChanged += OnStreamChanged;
        // Reverse only against the last completed discovery. A pending device or
        // permission change must be checked before a source can resume ducking.
        long revision = 0;
        using var monitor = new RoutineActivityMonitor(_callbacks.ExecuteFocused, _callbacks.DeactivateFocused,
            Lifetime.IsApplicationTriggerActive,
            ex => _logger.Warning("RoutineActivity", $"activity-operation-failed | error={ex.GetType().Name}"),
            (key, target, cancellation) =>
            {
                var speech = _speech;
                var levels = _playbackSignals;
                bool voice = target.Routine.Speech != null;
                if (voice ? speech?.HasSource(target, speaking: false) != true : levels?.CanReopen(key) != true)
                    return Task.FromResult(false);
                return Lifetime.TryResumeDuckingAsync(target.Routine, key.Pid, () =>
                    !cancellation.IsCancellationRequested && !_stopping && !AutomaticPaused &&
                    revision == Volatile.Read(ref _activityRevision) &&
                    (voice ? speech!.HasSource(target, speaking: true) : levels!.TryReopen(key)), cancellation);
            }, _timeProvider);
        try
        {
            bool failed = false;
            IReadOnlyList<AudioRoutine>? previous = null;
            RoutineActivityMonitor.Target[] targets = [];
            long discovered = 0;
            Dictionary<RoutineActivityMonitor.Key, RoutineActivityMonitor.Observation>? matches = null;
            HashSet<(string Trigger, string Fingerprint)>? unreadable = null;
            HashSet<string>? removed = null;
            while (!token.IsCancellationRequested)
            {
                IReadOnlyList<AudioRoutine> configured;
                RoutineActivityMonitor.Target[] devices;
                lock (Sync)
                {
                    if (_stopping || !MonitoringEnabled) return;
                    configured = ApplicationRoutines;
                    devices = _deviceTargets;
                }

                long currentRevision = Volatile.Read(ref _activityRevision);
                if (matches != null && currentRevision != revision)
                {
                    // Coalesce stream notifications. Meter ticks never request discovery.
                    await Task.Delay(TimeSpan.FromMilliseconds(_speechCaptureRequested ? 25 : 75), _timeProvider, token);
                    currentRevision = Volatile.Read(ref _activityRevision);
                }
                // ApplyConfiguration replaces the projected list. Only build keys once per snapshot.
                if (!ReferenceEquals(previous, configured))
                {
                    targets = [.. configured.Where(IsActivityTrigger).Select(static routine => new RoutineActivityMonitor.Target(routine))];
                    previous = configured;
                    matches = null;
                    if (Array.Exists(targets, static target => target.Routine.PlaybackSignal != null))
                        _playbackSignals ??= new(_timeProvider, WakeActivityMonitor);
                    else Interlocked.Exchange(ref _playbackSignals, null)?.Dispose();
                    if (Array.Exists(targets, static target => target.Routine.Speech != null))
                        _speech ??= new(WakeActivityMonitor, processes: ProcessSnapshots, timeProvider: _timeProvider);
                    else Interlocked.Exchange(ref _speech, null)?.Dispose();
                }
                if (targets.Length == 0 && devices.Length == 0) return;
                try
                {
                    bool refresh = matches == null || currentRevision != revision || monitor.ReleaseDueInMilliseconds == 0 ||
                        _timeProvider.GetElapsedTime(discovered).TotalMilliseconds >= DiscoveryInterval(failed);
                    if (refresh)
                    {
                        var streams = _speech == null ? targets : SpeechActivityMonitor.StreamTargets(targets, AutomaticPaused);
                        bool requireCapture = _speech != null && Array.Exists(streams, static t => t.Routine.Speech?.RequireAppCapture == true);
                        SetSpeechStreamDemand(_speech != null && Array.Exists(streams, static t => t.Routine.Speech != null), requireCapture);
                        long scanStarted = _timeProvider.GetTimestamp();
                        var reader = devices.Length > 0 ? new RoutineStateReader(_audio) : null;
                        RoutineActivityMonitor.ScanResult scan = streams.Length == 0 ? new([], null, null)
                            : await ComThreadingHelper.RunOnCoreAudioThreadAsync(
                                () => RoutineActivityMonitor.Scan(streams, reader == null ? ReadActiveStreams :
                                    mode => reader.MonitoredProcessIds(mode == ApplicationTriggerMode.PlaybackActive)
                                        ?? throw new RoutineActivityMonitor.RecheckUnavailableException()), token);
                        HashSet<string>? capturing = requireCapture ? [] : null;
                        var observations = monitor.Observe(streams, scan.Streams, ProcessSnapshots, capturing);
                        if (reader != null)
                            scan = ObserveDevices(devices, reader, observations, scan);
                        lock (Sync)
                        {
                            if (_stopping) return;
                            if (!ReferenceEquals(configured, ApplicationRoutines) || !ReferenceEquals(devices, _deviceTargets)) continue;
                        }
                        _speech?.Discover(targets, observations, scan.Unreadable, AutomaticPaused, capturing, scanStarted);
                        _playbackSignals?.Discover(targets, observations, scan.Unreadable, AutomaticPaused);
                        matches = observations;
                        unreadable = scan.Unreadable;
                        removed = scan.Removed;
                        revision = currentRevision;
                        discovered = _timeProvider.GetTimestamp();
                        if (!failed && scan.Failure != null)
                            _logger.Warning("RoutineActivity", $"activity-observation-failed | {scan.Failure}");
                        failed = scan.Failure != null;
                    }
                    bool speechChanged = _speech?.Update(matches!) == true;
                    if (_playbackSignals?.Update(matches!) == true || speechChanged || refresh)
                        await monitor.ReconcileAsync(matches!, AutomaticPaused, AutomationGeneration, token, unreadable, freshScan: refresh, removed: removed);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                catch (Exception ex)
                {
                    // A failed scan does not imply all applications stopped. It
                    // also cannot authorize a recording-dependent subscription.
                    if (_speech?.ReleaseRestricted() == true) WakeActivityMonitor();
                    monitor.DeferReleaseUntilDiscovery();
                    if (!failed) _logger.Warning("RoutineActivity", $"activity-observation-failed | error={ex.GetType().Name}");
                    failed = true;
                    revision = currentRevision;
                    discovered = _timeProvider.GetTimestamp();
                }

                // An active meter normally wakes the monitor. A timeout also advances quiet
                // releases after stream loss and prevents a stalled meter from retaining a duck.
                int interval = DiscoveryInterval(failed);
                int remaining = matches == null ? interval
                    : (int)Math.Clamp(Math.Ceiling(interval - _timeProvider.GetElapsedTime(discovered).TotalMilliseconds), 1, interval);
                remaining = Math.Min(remaining, monitor.ReleaseDueInMilliseconds);
                bool watch = _playbackSignals?.NeedsWatchdog == true || _speech?.Monitoring == true;
                await signal.WaitAsync(watch ? Math.Min(remaining, 100) : remaining, token);
            }
        }
        finally
        {
            SpeechAnalysis.Changed -= SignalAudioActivity;
            SetSpeechStreamDemand(false, false);
            Interlocked.Exchange(ref _speech, null)?.Dispose();
            _audio.AudioSessionCreated -= OnStreamCreated;
            _audio.AudioSessionLifecycleChanged -= OnStreamChanged;
            Volatile.Write(ref _activitySignal, null);
            Interlocked.Exchange(ref _playbackSignals, null)?.Dispose();
            await monitor.StopAsync();
            lock (Sync) _activityRunning = false;
            if (!token.IsCancellationRequested) EnsureAudioActivityMonitoring();
        }
    }

    private async Task<HashSet<int>> ReadActivityStreamsAsync(ApplicationTriggerMode mode, CancellationToken token)
    {
        try
        {
            return await ComThreadingHelper.RunOnCoreAudioThreadAsync(() => ReadActiveStreams(mode), token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex) { throw new RoutineActivityMonitor.RecheckUnavailableException(ex); }
    }

    internal async Task<RoutineProcessSnapshot?> GetCurrentActivityProcessAsync(AudioRoutine routine, int pid, CancellationToken token)
    {
        if (_audio == null || _stopping || AutomaticPaused) return null;
        var current = await ReadActivityStreamsAsync(routine.ApplicationTriggerMode, token).ConfigureAwait(false);
        if (!current.Contains(pid))
        {
            // A new stream can appear during a quiet tail without closing the gate.
            // Retry only when a matching signal is observed again.
            if (routine.PlaybackSignal != null) throw new RoutineActivityMonitor.SignalBelowThresholdException();
            return null;
        }
        if (ProcessSnapshots.TryCapture(pid) is not { IdentityUnavailable: false } snapshot)
            throw new RoutineActivityMonitor.RecheckUnavailableException();
        if (!RoutineApplicationRouting.IsRoutineAppDirectMatch(routine.TriggerAppPath, snapshot)) return null;
        if (routine.Speech != null)
        {
            if (PlaybackSignalMonitor.WouldModifySource(routine, snapshot, ProcessSnapshots)) return null;
            if (Volatile.Read(ref _speech)?.IsOpen(routine, pid, snapshot.StartTimeUtcTicks) != true)
                throw new RoutineActivityMonitor.SignalBelowThresholdException();
        }
        if (routine.PlaybackSignal is { } settings)
        {
            if (PlaybackSignalMonitor.WouldModifySource(routine, snapshot, ProcessSnapshots)) return null;
            if (Volatile.Read(ref _playbackSignals)?.IsAboveReleaseLevel(pid, settings, snapshot.StartTimeUtcTicks) != true)
                throw new RoutineActivityMonitor.SignalBelowThresholdException();
        }
        return snapshot;
    }

    private HashSet<int> ReadActiveStreams(ApplicationTriggerMode mode)
    {
        using MMDeviceCollection devices = mode == ApplicationTriggerMode.CaptureActive
            ? _audio!.GetActiveCaptureDevices() : _audio!.GetActivePlaybackDevices();
        return ActiveStreamPids(devices);
    }

    internal static HashSet<int> ActiveStreamPids(MMDeviceCollection devices)
    {
        HashSet<int> result = [];
        int deviceCount = devices.Count;
        for (int endpoint = 0; endpoint < deviceCount; endpoint++)
        {
            using MMDevice device = devices[endpoint];
            using AudioSessionManager manager = device.AudioSessionManager;
            using SessionCollection sessions = manager.Sessions;
            int sessionCount = sessions.Count;
            for (int index = 0; index < sessionCount; index++)
            {
                using AudioSessionControl control = sessions[index];
                if (RoutineStateReader.ActiveSessionProcessId(control) is int pid && pid > 0) result.Add(pid);
            }
        }
        return result;
    }
}

/// <summary>Owns transition detection only. The existing routine lifetime owns claims, audio and restoration.</summary>
internal sealed class RoutineActivityMonitor(
    Func<AudioRoutine, int, CancellationToken, Task> activate,
    Func<AudioRoutine, int, Task> deactivate,
    Func<AudioRoutine, int, bool> active,
    Action<Exception> report,
    Func<RoutineActivityMonitor.Key, RoutineActivityMonitor.Target, CancellationToken, Task<bool>>? resumeDucking = null,
    TimeProvider? timeProvider = null) : IDisposable
{
    internal sealed record Target(AudioRoutine Routine)
    {
        internal string Trigger { get; } = Routine.RuntimeTriggerKey;
        internal string Fingerprint { get; } = AppRoutineStatefulCoordinator.CreateRoutineConfigurationFingerprint(Routine);
        internal int ReleaseMilliseconds { get; } = RoutineTrigger.IsValidReleaseDelay(Routine.RuntimeTrigger.ReleaseDelaySeconds,
            Routine.TriggerKind, Routine.ApplicationTriggerMode, Routine.Speech != null || Routine.PlaybackSignal != null)
            ? Routine.RuntimeTrigger.ReleaseDelaySeconds * 1000 : 0;
        internal string? Executable { get; } =
            RoutineTriggerPathHelper.TryClassifyTriggerTarget(Routine.TriggerAppPath, out string path, out bool executable)
            && executable ? path : null;

        internal bool Matches(RoutineProcessSnapshot identity, string executable)
        {
            if (Routine.Speech != null)
                return identity.StartTimeUtcTicks != null && identity.ProcessId != Environment.ProcessId &&
                    string.Equals(Executable ?? Routine.TriggerAppPath, Executable == null ? identity.AppUserModelId : executable,
                        StringComparison.OrdinalIgnoreCase);
            return Executable != null
                ? RoutineTriggerPathHelper.IsNormalizedExecutableProcessMatch(executable, Executable)
                : RoutineApplicationRouting.IsRoutineAppDirectMatch(Routine.TriggerAppPath, identity);
        }
    }

    internal readonly record struct Key(string Trigger, int Pid);
    internal readonly record struct Observation(Target Target, long? Started, bool Known);
    // Only the final read before any actions run may request a retry. The next successful
    // observation retries outside the audio gate, and only if this same stream still matches.
    internal sealed class RecheckUnavailableException(Exception? inner = null)
        : Exception("Audio activity could not be verified before activation.", inner);
    internal sealed class SignalBelowThresholdException : Exception;

    private enum Outcome { Observed, RetryRecheck }
    private sealed record Entry(Target Target, CancellationTokenSource Cancellation, Task<Outcome> Pending, long Generation)
    {
        internal long? Started { get; set; }
        internal long? InactiveSince { get; set; }
    }
    private readonly Dictionary<Key, Entry> _observed = [];
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
    private (long Start, int Delay)? _nextRelease;

    // Share one discovery wake-up across all streams. A timeout requests a new
    // scan rather than applying a release against an old, possibly stale snapshot.
    internal int ReleaseDueInMilliseconds => _nextRelease is { } due
        ? Remaining(due.Start, due.Delay) : int.MaxValue;

    internal void DeferReleaseUntilDiscovery() => _nextRelease = null;

    private int Remaining(long start, int delay) =>
        (int)Math.Max(0, Math.Ceiling(delay - _clock.GetElapsedTime(start).TotalMilliseconds));

    // Called by the observation loop before reconciliation, never by the activation task.
    internal bool IsPending(AudioRoutine routine, int pid) =>
        _observed.TryGetValue(new(routine.RuntimeTriggerKey, pid), out var entry) && !entry.Pending.IsCompleted;

    internal sealed record ScanResult(
        HashSet<(ApplicationTriggerMode Mode, int Pid)> Streams,
        HashSet<(string Trigger, string Fingerprint)>? Unreadable,
        string? Failure,
        HashSet<string>? Removed = null);

    internal static ScanResult Scan(Target[] targets, Func<ApplicationTriggerMode, HashSet<int>> read)
    {
        HashSet<(ApplicationTriggerMode, int)> streams = [];
        HashSet<(string, string)>? unreadable = null;
        string? failure = null;
        if (Array.Exists(targets, static target => target.Routine.ApplicationTriggerMode == ApplicationTriggerMode.CaptureActive ||
            target.Routine.Speech?.RequireAppCapture == true)) ScanMode(ApplicationTriggerMode.CaptureActive);
        // Skip all render endpoint and process inspection when only restricted
        // triggers are configured and nothing is recording.
        foreach (var target in targets)
        {
            if (target.Routine.ApplicationTriggerMode != ApplicationTriggerMode.PlaybackActive ||
                target.Routine.Speech?.Source == SpeechSource.Microphone ||
                streams.Count == 0 && target.Routine.Speech?.RequireAppCapture == true) continue;
            ScanMode(ApplicationTriggerMode.PlaybackActive);
            break;
        }
        return new(streams, unreadable, failure);

        void ScanMode(ApplicationTriggerMode mode)
        {
            try
            {
                foreach (int pid in read(mode)) streams.Add((mode, pid));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // An unreadable capture device must not delay playback transitions or vice versa.
                // Preserve existing edges only for triggers that are still configured unchanged.
                failure ??= $"mode={mode} error={ex.GetType().Name}";
                unreadable ??= [];
                foreach (var target in targets)
                    if (target.Routine.ApplicationTriggerMode == mode)
                        unreadable.Add((target.Trigger, target.Fingerprint));
            }
        }
    }

    internal Dictionary<Key, Observation> Observe(Target[] targets, HashSet<(ApplicationTriggerMode Mode, int Pid)> streams,
        IRoutineProcessSnapshotProvider provider, HashSet<string>? capturing = null)
    {
        Dictionary<Key, Observation> matches = [with(_observed.Count)];
        var options = Array.Exists(targets, static t => t.Executable == null && t.Routine.Speech?.Source != SpeechSource.Microphone)
            ? RoutineProcessSnapshotCaptureOptions.IncludeAppUserModelId : RoutineProcessSnapshotCaptureOptions.None;
        foreach (var (mode, pid) in streams)
        {
            // A call often has both capture and playback. Use a single process identity for
            // both directions, scoped to this scan so PID reuse is still detected next time.
            bool duplex = mode == ApplicationTriggerMode.CaptureActive
                ? streams.Contains((ApplicationTriggerMode.PlaybackActive, pid))
                : streams.Contains((ApplicationTriggerMode.CaptureActive, pid));
            if (duplex && mode == ApplicationTriggerMode.PlaybackActive) continue;
            var identity = provider.TryCapture(pid, options);
            bool known = identity is { IdentityUnavailable: false };
            string executable = known ? RoutineTriggerPathHelper.NormalizeExecutablePath(identity!.Value.ExecutablePath) : string.Empty;
            foreach (var target in targets)
            {
                if (target.Routine.Speech?.Source == SpeechSource.Microphone) continue;
                bool checkCapture = mode == ApplicationTriggerMode.CaptureActive && target.Routine.Speech?.RequireAppCapture == true;
                if (!duplex && !checkCapture && mode != target.Routine.ApplicationTriggerMode) continue;
                // A transient access failure cannot start a new activation. Keep the old edge while
                // the same PID still streams, unless process start time proves that it was reused.
                var key = new Key(target.Trigger, pid);
                if (!known)
                {
                    if (!_observed.ContainsKey(key)) continue;
                }
                else if (!target.Matches(identity!.Value, executable)) continue;
                if (checkCapture)
                {
                    // A capture-only PID satisfies the restriction but must never
                    // become a playback loopback source.
                    if (known) capturing?.Add(target.Trigger);
                    if (!duplex) continue;
                }
                matches[key] = new(target, identity?.StartTimeUtcTicks, known);
            }
        }
        return matches;
    }

    internal async Task ReconcileAsync(Dictionary<Key, Observation> matches, bool paused, long generation, CancellationToken token,
        IReadOnlySet<(string Trigger, string Fingerprint)>? unreadable = null, bool freshScan = true,
        IReadOnlySet<string>? removed = null)
    {
        if (freshScan) _nextRelease = null;
        foreach (var (key, entry) in _observed.ToArray())
        {
            if (unreadable?.Contains((key.Trigger, entry.Target.Fingerprint)) == true) continue;
            bool retry = entry.Pending.IsCompletedSuccessfully && entry.Pending.Result == Outcome.RetryRecheck;
            if (matches.TryGetValue(key, out var match) && match.Target.Fingerprint == entry.Target.Fingerprint &&
                (entry.Started == null || match.Started == null || entry.Started == match.Started))
            {
                // Start time can become available after the first observation. Remember it for PID reuse.
                entry.Started ??= match.Started;
                entry.InactiveSince = null;
                if (!match.Known || (!retry && entry.Generation == generation)) continue;
                if (active(entry.Target.Routine, key.Pid))
                {
                    if (!paused && entry.Generation != generation) _observed[key] = entry with { Generation = generation };
                    continue;
                }
            }
            else if (!paused && entry.Generation == generation && entry.Target.ReleaseMilliseconds > 0
                && !matches.ContainsKey(key) && removed?.Contains(key.Trigger) != true && active(entry.Target.Routine, key.Pid))
            {
                // Meter frames can reconcile the same snapshot many times. Only
                // a successful discovery can confirm that a stream is still gone.
                if (!freshScan) continue;
                long start = entry.InactiveSince ??= _clock.GetTimestamp();
                int delay = entry.Target.ReleaseMilliseconds;
                int remaining = Remaining(start, delay);
                if (remaining > 0)
                {
                    if (remaining < ReleaseDueInMilliseconds) _nextRelease = (start, delay);
                    continue;
                }
            }
            if (!paused && entry.Generation == generation && (entry.Target.Routine.Speech != null || entry.Target.Routine.PlaybackSignal != null) &&
                !matches.ContainsKey(key) && resumeDucking != null && active(entry.Target.Routine, key.Pid) &&
                await resumeDucking(key, entry.Target, token))
            {
                // Keep the same activation and original baseline. A fresh observation
                // will release it if the source went quiet again during the attack.
                matches[key] = new(entry.Target, entry.Started, true);
                continue;
            }
            _observed.Remove(key);
            using var cancellation = entry.Cancellation;
            await cancellation.CancelAsync();
            await entry.Pending;
            if (active(entry.Target.Routine, key.Pid)) await deactivate(entry.Target.Routine, key.Pid);
        }
        if (paused) return;
        foreach (var (key, match) in matches)
        {
            token.ThrowIfCancellationRequested();
            if (!match.Known || _observed.ContainsKey(key)) continue;
            var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
            // Continue observing during an activation delay so a short-lived stream can cancel it.
            _observed.Add(key, new(match.Target, cancellation, ActivateAsync(match.Target.Routine, key.Pid, cancellation.Token), generation)
            { Started = match.Started });
        }
    }

    private async Task<Outcome> ActivateAsync(AudioRoutine routine, int pid, CancellationToken token)
    {
        try { await activate(routine, pid, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (SignalBelowThresholdException) { return Outcome.RetryRecheck; }
        catch (RecheckUnavailableException ex)
        {
            report(ex.InnerException ?? ex);
            return Outcome.RetryRecheck;
        }
        catch (Exception ex) { report(ex); }
        return Outcome.Observed;
    }

    internal async Task StopAsync()
    {
        foreach (var entry in _observed.Values) await entry.Cancellation.CancelAsync();
        await Task.WhenAll(_observed.Values.Select(entry => entry.Pending));
    }

    public void Dispose()
    {
        foreach (var entry in _observed.Values)
        {
            entry.Cancellation.Cancel();
            entry.Cancellation.Dispose();
        }
        _observed.Clear();
    }
}
