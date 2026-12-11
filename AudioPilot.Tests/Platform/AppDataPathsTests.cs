using System.Text.Json;
using AudioPilot.Constants;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Platform;

[Collection("LoggerFileIsolation")]
public sealed class AppDataPathsTests
{
    [Fact]
    public void GetPrimaryDataRoot_UsesRegisteredDataRoot_WhenCurrentBaseMatchesInstallFolder()
    {
        using var scope = new TestScopedDirectory(nameof(GetPrimaryDataRoot_UsesRegisteredDataRoot_WhenCurrentBaseMatchesInstallFolder));
        string installRoot = Path.Combine(scope.Root, "install");
        string dataRoot = Path.Combine(scope.Root, "data");

        WithPathOverrides(
            userDataRoot: Path.Combine(scope.Root, "fallback"),
            baseDirectory: installRoot + Path.DirectorySeparatorChar,
            installerRegistration: () => (installRoot, dataRoot),
            action: () => Assert.Equal(dataRoot, AppDataPaths.GetPrimaryDataRoot()));
    }

    [Fact]
    public void GetPrimaryDataRoot_UsesPortableBase_WhenInstallerRegistrationDoesNotMatch()
    {
        using var scope = new TestScopedDirectory(nameof(GetPrimaryDataRoot_UsesPortableBase_WhenInstallerRegistrationDoesNotMatch));
        string portableRoot = Path.Combine(scope.Root, "portable");
        string installedRoot = Path.Combine(scope.Root, "installed");

        WithPathOverrides(
            userDataRoot: Path.Combine(scope.Root, "fallback"),
            baseDirectory: portableRoot,
            installerRegistration: () => (installedRoot, Path.Combine(scope.Root, "data")),
            action: () => Assert.Equal(portableRoot, AppDataPaths.GetPrimaryDataRoot()));
    }

    [Fact]
    public void GetWritableDataRoot_FallsBackToUserDataRoot_WhenPrimaryCannotBeCreated()
    {
        using var scope = new TestScopedDirectory(nameof(GetWritableDataRoot_FallsBackToUserDataRoot_WhenPrimaryCannotBeCreated));
        string blockedPrimary = Path.Combine(scope.Root, "blocked-primary");
        string fallbackRoot = Path.Combine(scope.Root, "fallback");
        File.WriteAllText(blockedPrimary, "not-a-directory");

        WithPathOverrides(
            userDataRoot: fallbackRoot,
            baseDirectory: blockedPrimary,
            installerRegistration: () => (null, null),
            action: () => Assert.Equal(fallbackRoot, AppDataPaths.GetWritableDataRoot()));
    }

    [Theory]
    [InlineData("installed")]
    [InlineData("portable")]
    [InlineData("portable-alongside-installed")]
    [InlineData("portable-unwritable")]
    public void WindowPlacement_UsesLocalAppDataOnlyForTheRegisteredInstallation(string deployment)
    {
        using var scope = new TestScopedDirectory(nameof(WindowPlacement_UsesLocalAppDataOnlyForTheRegisteredInstallation));
        string installRoot = Path.Combine(scope.Root, "installed");
        string portableRoot = Path.Combine(scope.Root, "portable");
        string dataRoot = Path.Combine(scope.Root, "roaming");
        string fallbackRoot = Path.Combine(scope.Root, "fallback");
        string localRoot = Path.Combine(scope.Root, "local");
        if (deployment == "portable-unwritable") File.WriteAllText(portableRoot, "not-a-directory");
        WithPathOverrides(fallbackRoot, deployment == "installed" ? installRoot : portableRoot,
            () => deployment == "portable" ? (null, null) : (installRoot, dataRoot), () =>
            {
                string expectedRoot = deployment switch
                {
                    "installed" => Path.Combine(localRoot, "AudioPilot"),
                    "portable-unwritable" => fallbackRoot,
                    _ => portableRoot,
                };
                Assert.Equal(Path.Combine(expectedRoot, "window-placement.json"), AppDataPaths.GetWindowPlacementPath(localRoot));
                Assert.Equal(expectedRoot, AppDataPaths.GetLocalStateRoot(localRoot));
                Assert.False(Directory.Exists(localRoot));
            });
    }

