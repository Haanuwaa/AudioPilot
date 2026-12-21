using System.Windows.Shell;
using AudioPilot.Localization;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Services.UI;

[Collection("LoggerFileIsolation")]
public sealed class AppShellIntegrationTests
{
    [Fact]
    public void CreateTasks_LocalizesTitlesWithoutChangingTheJumpTargets()
    {
        const string executable = @"C:\Apps\AudioPilot\AudioPilot.exe";

        IReadOnlyList<JumpTask> english = AppShellIntegration.CreateTasks(executable, LocalizationService.English);
        Assert.Equal(3, english.Count);
        Assert.Equal("Open device picker", english[0].Title);
        Assert.Equal(ShellActivation.GetArguments(ShellAction.DevicePicker), english[0].Arguments);
        Assert.Equal(executable, english[0].ApplicationPath);
        Assert.Equal(executable, english[0].IconResourcePath);
        Assert.Equal(@"C:\Apps\AudioPilot", english[0].WorkingDirectory);
        Assert.Equal("Open quick mixer", english[1].Title);
        Assert.Equal(ShellActivation.GetArguments(ShellAction.VolumeMixer), english[1].Arguments);
        Assert.Equal("Open routines", english[2].Title);
        Assert.Equal(ShellActivation.GetArguments(ShellAction.Routines), english[2].Arguments);

        foreach (var language in LocalizationService.Languages)
        {
            if (language.Code is "System" or "en") continue;
            var localized = AppShellIntegration.CreateTasks(executable, new LocalizationService(language.Code));
            Assert.Equal(english.Count, localized.Count);
            for (int i = 0; i < localized.Count; i++)
            {
                Assert.NotEqual(english[i].Title, localized[i].Title);
                Assert.False(string.IsNullOrWhiteSpace(localized[i].Title));
                Assert.Equal(english[i].Arguments, localized[i].Arguments);
                Assert.Equal(executable, localized[i].ApplicationPath);
            }
        }
    }

    [Fact]
    public void CreateWindowProperties_IncludesRelaunchCommandIconDisplayNameAndAppId()
    {
        const string executable = @"C:\Apps\AudioPilot\AudioPilot.exe";
        var props = AppShellIntegration.CreateWindowProperties(executable);

        Assert.Equal(4, props.Length);
        Assert.Equal((2u, $"\"{executable}\""), props[0]);
        Assert.Equal((3u, executable + ",0"), props[1]);
        Assert.Equal((4u, "AudioPilot"), props[2]);
        Assert.Equal((5u, AppShellIntegration.ApplicationId), props[3]);
    }

    [Fact]
    public void ResolveEffectiveApplicationId_OnlyInstalledBuildUsesSharedIdentity()
    {
        using var scope = new TestScopedDirectory(nameof(AppShellIntegrationTests));
        Func<string>? originalBase = AppDataPaths.BaseDirectoryProviderOverride;
        Func<(string?, string?)>? originalInstaller = AppDataPaths.InstallerRegistrationProviderOverride;
        try
        {
            string buildDir = Path.Combine(scope.Root, "release-build");
            string buildExe = Path.Combine(buildDir, "AudioPilot.exe");
            Directory.CreateDirectory(buildDir);
            AppDataPaths.BaseDirectoryProviderOverride = () => buildDir;

            // A flat build stays scoped to the same path across install/uninstall of a separate MSI.
            AppDataPaths.InstallerRegistrationProviderOverride = () => (null, null);
            string scopedLocalId = AppShellIntegration.ResolveEffectiveApplicationId(buildExe);
            Assert.StartsWith(AppShellIntegration.ApplicationId + ".Local.", scopedLocalId, StringComparison.Ordinal);
            Assert.NotEqual(scopedLocalId, AppShellIntegration.ResolveEffectiveApplicationId(Path.Combine(scope.Root, "other", "AudioPilot.exe")));
            Assert.Equal(scopedLocalId, AppShellIntegration.ResolveEffectiveApplicationId(buildExe.ToUpperInvariant()));
            AppDataPaths.InstallerRegistrationProviderOverride = () => (@"C:\Program Files\AudioPilot", null);
            Assert.Equal(scopedLocalId, AppShellIntegration.ResolveEffectiveApplicationId(buildExe));
            AppDataPaths.InstallerRegistrationProviderOverride = () => throw new UnauthorizedAccessException();
            Assert.Equal(scopedLocalId, AppShellIntegration.ResolveEffectiveApplicationId(buildExe));

            // Only the matching installation uses the MSI's sender.
            AppDataPaths.InstallerRegistrationProviderOverride = () => (buildDir, null);
            Assert.Equal(AppShellIntegration.ApplicationId, AppShellIntegration.ResolveEffectiveApplicationId(buildExe));
            Assert.False(AppDataPaths.IsPortableDeployment());

            // Managed portable ZIP layout -> path-scoped Portable AUMID and never writes notification registry key.
            string managedRoot = Path.Combine(scope.Root, "managed");
            string managedLauncher = Path.Combine(managedRoot, "AudioPilot.exe");
            string workspace = Path.Combine(managedRoot, "app");
            string generation = Path.Combine(workspace, "versions", "1.0.0_" + new string('a', 32));
            Directory.CreateDirectory(generation);
            File.WriteAllText(Path.Combine(workspace, "portable-layout.json"), "{\"Schema\":1,\"DiagnosticId\":\"" + new string('b', 32) + "\",\"Managed\":true}");
            AppDataPaths.BaseDirectoryProviderOverride = () => generation;
            Assert.True(AppDataPaths.IsManagedPortableDeployment());
            string scopedPortableId = AppShellIntegration.ResolveEffectiveApplicationId(managedLauncher);
            Assert.StartsWith(AppShellIntegration.ApplicationId + ".Portable.", scopedPortableId, StringComparison.Ordinal);
            Assert.NotEqual(scopedPortableId, AppShellIntegration.ResolveEffectiveApplicationId(Path.Combine(scope.Root, "managed-2", "AudioPilot.exe")));
            AppDataPaths.InstallerRegistrationProviderOverride = () => (generation, null);
            Assert.True(AppDataPaths.IsPortableDeployment());
            Assert.Equal(scopedPortableId, AppShellIntegration.ResolveEffectiveApplicationId(managedLauncher));
        }
        finally
        {
            AppDataPaths.BaseDirectoryProviderOverride = originalBase;
            AppDataPaths.InstallerRegistrationProviderOverride = originalInstaller;
        }
    }
}
