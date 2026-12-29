using AudioPilot.Coordinators;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Coordinators;

public sealed class AppSwitchPostRefreshCoordinatorTests
{
    [Fact]
    public async Task ExecuteOutputPostSwitchRefreshAsync_SkipsMixerRefresh_WhenWindowHidden()
    {
        using var loggerScope = new TestLoggerScope(nameof(AppSwitchPostRefreshCoordinatorTests), "switch-post-refresh-hidden.log");
        int cacheRefreshCalls = 0;
        int muteRefreshCalls = 0;
        int mixerRefreshCalls = 0;

        await AppSwitchPostRefreshCoordinator.ExecuteOutputPostSwitchRefreshAsync(
            new SwitchPostRefreshInput("switch:test", IsWindowVisible: false, IsCleaningUp: false),
            () => cacheRefreshCalls++,
            () =>
            {
                muteRefreshCalls++;
                return Task.CompletedTask;
            },
            () =>
            {
                mixerRefreshCalls++;
                return Task.CompletedTask;
            },
            loggerScope.Logger,
            CancellationToken.None);

        Assert.Equal(1, cacheRefreshCalls);
        Assert.Equal(1, muteRefreshCalls);
        Assert.Equal(0, mixerRefreshCalls);
    }

    [Fact]
    public async Task ExecuteOutputPostSwitchRefreshAsync_SkipsAllWork_WhenCleaningUp()
    {
        using var loggerScope = new TestLoggerScope(nameof(AppSwitchPostRefreshCoordinatorTests), "switch-post-refresh-cleanup.log");
        int cacheRefreshCalls = 0;

        await AppSwitchPostRefreshCoordinator.ExecuteOutputPostSwitchRefreshAsync(
            new SwitchPostRefreshInput("switch:test", IsWindowVisible: true, IsCleaningUp: true),
            () => cacheRefreshCalls++,
            static () => Task.CompletedTask,
            static () => Task.CompletedTask,
            loggerScope.Logger,
            CancellationToken.None);

        Assert.Equal(0, cacheRefreshCalls);
    }

    [Theory]
    [InlineData(null, false, false, true, false)]
    [InlineData(false, null, false, false, true)]
    [InlineData(null, null, false, true, true)]
    [InlineData(null, true, true, false, false)]
    [InlineData(false, null, true, false, true)]
    [InlineData(null, false, true, true, false)]
    public void PartialRefreshPreservesTheUnreadableEndpoint(
        bool? playback, bool? microphone, bool deafened, bool expectedPlaybackFlag, bool expectedMicFlag)
    {
        var result = AppSwitchPostRefreshCoordinator.ResolveMuteFlagUpdate(
            playback, microphone, deafened, currentMuteOutput: !deafened, currentMuteInput: !deafened);

        Assert.Equal(expectedPlaybackFlag, result.NewMuteOutput);
        Assert.Equal(expectedMicFlag, result.NewMuteInput);
        Assert.Equal(deafened && playback != false && microphone != false, result.NewDeafen);
        Assert.Equal(playback == false || microphone == false, result.AnyChanged);
    }

    [Theory]
    [InlineData(true, true, false, false, true, true, true)]
    [InlineData(true, true, true, true, false, false, false)]
    [InlineData(false, true, true, false, false, true, true)]
    [InlineData(true, false, false, false, true, false, true)]
    [InlineData(false, false, false, false, false, false, false)]
    public void ResolveMuteFlagUpdate_ReturnsExpectedStates(
        bool isPlaybackMuted,
        bool isMicMuted,
        bool currentDeafen,
        bool expectedDeafen,
        bool expectedMuteOutput,
        bool expectedMuteInput,
        bool expectedChanged)
    {
        MuteFlagUpdateResult result = AppSwitchPostRefreshCoordinator.ResolveMuteFlagUpdate(
            isPlaybackMuted,
            isMicMuted,
            currentDeafen,
            currentMuteOutput: false,
            currentMuteInput: false);

        Assert.Equal(expectedDeafen, result.NewDeafen);
        Assert.Equal(expectedMuteOutput, result.NewMuteOutput);
        Assert.Equal(expectedMuteInput, result.NewMuteInput);
        Assert.Equal(expectedChanged, result.AnyChanged);
    }
}
