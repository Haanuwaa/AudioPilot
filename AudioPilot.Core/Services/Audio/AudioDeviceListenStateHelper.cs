using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using AudioPilot.Constants;
using AudioPilot.Logging;
using AudioPilot.Models;

namespace AudioPilot.Services.Audio
{
    internal readonly record struct InputListenStatusSnapshot(
        bool? Enabled,
        string? MonitorTargetOutputDeviceName,
        bool MonitorTargetUnavailable = false);

    internal sealed class AudioDeviceListenStateHelper(
        Logger logger,
        IInputListenPropertyWriter inputListenPropertyWriter,
        IInputListenPropertyReader inputListenPropertyReader,
        IInputListenAudioDeviceResolver inputListenDeviceResolver)
    {
        private readonly Logger _logger = logger;
        private readonly IInputListenPropertyWriter _inputListenPropertyWriter = inputListenPropertyWriter;
        private readonly IInputListenPropertyReader _inputListenPropertyReader = inputListenPropertyReader;
        private readonly IInputListenAudioDeviceResolver _inputListenDeviceResolver = inputListenDeviceResolver;
        private readonly Lock _listenStateMutationLock = new();
        // A manual "off" must also cancel a pending restore to "on" when Windows was already off.
        // Register, supersede and check ownership under the same lock as the endpoint write.
        // Publish an immutable snapshot so Windows callbacks can filter by input without waiting
        // for an in-progress endpoint write. Only writers holding the mutation lock replace it.
        private volatile ImmutableDictionary<string, InputListenRestore> _pendingRestores =
            ImmutableDictionary.Create<string, InputListenRestore>(StringComparer.OrdinalIgnoreCase);

        internal bool HasPendingRestores => !_pendingRestores.IsEmpty;
        internal InputListenRestore? PendingRestore(string inputDeviceId) => _pendingRestores.GetValueOrDefault(inputDeviceId);

        private void ForgetRestore(string inputDeviceId)
        {
            _pendingRestores = _pendingRestores.Remove(inputDeviceId);
        }

        private void CancelPendingEnable(string inputDeviceId)
        {
            // A manual or permanent Off withdraws permission to reopen Listen even if the write fails.
            // Keep a pending restore that might still need to turn monitoring off.
            if (PendingRestore(inputDeviceId) is { Enabled: false }) ForgetRestore(inputDeviceId);
        }

        internal void ReleaseRestore(string inputDeviceId, InputListenRestore restore)
        {
            lock (_listenStateMutationLock)
            {
                if (PendingRestore(inputDeviceId) == restore)
                    ForgetRestore(inputDeviceId);
            }
        }

        internal void ObserveListenChange(string inputDeviceId, InputListenRestore expected)
        {
            lock (_listenStateMutationLock)
            {
                if (PendingRestore(inputDeviceId) != expected) return;
                using var input = _inputListenDeviceResolver.TryGetRecordingEndpoint(inputDeviceId);
                if (input == null) return;

                // Windows also notifies for our own writes and unchanged values. A notification
                // alone cannot relinquish ownership. Remember a confirmed departure even if
                // the device returns to the applied state before the routine ends.
                var current = _inputListenPropertyReader.ReadListenSnapshot(input);
                if ((current.EnabledRead && current.Enabled != expected.Enabled) ||
                    (current.RenderTargetRead && !SameRenderTarget(current.RenderTargetId, expected.RenderTargetId)))
                {
                    expected.ChangedExternally = true;
                    ForgetRestore(inputDeviceId);
                }
            }
        }

        public InputListenStatusSnapshot GetCurrentInputListenStatus()
        {
            IAudioEndpointInfo? inputEndpoint = null;
            IAudioEndpointInfo? targetOutputEndpoint = null;
            try
            {
                inputEndpoint = _inputListenDeviceResolver.GetDefaultRecordingEndpoint();
                if (inputEndpoint == null)
                {
                    return new InputListenStatusSnapshot(null, null);
                }

                InputListenPropertiesSnapshot properties = _inputListenPropertyReader.ReadListenSnapshot(inputEndpoint);
                if (!properties.EnabledRead)
                {
                    return new InputListenStatusSnapshot(null, null);
                }

                if (!properties.Enabled)
                {
                    return new InputListenStatusSnapshot(false, null);
                }

                if (!properties.RenderTargetRead)
                {
                    return new InputListenStatusSnapshot(true, null);
                }

                if (string.IsNullOrWhiteSpace(properties.RenderTargetId))
                {
                    targetOutputEndpoint = _inputListenDeviceResolver.GetDefaultPlaybackEndpoint();
                    string? defaultName = targetOutputEndpoint == null ? null : ReadEndpointName(targetOutputEndpoint);
                    return new InputListenStatusSnapshot(true, defaultName, MonitorTargetUnavailable: targetOutputEndpoint == null);
                }

                targetOutputEndpoint = _inputListenDeviceResolver.TryGetPlaybackEndpoint(properties.RenderTargetId);
                if (targetOutputEndpoint == null)
                {
                    if (_logger.IsEnabled(LogLevel.Trace))
                    {
                        _logger.Trace("AudioDeviceService", () => $"Listen monitor target could not be resolved targetId={LogPrivacy.Id(properties.RenderTargetId)} reason=unavailable");
                    }

                    return new InputListenStatusSnapshot(true, null, MonitorTargetUnavailable: true);
                }

                return new InputListenStatusSnapshot(true, ReadEndpointName(targetOutputEndpoint));
            }
            catch (Exception ex)
            {
                _logger.Warning("AudioDeviceService", AppConstants.Audio.LogEvents.Listen.StateReadException, nameof(GetCurrentInputListenStatus), ex);
                return new InputListenStatusSnapshot(null, null);
            }
            finally
            {
                DisposeEndpoint(targetOutputEndpoint);
                DisposeEndpoint(inputEndpoint);
            }
        }

        public bool TryGetCurrentInputListenState(out bool enabled, out string? error) =>
            TryGetInputListenState(inputDeviceId: null, out enabled, out error);

        public bool TryGetInputListenState(string? inputDeviceId, out bool enabled, out string? error)
        {
            enabled = false;
            error = null;

            IAudioEndpointInfo? inputEndpoint = null;
            try
            {
                inputEndpoint = string.IsNullOrWhiteSpace(inputDeviceId)
                    ? _inputListenDeviceResolver.GetDefaultRecordingEndpoint()
                    : _inputListenDeviceResolver.TryGetRecordingEndpoint(inputDeviceId);
                if (inputEndpoint == null)
                {
                    error = AppConstants.Audio.ErrorCodes.Listen.NoDefaultInputDevice;
                    return false;
                }

                return TryGetListenState(inputEndpoint, out enabled, out error);
            }
            catch (Exception ex)
            {
                _logger.Warning("AudioDeviceService", AppConstants.Audio.LogEvents.Listen.StateReadException, nameof(TryGetCurrentInputListenState), ex);
                error = AppConstants.Audio.ErrorCodes.Listen.StateReadException;
                return false;
            }
            finally
            {
                DisposeEndpoint(inputEndpoint);
            }
        }

        public bool TryGetCurrentInputListenTargetOutputDeviceName(out string? targetOutputDeviceName, out string? error)
        {
            targetOutputDeviceName = null;
            error = null;

            IAudioEndpointInfo? inputEndpoint = null;
            IAudioEndpointInfo? targetOutputEndpoint = null;
            try
            {
                inputEndpoint = _inputListenDeviceResolver.GetDefaultRecordingEndpoint();
                if (inputEndpoint == null)
                {
                    error = AppConstants.Audio.ErrorCodes.Listen.NoDefaultInputDevice;
                    return false;
                }

                if (!TryGetListenState(inputEndpoint, out bool enabled, out error))
                {
                    return false;
                }

                if (!enabled)
                {
                    return true;
                }

                if (!_inputListenPropertyReader.TryGetListenRenderTargetId(inputEndpoint, out string? renderTargetId, out error))
                {
                    return false;
                }

                if (string.IsNullOrWhiteSpace(renderTargetId))
                {
                    return true;
                }

                targetOutputEndpoint = _inputListenDeviceResolver.TryGetPlaybackEndpoint(renderTargetId);
                if (targetOutputEndpoint == null)
                {
                    if (_logger.IsEnabled(LogLevel.Trace))
                    {
                        _logger.Trace("AudioDeviceService", () => $"Listen monitor target could not be resolved targetId={LogPrivacy.Id(renderTargetId)} reason=unavailable");
                    }

                    error = AppConstants.Audio.ErrorCodes.Listen.StateReadFailed;
                    return false;
                }

                targetOutputDeviceName = targetOutputEndpoint.Name;
                return true;
            }
            catch (Exception ex)
            {
                _logger.Warning("AudioDeviceService", AppConstants.Audio.LogEvents.Listen.StateReadException, nameof(TryGetCurrentInputListenTargetOutputDeviceName), ex);
                error = AppConstants.Audio.ErrorCodes.Listen.StateReadException;
                return false;
            }
            finally
            {
                DisposeEndpoint(targetOutputEndpoint);
                DisposeEndpoint(inputEndpoint);
            }
        }

        public bool TrySetCurrentInputListenState(bool enabled, string? preferredRenderDeviceId, out bool changed, out string? error)
        {
            return TrySetCurrentInputListenState(enabled, preferredRenderDeviceId, string.Empty, out changed, out error);
        }

        public bool TrySetCurrentInputListenState(bool enabled, string? preferredRenderDeviceId, string? preferredRenderDeviceName, out bool changed, out string? error)
        {
            InputListenStateChangeResult result = SetCurrentInputListenState(enabled, preferredRenderDeviceId, preferredRenderDeviceName);
            changed = result.Applied;
            error = result.Error;
            return result.Applied;
        }

        public InputListenStateChangeResult SetCurrentInputListenState(bool enabled, string? preferredRenderDeviceId, string? preferredRenderDeviceName, string? preferredRenderDeviceStableId = null) =>
            SetInputListenState(inputDeviceId: null, enabled, preferredRenderDeviceId, preferredRenderDeviceName, preferredRenderDeviceStableId);

        internal readonly record struct InputListenTransitionResult(
            InputListenStateChangeResult ChangeResult,
            bool HasOriginal,
            bool OriginalEnabled,
            string? OriginalRenderTargetId,
            bool Changed,
            InputListenRestore? Restore = null);

        public InputListenTransitionResult ApplyInputListenTransition(
            string? inputDeviceId,
            bool enabled,
            string? preferredRenderDeviceId,
            string? preferredRenderDeviceName,
            string? preferredRenderDeviceStableId = null,
            bool requireRestorable = false)
        {
            lock (_listenStateMutationLock)
            {
                IAudioEndpointInfo? inputEndpoint = null;
                try
                {
                    inputEndpoint = string.IsNullOrWhiteSpace(inputDeviceId)
                        ? _inputListenDeviceResolver.GetDefaultRecordingEndpoint()
                        : _inputListenDeviceResolver.TryGetRecordingEndpoint(inputDeviceId);
                    if (inputEndpoint == null)
                    {
                        return new InputListenTransitionResult(
                            new InputListenStateChangeResult(InputListenApplyStatus.NotApplied, enabled, AppConstants.Audio.ErrorCodes.Listen.NoDefaultInputDevice),
                            HasOriginal: false,
                            OriginalEnabled: false,
                            OriginalRenderTargetId: null,
                            Changed: false);
                    }

                    if (!enabled && !requireRestorable) CancelPendingEnable(inputEndpoint.Id);
                    InputListenPropertiesSnapshot before = _inputListenPropertyReader.ReadListenSnapshot(inputEndpoint);
                    bool hasOriginal = before.EnabledRead;
                    bool originalEnabled = before.Enabled;
                    string? originalRenderTargetId = before.RenderTargetId;
                    bool hasOriginalRenderTarget = before.RenderTargetRead;

                    if (hasOriginal && originalEnabled == enabled)
                    {
                        if (!enabled)
                        {
                            if (!requireRestorable) ForgetRestore(inputEndpoint.Id);
                            return new InputListenTransitionResult(
                                new InputListenStateChangeResult(InputListenApplyStatus.AppliedVerified, enabled, null, InputDeviceId: inputEndpoint.Id),
                                HasOriginal: hasOriginalRenderTarget,
                                OriginalEnabled: originalEnabled,
                                OriginalRenderTargetId: originalRenderTargetId,
                                Changed: false);
                        }

                        if (DoesCurrentListenRenderTargetMatch(
                            hasOriginalRenderTarget,
                            originalRenderTargetId,
                            preferredRenderDeviceId,
                            preferredRenderDeviceName,
                            preferredRenderDeviceStableId,
                            out string? matchedMonitorId,
                            out string? matchedMonitorName))
                        {
                            if (!requireRestorable) ForgetRestore(inputEndpoint.Id);
                            return new InputListenTransitionResult(
                                new InputListenStateChangeResult(
                                    InputListenApplyStatus.AppliedVerified,
                                    enabled,
                                    null,
                                    InputDeviceId: inputEndpoint.Id,
                                    InputDeviceName: ReadEndpointName(inputEndpoint),
                                    MonitorOutputDeviceId: matchedMonitorId,
                                    MonitorOutputDeviceName: matchedMonitorName),
                                HasOriginal: hasOriginalRenderTarget,
                                OriginalEnabled: originalEnabled,
                                OriginalRenderTargetId: originalRenderTargetId,
                                Changed: false);
                        }
                    }

                    if (requireRestorable && (!hasOriginal || !hasOriginalRenderTarget))
                    {
                        return new(new InputListenStateChangeResult(InputListenApplyStatus.NotApplied, enabled,
                            AppConstants.Audio.ErrorCodes.Listen.StateReadFailed), false, originalEnabled, null, false);
                    }

                    InputListenStateChangeResult applied = SetInputListenStateOnEndpoint(
                        inputEndpoint,
                        enabled,
                        preferredRenderDeviceId,
                        preferredRenderDeviceName,
                        preferredRenderDeviceStableId, before: before);
                    InputListenRestore? restore = null;
                    if (applied.Applied)
                    {
                        if (requireRestorable)
                        {
                            string? target = !enabled ? originalRenderTargetId :
                                HasExplicitOutput(preferredRenderDeviceId, preferredRenderDeviceName, preferredRenderDeviceStableId)
                                    ? applied.MonitorOutputDeviceId : null;
                            restore = new InputListenRestore(enabled, target);
                            _pendingRestores = _pendingRestores.SetItem(inputEndpoint.Id, restore);
                        }
                        else ForgetRestore(inputEndpoint.Id);
                    }
                    return new InputListenTransitionResult(
                        applied,
                        HasOriginal: hasOriginal && hasOriginalRenderTarget,
                        OriginalEnabled: originalEnabled,
                        OriginalRenderTargetId: originalRenderTargetId,
                        Changed: applied.Applied,
                        Restore: restore);
                }
                catch (Exception ex)
                {
                    _logger.Warning("AudioDeviceService", AppConstants.Audio.LogEvents.Listen.StateSetException, nameof(ApplyInputListenTransition), ex);
                    return new InputListenTransitionResult(
                        new InputListenStateChangeResult(InputListenApplyStatus.NotApplied, enabled, AppConstants.Audio.ErrorCodes.Listen.StateSetException),
                        HasOriginal: false,
                        OriginalEnabled: false,
                        OriginalRenderTargetId: null,
                        Changed: false);
                }
                finally
                {
                    DisposeEndpoint(inputEndpoint);
                }
            }
        }

        public InputListenStateChangeResult SetInputListenState(string? inputDeviceId, bool enabled, string? preferredRenderDeviceId, string? preferredRenderDeviceName, string? preferredRenderDeviceStableId = null,
            InputListenRestore? restoreIfUnchanged = null)
        {
            lock (_listenStateMutationLock)
            {
                if (restoreIfUnchanged is { } owner &&
                    (inputDeviceId == null || PendingRestore(inputDeviceId) != owner))
                    return new(owner.ChangedExternally ? InputListenApplyStatus.Superseded : InputListenApplyStatus.NewerCommand, enabled, null);

                IAudioEndpointInfo? inputEndpoint = null;
                try
                {
                    inputEndpoint = string.IsNullOrWhiteSpace(inputDeviceId)
                        ? _inputListenDeviceResolver.GetDefaultRecordingEndpoint()
                        : _inputListenDeviceResolver.TryGetRecordingEndpoint(inputDeviceId);
                    if (inputEndpoint == null)
                    {
                        return new InputListenStateChangeResult(InputListenApplyStatus.NotApplied, enabled, AppConstants.Audio.ErrorCodes.Listen.NoDefaultInputDevice);
                    }

                    // Compare and restore on the same endpoint under the same lock as hotkey/CLI writes.
                    bool restoreDisabledTarget = false;
                    InputListenPropertiesSnapshot? before = null;
                    if (restoreIfUnchanged is { } expected)
                    {
                        InputListenPropertiesSnapshot current = _inputListenPropertyReader.ReadListenSnapshot(inputEndpoint);
                        before = current;
                        if (!current.EnabledRead || (current.Enabled == expected.Enabled && !current.RenderTargetRead))
                            return new(InputListenApplyStatus.NotApplied, enabled, AppConstants.Audio.ErrorCodes.Listen.StateReadFailed);
                        if (current.Enabled != expected.Enabled || !SameRenderTarget(current.RenderTargetId, expected.RenderTargetId))
                            return new(InputListenApplyStatus.Superseded, enabled, null);
                        restoreDisabledTarget = !enabled && !SameRenderTarget(current.RenderTargetId, preferredRenderDeviceId);
                    }
                    else if (!enabled) CancelPendingEnable(inputEndpoint.Id);

                    var result = SetInputListenStateOnEndpoint(inputEndpoint, enabled, preferredRenderDeviceId, preferredRenderDeviceName, preferredRenderDeviceStableId, restoreDisabledTarget, before);
                    if (result.Applied) ForgetRestore(inputEndpoint.Id);
                    return result;
                }
                catch (Exception ex)
                {
                    _logger.Warning("AudioDeviceService", AppConstants.Audio.LogEvents.Listen.StateSetException, nameof(TrySetCurrentInputListenState), ex);
                    return new InputListenStateChangeResult(InputListenApplyStatus.NotApplied, enabled, AppConstants.Audio.ErrorCodes.Listen.StateSetException);
                }
                finally
                {
                    DisposeEndpoint(inputEndpoint);
                }
            }
        }

        public bool TryToggleCurrentInputListenState(string? preferredRenderDeviceId, out bool enabled, out string? error)
        {
            return TryToggleCurrentInputListenState(preferredRenderDeviceId, string.Empty, out enabled, out error);
        }

        public bool TryToggleCurrentInputListenState(string? preferredRenderDeviceId, string? preferredRenderDeviceName, out bool enabled, out string? error)
        {
            InputListenStateChangeResult result = ToggleCurrentInputListenState(preferredRenderDeviceId, preferredRenderDeviceName);
            enabled = result.Enabled;
            error = result.Error;
            return result.Applied;
        }

        public InputListenStateChangeResult ToggleCurrentInputListenState(string? preferredRenderDeviceId, string? preferredRenderDeviceName, string? preferredRenderDeviceStableId = null)
        {
            lock (_listenStateMutationLock)
            {
                IAudioEndpointInfo? inputEndpoint = null;
                try
                {
                    inputEndpoint = _inputListenDeviceResolver.GetDefaultRecordingEndpoint();
                    if (inputEndpoint == null)
                    {
                        return new InputListenStateChangeResult(InputListenApplyStatus.NotApplied, Enabled: false, Error: AppConstants.Audio.ErrorCodes.Listen.NoDefaultInputDevice);
                    }

                    var before = _inputListenPropertyReader.ReadListenSnapshot(inputEndpoint);
                    if (!before.EnabledRead)
                    {
                        return new InputListenStateChangeResult(InputListenApplyStatus.NotApplied, Enabled: false, before.EnabledError);
                    }

                    if (before.Enabled) CancelPendingEnable(inputEndpoint.Id);
                    var result = SetInputListenStateOnEndpoint(inputEndpoint, !before.Enabled, preferredRenderDeviceId, preferredRenderDeviceName, preferredRenderDeviceStableId, before: before);
                    if (result.Applied) ForgetRestore(inputEndpoint.Id);
                    return result;
                }
                catch (Exception ex)
                {
                    _logger.Warning("AudioDeviceService", AppConstants.Audio.LogEvents.Listen.StateSetException, nameof(TryToggleCurrentInputListenState), ex);
                    return new InputListenStateChangeResult(InputListenApplyStatus.NotApplied, Enabled: false, Error: AppConstants.Audio.ErrorCodes.Listen.StateSetException);
                }
                finally
                {
                    DisposeEndpoint(inputEndpoint);
                }
            }
        }

        private bool TryGetListenState(IAudioEndpointInfo inputEndpoint, out bool enabled, out string? error)
        {
            return _inputListenPropertyReader.TryGetListenEnabled(inputEndpoint, out enabled, out error);
        }

        private static bool HasExplicitOutput(string? id, string? name, string? stableId) =>
            !string.IsNullOrWhiteSpace(id) || !string.IsNullOrWhiteSpace(name) || !string.IsNullOrEmpty(stableId);

        private static bool SameRenderTarget(string? left, string? right) =>
            string.IsNullOrWhiteSpace(left) ? string.IsNullOrWhiteSpace(right) : string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

        private InputListenStateChangeResult SetInputListenStateOnEndpoint(
            IAudioEndpointInfo inputEndpoint,
            bool enabled,
            string? preferredRenderDeviceId,
            string? preferredRenderDeviceName,
            string? preferredRenderDeviceStableId = null,
            bool restoreDisabledTarget = false,
            InputListenPropertiesSnapshot? before = null)
        {
            IAudioEndpointInfo? playbackEndpoint = null;
            try
            {
                string inputDeviceId = inputEndpoint.Id;
                string? inputDeviceName = ReadEndpointName(inputEndpoint);
                var result = new InputListenStateChangeResult(InputListenApplyStatus.NotApplied, enabled, null, inputDeviceId, inputDeviceName);

                bool explicitOutput = false;
                if (enabled)
                {
                    explicitOutput = HasExplicitOutput(preferredRenderDeviceId, preferredRenderDeviceName, preferredRenderDeviceStableId);
                    playbackEndpoint = explicitOutput
                        ? TryResolvePreferredPlaybackEndpoint(preferredRenderDeviceId, preferredRenderDeviceName, preferredRenderDeviceStableId)
                        : _inputListenDeviceResolver.GetDefaultPlaybackEndpoint();
                    if (playbackEndpoint == null)
                    {
                        return result with { Error = explicitOutput ? AppConstants.Audio.ErrorCodes.Listen.MonitorOutputUnavailable : AppConstants.Audio.ErrorCodes.Listen.NoDefaultOutputDevice };
                    }
                    result = result with { MonitorOutputDeviceId = playbackEndpoint.Id, MonitorOutputDeviceName = ReadEndpointName(playbackEndpoint) };
                    before ??= _inputListenPropertyReader.ReadListenSnapshot(inputEndpoint);
                }

                // Write VT_EMPTY for Default output so Windows dynamically follows default playback changes.
                string? renderDeviceIdToWrite = restoreDisabledTarget ? preferredRenderDeviceId : explicitOutput ? result.MonitorOutputDeviceId : null;
                if (!_inputListenPropertyWriter.TrySetListenProperties(inputEndpoint, renderDeviceIdToWrite, enabled, out string? setError, restoreDisabledTarget))
                {
                    if (enabled && before is { EnabledRead: true, Enabled: false } original)
                        CloseFailedEnable(inputEndpoint, renderDeviceIdToWrite, original);
                    return result with { Error = setError ?? AppConstants.Audio.ErrorCodes.Listen.StateSetFailed };
                }

                InputListenPropertiesSnapshot postSnapshot = _inputListenPropertyReader.ReadListenSnapshot(inputEndpoint);
                bool verifiedEnabled = postSnapshot.EnabledRead;
                bool postEnabled = postSnapshot.Enabled;
                bool verifiedRenderTarget = postSnapshot.RenderTargetRead;
                string? postRenderDeviceId = postSnapshot.RenderTargetId;
                bool enabledMatches = postEnabled == enabled;
                bool verifyRenderTarget = enabled || restoreDisabledTarget;
                bool renderTargetMatches = SameRenderTarget(postRenderDeviceId, renderDeviceIdToWrite);

                if ((verifiedEnabled && !enabledMatches) || (verifyRenderTarget && verifiedRenderTarget && !renderTargetMatches))
                {
                    _logger.Warning(
                        "AudioDeviceService",
                        () => $"{AppConstants.Audio.LogEvents.Listen.SetVerifyMismatch} | target={enabled} enabledAfterWrite={postEnabled} stateReadVerified={verifiedEnabled} renderTargetReadVerified={verifiedRenderTarget} renderTargetExpected={LogPrivacy.Id(renderDeviceIdToWrite)} renderTargetVerified={LogPrivacy.Id(postRenderDeviceId)} device={LogPrivacy.Device(inputDeviceName)} id={LogPrivacy.Id(inputDeviceId)}");
                    return result with { Error = AppConstants.Audio.ErrorCodes.Listen.StateVerifyMismatch };
                }

                if (!verifiedEnabled || (verifyRenderTarget && !verifiedRenderTarget))
                {
                    _logger.Warning(
                        "AudioDeviceService",
                        () => $"{AppConstants.Audio.LogEvents.Listen.SetVerifyUnknown} | target={enabled} stateReadVerified={verifiedEnabled} renderTargetReadVerified={verifiedRenderTarget} device={LogPrivacy.Device(inputDeviceName)} id={LogPrivacy.Id(inputDeviceId)}");
                    return result with { Status = InputListenApplyStatus.AppliedUnverified, Error = AppConstants.Audio.ErrorCodes.Listen.StateVerifyUnknown };
                }

                _logger.Info(
                    "AudioDeviceService",
                    () => $"{AppConstants.Audio.LogEvents.Listen.SetSuccess} | target={enabled} enabledAfterWrite={postEnabled} renderTargetVerified={LogPrivacy.Id(postRenderDeviceId)} device={LogPrivacy.Device(inputDeviceName)} id={LogPrivacy.Id(inputDeviceId)}");
                return result with { Status = InputListenApplyStatus.AppliedVerified };
            }
            finally
            {
                DisposeEndpoint(playbackEndpoint);
            }
        }

        private void CloseFailedEnable(IAudioEndpointInfo input, string? requested, InputListenPropertiesSnapshot original)
        {
            // PolicyConfig can commit properties separately. Never disable an existing
            // monitor, follow a new default input or redirect a live microphone on failure.
            var current = _inputListenPropertyReader.ReadListenSnapshot(input);
            if (!current.EnabledRead || !current.Enabled || !current.RenderTargetRead ||
                !SameRenderTarget(current.RenderTargetId, requested)) return;

            bool restoreTarget = original.RenderTargetRead && !SameRenderTarget(original.RenderTargetId, requested);
            _inputListenPropertyWriter.TrySetListenProperties(input, original.RenderTargetId, false, out _, restoreTarget);
            var after = _inputListenPropertyReader.ReadListenSnapshot(input);
            if (!after.EnabledRead || after.Enabled)
                _logger.Warning("AudioDeviceService", "listen-failed-enable-disable-unverified");
        }

        private string? ReadEndpointName(IAudioEndpointInfo endpoint)
        {
            try { return endpoint.Name; }
            catch (Exception ex)
            {
                _logger.Trace("AudioDeviceService", () => $"listen-endpoint-name-unavailable | error={ex.GetType().Name}");
                return null;
            }
        }

        /// <summary>Releases each owned endpoint without replacing the operation's read or write result.</summary>
        private void DisposeEndpoint(IAudioEndpointInfo? endpoint, [CallerMemberName] string operation = "")
        {
            try { endpoint?.Dispose(); }
            catch (Exception ex)
            {
                _logger.Warning("AudioDeviceService", "listen-endpoint-dispose-failed", operation, ex);
            }
        }

        private bool DoesCurrentListenRenderTargetMatch(
            bool hasOriginalRenderTarget,
            string? originalRenderTargetId,
            string? preferredRenderDeviceId,
            string? preferredRenderDeviceName,
            string? preferredRenderDeviceStableId,
            out string? matchedMonitorId,
            out string? matchedMonitorName)
        {
            matchedMonitorId = null;
            matchedMonitorName = null;
            bool explicitOutput = HasExplicitOutput(preferredRenderDeviceId, preferredRenderDeviceName, preferredRenderDeviceStableId);
            if (!explicitOutput)
            {
                // A pinned device can be today's default without following tomorrow's default.
                // Only an empty Windows render target already has the requested behavior.
                return hasOriginalRenderTarget && SameRenderTarget(originalRenderTargetId, null);
            }

            if (!hasOriginalRenderTarget)
            {
                return false;
            }

            IAudioEndpointInfo? resolved = TryResolvePreferredPlaybackEndpoint(
                preferredRenderDeviceId,
                preferredRenderDeviceName,
                preferredRenderDeviceStableId);
            if (resolved == null)
            {
                return false;
            }

            try
            {
                if (!string.Equals(originalRenderTargetId, resolved.Id, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                matchedMonitorId = resolved.Id;
                matchedMonitorName = ReadEndpointName(resolved);
                return true;
            }
            finally
            {
                DisposeEndpoint(resolved);
            }
        }

        private IAudioEndpointInfo? TryResolvePreferredPlaybackEndpoint(string? preferredRenderDeviceId, string? preferredRenderDeviceName, string? preferredRenderDeviceStableId)
        {
            string preferredRenderId = preferredRenderDeviceId?.Trim() ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(preferredRenderId))
            {
                IAudioEndpointInfo? exactEndpoint = _inputListenDeviceResolver.TryGetPlaybackEndpoint(preferredRenderId);
                if (exactEndpoint != null)
                {
                    return exactEndpoint;
                }

                if (_logger.IsEnabled(LogLevel.Trace))
                {
                    _logger.Trace("AudioDeviceService", () => $"Configured listen monitor output unavailable targetId={LogPrivacy.Id(preferredRenderId)} reason=unavailable");
                }
            }

            if (string.IsNullOrWhiteSpace(preferredRenderDeviceName) && string.IsNullOrEmpty(preferredRenderDeviceStableId))
            {
                return null;
            }

            IReadOnlyList<CycleDevice> availableDevices = _inputListenDeviceResolver.GetActivePlaybackDeviceInfos();
            CycleDevice? remappedDevice = string.IsNullOrEmpty(preferredRenderId)
                ? !string.IsNullOrEmpty(preferredRenderDeviceStableId)
                    ? PersistedAudioDeviceResolver.TryFindByStableId(preferredRenderDeviceStableId, availableDevices)
                    : PersistedAudioDeviceResolver.TryResolveUniqueBestNameMatch(preferredRenderDeviceName, availableDevices)
                : PersistedAudioDeviceResolver.TryResolveMatch(
                    new CycleDevice { Id = preferredRenderId, Name = preferredRenderDeviceName ?? string.Empty, StableId = preferredRenderDeviceStableId }, availableDevices);
            if (remappedDevice == null)
            {
                return null;
            }

            if (_logger.IsEnabled(LogLevel.Trace))
            {
                _logger.Trace("AudioDeviceService", () => $"Configured listen monitor output remapped targetId={LogPrivacy.Id(preferredRenderId)} remappedId={LogPrivacy.Id(remappedDevice.Id)} reason={(string.Equals(remappedDevice.StableId, preferredRenderDeviceStableId, StringComparison.Ordinal) && preferredRenderDeviceStableId != null ? "stable-id-match" : "name-match")}");
            }

            return _inputListenDeviceResolver.TryGetPlaybackEndpoint(remappedDevice.Id);
        }
    }
}
