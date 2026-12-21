using AudioPilot.Constants;
using AudioPilot.Logging;

namespace AudioPilot.Services.Routines;

internal readonly record struct RoutineInputMonitoringApplicationResult(
    bool Success,
    IRoutineAudioChange? Change = null,
    string? FailureDetail = null,
    bool Changed = false);

/// <summary>Applies input monitoring ("Listen to this device") state and restores the prior state on deactivation if unchanged externally.</summary>
internal static class RoutineInputMonitoringService
{
    private static readonly Lock OwnersLock = new();
    private static readonly Dictionary<string, InputMonitoringChange> Owners = [with(StringComparer.OrdinalIgnoreCase)];

    internal static RoutineInputMonitoringApplicationResult Apply(
        AudioDeviceService audio,
        Logger logger,
        bool enable,
        bool captureRestore,
        string operationId,
        Func<(string? DeviceId, string? DeviceName, string? StableId)>? getMonitorOutput = null) =>
        Apply(audio, logger, inputDeviceId: null, enable, captureRestore, operationId, getMonitorOutput);

    internal static RoutineInputMonitoringApplicationResult Apply(
        AudioDeviceService audio,
        Logger logger,
        string? inputDeviceId,
        bool enable,
        bool captureRestore,
        string operationId,
        Func<(string? DeviceId, string? DeviceName, string? StableId)>? getMonitorOutput = null)
    {
        try
        {
            (string? outputId, string? outputName, string? outputStableId) = enable
                ? (getMonitorOutput?.Invoke() ?? (null, null, null))
                : (null, null, null);
            AudioDeviceListenStateHelper.InputListenTransitionResult transition = ComThreadingHelper.RunOnCoreAudioThread(() =>
                audio.ApplyInputListenTransition(inputDeviceId, outputId, outputName, enable, outputStableId, requireRestorable: captureRestore));
            InputListenStateChangeResult applied = transition.ChangeResult;
            if (!applied.Applied)
            {
                string detail = string.IsNullOrWhiteSpace(applied.Error)
                    ? "Input monitoring could not be changed."
                    : $"Input monitoring could not be changed ({applied.Error}).";
                logger.Warning("RoutineInputMonitoring", () => $"routine-input-monitoring-failed | target={enable} error={applied.Error} opId={operationId}");
                return new RoutineInputMonitoringApplicationResult(false, FailureDetail: detail);
            }

            string? resolvedInputId = !string.IsNullOrWhiteSpace(applied.InputDeviceId) ? applied.InputDeviceId : inputDeviceId;
            if (!transition.Changed)
            {
                if (!captureRestore) InvalidateOwner(resolvedInputId);
                return new RoutineInputMonitoringApplicationResult(true, Changed: false);
            }

            logger.Debug("RoutineInputMonitoring", () => $"routine-input-monitoring-applied | enabled={enable} verified={applied.Verified} opId={operationId}");
            InputMonitoringChange? restoration = null;
            if (captureRestore && transition.HasOriginal && !string.IsNullOrWhiteSpace(resolvedInputId))
            {
                restoration = new InputMonitoringChange(
                    audio,
                    logger,
                    resolvedInputId,
                    transition.OriginalEnabled,
                    transition.OriginalRenderTargetId,
                    new InputListenSetting(enable, transition.AppliedRenderTargetId),
                    operationId);
                ClaimOwner(resolvedInputId, restoration);
            }
            else
            {
                InvalidateOwner(resolvedInputId);
            }

            return new RoutineInputMonitoringApplicationResult(true, restoration, Changed: true);
        }
        catch (Exception ex)
        {
            logger.Warning("RoutineInputMonitoring", $"routine-input-monitoring-threw | opId={operationId}", nameof(Apply), ex);
            return new RoutineInputMonitoringApplicationResult(false, FailureDetail: "Input monitoring could not be changed.");
        }
    }

    private static void InvalidateOwner(string? inputDeviceId)
    {
        if (string.IsNullOrWhiteSpace(inputDeviceId)) return;
        lock (OwnersLock)
        {
            if (Owners.Remove(inputDeviceId, out InputMonitoringChange? previous))
            {
                previous.Invalidate();
            }
        }
    }

    private static void ClaimOwner(string inputDeviceId, InputMonitoringChange next)
    {
        lock (OwnersLock)
        {
            if (Owners.TryGetValue(inputDeviceId, out InputMonitoringChange? previous) && !ReferenceEquals(previous, next))
            {
                previous.Invalidate();
            }

            Owners[inputDeviceId] = next;
        }
    }

    private sealed class InputMonitoringChange(
        AudioDeviceService audio,
        Logger logger,
        string inputDeviceId,
        bool original,
        string? originalRenderTargetId,
        InputListenSetting applied,
        string operationId) : IRoutineAudioChange
    {
        private bool _invalidated;
        private int _disposed;

        internal void Invalidate() => _invalidated = true;

        public void Restore(RoutineRestoreReport? report = null)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            lock (OwnersLock)
            {
                if (_invalidated || !Owners.TryGetValue(inputDeviceId, out InputMonitoringChange? owner) || !ReferenceEquals(owner, this))
                {
                    if (report != null) report.Superseded++;
                    logger.Debug("RoutineInputMonitoring", () => $"routine-input-monitoring-restore-skipped | opId={operationId} reason=superseded");
                    return;
                }
            }

            try
            {
                ComThreadingHelper.RunOnCoreAudioThread(() =>
                {
                    InputListenStateChangeResult restored = audio.RestoreInputListenState(inputDeviceId, originalRenderTargetId, original, applied);
                    if (restored.Error is AppConstants.Audio.ErrorCodes.Listen.NoDefaultInputDevice or AppConstants.Audio.ErrorCodes.Listen.StateReadFailed)
                    {
                        if (report != null) report.Unavailable++;
                        logger.Debug("RoutineInputMonitoring", () => $"routine-input-monitoring-restore-skipped | opId={operationId} reason=endpoint-unavailable");
                        return;
                    }

                    if (restored.Status == InputListenApplyStatus.Superseded)
                    {
                        if (report != null) report.Changed++;
                        logger.Debug("RoutineInputMonitoring", () => $"routine-input-monitoring-restore-skipped | opId={operationId} reason=newer-change");
                        return;
                    }

                    if (!restored.Applied)
                    {
                        if (report != null) report.Failed++;
                        logger.Warning("RoutineInputMonitoring", () => $"routine-input-monitoring-restore-failed | enabled={original} error={restored.Error} opId={operationId}");
                        return;
                    }

                    logger.Debug("RoutineInputMonitoring", () => $"routine-input-monitoring-restored | enabled={original} verified={restored.Verified} opId={operationId}");
                });
            }
            catch (Exception ex)
            {
                if (report != null) report.Failed++;
                logger.Warning("RoutineInputMonitoring", $"routine-input-monitoring-restore-failed | opId={operationId}", nameof(Restore), ex);
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (OwnersLock)
            {
                if (Owners.TryGetValue(inputDeviceId, out InputMonitoringChange? owner) && ReferenceEquals(owner, this))
                {
                    Owners.Remove(inputDeviceId);
                }
            }
        }
    }
}
