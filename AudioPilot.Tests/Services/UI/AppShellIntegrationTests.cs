using System.Windows.Shell;
using AudioPilot.Localization;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Services.UI;

[Collection("LoggerFileIsolation")]
public sealed class AppShellIntegrationTests
{
    [Fact]
    public void CreateTasks_BuildsExpectedJumpTasksInEnglishAndSpanish()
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

        IReadOnlyList<JumpTask> spanish = AppShellIntegration.CreateTasks(executable, new LocalizationService("es"));
        Assert.Equal(3, spanish.Count);
        Assert.NotEqual(english[0].Title, spanish[0].Title);
        Assert.NotEqual(english[1].Title, spanish[1].Title);
        Assert.NotEqual(english[2].Title, spanish[2].Title);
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
    public void RegisterNotificationDisplayName_WritesOnceSkipsRedundantWritesAndSwallowsErrors()
    {
        var registry = new FakeUserRegistry();
        AppShellIntegration.RegisterNotificationDisplayName(registry);
        Assert.Equal(1, registry.WriteCount);
        Assert.Equal("AudioPilot", registry.Values[(AppShellIntegration.NotificationRegistryPath, "DisplayName")]);

        AppShellIntegration.RegisterNotificationDisplayName(registry);
        Assert.Equal(1, registry.WriteCount);

        registry.ThrowOnWrite = true;
        registry.Values.Clear();
        AppShellIntegration.RegisterNotificationDisplayName(registry);
    }

    [Fact]
    public void ResolveEffectiveApplicationId_ScopesManagedPortableAndSideBySideLocalBuilds()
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

            // Local/source build with no MSI installed -> standard AUMID, but skips notification registry write (portable hygiene).
            AppDataPaths.InstallerRegistrationProviderOverride = () => (null, null);
            Assert.Equal(AppShellIntegration.ApplicationId, AppShellIntegration.ResolveEffectiveApplicationId(buildExe));
            Assert.False(AppShellIntegration.ShouldRegisterNotificationDisplayName(AppShellIntegration.ApplicationId));

            // Local/source build alongside a separate MSI install -> path-scoped Local AUMID so it doesn't collide with MSI.
            AppDataPaths.InstallerRegistrationProviderOverride = () => (@"C:\Program Files\AudioPilot", null);
            string scopedLocalId = AppShellIntegration.ResolveEffectiveApplicationId(buildExe);
            Assert.StartsWith(AppShellIntegration.ApplicationId + ".Local.", scopedLocalId, StringComparison.Ordinal);
            Assert.Equal(scopedLocalId, AppShellIntegration.ResolveEffectiveApplicationId(buildExe));
            Assert.False(AppShellIntegration.ShouldRegisterNotificationDisplayName(scopedLocalId));

            // Installed copy (matches registered InstallFolder) -> standard AUMID and registers notification display name.
            AppDataPaths.InstallerRegistrationProviderOverride = () => (buildDir, null);
            Assert.Equal(AppShellIntegration.ApplicationId, AppShellIntegration.ResolveEffectiveApplicationId(buildExe));
            Assert.True(AppShellIntegration.ShouldRegisterNotificationDisplayName(AppShellIntegration.ApplicationId));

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
            Assert.False(AppShellIntegration.ShouldRegisterNotificationDisplayName(scopedPortableId));
        }
        finally
        {
            AppDataPaths.BaseDirectoryProviderOverride = originalBase;
            AppDataPaths.InstallerRegistrationProviderOverride = originalInstaller;
        }
    }

    private sealed class FakeUserRegistry : IUserRegistryAccessor
    {
        public Dictionary<(string Key, string ValueName), object?> Values { get; } = [];
        public int WriteCount { get; private set; }
        public bool ThrowOnWrite { get; set; }

        public object? GetValue(string subKeyPath, string valueName) =>
            Values.TryGetValue((subKeyPath, valueName), out object? value) ? value : null;

        public void SetValue(string subKeyPath, string valueName, object value)
        {
            if (ThrowOnWrite) throw new UnauthorizedAccessException("Simulated registry write denial.");
            WriteCount++;
            Values[(subKeyPath, valueName)] = value;
        }

        public void DeleteValue(string subKeyPath, string valueName) => Values.Remove((subKeyPath, valueName));
        public bool HasValuesOrSubKeys(string subKeyPath) => Values.Keys.Any(k => string.Equals(k.Key, subKeyPath, StringComparison.OrdinalIgnoreCase));
        public void DeleteSubKeyTree(string subKeyPath)
        {
            foreach (var key in Values.Keys.Where(k => string.Equals(k.Key, subKeyPath, StringComparison.OrdinalIgnoreCase)).ToList())
                Values.Remove(key);
        }
    }
}
