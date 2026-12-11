using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Input;
using AudioPilot.Logging;
using NAudio.CoreAudioApi;

namespace AudioPilot.Services.Audio;

internal interface IMicrophoneMuteLease : IDisposable
{
    bool Apply(bool muted, bool enforce = false, bool rollbackOnFailure = false);
    bool Restore();
    bool Refresh();
    bool? ReadMuteState();
}

internal readonly record struct MicrophoneHoldFeedback(string Title, string Message, bool? Muted = null, bool MuteUnverified = false);

/// <summary>Serializes microphone holds and an optional persistent push-to-talk mode on captured endpoints.</summary>
internal sealed class MicrophoneHoldService(Logger logger, Action<MicrophoneHoldFeedback> feedback,
    Func<IMicrophoneMuteLease>? capture = null, Func<SemaphoreSlim, int, Task<bool>>? waitForSignalAsync = null,
    MicrophoneHoldRecoveryStore? recoveryStore = null) : IAsyncDisposable
{
    private readonly Lock _sync = new();
    private readonly Dictionary<bool, Func<bool>> _holds = [];
    private readonly Dictionary<bool, Func<bool>> _cancelledHolds = [];
    private readonly SemaphoreSlim _signal = new(0, 1);
    private Task? _operation;
    private bool _enabled;
    private int _leaseActive;
    private bool _disposed;
    private int _signalDisposed;
    private bool _abandonRestore;
    private long _revision;
    private long _probeRevision;
    private long _requestVersion;
    private bool _faulted;
    private bool _waitingForEndpointRecovery;
    private long _endpointChangeVersion;
    private bool? _mutePreference;
    private bool _updateSuspended;

    internal IDisposable? TrySuspendIdleForUpdate()
    {
        lock (_sync)
        {
            if (_disposed || _updateSuspended || _enabled || _holds.Count > 0 || Volatile.Read(ref _leaseActive) != 0) return null;
            _updateSuspended = true;
            return new UpdateSuspension(this);
        }
    }

    private sealed class UpdateSuspension(MicrophoneHoldService owner) : IDisposable
    {
        private int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (owner._sync) owner._updateSuspended = false;
        }
    }

    internal bool IsControlling
    {
        get { lock (_sync) return (!_disposed && (_enabled || _holds.Count > 0)) || Volatile.Read(ref _leaseActive) != 0; }
    }

    internal bool IsPushToTalkEnabled
    {
        get { lock (_sync) return !_disposed && _enabled; }
    }

    internal bool IsMuteUnverified
    {
        get { lock (_sync) return !_disposed && _faulted; }
    }

    public void SetPushToTalkEnabled(bool enabled)
    {
        lock (_sync)
        {
            if (_disposed || _updateSuspended || (_enabled == enabled && !_faulted)) return;
            _enabled = enabled;
            _revision++;
            _requestVersion++;
            CancelHolds();
            WakeUnderLock();
        }
    }

    public void Begin(bool muted, Func<bool> held)
    {
        lock (_sync)
        {
            if (_disposed || _updateSuspended || (!muted && !_enabled) || !held()) return;
            if (_cancelledHolds.TryGetValue(muted, out var cancelled) && cancelled()) return;
            _cancelledHolds.Remove(muted);
            _holds[muted] = held;
            _requestVersion++;
            WakeUnderLock();
        }
    }

    public void Cancel(bool abandonRestoration = false, bool? mutePreference = null)
    {
        lock (_sync)
        {
            if (_disposed) return;
            CancelHolds();
            _requestVersion++;
            if (_enabled && mutePreference.HasValue) _mutePreference = mutePreference;
            _abandonRestore |= abandonRestoration && !_enabled;
            if (_operation != null) WakeUnderLock();
        }
    }

    public void NotifyInputReleased()
    {
        lock (_sync)
        {
            if (_disposed || (_holds.Count == 0 && _operation == null)) return;
            if (_signal.CurrentCount == 0) _signal.Release();
        }
    }

    public void RefreshEndpoints()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _revision++;
            _requestVersion++;
            CancelHolds();
            if (_operation != null || _enabled) WakeUnderLock();
        }
    }

    /// <summary>Re-probes default capture endpoints on generic device-state churn without interrupting active holds if capture endpoints did not change.</summary>
    public void RefreshEndpointsIfChanged()
    {
        lock (_sync)
        {
            if (_disposed) return;
            if (_operation == null && !_enabled && _holds.Count == 0) return;
            _probeRevision++;
            WakeUnderLock();
        }
    }

    private void CancelHolds()
    {
        foreach (var hold in _holds) _cancelledHolds[hold.Key] = hold.Value;
        _holds.Clear();
    }

    private void WakeUnderLock()
    {
        if (_signal.CurrentCount == 0) _signal.Release();
        _operation ??= Task.Run(RunAsync);
    }

    internal void OnEndpointChanged()
    {
        lock (_sync)
        {
            if (_disposed || !_enabled) return;
            _endpointChangeVersion++;
            if (!_faulted || _waitingForEndpointRecovery) WakeUnderLock();
        }
    }

    private async Task RunAsync()
    {
        IMicrophoneMuteLease? lease = null;
        bool leaseMode = false;
        bool? previous = null;
        long leaseRevision = -1;
        long leaseProbeRevision = 0;
        bool signalled = true;
        int consecutiveFailures = 0;
        long lastRequestVersion = -1;
        while (true)
        {
            bool enabled;
            bool disposed;
            bool held;
            bool muted;
            long revision;
            long probeRevision;
            long requestVersion;
            long endpointChangeVersion;
            lock (_sync)
            {
                if (_holds.TryGetValue(false, out var talkHeld) && !talkHeld()) _holds.Remove(false);
                if (_holds.TryGetValue(true, out var muteHeld) && !muteHeld()) _holds.Remove(true);
                enabled = _enabled;
                disposed = _disposed;
                held = _holds.Count > 0;
                muted = _holds.ContainsKey(true) || !_holds.ContainsKey(false);
                revision = _revision;
                probeRevision = _probeRevision;
                requestVersion = _requestVersion;
                endpointChangeVersion = _endpointChangeVersion;
                _waitingForEndpointRecovery = false;
            }
            if (requestVersion != lastRequestVersion) consecutiveFailures = 0;
            lastRequestVersion = requestVersion;
            int waitMilliseconds = held ? 16 : Timeout.Infinite;
            try
            {
                bool transferLease;
                lock (_sync) transferLease = enabled && _enabled && !_disposed && !_abandonRestore;
                if (lease != null && !leaseMode && transferLease)
                {
                    leaseMode = true;
                    previous = null;
                }
                if (lease != null && (disposed || leaseMode != enabled || (leaseRevision != revision && !enabled) || (!enabled && !held)))
                {
                    bool restore = false;
                    var closing = lease;
                    lease = null;
                    bool wasApplied = previous.HasValue;
                    bool? restoredMute = ComThreadingHelper.RunOnCoreAudioThread(() =>
                    {
                        try
                        {
                            bool? preference;
                            lock (_sync)
                            {
                                restore = !_abandonRestore;
                                _abandonRestore = false;
                                preference = leaseMode ? _mutePreference : null;
                                _mutePreference = null;
                            }
                            if (!restore) return null;
                            bool restored = preference.HasValue ? closing.Apply(preference.Value, enforce: true) : closing.Restore();
                            if (!restored) throw new InvalidOperationException("Microphone state restoration failed.");
                            return closing.ReadMuteState();
                        }
                        finally { try { closing.Dispose(); } finally { Volatile.Write(ref _leaseActive, 0); } }
                    });
                    previous = null;
                    if (!disposed && wasApplied && restore)
                        Report(leaseMode ? "Push-to-talk off" : "Hold-to-mute released",
                            restoredMute switch { true => "Microphone muted", false => "Microphone live", _ => "Previous microphone state restored" }, restoredMute);
                }
                if (disposed) return;
                if (!enabled && lease == null)
                {
                    lock (_sync) { if (_requestVersion == requestVersion) _mutePreference = null; }
                }
                if (enabled || held)
                {
                    if (lease == null)
                    {
                        lock (_sync) { if (_requestVersion == requestVersion) _abandonRestore = false; }
                        lease = ComThreadingHelper.RunOnCoreAudioThread(() => capture != null ? capture() : EndpointMicrophoneMuteLease.Capture(logger, OnEndpointChanged, recoveryStore));
                        Volatile.Write(ref _leaseActive, 1);
                        leaseMode = enabled;
                        leaseRevision = revision;
                        leaseProbeRevision = probeRevision;
                        previous = null;
                    }
                    else if (leaseRevision != revision)
                    {
                        _ = ComThreadingHelper.RunOnCoreAudioThread(lease.Refresh);
                        leaseRevision = revision;
                        leaseProbeRevision = probeRevision;
                        previous = null;
                    }
                    else if (leaseProbeRevision != probeRevision)
                    {
                        bool endpointsChanged = ComThreadingHelper.RunOnCoreAudioThread(lease.Refresh);
                        leaseProbeRevision = probeRevision;
                        if (endpointsChanged)
                        {
                            lock (_sync)
                            {
                                CancelHolds();
                                _requestVersion++;
                            }
                            previous = null;
                            continue;
                        }
                        if (previous == muted)
                        {
                            signalled = false;
                        }
                    }
                    if (previous != muted || (enabled && signalled))
                    {
                        bool? appliedMute = ComThreadingHelper.RunOnCoreAudioThread<bool?>(() =>
                        {
                            lock (_sync)
                            {
                                if (_disposed || _requestVersion != requestVersion || _enabled != enabled) return null;
                                bool talk = _holds.TryGetValue(false, out var talkInput) && talkInput();
                                bool mute = _holds.TryGetValue(true, out var muteInput) && muteInput();
                                if (!enabled && !mute) return null;
                                muted = mute || !talk;
                            }
                            if (!lease.Apply(muted, enforce: enabled, rollbackOnFailure: !muted))
                                throw new InvalidOperationException("Microphone hold was interrupted or no endpoint is available.");
                            return muted;
                        });
                        if (appliedMute.HasValue)
                        {
                            lock (_sync)
                            {
                                _faulted = false;
                                _waitingForEndpointRecovery = false;
                            }
                            consecutiveFailures = 0;
                            if (previous != appliedMute)
                                Report(enabled ? "Push-to-talk" : "Hold-to-mute", appliedMute.Value ? "Microphone muted" : "Microphone live", appliedMute);
                            previous = appliedMute;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                lock (_sync) _faulted = true;
                logger.Warning("MicrophoneHold", "microphone-hold-failed", nameof(RunAsync), ex);
                if (consecutiveFailures == 0)
                    Report("Microphone control unavailable", "Mute state unverified. Check your microphone.", muteUnverified: true);
                if (lease != null && !leaseMode)
                {
                    var failedLease = lease;
                    lease = null;
                    try
                    {
                        ComThreadingHelper.RunOnCoreAudioThread(() =>
                        {
                            try
                            {
                                bool restore;
                                lock (_sync) { restore = !_abandonRestore; _abandonRestore = false; }
                                if (restore) _ = failedLease.Restore();
                            }
                            finally { try { failedLease.Dispose(); } finally { Volatile.Write(ref _leaseActive, 0); } }
                        });
                    }
                    catch (Exception cleanupError) { logger.Warning("MicrophoneHold", "microphone-hold-cleanup-failed", nameof(RunAsync), cleanupError); }
                }
                previous = null;
                leaseRevision = -1;
                consecutiveFailures++;
                lock (_sync)
                {
                    if (_requestVersion == requestVersion)
                    {
                        CancelHolds();
                        while (_signal.Wait(0)) { }
                    }
                    if (_disposed && lease == null) return;
                    if (_disposed || _requestVersion != requestVersion) continue;
                    bool endpointChanged = _endpointChangeVersion != endpointChangeVersion;
                    _waitingForEndpointRecovery = _enabled && consecutiveFailures > 3 && !endpointChanged;
                    waitMilliseconds = !_enabled ? Timeout.Infinite
                        : consecutiveFailures <= 3 ? 100 << (consecutiveFailures - 1)
                        : endpointChanged ? 100 : Timeout.Infinite;
                }
            }
            var wait = waitForSignalAsync?.Invoke(_signal, waitMilliseconds) ?? _signal.WaitAsync(waitMilliseconds, CancellationToken.None);
            signalled = await wait.ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task? operation;
        lock (_sync)
        {
            bool firstRequest = !_disposed;
            _disposed = true;
            _requestVersion++;
            CancelHolds();
            operation = _operation;
            if (firstRequest && operation != null && _signal.CurrentCount == 0) _signal.Release();
        }
        if (operation != null) await operation.ConfigureAwait(false);
        recoveryStore?.FlushPending();
        if (Interlocked.Exchange(ref _signalDisposed, 1) == 0) _signal.Dispose();
    }

    private void Report(string title, string message, bool? muted = null, bool muteUnverified = false)
    {
        try { feedback(new(title, message, muted, muteUnverified)); }
        catch (Exception ex) { logger.Warning("MicrophoneHold", "microphone-hold-feedback-failed", nameof(Report), ex); }
    }

    internal static bool IsHoldable(HotkeyMainInput input) =>
        input.Kind is HotkeyMainInputKind.MouseButton or HotkeyMainInputKind.Gamepad or HotkeyMainInputKind.Midi ||
        (input.Kind == HotkeyMainInputKind.Keyboard && input.Key is not (Key.Pause or Key.PrintScreen));
}
internal sealed class EndpointMicrophoneMuteLease : IMicrophoneMuteLease
{
    internal abstract class Endpoint(string id, MicrophoneMuteOwnership ownership) : IDisposable
    {
        public string Id { get; } = id;
        public MicrophoneMuteOwnership Ownership { get; } = ownership;
        public bool Faulted;
        public abstract bool Mute { get; set; }
        public abstract void Dispose();
    }

    private sealed class NativeEndpoint(string id, MicrophoneMuteOwnership ownership, MMDevice device, AudioEndpointVolume volume)
        : Endpoint(id, ownership)
    {
        public AudioEndpointVolumeNotificationDelegate? Notification;
        public override bool Mute { get => volume.Mute; set => volume.Mute = value; }

        public override void Dispose()
        {
            try
            {
                try { if (Notification != null) volume.OnVolumeNotification -= Notification; }
                finally { volume.Dispose(); }
            }
            finally { device.Dispose(); }
        }
    }
    private readonly List<Endpoint> _endpoints = [];
    private readonly Logger _logger;
    private readonly Action? _changed;
    private readonly MicrophoneHoldRecoveryStore? _recoveryStore;
    private bool _touchedRecoveryStore;
    private bool _restoreFailed;
    private EndpointMicrophoneMuteLease(Logger logger, Action? changed, MicrophoneHoldRecoveryStore? recoveryStore)
    {
        _logger = logger;
        _changed = changed;
        _recoveryStore = recoveryStore;
    }

    public static EndpointMicrophoneMuteLease Capture(Logger logger, Action? changed = null, MicrophoneHoldRecoveryStore? recoveryStore = null)
    {
        var lease = new EndpointMicrophoneMuteLease(logger, changed, recoveryStore);
        try
        {
            lease.Refresh();
            return lease;
        }
        catch { lease.Dispose(); throw; }
    }

    public bool Refresh()
    {
        _ = ComThreadingHelper.TryGetWorkerDeviceEnumerator(out MMDeviceEnumerator? workerEnumerator);
        MMDeviceEnumerator? ownedEnumerator = workerEnumerator == null ? new MMDeviceEnumerator() : null;
        MMDeviceEnumerator enumerator = workerEnumerator ?? ownedEnumerator!;
        bool changed = false;
        try
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Role role in new[] { Role.Console, Role.Multimedia, Role.Communications })
            {
                MMDevice? device = null;
                AudioEndpointVolume? volume = null;
                try
                {
                    device = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, role);
                    string id = device.ID;
                    if (!seen.Add(id)) continue;
                    int existingIndex = _endpoints.FindIndex(endpoint => string.Equals(endpoint.Id, id, StringComparison.OrdinalIgnoreCase));
                    Endpoint? existing = existingIndex >= 0 ? _endpoints[existingIndex] : null;
                    if (existing is { Faulted: false }) continue;
                    volume = device.AudioEndpointVolume;
                    bool muted = volume.Mute;
                    if (_logger.IsEnabled(LogLevel.Trace))
                    {
                        _logger.Trace("MicrophoneHold", $"microphone-hold-capture | endpoint={LogPrivacy.Id(id)} original={muted}");
                    }
                    var endpoint = new NativeEndpoint(id, existing?.Ownership ?? new MicrophoneMuteOwnership(muted), device, volume);
                    volume.NotificationGuid = endpoint.Ownership.Context;
                    endpoint.Notification = data =>
                    {
                        endpoint.Ownership.Observe(data.EventContext, data.Muted);
                        if (data.EventContext != endpoint.Ownership.Context) _changed?.Invoke();
                    };
                    volume.OnVolumeNotification += endpoint.Notification;
                    if (existing != null)
                    {
                        _endpoints[existingIndex] = endpoint;
                        try { existing.Dispose(); }
                        catch (Exception ex) { _logger.Debug("MicrophoneHold", $"microphone-hold-old-endpoint-dispose-failed | hresult=0x{ex.HResult:X8}"); }
                    }
                    else _endpoints.Add(endpoint);
                    changed = true;
                    volume = null;
                    device = null;
                }
                catch (COMException ex) when (ex.HResult == unchecked((int)0x80070490)) { }
                finally
                {
                    try { volume?.Dispose(); }
                    finally { device?.Dispose(); }
                }
            }
            for (int index = _endpoints.Count - 1; index >= 0; index--)
            {
                var endpoint = _endpoints[index];
                if (seen.Contains(endpoint.Id)) continue;
                changed = true;
                try
                {
                    if (endpoint.Ownership.ShouldRestore(endpoint.Mute)) endpoint.Mute = endpoint.Ownership.Original;
                }
                catch (Exception ex)
                {
                    if (endpoint.Ownership.Changed) _restoreFailed = true;
                    _logger.Debug("MicrophoneHold", $"microphone-hold-endpoint-removed | hresult=0x{ex.HResult:X8}");
                }
                finally
                {
                    _endpoints.RemoveAt(index);
                    try { endpoint.Dispose(); }
                    catch (Exception ex) { _logger.Debug("MicrophoneHold", $"microphone-hold-removed-endpoint-dispose-failed | hresult=0x{ex.HResult:X8}"); }
                }
            }
            return changed;
        }
        finally
        {
            ownedEnumerator?.Dispose();
        }
    }

    public bool Apply(bool muted, bool enforce = false, bool rollbackOnFailure = false)
    {
        bool applied = ApplyToEndpoints(_endpoints, muted, enforce, rollbackOnFailure, _logger);
        if (!applied && enforce)
        {
            _restoreFailed = true;
        }
        else if (applied)
        {
            _restoreFailed = false;
        }

        if (_recoveryStore != null)
        {
            _touchedRecoveryStore = true;
            _recoveryStore.SyncEndpoints(_endpoints, _logger);
        }
        return applied;
    }

    internal static bool ApplyToEndpoints(IReadOnlyList<Endpoint> endpoints, bool muted, bool enforce, bool rollbackOnFailure, Logger logger)
    {
        if (endpoints.Count == 0) return false;
        List<(Endpoint Endpoint, int ExternalMuteRevision)>? opened = null;
        bool success = true;
        for (int index = 0; index < endpoints.Count; index++)
        {
            Endpoint endpoint = endpoints[index];
            try
            {
                int externalMuteRevision = endpoint.Ownership.ExternalMuteRevision;
                bool current = endpoint.Mute;
                if (endpoint.Ownership.TryPrepareWrite(current, enforce))
                {
                    if (current != muted) endpoint.Mute = muted;
                    endpoint.Ownership.ConfirmApplied(muted);
                    endpoint.Faulted = false;
                    if (rollbackOnFailure && current && !muted)
                        (opened ??= []).Add((endpoint, externalMuteRevision));
                }
                else success = false;
            }
            catch (Exception ex)
            {
                success = false;
                endpoint.Faulted = true;
                logger.Warning("MicrophoneHold", $"microphone-endpoint-mute-failed | endpoint={LogPrivacy.Id(endpoint.Id)} muted={muted}", nameof(Apply), ex);
            }
            if (!success && rollbackOnFailure) break;
        }

        if (!success && opened != null)
        {
            // Roll back only microphones this attempt opened and still owns.
            foreach (var (endpoint, externalMuteRevision) in opened)
            {
                try
                {
                    bool current = endpoint.Mute;
                    if (current || endpoint.Ownership.ExternalMuteRevision != externalMuteRevision)
                    {
                        endpoint.Ownership.Relinquish();
                        continue;
                    }
                    if (!endpoint.Ownership.ShouldRestore(current)) continue;
                    endpoint.Mute = true;
                    endpoint.Ownership.ConfirmApplied(true);
                }
                catch (Exception ex)
                {
                    endpoint.Faulted = true;
                    logger.Warning("MicrophoneHold", $"microphone-endpoint-remute-failed | endpoint={LogPrivacy.Id(endpoint.Id)}", nameof(Apply), ex);
                }
            }
        }
        return success;
    }

    public bool Restore()
    {
        bool success = true;
        if (_endpoints.Any(static endpoint => endpoint.Faulted))
        {
            try { Refresh(); }
            catch (Exception ex)
            {
                success = false;
                _logger.Warning("MicrophoneHold", "microphone-restore-refresh-failed", nameof(Restore), ex);
            }
        }
        foreach (var endpoint in _endpoints)
        {
            if (!endpoint.Ownership.Changed) continue;
            try
            {
                bool current = endpoint.Mute;
                if (_logger.IsEnabled(LogLevel.Trace))
                {
                    _logger.Trace("MicrophoneHold", $"microphone-hold-restore | endpoint={LogPrivacy.Id(endpoint.Id)} original={endpoint.Ownership.Original} expected={endpoint.Ownership.Expected} current={current}");
                }
                if (endpoint.Ownership.ShouldRestore(current)) endpoint.Mute = endpoint.Ownership.Original;
            }
            catch (Exception ex)
            {
                success = false;
                _logger.Warning("MicrophoneHold", "microphone-endpoint-restore-failed", nameof(Restore), ex);
            }
        }
        _restoreFailed |= !success;
        if (!_restoreFailed && _touchedRecoveryStore)
        {
            _recoveryStore?.EnqueueClear(_logger);
            _touchedRecoveryStore = false;
        }

        return success;
    }

    public bool? ReadMuteState()
    {
        bool? muted = null;
        foreach (var endpoint in _endpoints)
        {
            bool current = endpoint.Mute;
            if (muted.HasValue && muted.Value != current) return null;
            muted = current;
        }
        return muted;
    }

    public void Dispose()
    {
        if (_touchedRecoveryStore && !_restoreFailed)
        {
            _recoveryStore?.EnqueueClear(_logger);
            _touchedRecoveryStore = false;
        }
        foreach (var endpoint in _endpoints)
        {
            try { endpoint.Dispose(); }
            catch (Exception ex) { _logger.Warning("MicrophoneHold", "microphone-endpoint-dispose-failed", nameof(Dispose), ex); }
        }
        _endpoints.Clear();
    }
}

