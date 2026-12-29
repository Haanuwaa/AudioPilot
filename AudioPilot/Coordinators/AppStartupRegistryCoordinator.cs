using AudioPilot.Constants;
using AudioPilot.Logging;
using AudioPilot.Models;

namespace AudioPilot.Coordinators
{
    internal enum StartupInitAction
    {
        None,
        Add,
        Remove,
    }

    internal readonly record struct StartupInitPlan(
        StartupInitAction Action,
        string Reason,
        bool RunAtStartupValue,
        bool UseTaskScheduler);

    internal static class AppStartupRegistryCoordinator
    {
        /// <summary>
        /// Detects whether a queued startup toggle request is stale because a newer debounce source replaced it or the
        /// requested target state no longer matches the current state.
        /// </summary>
        internal static bool IsStaleDebounceRequest(
            CancellationTokenSource? activeDebounce,
            CancellationTokenSource requestDebounce,
            bool currentRunAtStartup,
            bool targetValue)
        {
            return !ReferenceEquals(activeDebounce, requestDebounce) || currentRunAtStartup != targetValue;
        }

        /// <summary>
        /// Resolves the startup-registration action needed to reconcile persisted settings, first-run behavior, and the
        /// current Run-key and Task Scheduler state.
        /// </summary>
        internal static StartupInitPlan BuildInitPlan(
            bool noSettingsFileExists,
            StartupSettings settings,
            StartupRegistrationSnapshot registration,
            bool observeOnly = false)
        {
            if (!registration.Available)
                return new(StartupInitAction.None, "registration-unavailable", settings.Enabled, settings.UseTaskScheduler);

            // Windows shares one Run value and one task across all copies. A different
            // target can be a working installation, even when our settings say "on".
            bool ownsActiveEntry = registration.RunMatches || (registration.TaskEnabled && registration.TaskMatches);
            if (!observeOnly && !noSettingsFileExists && !settings.Enabled)
                return new(ownsActiveEntry ? StartupInitAction.Remove : StartupInitAction.None,
                    "disabled-in-settings", false, settings.UseTaskScheduler);

            // A stale preference for the Run key must not bypass a task disabled in Windows.
            bool wouldBypassDisabledTask = !settings.UseTaskScheduler && registration.TaskMatches && !registration.TaskEnabled;
            if (observeOnly || noSettingsFileExists || registration.HasOtherTarget || wouldBypassDisabledTask)
            {
                if (registration.RunMatches)
                    return new(StartupInitAction.None, "matching-run-key", true, UseTaskScheduler: false);
                if (registration.TaskMatches)
                    return new(StartupInitAction.None, "matching-task", registration.TaskEnabled, UseTaskScheduler: true);
                return new(StartupInitAction.None, "no-matching-registration", false, settings.UseTaskScheduler);
            }

            if (registration.Matches(settings.UseTaskScheduler))
                return new(StartupInitAction.None, "settings-enabled-valid-entry", true, settings.UseTaskScheduler);
            return new(StartupInitAction.Add, "missing-or-invalid-entry", true, settings.UseTaskScheduler);
        }

        /// <summary>
        /// Updates the startup toggle and, when specified, the startup method in a normalized settings copy.
        /// </summary>
        internal static Settings CreateStartupUpdatedSettings(Settings sourceSettings, bool startupEnabled, bool? useTaskScheduler = null)
        {
            Settings updatedSettings = AppSettingsWorkflowCoordinator.CloneSettings(sourceSettings);
            updatedSettings.Startup.Enabled = startupEnabled;
            if (useTaskScheduler.HasValue) updatedSettings.Startup.UseTaskScheduler = useTaskScheduler.Value;
            return updatedSettings;
        }

        /// <summary>
        /// Executes the startup initialization plan and emits the appropriate sync log severity for corrective or
        /// first-run actions.
        /// </summary>
        internal static void ExecuteInitPlan(
            StartupInitPlan startupPlan,
            bool noSettingsFileExists,
            Action addToStartup,
            Action removeFromStartup,
            string startupRegistryOpId,
            Logger logger)
        {
            switch (startupPlan.Action)
            {
                case StartupInitAction.Add:
                    logger.Info("AppViewModel", () => $"{AppConstants.Audio.LogEvents.ViewModel.App.StartupRegistrySync} | opId={startupRegistryOpId} action=add reason={startupPlan.Reason}");
                    addToStartup();
                    break;
                case StartupInitAction.Remove:
                    logger.Warning("AppViewModel", () => $"{AppConstants.Audio.LogEvents.ViewModel.App.StartupRegistrySync} | opId={startupRegistryOpId} action=remove reason={startupPlan.Reason}");
                    removeFromStartup();
                    break;
                case StartupInitAction.None:
                    if (noSettingsFileExists)
                    {
                        string keepOrDisable = startupPlan.RunAtStartupValue ? "keep" : "disable";
                        logger.Info("AppViewModel", () => $"{AppConstants.Audio.LogEvents.ViewModel.App.StartupRegistrySync} | opId={startupRegistryOpId} action={keepOrDisable} reason={startupPlan.Reason}");
                    }
                    break;
            }
        }
    }
}
