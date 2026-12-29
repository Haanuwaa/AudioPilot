using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Services.Configuration;

public sealed class DeviceReferenceFileWriterTests
{
    [Fact]
    public void HashedExport_PreservesUtf8HashesForLongIdentifiersAndKeepsNamesOnOneLine()
    {
        using var workspace = new TestSettingsWorkspace(nameof(HashedExport_PreservesUtf8HashesForLongIdentifiersAndKeepsNamesOnOneLine));
        string path = Path.Combine(workspace.PrimaryDir, "DEVICES.txt");
        var writer = new DeviceReferenceFileWriter(File.WriteAllText);
        var device = new CycleDevice { Id = "出力 🎧", StableId = new string('Ж', 600), Name = "USB\u2028Audio\u0085Device" };
        Assert.True(writer.WriteIfChanged(path, [device], [], true));
        string text = File.ReadAllText(path);
        Assert.Contains($"{Hash(device.Id)} | USB Audio Device", text);
        Assert.Contains($"  Stable ID: {Hash(device.StableId)}", text);
        Assert.Equal(DeviceReferenceFileMode.Hashed, DeviceReferenceFileWriter.ReadMode(path));

        static string Hash(string value) => "sha256:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..20];
    }

    [Fact]
    public void UnrelatedFile_SurvivesExportDisableAndSettingsReset()
    {
        using var workspace = new TestSettingsWorkspace(nameof(UnrelatedFile_SurvivesExportDisableAndSettingsReset));
        using var logger = Logger.CreateInMemoryForTests();
        var service = new SettingsService(workspace.PrimaryDir, workspace.FallbackDir, logger);
        string path = Path.Combine(workspace.PrimaryDir, "DEVICES.txt");
        const string unrelated = "AudioPilot device reference\r\nMy personal device list";
        File.WriteAllText(path, unrelated);
        service.GenerateDeviceReferenceFile([], [], true);
        Assert.Equal(unrelated, File.ReadAllText(path));
        service.DeleteDeviceReferenceFiles();
        service.DeleteSettingsFiles();
        Assert.Equal(unrelated, File.ReadAllText(path));
    }