/// <summary>
/// Persists a lightweight atomic crash-recovery marker while AudioPilot owns temporary microphone mute state
/// (Push-to-Talk or Hold-to-Mute) so a hard process termination does not leave the microphone permanently muted.
/// </summary>
internal sealed class MicrophoneHoldRecoveryStore(string filePath)
{
    internal const string FileName = "mic-hold-recovery.json";
    private readonly Lock _ioSync = new();
    private readonly Lock _queueSync = new();
    private string? _lastWrittenPayload;
    private bool _hasPending;
    private RecoverySnapshot? _pendingSnapshot;
    private Logger? _pendingLogger;
    private bool _workerScheduled;

    internal static MicrophoneHoldRecoveryStore Default { get; } =
        new(Path.Combine(AppDataPaths.GetLocalStateRoot(), FileName));

    internal sealed record RecoveryEndpointState(string Id, bool OriginalMuted);
    internal sealed record RecoverySnapshot(List<RecoveryEndpointState> Endpoints);

    internal void SyncEndpoints(IReadOnlyList<EndpointMicrophoneMuteLease.Endpoint> endpoints, Logger logger)
    {
        List<RecoveryEndpointState> owned = [];
        for (int i = 0; i < endpoints.Count; i++)
        {
            EndpointMicrophoneMuteLease.Endpoint endpoint = endpoints[i];
            if (endpoint.Ownership.Changed && endpoint.Ownership.Expected != endpoint.Ownership.Original)
            {
                owned.Add(new RecoveryEndpointState(endpoint.Id, endpoint.Ownership.Original));
            }
        }

        EnqueueBackground(owned.Count == 0 ? null : new RecoverySnapshot(owned), logger);
    }

