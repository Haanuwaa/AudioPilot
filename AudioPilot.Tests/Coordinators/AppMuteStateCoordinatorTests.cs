using AudioPilot.Coordinators;
using AudioPilot.Logging;

namespace AudioPilot.Tests.Coordinators;

public sealed class AppMuteStateCoordinatorTests
{
    [Fact]
    public void ResolveDeafenChange_ClearsIndividualMuteFlags_AndNotifiesAllProperties()
    {
        MuteStateChangePlan plan = AppMuteStateCoordinator.ResolveDeafenChange(true);

        Assert.True(plan.DeviceMuteMicrophone);
        Assert.True(plan.DeviceMutePlayback);
        Assert.True(plan.NewDeafen);
        Assert.False(plan.NewMuteInput);
        Assert.False(plan.NewMuteOutput);
        Assert.Equal(LogLevel.Info, plan.LogLevel);
        Assert.Contains(nameof(AudioPilot.ViewModels.AppViewModel.Deafen), plan.PropertyNamesToNotify);
        Assert.Contains(nameof(AudioPilot.ViewModels.AppViewModel.MuteInput), plan.PropertyNamesToNotify);
        Assert.Contains(nameof(AudioPilot.ViewModels.AppViewModel.MuteOutput), plan.PropertyNamesToNotify);
    }

    [Fact]
    public void ResolveMuteInputChange_PreservesPlaybackMuteWhenDeafened()
    {
        MuteStateChangePlan plan = AppMuteStateCoordinator.ResolveMuteInputChange(
            value: false,
            deafenValue: true,
            currentMuteOutput: false);

        Assert.True(plan.DeviceMuteMicrophone);
        Assert.True(plan.DeviceMutePlayback);
        Assert.True(plan.NewDeafen);
        Assert.False(plan.NewMuteInput);
    }

    [Fact]
    public void ResolveMuteOutputChange_UsesCurrentMicMuteForDeviceMutePlan()
    {
        MuteStateChangePlan plan = AppMuteStateCoordinator.ResolveMuteOutputChange(
            value: false,
            deafenValue: false,
            currentMuteInput: true);

        Assert.True(plan.DeviceMuteMicrophone);
        Assert.False(plan.DeviceMutePlayback);
        Assert.True(plan.NewMuteInput);
        Assert.False(plan.NewMuteOutput);
        Assert.Equal(LogLevel.Trace, plan.LogLevel);
    }
}