    [Fact]
    public void PlaintextCleanup_RetriesLockedFileAndPreservesHashedExportAcrossFallback()
    {
        using var workspace = new TestSettingsWorkspace(nameof(PlaintextCleanup_RetriesLockedFileAndPreservesHashedExportAcrossFallback));
        using var logger = Logger.CreateInMemoryForTests();
        var service = new SettingsService(workspace.PrimaryDir, workspace.FallbackDir, logger);
        string primary = Path.Combine(workspace.PrimaryDir, "DEVICES.txt");
        string fallback = Path.Combine(workspace.FallbackDir, "DEVICES.txt");
        var writer = new DeviceReferenceFileWriter(File.WriteAllText);
        writer.WriteIfChanged(primary, [new() { Id = "private-id" }], [], false);
        writer.WriteIfChanged(fallback, [new() { Id = "private-id" }], [], true);

        using (File.Open(primary, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.False(service.DeleteDeviceReferenceFiles(plaintextOnly: true));
        Assert.True(service.DeleteDeviceReferenceFiles(plaintextOnly: true));
        Assert.False(File.Exists(primary));
        Assert.Equal(DeviceReferenceFileMode.Hashed, DeviceReferenceFileWriter.ReadMode(fallback));
        Assert.True(service.DeleteDeviceReferenceFiles());
        Assert.False(File.Exists(fallback));
    }

    [Fact]
    public async Task RedirectedReferenceRoot_CannotReplaceOrDeleteAnotherProfilesExport()
    {
        using var workspace = new TestSettingsWorkspace(nameof(RedirectedReferenceRoot_CannotReplaceOrDeleteAnotherProfilesExport));
        using var logger = Logger.CreateInMemoryForTests();
        string target = Path.Combine(workspace.FallbackDir, "DEVICES.txt");
        var writer = new DeviceReferenceFileWriter(File.WriteAllText);
        writer.WriteIfChanged(target, [new() { Id = "other-profile" }], [], false);
        string link = Path.Combine(workspace.Root, "redirected");
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            Arguments = "/d /v:off /c mklink /J \"%AUDIOPILOT_TEST_LINK%\" \"%AUDIOPILOT_TEST_TARGET%\"",
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.Environment["AUDIOPILOT_TEST_LINK"] = link;
        start.Environment["AUDIOPILOT_TEST_TARGET"] = workspace.FallbackDir;
        try
        {
            using var command = Process.Start(start)!;
            await command.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.Equal(0, command.ExitCode);
            Assert.Throws<IOException>(() => writer.WriteIfChanged(Path.Combine(link, "DEVICES.txt"), [new() { Id = "other-profile" }], [], false));
            var service = new SettingsService(workspace.PrimaryDir, workspace.PrimaryDir, logger, deviceReferenceRoot: link);
            service.GenerateDeviceReferenceFile([], [], true);
            service.DeleteDeviceReferenceFiles();
            service.DeleteSettingsFiles();
            Assert.Contains("other-profile", File.ReadAllText(target));
        }
        finally
        {
            if (Directory.Exists(link)) Directory.Delete(link);
        }
    }

    [Fact]
    public void ExistingExport_IsNotRewrittenAfterRestartButExternalChangesAreRepaired()
    {
        using var workspace = new TestSettingsWorkspace(nameof(ExistingExport_IsNotRewrittenAfterRestartButExternalChangesAreRepaired));
        string path = Path.Combine(workspace.PrimaryDir, "DEVICES.txt");
        CycleDevice[] devices = [new() { Id = "endpoint", Name = "Speakers", StableId = " Opaque " }];
        int writes = 0;
        void Write(string target, string content) { writes++; File.WriteAllText(target, content); }
        var writer = new DeviceReferenceFileWriter(Write);
        Assert.True(writer.WriteIfChanged(path, devices, [], true));
        string expected = File.ReadAllText(path);
        var restarted = new DeviceReferenceFileWriter(Write);
        Assert.False(restarted.WriteIfChanged(path, devices, [], true));
        Assert.Equal(1, writes);

        DateTime timestamp = File.GetLastWriteTimeUtc(path);
        File.WriteAllText(path, expected.Replace("Speakers", "Modified", StringComparison.Ordinal));
        File.SetLastWriteTimeUtc(path, timestamp);
        Assert.True(restarted.WriteIfChanged(path, devices, [], true));
        Assert.Equal(expected, File.ReadAllText(path));
        File.WriteAllText(path, expected + "\nendpoint | old plaintext export");
        Assert.True(restarted.WriteIfChanged(path, devices, [], true));
        Assert.Equal(expected, File.ReadAllText(path));
        Assert.Equal(3, writes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StableIds_AreOptionalRespectPrivacyAndTriggerRewrites(bool anonymizeIds)
    {
        using var workspace = new TestSettingsWorkspace(nameof(StableIds_AreOptionalRespectPrivacyAndTriggerRewrites));
        string path = Path.Combine(workspace.PrimaryDir, "DEVICES.txt");
        var writer = new DeviceReferenceFileWriter(File.WriteAllText);
        CycleDevice output = new() { Id = "output-endpoint", Name = "Speakers", StableId = " Opaque-Output " };
        CycleDevice input = new() { Id = "input-endpoint", Name = "Microphone", StableId = "Opaque-Input\r\nValue" };

        Assert.True(writer.WriteIfChanged(path, [output], [input], anonymizeIds));
        string text = File.ReadAllText(path);
        Assert.Equal(2, text.Split("  Stable ID:", StringSplitOptions.None).Length - 1);
        if (anonymizeIds)
        {
            Assert.DoesNotContain(output.Id, text);
            Assert.DoesNotContain(input.Id, text);
            Assert.DoesNotContain("Opaque", text);
            Assert.Equal(4, text.Split("sha256:", StringSplitOptions.None).Length - 1);
        }
        else
        {
            Assert.Contains("output-endpoint | Speakers" + Environment.NewLine + "  Stable ID:  Opaque-Output ", text);
            Assert.Contains("input-endpoint | Microphone" + Environment.NewLine + "  Stable ID: Opaque-Input  Value", text);
        }
        Assert.False(writer.WriteIfChanged(path, [output], [input], anonymizeIds));
        output.StableId = " Opaque-output ";
        Assert.True(writer.WriteIfChanged(path, [output], [input], anonymizeIds));
        Assert.NotEqual(text, File.ReadAllText(path));
        output.StableId = null;
        input.StableId = string.Empty;
        Assert.True(writer.WriteIfChanged(path, [output], [input], anonymizeIds));
        Assert.DoesNotContain("Stable ID:", File.ReadAllText(path));
    }

    [Fact]
    public void FailedWrite_IsRetriedAndDeletedExportIsRecreated()
    {
        using var workspace = new TestSettingsWorkspace(nameof(FailedWrite_IsRetriedAndDeletedExportIsRecreated));
        string path = Path.Combine(workspace.PrimaryDir, "DEVICES.txt");
        int writes = 0;
        var writer = new DeviceReferenceFileWriter((target, content) =>
        {
            if (++writes == 1) throw new IOException("Unavailable destination");
            File.WriteAllText(target, content);
        });
        CycleDevice[] devices = [new() { Id = "out-1", Name = "Speakers" }];

        Assert.Throws<IOException>(() => writer.WriteIfChanged(path, devices, [], false));
        Assert.True(writer.WriteIfChanged(path, devices, [], false));
        Assert.False(writer.WriteIfChanged(path, devices, [], false));
        File.Delete(path);
        Assert.True(writer.WriteIfChanged(path, devices, [], false));

        Assert.Equal(3, writes);
        Assert.Contains("out-1 | Speakers", File.ReadAllText(path));
    }

    [Fact]
    public void Export_ReordersConsistentlyButRewritesForNamesModesAndDestination()
    {
        using var workspace = new TestSettingsWorkspace(nameof(Export_ReordersConsistentlyButRewritesForNamesModesAndDestination));
        string path = Path.Combine(workspace.PrimaryDir, "DEVICES.txt");
        var writer = new DeviceReferenceFileWriter(File.WriteAllText);
        CycleDevice first = new() { Id = "out-1", Name = "Speakers" };
        CycleDevice second = new() { Id = "out-2", Name = "Headset" };

        Assert.True(writer.WriteIfChanged(path, [second, first], [], false));
        Assert.False(writer.WriteIfChanged(path, [first, second], [], false));
        first.Name = "Speakers\r\n[INPUT DEVICES]";
        Assert.True(writer.WriteIfChanged(path, [first, second], [], false));
        Assert.Contains("out-1 | Speakers  [INPUT DEVICES]", File.ReadAllText(path));
        Assert.True(writer.WriteIfChanged(path, [first, second], [], true));
        Assert.DoesNotContain("out-1", File.ReadAllText(path));
        Assert.Contains("sha256:", File.ReadAllText(path));
        Assert.True(writer.WriteIfChanged(Path.Combine(workspace.PrimaryDir, "OTHER.txt"), [first, second], [], true));
        first.Id = "out-3";
        Assert.True(writer.WriteIfChanged(path, [first, second], [], true));
    }
}