    [Fact]
    public void ManagedPortableFirstRunAndReset_DoNotHijackOrDeleteHostAppDataFiles()
    {
        using var scope = new TestScopedDirectory(nameof(ManagedPortableFirstRunAndReset_DoNotHijackOrDeleteHostAppDataFiles));
        string hostAppData = Path.Combine(scope.Root, "host-appdata");
        string hostBackupsDir = Path.Combine(hostAppData, "backups");
        Directory.CreateDirectory(hostBackupsDir);

        Settings hostSettings = new();
        hostSettings.App.Theme = AppTheme.Light;
        string hostJson = JsonSerializer.Serialize(hostSettings, SettingsJson.Options);
        string hostSettingsFile = Path.Combine(hostAppData, AppConstants.Files.SettingsFileName);
        string hostBackupFile = Path.Combine(hostBackupsDir, AppConstants.Files.SettingsFileName + ".bak");
        string hostDevicesFile = Path.Combine(hostAppData, AppConstants.Files.DeviceReferenceFileName);
        File.WriteAllText(hostSettingsFile, hostJson);
        File.WriteAllText(hostBackupFile, hostJson);
        File.WriteAllText(hostDevicesFile, "host-devices");

        string portableRoot = Path.Combine(scope.Root, "usb-portable");
        string workspace = Path.Combine(portableRoot, "app");
        string generation = Path.Combine(workspace, "versions", "1.0.0_" + new string('a', 32));
        string dataDir = Path.Combine(portableRoot, "data");
        Directory.CreateDirectory(generation);
        Directory.CreateDirectory(dataDir);
        File.WriteAllText(Path.Combine(workspace, "portable-layout.json"), "{\"Schema\":1,\"DiagnosticId\":\"" + new string('b', 32) + "\",\"Managed\":true}");

        WithPathOverrides(
            userDataRoot: hostAppData,
            baseDirectory: generation,
            installerRegistration: () => (@"C:\Program Files\AudioPilot", null),
            action: () =>
            {
                var service = new SettingsService();

                Assert.False(service.SettingsFileExists());
                Assert.False(service.HasDeviceReferenceFiles());

                Settings loaded = service.LoadSettings();
                string portableSettingsFile = Path.Combine(dataDir, AppConstants.Files.SettingsFileName);
                Assert.Equal(portableSettingsFile, service.GetSettingsPath());
                Assert.NotEqual(AppTheme.Light, loaded.App.Theme);
                Assert.True(File.Exists(portableSettingsFile));

                service.DeleteSettingsFiles();
                Assert.False(File.Exists(portableSettingsFile));
                Assert.True(File.Exists(hostSettingsFile));
                Assert.True(File.Exists(hostBackupFile));
                Assert.True(File.Exists(hostDevicesFile));
            });
    }

    private static void WithPathOverrides(
        string userDataRoot,
        string baseDirectory,
        Func<(string? InstallFolder, string? DataFolder)> installerRegistration,
        Action action)
    {
        Func<string>? originalUserDataRootProvider = AppDataPaths.UserDataRootProviderOverride;
        Func<string>? originalBaseDirectoryProvider = AppDataPaths.BaseDirectoryProviderOverride;
        Func<(string? InstallFolder, string? DataFolder)>? originalInstallerRegistrationProvider = AppDataPaths.InstallerRegistrationProviderOverride;

        try
        {
            AppDataPaths.UserDataRootProviderOverride = () => userDataRoot;
            AppDataPaths.BaseDirectoryProviderOverride = () => baseDirectory;
            AppDataPaths.InstallerRegistrationProviderOverride = installerRegistration;
            action();
        }
        finally
        {
            AppDataPaths.UserDataRootProviderOverride = originalUserDataRootProvider;
            AppDataPaths.BaseDirectoryProviderOverride = originalBaseDirectoryProvider;
            AppDataPaths.InstallerRegistrationProviderOverride = originalInstallerRegistrationProvider;
        }
    }
}
