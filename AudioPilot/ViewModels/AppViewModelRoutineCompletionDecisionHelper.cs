using AudioPilot.Localization;
using AudioPilot.Models;

namespace AudioPilot.ViewModels;

internal static class AppViewModelRoutineCompletionDecisionHelper
{
    internal readonly record struct RoutineCompletionDecision(
        bool ShowSuccessOverlay = false,
        AppViewModelRoutineOverlayHelper.RoutineSuccessOverlayPlan SuccessOverlayPlan = default,
        bool ShowFailureOverlay = false,
        AppViewModelRoutineOverlayHelper.RoutineFailureOverlayPlan FailureOverlayPlan = default);

    internal static RoutineCompletionDecision Decide(
        bool showOverlay, string? routineName, string? configuredOutputName, string? configuredInputName,
        RoutineExecutionResult result, LocalizationService? localization = null)
    {
        if (!showOverlay) return default;
        if (!result.Success)
        {
            bool showFailure = AppViewModelRoutineOverlayHelper.TryBuildRoutineFailureOverlayPlan(
                routineName, configuredOutputName, configuredInputName, result.Output.DeviceName, result.Input.DeviceName,
                result.Output.Succeeded, result.Input.Succeeded, out var failurePlan, localization);
            return new(ShowFailureOverlay: showFailure, FailureOverlayPlan: failurePlan);
        }
        if (result.AwaitingAppCompletion) return default;
        bool showSuccess = AppViewModelRoutineOverlayHelper.TryBuildRoutineSuccessOverlayPlan(
            routineName, result.Output.DeviceName, result.Input.DeviceName, out var successPlan);
        return new(ShowSuccessOverlay: showSuccess, SuccessOverlayPlan: successPlan);
    }
}
