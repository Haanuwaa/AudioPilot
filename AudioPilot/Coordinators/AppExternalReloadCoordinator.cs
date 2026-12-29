using AudioPilot.Models;

namespace AudioPilot.Coordinators
{
    internal readonly record struct ExternalReloadDependencies(
        Action<Settings> CacheAndApplyRuntimeConfig,
        Action<Settings> ApplyCollectionsAndSwitchHotkeys,
        Action<Settings> ApplyAppearanceAndOverlayDrafts,
        Func<HotkeyRegistrationResult> RegisterHotkeys,
        Action<HotkeyRegistrationResult> LogHotkeyResults,
        Action RegisterRoutineHotkeys,
        Action<Settings> ApplyRuntimeState,
        Action SyncSettingsDrafts);

    internal static class AppExternalReloadCoordinator
    {
        public static void Apply(Settings newSettings, ExternalReloadDependencies dependencies)
        {
            dependencies.CacheAndApplyRuntimeConfig(newSettings);
            dependencies.ApplyCollectionsAndSwitchHotkeys(newSettings);
            dependencies.ApplyAppearanceAndOverlayDrafts(newSettings);

            HotkeyRegistrationResult registrationResult = dependencies.RegisterHotkeys();
            dependencies.LogHotkeyResults(registrationResult);
            dependencies.RegisterRoutineHotkeys();

            dependencies.ApplyRuntimeState(newSettings);
            dependencies.SyncSettingsDrafts();
        }
    }
}
