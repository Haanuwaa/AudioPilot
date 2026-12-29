using System.Text.Json.Nodes;
using AudioPilot.Cli;
using AudioPilot.CliHost;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Cli;

public sealed partial class LocalHeadlessCommandRunnerTests
{
    [Theory]
    [InlineData(CliAction.VolumeGetOutput)]
    [InlineData(CliAction.VolumeGetInput)]
    public async Task EndpointReadsApplySavedRolesAndReloadThemForTheNextCommand(CliAction action)
    {
        using var workspace = new TestSettingsWorkspace(nameof(LocalHeadlessCommandRunnerTests));
        var settingsService = new SettingsService(workspace.PrimaryDir, workspace.FallbackDir);
        var settings = new Settings();
        settings.DeviceSwitching.Output.SwitchRoles = ["Communications"];
        settings.DeviceSwitching.Input.SwitchRoles = ["Communications"];
        settingsService.SaveSettings(settings);
        using var audio = new AudioDeviceService(new TestDoubles.FakeInputListenPropertyWriter());
        audio.Dispose();
        using var runner = new LocalHeadlessCommandRunner(new LocalHeadlessCommandRunner.RuntimeServiceFactories(
            CreateSettingsService: () => settingsService, CreateAudioService: () => audio));
        Assert.Equal(3, (await runner.ExecuteAsync(new CliCommand { Action = action })).ExitCode);
        Assert.Equal(NAudio.CoreAudioApi.Role.Communications, audio.PlaybackDetectionRole);
        Assert.Equal(NAudio.CoreAudioApi.Role.Communications, audio.RecordingDetectionRole);
        settings.DeviceSwitching.Output.SwitchRoles = ["Console"];
        settings.DeviceSwitching.Input.SwitchRoles = ["Multimedia"];
        settingsService.SaveSettings(settings);
        Assert.Equal(3, (await runner.ExecuteAsync(new CliCommand { Action = action })).ExitCode);
        Assert.Equal(NAudio.CoreAudioApi.Role.Console, audio.PlaybackDetectionRole);
        Assert.Equal(NAudio.CoreAudioApi.Role.Multimedia, audio.RecordingDetectionRole);
    }

    [Theory]
    [InlineData("None")]
    [InlineData("Warning")]
    [InlineData("Trace")]
    public async Task ExecuteAsync_HonorsPersistedLoggingPolicy(string level)
    {
        using var workspace = new TestSettingsWorkspace(nameof(LocalHeadlessCommandRunnerTests));
        using var log = TestLoggerScope.CreateInMemory("headless-policy.log", LogLevel.Info);
        var settingsService = new SettingsService(workspace.PrimaryDir, workspace.FallbackDir, log.Logger);
        var settings = new Settings();
        settings.Diagnostics.LogLevel = level;
        settingsService.SaveSettings(settings);
        using var runner = new LocalHeadlessCommandRunner(
            new LocalHeadlessCommandRunner.RuntimeServiceFactories(CreateSettingsService: () => settingsService), logger: log.Logger);
        CliExecutionResult result = await runner.ExecuteAsync(new CliCommand { Action = CliAction.ConfigGet, Key = "theme" });
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(Enum.Parse<LogLevel>(level), log.Logger.MinimumLevel);
        if (level == "None") Assert.Empty(log.DisposeAndReadLogText());
    }

    [Fact]
    public async Task ExecuteAsync_ChangingLogLevelAppliesImmediatelyAndTheNextCommandReloadsSettings()
    {
        using var workspace = new TestSettingsWorkspace(nameof(LocalHeadlessCommandRunnerTests));
        using var log = TestLoggerScope.CreateInMemory("headless-change-policy.log", LogLevel.Info);
        var settingsService = new SettingsService(workspace.PrimaryDir, workspace.FallbackDir, log.Logger);
        settingsService.SaveSettings(new Settings());
        using var runner = new LocalHeadlessCommandRunner(
            new LocalHeadlessCommandRunner.RuntimeServiceFactories(CreateSettingsService: () => settingsService), logger: log.Logger);
        Assert.Equal(0, (await runner.ExecuteAsync(new CliCommand { Action = CliAction.ConfigSet, Key = "log-level", Value = "None" })).ExitCode);
        Assert.Equal(LogLevel.None, log.Logger.MinimumLevel);
        var externalSettings = settingsService.LoadSettings();
        externalSettings.App.Theme = AppTheme.Dark;
        externalSettings.Diagnostics.LogLevel = "Warning";
        settingsService.SaveSettings(externalSettings);
        var result = await runner.ExecuteAsync(new CliCommand { Action = CliAction.ConfigGet, Key = "theme" });
        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Dark", result.Output);
        Assert.Equal(LogLevel.Warning, log.Logger.MinimumLevel);
    }

