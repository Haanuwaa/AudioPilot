namespace AudioPilot.Models
{
    internal readonly record struct RoutineDeviceStageResult(
        bool? Succeeded = null,
        string? DeviceName = null,
        string? FailureDetail = null,
        bool AppRouteApplied = false,
        bool ReconnectAttempted = false,
        bool ReconnectSucceeded = false)
    {
        internal string? AppliedRouteId { get; init; }
    }

    internal readonly record struct RoutineCommunicationsStageResult(
        bool? OutputSucceeded = null,
        bool? InputSucceeded = null,
        string? FailureDetail = null);

    internal readonly record struct RoutineVolumeStageResult(
        bool? OutputSucceeded = null,
        bool? InputSucceeded = null)
    {
        internal bool HasPendingRestore { get; init; }
    }

    internal readonly record struct RoutineMuteStageResult(
        bool? OutputSucceeded = null,
        bool? InputSucceeded = null,
        string? FailureDetail = null);

    internal readonly record struct RoutineInputMonitoringStageResult(
        bool? Succeeded = null,
        string? FailureDetail = null);

    internal readonly record struct RoutineAppAudioStageResult(
        bool? Succeeded = null,
        bool Applied = false,
        string? FailureDetail = null,
        IReadOnlyCollection<uint>? AppliedProcessIds = null,
        bool RulesApplied = false,
        IReadOnlyCollection<string>? AppliedRuleSessionKeys = null);

    internal readonly record struct RoutineExecutionResult(
        bool Success,
        RoutineDeviceStageResult Output = default,
        RoutineDeviceStageResult Input = default,
        RoutineCommunicationsStageResult Communications = default,
        RoutineVolumeStageResult Volume = default,
        RoutineMuteStageResult Mute = default,
        RoutineInputMonitoringStageResult InputMonitoring = default,
        RoutineAppAudioStageResult AppAudio = default,
        bool Skipped = false,
        string? SkipCode = null,
        string? SkipReason = null,
        bool AwaitingAppCompletion = false,
        int? RoutingProcessId = null,
        double? ElapsedMs = null,
        Services.Routines.RoutineAudioRestoration? AudioRestoration = null,
        bool OwnsRoleRestoration = false,
        bool OwnsVolumeRestoration = false,
        bool OnlyExpectedActionsFailed = false,
        bool AudioChanged = false)
    {
        internal IReadOnlyList<Services.Routines.RoutineLaunchRoute>? LaunchRoutes { get; init; }
        public bool HasPerAppRoutingContinuation => AwaitingAppCompletion || Output.AppRouteApplied || Input.AppRouteApplied || AppAudio.Applied;
        internal bool IsExpectedAutomaticSkip => Skipped || SkipCode != null || OnlyExpectedActionsFailed;
        internal bool CanPlayCompletionSound => Success && !Skipped && SkipCode == null && !AwaitingAppCompletion && AudioChanged;

        public bool HasPartialSuccess
        {
            get
            {
                bool anySucceeded = false;
                bool anyFailed = false;
                Check(Communications.OutputSucceeded, ref anySucceeded, ref anyFailed);
                Check(Communications.InputSucceeded, ref anySucceeded, ref anyFailed);
                Check(Output.Succeeded, ref anySucceeded, ref anyFailed);
                Check(Input.Succeeded, ref anySucceeded, ref anyFailed);
                Check(Volume.OutputSucceeded, ref anySucceeded, ref anyFailed);
                Check(Volume.InputSucceeded, ref anySucceeded, ref anyFailed);
                Check(Mute.OutputSucceeded, ref anySucceeded, ref anyFailed);
                Check(Mute.InputSucceeded, ref anySucceeded, ref anyFailed);
                Check(InputMonitoring.Succeeded, ref anySucceeded, ref anyFailed);
                Check(AppAudio.Succeeded, ref anySucceeded, ref anyFailed);
                anySucceeded |= AppAudio.RulesApplied;
                return anySucceeded && anyFailed;

                static void Check(bool? outcome, ref bool succeeded, ref bool failed)
                {
                    if (outcome == true) succeeded = true;
                    else if (outcome == false) failed = true;
                }
            }
        }
    }
}