    internal void EnqueueClear(Logger logger) => EnqueueBackground(null, logger);

    internal void FlushPending()
    {
        lock (_ioSync)
        {
            DrainPendingWhileHoldingIoLock();
        }
    }

    private void EnqueueBackground(RecoverySnapshot? snapshot, Logger logger)
    {
        bool schedule = false;
        lock (_queueSync)
        {
            _hasPending = true;
            _pendingSnapshot = snapshot;
            _pendingLogger = logger;
            if (!_workerScheduled)
            {
                _workerScheduled = true;
                schedule = true;
            }
        }

        if (schedule)
        {
            ThreadPool.UnsafeQueueUserWorkItem(static store => store.DrainPendingOnBackground(), this, preferLocal: false);
        }
    }

    private void DrainPendingOnBackground()
    {
        // Always acquire _ioSync before _queueSync so FlushPending/Clear/TryReadAndDelete
        // can never observe an empty queue while a popped snapshot is still waiting to write.
        lock (_ioSync)
        {
            while (true)
            {
                RecoverySnapshot? snapshot;
                Logger? logger;
                lock (_queueSync)
                {
                    if (!_hasPending)
                    {
                        _workerScheduled = false;
                        return;
                    }

                    snapshot = _pendingSnapshot;
                    logger = _pendingLogger;
                    _hasPending = false;
                    _pendingSnapshot = null;
                    _pendingLogger = null;
                }

                ApplyPendingLocked(snapshot, logger!);
            }
        }
    }

