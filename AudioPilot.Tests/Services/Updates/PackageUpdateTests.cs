using System.Text.Json;
using System.Windows.Threading;
using AudioPilot.CliHost;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Updates;
using AudioPilot.Tests.Helpers;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.Services.Updates;

[Collection("LoggerFileIsolation")]
public sealed class PackageUpdateTests : IDisposable
{
    private readonly TestScopedDirectory _directory = new(nameof(PackageUpdateTests));

    public PackageUpdateTests() => AppDataPaths.PackageOverride = ("AudioPilot.Test_x", _directory.Root);

    public void Dispose()
    {
        AppDataPaths.PackageOverride = null;
        _directory.Dispose();
    }

    [Fact]
    public async Task PackagedAppIgnoresAutomaticAndManualChecksAndNeverLaunchesAnUpdater()
    {
        Assert.False(AppUpdateLauncher.SupportsReleaseChecks);
        Assert.False(AppUpdateLauncher.IsAvailable);
        Assert.Equal("Update_PackageManaged", AppUpdateLauncher.AvailabilityLabel.Key);
        Assert.Null(AppUpdateLifecycleSession.AttachmentSession);
        var token = TestContext.Current.CancellationToken;
        await using var vm = new UpdateCheckViewModel(Dispatcher.CurrentDispatcher, Logger.Instance,
            _ => throw new InvalidOperationException("No network request expected."));
        vm.SetEnabled(true);
        vm.Start();
        vm.SetEnabled(true);
        Assert.False(vm.AreChecksEnabled);
        Assert.False(vm.CanCheckNow);
        Assert.False((await vm.CheckNowAsync(token)).UpdateAvailable);
        Assert.False(await AppUpdateLauncher.TryShowExistingAsync(AppTheme.Dark, token));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_directory.Root));
    }

    [Theory]
    [InlineData("status")]
    [InlineData("check")]
    [InlineData("apply --version 9.0.0 --approve")]
    [InlineData("resume --version 9.0.0 --approve")]
    [InlineData("pause")]
    [InlineData("cancel")]
    public void PackagedCliReportsPackageOwnershipWithoutForwardingOrStartingAHelper(string operation)
    {
        using var output = new StringWriter();
        using var errors = new StringWriter();
        int exit = CliHostRuntime.Execute($"update {operation} --json".Split(' '), new(
            () => throw new InvalidOperationException("Must not forward to a different deployment."),
            () => throw new InvalidOperationException("Must not create a headless runner."),
            () => false, output, errors));
        Assert.Empty(errors.ToString());
        using var response = JsonDocument.Parse(output.ToString());
        if (operation == "status")
        {
            Assert.Equal(0, exit);
            var status = response.RootElement.GetProperty("data");
            Assert.Equal("package-managed", status.GetProperty("packageEligibility").GetString());
            Assert.False(status.GetProperty("publicUpdatesEnabled").GetBoolean());
            Assert.False(status.GetProperty("integratedUpdaterAvailable").GetBoolean());
            Assert.Equal(JsonValueKind.Null, status.GetProperty("releaseUrl").ValueKind);
        }
        else
        {
            Assert.Equal(3, exit);
            Assert.Equal("update-package-managed", response.RootElement.GetProperty("error").GetProperty("code").GetString());
        }
    }
}