    [Fact]
    public async Task ExecuteAsync_DefaultLevelReadDoesNotCreateALogOrRewriteSettings()
    {
        using var workspace = new TestSettingsWorkspace(nameof(LocalHeadlessCommandRunnerTests));
        using var log = TestLoggerScope.CreateFileBacked("read-only-cli", "read.log", LogLevel.Info);
        var settingsService = new SettingsService(workspace.PrimaryDir, workspace.FallbackDir, log.Logger);
        settingsService.SaveSettings(new Settings());
        string path = settingsService.GetSettingsPath();
        DateTime stamp = DateTime.UtcNow.AddDays(-1);
        File.SetLastWriteTimeUtc(path, stamp);
        using var runner = new LocalHeadlessCommandRunner(
            new LocalHeadlessCommandRunner.RuntimeServiceFactories(CreateSettingsService: () => settingsService), logger: log.Logger);
        for (int index = 0; index < 3; index++)
            Assert.Equal(0, (await runner.ExecuteAsync(new CliCommand { Action = CliAction.ConfigGet, Key = "theme" })).ExitCode);
        log.Logger.Dispose();
        Assert.False(File.Exists(log.LogPath));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    public void ResolveGuiExecutablePath_TargetsAudioPilotBesideTheCliHost()
    {
        string guiExecutablePath = LocalHeadlessCommandRunner.ResolveGuiExecutablePath();

        Assert.Equal("AudioPilot.exe", Path.GetFileName(guiExecutablePath));
        Assert.Equal(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetDirectoryName(guiExecutablePath)!)));
    }

    [Fact]
    public void DisposeForCleanup_ReturnsTrue_WhenDisposableSucceeds()
    {
        using var logScope = new TestLoggerScope(nameof(DisposeForCleanup_ReturnsTrue_WhenDisposableSucceeds), "cleanup.log");
        var disposable = new TrackingDisposable();

        bool disposed = LocalHeadlessCommandRunner.DisposeForCleanup(
            disposable,
            operation: "test-op",
            disposalTarget: "test-target",
            logger: logScope.Logger);

        Assert.True(disposed);
        Assert.True(disposable.DisposeCalled);
    }


    [Fact]
    public void DisposeForCleanup_ReturnsFalse_AndLogsTrace_WhenDisposableThrows()
    {
        using var logScope = new TestLoggerScope(nameof(DisposeForCleanup_ReturnsFalse_AndLogsTrace_WhenDisposableThrows), "cleanup.log");
        logScope.Logger.MinimumLevel = LogLevel.Trace;
        var disposable = new ThrowingDisposable();

        bool disposed = LocalHeadlessCommandRunner.DisposeForCleanup(
            disposable,
            operation: "test-op",
            disposalTarget: "test-target",
            logger: logScope.Logger);

        Assert.False(disposed);

        string logText = logScope.DisposeAndReadLogText();
        Assert.Contains("headless-cleanup-dispose-ignored", logText, StringComparison.Ordinal);
        Assert.Contains("target=test-target", logText, StringComparison.Ordinal);
        Assert.Contains("exceptionType=InvalidOperationException", logText, StringComparison.Ordinal);
    }


    [Fact]
    public void Dispose_DoesNotCreateUnusedRuntimeServices()
    {
        using var workspace = new TestSettingsWorkspace(nameof(LocalHeadlessCommandRunnerTests));
        var tracker = new RuntimeServiceCreationTracker(workspace);
        using var runner = tracker.CreateRunner();

        runner.Dispose();

        Assert.Equal(0, tracker.SettingsCreated);
        Assert.Equal(0, tracker.StartupCreated);
        Assert.Equal(0, tracker.AudioCreated);
        Assert.Equal(0, tracker.BluetoothCreated);
    }


    [Fact]
    public void GetConfig_CreatesOnlySettingsService()
    {
        using var workspace = new TestSettingsWorkspace(nameof(LocalHeadlessCommandRunnerTests));
        var tracker = new RuntimeServiceCreationTracker(workspace);
        using var runner = tracker.CreateRunner();

        var (found, value, error) = runner.GetConfig("theme");

        Assert.True(found, error);
        Assert.Equal("System", value);
        Assert.Equal(1, tracker.SettingsCreated);
        Assert.Equal(0, tracker.StartupCreated);
        Assert.Equal(0, tracker.AudioCreated);
        Assert.Equal(0, tracker.BluetoothCreated);
    }


    [Fact]
    public async Task RoutineQueries_UseDetachedSettingsWithoutCreatingAudioServices()
    {
        using var workspace = new TestSettingsWorkspace(nameof(LocalHeadlessCommandRunnerTests));
        var settingsService = new SettingsService(workspace.PrimaryDir, workspace.FallbackDir);
        settingsService.SaveSettings(new Settings
        {
            Routines = new RoutinesSettings
            {
                Items = [new AudioRoutine { Id = "routine-1", Name = "Desk", TriggerKind = RoutineTriggerKind.Scheduled, ScheduleDays = [DayOfWeek.Monday], OutputVolumePercent = 30 }]
            }
        });
        var tracker = new RuntimeServiceCreationTracker(workspace);
        using var runner = tracker.CreateRunner();
        AudioRoutine snapshot = Assert.Single(runner.GetRoutinesSnapshot());
        snapshot.Name = "Changed snapshot";
        snapshot.ScheduleDays.Clear();

        CliExecutionResult result = await runner.ExecuteAsync(new CliCommand
        {
            Action = CliAction.RoutineGet,
            Key = "routine-1",
            JsonOutput = true,
        });

        Assert.Equal(0, result.ExitCode);
        JsonNode data = JsonNode.Parse(result.Output!)!["data"]!;
        Assert.Equal("Desk", data["name"]!.GetValue<string>());
        Assert.Equal("Monday", Assert.Single(data["triggers"]![0]!["days"]!.AsArray())!.GetValue<string>());
        CliExecutionResult next = await runner.ExecuteAsync(new CliCommand { Action = CliAction.RoutineNext, Key = "routine-1", JsonOutput = true });
        Assert.Equal(0, next.ExitCode);
        Assert.Equal("routine-next-occurrence", JsonNode.Parse(next.Output!)!["data"]!["diagCode"]!.GetValue<string>());
        Assert.Equal(1, tracker.SettingsCreated);
        Assert.Equal(0, tracker.StartupCreated);
        Assert.Equal(0, tracker.AudioCreated);
        Assert.Equal(0, tracker.BluetoothCreated);
    }

    [Fact]
    public void GetStartupStatus_CreatesOnlyStartupService()
    {
        using var workspace = new TestSettingsWorkspace(nameof(LocalHeadlessCommandRunnerTests));
        var tracker = new RuntimeServiceCreationTracker(workspace);
        using var runner = tracker.CreateRunner();

        string output = runner.GetStartupStatus(jsonOutput: false);

        Assert.False(string.IsNullOrWhiteSpace(output));
        Assert.Equal(0, tracker.SettingsCreated);
        Assert.Equal(1, tracker.StartupCreated);
        Assert.Equal(0, tracker.AudioCreated);
        Assert.Equal(0, tracker.BluetoothCreated);
    }


    [Fact]
    public void GetMuteStatus_CreatesSettingsAndAudioServicesOnly()
    {
        using var workspace = new TestSettingsWorkspace(nameof(LocalHeadlessCommandRunnerTests));
        var tracker = new RuntimeServiceCreationTracker(workspace);
        using var runner = tracker.CreateRunner();

        _ = runner.GetMuteStatus("output", jsonOutput: false);

        Assert.Equal(1, tracker.SettingsCreated);
        Assert.Equal(0, tracker.StartupCreated);
        Assert.Equal(1, tracker.AudioCreated);
        Assert.Equal(0, tracker.BluetoothCreated);
    }


    [Fact]
    public async Task ExecuteAsync_Show_ReturnsSuccess()
    {
        using var runner = new LocalHeadlessCommandRunner();

        CliExecutionResult result = await runner.ExecuteAsync(new CliCommand { Action = CliAction.Show });

        Assert.Equal(0, result.ExitCode);
        Assert.Null(result.Output);
    }


    [Fact]
    public async Task ExecuteAsync_Hide_ReturnsSuccess()
    {
        using var runner = new LocalHeadlessCommandRunner();

        CliExecutionResult result = await runner.ExecuteAsync(new CliCommand { Action = CliAction.Hide });

        Assert.Equal(0, result.ExitCode);
        Assert.Null(result.Output);
    }


    [Fact]
    public async Task ExecuteAsync_Refresh_ReturnsSuccess()
    {
        using var runner = new LocalHeadlessCommandRunner();

        CliExecutionResult result = await runner.ExecuteAsync(new CliCommand { Action = CliAction.Refresh });

        Assert.Equal(0, result.ExitCode);
        Assert.Null(result.Output);
    }


    [Fact]
    public async Task ExecuteAsync_StartupOpen_ReturnsExitCodeThree()
    {
        using var runner = new LocalHeadlessCommandRunner();

        CliExecutionResult result = await runner.ExecuteAsync(new CliCommand { Action = CliAction.StartupOpen });

        Assert.Equal(3, result.ExitCode);
        Assert.Equal("[diag-code:startup-open-failed] Failed to open startup settings.", result.Output);
    }


    [Fact]
    public async Task ExecuteAsync_StartupOpenJson_ReturnsJsonErrorEnvelope()
    {
        using var runner = new LocalHeadlessCommandRunner();

        CliExecutionResult result = await runner.ExecuteAsync(new CliCommand
        {
            Action = CliAction.StartupOpen,
            JsonOutput = true,
        });

        Assert.Equal(3, result.ExitCode);
        Assert.NotNull(result.Output);

        JsonObject parsed = JsonNode.Parse(result.Output!)!.AsObject();
        Assert.Equal("1.0.0", parsed["schemaVersion"]?.GetValue<string>());
        Assert.False(parsed["ok"]?.GetValue<bool>());
        Assert.Equal("startup-open-failed", parsed["error"]?["code"]?.GetValue<string>());
        Assert.Equal(3, parsed["error"]?["exitCode"]?.GetValue<int>());
    }

}
