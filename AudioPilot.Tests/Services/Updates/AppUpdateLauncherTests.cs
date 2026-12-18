using AudioPilot.Models;
using AudioPilot.Services.Updates;
using AudioPilot.UpdateProtocol;

namespace AudioPilot.Tests.Services.Updates;

public sealed class AppUpdateLauncherTests
{
    [Fact]
    public async Task UnavailableBuildIsNoOp_AndCanceledLaunchCancelsPromptly()
    {
        if (!AppUpdateLauncher.IsAvailable)
        {
            Assert.Equal("Update_IntegrationDisabled", AppUpdateLauncher.AvailabilityLabel.Key);
            AppUpdateLauncher.WarmStageInBackground();
        }

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            AppUpdateLauncher.LaunchAsync("session", AppTheme.Dark, () => Task.FromResult<UpdaterWindowPlacement?>(null), cts.Token));
    }
}
