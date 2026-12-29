using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Input;
using AudioPilot.Logging;
using NAudio.CoreAudioApi;

namespace AudioPilot.Services.Audio;

internal enum MicrophoneMuteIntent { Temporary, PushToTalk, ExplicitPreference }

internal interface IMicrophoneMuteLease : IDisposable
{
    bool Apply(bool muted, MicrophoneMuteIntent intent);
    bool Restore();
    bool Refresh();
    bool? ReadMuteState();
}

internal readonly record struct MicrophoneHoldFeedback(string Title, string Message, bool? Muted = null, bool MuteUnverified = false);

/// <summary>Serializes microphone holds and an optional persistent push-to-talk mode on captured endpoints.</summary>
internal sealed class MicrophoneHoldService(Logger logger, Action<MicrophoneHoldFeedback> feedback,
    Func<IMicrophoneMuteLease>? capture = null, Func<SemaphoreSlim, int, Task<bool>>? waitForSignalAsync = null,
    MicrophoneHoldRecoveryStore? recoveryStore = null, Func<bool>? isDeafened = null) : IAsyncDisposable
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

    internal void OnDeafenChanged(bool enabled)
    {
        // Releasing Deafen is never an instruction to unmute after push-to-talk ends.
        if (enabled) Cancel(abandonRestoration: true);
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

    private int _endpointRefreshQueued;

    internal void OnEndpointChanged()
    {
        // Ownership is recorded synchronously. Never wait for the service lock on a native callback.
        if (Interlocked.Exchange(ref _endpointRefreshQueued, 1) == 0)
            ThreadPool.UnsafeQueueUserWorkItem(static owner => owner.ProcessEndpointChange(), this, preferLocal: false);
    }

    private void ProcessEndpointChange()
    {
        lock (_sync)
        {
            // Keep coalescing while this worker is waiting for the owner lock.
            Volatile.Write(ref _endpointRefreshQueued, 0);
            if (_disposed || !_enabled) return;
            _endpointChangeVersion++;
            if (!_faulted || _waitingForEndpointRecovery) WakeUnderLock();
        }
    }

    private async Task<T> RunLeaseWorkAsync<T>(Func<T> operation, bool talkOpen = false)
    {
        // Cancel only work still in the queue. Once the worker takes ownership it
        // always completes the task itself, so the fallback cannot race a native call.
        using var admission = talkOpen ? new CancellationTokenSource(150) : null;
        Task<T> work = ComThreadingHelper.RunOnCoreAudioThreadAsync(operation, admission?.Token ?? default);
        try { return await work.WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false); }
        catch (TimeoutException)
        {
            // A running driver call cannot be abandoned. Warn once and keep owning it.
            if (!work.IsCompleted) MarkMuteUnverified();
            return await work.ConfigureAwait(false);
        }
    }

    private void MarkMuteUnverified()
    {
        lock (_sync)
        {
            if (_faulted) return;
            _faulted = true;
        }
        Report("Microphone control unavailable", "Mute state unverified. Check your microphone.", muteUnverified: true);
    }

    private void TryRemute(IMicrophoneMuteLease lease)
    {
        try { _ = lease.Apply(true, MicrophoneMuteIntent.PushToTalk); }
        catch (Exception ex) { logger.Warning("MicrophoneHold", "microphone-hold-remute-failed", nameof(RunAsync), ex); }
    }

    private async Task RunAsync()
    {
        IMicrophoneMuteLease? lease = null;
        bool leaseMode = false;
        bool? previous = null;
        long leaseRevision = -1;
        long leaseProbeRevision = 0;
        long verifiedEndpointVersion = -1;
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
            if (requestVersion != lastRequestVersion)
            {
                consecutiveFailures = 0;
                verifiedEndpointVersion = -1;
            }
            lastRequestVersion = requestVersion;
            int waitMilliseconds = held ? 16 : Timeout.Infinite;
            bool remuteAttempted = false;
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
                    bool? restoredMute = null;
                    await ComThreadingHelper.RunCleanupOnCoreAudioOrThreadPoolAsync(() =>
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
                            if (!restore) return;
                            // Disabling push-to-talk (including shutdown) cannot reopen a deafened mic.
                            if (isDeafened?.Invoke() == true) preference = true;
                            bool restored = preference.HasValue ? closing.Apply(preference.Value, MicrophoneMuteIntent.ExplicitPreference) : closing.Restore();
                            if (!restored) throw new InvalidOperationException("Microphone state restoration failed.");
                            restoredMute = closing.ReadMuteState();
                        }
                        finally { try { closing.Dispose(); } finally { Volatile.Write(ref _leaseActive, 0); } }
                    }).ConfigureAwait(false);
                    previous = null;
                    if (restore && restoredMute.HasValue)
                    {
                        lock (_sync) _faulted = false;
                    }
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
                        // Await actual completion so shutdown cannot release a lease still in use.
                        lease = await RunLeaseWorkAsync(() =>
                            capture != null ? capture() : EndpointMicrophoneMuteLease.Capture(logger, OnEndpointChanged, recoveryStore)).ConfigureAwait(false);
                        Volatile.Write(ref _leaseActive, 1);
                        leaseMode = enabled;
                        leaseRevision = revision;
                        leaseProbeRevision = probeRevision;
                        previous = null;
                    }
                    else if (leaseRevision != revision)
                    {
                        _ = await RunLeaseWorkAsync(lease.Refresh, previous == false).ConfigureAwait(false);
                        leaseRevision = revision;
                        leaseProbeRevision = probeRevision;
                        // Refreshing endpoints does not mute a surviving open microphone.
                        // Keep the last applied state until the new write succeeds.
                        verifiedEndpointVersion = -1;
                    }
                    else if (leaseProbeRevision != probeRevision)
                    {
                        bool endpointsChanged = await RunLeaseWorkAsync(lease.Refresh, previous == false).ConfigureAwait(false);
                        leaseProbeRevision = probeRevision;
                        if (endpointsChanged)
                        {
                            lock (_sync)
                            {
                                CancelHolds();
                                _requestVersion++;
                            }
                            continue;
                        }
                        if (IsMuteUnverified) verifiedEndpointVersion = -1;
                    }
                    // A release signal can already have been handled by the in-flight
                    // write. A newer external change or control request still needs a read.
                    if (previous != muted || (enabled && verifiedEndpointVersion != endpointChangeVersion))
                    {
                        bool? appliedMute = await RunLeaseWorkAsync<bool?>(() =>
                        {
                            lock (_sync)
                            {
                                if (_disposed || _requestVersion != requestVersion || _enabled != enabled) return null;
                                bool talk = _holds.TryGetValue(false, out var talkInput) && talkInput();
                                bool mute = _holds.TryGetValue(true, out var muteInput) && muteInput();
                                if (!enabled && !mute) return null;
                                muted = mute || !talk;
                            }
                            bool mayBeOpen = enabled && (!muted || previous == false);
                            try
                            {
                                if (!lease.Apply(muted, enabled ? MicrophoneMuteIntent.PushToTalk : MicrophoneMuteIntent.Temporary))
                                    throw new InvalidOperationException("Microphone hold was interrupted or no endpoint is available.");
                                if (muted) return true;
                                // The press may have ended while Windows was opening the mic.
                                // Close it here, before any unrelated work can run.
                                lock (_sync)
                                    muted = _disposed || !_enabled || _requestVersion != requestVersion ||
                                        !_holds.TryGetValue(false, out var talkInput) || !talkInput();
                                if (muted && !lease.Apply(true, MicrophoneMuteIntent.PushToTalk))
                                    throw new InvalidOperationException("Microphone release could not be verified.");
                                return muted;
                            }
                            catch when (mayBeOpen)
                            {
                                // Windows may already have opened the endpoint. Attempt
                                // mute before returning this worker to the queue.
                                remuteAttempted = true;
                                TryRemute(lease);
                                throw;
                            }
                        }, previous == false).ConfigureAwait(false);
                        if (appliedMute.HasValue)
                        {
                            bool recovered;
                            lock (_sync)
                            {
                                recovered = _faulted;
                                _faulted = false;
                                _waitingForEndpointRecovery = false;
                            }
                            consecutiveFailures = 0;
                            verifiedEndpointVersion = endpointChangeVersion;
                            if (recovered || previous != appliedMute)
                                Report(enabled ? "Push-to-talk" : "Hold-to-mute", appliedMute.Value ? "Microphone muted" : "Microphone live", appliedMute);
                            previous = appliedMute;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                MarkMuteUnverified();
                // A release or refresh can fail before its callback starts. We have
                // awaited all worker calls and may now use the open lease exclusively.
                if (leaseMode && previous == false && !remuteAttempted && lease != null) TryRemute(lease);
                logger.Warning("MicrophoneHold", "microphone-hold-failed", nameof(RunAsync), ex);
                if (lease != null && !leaseMode)
                {
                    var failedLease = lease;
                    lease = null;
                    try
                    {
                        await ComThreadingHelper.RunCleanupOnCoreAudioOrThreadPoolAsync(() =>
                        {
                            try
                            {
                                bool restore;
                                lock (_sync) { restore = !_abandonRestore; _abandonRestore = false; }
                                if (restore && isDeafened?.Invoke() != true) _ = failedLease.Restore();
                            }
                            finally { try { failedLease.Dispose(); } finally { Volatile.Write(ref _leaseActive, 0); } }
                        }).ConfigureAwait(false);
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
            await wait.ConfigureAwait(false);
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

    public bool Apply(bool muted, MicrophoneMuteIntent intent)
    {
        bool pushToTalk = intent == MicrophoneMuteIntent.PushToTalk;
        bool enforce = intent != MicrophoneMuteIntent.Temporary;
        bool applied = ApplyToEndpoints(_endpoints, muted, enforce, rollbackOnFailure: pushToTalk && !muted, _logger);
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
            _recoveryStore.SyncEndpoints(_endpoints, _logger, pushToTalk);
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
/// so startup can re-mute a temporarily opened capture endpoint without ever clearing mute.
/// </summary>
internal sealed class MicrophoneHoldRecoveryStore(string filePath)
{
    internal const string FileName = Constants.AppConstants.Files.MicrophoneHoldRecoveryFileName;
    private readonly Lock _ioSync = new();
    private readonly Lock _queueSync = new();
    private RecoverySnapshot? _lastWritten;
    private bool _hasPending;
    private RecoverySnapshot? _pendingSnapshot;
    private Logger? _pendingLogger;
    private bool _workerScheduled;

    internal static MicrophoneHoldRecoveryStore Default { get; } =
        new(Path.Combine(AppDataPaths.GetLocalStateRoot(), FileName));

    internal sealed record RecoveryEndpointState(string Id, [property: JsonRequired] bool RestoreMuted);
    internal sealed record RecoverySnapshot(List<RecoveryEndpointState> Endpoints,
        [property: JsonRequired] int Schema = 1, DateTimeOffset RecordedUtc = default);
    internal bool NeedsAttention { get; private set; }

    internal void SyncEndpoints(IReadOnlyList<EndpointMicrophoneMuteLease.Endpoint> endpoints, Logger logger, bool pushToTalk)
    {
        List<RecoveryEndpointState> owned = [];
        for (int i = 0; i < endpoints.Count; i++)
        {
            EndpointMicrophoneMuteLease.Endpoint endpoint = endpoints[i];
            // A pressed PTT key can temporarily return an originally live mic to its baseline.
            // Keep the same muted recovery target through idle, press and release.
            if (endpoint.Ownership.Changed && (pushToTalk || endpoint.Ownership.Expected != endpoint.Ownership.Original))
            {
                owned.Add(new RecoveryEndpointState(endpoint.Id, pushToTalk || endpoint.Ownership.Original));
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
        // Always acquire _ioSync before _queueSync so FlushPending/Clear/startup recovery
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
            if (snapshot.RecordedUtc == default)
            {
                var now = DateTimeOffset.UtcNow;
                // Repeated live snapshots share a timestamp until the lease needs refreshing.
                if (_lastWritten is { } last && last.Schema == snapshot.Schema
                    && now - last.RecordedUtc < TimeSpan.FromHours(12)
                    && last.Endpoints.SequenceEqual(snapshot.Endpoints) && File.Exists(filePath))
                    return;
                snapshot = snapshot with { RecordedUtc = now };
            }

            string? directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string tempPath = $"{filePath}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllText(tempPath, JsonSerializer.Serialize(snapshot));
                File.Move(tempPath, filePath, overwrite: true);
                _lastWritten = snapshot with { Endpoints = [.. snapshot.Endpoints] };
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
        _lastWritten = null;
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

    // Startup owns the store until the first live hold is armed. Never replay an
    // unmute from a previous process. A successful clean shutdown still restores its own lease.
    private RecoverySnapshot? ReadPendingLocked(Logger logger)
    {
        DrainPendingWhileHoldingIoLock();
        _lastWritten = null;
        if (!File.Exists(filePath)) return null;
        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > 64 * 1024) throw new InvalidDataException();
            var snapshot = JsonSerializer.Deserialize<RecoverySnapshot>(stream);
            if (snapshot is not { Schema: 1, Endpoints.Count: > 0 and <= 32 }) throw new InvalidDataException();
            DateTimeOffset recorded = snapshot.RecordedUtc;
            var age = DateTimeOffset.UtcNow - recorded;
            if (age < TimeSpan.FromMinutes(-5) || age > TimeSpan.FromDays(1)) throw new InvalidDataException();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pending = new List<RecoveryEndpointState>();
            foreach (var entry in snapshot.Endpoints)
            {
                if (entry == null || string.IsNullOrWhiteSpace(entry.Id) || entry.Id.Length > 1024)
                    throw new InvalidDataException();
                if (!entry.RestoreMuted) NeedsAttention = true;
                else if (seen.Add(entry.Id)) pending.Add(entry);
            }
            return new(pending, RecordedUtc: recorded);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            NeedsAttention = true;
            logger.Warning("MicrophoneHold", () => $"microphone-hold-recovery-read-failed | error={ex.GetType().Name}");
            if (ex is InvalidDataException or JsonException) ClearLocked(logger);
            return null;
        }
    }

    internal async Task<int> RecoverPendingAsync(Logger logger, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(filePath)) return 0;
        try
        {
            return await ComThreadingHelper.RunOnCoreAudioThreadAsync(
                () => RecoverPending(logger, static (id, _) => RestoreMute(id), cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return 0; }
        catch (Exception ex)
        {
            NeedsAttention = true;
            logger.Warning("MicrophoneHold", () => $"microphone-hold-crash-recovery-failed | error={ex.GetType().Name}");
            return 0;
        }
    }

    internal int RecoverPending(Logger logger, Func<string, bool, bool> restoreEndpoint, CancellationToken token = default)
    {
        lock (_ioSync)
        {
            NeedsAttention = false;
            token.ThrowIfCancellationRequested();
            var snapshot = ReadPendingLocked(logger);
            if (snapshot == null) return 0;

            if (snapshot.Endpoints.Count == 0)
            {
                ClearLocked(logger);
                return 0;
            }

            int count = 0;
            // Retry only during startup. Never race a subsequent user choice in a background retry.
            for (int attempt = 0; attempt < 2 && snapshot.Endpoints.Count != 0; attempt++)
            {
                foreach (var entry in snapshot.Endpoints.ToArray())
                {
                    token.ThrowIfCancellationRequested();
                    if (!restoreEndpoint(entry.Id, true)) continue;
                    count++;
                    snapshot.Endpoints.Remove(entry);
                    if (snapshot.Endpoints.Count != 0) WriteSnapshotLocked(snapshot, logger);
                    else ClearLocked(logger);
                }
            }
            if (snapshot.Endpoints.Count > 0)
            {
                NeedsAttention = true;
                WriteSnapshotLocked(snapshot, logger);
                logger.Warning("MicrophoneHold", "microphone-hold-recovery-incomplete");
            }
            return count;
        }
    }

    private static bool RestoreMute(string id)
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDevice(id);
            if (device.DataFlow != DataFlow.Capture || device.State != NAudio.CoreAudioApi.DeviceState.Active) return false;
            using var volume = device.AudioEndpointVolume;
            if (!volume.Mute) volume.Mute = true;
            return volume.Mute;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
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
