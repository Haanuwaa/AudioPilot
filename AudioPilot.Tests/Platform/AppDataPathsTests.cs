using System.Text.Json;
using AudioPilot.Cli;
using AudioPilot.Constants;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Browser;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Platform;

[Collection("LoggerFileIsolation")]
public sealed class AppDataPathsTests
{
    [Fact]
    public void PackagedSettingsHonorStartupWithoutImportingExternalServices()
    {
        using var scope = new TestScopedDirectory(nameof(PackagedSettingsHonorStartupWithoutImportingExternalServices));
        try
        {
            AppDataPaths.PackageOverride = ("AudioPilot.Test_x", scope.Root);
            var settings = new Settings();
            settings.Startup.Enabled = settings.Startup.UseTaskScheduler = settings.Updates.CheckAutomatically = true;
            SettingsValidationService.Normalize(settings);
            Assert.True(settings.Startup.Enabled);
            Assert.False(settings.Startup.UseTaskScheduler);
            Assert.False(settings.Updates.CheckAutomatically);
            foreach (string key in new[] { "use-scheduled-startup", "check-for-updates" })
            {
                Assert.False(CliConfigManager.TrySet(settings, key, "true", out string? error));
                Assert.Contains("package", error, StringComparison.Ordinal);
                Assert.True(CliConfigManager.TrySet(settings, key, "false", out _));
            }
            Assert.Equal(BrowserConnection.Hidden, BrowserRegistration.Inspect());
        }
        finally { AppDataPaths.PackageOverride = null; }
    }

    [Fact]
    public void PackageStorageIsIsolatedEvenWithMatchingInstallerRegistration()
    {
        using var scope = new TestScopedDirectory(nameof(PackageStorageIsIsolatedEvenWithMatchingInstallerRegistration));
        string binaries = Path.Combine(scope.Root, "WindowsApps", "version");
        string host = Path.Combine(scope.Root, "host");
        string local = Path.Combine(scope.Root, "LocalState");
        WithPathOverrides(host, binaries, () => (binaries, host), () =>
        {
            Assert.Equal(DeploymentKind.WindowsInstaller, AppDataPaths.GetDeploymentKind());
            try
            {
                AppDataPaths.PackageOverride = ("AudioPilot.Test_x", local);
                Assert.Equal("AudioPilot.MSIX.AudioPilot.Test_x", DiagnosticSession.InstanceName);
                Assert.StartsWith("AudioPilot.MSIX.AudioPilot.Test_x.watch.v1.", WatchStream.Name, StringComparison.Ordinal);
                AppDataPaths.PackageOverride = ("AudioPilot.Other_y", local);
                Assert.Equal("AudioPilot.MSIX.AudioPilot.Other_y", DiagnosticSession.InstanceName);
                Assert.Equal(DeploymentKind.Packaged, AppDataPaths.GetDeploymentKind());
                Assert.False(AppDataPaths.IsPortableDeployment());
                Assert.False(AppDataPaths.IsManagedPortableDeployment());
                Assert.False(AppDataPaths.TryGetInstalledDataRoot(out _));
                Assert.Equal(local, AppDataPaths.GetUserDataRoot());
                Assert.Equal(local, AppDataPaths.GetPrimaryDataRoot());
                Assert.Equal(local, AppDataPaths.GetFallbackDataRoot());
                Assert.Equal(local, AppDataPaths.GetLocalStateRoot(host));
                Assert.Equal(local, AppDataPaths.GetWritableDataRoot());
                var service = new SettingsService();
                service.SaveSettings(new Settings());
                Assert.Equal(Path.Combine(local, AppConstants.Files.SettingsFileName), service.GetSettingsPath());
                Assert.True(SettingsTransferService.IsProfileFile(service.GetSettingsPath()));
                Assert.False(Directory.Exists(binaries));
                Assert.False(Directory.Exists(host));
            }
            finally { AppDataPaths.PackageOverride = null; }
            Assert.Equal("AudioPilot", DiagnosticSession.InstanceName);
        });
    }

