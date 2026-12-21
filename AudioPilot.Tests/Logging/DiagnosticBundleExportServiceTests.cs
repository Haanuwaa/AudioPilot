using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AudioPilot.Cli;
using AudioPilot.Constants;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Diagnostics;
using AudioPilot.Tests.Helpers;
using AudioPilot.Updater;

namespace AudioPilot.Tests.Logging;

[Collection("LogPrivacy")]
public sealed class DiagnosticBundleExportServiceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BundleUsesTheRequestedPrivacyModeForConfigurationWarnings(bool includeSensitive)
    {
        using var directory = new TestScopedDirectory(nameof(DiagnosticBundleExportServiceTests));
        using var logger = Logger.CreateInMemoryForTests();
        var settings = new Settings();
        settings.DeviceSwitching.Output.CycleDevices.Add(new() { Id = "fixture", Name = "Desk. Reconnect PrivateName" });
        var diagnostics = SettingsValidationService.EvaluateDiagnostics(settings, [], [], includeDeviceAvailability: true);
        string path = Path.Combine(directory.Root, "bundle.zip");
        var (success, output, _) = await CliDiagnosticsOperation.ExportDiagnosticBundleAsync(
            path, Path.Combine(directory.Root, "settings.json"), null, false, CliDiagnosticsExportDetailLevel.Summary,
            includeSensitive, true, _ => "{}", _ => "[]",
            redact => CliDiagnosticsOperation.FormatConfigValidation(settings, diagnostics.Warnings, true, redact).Output,
            (_, _) => Task.FromResult<(string, DiagnosticBundleCollectionIssue?)>(("{}", null)),
            logger, "Fixture", "Export", false, TestContext.Current.CancellationToken);
        Assert.True(success, output);
        using var zip = ZipFile.OpenRead(path);
        using var reader = new StreamReader(zip.GetEntry("diagnostics/config-validation.json")!.Open());
        string warnings = await reader.ReadToEndAsync(TestContext.Current.CancellationToken);
        Assert.Contains("output-cycle-disconnected-devices", warnings);
        Assert.Contains("Reconnect that output device to switch to it", warnings);
        if (includeSensitive) Assert.Contains("PrivateName", warnings);
        else Assert.DoesNotContain("PrivateName", warnings);
    }

    [Fact]
    public void MemoryOnlyLoggingExportsDiagnosticsWithoutSearchingForUnrelatedLogFiles()
    {
        using var directory = new TestScopedDirectory(nameof(MemoryOnlyLoggingExportsDiagnosticsWithoutSearchingForUnrelatedLogFiles));
        Assert.False(LogArchiveExportService.GetInventory(null).LogFileExists);
        var result = DiagnosticBundleExportService.ExportBundle(null, Path.Combine(directory.Root, "bundle.zip"), CreatePayloads(), false);
        Assert.Contains(result.Entries, entry => entry.SourceKind == "logs" && entry.Status == "missing");
        using var archive = ZipFile.OpenRead(result.ExportPath);
        Assert.NotNull(archive.GetEntry("diagnostics/status.json"));
        Assert.DoesNotContain(archive.Entries, entry => entry.FullName.StartsWith("logs/", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedCollectionRemainsPartialEvenWhenFilesAreWritten_AndMissingLogsAreExpected(bool loggingDisabled)
    {
        using var directory = new TestScopedDirectory(nameof(DiagnosticBundleExportServiceTests));
        if (!loggingDisabled) File.WriteAllText(Path.Combine(directory.Root, AppConstants.Files.LogFileName), "fixture log");
        var issue = new DiagnosticBundleCollectionIssue("diagnostics/media-status.json", "diagnostics-bundle-media-status-unavailable", "IOException");
        var payloads = CreatePayloads() with { CollectionIssues = [issue] };
        var result = DiagnosticBundleExportService.ExportBundle(directory.Root, Path.Combine(directory.Root, "bundle.zip"), payloads, false);
        Assert.True(result.PartialExport);
        Assert.Equal(issue, Assert.Single(result.CollectionIssues!));
        Assert.False(DiagnosticBundleSaveResult.FromExport(result, loggingDisabled).ExpectedMissingLogs);
        using var archive = ZipFile.OpenRead(result.ExportPath);
        var manifest = JsonNode.Parse(ReadEntry(archive, "manifest.json"))!;
        Assert.True(manifest["PartialExport"]!.GetValue<bool>());
        Assert.Equal("IOException", Assert.Single(manifest["CollectionIssues"]!.AsArray())!["ErrorType"]!.GetValue<string>());
        Assert.Equal(archive.GetEntry("manifest.json")!.Length, result.Entries.Single(entry => entry.ArchiveEntry == "manifest.json").Bytes);
        Assert.Equal(archive.Entries.Sum(entry => entry.Length), result.ExportedBytes);
        string cli = CliOutputFormatter.FormatDiagnosticBundleExportResult(result, CliDiagnosticsExportDetailLevel.Manifest, jsonOutput: true);
        Assert.Equal(1, JsonNode.Parse(cli)!["data"]!["collectionIssueCount"]!.GetValue<int>());
        Assert.Equal(issue.DiagCode, Assert.Single(JsonNode.Parse(cli)!["data"]!["collectionIssues"]!.AsArray())!["diagCode"]!.GetValue<string>());
        Assert.Contains("could not be collected", CliOutputFormatter.FormatDiagnosticBundleExportResult(result, CliDiagnosticsExportDetailLevel.Summary, false), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExportBundle_DoesNotIncludeUnrelatedFilesMatchingTheBackupPrefix(bool includeSensitive)
    {
        using var directory = new TestScopedDirectory(nameof(ExportBundle_DoesNotIncludeUnrelatedFilesMatchingTheBackupPrefix));
        string backups = Path.Combine(directory.Root, AppConstants.Files.BackupFolderName);
        Directory.CreateDirectory(backups);
        foreach (string suffix in new[] { ".PrivateProject.txt", "2026", ".0", ".01", $".{AppConstants.Files.LogBackupRetentionCount}" })
            File.WriteAllText(Path.Combine(backups, AppConstants.Files.LogFileName + ".bak" + suffix), "Private Project Data");
        string path = Path.Combine(directory.Root, "bundle.zip");
        DiagnosticBundleExportService.ExportBundle(directory.Root, path, CreatePayloads(), includeSensitive);
        using var archive = ZipFile.OpenRead(path);
        Assert.DoesNotContain(archive.Entries, entry => entry.FullName.StartsWith("logs/backups/", StringComparison.Ordinal));
        Assert.DoesNotContain(".bak", ReadEntry(archive, "manifest.json"), StringComparison.Ordinal);
    }

    [Fact]
    public void ExportBundle_RedactedMode_WritesDeterministicEntriesAndSanitizesLogs()
    {
        using var directory = new TestScopedDirectory(nameof(ExportBundle_RedactedMode_WritesDeterministicEntriesAndSanitizesLogs));
        string logPath = Path.Combine(directory.Root, AppConstants.Files.LogFileName);
        string backupDirectory = Path.Combine(directory.Root, AppConstants.Files.BackupFolderName);
        Directory.CreateDirectory(backupDirectory);
        File.WriteAllText(logPath, @"Opened C:\Users\ExampleUser\My Music\track.mp3 and \\nas\Media Library\mix.flac for routine 'Office WiFi'.");
        File.WriteAllText(Path.Combine(backupDirectory, AppConstants.Files.LogFileName + ".bak.1"), "backup log");

        string zipPath = Path.Combine(directory.Root, "ExampleUser-private-project.zip");
        DiagnosticBundleExportResult result = DiagnosticBundleExportService.ExportBundle(directory.Root, zipPath, CreatePayloads(), includeSensitive: false);

        Assert.False(result.IncludeSensitive);
        Assert.False(result.PartialExport);
        Assert.Empty(result.CollectionIssues!);
        Assert.True(File.Exists(zipPath));

        using ZipArchive archive = ZipFile.OpenRead(zipPath);
        string[] names = [.. archive.Entries.Select(static entry => entry.FullName)];
        Assert.Equal(
            [
                "diagnostics/status.json",
                "diagnostics/history.json",
                "diagnostics/media-status.json",
                "diagnostics/config-validation.json",
                "README.txt",
                "logs/AudioPilot.log",
                "logs/backups/AudioPilot.log.bak.1",
                "manifest.json",
            ],
            names);

        string logContent = ReadEntry(archive, "logs/AudioPilot.log");
        JsonNode runtime = JsonNode.Parse(ReadEntry(archive, "diagnostics/status.json"))!["data"]!["runtimeHealth"]!;
        Assert.Equal("wmi-AccessDenied", runtime["processMonitorFallbackReason"]!.GetValue<string>());
        Assert.Equal(3, runtime["droppedLogMessages"]!.GetValue<int>());
        Assert.Contains("<path>", logContent, StringComparison.Ordinal);
        Assert.DoesNotContain(@"C:\Users\ExampleUser", logContent, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("My Music", logContent, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(@"\\nas\Media Library", logContent, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Office WiFi", logContent, StringComparison.Ordinal);

        JsonObject manifest = JsonNode.Parse(ReadEntry(archive, "manifest.json"))!.AsObject();
        Assert.Equal("AudioPilot", manifest["App"]?.GetValue<string>());
        Assert.Equal(AppBuildInformation.Current.InformationalVersion, manifest["AppVersion"]?.GetValue<string>());
        Assert.Equal(System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
            manifest["Environment"]?["ProcessArchitecture"]?.GetValue<string>());
        Assert.Equal(System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            manifest["Environment"]?["Framework"]?.GetValue<string>());
        Assert.Equal("redacted", manifest["RedactionMode"]?.GetValue<string>());
        Assert.Equal("<redacted>.zip", manifest["ExportFileName"]?.GetValue<string>());
        Assert.DoesNotContain(Path.GetFileName(zipPath), manifest.ToString(), StringComparison.Ordinal);
        Assert.False(manifest["PartialExport"]?.GetValue<bool>());
        Assert.Contains(manifest["Entries"]!.AsArray(), entry => entry!["ArchiveEntry"]?.GetValue<string>() == "manifest.json");
        foreach (JsonNode? entry in manifest["Entries"]!.AsArray())
        {
            Assert.Equal(archive.GetEntry(entry!["ArchiveEntry"]!.GetValue<string>()!)!.Length, entry["Bytes"]?.GetValue<long>());
        }
        Assert.Equal(archive.Entries.Sum(static entry => entry.Length), result.ExportedBytes);
    }

    [Fact]
    public void ExportBundle_IncludeSensitive_WritesRawLogs()
    {
        using var directory = new TestScopedDirectory(nameof(ExportBundle_IncludeSensitive_WritesRawLogs));
        File.WriteAllText(Path.Combine(directory.Root, AppConstants.Files.LogFileName), @"Opened C:\Users\ExampleUser\Music\track.mp3 for routine 'Office WiFi'.");

        string zipPath = Path.Combine(directory.Root, "bundle-sensitive.zip");
        DiagnosticBundleExportService.ExportBundle(directory.Root, zipPath, CreatePayloads(), includeSensitive: true);

        using ZipArchive archive = ZipFile.OpenRead(zipPath);
        string logContent = ReadEntry(archive, "logs/AudioPilot.log");
        Assert.Contains(@"C:\Users\ExampleUser\Music\track.mp3", logContent, StringComparison.Ordinal);
        Assert.Contains("Office WiFi", logContent, StringComparison.Ordinal);

        JsonObject manifest = JsonNode.Parse(ReadEntry(archive, "manifest.json"))!.AsObject();
        Assert.Equal("sensitive", manifest["RedactionMode"]?.GetValue<string>());
        Assert.Equal(Path.GetFileName(zipPath), manifest["ExportFileName"]?.GetValue<string>());
    }

    [Theory]
    [InlineData("utf8")]
    [InlineData("utf8-bom")]
    [InlineData("utf16")]
    [InlineData("incomplete-utf8")]
    [InlineData("empty")]
    public void ExportBundle_IncludeSensitive_PreservesDecodedTextAcrossChunksAndReportsExactBytes(string encoding)
    {
        using var directory = new TestScopedDirectory(nameof(ExportBundle_IncludeSensitive_PreservesDecodedTextAcrossChunksAndReportsExactBytes));
        string text = new string('a', 4095) + "😀" + new string('b', 8191) + "🎧 日本語\r\nRoutine 'Private name'.";
        byte[] source = encoding switch
        {
            "utf8-bom" => [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text)],
            "utf16" => [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(text)],
            "incomplete-utf8" => [.. Encoding.UTF8.GetBytes(text), 0xF0, 0x9F],
            "empty" => [],
            _ => Encoding.UTF8.GetBytes(text),
        };
        File.WriteAllBytes(Path.Combine(directory.Root, AppConstants.Files.LogFileName), source);
        using var sourceReader = new StreamReader(new MemoryStream(source), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        byte[] expected = Encoding.UTF8.GetBytes(sourceReader.ReadToEnd());

        var result = DiagnosticBundleExportService.ExportBundle(directory.Root,
            Path.Combine(directory.Root, "bundle.zip"), CreatePayloads(), includeSensitive: true);

        using ZipArchive archive = ZipFile.OpenRead(result.ExportPath);
        using Stream logStream = archive.GetEntry("logs/" + AppConstants.Files.LogFileName)!.Open();
        using var actual = new MemoryStream();
        logStream.CopyTo(actual);
        Assert.Equal(expected, actual.ToArray());
        Assert.Equal(expected.LongLength, Assert.Single(result.Entries, entry => entry.SourceKind == "current-log").Bytes);
        Assert.Equal(archive.Entries.Sum(entry => entry.Length), result.ExportedBytes);
    }

    [Fact]
    public void ExportBundle_RedactedMode_SanitizesQuotedValuesEvenWhenRuntimeLogRedactionIsDisabled()
    {
        LogPrivacy.ApplySettings(new Settings { Diagnostics = new() { RedactLogContent = false } });
        try
        {
            using var directory = new TestScopedDirectory(nameof(ExportBundle_RedactedMode_SanitizesQuotedValuesEvenWhenRuntimeLogRedactionIsDisabled));
            File.WriteAllText(Path.Combine(directory.Root, AppConstants.Files.LogFileName), "Routine 'Office WiFi' switched device 'Desk Speakers'.");

            string zipPath = Path.Combine(directory.Root, "bundle-redacted.zip");
            DiagnosticBundleExportService.ExportBundle(directory.Root, zipPath, CreatePayloads(), includeSensitive: false);

            using ZipArchive archive = ZipFile.OpenRead(zipPath);
            string logContent = ReadEntry(archive, "logs/AudioPilot.log");

            Assert.DoesNotContain("Office WiFi", logContent, StringComparison.Ordinal);
            Assert.DoesNotContain("Desk Speakers", logContent, StringComparison.Ordinal);
            Assert.Contains("'len=", logContent, StringComparison.Ordinal);
        }
        finally
        {
            LogPrivacy.ApplySettings(null);
        }
    }

    [Fact]
    public void ExportBundle_WhenLogsAreMissing_ReturnsPartialBundleInsteadOfFailing()
    {
        using var directory = new TestScopedDirectory(nameof(ExportBundle_WhenLogsAreMissing_ReturnsPartialBundleInsteadOfFailing));
        string zipPath = Path.Combine(directory.Root, "bundle.zip");

        DiagnosticBundleExportResult result = DiagnosticBundleExportService.ExportBundle(directory.Root, zipPath, CreatePayloads(), includeSensitive: false);

        Assert.True(result.PartialExport);
        Assert.Contains(result.Entries, entry => entry.Status == "missing" && entry.ArchiveEntry == "logs/");

        using ZipArchive archive = ZipFile.OpenRead(zipPath);
        JsonObject manifest = JsonNode.Parse(ReadEntry(archive, "manifest.json"))!.AsObject();
        Assert.True(manifest["PartialExport"]?.GetValue<bool>());
    }

    [Fact]
    public void ExportBundle_ReplacesAnExistingDestinationWithACompleteArchive()
    {
        using var directory = new TestScopedDirectory(nameof(ExportBundle_ReplacesAnExistingDestinationWithACompleteArchive));
        string zipPath = Path.Combine(directory.Root, "bundle.zip");
        File.WriteAllText(zipPath, "previous export");

        DiagnosticBundleExportService.ExportBundle(directory.Root, zipPath, CreatePayloads(), includeSensitive: false);

        using ZipArchive archive = ZipFile.OpenRead(zipPath);
        Assert.NotNull(archive.GetEntry("manifest.json"));
        Assert.Empty(Directory.EnumerateFiles(directory.Root, "bundle.zip.*.tmp"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExportBundle_WhenLogIsLocked_RecordsReadFailureAndKeepsDiagnostics(bool includeSensitive)
    {
        using var directory = new TestScopedDirectory(nameof(ExportBundle_WhenLogIsLocked_RecordsReadFailureAndKeepsDiagnostics));
        string logPath = Path.Combine(directory.Root, AppConstants.Files.LogFileName);
        File.WriteAllText(logPath, "private log content");
        using var lockedLog = new FileStream(logPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        string zipPath = Path.Combine(directory.Root, "bundle.zip");

        DiagnosticBundleExportResult result = DiagnosticBundleExportService.ExportBundle(directory.Root, zipPath, CreatePayloads(), includeSensitive);

        Assert.True(result.PartialExport);
        DiagnosticBundleExportEntryResult failure = Assert.Single(result.Entries, entry => entry.Status == "unavailable");
        Assert.Equal("logs/AudioPilot.log", failure.ArchiveEntry);
        Assert.Equal("IOException", failure.ErrorType);
        Assert.Equal("0x80070020", failure.HResult);
        using ZipArchive archive = ZipFile.OpenRead(zipPath);
        Assert.NotNull(archive.GetEntry("diagnostics/status.json"));
        Assert.Null(archive.GetEntry("logs/AudioPilot.log"));
        string manifestText = ReadEntry(archive, "manifest.json");
        JsonObject manifest = JsonNode.Parse(manifestText)!.AsObject();
        JsonNode failedEntry = Assert.Single(manifest["Entries"]!.AsArray(), entry => entry!["Status"]!.GetValue<string>() == "unavailable")!;
        Assert.Equal(failure.ErrorType, failedEntry["ErrorType"]!.GetValue<string>());
        Assert.Equal(failure.HResult, failedEntry["HResult"]!.GetValue<string>());
        Assert.DoesNotContain(directory.Root, manifestText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("private log content", manifestText, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AddLogEntries_WhenArchiveWriteFails_PropagatesFailure(bool includeSensitive)
    {
        using var directory = new TestScopedDirectory(nameof(AddLogEntries_WhenArchiveWriteFails_PropagatesFailure));
        File.WriteAllText(Path.Combine(directory.Root, AppConstants.Files.LogFileName), "log content");
        using var stream = new FailingWriteStream();
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
        var entries = new List<DiagnosticBundleExportEntryResult>();

        IOException exception = Assert.Throws<IOException>(() =>
            DiagnosticBundleExportService.AddLogEntries(archive, directory.Root, includeSensitive, entries, new ExportReadBudget()));

        Assert.Equal("archive-write-failed", exception.Message);
        Assert.DoesNotContain(entries, entry => entry.Status == "unavailable");
    }

    [Fact]
    public void ExportBundle_IncludesRedactedUpdaterDiagnosticsWhenPresent_AndSkipsCleanlyWhenAbsent()
    {
        using var directory = new TestScopedDirectory(nameof(ExportBundle_IncludesRedactedUpdaterDiagnosticsWhenPresent_AndSkipsCleanlyWhenAbsent));
        File.WriteAllText(Path.Combine(directory.Root, AppConstants.Files.LogFileName), "app log line");
        string updaterDir = Path.Combine(directory.Root, "updater");
        Directory.CreateDirectory(updaterDir);
        File.WriteAllText(Path.Combine(updaterDir, "updater.log"), "Updater path 'C:\\Users\\Alice\\Secret' failed.");
        File.WriteAllText(Path.Combine(updaterDir, "job.json"), "{\"phase\":\"Failed\",\"source\":\"https://example.invalid/C:\\\\Users\\\\Alice\"}");

        string zipPath = Path.Combine(directory.Root, "bundle.zip");
        var payloads = new DiagnosticBundlePayloads(
            StatusJson: "{\"ok\":true}",
            HistoryJson: "{\"entries\":[]}",
            MediaStatusJson: "{\"available\":false}",
            ConfigValidationJson: "{\"isValid\":true}");

        DiagnosticBundleExportResult result = DiagnosticBundleExportService.ExportBundle(
            directory.Root,
            zipPath,
            payloads,
            includeSensitive: false);

        Assert.False(result.PartialExport);
        using ZipArchive archive = ZipFile.OpenRead(zipPath);
        ZipArchiveEntry? logEntry = archive.GetEntry("updater/updater.log");
        ZipArchiveEntry? jobEntry = archive.GetEntry("updater/job.json");
        Assert.NotNull(logEntry);
        Assert.NotNull(jobEntry);
        using var job = new StreamReader(jobEntry.Open());
        Assert.Equal("""{"phase":"Failed"}""", job.ReadToEnd());

        using var reader = new StreamReader(logEntry.Open());
        string exportedLog = reader.ReadToEnd();
        Assert.DoesNotContain("Alice", exportedLog, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"phase":"private\uD800"}""")]
    [InlineData("""{"private\uDC00":true}""")]
    public void InvalidUpdaterUnicodeOnlyOmitsTheAffectedRedactedEntry(string invalidJson)
    {
        using var directory = new TestScopedDirectory(nameof(InvalidUpdaterUnicodeOnlyOmitsTheAffectedRedactedEntry));
        File.WriteAllText(Path.Combine(directory.Root, AppConstants.Files.LogFileName), "app log");
        string updaterDir = Directory.CreateDirectory(Path.Combine(directory.Root, "updater")).FullName;
        File.WriteAllText(Path.Combine(updaterDir, "job.json"), invalidJson);
        File.WriteAllText(Path.Combine(updaterDir, "recovery.json"), """{"completed":true}""");
        string path = Path.Combine(directory.Root, "bundle.zip");

        var result = DiagnosticBundleExportService.ExportBundle(directory.Root, path, CreatePayloads(), includeSensitive: false);

        Assert.True(result.PartialExport);
        var omitted = Assert.Single(result.Entries, entry => entry.Status == "unavailable");
        Assert.Equal("updater/job.json", omitted.ArchiveEntry);
        Assert.Equal("invalid-updater-state", omitted.HResult);
        using var archive = ZipFile.OpenRead(path);
        Assert.Null(archive.GetEntry("updater/job.json"));
        Assert.Equal("""{"completed":true}""", ReadEntry(archive, "updater/recovery.json"));
        Assert.DoesNotContain("private", ReadEntry(archive, "manifest.json"), StringComparison.Ordinal);
    }

    [Fact]
    public void JobPhaseAllowlistMatchesUpdaterWireValues()
    {
        foreach (var phase in Enum.GetValues<UpdateJobPhase>())
            Assert.Equal(phase.ToString(), DiagnosticBundleExportService.ReadJobPhase(JsonSerializer.SerializeToElement(phase)));
        Assert.Null(DiagnosticBundleExportService.ReadJobPhase(JsonSerializer.SerializeToElement(-1)));
        Assert.Null(DiagnosticBundleExportService.ReadJobPhase(JsonSerializer.SerializeToElement("private")));
    }

    [Fact]
    public void LogReaderBoundsConcurrentAppendsAndArchiveBudget()
    {
        using var source = new MemoryStream();
        source.Write("first"u8);
        var budget = new ExportReadBudget(8);
        using var input = budget.Open(source);
        Assert.NotNull(input);
        source.Write("later"u8);
        source.Position = 0;
        using var reader = new StreamReader(input);
        Assert.Equal("first", reader.ReadToEnd());
        Assert.Null(budget.Open(source));
    }

    [Fact]
    public void TruncatedLogIsReportedAsPartialAndZipTotalsIncludeTheNotice()
    {
        using var directory = new TestScopedDirectory(nameof(TruncatedLogIsReportedAsPartialAndZipTotalsIncludeTheNotice));
        File.WriteAllText(Path.Combine(directory.Root, AppConstants.Files.LogFileName), new string('x', 600_000));
        var logs = LogArchiveExportService.ExportLogs(directory.Root, Path.Combine(directory.Root, "logs.zip"), redactContent: true);
        foreach (var level in new[] { CliDiagnosticsExportDetailLevel.Manifest, CliDiagnosticsExportDetailLevel.Summary })
        {
            var json = CliOutputFormatter.FormatLogExportResult(logs, level, jsonOutput: true);
            var data = JsonNode.Parse(json)!["data"]!;
            Assert.True(data["partialExport"]!.GetValue<bool>());
            Assert.Equal(1, data["truncatedCount"]!.GetValue<int>());
            Assert.Contains("truncated", CliOutputFormatter.FormatLogExportResult(logs, level, jsonOutput: false), StringComparison.Ordinal);
        }
        var bundle = DiagnosticBundleExportService.ExportBundle(directory.Root, Path.Combine(directory.Root, "bundle.zip"),
            new DiagnosticBundlePayloads("{}", "{}", "{}", "{}"), includeSensitive: false);
        Assert.True(bundle.PartialExport);
        using var archive = ZipFile.OpenRead(bundle.ExportPath);
        Assert.Equal(archive.Entries.Count, bundle.ExportedFileCount);
        Assert.Equal(archive.Entries.Sum(entry => entry.Length), bundle.ExportedBytes);
    }

    [Fact]
    public void ReusedExporterPreservesRedactionAcrossExpandingAndShrinkingBatches()
    {
        const string header = "[2026-12-18 00:00:00.000] [Info] [Fixture] ";
        const string expanding = header + "device[X] process[Y] raw:\"PRIVATE\"\r\n";
        const string shrinking = header + "device[PRIVATE]\nException: IOException: PRIVATE\n  PRIVATE\n";
        var exporter = new RedactedLogExporter();

        foreach (string text in new[]
        {
            string.Concat(Enumerable.Repeat(expanding, 4800)),
            string.Concat(Enumerable.Repeat(shrinking, 3600)),
            header + "raw:\"PRIVATE\nraw:\"PRIVATE\"\r\n" + header + "volume=42 🎧",
            header + "volume=18"
        })
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(text));
            using var output = new MemoryStream();
            long bytes = exporter.Copy(input, output);
            string result = Encoding.UTF8.GetString(output.ToArray());
            Assert.False(exporter.Truncated);
            Assert.Equal(output.Length, bytes);
            Assert.DoesNotContain("PRIVATE", result, StringComparison.Ordinal);
            Assert.Equal(LogContentRedactor.Sanitize(text), result);
        }
    }

    [Fact]
    public void OversizedUnstructuredLogDoesNotLeakPartialRecords()
    {
        using var source = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(new string('x', 600_000) + "private"));
        using var destination = new MemoryStream();
        var redactor = new RedactedLogExporter();
        redactor.Copy(source, destination);
        Assert.True(redactor.Truncated);
        Assert.True(destination.Length < 100);
    }

    [Fact]
    public void ExportBundle_IncludesInstallationsSubdirectoriesAndManagedPortableUpdaterLogsWithoutCollisions()
    {
        using var directory = new TestScopedDirectory(nameof(ExportBundle_IncludesInstallationsSubdirectoriesAndManagedPortableUpdaterLogsWithoutCollisions));
        string dataRoot = Path.Combine(directory.Root, "data");
        string portableAppRoot = Path.Combine(directory.Root, "app");
        string installDir = Path.Combine(dataRoot, "updater", "installations", "abcd1234");
        string sameName = Path.Combine(dataRoot, "updater", "installations", "app");
        Directory.CreateDirectory(sameName);
        File.WriteAllText(Path.Combine(sameName, "updater.log"), "other installation");
        Directory.CreateDirectory(dataRoot);
        Directory.CreateDirectory(portableAppRoot);
        Directory.CreateDirectory(installDir);

        File.WriteAllText(Path.Combine(dataRoot, AppConstants.Files.LogFileName), "app log");
        File.WriteAllText(Path.Combine(installDir, "updater.log"), "install updater log C:\\Users\\Bob\\Secret");
        File.WriteAllText(Path.Combine(portableAppRoot, "portable-layout.json"), "{\"Schema\":1,\"Managed\":true}");
        File.WriteAllText(Path.Combine(portableAppRoot, "updater.log"), "portable updater log C:\\Users\\Bob\\Secret");

        string zipPath = Path.Combine(directory.Root, "bundle.zip");
        var payloads = new DiagnosticBundlePayloads("{\"ok\":true}", "{\"entries\":[]}", "{\"available\":false}", "{\"isValid\":true}");

        DiagnosticBundleExportResult result = DiagnosticBundleExportService.ExportBundle(dataRoot, zipPath, payloads, includeSensitive: false);

        Assert.False(result.PartialExport);
        using ZipArchive archive = ZipFile.OpenRead(zipPath);
        Assert.DoesNotContain(archive.Entries, entry => entry.FullName.Contains("abcd1234", StringComparison.Ordinal));
        Assert.Contains(archive.Entries, entry => entry.FullName.StartsWith("updater/installations/instance-", StringComparison.Ordinal)
            && entry.FullName.EndsWith("/updater.log", StringComparison.Ordinal));
        Assert.Equal(2, archive.Entries.Count(entry => entry.FullName.StartsWith("updater/installations/instance-", StringComparison.Ordinal)));
        Assert.NotNull(archive.GetEntry("updater/portable/updater.log"));

        using var unmanagedDir = new TestScopedDirectory("UnmanagedSiblingApp");
        string unmanagedData = Path.Combine(unmanagedDir.Root, "data");
        string unmanagedApp = Path.Combine(unmanagedDir.Root, "app");
        Directory.CreateDirectory(unmanagedData);
        Directory.CreateDirectory(unmanagedApp);
        File.WriteAllText(Path.Combine(unmanagedData, AppConstants.Files.LogFileName), "app log");
        File.WriteAllText(Path.Combine(unmanagedApp, "updater.log"), "unrelated app log");
        string unmanagedZip = Path.Combine(unmanagedDir.Root, "bundle.zip");
        DiagnosticBundleExportService.ExportBundle(unmanagedData, unmanagedZip, payloads, includeSensitive: false);
        using ZipArchive unmanagedArchive = ZipFile.OpenRead(unmanagedZip);
        Assert.Null(unmanagedArchive.GetEntry("updater/portable/updater.log"));
    }

    private sealed class FailingWriteStream : MemoryStream
    {
        private bool _failed;

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (!_failed)
            {
                _failed = true;
                throw new IOException("archive-write-failed");
            }

            base.Write(buffer.ToArray(), 0, buffer.Length);
        }
    }

    private static DiagnosticBundlePayloads CreatePayloads()
    {
        return new DiagnosticBundlePayloads(
            StatusJson: """{"data":{"runtimeHealth":{"hostMode":"gui","processMonitorMode":"polling","processMonitorFallbackReason":"wmi-AccessDenied","droppedLogMessages":3}}}""",
            HistoryJson: """{"entries":[]}""",
            MediaStatusJson: """{"available":false}""",
            ConfigValidationJson: """{"isValid":true}""");
    }

    private static string ReadEntry(ZipArchive archive, string name)
    {
        ZipArchiveEntry entry = archive.GetEntry(name) ?? throw new InvalidOperationException($"Missing archive entry {name}.");
        using Stream stream = entry.Open();
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
