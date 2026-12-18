using AudioPilot.Coordinators;

namespace AudioPilot.Tests.Coordinators;

public sealed class AppSwitchInteractionCoordinatorTests
{
    [Fact]
    public async Task RegisterResumeHotkeysOnDispatcherAsync_MapsResult_AndRegistersRoutineHotkeys()
    {
        int dispatcherCalls = 0;
        int routineRegistrationCalls = 0;

        ResumeHotkeyRegistrationResult result = await AppSwitchInteractionCoordinator.RegisterResumeHotkeysOnDispatcherAsync(
            callback =>
            {
                dispatcherCalls++;
                return Task.FromResult(callback());
            },
            () => new HotkeyRegistrationResult(
                ToggleAppVisibility: new(true),
                Media: new(false),
                Mute: new(true),
                ListenToInput: new(true),
                VolumeStep: new(true),
                Switch: new SwitchHotkeyRegistrationResult(
                    Output: new(true),
                    Input: new(false),
                    OutputReverse: new(true),
                    InputReverse: new(true))),
            () =>
            {
                routineRegistrationCalls++;
                return new RoutineHotkeyRegistrationResult(RegisteredGroupCount: 1, FailedGroupCount: 0, ActiveRoutineCount: 1);
            });

        Assert.Equal(1, dispatcherCalls);
        Assert.Equal(1, routineRegistrationCalls);
        Assert.True(result.ToggleAppVisibilityRegistered);
        Assert.False(result.MediaHotkeysRegistered);
        Assert.True(result.VolumeStepHotkeysRegistered);
        Assert.False(result.InputSwitchRegistered);
        Assert.Equal(2, result.FailedCount);
    }

    [Fact]
    public async Task RegisterResumeHotkeysOnDispatcherAsync_ReportsRoutineRegistrationFailures()
    {
        ResumeHotkeyRegistrationResult result = await AppSwitchInteractionCoordinator.RegisterResumeHotkeysOnDispatcherAsync(
            callback => Task.FromResult(callback()),
            () => HotkeyRegistrationResult.AllRegistered,
            () => new RoutineHotkeyRegistrationResult(RegisteredGroupCount: 0, FailedGroupCount: 1, ActiveRoutineCount: 1));

        Assert.False(result.RoutineHotkeysRegistered);
        Assert.False(result.AllSucceeded);
        Assert.Equal(1, result.FailedCount);
    }

}