    [Fact]
    public void CliLanguageReadIsProfileScopedAndNeverRepairsSettings()
    {
        using var scope = new TestScopedDirectory(nameof(CliLanguageReadIsProfileScopedAndNeverRepairsSettings));
        string root = Directory.CreateDirectory(Path.Combine(scope.Root, "portable")).FullName;
        WithPathOverrides(Path.Combine(scope.Root, "host"), root, () => (null, null), () =>
        {
            string fallback = Path.Combine(AppDataPaths.GetFallbackDataRoot(), AppConstants.Files.SettingsFileName);
            Directory.CreateDirectory(Path.GetDirectoryName(fallback)!);
            File.WriteAllText(fallback, """{"App":{"Language":"uk"}}""");
            Assert.Null(SettingsService.ReadCliLanguage());
            Assert.Empty(Directory.GetFileSystemEntries(root));
            string path = Path.Combine(root, AppConstants.Files.SettingsFileName);
            File.WriteAllText(path, """{"Other":{"App":{"Language":"it"}},"app":{"Nested":[{}],"language":"hi"}}""", System.Text.Encoding.UTF8);
            Assert.Equal("hi", SettingsService.ReadCliLanguage());
            string[] invalidProfiles =
            [
                """{"App":{"Language":"uk","language":"hi"}}""",
                """{"App":{"Language":"uk"},"app":{}}""",
                """{"App":{"Language":"uk"}} trailing""",
                """{"App":{"Language":123}}""",
            ];
            foreach (string bad in invalidProfiles)
            {
                File.WriteAllText(path, bad);
                Assert.Null(SettingsService.ReadCliLanguage());
                Assert.Equal(bad, File.ReadAllText(path));
            }
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StartupAndLoadAgreeOnUnmarkedFallbackAndBackupOwnership(bool portable)
    {
        using var scope = new TestScopedDirectory(nameof(StartupAndLoadAgreeOnUnmarkedFallbackAndBackupOwnership));
        string root = Path.Combine(scope.Root, "app");
        Directory.CreateDirectory(root);
        WithPathOverrides(Path.Combine(scope.Root, "host"), root, () => portable ? (null, null) : (root, root), () =>
        {
            string fallback = Path.Combine(AppDataPaths.GetFallbackDataRoot(), AppConstants.Files.SettingsFileName);
            string fallbackBackup = Path.Combine(Path.GetDirectoryName(fallback)!, AppConstants.Files.BackupFolderName,
                AppConstants.Files.SettingsFileName + ".bak");
            Directory.CreateDirectory(Path.GetDirectoryName(fallbackBackup)!);
            File.WriteAllText(fallbackBackup, """{"Diagnostics":{"LogLevel":"Warning"}}""");

            var service = new SettingsService();
            Assert.Equal(!portable, service.SettingsFileExists());
            Assert.Equal(portable ? LogLevel.Info : LogLevel.None, SettingsService.ReadStartupLogLevel());
            Assert.Equal(portable ? "Info" : "Warning", service.LoadSettingsReadOnly().Diagnostics.LogLevel);
            Assert.False(File.Exists(fallback));

            File.Move(fallbackBackup, fallback);
            Assert.Equal(!portable, service.SettingsFileExists());
            Assert.Equal(portable ? LogLevel.Info : LogLevel.Warning, SettingsService.ReadStartupLogLevel());
            Assert.Equal(portable ? "Info" : "Warning", service.LoadSettingsReadOnly().Diagnostics.LogLevel);

            string primary = Path.Combine(root, AppConstants.Files.SettingsFileName);
            File.WriteAllText(primary, """{"Diagnostics":{"LogLevel":"None"}}""");
            Assert.Equal(LogLevel.None, SettingsService.ReadStartupLogLevel());
            Assert.Equal("None", service.LoadSettingsReadOnly().Diagnostics.LogLevel);
            Assert.Equal(primary, service.GetSettingsPath());
        });
    }

    [Fact]
    public void PortableWriterDoesNotReclaimAnUnmarkedFallbackAfterExternalReset()
    {
        using var scope = new TestScopedDirectory(nameof(PortableWriterDoesNotReclaimAnUnmarkedFallbackAfterExternalReset));
        string root = Path.Combine(scope.Root, "portable");
        string primary = Path.Combine(root, AppConstants.Files.SettingsFileName);
        Directory.CreateDirectory(primary);
        WithPathOverrides(Path.Combine(scope.Root, "host"), root, () => (null, null), () =>
        {
            var writer = new SettingsService();
            writer.SaveSettings(new Settings { Diagnostics = { LogLevel = "Warning" } });
            string fallback = writer.GetSettingsPath();
            Directory.Delete(primary);
            string reference = Path.Combine(Path.GetDirectoryName(fallback)!, AppConstants.Files.DeviceReferenceFileName);
            writer.GenerateDeviceReferenceFile([new() { Id = "other", Name = "Other device" }], []);
            string original = File.ReadAllText(reference);
            IEnumerable<CycleDevice> InventoryDuringReset()
            {
                new SettingsService().DeleteSettingsFiles();
                File.WriteAllText(fallback, """{"Diagnostics":{"LogLevel":"Trace"}}""");
                File.WriteAllText(reference, original);
                yield return new CycleDevice { Id = "test", Name = "Test device" };
            }

            writer.GenerateDeviceReferenceFile(InventoryDuringReset(), []);
            Assert.Equal(original, File.ReadAllText(reference));
            writer.GenerateDeviceReferenceFile([], []);
            Assert.Equal(original, File.ReadAllText(reference));
            writer.SaveSettings(new Settings { Diagnostics = { LogLevel = "None" } });

            Assert.Equal(primary, writer.GetSettingsPath());
            Assert.Equal(LogLevel.None, SettingsService.ReadStartupLogLevel());
            Assert.Equal("""{"Diagnostics":{"LogLevel":"Trace"}}""", File.ReadAllText(fallback));
        });
    }

    [Fact]
    public void MissingMarkedFallbackNeverReactivatesStalePrimaryForStartupOrLoads()
    {
        using var scope = new TestScopedDirectory(nameof(MissingMarkedFallbackNeverReactivatesStalePrimaryForStartupOrLoads));
        string root = Path.Combine(scope.Root, "portable");
        string primary = Path.Combine(root, AppConstants.Files.SettingsFileName);
        Directory.CreateDirectory(primary);
        WithPathOverrides(Path.Combine(scope.Root, "host"), root, () => (null, null), () =>
        {
            var writer = new SettingsService();
            writer.SaveSettings(new Settings { Diagnostics = { LogLevel = "Warning" } });
            string fallback = writer.GetSettingsPath();
            Directory.Delete(primary);
            File.WriteAllText(primary, """{"Diagnostics":{"LogLevel":"Trace"}}""");
            var reader = new SettingsService();
            Assert.Equal(LogLevel.Warning, SettingsService.ReadStartupLogLevel());
            Assert.Equal("Warning", reader.LoadSettingsReadOnly().Diagnostics.LogLevel);
            File.Delete(fallback);
            Assert.Equal(LogLevel.None, SettingsService.ReadStartupLogLevel());
            Assert.False(reader.SettingsFileExists());
            Assert.Equal("Info", reader.LoadSettingsReadOnly().Diagnostics.LogLevel);
            Assert.Equal(fallback, reader.GetSettingsPath());
        });
    }

    [Fact]
    public void StartupLogLevelRespectsDisabledLoggingAndWaitsForRecoveryOfUnreadableSettings()
    {
        using var scope = new TestScopedDirectory(nameof(StartupLogLevelRespectsDisabledLoggingAndWaitsForRecoveryOfUnreadableSettings));
        WithPathOverrides(Path.Combine(scope.Root, "fallback"), scope.Root, () => (scope.Root, scope.Root), () =>
        {
            string path = Path.Combine(scope.Root, AppConstants.Files.SettingsFileName);
            Assert.Equal(LogLevel.Info, SettingsService.ReadStartupLogLevel());
            File.WriteAllText(path, """{"Diagnostics":{"LogLevel":"None"}}""");
            Assert.Equal(LogLevel.None, SettingsService.ReadStartupLogLevel());
            File.WriteAllText(path, """{"Diagnostics":{"LogLevel":"Warning"}}""");
            Assert.Equal(LogLevel.Warning, SettingsService.ReadStartupLogLevel());
            File.WriteAllText(path, "{");
            Assert.Equal(LogLevel.None, SettingsService.ReadStartupLogLevel());
            Assert.Equal("{", File.ReadAllText(path));

            AppDataPaths.UserDataRootProviderOverride = () => throw new UnauthorizedAccessException();
            Assert.Equal(LogLevel.None, SettingsService.ReadStartupLogLevel());
        });
    }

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
    public void GetWritableDataRoot_UsesIsolatedPortableRoot_WhenPrimaryCannotBeCreated()
    {
        using var scope = new TestScopedDirectory(nameof(GetWritableDataRoot_UsesIsolatedPortableRoot_WhenPrimaryCannotBeCreated));
        string blockedPrimary = Path.Combine(scope.Root, "blocked-primary");
        string fallbackRoot = Path.Combine(scope.Root, "fallback");
        File.WriteAllText(blockedPrimary, "not-a-directory");

        WithPathOverrides(
            userDataRoot: fallbackRoot,
            baseDirectory: blockedPrimary,
            installerRegistration: () => (null, null),
            action: () =>
            {
                Assert.NotEqual(fallbackRoot, AppDataPaths.GetWritableDataRoot());
                Assert.Equal(AppDataPaths.GetFallbackDataRoot(), AppDataPaths.GetWritableDataRoot());
            });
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
                    "portable-unwritable" => AppDataPaths.GetFallbackDataRoot(),
                    _ => portableRoot,
                };
                Assert.Equal(Path.Combine(expectedRoot, "window-placement.json"), AppDataPaths.GetWindowPlacementPath(localRoot));
                Assert.Equal(expectedRoot, AppDataPaths.GetLocalStateRoot(localRoot));
                Assert.False(Directory.Exists(localRoot));
            });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ManagedPortableFirstRunAndReset_DoNotHijackOrDeleteHostAppDataFiles(bool staleInstallation)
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
            installerRegistration: () => (staleInstallation ? generation : @"C:\Program Files\AudioPilot", null),
            action: () =>
            {
                Assert.False(AppDataPaths.TryGetInstalledDataRoot(out _));
                Assert.Equal(BrowserConnection.Hidden, BrowserRegistration.Current());
                Assert.Equal(BrowserConnection.Hidden, BrowserRegistration.Current(enable: true));
                Assert.Equal(BrowserConnection.Hidden, BrowserRegistration.Current(enable: false));
                Assert.Equal(dataDir, AppDataPaths.GetLocalStateRoot(Path.Combine(scope.Root, "local")));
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PortableFallback_ProtectsExistingInstalledProfileAcrossSaveRestartAndReset(bool readOnlyFile)
    {
        using var scope = new TestScopedDirectory(nameof(PortableFallback_ProtectsExistingInstalledProfileAcrossSaveRestartAndReset));
        string host = Path.Combine(scope.Root, "installed-data");
        string settings = AppConstants.Files.SettingsFileName;
        string backup = Path.Combine(host, "backups", settings + ".bak");
        string devices = Path.Combine(host, AppConstants.Files.DeviceReferenceFileName);
        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
        var installed = new Settings();
        installed.App.Theme = AppTheme.Light;
        string original = JsonSerializer.Serialize(installed, SettingsJson.Options);
        File.WriteAllText(Path.Combine(host, settings), original);
        File.WriteAllText(backup, "host backup");
        File.WriteAllText(devices, "host devices");

        string usb = Path.Combine(scope.Root, "USB");
        string data = Path.Combine(usb, "data");
        string workspace = Path.Combine(usb, "app");
        string versions = Path.Combine(workspace, "versions");
        string generation = Path.Combine(versions, "1.0.0_" + new string('a', 32));
        string nextGeneration = Path.Combine(versions, "1.0.0_" + new string('b', 32));
        Directory.CreateDirectory(generation);
        Directory.CreateDirectory(nextGeneration);
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(workspace, "portable-layout.json"),
            "{\"Schema\":1,\"DiagnosticId\":\"" + new string('b', 32) + "\",\"Managed\":true}");
        string primary = Path.Combine(data, settings);
        if (readOnlyFile)
        {
            File.WriteAllText(primary, JsonSerializer.Serialize(new Settings(), SettingsJson.Options));
            File.SetAttributes(primary, FileAttributes.ReadOnly);
        }
        else Directory.CreateDirectory(primary);

        string? owned = null;
        try
        {
            WithPathOverrides(host, generation, () => ("C:\\Installed", host), () =>
            {
                var service = new SettingsService();
                Settings draft = service.LoadSettings();
                Assert.Equal(original, File.ReadAllText(Path.Combine(host, settings)));
                draft.Diagnostics.RedactLogContent = false;
                service.SaveSettings(draft);
                owned = service.GetSettingsPath();
                Assert.Equal(Path.Combine(AppDataPaths.GetFallbackDataRoot(), settings), owned);
                Assert.NotEqual(Path.Combine(host, settings), owned);
                Assert.Equal(original, File.ReadAllText(Path.Combine(host, settings)));
                Assert.True(SettingsService.TryReadDiagnosticsLogPolicyFast(out _, out bool redact, out _));
                Assert.False(redact);
            });
        }
        finally
        {
            if (readOnlyFile) File.SetAttributes(primary, FileAttributes.Normal);
            else Directory.Delete(primary);
        }

        WithPathOverrides(host, nextGeneration, () => ("C:\\Installed", host), () =>
        {
            var service = new SettingsService();
            Assert.False(service.LoadSettings().Diagnostics.RedactLogContent);
            Assert.Equal(owned, service.GetSettingsPath());
            service.DeleteSettingsFiles();
            Assert.False(File.Exists(owned));
        });
        Assert.Equal(original, File.ReadAllText(Path.Combine(host, settings)));
        Assert.Equal("host backup", File.ReadAllText(backup));
        Assert.Equal("host devices", File.ReadAllText(devices));
    }

    [Fact]
    public void SettingsExportProtectsPortableProfileFilesButAllowsSameNamesElsewhere()
    {
        using var scope = new TestScopedDirectory(nameof(SettingsExportProtectsPortableProfileFilesButAllowsSameNamesElsewhere));
        string primary = Path.Combine(scope.Root, "portable");
        Directory.CreateDirectory(primary);
        WithPathOverrides(Path.Combine(scope.Root, "host"), primary, () => (null, null), () =>
        {
            var profile = AppDataPaths.ResolveProfile();
            Assert.True(profile.Portable);
            string[] files = [AppConstants.Files.SettingsFileName, AppConstants.Files.WindowPlacementFileName,
                AppConstants.Files.QuickPanelLayoutsFileName, AppConstants.Files.MicrophoneHoldRecoveryFileName,
                AppConstants.Files.UpdateCheckFileName, AppConstants.Files.UpdateNotificationFileName];
            var settings = new Settings();
            foreach (string name in files)
            {
                foreach (string root in new[] { profile.Primary, profile.Fallback })
                {
                    Directory.CreateDirectory(root);
                    string path = Path.Combine(root, name.ToUpperInvariant());
                    File.WriteAllText(path, "original");
                    Assert.Throws<InvalidDataException>(() => SettingsTransferService.ExportSettings(settings, path));
                    var (success, output) = CliRoutineTransferHelper.Export([], path, Path.Combine(profile.Primary, "settings.json"),
                        true, true, false, Logger.Instance, "Tests", nameof(SettingsExportProtectsPortableProfileFilesButAllowsSameNamesElsewhere));
                    Assert.False(success);
                    Assert.Contains("routine-export-path-blocked", output, StringComparison.Ordinal);
                    Assert.Equal("original", File.ReadAllText(path));
                }
                string external = Path.Combine(scope.Root, "exports", name);
                SettingsTransferService.ExportSettings(settings, external);
                Assert.True(File.Exists(external));
            }
        });
    }

    [Fact]
    public void UnwritablePortableCopiesDoNotShareFallbackFilesOrLocalState()
    {
        using var scope = new TestScopedDirectory(nameof(UnwritablePortableCopiesDoNotShareFallbackFilesOrLocalState));
        string host = Path.Combine(scope.Root, "host");
        string? first = null;
        foreach (string name in new[] { "USB-A", "USB-B" })
        {
            string blocked = Path.Combine(scope.Root, name);
            File.WriteAllText(blocked, "not a directory");
            WithPathOverrides(host, blocked, () => (null, null), () =>
            {
                string fallback = AppDataPaths.GetFallbackDataRoot();
                Assert.NotEqual(first, fallback);
                Assert.Equal(fallback, AppDataPaths.GetLocalStateRoot());
                Assert.False(new SettingsService().SettingsFileExists());
                var service = new SettingsService();
                service.SaveSettings(new Settings());
                Assert.Equal(Path.Combine(fallback, AppConstants.Files.SettingsFileName), service.GetSettingsPath());
                first ??= fallback;
            });
        }
        Assert.False(Directory.Exists(host));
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
