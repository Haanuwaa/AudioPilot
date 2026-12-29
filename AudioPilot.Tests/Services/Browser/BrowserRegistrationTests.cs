using AudioPilot.Services.Browser;
using AudioPilot.Tests.Helpers;
using Microsoft.Win32;

namespace AudioPilot.Tests.Services.Browser;

[Collection("RuntimeTuningConfigIsolation")]
public sealed class BrowserRegistrationTests
{
    [Fact]
    public void RegistrationIsScopedRepairableAndPreservesOtherOwners()
    {
        // Never touch any browser's real registration, even on failure.
        string sandbox = $@"Software\AudioPilot-Registration-Test-{Guid.NewGuid():N}";
        using var user = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        try
        {
            using var root = user.CreateSubKey(sandbox);
            var registration = new BrowserRegistration(root, @"C:\Demo");
            var foreign = new BrowserRegistration(root, @"C:\Other");
            Assert.Equal(BrowserConnection.Off, registration.Read());
            Assert.Equal(0, root.SubKeyCount);
            Assert.Equal(BrowserConnection.Enabled, registration.Enable());
            Assert.Equal(BrowserConnection.Enabled, registration.Enable());
            Assert.Equal(BrowserConnection.Conflict, foreign.Enable());
            foreign.Disable();
            Assert.Equal(BrowserConnection.Enabled, registration.Read());
            string gecko = BrowserTransport.Registration("Mozilla");
            using (var key = root.OpenSubKey(gecko))
            {
                Assert.Equal(@"C:\Demo\audiopilot.gecko.json", key!.GetValue(""));
                Assert.Equal(@"C:\Demo\AudioPilot.exe", key.GetValue("AudioPilotApplication"));
            }
            root.DeleteSubKey(gecko);
            Assert.Equal(BrowserConnection.Partial, registration.Read());
            Assert.Equal(BrowserConnection.Enabled, registration.Enable());
            using (var key = root.OpenSubKey(gecko, true)) key!.SetValue("", @"C:\Other\host.json");
            string edge = BrowserTransport.Registration(@"Microsoft\Edge");
            using (var key = root.OpenSubKey(edge, true)) key!.SetValue("Other", "retain");
            Assert.Equal(BrowserConnection.Mixed, registration.Enable());
            registration.Disable();
            registration.Disable();
            Assert.Equal(BrowserConnection.Conflict, registration.Read());
            using var other = root.OpenSubKey(gecko);
            Assert.Equal(@"C:\Other\host.json", other!.GetValue(""));
            using var retained = root.OpenSubKey(edge);
            Assert.Equal("retain", retained!.GetValue("Other"));
            Assert.Null(retained.GetValue(""));
            using var chrome = root.OpenSubKey(BrowserTransport.Registration(@"Google\Chrome"));
            Assert.Null(chrome);
        }
        finally { user.DeleteSubKeyTree(sandbox, false); }
    }

    [Fact]
    public void PairingRequiresACompleteConsistentInstallationOnBothSides()
    {
        using var scope = new TestScopedDirectory(nameof(PairingRequiresACompleteConsistentInstallationOnBothSides));
        string sandbox = $@"Software\AudioPilot-Registration-Test-{Guid.NewGuid():N}";
        using var user = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        string folder = scope.Root;
        string app = Path.Combine(folder, "AudioPilot.exe");
        string host = Path.Combine(folder, BrowserTransport.HostName);
        foreach (string file in new[] { app, host, Path.ChangeExtension(host, "dll"), Path.ChangeExtension(host, "deps.json"),
                     Path.ChangeExtension(host, "runtimeconfig.json"), Path.Combine(folder, "audiopilot.chromium.json"),
                     Path.Combine(folder, "audiopilot.gecko.json") })
            File.WriteAllText(file, "");

        try
        {
            using var root = user.CreateSubKey(sandbox);
            using var installer = root.CreateSubKey(BrowserTransport.Installer);
            var registration = new BrowserRegistration(root, folder);
            void Reject()
            {
                Assert.Null(BrowserTransport.PairedImage(root, app, false));
                Assert.Null(BrowserTransport.PairedImage(root, host, true));
            }
            Reject();
            installer.SetValue("InstallFolder", folder + Path.DirectorySeparatorChar);
            Assert.Equal(BrowserConnection.Enabled, registration.Enable());
            Reject();
            installer.SetValue("BrowserHost", host);
            Assert.Equal(host, BrowserTransport.PairedImage(root, app, false));
            Assert.Equal(app, BrowserTransport.PairedImage(root, host, true));
            Assert.Null(BrowserTransport.PairedImage(root, Path.Combine(folder, "Portable", "AudioPilot.exe"), false));
            Assert.Null(BrowserTransport.PairedImage(root, Path.Combine(folder, "Other", BrowserTransport.HostName), true));

            string gecko = BrowserTransport.Registration("Mozilla");
            root.DeleteSubKey(gecko);
            Reject();
            using (var key = root.CreateSubKey(gecko)) key.SetValue(BrowserTransport.Application, app);
            Assert.Equal(BrowserConnection.Partial, registration.Read());
            Reject();
            Assert.Equal(BrowserConnection.Enabled, registration.Enable());
            Assert.Equal(host, BrowserTransport.PairedImage(root, app, false));
            using (var key = root.OpenSubKey(gecko, true))
                key!.SetValue("", Path.Combine(folder, "audiopilot.gecko.json"), RegistryValueKind.ExpandString);
            Reject();
            Assert.Equal(BrowserConnection.Mixed, registration.Read());
            registration.Disable();
            using (var key = root.OpenSubKey(gecko, true))
            {
                Assert.Equal(RegistryValueKind.ExpandString, key!.GetValueKind(""));
                key.DeleteValue("");
                key.SetValue("Keep", "untouched");
            }
            registration.Disable();
            using var retained = root.OpenSubKey(gecko);
            Assert.Null(retained!.GetValue(BrowserTransport.Application));
            Assert.Equal("untouched", retained.GetValue("Keep"));
            root.DeleteSubKey(gecko);
            Assert.Equal(BrowserConnection.Enabled, registration.Enable());
            File.Delete(Path.ChangeExtension(host, "dll"));
            Reject();
        }
        finally { user.DeleteSubKeyTree(sandbox, false); }
    }

    [Fact]
    public void StopDisconnectsBrowserButPreservesNativeSelection()
    {
        try
        {
            BrowserHub.Pin = "app:Spotify";
            BrowserHub.Stop(keepNativePin: true);
            Assert.Equal("app:Spotify", BrowserHub.Pin);
            BrowserHub.Pin = "tab";
            BrowserHub.Stop(keepNativePin: true);
            Assert.Null(BrowserHub.Pin);
            Assert.Empty(BrowserHub.Tabs);
        }
        finally { BrowserHub.Stop(); }
    }
}
