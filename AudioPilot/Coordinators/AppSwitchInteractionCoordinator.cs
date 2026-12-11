namespace AudioPilot.Coordinators
{
    internal static class AppSwitchInteractionCoordinator
    {
        public static async Task<ResumeHotkeyRegistrationResult> RegisterResumeHotkeysOnDispatcherAsync(
            Func<Func<ResumeHotkeyRegistrationResult>, Task<ResumeHotkeyRegistrationResult>> executeOnDispatcherAsync,
            Func<HotkeyRegistrationResult> registerHotkeys,
            Func<RoutineHotkeyRegistrationResult> registerRoutineHotkeys)
        {
            return await executeOnDispatcherAsync(() =>
            {
                HotkeyRegistrationResult result = registerHotkeys();
                RoutineHotkeyRegistrationResult routineResult = registerRoutineHotkeys();
                return MapResumeHotkeyRegistrationResult(result, !routineResult.HasFailures);
            });
        }

        public static ResumeHotkeyRegistrationResult MapResumeHotkeyRegistrationResult(HotkeyRegistrationResult result, bool routineHotkeysRegistered = true)
        {
            return new ResumeHotkeyRegistrationResult(
                result.ToggleAppVisibility.Registered,
                result.Media.Registered,
                result.Mute.Registered,
                result.ListenToInput.Registered,
                result.VolumeStep.Registered,
                result.Switch.Output.Registered,
                result.Switch.Input.Registered,
                result.Switch.OutputReverse.Registered,
                result.Switch.InputReverse.Registered,
                routineHotkeysRegistered,
                result.ShowAudioStatus.Registered, result.QuickDevicePicker.Registered, result.VolumeMixer.Registered);
        }
    }
}
