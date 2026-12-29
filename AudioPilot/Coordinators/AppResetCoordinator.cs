using AudioPilot.Constants;

namespace AudioPilot.Coordinators
{
    internal enum ResetDialogKind
    {
        None,
        Info,
        Success,
        Error,
    }

    internal readonly record struct ResetDefaultsPromptPlan(
        bool ShouldSkip,
        string? DialogMessage,
        string DialogCaption,
        AppDialogKind DialogKind);

    internal readonly record struct ResetPerAppRoutingDialogPlan(
        ResetDialogKind Kind,
        string Message,
        string Caption);

    internal static class AppResetCoordinator
    {
        public static ResetDefaultsPromptPlan BuildResetDefaultsPromptPlan(
            bool settingsFileExists,
            bool hasDevicesSelected,
            bool hasRoutines,
            bool hasHotkey,
            bool hasStartup,
            bool hasUnsavedChanges = false)
        {
            if (!hasUnsavedChanges && AppSettingsWorkflowCoordinator.ShouldSkipReset(settingsFileExists, hasDevicesSelected, hasRoutines, hasHotkey, hasStartup))
            {
                return new ResetDefaultsPromptPlan(
                    ShouldSkip: true,
                    DialogMessage: "There is nothing to reset. No settings have been saved or configured.",
                    DialogCaption: DialogText.Captions.NothingToReset,
                    DialogKind: AppDialogKind.Information);
            }

            List<string> resetSummary = AppSettingsWorkflowCoordinator.BuildResetSummary(hasDevicesSelected, hasRoutines, hasStartup, settingsFileExists, hasUnsavedChanges);
            return new ResetDefaultsPromptPlan(
                ShouldSkip: false,
                DialogMessage: "Reset AudioPilot to its defaults?\n\nThis will:\n" + string.Join("\n", resetSummary) + "\n\nWindows audio levels and logs will not be reset.",
                DialogCaption: DialogText.Captions.ResetToDefaults,
                DialogKind: AppDialogKind.Warning);
        }

        public static bool ShouldProceed(AppDialogResult result)
        {
            return result == AppDialogResult.Confirmed;
        }

        public static ResetPerAppRoutingDialogPlan BuildPerAppRoutingDialogPlan(PerAppAudioRoutingResetResult resetResult)
        {
            if (!resetResult.Success)
            {
                return new ResetPerAppRoutingDialogPlan(
                    ResetDialogKind.Error,
                    resetResult.HadAssignments
                        ? "Could not confirm the reset. Some apps may now use different devices. Check Volume mixer in Windows Settings."
                        : "Failed to reset per-application audio assignments.",
                    DialogText.Captions.ResetPerAppAudio);
            }

            if (!resetResult.HadAssignments)
            {
                return new ResetPerAppRoutingDialogPlan(
                    ResetDialogKind.Info,
                    "No per-application audio assignments were found in Windows.",
                    DialogText.Captions.ResetPerAppAudio);
            }

            return new ResetPerAppRoutingDialogPlan(
                ResetDialogKind.Success,
                "Per-application audio assignments were reset. Running applications may need to restart audio playback before they follow the default devices again.",
                DialogText.Captions.ResetPerAppAudio);
        }

        public static async Task ShowResetPerAppRoutingDialogAsync(
            ResetPerAppRoutingDialogPlan plan,
            Func<string, string, Task<AppDialogResult>> showInfo,
            Func<string, string, Task<AppDialogResult>> showSuccess,
            Func<string, string, Task<AppDialogResult>> showError)
        {
            switch (plan.Kind)
            {
                case ResetDialogKind.Info:
                    await showInfo(plan.Message, plan.Caption);
                    break;
                case ResetDialogKind.Success:
                    await showSuccess(plan.Message, plan.Caption);
                    break;
                case ResetDialogKind.Error:
                    await showError(plan.Message, plan.Caption);
                    break;
            }
        }

        public static string BuildResetSkipLogMessage()
        {
            return $"{AppConstants.Audio.LogEvents.ViewModel.App.ResetSkip} | reason=nothing-to-reset";
        }
    }
}