    private void DrainPendingWhileHoldingIoLock()
    {
        while (true)
        {
            RecoverySnapshot? snapshot;
            Logger? logger;
            lock (_queueSync)
            {
                if (!_hasPending)
                {
                    return;
                }

                snapshot = _pendingSnapshot;
                logger = _pendingLogger;
                _hasPending = false;
                _pendingSnapshot = null;
                _pendingLogger = null;
            }

            ApplyPendingLocked(snapshot, logger!);
        }
    }

    private void ApplyPendingLocked(RecoverySnapshot? snapshot, Logger logger)
    {
        if (snapshot != null)
        {
            WriteSnapshotLocked(snapshot, logger);
        }
        else
        {
            ClearLocked(logger);
        }
    }

    internal void WriteSnapshot(RecoverySnapshot snapshot, Logger logger)
    {
        lock (_ioSync)
        {
            ClearPendingQueue();
            WriteSnapshotLocked(snapshot, logger);
        }
    }

    private void WriteSnapshotLocked(RecoverySnapshot snapshot, Logger logger)
    {
        try
        {
            string json = JsonSerializer.Serialize(snapshot);
            if (string.Equals(_lastWrittenPayload, json, StringComparison.Ordinal))
            {
                return;
            }

            string? directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string tempPath = $"{filePath}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, filePath, overwrite: true);
                _lastWrittenPayload = json;
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    try { File.Delete(tempPath); }
                    catch { }
                }
            }
        }
        catch (Exception ex)
        {
            logger.Debug("MicrophoneHold", () => $"microphone-hold-recovery-write-failed | error={ex.GetType().Name}");
        }
    }

    internal void Clear(Logger logger)
    {
        lock (_ioSync)
        {
            ClearPendingQueue();
            ClearLocked(logger);
        }
    }

    private void ClearLocked(Logger logger)
    {
        _lastWrittenPayload = null;
        try
        {
            if (File.Exists(filePath))
            {
                File.Delete(filePath);
            }
        }
        catch (Exception ex)
        {
            logger.Debug("MicrophoneHold", () => $"microphone-hold-recovery-clear-failed | error={ex.GetType().Name}");
        }
    }

    private void ClearPendingQueue()
    {
        lock (_queueSync)
        {
            _hasPending = false;
            _pendingSnapshot = null;
            _pendingLogger = null;
        }
    }

    internal RecoverySnapshot? TryReadAndDelete(Logger logger)
    {
        lock (_ioSync)
        {
            DrainPendingWhileHoldingIoLock();
            _lastWrittenPayload = null;
            if (!File.Exists(filePath))
            {
                return null;
            }

            RecoverySnapshot? snapshot = null;
            try
            {
                string json = File.ReadAllText(filePath);
                snapshot = JsonSerializer.Deserialize<RecoverySnapshot>(json);
            }
            catch (Exception ex)
            {
                logger.Warning("MicrophoneHold", () => $"microphone-hold-recovery-read-failed | error={ex.GetType().Name}", nameof(TryReadAndDelete), ex);
            }

            try { File.Delete(filePath); }
            catch (Exception ex) { logger.Debug("MicrophoneHold", () => $"microphone-hold-recovery-delete-failed | error={ex.GetType().Name}"); }

            return snapshot?.Endpoints is { Count: > 0 } ? snapshot : null;
        }
    }

    internal async Task<int> RecoverPendingAsync(Logger logger, CancellationToken cancellationToken = default)
    {
        RecoverySnapshot? snapshot = TryReadAndDelete(logger);
        if (snapshot == null)
        {
            return 0;
        }

        try
        {
            int restoredCount = await ComThreadingHelper.RunOnCoreAudioThreadAsync(
                () => RestoreSnapshotOnCoreAudioThread(snapshot, logger),
                cancellationToken).ConfigureAwait(false);
            if (restoredCount > 0)
            {
                logger.Info("MicrophoneHold", () => $"microphone-hold-crash-recovery-restored | endpoints={restoredCount}");
            }

            return restoredCount;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return 0;
        }
        catch (Exception ex)
        {
            logger.Warning("MicrophoneHold", "microphone-hold-crash-recovery-failed", nameof(RecoverPendingAsync), ex);
            return 0;
        }
    }

    internal int RecoverPending(Logger logger, Func<string, bool, bool>? restoreEndpoint = null)
    {
        RecoverySnapshot? snapshot = TryReadAndDelete(logger);
        if (snapshot == null)
        {
            return 0;
        }

        int restoredCount = 0;
        if (restoreEndpoint != null)
        {
            foreach (RecoveryEndpointState entry in snapshot.Endpoints)
            {
                if (!string.IsNullOrWhiteSpace(entry.Id) && restoreEndpoint(entry.Id, entry.OriginalMuted))
                {
                    restoredCount++;
                }
            }

            return restoredCount;
        }

        try
        {
            restoredCount = ComThreadingHelper.RunOnCoreAudioThread(() => RestoreSnapshotOnCoreAudioThread(snapshot, logger));
            if (restoredCount > 0)
            {
                logger.Info("MicrophoneHold", () => $"microphone-hold-crash-recovery-restored | endpoints={restoredCount}");
            }
        }
        catch (Exception ex)
        {
            logger.Warning("MicrophoneHold", "microphone-hold-crash-recovery-failed", nameof(RecoverPending), ex);
        }

        return restoredCount;
    }

    private static int RestoreSnapshotOnCoreAudioThread(RecoverySnapshot snapshot, Logger logger)
    {
        int count = 0;
        MMDeviceEnumerator? ownedEnumerator = null;
        try
        {
            MMDeviceEnumerator enumerator = ComThreadingHelper.TryGetWorkerDeviceEnumerator(out MMDeviceEnumerator? worker) && worker != null
                ? worker
                : (ownedEnumerator = new MMDeviceEnumerator());
            foreach (RecoveryEndpointState entry in snapshot.Endpoints)
            {
                if (string.IsNullOrWhiteSpace(entry.Id))
                {
                    continue;
                }

                try
                {
                    using MMDevice device = enumerator.GetDevice(entry.Id);
                    using AudioEndpointVolume volume = device.AudioEndpointVolume;
                    if (volume.Mute != entry.OriginalMuted)
                    {
                        volume.Mute = entry.OriginalMuted;
                        count++;
                    }
                }
                catch (Exception ex)
                {
                    ComThreadingHelper.ResetWorkerDeviceEnumeratorIfComFailure(ex);
                    logger.Debug("MicrophoneHold", () => $"microphone-hold-recovery-endpoint-skipped | endpoint={LogPrivacy.Id(entry.Id)} error={ex.GetType().Name}");
                }
            }
        }
        finally
        {
            ownedEnumerator?.Dispose();
        }

        return count;
    }
}

