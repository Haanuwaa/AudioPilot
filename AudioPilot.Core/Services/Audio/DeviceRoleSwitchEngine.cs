using System.Diagnostics;
using System.Runtime.InteropServices;
using AudioPilot.Constants;
using AudioPilot.Logging;
using NRole = NAudio.CoreAudioApi.Role;

namespace AudioPilot.Services.Audio
{
    internal static class DeviceRoleSwitchEngine
    {
        internal static string? ReadDefaultDeviceId(Func<NRole, string?> read, NRole role)
        {
            try { return read(role); }
            catch (COMException ex) when (ex.HResult == unchecked((int)0x80070490)) { return null; }
        }

        private static Task<T> RunOnIsolatedComThreadAsync<T>(Func<T> operation, string operationName, CancellationToken cancellationToken)
        {
            return Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                ComThreadingHelper.ThrowIfComInitializationFailed(operationName);
                return operation();
            }, cancellationToken);
        }

        public static Task<bool> TrySwitchOutputRolesAsync(
            string targetDeviceId,
            IReadOnlyList<NRole> outputRoles,
            Action<string, NRole> applyConfiguredRoles,
            Func<NRole, string?> getDefaultPlaybackDevice,
            Logger logger,
            string opId,
            string contextMethod,
            Action? onAssignmentChanged = null,
            Action<string, IReadOnlyList<NRole>>? applyRolesBatch = null,
            Func<(IDisposable Scope, Func<NRole, string?> ReadDefault)>? createDefaultReaderScope = null,
            CancellationToken cancellationToken = default)
        {
            return TrySwitchRolesAsync(targetDeviceId, null, outputRoles, applyConfiguredRoles, getDefaultPlaybackDevice,
                logger, opId, contextMethod, true, false, false, onAssignmentChanged, applyRolesBatch, createDefaultReaderScope, cancellationToken);
        }

        public static Task<bool> TrySwitchInputRolesAsync(
            string targetDeviceId,
            string targetName,
            IReadOnlyList<NRole> inputRoles,
            Action<string, NRole> applyConfiguredRoles,
            Func<NRole, string?> getDefaultRecordingDevice,
            Logger logger,
            string opId,
            string contextMethod,
            bool emitVerifyRetryWarning,
            bool traceComRetry,
            Action? onAssignmentChanged = null,
            Action<string, IReadOnlyList<NRole>>? applyRolesBatch = null,
            Func<(IDisposable Scope, Func<NRole, string?> ReadDefault)>? createDefaultReaderScope = null,
            CancellationToken cancellationToken = default)
        {
            return TrySwitchRolesAsync(targetDeviceId, targetName, inputRoles, applyConfiguredRoles, getDefaultRecordingDevice,
                logger, opId, contextMethod, false, emitVerifyRetryWarning, traceComRetry, onAssignmentChanged, applyRolesBatch, createDefaultReaderScope, cancellationToken);
        }

        private static async Task<bool> TrySwitchRolesAsync(
            string targetDeviceId,
            string? targetName,
            IReadOnlyList<NRole> roles,
            Action<string, NRole> applyRole,
            Func<NRole, string?> getDefaultDeviceId,
            Logger logger,
            string opId,
            string contextMethod,
            bool isOutput,
            bool emitVerifyRetryWarning,
            bool traceComRetry,
            Action? onAssignmentChanged,
            Action<string, IReadOnlyList<NRole>>? applyRolesBatch,
            Func<(IDisposable Scope, Func<NRole, string?> ReadDefault)>? createDefaultReaderScope,
            CancellationToken cancellationToken)
        {
            using var trace = OperationTrace.Start(isOutput ? "endpoint-output-roles" : "endpoint-input-roles", logger, OperationTrace.CurrentId ?? opId);
            ArgumentException.ThrowIfNullOrWhiteSpace(targetDeviceId);
            ArgumentNullException.ThrowIfNull(roles);
            ArgumentNullException.ThrowIfNull(applyRole);
            ArgumentNullException.ThrowIfNull(getDefaultDeviceId);
            if (roles.Count == 0) return false;

            Dictionary<NRole, string?> originalAssignments = [];
            bool capturedOriginals = false;

            bool success = false;
            HashSet<NRole> attemptedRoles = [];
            HashSet<NRole> verifiedRoles = [];
            var stopwatch = Stopwatch.StartNew();
            double applyMs = 0;
            double verifyMs = 0;
            double retryDelayMs = 0;
            int attemptsUsed = 0;
            string result = "verify-failed";

            try
            {
                for (int attempt = 1; attempt <= RuntimeTuningConfig.SwitchMaxRetries && !success; attempt++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    attemptsUsed = attempt;
                    try
                    {
                        (bool Verified, bool AssignmentChanged, double ApplyMs, double VerifyMs) =
                            await RunOnIsolatedComThreadAsync(() =>
                            {
                                (IDisposable? readerScope, Func<NRole, string?> readDefault) = createDefaultReaderScope != null
                                    ? createDefaultReaderScope()
                                    : (null, getDefaultDeviceId);
                                using (readerScope)
                                {
                                    if (!capturedOriginals)
                                    {
                                        foreach (NRole role in roles)
                                        {
                                            if (originalAssignments.ContainsKey(role)) continue;
                                            cancellationToken.ThrowIfCancellationRequested();
                                            originalAssignments[role] = ReadDefaultDeviceId(readDefault, role);
                                        }
                                        capturedOriginals = true;
                                    }

                                    var phaseStopwatch = Stopwatch.StartNew();
                                    // A role that was already verified may have been changed by Windows or the user.
                                    foreach (NRole role in verifiedRoles)
                                    {
                                        cancellationToken.ThrowIfCancellationRequested();
                                        if (!string.Equals(ReadDefaultDeviceId(readDefault, role), targetDeviceId, StringComparison.OrdinalIgnoreCase))
                                            return (false, true, 0d, phaseStopwatch.Elapsed.TotalMilliseconds);
                                    }

                                    if (applyRolesBatch != null && roles.Count > 1)
                                    {
                                        List<NRole> pendingRoles = [with(roles.Count)];
                                        foreach (NRole role in roles)
                                        {
                                            cancellationToken.ThrowIfCancellationRequested();
                                            if (verifiedRoles.Contains(role)) continue;
                                            attemptedRoles.Add(role);
                                            pendingRoles.Add(role);
                                        }
                                        if (pendingRoles.Count > 0)
                                        {
                                            applyRolesBatch(targetDeviceId, pendingRoles);
                                        }
                                    }
                                    else
                                    {
                                        foreach (NRole role in roles)
                                        {
                                            cancellationToken.ThrowIfCancellationRequested();
                                            if (verifiedRoles.Contains(role)) continue;
                                            attemptedRoles.Add(role);
                                            applyRole(targetDeviceId, role);
                                        }
                                    }

                                    double measuredApplyMs = phaseStopwatch.Elapsed.TotalMilliseconds;
                                    bool verified = true;
                                    foreach (NRole role in roles)
                                    {
                                        cancellationToken.ThrowIfCancellationRequested();
                                        if (!string.Equals(ReadDefaultDeviceId(readDefault, role), targetDeviceId, StringComparison.OrdinalIgnoreCase))
                                        {
                                            if (verifiedRoles.Contains(role))
                                                return (false, true, measuredApplyMs, phaseStopwatch.Elapsed.TotalMilliseconds - measuredApplyMs);
                                            verified = false;
                                        }
                                        else verifiedRoles.Add(role);
                                    }

                                    return (verified, false, measuredApplyMs, phaseStopwatch.Elapsed.TotalMilliseconds - measuredApplyMs);
                                }
                            }, nameof(TrySwitchRolesAsync), cancellationToken);

                        cancellationToken.ThrowIfCancellationRequested();
                        success = Verified;
                        applyMs += ApplyMs;
                        verifyMs += VerifyMs;
                        if (AssignmentChanged)
                        {
                            result = "assignment-changed";
                            break;
                        }
                        if (!success && attempt < RuntimeTuningConfig.SwitchMaxRetries)
                        {
                            if (isOutput && logger.IsEnabled(LogLevel.Debug))
                                logger.Debug("AudioDeviceService", () => $"{AppConstants.Audio.LogEvents.OutputSwitch.VerifyRetry} | opId={opId} attempt={attempt}");
                            else if (!isOutput && emitVerifyRetryWarning)
                                logger.Warning("AudioDeviceService", () => $"{AppConstants.Audio.LogEvents.InputSwitch.Retry} | opId={opId} attempt={attempt}");

                            double delayStartMs = stopwatch.Elapsed.TotalMilliseconds;
                            await Task.Delay(RuntimeTuningConfig.SwitchRetryDelayMs, cancellationToken);
                            retryDelayMs += stopwatch.Elapsed.TotalMilliseconds - delayStartMs;
                        }
                    }
                    catch (COMException ex) when (attempt < RuntimeTuningConfig.SwitchMaxRetries)
                    {
                        result = "com-retry";
                        if (isOutput || !traceComRetry)
                        {
                            string eventName = isOutput ? AppConstants.Audio.LogEvents.OutputSwitch.ComRetry : AppConstants.Audio.LogEvents.InputSwitch.ComRetry;
                            logger.Warning("AudioDeviceService", () => $"{eventName} | opId={opId} attempt={attempt}", contextMethod, ex);
                        }
                        else if (logger.IsEnabled(LogLevel.Trace))
                        {
                            logger.Trace("AudioDeviceService", () => $"{AppConstants.Audio.LogEvents.InputSwitch.ComRetry} | opId={opId} attempt={attempt} target={LogPrivacy.Device(targetName)} targetId={LogPrivacy.Id(targetDeviceId)}");
                        }

                        double delayStartMs = stopwatch.Elapsed.TotalMilliseconds;
                        await Task.Delay(RuntimeTuningConfig.SwitchRetryMaxDelayMs, cancellationToken);
                        retryDelayMs += stopwatch.Elapsed.TotalMilliseconds - delayStartMs;
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        result = "canceled";
                        throw;
                    }
                    catch (Exception ex) when (attempt < RuntimeTuningConfig.SwitchMaxRetries)
                    {
                        result = ex.GetType().Name;
                        if (logger.IsEnabled(LogLevel.Trace))
                        {
                            string eventName = isOutput ? AppConstants.Audio.LogEvents.OutputSwitch.VerifyFailed : AppConstants.Audio.LogEvents.InputSwitch.VerifyFailed;
                            logger.Trace("AudioDeviceService", () => $"{eventName} | opId={opId} attempt={attempt} reason={ex.GetType().Name}");
                        }

                        double delayStartMs = stopwatch.Elapsed.TotalMilliseconds;
                        await Task.Delay(RuntimeTuningConfig.SwitchRetryDelayMs, cancellationToken);
                        retryDelayMs += stopwatch.Elapsed.TotalMilliseconds - delayStartMs;
                    }
                }

                if (success)
                {
                    result = "success";
                    ManualSwitchReceipt.Capture(isOutput, targetDeviceId, originalAssignments);
                }
                if (result == "assignment-changed") onAssignmentChanged?.Invoke();
                trace.Complete(result);
                return success;
            }
            finally
            {
                if (!success && attemptedRoles.Count > 0)
                    await TryRollbackAsync(targetDeviceId, attemptedRoles, originalAssignments, applyRole, getDefaultDeviceId, logger, opId, contextMethod);

                if (logger.IsEnabled(LogLevel.Debug))
                {
                    string eventName = isOutput ? AppConstants.Audio.LogEvents.OutputSwitch.EnginePhases : AppConstants.Audio.LogEvents.InputSwitch.EnginePhases;
                    logger.Debug("AudioDeviceService", () => $"{eventName} | opId={opId} attempts={attemptsUsed} applyMs={applyMs:F1} verifyMs={verifyMs:F1} retryDelayMs={retryDelayMs:F1} totalMs={stopwatch.Elapsed.TotalMilliseconds:F1} result={result}");
                }
            }
        }

        private static async Task TryRollbackAsync(
            string targetDeviceId,
            HashSet<NRole> attemptedRoles,
            IReadOnlyDictionary<NRole, string?> originalAssignments,
            Action<string, NRole> applyRole,
            Func<NRole, string?> getDefaultDeviceId,
            Logger logger,
            string opId,
            string contextMethod)
        {
            try
            {
                await RunOnIsolatedComThreadAsync(() =>
                {
                    foreach ((NRole role, string? originalDeviceId) in originalAssignments)
                    {
                        if (!attemptedRoles.Contains(role) || string.IsNullOrWhiteSpace(originalDeviceId)
                            || string.Equals(originalDeviceId, targetDeviceId, StringComparison.OrdinalIgnoreCase)) continue;
                        try
                        {
                            // Leave newer choices by Windows or another app alone when rolling back our partial switch.
                            if (!string.Equals(ReadDefaultDeviceId(getDefaultDeviceId, role), targetDeviceId, StringComparison.OrdinalIgnoreCase))
                            {
                                logger.Debug("AudioDeviceService", () => $"role-switch-rollback-skipped | opId={opId} role={role} reason=assignment-changed");
                                continue;
                            }
                            applyRole(originalDeviceId, role);
                        }
                        catch (Exception ex)
                        {
                            logger.Warning("AudioDeviceService", () => $"Role switch rollback failed | opId={opId} role={role}", contextMethod, ex);
                        }
                    }

                    return true;
                }, nameof(TryRollbackAsync), CancellationToken.None);
            }
            catch (Exception rollbackException)
            {
                logger.Warning("AudioDeviceService", () => $"Role switch rollback failed | opId={opId}", contextMethod, rollbackException);
            }
        }
    }
}
