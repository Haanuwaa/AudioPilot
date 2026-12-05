using AudioPilot.Models;
using AudioPilot.Services.Routines;

namespace AudioPilot.Cli
{
    public static class CliRoutineExecutionPolicy
    {
        internal const string TargetAppUnavailableCode = "routine-target-app-unavailable";
        internal static bool TryResolveManualRunProcessId(
            AudioRoutine routine,
            IRoutineProcessSnapshotProvider snapshotProvider,
            out int? processId,
            out string? errorCode,
            out string? errorMessage,
            bool includeParentProcessId = false)
        {
            ArgumentNullException.ThrowIfNull(snapshotProvider);

            processId = null;
            errorCode = null;
            errorMessage = null;

            if (!RequiresRunningTargetApplication(routine))
            {
                return true;
            }

            RoutineProcessSnapshotCaptureOptions captureOptions = GetCaptureOptionsForTriggerTarget(routine.TargetAppPath);
            if (includeParentProcessId)
            {
                captureOptions |= RoutineProcessSnapshotCaptureOptions.IncludeParentProcessId;
            }

            List<RoutineProcessSnapshot> processSnapshots = snapshotProvider.CaptureAll(captureOptions);
            processId = FindRunningProcessId(routine.TargetAppPath, processSnapshots);
            if (processId is > 0)
            {
                return true;
            }

            string applicationName = GetApplicationDisplayName(routine.TargetAppPath);
            bool unknown = RoutineApplicationRouting.GetApplicationPresence(routine.TargetAppPath, processSnapshots) == null;
            errorCode = unknown ? TargetAppUnavailableCode : "routine-target-app-not-running";
            errorMessage = unknown ? $"The running state of target application '{applicationName}' could not be determined."
                : $"Routine '{routine.Name}' requires the target application '{applicationName}' to be running.";
            return false;
        }

        public static bool RequiresRunningTargetApplication(AudioRoutine? routine)
        {
            return routine != null
                && routine.RouteToApplication;
        }

        public static string GetApplicationDisplayName(string? triggerAppPath)
        {
            return RoutineTriggerPathHelper.GetTriggerDisplayName(triggerAppPath);
        }

        internal static RoutineProcessSnapshotCaptureOptions GetCaptureOptionsForTriggerTarget(string? triggerAppPath)
        {
            return RoutineTriggerPathHelper.LooksLikePackagedAppId(triggerAppPath)
                ? RoutineProcessSnapshotCaptureOptions.IncludeAppUserModelId
                : RoutineProcessSnapshotCaptureOptions.None;
        }

        private static int? FindRunningProcessId(string? triggerAppPath, IReadOnlyList<RoutineProcessSnapshot> processSnapshots)
        {
            if (RoutineTriggerPathHelper.LooksLikeExecutablePath(triggerAppPath))
            {
                string normalizedTriggerPath = RoutineTriggerPathHelper.NormalizeExecutablePath(triggerAppPath);
                List<RoutineProcessSnapshot> matches =
                [
                    .. processSnapshots.Where(snapshot =>
                        snapshot.ProcessId > 0 &&
                        RoutineTriggerPathHelper.IsExecutablePathMatch(snapshot.ExecutablePath, normalizedTriggerPath)),
                ];
                return RoutineApplicationRouting.SelectPreferredRootProcessId(matches);
            }

            if (RoutineTriggerPathHelper.LooksLikePackagedAppId(triggerAppPath))
            {
                List<RoutineProcessSnapshot> matches =
                [
                    .. processSnapshots.Where(snapshot =>
                        snapshot.ProcessId > 0 &&
                        RoutineTriggerPathHelper.IsPackagedAppMatch(triggerAppPath, snapshot.AppUserModelId, snapshot.ExecutablePath)),
                ];
                return RoutineApplicationRouting.SelectPreferredRootProcessId(matches);
            }

            return null;
        }
    }
}
