using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.ViewModels;

namespace AudioPilot.Coordinators
{
    internal readonly record struct RoutineSaveValidationResult(
        bool CanProceed,
        string? WarningMessage,
        string WarningCaption,
        bool RequiresConfirmation = false,
        string? ConfirmationMessage = null,
        string ConfirmationCaption = DialogText.Captions.Confirm)
    {
        internal Func<LocalizationService, string>? WarningPresentation { get; init; }
    }

    internal static class AppRoutineSaveEntryCoordinator
    {
        public static RoutineSaveValidationResult ValidateSave(
            Settings? cachedSettings,
            Settings? newSettings,
            Func<Settings, SettingsCommitValidationResult> validateSettingsForCommit,
            LocalizationService? language = null)
        {
            if (cachedSettings == null)
            {
                return new RoutineSaveValidationResult(
                    false,
                    "Settings are not loaded yet. Please try again after initialization completes.",
                    DialogText.Captions.Warning)
                {
                    WarningPresentation = language => language["Validation_SettingsNotLoaded"],
                };
            }

            ArgumentNullException.ThrowIfNull(newSettings);

            SettingsCommitValidationResult commitValidation = validateSettingsForCommit(newSettings);
            if (commitValidation.HasBlockingIssues)
            {
                return new RoutineSaveValidationResult(
                    false,
                    DialogText.Messages.BuildInvalidSettingsBeforeSaving(commitValidation.BlockingMessages),
                    DialogText.Captions.InvalidSettings)
                {
                    WarningPresentation = language => language["Message_PleaseFixTheseSettingsBeforeSaving"] + "\n" +
                        (commitValidation.MessagePresentation?.Invoke(language) ?? string.Join("\n", commitValidation.BlockingMessages)),
                };
            }

            IReadOnlyList<string> conflictWarnings = AppViewModelRoutineConflictHelper.BuildDistinctConflictWarnings(newSettings.Routines.Items, language);
            if (conflictWarnings.Count > 0)
            {
                return new RoutineSaveValidationResult(
                    true,
                    null,
                    DialogText.Captions.Success,
                    RequiresConfirmation: true,
                    ConfirmationMessage: DialogText.Messages.BuildRoutineConflictSaveConfirmation(conflictWarnings),
                    ConfirmationCaption: DialogText.Captions.Warning);
            }

            return new RoutineSaveValidationResult(true, null, DialogText.Captions.Success);
        }

        public static void RunSaveSuccessSideEffects(
            Settings newSettings,
            Action persistUiState,
            Action<Settings> registerRoutineHotkeys,
            Action<IEnumerable<AudioRoutine>?> applyRoutinesFromSettings,
            Action<string, string> showSuccess)
        {
            persistUiState();
            applyRoutinesFromSettings(newSettings.Routines?.Items);
            registerRoutineHotkeys(newSettings);
            showSuccess("Routine changes applied successfully.", DialogText.Captions.Success);
        }

        public static async Task<bool> ShouldProceedWithConfirmationAsync(RoutineSaveValidationResult validationResult, Func<string, string, Task<AppDialogResult>> showConfirmation)
        {
            if (!validationResult.RequiresConfirmation)
            {
                return true;
            }

            return await showConfirmation(
                validationResult.ConfirmationMessage ?? string.Empty,
                validationResult.ConfirmationCaption) == AppDialogResult.Confirmed;
        }
    }
}
