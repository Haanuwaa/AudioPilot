using System.Text;
using System.Text.Json;
using AudioPilot.Constants;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Services.Configuration;

public sealed class SettingsServiceTests : IDisposable
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void LockedProfile_CannotSupplyAStaleModelForALaterSave(bool withBackup, bool readOnly)
    {
        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        if (withBackup) service.SaveSettings(new Settings { App = new() { Theme = AppTheme.Dark } });
        service.SaveSettings(new Settings { App = new() { Theme = AppTheme.Light } });
        string path = service.GetSettingsPath();
        byte[] expected = File.ReadAllBytes(path);
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Throws<IOException>(() => readOnly ? service.LoadSettingsReadOnly() : service.LoadSettings());
        }

        Assert.Equal(expected, File.ReadAllBytes(path));
        Assert.False(File.Exists(Path.Combine(_workspace.FallbackDir, "settings.json")));
        Assert.Equal(AppTheme.Light, service.LoadSettings().App.Theme);
        Assert.Null(service.LastLoadWarningResource);
    }

    [Fact]
    public void DeviceChangeFilterSurvivesSettingsAndRejectsIncompleteOrUnsupportedFilters()
    {
        var change = new RoutineDeviceChange(DeviceChangeScope.Any, DeviceAvailabilityTransition.Connected);
        var trigger = new RoutineTrigger { Kind = RoutineTriggerKind.DeviceChange, DeviceChange = change };
        string json = JsonSerializer.Serialize(trigger, SettingsJson.Options);
        Assert.Equal(change, JsonSerializer.Deserialize<RoutineTrigger>(json, SettingsJson.Options)!.DeviceChange);
        Assert.DoesNotContain("DeviceTransition", json, StringComparison.Ordinal);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<RoutineTrigger>(
            """{"Kind":"DeviceChange","DeviceChange":{"Scope":"Input"}}""", SettingsJson.Options));
        Assert.NotNull((trigger with { Kind = RoutineTriggerKind.SystemResume }).ValidateMessage());
        Assert.NotNull((trigger with { DeviceChange = change with { Transition = DeviceAvailabilityTransition.BecomesDefault } }).ValidateMessage());
        Assert.NotNull((trigger with { DeviceChange = change with { Scope = (DeviceChangeScope)99 } }).ValidateMessage());
        var any = trigger with { DeviceChange = new(DeviceChangeScope.Any, DeviceAvailabilityTransition.Both) };
        Assert.Null(any.Normalize().DeviceChange);
        Assert.Equal(any.ConfigurationKey, any.Normalize().ConfigurationKey);
    }

    [Theory]
    [InlineData("""{"ApplicationPat":"private-value"}""")]
    [InlineData("""{"RunningAppPath":"private-value","ApplicationMustBeRunning":true}""")]
    [InlineData("""{"RunningAppPath":"","ApplicationMustBeRunning":true,"ConnectedNetwork":"Home"}""")]
    [InlineData("""{"RunningAppPath":"","ApplicationMustBeRunning":true,"Unrecognized":true}""")]
    [InlineData("""{"RunningAppPath":"","ApplicationMustBeRunning":false}""")]
    [InlineData("""{"Device":{"Id":"speakers","Playbak":false}}""")]
    [InlineData("""{"ApplicationState":"unknown"}""")]
    [InlineData("""{"Obs":null}""")]
    [InlineData("""{"Obs":"Streaming, Recording"}""")]
    [InlineData("""{"Obs":"private-value"}""")]
    [InlineData("null")]
    public void UnreadableConditionsBlockOnlyTheirRoutineAndSurviveSaves(string block)
    {
        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        string path = Path.Combine(_workspace.PrimaryDir, AppConstants.Files.SettingsFileName);
        string json = """
            {"SchemaVersion":"1.0.0","Routines":{"Items":[
              {"Id":"test","Name":"Guarded","Enabled":true,"Conditions":BLOCK,
               "Triggers":[{"Id":"start","Kind":"AudioPilotStartup"}],"OutputVolumePercent":40},
              {"Id":"other","Name":"Other","Enabled":true,"OutputVolumePercent":60}
            ]}}
            """.Replace("BLOCK", block, StringComparison.Ordinal);
        File.WriteAllText(path, json);
        var loaded = service.LoadSettings();
        Check(loaded);
        var edit = loaded.Clone();
        edit.Startup.Enabled = !loaded.Startup.Enabled;
        var merged = SettingsSavePatch.Capture(loaded, edit).Apply(service.LoadSettingsReadOnly());
        service.SaveSettings(merged);
        Check(service.LoadSettings());
        Check(SettingsTransferService.ParseImportedSettings("""{"Startup":{"Enabled":false}}""", merged, false));
        foreach (bool replace in new[] { true, false })
            Assert.ThrowsAny<JsonException>(() => SettingsTransferService.ParseImportedSettings(json, merged, replace));

        void Check(Settings settings)
        {
            var guarded = settings.Routines.Items[0];
            var conditions = guarded.Conditions;
            Assert.True(guarded.Enabled);
            Assert.True(conditions.HasRequirements);
            Assert.Single(guarded.Triggers);
            Assert.Equal(40, guarded.OutputVolumePercent);
            Assert.True(JsonElement.DeepEquals(JsonSerializer.Deserialize<JsonElement>(block), conditions.Unreadable!.Value));
            var failure = RoutineConditionEvaluator.Evaluate(conditions, new RoutineReadOperations(_ => []), TestContext.Current.CancellationToken);
            Assert.Equal("routine-condition-invalid", failure?.Code);
            Assert.DoesNotContain("private-value", failure!.Value.Reason, StringComparison.Ordinal);
            Assert.DoesNotContain("private-value", conditions.Summary, StringComparison.Ordinal);
            Assert.Throws<InvalidDataException>(() => RoutinePreset.From(guarded));
            Assert.False(settings.Routines.Items[1].Conditions.HasRequirements);
            var diagnostics = SettingsValidationService.EvaluateDiagnostics(settings, null, null, includeDeviceAvailability: false);
            var issue = Assert.Single(diagnostics.Warnings, item => item.Code == "invalid-routine-conditions-0");
            Assert.False(issue.IsBlocking);
            Assert.Contains("#1", issue.SuggestedAction, StringComparison.Ordinal);
            Assert.DoesNotContain("private-value", issue.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("""{"DeviceMuted":false}""")]
    [InlineData("""{"SecondDeviceMustBeCommunicationsDefault":true}""")]
    [InlineData("""{"DeviceAvailable":false}""")]
    [InlineData("""{"ActivityRequired":false}""")]
    [InlineData("""{"WebsiteAudioRequired":false}""")]
    [InlineData("""{"NetworkMustBeConnected":false}""")]
    [InlineData("""{"NetworkMustBeConnected":false,"ConnectedNetwork":" "}""")]
    [InlineData("""{"RunningAppPath":"","ApplicationMustBeRunning":true,"DeviceMustBeDefault":true}""", true)]
    public void MissingConditionTargetAllowsUnrelatedChangesButCannotBeImported(string block, bool unknownFields = false)
    {
        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        string json = """
            {"SchemaVersion":"1.0.0","Routines":{"Items":[
              {"Id":"blocked","Name":"Blocked","Enabled":true,"Conditions":BLOCK,"OutputVolumePercent":40},
              {"Id":"valid","Name":"Other","Enabled":true,"OutputVolumePercent":60}
            ]}}
            """.Replace("BLOCK", block, StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(_workspace.PrimaryDir, AppConstants.Files.SettingsFileName), json);
        var loaded = service.LoadSettings();
        Assert.True(loaded.Routines.Items[0].Conditions.RequiresRepair);
        var edit = loaded.Clone();
        edit.Routines.Items[1].OutputVolumePercent = 65;
        Assert.False(SettingsCommitValidator.Validate(edit).HasBlockingIssues);
        service.SaveSettings(edit);
        var imported = AudioPilot.Coordinators.AppSettingsTransferCoordinator.PrepareImport(
            """{"Startup":{"Enabled":false}}""", service.LoadSettings(), replaceImport: false);
        var guarded = imported.Routines.Items[0];
        Assert.True(guarded.Conditions.HasRequirements);
        Assert.True(JsonElement.DeepEquals(JsonSerializer.Deserialize<JsonElement>(block),
            JsonSerializer.SerializeToElement(guarded.Conditions, SettingsJson.Options)));
        Assert.Equal(65, imported.Routines.Items[1].OutputVolumePercent);
        void Replace() => AudioPilot.Coordinators.AppSettingsTransferCoordinator.PrepareImport(json, imported, replaceImport: true);
        if (unknownFields) Assert.ThrowsAny<JsonException>(Replace);
        else Assert.Throws<InvalidDataException>(Replace);
    }

    [Fact]
    public void FallbackDoesNotDropAnUnknownRequirementDuringRecovery()
    {
        string path = Path.Combine(_workspace.FallbackDir, AppConstants.Files.SettingsFileName);
        File.WriteAllText(path, """{"Routines":{"Items":[{"Id":"blocked","Conditions":{"BadKey":"private-value"}}]}}""");
        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        Assert.True(Assert.Single(service.LoadSettings().Routines.Items).Conditions.Unreadable.HasValue);
        Assert.True(Assert.Single(service.LoadSettingsReadOnly().Routines.Items).Conditions.Unreadable.HasValue);
    }

    [Fact]
    public void LocalDeviceReferencesRemainSeparateWhenSettingsFallBack()
    {
        string local = Path.Combine(_workspace.Root, "local");
        string blocked = Path.Combine(_workspace.Root, "blocked");
        File.WriteAllText(blocked, "not-a-directory");
        using var logger = Logger.CreateInMemoryForTests();
        var service = new SettingsService(blocked, _workspace.FallbackDir, logger, deviceReferenceRoot: local);
        service.SaveSettings(new Settings());
        service.GenerateDeviceReferenceFile([new() { Id = "out", Name = "Fixture speaker" }], [], anonymizeIds: false);
        Assert.Equal(Path.Combine(_workspace.FallbackDir, "settings.json"), service.GetSettingsPath());
        Assert.Contains("Fixture speaker", File.ReadAllText(Path.Combine(local, "DEVICES.txt")), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_workspace.FallbackDir, "DEVICES.txt")));
    }

    [Fact]
    public void HealthReportsSaveFailureAndRecoveryWithoutPathsOrExtraWrites()
    {
        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        Assert.Null(service.CaptureHealth(true, false).LastSaveSucceeded);
        string primary = Path.Combine(_workspace.PrimaryDir, AppConstants.Files.SettingsFileName);
        string fallback = Path.Combine(_workspace.FallbackDir, AppConstants.Files.SettingsFileName);
        Directory.CreateDirectory(primary);
        Directory.CreateDirectory(fallback);
        Assert.ThrowsAny<Exception>(() => service.SaveSettings(new Settings()));
        var failure = service.CaptureHealth(true, true);
        Assert.False(failure.LastSaveSucceeded);
        Assert.True(failure.SavePending);
        Assert.NotNull(failure.LastSaveAttemptUtc);
        Assert.DoesNotContain(_workspace.PrimaryDir, JsonSerializer.Serialize(failure), StringComparison.OrdinalIgnoreCase);
        Directory.Delete(primary);
        Directory.Delete(fallback);
        service.SaveSettings(new Settings());
        var success = service.CaptureHealth(false, false);
        Assert.True(success.LastSaveSucceeded);
        Assert.Null(success.LastSaveError);
        Assert.False(success.AutoSaveEnabled);
        Assert.False(success.SavePending);
        DateTime written = File.GetLastWriteTimeUtc(service.GetSettingsPath());
        service.CaptureHealth(false, false);
        Assert.Equal(written, File.GetLastWriteTimeUtc(service.GetSettingsPath()));
    }

    [Fact]
    public void CombiningValidRoutineBatches_RejectsOversizedSettingsBeforeChangingSavedFileOrBackups()
    {
        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        var settings = new Settings();
        settings.Routines.Items.AddRange(BuildRoutines(0));
        service.SaveSettings(settings);
        settings.App.Theme = AppTheme.Dark;
        service.SaveSettings(settings);
        string path = service.GetSettingsPath();
        string backups = Path.Combine(_workspace.PrimaryDir, AppConstants.Files.BackupFolderName);
        string backup = Assert.Single(Directory.GetFiles(backups));
        byte[] saved = File.ReadAllBytes(path), savedBackup = File.ReadAllBytes(backup);

        var imported = RoutineTransferService.ParseRoutineCollection(JsonSerializer.Serialize(
            BuildRoutines(1), SettingsJson.Options));
        settings.Routines.Items.AddRange(imported);
        var error = Assert.Throws<InvalidDataException>(() => service.SaveSettings(settings));

        Assert.Contains("4 MiB settings limit", error.Message, StringComparison.Ordinal);
        Assert.Equal(saved, File.ReadAllBytes(path));
        Assert.Equal(backup, Assert.Single(Directory.GetFiles(backups)));
        Assert.Equal(savedBackup, File.ReadAllBytes(backup));
        Assert.Equal(560, service.LoadSettingsReadOnly(allowRecovery: false).Routines.Items.Count);
        string export = Path.Combine(_workspace.Root, "export.json");
        SettingsTransferService.ExportSettings(service.LoadSettingsReadOnly(allowRecovery: false), export);
        Assert.Equal(saved, File.ReadAllBytes(export));

        static IEnumerable<AudioRoutine> BuildRoutines(int batch) => Enumerable.Range(0, 560).Select(index => new AudioRoutine
        {
            Id = $"routine-{batch}-{index}",
            Name = $"Fixture group {batch}, routine {index}",
            Enabled = false,
            OutputVolumePercent = index % 100,
            Triggers = [.. Enumerable.Range(1, 16).Select(step => new RoutineTrigger
            {
                Id = $"trigger-{step}", Kind = RoutineTriggerKind.Application,
                AppPath = $"C:\\Fixture\\batch-{batch}\\program-{index}-helper-{step}.exe"
            })]
        });
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("invalid")]
    [InlineData("null")]
    [InlineData("locked")]
    public void RefreshRead_RejectsUnavailableSettingsInsteadOfLoadingRecoveryOrDefaults(string failure)
    {
        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        string path = Path.Combine(_workspace.PrimaryDir, "settings.json");
        string backup = Path.Combine(_workspace.PrimaryDir, AppConstants.Files.BackupFolderName, "settings.json.bak");
        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
        File.WriteAllText(backup, "{\"SchemaVersion\":\"1.0.0\",\"App\":{\"Theme\":\"Light\"}}");
        if (failure != "missing") File.WriteAllText(path, failure == "invalid" ? "{" : failure == "null" ? "null" : "{}");

        using (FileStream? held = failure == "locked" ? File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None) : null)
        {
            if (failure is "invalid" or "null") Assert.Throws<JsonException>(() => service.LoadSettingsReadOnly(allowRecovery: false));
            else Assert.ThrowsAny<IOException>(() => service.LoadSettingsReadOnly(allowRecovery: false));
        }

        File.WriteAllText(path, "{\"SchemaVersion\":\"1.0.0\",\"App\":{\"Theme\":\"Dark\"}}");
        Assert.Equal(AppTheme.Dark, service.LoadSettingsReadOnly(allowRecovery: false).App.Theme);
        Assert.Contains("Light", File.ReadAllText(backup), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("partial")]
    [InlineData("backup")]
    public void ReadOnlyLoadDoesNotCreateNormalizeOrRestoreFiles(string source)
    {
        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        string path = Path.Combine(_workspace.PrimaryDir, "settings.json");
        string? contents = source == "partial" ? "{\"SchemaVersion\":\"1.0.0\",\"App\":{\"Theme\":\"Dark\"}}" : null;
        if (contents != null) File.WriteAllText(path, contents);
        if (source == "backup")
        {
            string backup = Path.Combine(_workspace.PrimaryDir, AppConstants.Files.BackupFolderName, "settings.json.bak");
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            File.WriteAllText(backup, "{\"SchemaVersion\":\"1.0.0\",\"App\":{\"Theme\":\"Dark\"}}");
        }
        string[] before = Directory.GetFiles(_workspace.PrimaryDir, "*", SearchOption.AllDirectories);
        Settings loaded = service.LoadSettingsReadOnly();
        Assert.Equal(source == "missing" ? AppTheme.System : AppTheme.Dark, loaded.App.Theme);
        Assert.Equal(before, Directory.GetFiles(_workspace.PrimaryDir, "*", SearchOption.AllDirectories));
        if (contents == null) Assert.False(File.Exists(path));
        else Assert.Equal(contents, File.ReadAllText(path));
    }

    [Theory]
    [InlineData("primary")]
    [InlineData("fallback")]
    [InlineData("backup")]
    [InlineData("pending")]
    [InlineData("unreadable")]
    public void DeleteSettingsFiles_ReportsLockedFiles_AndCanBeRetried(string target)
    {
        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        string primary = Path.Combine(_workspace.PrimaryDir, "settings.json");
        string fallback = Path.Combine(_workspace.FallbackDir, "settings.json");
        string backupDirectory = Path.Combine(_workspace.PrimaryDir, AppConstants.Files.BackupFolderName);
        Directory.CreateDirectory(backupDirectory);
        string backup = Path.Combine(backupDirectory, "settings.json.bak");
        string secondBackup = backup + ".1";
        string pendingBackup = backup + ".pending";
        var originals = new Dictionary<string, string>
        {
            [primary] = "{\"source\":\"primary\"}",
            [fallback] = "{\"source\":\"fallback\"}",
            [backup] = "{\"source\":\"backup\"}",
            [secondBackup] = "{\"source\":\"older\"}",
            [pendingBackup] = "{\"source\":\"pending\"}",
        };
        foreach ((string path, string contents) in originals) File.WriteAllText(path, contents);
        string lockedPath = target switch { "primary" => primary, "fallback" => fallback, "pending" => pendingBackup, _ => backup };
        using (File.Open(lockedPath, FileMode.Open, FileAccess.Read, target == "unreadable" ? FileShare.None : FileShare.Read))
        {
            Assert.Throws<AggregateException>(service.DeleteSettingsFiles);
            Assert.True(File.Exists(lockedPath));
            foreach (string path in new[] { primary, fallback, backup, secondBackup, pendingBackup })
                Assert.True(File.Exists(path), path);
        }

        foreach ((string path, string contents) in originals)
            Assert.Equal(contents, File.ReadAllText(path));
        Assert.Empty(Directory.EnumerateFiles(_workspace.PrimaryDir, "*.reset-*.tmp", SearchOption.AllDirectories));
        Assert.Empty(Directory.EnumerateFiles(_workspace.FallbackDir, "*.reset-*.tmp", SearchOption.AllDirectories));

        service.DeleteSettingsFiles();
        Assert.False(File.Exists(primary));
        Assert.False(File.Exists(fallback));
        Assert.False(File.Exists(backup));
        Assert.False(File.Exists(secondBackup));
        Assert.False(File.Exists(pendingBackup));
    }

    private readonly TestSettingsWorkspace _workspace;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SuccessfulFallbackRemainsAuthoritativeAcrossLoadsRestartsAndOtherWriters(bool primaryWritableAgain)
    {
        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        var otherWriter = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        service.SaveSettings(new Settings { App = new() { Theme = AppTheme.Dark } });
        string primary = service.GetSettingsPath();
        File.SetAttributes(primary, FileAttributes.ReadOnly);
        try
        {
            service.SaveSettings(new Settings { App = new() { Theme = AppTheme.Light } });
            string fallback = Path.Combine(_workspace.FallbackDir, "settings.json");
            Assert.Equal(fallback, service.GetSettingsPath());
            if (primaryWritableAgain) File.SetAttributes(primary, FileAttributes.Normal);
            Assert.True(service.SettingsFileExists());
            Assert.Equal(fallback, service.GetSettingsPath());
            Assert.Equal(AppTheme.Light, service.LoadSettings().App.Theme);
            var restarted = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
            Assert.Equal(fallback, restarted.GetSettingsPath());
            Assert.True(restarted.SettingsFileExists());
            Assert.Equal(AppTheme.Light, restarted.LoadSettingsReadOnly(allowRecovery: false).App.Theme);
            Assert.Equal(AppTheme.Light, restarted.LoadSettings().App.Theme);

            otherWriter.SaveSettings(new Settings { App = new() { Theme = AppTheme.System } });
            Assert.Equal(fallback, otherWriter.GetSettingsPath());
            Assert.Equal(AppTheme.System, restarted.LoadSettings().App.Theme);
            Assert.Contains("Dark", File.ReadAllText(primary), StringComparison.Ordinal);
            string marker = Assert.Single(Directory.GetFiles(_workspace.FallbackDir, "*.location"));
            Assert.DoesNotContain(_workspace.PrimaryDir, File.ReadAllText(marker), StringComparison.OrdinalIgnoreCase);
        }
        finally { File.SetAttributes(primary, FileAttributes.Normal); }
    }

    [Fact]
    public void ResetByAnotherWriterClearsStaleFallbackForProbesAndSaves()
    {
        var writer = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        writer.SaveSettings(new Settings { App = new() { Theme = AppTheme.Dark } });
        string primary = writer.GetSettingsPath();
        File.SetAttributes(primary, FileAttributes.ReadOnly);
        try { writer.SaveSettings(new Settings { App = new() { Theme = AppTheme.Light } }); }
        finally { File.SetAttributes(primary, FileAttributes.Normal); }
        Assert.Equal(Path.Combine(_workspace.FallbackDir, AppConstants.Files.SettingsFileName), writer.GetSettingsPath());
        var observer = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir).DeleteSettingsFiles();

        Assert.False(observer.SettingsFileExists());
        Assert.Equal(primary, observer.GetSettingsPath());
        writer.SaveSettings(new Settings());
        Assert.Equal(primary, writer.GetSettingsPath());
        Assert.True(File.Exists(primary));
        Assert.Empty(Directory.GetFiles(_workspace.FallbackDir, "*.location"));
    }

    [Fact]
    public void FallbackMarkerDoesNotOverrideAnotherPrimaryAndResetRemovesIt()
    {
        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        service.SaveSettings(new Settings { App = new() { Theme = AppTheme.Dark } });
        string primary = service.GetSettingsPath();
        File.SetAttributes(primary, FileAttributes.ReadOnly);
        try { service.SaveSettings(new Settings { App = new() { Theme = AppTheme.Light } }); }
        finally { File.SetAttributes(primary, FileAttributes.Normal); }
        string otherRoot = Path.Combine(_workspace.Root, "other-copy");
        var other = new SettingsService(otherRoot, _workspace.FallbackDir);
        other.SaveSettings(new Settings { App = new() { Theme = AppTheme.System } });
        Assert.Equal(AppTheme.System, other.LoadSettings().App.Theme);

        service.DeleteSettingsFiles();

        Assert.Empty(Directory.GetFiles(_workspace.FallbackDir, "*.location"));
        Assert.False(service.SettingsFileExists());
        service.SaveSettings(new Settings());
        Assert.Equal(primary, service.GetSettingsPath());
    }

    [Fact]
    public void MissingAuthoritativeFallbackUsesItsBackupInsteadOfStalePrimary()
    {
        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        service.SaveSettings(new Settings { App = new() { Theme = AppTheme.Dark } });
        string primary = service.GetSettingsPath();
        File.SetAttributes(primary, FileAttributes.ReadOnly);
        try
        {
            service.SaveSettings(new Settings { App = new() { Theme = AppTheme.Light } });
            service.SaveSettings(new Settings { App = new() { Theme = AppTheme.System } });
        }
        finally { File.SetAttributes(primary, FileAttributes.Normal); }
        File.Delete(service.GetSettingsPath());
        var restarted = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);

        Assert.True(restarted.SettingsFileExists());
        Assert.Equal(Path.Combine(_workspace.FallbackDir, "settings.json"), restarted.GetSettingsPath());
        Assert.Equal(AppTheme.Light, restarted.LoadSettings().App.Theme);
    }

    [Fact]
    public void MissingAuthoritativeFallbackRecognizesPrimaryBackupWithoutReactivatingStalePrimary()
    {
        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        service.SaveSettings(new Settings { App = new() { Theme = AppTheme.Dark } });
        service.SaveSettings(new Settings { App = new() { Theme = AppTheme.Light } });
        string primary = service.GetSettingsPath();
        File.SetAttributes(primary, FileAttributes.ReadOnly);
        try { service.SaveSettings(new Settings { App = new() { Theme = AppTheme.System } }); }
        finally { File.SetAttributes(primary, FileAttributes.Normal); }
        string fallback = Path.Combine(_workspace.FallbackDir, "settings.json");
        File.Delete(fallback);

        var restarted = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        Assert.True(restarted.SettingsFileExists());
        Assert.Equal(fallback, restarted.GetSettingsPath());
        Assert.Equal(AppTheme.Dark, restarted.LoadSettingsReadOnly().App.Theme);
        Assert.False(File.Exists(fallback));
        restarted.DeleteSettingsFiles();
        Assert.False(restarted.SettingsFileExists());
    }

    [Fact]
    public void FailedFallbackDoesNotChangeAuthorityAndCanRetryPrimary()
    {
        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        service.SaveSettings(new Settings { App = new() { Theme = AppTheme.Dark } });
        string primary = service.GetSettingsPath();
        string blocked = Path.Combine(_workspace.FallbackDir, "settings.json");
        Directory.CreateDirectory(blocked);
        File.SetAttributes(primary, FileAttributes.ReadOnly);
        try { Assert.Throws<IOException>(() => service.SaveSettings(new Settings { App = new() { Theme = AppTheme.Light } })); }
        finally { File.SetAttributes(primary, FileAttributes.Normal); }

        Assert.Equal(primary, service.GetSettingsPath());
        Assert.Empty(Directory.GetFiles(_workspace.FallbackDir, "*.location"));
        service.SaveSettings(new Settings { App = new() { Theme = AppTheme.Light } });
        Assert.Equal(primary, service.GetSettingsPath());
        Assert.Equal(AppTheme.Light, service.LoadSettings().App.Theme);
    }

    [Fact]
    public void MarkerCommitFailureIsReportedAndRetryCanCommitAuthority()
    {
        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        service.SaveSettings(new Settings { App = new() { Theme = AppTheme.Dark } });
        string primary = service.GetSettingsPath();
        File.SetAttributes(primary, FileAttributes.ReadOnly);
        try { service.SaveSettings(new Settings { App = new() { Theme = AppTheme.Light } }); }
        finally { File.SetAttributes(primary, FileAttributes.Normal); }
        string marker = Assert.Single(Directory.GetFiles(_workspace.FallbackDir, "*.location"));
        service.DeleteSettingsFiles();
        service.SaveSettings(new Settings { App = new() { Theme = AppTheme.Dark } });
        Directory.CreateDirectory(marker);
        File.SetAttributes(primary, FileAttributes.ReadOnly);
        try
        {
            Assert.Throws<IOException>(() => service.SaveSettings(new Settings { App = new() { Theme = AppTheme.Light } }));
            Assert.Equal(primary, service.GetSettingsPath());
            Assert.Equal(AppTheme.Dark, new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir).LoadSettings().App.Theme);
            Directory.Delete(marker);
            service.SaveSettings(new Settings { App = new() { Theme = AppTheme.Light } });
            Assert.Equal(AppTheme.Light, new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir).LoadSettings().App.Theme);
        }
        finally { File.SetAttributes(primary, FileAttributes.Normal); }
    }

    [Fact]
    public void LockedAuthorityMarkerMakesResetRollbackAndAllowsRetry()
    {
        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        service.SaveSettings(new Settings { App = new() { Theme = AppTheme.Dark } });
        string primary = service.GetSettingsPath();
        File.SetAttributes(primary, FileAttributes.ReadOnly);
        try { service.SaveSettings(new Settings { App = new() { Theme = AppTheme.Light } }); }
        finally { File.SetAttributes(primary, FileAttributes.Normal); }
        string marker = Assert.Single(Directory.GetFiles(_workspace.FallbackDir, "*.location"));
        using (File.Open(marker, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.Throws<AggregateException>(service.DeleteSettingsFiles);
            Assert.True(File.Exists(primary));
            Assert.True(File.Exists(service.GetSettingsPath()));
            Assert.True(File.Exists(marker));
        }
        Assert.Equal(AppTheme.Light, new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir).LoadSettings().App.Theme);
        service.DeleteSettingsFiles();
        Assert.False(File.Exists(marker));
        Assert.False(service.SettingsFileExists());
    }

    [Fact]
    public void DeleteSettingsFiles_ReadOnlyBackupPreservesSettings_AndLeavesNoTemporaryCopies()
    {
        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        string primary = Path.Combine(_workspace.PrimaryDir, "settings.json");
        string backupDirectory = Path.Combine(_workspace.PrimaryDir, AppConstants.Files.BackupFolderName);
        Directory.CreateDirectory(backupDirectory);
        string backup = Path.Combine(backupDirectory, "settings.json.bak");
        File.WriteAllText(primary, "{}");
        File.WriteAllText(backup, "{}");
        File.SetAttributes(backup, FileAttributes.ReadOnly);
        try
        {
            Assert.Throws<AggregateException>(service.DeleteSettingsFiles);
            Assert.Equal("{}", File.ReadAllText(primary));
            Assert.Equal("{}", File.ReadAllText(backup));
            Assert.Empty(Directory.EnumerateFiles(_workspace.PrimaryDir, "*.reset-*.tmp", SearchOption.AllDirectories));
        }
        finally { File.SetAttributes(backup, FileAttributes.Normal); }
        service.DeleteSettingsFiles();
        Assert.False(service.SettingsFileExists());
    }

    [Fact]
    public void SaveSettings_LockedBackupSourcePreservesDestinationAndCommitsPrimary()
    {
        using var logger = Logger.CreateInMemoryForTests();
        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir, logger);
        service.SaveSettings(new Settings { App = new() { Theme = AppTheme.Dark } });
        string backups = Path.Combine(_workspace.PrimaryDir, AppConstants.Files.BackupFolderName);
        Directory.CreateDirectory(backups);
        string source = Path.Combine(backups, "settings.json.bak.3");
        string destination = Path.Combine(backups, "settings.json.bak.4");
        File.WriteAllText(source, "source history");
        File.WriteAllText(destination, "destination history");
        using var held = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        service.SaveSettings(new Settings { App = new() { Theme = AppTheme.Light } });

        Assert.Equal("destination history", File.ReadAllText(destination));
        Assert.Equal(Path.Combine(_workspace.PrimaryDir, "settings.json"), service.GetSettingsPath());
        Assert.Equal(AppTheme.Light, new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir, logger).LoadSettings().App.Theme);
        string pending = Path.Combine(backups, "settings.json.bak.pending");
        Assert.Equal(AppTheme.Dark, JsonSerializer.Deserialize<Settings>(File.ReadAllText(pending), SettingsJson.Options)!.App.Theme);
        for (int index = 0; index < 6; index++)
            service.SaveSettings(new Settings { App = new() { Theme = index % 2 == 0 ? AppTheme.Dark : AppTheme.Light } });
        Assert.Equal(3, Directory.GetFiles(backups).Length);
        Assert.Empty(Directory.GetFiles(_workspace.PrimaryDir, "*.tmp"));
        held.Dispose();
        service.SaveSettings(new Settings { App = new() { Theme = AppTheme.System } });
        Assert.False(File.Exists(pending));
        Assert.Equal(AppTheme.Light, JsonSerializer.Deserialize<Settings>(File.ReadAllText(Path.Combine(backups, "settings.json.bak")), SettingsJson.Options)!.App.Theme);
        Assert.Contains("settings-backup-rotation-failed", logger.DisposeAndReadLogTextForTests());
    }

    [Theory]
    [InlineData(FileShare.Read)]
    [InlineData(FileShare.ReadWrite)]
    public void SaveSettings_LockedActiveFilePreservesHistoryAndRequiresRetry(FileShare share)
    {
        using var logger = Logger.CreateInMemoryForTests();
        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir, logger);
        service.SaveSettings(new Settings { App = new() { Theme = AppTheme.Dark } });
        string backups = Path.Combine(_workspace.PrimaryDir, AppConstants.Files.BackupFolderName);
        Directory.CreateDirectory(backups);
        string[] paths = [.. Enumerable.Range(0, AppConstants.Files.SettingsBackupRetentionCount)
            .Select(index => Path.Combine(backups, "settings.json.bak" + (index == 0 ? "" : $".{index}")))];
        for (int index = 0; index < paths.Length; index++) File.WriteAllText(paths[index], $"history-{index}");
        using var held = new FileStream(Path.Combine(_workspace.PrimaryDir, "settings.json"), FileMode.Open, FileAccess.Read, share);
        Assert.Throws<IOException>(() => service.SaveSettings(new Settings { App = new() { Theme = AppTheme.Light } }));
        for (int index = 0; index < paths.Length; index++) Assert.Equal($"history-{index}", File.ReadAllText(paths[index]));
        Assert.False(File.Exists(Path.Combine(_workspace.FallbackDir, "settings.json")));
        Assert.Empty(Directory.GetFiles(_workspace.PrimaryDir, "*.tmp"));
        held.Dispose();
        Assert.Equal(AppTheme.Dark, new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir, logger).LoadSettings().App.Theme);
        service.SaveSettings(new Settings { App = new() { Theme = AppTheme.Light } });
        Assert.Equal(AppTheme.Light, new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir, logger).LoadSettings().App.Theme);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LoadSettings_RecoversPendingSnapshotOrSkipsItWhenCorrupt(bool corruptPending)
    {
        using var logger = Logger.CreateInMemoryForTests();
        string primary = Path.Combine(_workspace.PrimaryDir, "settings.json");
        File.WriteAllText(primary, "{broken");
        string directory = Path.Combine(_workspace.PrimaryDir, AppConstants.Files.BackupFolderName);
        Directory.CreateDirectory(directory);
        string backup = Path.Combine(directory, "settings.json.bak");
        File.WriteAllText(backup, JsonSerializer.Serialize(new Settings { App = new() { Theme = AppTheme.Light } }, SettingsJson.Options));
        File.WriteAllText(backup + ".pending", corruptPending ? "{broken" : JsonSerializer.Serialize(new Settings { App = new() { Theme = AppTheme.Dark } }, SettingsJson.Options));
        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir, logger);
        Assert.Equal(corruptPending ? AppTheme.Light : AppTheme.Dark, service.LoadSettings().App.Theme);
        Assert.Contains("recovered from backup", service.LastLoadUserWarning);
        Assert.StartsWith("Se recuperaron los ajustes",
            new AudioPilot.Localization.LocalizationService("es").Format(Assert.IsType<AudioPilot.Localization.LocalizedText>(service.LastLoadWarningResource)),
            StringComparison.Ordinal);
    }

    public SettingsServiceTests()
    {
        _workspace = new TestSettingsWorkspace(nameof(SettingsServiceTests));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("{\"Hotkeys\":{\"Media\":{}}}")]
    public void NewOrPartialSettings_LeaveMediaHotkeysUnassigned(string? json)
    {
        if (json != null)
        {
            File.WriteAllText(Path.Combine(_workspace.PrimaryDir, "settings.json"), json);
        }
        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        Settings settings = service.LoadSettings();
        service.SaveSettings(settings);

        HotkeysMediaSettings media = service.LoadSettings().Hotkeys.Media;
        Assert.Empty(media.ShowCurrentTrack);
        Assert.Empty(media.PlayPause);
        Assert.Empty(media.NextTrack);
        Assert.Empty(media.PreviousTrack);
        Assert.Empty(media.SeekForward);
        Assert.Empty(media.SeekBackward);
    }

    [Fact]
    public void SaveAndLoad_RoundTripsSettings_UsingInjectedDirectories()
    {
        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        var expected = new Settings
        {
            DeviceSwitching = new DeviceSwitchingSettings
            {
                PreserveAudioLevels = false,
                BluetoothReconnectEnabled = false,
                Output = new DeviceSwitchingOutputSettings
                {
                    SwitchHotkey = "Ctrl+Alt+.",
                    ReverseSwitchHotkey = "Ctrl+Alt+Left",
                    SwitchRoles = ["Multimedia", "Communications", "Console"],
                    CycleDevices =
                    [
                        new CycleDevice { Id = "out-1", Name = "Speakers" },
                        new CycleDevice { Id = "out-2", Name = "Headphones" }
                    ]
                },
                Input = new DeviceSwitchingInputSettings
                {
                    SwitchHotkey = "Ctrl+Alt+,",
                    ReverseSwitchHotkey = "Ctrl+Alt+Right",
                    SwitchRoles = ["Multimedia", "Communications"],
                    CycleDevices =
                    [
                        new CycleDevice { Id = "in-1", Name = "Mic" }
                    ]
                }
            },
            Routines = new RoutinesSettings
            {
                Items =
                [
                    new AudioRoutine
                    {
                        Id = "routine-1",
                        Name = "Desk",
                        Enabled = true,
                        OutputDeviceId = "out-1",
                        OutputDeviceName = "Speakers",
                        InputDeviceId = "in-1",
                        InputDeviceName = "Mic",
                        Hotkey = "Ctrl+Alt+R"
                    }
                ]
            }
        };

        service.SaveSettings(expected);
        var loaded = service.LoadSettings();

        Assert.Equal(expected.DeviceSwitching.Output.SwitchHotkey, loaded.DeviceSwitching.Output.SwitchHotkey);
        Assert.Equal(expected.DeviceSwitching.Output.ReverseSwitchHotkey, loaded.DeviceSwitching.Output.ReverseSwitchHotkey);
        Assert.Equal(expected.DeviceSwitching.Input.SwitchHotkey, loaded.DeviceSwitching.Input.SwitchHotkey);
        Assert.Equal(expected.DeviceSwitching.Input.ReverseSwitchHotkey, loaded.DeviceSwitching.Input.ReverseSwitchHotkey);
        Assert.Equal(expected.Startup.Enabled, loaded.Startup.Enabled);
        Assert.Equal(expected.App.Theme, loaded.App.Theme);
        Assert.Equal(expected.DeviceSwitching.PreserveAudioLevels, loaded.DeviceSwitching.PreserveAudioLevels);
        Assert.Equal(expected.DeviceSwitching.BluetoothReconnectEnabled, loaded.DeviceSwitching.BluetoothReconnectEnabled);
        Assert.Equal(expected.DeviceSwitching.Output.SwitchRoles, loaded.DeviceSwitching.Output.SwitchRoles);
        Assert.Equal(expected.DeviceSwitching.Input.SwitchRoles, loaded.DeviceSwitching.Input.SwitchRoles);
        Assert.Equal(2, loaded.DeviceSwitching.Output.CycleDevices.Count);
        Assert.Equal("out-1", loaded.DeviceSwitching.Output.CycleDevices[0].Id);
        Assert.Equal("in-1", Assert.Single(loaded.DeviceSwitching.Input.CycleDevices).Id);
        AudioRoutine loadedRoutine = Assert.Single(loaded.Routines.Items);
        Assert.Equal("routine-1", loadedRoutine.Id);
        Assert.Equal("Desk", loadedRoutine.Name);
        Assert.True(loadedRoutine.Enabled);
        Assert.Equal("Ctrl+Alt+R", loadedRoutine.Hotkey);
    }

    [Fact]
    public void LoadSettings_MapsRunAtStartup_AndPreservesTheme()
    {
        string settingsPath = Path.Combine(_workspace.PrimaryDir, "settings.json");
        File.WriteAllText(settingsPath, BuildSupportedSettingsJson(theme: "Light", runAtStartup: true));

        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        var loaded = service.LoadSettings();

        Assert.True(loaded.Startup.Enabled);
        Assert.Equal(AppTheme.Light, loaded.App.Theme);
        Assert.Equal(string.Empty, loaded.DeviceSwitching.Output.ReverseSwitchHotkey);
        Assert.Equal(string.Empty, loaded.DeviceSwitching.Input.ReverseSwitchHotkey);
    }

    [Fact]
    public void LoadSettings_LoadsDefaults_WhenOlderSchemaVersionIsUnsupported()
    {
        string settingsPath = Path.Combine(_workspace.PrimaryDir, "settings.json");
        File.WriteAllText(
            settingsPath,
            BuildSupportedSettingsJson(
                schemaVersion: "0.1.0",
                outputSwitchRoles: ["Multimedia", "Console"],
                inputSwitchRoles: ["Multimedia", "Communications"]));

        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        var loaded = service.LoadSettings();

        Assert.Equal(Settings.CurrentSchemaVersion, loaded.SchemaVersion);
        Assert.False(loaded.Startup.Enabled);
        Assert.Equal(AppTheme.System, loaded.App.Theme);
    }

    [Fact]
    public void LoadSettings_NormalizesInvalidOrEmptyRoleLists()
    {
        string settingsPath = Path.Combine(_workspace.PrimaryDir, "settings.json");
        File.WriteAllText(
            settingsPath,
            BuildSupportedSettingsJson(
                outputSwitchRoles: ["  multimedia ", "invalid", "CONSOLE", "Multimedia"],
                inputSwitchRoles: []));

        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        var loaded = service.LoadSettings();

        Assert.Equal(["Multimedia", "Console"], loaded.DeviceSwitching.Output.SwitchRoles);
        Assert.Equal(["Multimedia", "Communications", "Console"], loaded.DeviceSwitching.Input.SwitchRoles);
        Assert.False(loaded.Startup.Enabled);
    }

    [Fact]
    public void LoadSettings_RewritesToCanonicalSchema_RemovesUnknownAndAddsMissingFields()
    {
        string settingsPath = Path.Combine(_workspace.PrimaryDir, "settings.json");
        File.WriteAllText(
            settingsPath,
            BuildSupportedSettingsJson(
                extraRootProperties: """
                    "ObsoleteField": "remove-me"
                """));

        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);

        _ = service.LoadSettings();

        string persistedJson = File.ReadAllText(settingsPath);
        Assert.DoesNotContain("ObsoleteField", persistedJson);
        Assert.Contains("\"AutoScrollToMixerOnRestore\"", persistedJson);
        Assert.Contains("\"PlayAppSounds\": true", persistedJson);
    }

    [Fact]
    public void LoadSettings_DoesNotRewrite_WhenSettingsJsonIsAlreadyCanonical()
    {
        string settingsPath = Path.Combine(_workspace.PrimaryDir, "settings.json");
        var settings = new Settings
        {
            SchemaVersion = Settings.CurrentSchemaVersion,
            DeviceSwitching = new DeviceSwitchingSettings
            {
                Output = new DeviceSwitchingOutputSettings
                {
                    SwitchHotkey = "Ctrl+Alt+.",
                    ReverseSwitchHotkey = "Ctrl+Alt+Left",
                    SwitchRoles = ["Multimedia", "Communications", "Console"]
                },
                Input = new DeviceSwitchingInputSettings
                {
                    SwitchHotkey = "Ctrl+Alt+,",
                    ReverseSwitchHotkey = "Ctrl+Alt+Right",
                    SwitchRoles = ["Multimedia", "Communications", "Console"]
                }
            },
            App = new() { Theme = AppTheme.Dark },
            Startup = new() { Enabled = true }
        };

        string canonicalJson = JsonSerializer.Serialize(settings, SettingsJson.Options);
        File.WriteAllText(settingsPath, canonicalJson);

        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        _ = service.LoadSettings();

        string persistedJson = File.ReadAllText(settingsPath);
        Assert.Equal(canonicalJson, persistedJson);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LoadSettings_PreservesValidSettings_WhenCanonicalRewriteCannotBeSaved(bool hasOlderFallback)
    {
        string settingsPath = Path.Combine(_workspace.PrimaryDir, "settings.json");
        string originalJson = BuildSupportedSettingsJson(theme: "Light", runAtStartup: true);
        File.WriteAllText(settingsPath, originalJson);
        if (hasOlderFallback)
        {
            File.WriteAllText(
                Path.Combine(_workspace.FallbackDir, "settings.json"),
                BuildSupportedSettingsJson(theme: "Dark", runAtStartup: false));
        }

        File.WriteAllText(Path.Combine(_workspace.PrimaryDir, AppConstants.Files.BackupFolderName), "blocked");
        File.WriteAllText(Path.Combine(_workspace.FallbackDir, AppConstants.Files.BackupFolderName), "blocked");
        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);

        Settings loaded = service.LoadSettings();

        Assert.Equal(AppTheme.Light, loaded.App.Theme);
        Assert.True(loaded.Startup.Enabled);
        Assert.Equal(originalJson, File.ReadAllText(settingsPath));
        Assert.Equal(settingsPath, service.GetSettingsPath());
    }

    [Fact]
    public void LoadSettings_DoesNotRewrite_WhenSourceSchemaIsNewer_PreservesUnknownFields()
    {
        string settingsPath = Path.Combine(_workspace.PrimaryDir, "settings.json");
        string originalJson = """
        {
          "SchemaVersion": "1.2.0",
          "DeviceSwitching": {
            "PreserveAudioLevels": true,
            "Output": {
              "CycleDevices": [],
              "SwitchHotkey": "",
              "SwitchRoles": [
                "Multimedia",
                "Communications",
                "Console"
              ]
            },
            "Input": {
              "CycleDevices": [],
              "SwitchHotkey": "",
              "SwitchRoles": [
                "Multimedia",
                "Communications",
                "Console"
              ]
            }
          },
          "Hotkeys": {
            "App": {
              "ToggleAppVisibility": "Ctrl+Alt+H"
            },
            "Media": {
              "PlayPause": "Ctrl+Alt+P",
              "NextTrack": "Ctrl+Alt+.",
              "PreviousTrack": "Ctrl+Alt+,"
            },
            "Mute": {
              "Input": "",
              "Output": "",
              "Deafen": ""
            }
          },
          "FutureField": "keep-me",
          "App": {
            "Theme": "System"
          },
          "Diagnostics": {
            "LogLevel": "Info"
          },
          "Startup": {
            "Enabled": false
          }
        }
        """;

        File.WriteAllText(settingsPath, originalJson);

        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);

        Settings loaded = service.LoadSettings();

        Assert.Equal("1.2.0", loaded.SchemaVersion);
        Assert.Equal("Recovery_SettingsNewerSchema", service.LastLoadWarningResource?.Key);

        string persistedJson = File.ReadAllText(settingsPath);
        Assert.Contains("\"FutureField\": \"keep-me\"", persistedJson);
        Assert.Equal(originalJson.Replace("\r\n", "\n"), persistedJson.Replace("\r\n", "\n"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NewerSchema_DoesNotExposePartiallyUnderstoodRoutines(bool readOnly)
    {
        string path = Path.Combine(_workspace.PrimaryDir, "settings.json");
        const string json = """
        {
          "SchemaVersion": "1.2.0",
          "App": { "Theme": "Light" },
          "Routines": {
            "Items": [
              { "Name": "Guarded", "Enabled": true, "OutputVolumePercent": 60, "FutureGuard": true },
              { "Name": "Manual", "Enabled": false, "OutputVolumePercent": 30 },
              { "Name": "Different format", "OutputVolumePercent": { "Percent": 50 } }
            ]
          }
        }
        """;
        File.WriteAllText(path, json);
        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);

        Settings loaded = readOnly ? service.LoadSettingsReadOnly() : service.LoadSettings();

        Assert.Equal("1.2.0", loaded.SchemaVersion);
        Assert.Equal(AppTheme.Light, loaded.App.Theme);
        Assert.Empty(loaded.Routines.Items);
        Assert.Equal("Recovery_SettingsNewerSchema", service.LastLoadWarningResource?.Key);
        Assert.Equal(json, File.ReadAllText(path));
    }

    [Fact]
    public void LoadSettings_WhenSourceSchemaIsNewer_EnsuresRequiredStructureWithoutRewriting()
    {
        string settingsPath = Path.Combine(_workspace.PrimaryDir, "settings.json");
        string originalJson = """
        {
          "SchemaVersion": "1.2.0",
          "DeviceSwitching": null,
          "Hotkeys": null,
          "Routines": null,
          "FutureField": "keep-me",
          "App": {
            "Theme": "System"
          }
        }
        """;

        File.WriteAllText(settingsPath, originalJson);

        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);

        Settings loaded = service.LoadSettings();

        Assert.Equal("1.2.0", loaded.SchemaVersion);
        Assert.NotNull(loaded.DeviceSwitching);
        Assert.NotNull(loaded.DeviceSwitching.Output);
        Assert.NotNull(loaded.DeviceSwitching.Input);
        Assert.NotNull(loaded.Hotkeys);
        Assert.NotNull(loaded.Routines);

        string persistedJson = File.ReadAllText(settingsPath);
        Assert.Equal(originalJson.Replace("\r\n", "\n"), persistedJson.Replace("\r\n", "\n"));
    }

    [Fact]
    public void LoadSettings_WithNewerIncompatibleFields_PreservesPrimaryAndRefusesSave()
    {
        string primary = Path.Combine(_workspace.PrimaryDir, "settings.json");
        string fallback = Path.Combine(_workspace.FallbackDir, "settings.json");
        const string newerJson = """{"schemaVersion":"2.0.0","App":{"Theme":{"Choice":"Dark"}}}""";
        const string fallbackJson = """{"SchemaVersion":"1.0.0","App":{"Theme":"Light"}}""";
        File.WriteAllText(primary, newerJson);
        File.WriteAllText(fallback, fallbackJson);
        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);

        Settings loaded = service.LoadSettings();

        Assert.Equal("2.0.0", loaded.SchemaVersion);
        Assert.Equal(primary, service.GetSettingsPath());
        Assert.Contains("requires a newer version", service.LastLoadUserWarning);
        Assert.Throws<InvalidDataException>(() => service.SaveSettings(loaded));
        Assert.Throws<InvalidDataException>(() => service.SaveSettings(new Settings()));
        Assert.Equal(newerJson, File.ReadAllText(primary));
        Assert.Equal(fallbackJson, File.ReadAllText(fallback));
        Assert.Empty(Directory.GetFiles(_workspace.FallbackDir, "*.location"));
        Assert.Throws<InvalidDataException>(() => service.LoadSettingsReadOnly(allowRecovery: false));
    }

    [Fact]
    public void SaveSettings_FromRecoveredFallback_RefusesToSupersedeNewerPrimary()
    {
        string primary = Path.Combine(_workspace.PrimaryDir, "settings.json");
        string fallback = Path.Combine(_workspace.FallbackDir, "settings.json");
        const string fallbackJson = """{"SchemaVersion":"1.0.0","App":{"Theme":"Light"}}""";
        File.WriteAllText(primary, "{");
        File.WriteAllText(fallback, fallbackJson);
        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        Settings loaded = service.LoadSettings();
        Assert.Equal(fallback, service.GetSettingsPath());

        const string newerJson = """{"SchemaVersion":"2.0.0","App":{"Theme":{"Choice":"Dark"}}}""";
        File.WriteAllText(primary, newerJson);
        loaded.App.Theme = AppTheme.Dark;

        Assert.Throws<InvalidDataException>(() => service.SaveSettings(loaded));
        Assert.Equal(newerJson, File.ReadAllText(primary));
        Assert.Equal(fallbackJson, File.ReadAllText(fallback));
        Assert.Empty(Directory.GetFiles(_workspace.FallbackDir, "*.location"));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void SaveSettings_RefusesNewerFileWrittenSinceLoad_WithoutUsingAnotherLocation(bool fallback, bool incompatibleValue)
    {
        string directory = fallback ? _workspace.FallbackDir : _workspace.PrimaryDir;
        string settingsPath = Path.Combine(directory, "settings.json");
        File.WriteAllText(settingsPath, SettingsTransferService.SerializeSettings(new Settings()));
        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        Settings loaded = service.LoadSettings();
        string newerJson = incompatibleValue
            ? """
            {"schemaVersion":"99.0.0","App":{"Theme":{"Future":"value"}}}
            """
            // Exercise a replacement larger than the saved profile, with the version at the end.
            : $$$"""{"DeviceSwitching":{"FutureMode":"{{{new string('x', 65536)}}}"},"SchemaVersion":"99.0.0"}""";
        File.WriteAllText(settingsPath, newerJson);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => service.SaveSettings(loaded));

        Assert.Contains("newer", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(newerJson, File.ReadAllText(settingsPath));
        Assert.Equal(settingsPath, service.GetSettingsPath());
        string otherDirectory = fallback ? _workspace.PrimaryDir : _workspace.FallbackDir;
        Assert.False(File.Exists(Path.Combine(otherDirectory, "settings.json")));
        Assert.False(Directory.Exists(Path.Combine(directory, "backups")));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(null, true)]
    [InlineData("{", false)]
    [InlineData("{", true)]
    [InlineData("""{"Routines":{"Items":42}}""", false)]
    [InlineData("""{"Routines":{"Items":42}}""", true)]
    public void SaveSettings_DoesNotMaskNewerRecoveryProfile(string? primaryJson, bool useBackup)
    {
        string primary = Path.Combine(_workspace.PrimaryDir, "settings.json");
        string fallback = Path.Combine(_workspace.FallbackDir, "settings.json");
        string source = useBackup ? SettingsService.EnumerateBackupCandidates(primary).First() : fallback;
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        const string newer = """{"SchemaVersion":"2.0.0","Routines":{"Items":[{"Name":"Future","Enabled":true}]}}""";
        if (primaryJson != null) File.WriteAllText(primary, primaryJson);
        File.WriteAllText(source, newer);

        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        Settings loaded = service.LoadSettings();
        Assert.Equal("2.0.0", loaded.SchemaVersion);
        Assert.Empty(loaded.Routines.Items);
        Assert.Equal("Recovery_SettingsNewerSchema", service.LastLoadWarningResource?.Key);

        // A different writer may save a fresh model without having loaded the recovery copy.
        var writer = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        Assert.Throws<InvalidDataException>(() => writer.SaveSettings(new Settings()));
        Assert.Null(writer.LastLoadWarningResource);
        Assert.Equal(newer, File.ReadAllText(source));
        if (primaryJson != null) Assert.Equal(primaryJson, File.ReadAllText(primary));
        else Assert.False(File.Exists(primary));
        Assert.Equal("2.0.0", service.LoadSettingsReadOnly().SchemaVersion);
    }

    [Fact]
    public void SaveSettings_RechecksExternalChangesWithTheSameLengthAndTimestamp()
    {
        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        var settings = new Settings();
        service.SaveSettings(settings);
        string path = service.GetSettingsPath();
        DateTime stamp = File.GetLastWriteTimeUtc(path);
        string newer = File.ReadAllText(path).Replace(Settings.CurrentSchemaVersion, "9.9.9", StringComparison.Ordinal);
        File.WriteAllText(path, newer);
        File.SetLastWriteTimeUtc(path, stamp);

        settings.App.Theme = AppTheme.Light;
        Assert.Throws<InvalidDataException>(() => service.SaveSettings(settings));
        Assert.Equal(newer, File.ReadAllText(path));
    }

    [Fact]
    public void SaveSettings_UsesTheFirstReadableRecoveryCopyOnly()
    {
        string primary = Path.Combine(_workspace.PrimaryDir, "settings.json");
        string[] candidates = [.. SettingsService.EnumerateBackupCandidates(primary).Take(2)];
        Directory.CreateDirectory(Path.GetDirectoryName(candidates[0])!);
        File.WriteAllText(candidates[0], SettingsTransferService.SerializeSettings(new Settings()));
        File.WriteAllText(candidates[1], """{"SchemaVersion":"2.0.0"}""");

        var writer = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        writer.SaveSettings(new Settings { App = new() { Theme = AppTheme.Dark } });

        Assert.Equal(AppTheme.Dark, writer.LoadSettingsReadOnly(allowRecovery: false).App.Theme);
        Assert.Equal("""{"SchemaVersion":"2.0.0"}""", File.ReadAllText(candidates[1]));
    }

    [Fact]
    public void SaveSettings_RefusesNewerModelBeforeNormalizationOrCreatingFiles()
    {
        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        var settings = new Settings { SchemaVersion = "99.0.0", DeviceSwitching = null! };

        Assert.Throws<InvalidDataException>(() => service.SaveSettings(settings));

        Assert.Null(settings.DeviceSwitching);
        Assert.Empty(Directory.GetFiles(_workspace.PrimaryDir, "*", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(_workspace.FallbackDir, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void LoadSettings_IgnoresUnsupportedFlatLegacyKeys_AndRewritesToNestedSchema()
    {
        string settingsPath = Path.Combine(_workspace.PrimaryDir, "settings.json");
        File.WriteAllText(settingsPath, """
        {
          "SchemaVersion": "1.0.0",
          "OutputSwitchHotkey": "Ctrl+Alt+LEGACY",
          "App": {
            "Theme": "Dark"
          },
          "Startup": {
            "Enabled": true
          }
        }
        """);

        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);

        Settings loaded = service.LoadSettings();

        Assert.Equal(AppTheme.Dark, loaded.App.Theme);
        Assert.True(loaded.Startup.Enabled);
        Assert.Equal(string.Empty, loaded.DeviceSwitching.Output.SwitchHotkey);

        string persistedJson = File.ReadAllText(settingsPath);
        Assert.DoesNotContain("\"OutputSwitchHotkey\"", persistedJson);
        Assert.Contains("\"DeviceSwitching\"", persistedJson);
    }

    [Fact]
    public void DeleteSettingsFiles_RemovesBothPrimaryAndFallbackFiles()
    {
        string primaryPath = Path.Combine(_workspace.PrimaryDir, "settings.json");
        string fallbackPath = Path.Combine(_workspace.FallbackDir, "settings.json");
        File.WriteAllText(primaryPath, "{}");
        File.WriteAllText(fallbackPath, "{}");

        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        service.DeleteSettingsFiles();

        Assert.False(File.Exists(primaryPath));
        Assert.False(File.Exists(fallbackPath));
    }

    [Fact]
    public void DeleteSettingsFiles_DoesNotDeleteUnrelatedLogBackupsInSharedBackupDirectory()
    {
        string primaryPath = Path.Combine(_workspace.PrimaryDir, "settings.json");
        string backupDirectory = Path.Combine(_workspace.PrimaryDir, AppConstants.Files.BackupFolderName);
        string settingsBackupPath = Path.Combine(backupDirectory, "settings.json.bak");
        string logBackupPath = Path.Combine(backupDirectory, AppConstants.Files.LogFileName + ".bak");

        Directory.CreateDirectory(backupDirectory);
        File.WriteAllText(primaryPath, "{}");
        File.WriteAllText(settingsBackupPath, "{}");
        File.WriteAllText(logBackupPath, "log-backup");

        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);

        service.DeleteSettingsFiles();

        Assert.False(File.Exists(primaryPath));
        Assert.False(File.Exists(settingsBackupPath));
        Assert.True(File.Exists(logBackupPath));
    }

    [Fact]
    public void LoadSettings_RecoversFromBackup_WhenPrimaryJsonIsCorrupted()
    {
        string primaryPath = Path.Combine(_workspace.PrimaryDir, "settings.json");
        string backupDirectory = Path.Combine(_workspace.PrimaryDir, AppConstants.Files.BackupFolderName);
        Directory.CreateDirectory(backupDirectory);
        string backupPath = Path.Combine(backupDirectory, "settings.json.bak");

        File.WriteAllText(primaryPath, "{ not-valid-json");
        File.WriteAllText(backupPath, """
                {
                  "SchemaVersion": "1.0.0",
                  "DeviceSwitching": {
                    "PreserveAudioLevels": true,
                    "Output": {
                      "SwitchHotkey": "Ctrl+Alt+.",
                      "CycleDevices": [
                        {
                          "Id": "out-a",
                          "Name": "Speakers"
                        }
                      ],
                      "SwitchRoles": [
                        "Multimedia",
                        "Console"
                      ]
                    },
                    "Input": {
                      "SwitchHotkey": "Ctrl+Alt+,",
                      "CycleDevices": [
                        {
                          "Id": "in-a",
                          "Name": "Mic"
                        }
                      ],
                      "SwitchRoles": [
                        "Communications",
                        "Console"
                      ]
                    }
                  },
                  "Hotkeys": {
                    "App": {
                      "ToggleAppVisibility": "Ctrl+Alt+H"
                    },
                    "Media": {
                      "PlayPause": "Ctrl+Alt+P",
                      "NextTrack": "Ctrl+Alt+.",
                      "PreviousTrack": "Ctrl+Alt+,"
                    },
                    "Mute": {
                      "Input": "",
                      "Output": "",
                      "Deafen": ""
                    },
                    "Listen": {
                      "ListenToInput": ""
                    }
                  },
                  "Routines": {
                    "Items": []
                  },
                  "App": {
                    "Theme": "Dark"
                  },
                  "Startup": {
                    "Enabled": true
                  },
                  "Diagnostics": {
                    "LogLevel": "Info"
                  }
                }
                """);

        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);

        var loaded = service.LoadSettings();

        Assert.Equal(AppTheme.Dark, loaded.App.Theme);
        Assert.True(loaded.Startup.Enabled);
        Assert.Equal("out-a", Assert.Single(loaded.DeviceSwitching.Output.CycleDevices).Id);
        Assert.Equal("in-a", Assert.Single(loaded.DeviceSwitching.Input.CycleDevices).Id);
    }

    [Fact]
    public void LoadSettings_IgnoresBackupWithUnsupportedOlderSchema_AndLoadsDefaults()
    {
        string primaryPath = Path.Combine(_workspace.PrimaryDir, "settings.json");
        string backupDirectory = Path.Combine(_workspace.PrimaryDir, AppConstants.Files.BackupFolderName);
        string backupPath = Path.Combine(backupDirectory, "settings.json.bak");

        Directory.CreateDirectory(backupDirectory);
        File.WriteAllText(primaryPath, "{ not-valid-json");
        File.WriteAllText(backupPath, """
        {
          "SchemaVersion": "0.9.0",
          "App": {
            "Theme": "Light"
          },
          "Startup": {
            "Enabled": true
          }
        }
        """);

        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);

        Settings loaded = service.LoadSettings();

        Assert.Equal(Settings.CurrentSchemaVersion, loaded.SchemaVersion);
        Assert.Equal(AppTheme.System, loaded.App.Theme);
        Assert.False(loaded.Startup.Enabled);
    }

    [Fact]
    public void LoadSettings_UsesFallbackSettingsFile_WhenPrimaryJsonIsCorrupted()
    {
        string primaryPath = Path.Combine(_workspace.PrimaryDir, "settings.json");
        string fallbackPath = Path.Combine(_workspace.FallbackDir, "settings.json");

        File.WriteAllText(primaryPath, "{ not-valid-json");
        File.WriteAllText(
            fallbackPath,
            BuildSupportedSettingsJson(
                theme: "Dark",
                runAtStartup: true,
                outputSwitchHotkey: "Ctrl+Alt+FALLBACK"));

        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);

        Settings loaded = service.LoadSettings();

        Assert.Equal(AppTheme.Dark, loaded.App.Theme);
        Assert.True(loaded.Startup.Enabled);
        Assert.Equal("Ctrl+Alt+FALLBACK", loaded.DeviceSwitching.Output.SwitchHotkey);
        Assert.Equal(fallbackPath, service.GetSettingsPath());
    }

    [Fact]
    public void LoadSettings_IgnoresFallbackWithUnsupportedOlderSchema_AndLoadsDefaults()
    {
        string primaryPath = Path.Combine(_workspace.PrimaryDir, "settings.json");
        string fallbackPath = Path.Combine(_workspace.FallbackDir, "settings.json");

        File.WriteAllText(primaryPath, "{ not-valid-json");
        File.WriteAllText(fallbackPath, """
        {
          "SchemaVersion": "0.9.0",
          "App": {
            "Theme": "Dark"
          },
          "Startup": {
            "Enabled": true
          }
        }
        """);

        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);

        Settings loaded = service.LoadSettings();

        Assert.Equal(Settings.CurrentSchemaVersion, loaded.SchemaVersion);
        Assert.Equal(AppTheme.System, loaded.App.Theme);
        Assert.False(loaded.Startup.Enabled);
        Assert.Equal(primaryPath, service.GetSettingsPath());
    }

    [Fact]
    public async Task SaveSettings_ConcurrentWriters_PersistValidJsonWithoutCorruption()
    {
        var firstWriter = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        var secondWriter = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);

        var firstSettings = new Settings
        {
            DeviceSwitching = new DeviceSwitchingSettings
            {
                Output = new DeviceSwitchingOutputSettings
                {
                    SwitchHotkey = "Ctrl+Alt+O"
                }
            },
            App = new() { Theme = AppTheme.Dark }
        };

        var secondSettings = new Settings
        {
            DeviceSwitching = new DeviceSwitchingSettings
            {
                Output = new DeviceSwitchingOutputSettings
                {
                    SwitchHotkey = "Ctrl+Alt+P"
                }
            },
            App = new() { Theme = AppTheme.Light }
        };

        Task t1 = Task.Run(() => firstWriter.SaveSettings(firstSettings), TestContext.Current.CancellationToken);
        Task t2 = Task.Run(() => secondWriter.SaveSettings(secondSettings), TestContext.Current.CancellationToken);

        await Task.WhenAll(t1, t2);

        string settingsPath = Path.Combine(_workspace.PrimaryDir, "settings.json");
        string json = File.ReadAllText(settingsPath);

        Settings? loaded = JsonSerializer.Deserialize<Settings>(json);
        Assert.NotNull(loaded);
        Assert.True(
            string.Equals(loaded.DeviceSwitching.Output.SwitchHotkey, firstSettings.DeviceSwitching.Output.SwitchHotkey, StringComparison.Ordinal)
            || string.Equals(loaded.DeviceSwitching.Output.SwitchHotkey, secondSettings.DeviceSwitching.Output.SwitchHotkey, StringComparison.Ordinal));
    }

    [Fact]
    public async Task LoadSettings_ConcurrentWithSave_ReturnsValidSnapshot()
    {
        var writer = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        var reader = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);

        var initialSettings = new Settings
        {
            DeviceSwitching = new DeviceSwitchingSettings
            {
                Output = new DeviceSwitchingOutputSettings
                {
                    SwitchHotkey = "Ctrl+Alt+Initial"
                }
            },
            App = new() { Theme = AppTheme.System }
        };

        var updatedSettings = new Settings
        {
            DeviceSwitching = new DeviceSwitchingSettings
            {
                Output = new DeviceSwitchingOutputSettings
                {
                    SwitchHotkey = "Ctrl+Alt+Updated"
                }
            },
            App = new() { Theme = AppTheme.Dark }
        };

        writer.SaveSettings(initialSettings);

        Task saveTask = Task.Run(() => writer.SaveSettings(updatedSettings), TestContext.Current.CancellationToken);
        Task<Settings> loadTask = Task.Run(() => reader.LoadSettings());

        await Task.WhenAll(saveTask, loadTask);

        Settings loaded = await loadTask;

        Assert.True(
            string.Equals(loaded.DeviceSwitching.Output.SwitchHotkey, initialSettings.DeviceSwitching.Output.SwitchHotkey, StringComparison.Ordinal)
            || string.Equals(loaded.DeviceSwitching.Output.SwitchHotkey, updatedSettings.DeviceSwitching.Output.SwitchHotkey, StringComparison.Ordinal));
        Assert.True(loaded.App.Theme == AppTheme.System || loaded.App.Theme == AppTheme.Dark);
    }

    [Fact]
    public void ReadTextFileWithSettingsLock_ReturnsFileContents()
    {
        string importPath = Path.Combine(_workspace.Root, "import-settings.json");
        const string json = "{\"App\":{\"Theme\":\"Dark\"}}";
        File.WriteAllText(importPath, json);

        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);

        string result = service.ReadTextFileWithSettingsLock(importPath);

        Assert.Equal(json, result);
    }

    [Fact]
    public void LoadSettings_RecoversFromNewestBackupCandidate_WhenPrimaryIsCorrupted()
    {
        string primaryPath = Path.Combine(_workspace.PrimaryDir, "settings.json");
        string backupDirectory = Path.Combine(_workspace.PrimaryDir, AppConstants.Files.BackupFolderName);
        Directory.CreateDirectory(backupDirectory);

        string newestBackupPath = Path.Combine(backupDirectory, "settings.json.bak");
        string olderBackupPath = Path.Combine(backupDirectory, "settings.json.bak.1");

        File.WriteAllText(primaryPath, "{ not-valid-json");

        File.WriteAllText(newestBackupPath, BuildSupportedSettingsJson(theme: "Dark", outputSwitchHotkey: "Ctrl+Alt+NEW"));
        File.WriteAllText(olderBackupPath, BuildSupportedSettingsJson(theme: "Light", runAtStartup: true, outputSwitchHotkey: "Ctrl+Alt+OLD"));

        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);

        Settings loaded = service.LoadSettings();

        Assert.Equal(AppTheme.Dark, loaded.App.Theme);
        Assert.False(loaded.Startup.Enabled);
        Assert.Equal("Ctrl+Alt+NEW", loaded.DeviceSwitching.Output.SwitchHotkey);
    }

    [Fact]
    public void LoadSettings_RecoversFromOlderBackup_WhenNewestBackupIsCorrupted()
    {
        using var loggerScope = new TestLoggerScope(nameof(SettingsServiceTests), "settings-backup-recovery.log", LogLevel.Warning);
        string primaryPath = Path.Combine(_workspace.PrimaryDir, "settings.json");
        string backupDirectory = Path.Combine(_workspace.PrimaryDir, AppConstants.Files.BackupFolderName);
        Directory.CreateDirectory(backupDirectory);

        string newestBackupPath = Path.Combine(backupDirectory, "settings.json.bak");
        string olderBackupPath = Path.Combine(backupDirectory, "settings.json.bak.1");

        File.WriteAllText(primaryPath, "{ not-valid-json");
        File.WriteAllText(newestBackupPath, "{ still-not-valid-json");
        File.WriteAllText(
            olderBackupPath,
            BuildSupportedSettingsJson(
                theme: "Light",
                runAtStartup: true,
                outputSwitchHotkey: "Ctrl+Alt+RECOVERED"));

        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir, loggerScope.Logger);

        Settings loaded = service.LoadSettings();

        Assert.Equal(AppTheme.Light, loaded.App.Theme);
        Assert.True(loaded.Startup.Enabled);
        Assert.Equal("Ctrl+Alt+RECOVERED", loaded.DeviceSwitching.Output.SwitchHotkey);

        string logText = loggerScope.DisposeAndReadLogText();
        Assert.Contains("settings-backup-candidate-failed", logText, StringComparison.Ordinal);
        Assert.Contains("source=primary:settings.json.bak", logText, StringComparison.Ordinal);
        Assert.Contains("Recovered settings from backup", logText, StringComparison.Ordinal);
        Assert.Contains("source=primary:settings.json.bak.1", logText, StringComparison.Ordinal);
    }

    [Fact]
    public void LoadSettings_RecoversFromBackup_WhenSettingsFileIsMissing()
    {
        string primaryPath = Path.Combine(_workspace.PrimaryDir, "settings.json");
        string backupDirectory = Path.Combine(_workspace.PrimaryDir, AppConstants.Files.BackupFolderName);
        Directory.CreateDirectory(backupDirectory);
        string backupPath = Path.Combine(backupDirectory, "settings.json.bak");

        File.WriteAllText(
            backupPath,
            BuildSupportedSettingsJson(
                theme: "Dark",
                runAtStartup: true,
                outputSwitchHotkey: "Ctrl+Alt+RESTORED"));

        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);

        Settings loaded = service.LoadSettings();

        Assert.True(File.Exists(primaryPath));
        Assert.Equal(AppTheme.Dark, loaded.App.Theme);
        Assert.True(loaded.Startup.Enabled);
        Assert.Equal("Ctrl+Alt+RESTORED", loaded.DeviceSwitching.Output.SwitchHotkey);

        string persistedJson = File.ReadAllText(primaryPath);
        Settings persisted = JsonSerializer.Deserialize<Settings>(persistedJson, SettingsJson.Options)!;
        Assert.Equal("Ctrl+Alt+RESTORED", persisted.DeviceSwitching.Output.SwitchHotkey);
    }

    [Fact]
    public void LoadSettings_CreatesSettingsFile_WhenMissingAndNoBackupExists()
    {
        string primaryPath = Path.Combine(_workspace.PrimaryDir, "settings.json");
        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);

        Settings loaded = service.LoadSettings();

        Assert.True(File.Exists(primaryPath));
        Assert.Equal(Settings.CurrentSchemaVersion, loaded.SchemaVersion);

        string persistedJson = File.ReadAllText(primaryPath);
        Assert.Contains($"\"SchemaVersion\": \"{Settings.CurrentSchemaVersion}\"", persistedJson);
    }

    [Fact]
    public void SettingsFileExists_ReturnsTrue_WhenPrimaryBackupsExistWithoutActiveSettingsFile()
    {
        string backupDirectory = Path.Combine(_workspace.PrimaryDir, AppConstants.Files.BackupFolderName);
        Directory.CreateDirectory(backupDirectory);
        string backupPath = Path.Combine(backupDirectory, "settings.json.bak");
        File.WriteAllText(backupPath, "{}");

        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);

        bool exists = service.SettingsFileExists();

        Assert.True(exists);
    }

    [Fact]
    public void SaveSettings_RetainsConfiguredNumberOfBackups()
    {
        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);

        int writes = AppConstants.Files.SettingsBackupRetentionCount + 3;
        for (int index = 0; index < writes; index++)
        {
            service.SaveSettings(new Settings
            {
                DeviceSwitching = new DeviceSwitchingSettings
                {
                    Output = new DeviceSwitchingOutputSettings
                    {
                        SwitchHotkey = $"Ctrl+Alt+{index}"
                    }
                }
            });
        }

        string backupDirectory = Path.Combine(_workspace.PrimaryDir, AppConstants.Files.BackupFolderName);
        string[] backupFiles = [.. Directory.GetFiles(backupDirectory, "settings.json.bak*")];

        Assert.True(backupFiles.Length <= AppConstants.Files.SettingsBackupRetentionCount);
        Assert.Contains(backupFiles, path => string.Equals(path, Path.Combine(backupDirectory, "settings.json.bak"), StringComparison.Ordinal));
    }

    [Fact]
    public void LoadSettings_RejectsOversizedSettingsFile_WithoutUnboundedRead()
    {
        string primaryPath = Path.Combine(_workspace.PrimaryDir, "settings.json");
        using (var stream = new FileStream(primaryPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.SetLength(AppConstants.Limits.MaxSettingsImportFileBytes + 1024);
        }

        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        Assert.Throws<InvalidDataException>(() => service.LoadSettingsReadOnly(allowRecovery: false));
    }

    [Fact]
    public void SaveSettings_PreservesOversizedProfileWhenLargeTokenPrecedesNewerSchema()
    {
        string path = Path.Combine(_workspace.PrimaryDir, "settings.json");
        using (var writer = File.CreateText(path))
        {
            writer.Write("{\"Padding\":\"");
            string block = new('x', 8192);
            for (int i = 0; i < AppConstants.Limits.MaxSettingsImportFileBytes; i += block.Length)
                writer.Write(block);
            writer.Write("\",\"SchemaVersion\":\"2.0.0\"}");
        }
        long originalLength = new FileInfo(path).Length;
        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);

        Assert.Throws<InvalidDataException>(() => service.SaveSettings(new Settings()));

        Assert.Equal(originalLength, new FileInfo(path).Length);
        Assert.False(File.Exists(Path.Combine(_workspace.FallbackDir, "settings.json")));
        Assert.False(Directory.Exists(Path.Combine(_workspace.PrimaryDir, "backups")));
    }

    [Theory]
    [InlineData(65001)]
    [InlineData(1200)]
    [InlineData(1201)]
    [InlineData(12000)]
    [InlineData(12001)]
    public void BomProfile_UnchangedSavePreservesEncoding_ChangedSaveBacksUpOriginalBytes(int codePage)
    {
        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        string path = service.GetSettingsPath();
        var settings = new Settings();
        settings.App.Language = "uk";
        string json = SettingsTransferService.SerializeSettings(settings);
        File.WriteAllText(path, json, Encoding.GetEncoding(codePage));
        byte[] original = File.ReadAllBytes(path);
        Assert.NotEmpty(Encoding.GetEncoding(codePage).GetPreamble());

        Settings loaded = service.LoadSettings();
        Assert.Equal("uk", loaded.App.Language);
        service.SaveSettings(loaded);
        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.DoesNotContain(SettingsService.EnumerateBackupCandidates(path), File.Exists);

        loaded.App.Theme = AppTheme.Light;
        service.SaveSettings(loaded);
        Assert.Equal(Encoding.UTF8.GetBytes(SettingsTransferService.SerializeSettings(loaded)), File.ReadAllBytes(path));
        Assert.Equal(original, File.ReadAllBytes(SettingsService.EnumerateBackupCandidates(path).Single(File.Exists)));
    }

    [Theory]
    [InlineData(65001, "FF")]
    [InlineData(1200, "00D8")]
    [InlineData(1201, "D800")]
    [InlineData(12000, "00001100")]
    [InlineData(12001, "00110000")]
    public void MalformedTextInAnUnknownFieldCannotBeSilentlyOverwritten(int codePage, string invalid)
    {
        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        string path = service.GetSettingsPath();
        Encoding encoding = Encoding.GetEncoding(codePage);
        byte[] original =
        [
            .. encoding.GetPreamble(), .. encoding.GetBytes("{\"Future\":\""),
            .. Convert.FromHexString(invalid), .. encoding.GetBytes("\"}"),
        ];
        File.WriteAllBytes(path, original);

        service.LoadSettings();
        Assert.Equal("Recovery_SettingsFileUnreadableDefaults", service.LastLoadWarningResource?.Key);
        Assert.Throws<InvalidDataException>(() => service.SaveSettings(new Settings()));
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Fact]
    public void SaveSettings_WhenContentUnchanged_DoesNotCreateBackups()
    {
        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        var settings = new Settings
        {
            DeviceSwitching = new DeviceSwitchingSettings
            {
                Output = new DeviceSwitchingOutputSettings
                {
                    SwitchHotkey = "Ctrl+Alt+O"
                }
            },
            App = new() { Theme = AppTheme.Dark },
            Startup = new() { Enabled = true }
        };

        service.SaveSettings(settings);
        service.SaveSettings(new Settings
        {
            DeviceSwitching = new DeviceSwitchingSettings
            {
                Output = new DeviceSwitchingOutputSettings
                {
                    SwitchHotkey = "Ctrl+Alt+O"
                }
            },
            App = new() { Theme = AppTheme.Dark },
            Startup = new() { Enabled = true }
        });

        string backupDirectory = Path.Combine(_workspace.PrimaryDir, AppConstants.Files.BackupFolderName);
        if (!Directory.Exists(backupDirectory))
        {
            return;
        }

        string[] backupFiles = [.. Directory.GetFiles(backupDirectory, "settings.json.bak*")];
        Assert.Empty(backupFiles);
    }

    [Fact]
    public void SaveSettings_WhenWriteFails_ThrowsGenericIOExceptionMessage()
    {
        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
        service.OverrideWriteTargetsForTests(_workspace.PrimaryDir, _workspace.FallbackDir);

        IOException ex = Assert.Throws<IOException>(() => service.SaveSettings(new Settings()));

        Assert.Equal("Failed to save settings.", ex.Message);
        Assert.NotNull(ex.InnerException);
        Assert.DoesNotContain(_workspace.PrimaryDir, ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(_workspace.FallbackDir, ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SaveSettings_WhenPrimaryWriteFails_LogsReasonBeforeFallingBack()
    {
        using var loggerScope = new TestLoggerScope(nameof(SettingsServiceTests), "settings-save-fallback.log", LogLevel.Warning);
        string blockedPrimaryPath = Path.Combine(_workspace.PrimaryDir, "blocked-primary");
        Directory.CreateDirectory(blockedPrimaryPath);
        string fallbackSettingsPath = Path.Combine(_workspace.FallbackDir, AppConstants.Files.SettingsFileName);

        var service = new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir, loggerScope.Logger);
        service.OverrideWriteTargetsForTests(blockedPrimaryPath, fallbackSettingsPath);

        service.SaveSettings(new Settings
        {
            DeviceSwitching = new DeviceSwitchingSettings
            {
                Output = new DeviceSwitchingOutputSettings
                {
                    SwitchHotkey = "Ctrl+Alt+F"
                }
            },
            App = new() { Theme = AppTheme.Dark }
        });

        Assert.True(File.Exists(fallbackSettingsPath));
        Assert.Equal(fallbackSettingsPath, service.GetSettingsPath());

        string logText = loggerScope.DisposeAndReadLogText();
        Assert.Contains("settings-save-primary-io-fallback", logText, StringComparison.Ordinal);
        Assert.Contains("target=primary:blocked-primary", logText, StringComparison.Ordinal);
        Assert.Contains("error=IOException", logText, StringComparison.Ordinal);
        Assert.Contains("hash=", logText, StringComparison.Ordinal);

        Assert.DoesNotContain("message=", logText, StringComparison.Ordinal);
        Assert.DoesNotContain(blockedPrimaryPath, logText, StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        _workspace.Dispose();
    }

    private static string BuildSupportedSettingsJson(
        string schemaVersion = Settings.CurrentSchemaVersion,
        string theme = "System",
        bool runAtStartup = false,
        string outputSwitchHotkey = "",
        string inputSwitchHotkey = "",
        IReadOnlyList<string>? outputSwitchRoles = null,
        IReadOnlyList<string>? inputSwitchRoles = null,
        string extraRootProperties = "")
    {
        string outputRolesJson = FormatStringArray(outputSwitchRoles ?? ["Multimedia", "Communications", "Console"]);
        string inputRolesJson = FormatStringArray(inputSwitchRoles ?? ["Multimedia", "Communications", "Console"]);
        string extraSection = string.IsNullOrWhiteSpace(extraRootProperties)
            ? string.Empty
            : $",\n{extraRootProperties}";

        return $$"""
        {
            "SchemaVersion": "{{schemaVersion}}",
            "App": { "Theme": "{{theme}}" },
            "Startup": { "Enabled": {{runAtStartup.ToString().ToLowerInvariant()}} },
            "DeviceSwitching": {
                "PreserveAudioLevels": true,
                "Output": {
                    "CycleDevices": [],
                    "SwitchHotkey": "{{outputSwitchHotkey}}",
                    "SwitchRoles": {{outputRolesJson}}
                },
                "Input": {
                    "CycleDevices": [],
                    "SwitchHotkey": "{{inputSwitchHotkey}}",
                    "SwitchRoles": {{inputRolesJson}}
                }
            },
            "Hotkeys": {
                "App": { "ToggleAppVisibility": "Ctrl+Alt+H" },
                "Media": { "PlayPause": "Ctrl+Alt+P", "NextTrack": "Ctrl+Alt+.", "PreviousTrack": "Ctrl+Alt+," },
                "Mute": { "Input": "", "Output": "", "Deafen": "" }
            },
            "Diagnostics": { "LogLevel": "Info" }{{extraSection}}
        }
        """;
    }

    private static string FormatStringArray(IReadOnlyList<string> values)
    {
        return $"[{string.Join(", ", values.Select(value => $"\"{value}\""))}]";
    }

}

