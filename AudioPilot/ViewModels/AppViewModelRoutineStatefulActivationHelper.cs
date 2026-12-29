using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Routines;

namespace AudioPilot.ViewModels
{
    internal readonly record struct RoutineStatefulActivationExecutionResult(
        RoutineExecutionResult Result,
        RoutineAudioRestoreSnapshot? RestoreSnapshot)
    {
        public bool HasRestoreSnapshot => RestoreSnapshot.HasValue;
    }

    internal static class AppViewModelRoutineStatefulActivationHelper
    {
        public static async Task<RoutineStatefulActivationExecutionResult> ExecuteAsync(
            AudioRoutine routine,
            int? rootProcessId,
            bool showOverlay,
            string executionSource,
            Logger logger,
            Func<AudioRoutine, RoutineAudioRestoreSnapshot?> captureRestoreSnapshot,
            Func<AudioRoutine, bool, int?, string, Task<RoutineExecutionResult>> executeRoutineAsync,
            Action<AudioRoutine, int?, RoutineAudioRestoreSnapshot?> registerRoutineStatefulSession,
            Func<AudioRoutine, string, bool, int?, string> buildExecutionLogContext,
            Func<RoutineExecutionResult, string> buildRoutineExecutionResultLogContext,
            bool trackLifetime = true,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(routine);
            ArgumentNullException.ThrowIfNull(logger);
            ArgumentNullException.ThrowIfNull(captureRestoreSnapshot);
            ArgumentNullException.ThrowIfNull(executeRoutineAsync);
            ArgumentNullException.ThrowIfNull(registerRoutineStatefulSession);
            ArgumentNullException.ThrowIfNull(buildExecutionLogContext);
            ArgumentNullException.ThrowIfNull(buildRoutineExecutionResultLogContext);

            cancellationToken.ThrowIfCancellationRequested();
            // The per-app transaction owns all speech reductions. No endpoint snapshot or
            // timestamped routine trace is needed for a conversational turn.
            bool speech = routine.Speech != null && executionSource == "application-playback";
            // Snapshot reads can synchronously wait for device/COM work. Keep presentation callbacks on the caller.
            RoutineAudioRestoreSnapshot? restoreSnapshot = trackLifetime && !speech
                ? await Task.Run(() => captureRestoreSnapshot(routine), cancellationToken) : null;
            cancellationToken.ThrowIfCancellationRequested();

            if (!speech)
                logger.Info(
                    "AppViewModel",
                    () => $"routine-execution-resolved-process-started | {buildExecutionLogContext(routine, executionSource, showOverlay, rootProcessId)} hasRestoreSnapshot={restoreSnapshot.HasValue}");

            RoutineExecutionResult result = await executeRoutineAsync(routine, showOverlay, rootProcessId, executionSource);
            // A volume setter can succeed even when verification fails. Keep its
            // conditional restore until release instead of unwinding it on activation.
            if (trackLifetime && routine.IsStatefulTrigger &&
                (result.Success || result.HasPartialSuccess || result.HasPerAppRoutingContinuation || result.Volume.HasPendingRestore))
            {
                registerRoutineStatefulSession(routine, rootProcessId, restoreSnapshot);
            }

            if (!speech)
                logger.Info(
                    "AppViewModel",
                    () => $"routine-execution-resolved-process-completed | {buildExecutionLogContext(routine, executionSource, showOverlay, rootProcessId)} {buildRoutineExecutionResultLogContext(result)} hasRestoreSnapshot={restoreSnapshot.HasValue} statefulTrigger={routine.IsStatefulTrigger}");

            return new RoutineStatefulActivationExecutionResult(result, restoreSnapshot);
        }
    }
}