/// <summary>Tracks temporary mute ownership without confusing unrelated volume notifications with a new mute choice.</summary>
internal sealed class MicrophoneMuteOwnership(bool original)
{
    private int _invalidated;
    private int _externalMuteRevision;
    private volatile bool _enforcing;
    private volatile bool _expected = original;
    private int _observedMute = original ? 1 : 0;
    internal Guid Context { get; } = Guid.NewGuid();
    internal bool Original { get; private set; } = original;
    internal bool Expected => _expected;
    internal bool Changed { get; private set; }
    internal int ExternalMuteRevision => Volatile.Read(ref _externalMuteRevision);

    internal void Observe(Guid context, bool muted)
    {
        bool previouslyObserved = Interlocked.Exchange(ref _observedMute, muted ? 1 : 0) != 0;
        if (context != Context && muted != previouslyObserved)
        {
            Interlocked.Increment(ref _externalMuteRevision);
            // A queued notification for the captured baseline is not a new external mute transition.
            if (!_enforcing && muted != _expected) Relinquish();
        }
    }

    internal void Relinquish() => Interlocked.Exchange(ref _invalidated, 1);

    internal bool TryPrepareWrite(bool current, bool enforce)
    {
        bool invalidated = Volatile.Read(ref _invalidated) != 0;
        if (enforce && (!_enforcing || invalidated))
        {
            if (invalidated || current != _expected)
            {
                Original = current;
                _expected = current;
                Changed = false;
            }
            Interlocked.Exchange(ref _invalidated, 0);
        }
        if (!enforce && (Volatile.Read(ref _invalidated) != 0 || current != _expected)) return false;
        _enforcing = enforce;
        return true;
    }

    internal void ConfirmApplied(bool muted)
    {
        _expected = muted;
        Changed = true;
    }

    internal bool ShouldRestore(bool current) => Changed && Volatile.Read(ref _invalidated) == 0 && current == _expected;
}
