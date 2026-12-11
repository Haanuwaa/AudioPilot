using AudioPilot.Coordinators;
using AudioPilot.Models;

namespace AudioPilot.Tests.Coordinators;

public sealed class AppExternalReloadCoordinatorTests
{
    [Fact]
    public void Apply_ExecutesExpectedReloadSequence()
    {
        List<string> calls = [];
        Settings settings = new()
        {
            DeviceSwitching = new DeviceSwitchingSettings
            {
                Output = new DeviceSwitchingOutputSettings
                {
                    CycleDevices = [new CycleDevice { Id = "out-1", Name = "Speakers" }]
                },
                Input = new DeviceSwitchingInputSettings
                {
                    CycleDevices = [new CycleDevice { Id = "in-1", Name = "Mic" }]
                }
            },
            Routines = new RoutinesSettings
            {
                Items = [new AudioRoutine { Id = "routine-1", Name = "Routine" }]
            }
        };

        AppExternalReloadCoordinator.Apply(
            settings,
            new ExternalReloadDependencies(
                _ => calls.Add("cache-and-runtime"),
                _ => calls.Add("collections-and-switch-hotkeys"),
                _ => calls.Add("appearance-and-overlay-drafts"),
                () =>
                {
                    calls.Add("register-hotkeys");
                    return HotkeyRegistrationResult.AllRegistered;
                },
                _ => calls.Add("log-hotkeys"),
                () => calls.Add("register-routine-hotkeys"),
                _ => calls.Add("apply-runtime-state"),
                () => calls.Add("sync-drafts")));

        Assert.Equal(
            [
                "cache-and-runtime", "collections-and-switch-hotkeys", "appearance-and-overlay-drafts",
                "register-hotkeys", "log-hotkeys", "register-routine-hotkeys",
                "apply-runtime-state", "sync-drafts"
            ],
            calls);
    }
}
