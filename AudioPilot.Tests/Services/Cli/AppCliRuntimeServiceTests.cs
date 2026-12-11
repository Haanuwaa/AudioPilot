using System.Text.Json.Nodes;
using AudioPilot.Cli;
using AudioPilot.Constants;
using AudioPilot.Coordinators;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Cli;
using AudioPilot.Services.Routines;
using AudioPilot.Tests.Helpers;
using AudioPilot.Tests.TestDoubles;
using Windows.Media.Control;

namespace AudioPilot.Tests.Services.Cli;

public sealed class AppCliRuntimeServiceTests
{
    private sealed class RuntimeFixture : IDisposable
    {
        public TestSettingsWorkspace Workspace { get; }
        public TestLoggerScope LoggerScope { get; }
        public SettingsService SettingsService { get; }
        public StartupService StartupService { get; }
        public AudioDeviceService Audio { get; }
        public OverlayService Overlay { get; }
        public RoutineRuntimeCoordinator RoutineRuntime { get; }
        public AppAudioCommandCoordinator AudioCommandCoordinator { get; }
        public SemaphoreSlim SettingsWriteSemaphore { get; } = new(1, 1);
        public CancellationTokenSource ShutdownCts { get; } = new();
        public Settings? CachedSettings { get; set; }
        public long LanguageRevision { get; set; } = 7;
        public long ThemeRevision { get; set; } = 11;
        public StartupRegistrationOutcome NextStartupOutcome { get; set; } = StartupRegistrationOutcome.Applied;
        public Action<Settings, Settings>? DraftConflictValidator { get; set; }
        public Func<SettingsDiagnosticsResult>? DiagnosticsFactory { get; set; }
        public List<string> Events { get; } = [];
        public List<(Settings Settings, long Revision)> PublishedLanguages { get; } = [];
        public List<(Settings Settings, long Revision)> PublishedThemes { get; } = [];
        public List<Settings> PublishedPersisted { get; } = [];
        public AppCliRuntimeService Service { get; }

        public RuntimeFixture(string name, MediaOverlayCommandService? mediaOverlayService = null)
        {
            Workspace = new TestSettingsWorkspace(name);
            LoggerScope = TestLoggerScope.CreateFileBacked(name, AppConstants.Files.LogFileName);
            SettingsService = new SettingsService(Workspace.PrimaryDir, Workspace.FallbackDir, LoggerScope.Logger);
            StartupService = InMemoryStartupTaskStore.CreateStartupService(LoggerScope.Logger);
            Audio = new AudioDeviceService(new FakeInputListenPropertyWriter(), logger: LoggerScope.Logger);
            Overlay = new OverlayService(action => action(), _ => new RecordingOverlayPresenter());
            AudioCommandCoordinator = new AppAudioCommandCoordinator(
                Audio,
                Overlay,
                mediaOverlayService ?? new MediaOverlayCommandService(),
                LoggerScope.Logger,
                static () => null);
            RoutineRuntime = new RoutineRuntimeCoordinator(
                [],
                new RoutineRuntimeCallbacks(
                    static () => [],
                    static _ => [],
                    static (_, _) => { },
                    static (_, _) => { },
                    static (_, _, _) => Task.CompletedTask,
                    static (_, _) => Task.CompletedTask,
                    static _ => { },
                    static _ => false,
                    static _ => { },
                    static _ => { },
                    static _ => { },
                    static (_, _) => Task.CompletedTask,
                    static () => { }),
                LoggerScope.Logger,
                Audio,
                new FakeProcessLifecycleMonitor(),
                new FakeRoutineProcessSnapshotProvider(),
                new FakeSteamBigPictureSignalMonitor(),
                shutdownToken: ShutdownCts.Token);

            var callbacks = new AppCliRuntimeCallbacks(
                Host: new CliHostCallbacks(
                    GetShutdownToken: () => ShutdownCts.Token,
                    IsUnavailable: () => ShutdownCts.IsCancellationRequested,
                    ShowWindow: () => Events.Add("show-window"),
                    RefreshDevicesAsync: () => Task.CompletedTask),
                Settings: new CliSettingsCallbacks(
                    GetCachedSettings: () => CachedSettings,
                    SaveSettingsWithStartupRegistration: (settings, _) =>
                    {
                        Events.Add("save");
                        SettingsService.SaveSettings(settings);
                        return NextStartupOutcome;
                    },
                    ValidateDraftConflicts: (previous, next) => DraftConflictValidator?.Invoke(previous, next),
                    PublishPersistedSettings: settings =>
                    {
                        CachedSettings = settings;
                        PublishedPersisted.Add(settings);
                        Events.Add("publish-persisted");
                    },
                    ReadLanguageEditRevision: () => LanguageRevision,
                    ReadThemeEditRevision: () => ThemeRevision,
                    PublishLanguage: (settings, revision) =>
                    {
                        CachedSettings = settings;
                        PublishedLanguages.Add((settings, revision));
                        Events.Add($"publish-language:{revision}");
                    },
                    PublishTheme: (settings, revision) =>
                    {
                        CachedSettings = settings;
                        PublishedThemes.Add((settings, revision));
                        Events.Add($"publish-theme:{revision}");
                    },
                    BuildSettingsDiagnostics: () =>
                    {
                        Events.Add("build-diagnostics");
                        return DiagnosticsFactory?.Invoke() ?? new SettingsDiagnosticsResult([]);
                    }),
                Devices: new CliDeviceSwitchCallbacks(
                    GetOutputCycle: static () => [],
                    GetInputCycle: static () => [],
                    GetActiveOutputDevices: static () => [],
                    GetActiveInputDevices: static () => [],
                    TrackDeviceSwitchAsync: static (op, _, _, _, _, _) => op(),
                    StopAudioEndpointTestAsync: static _ => Task.CompletedTask,
                    ScheduleOutputPostSwitchRefresh: static _ => { },
                    SwitchOutputAsync: static (_, _, _, _) => ValueTask.FromResult(false),
                    SwitchInputAsync: static _ => ValueTask.FromResult(false)),
                Audio: new CliAudioControlCallbacks(
                    GetPreserveAudioLevels: static () => true,
                    GetMuteState: static _ => false,
                    ApplyCliMuteAsync: static (_, _, _, _) => Task.FromResult(true),
                    IsMicrophoneHoldControlling: static () => false,
                    ProjectEndpointVolumeState: static (_, _, _, _) => { },
                    RunManualApplicationRoutingAsync: static (_, _, op, _) => op(),
                    ResetPerAppAudioRoutingCoreAsync: static _ => Task.FromResult(new PerAppAudioRoutingResetResult(true, false))),
                RoutinesAndDiagnostics: new CliRoutineAndDiagnosticsCallbacks(
                    ExecuteRoutineForResolvedProcessAsync: static (_, _, _) => Task.FromResult(new RoutineExecutionResult(true)),
                    RecordExecutionHistory: static _ => { },
                    GetRoutineMuteBlockReason: static (_, _) => null,
                    CaptureRuntimeHealth: () => new RuntimeHealthSnapshot(DateTimeOffset.UtcNow, "test", "inactive", null, null, null, 0),
                    RunProcessMonitorDiagnosticAsync: static _ => Task.FromResult(new ProcessMonitorDiagnosticResult(true, "active", true, true, true, true, null, 1.0)),
                    GetDiagnosticsHistoryOutput: static (_, _, _, _) => "{\"ok\":true,\"data\":{\"items\":[]}}",
                    GetDiagnosticsHistoryDetailOutput: static (_, _, _) => (false, "{}")));

            Service = new AppCliRuntimeService(
                SettingsService,
                StartupService,
                Audio,
                Overlay,
                LoggerScope.Logger,
                RoutineRuntime,
                () => AudioCommandCoordinator,
                SettingsWriteSemaphore,
                callbacks);
        }

        public void Dispose()
        {
            ShutdownCts.Cancel();
            Overlay.Dispose();
            Audio.Dispose();
            SettingsWriteSemaphore.Dispose();
            ShutdownCts.Dispose();
            LoggerScope.Dispose();
            Workspace.Dispose();
        }
    }

    [Fact]
    public async Task SetConfigAsync_HandlesNullKey_DispatchesSpecialPublishers_AndSurfacesConflictsOrIncompleteStartup()
    {
        using var fixture = new RuntimeFixture(nameof(SetConfigAsync_HandlesNullKey_DispatchesSpecialPublishers_AndSurfacesConflictsOrIncompleteStartup));
        fixture.CachedSettings = new Settings();

        (bool nullUpdated, string? nullError) = await fixture.Service.SetConfigAsync(null!, "true", TestContext.Current.CancellationToken);
        Assert.False(nullUpdated);
        Assert.NotNull(nullError);
        Assert.DoesNotContain("Failed to persist", nullError, StringComparison.Ordinal);
        Assert.Contains("Unknown config key", nullError, StringComparison.Ordinal);

        (bool languageUpdated, string? languageError) = await fixture.Service.SetConfigAsync("language", "es", TestContext.Current.CancellationToken);
        Assert.True(languageUpdated, languageError);
        (Settings publishedLanguage, long publishedLanguageRevision) = Assert.Single(fixture.PublishedLanguages);
        Assert.Equal(7, publishedLanguageRevision);
        Assert.Equal("es", publishedLanguage.App.Language);

        (bool themeUpdated, string? themeError) = await fixture.Service.SetConfigAsync("theme", "dark", TestContext.Current.CancellationToken);
        Assert.True(themeUpdated, themeError);
        (Settings publishedTheme, long publishedThemeRevision) = Assert.Single(fixture.PublishedThemes);
        Assert.Equal(11, publishedThemeRevision);
        Assert.Equal(AppTheme.Dark, publishedTheme.App.Theme);

        (bool generalUpdated, string? generalError) = await fixture.Service.SetConfigAsync("auto-save-enabled", "true", TestContext.Current.CancellationToken);
        Assert.True(generalUpdated, generalError);
        Settings publishedGeneral = Assert.Single(fixture.PublishedPersisted);
        Assert.True(publishedGeneral.App.AutoSaveEnabled);

        fixture.DraftConflictValidator = (_, _) => throw new CliDraftConflictException("Unsaved GUI edit conflicts with CLI write.");
        (bool conflictUpdated, string? conflictError) = await fixture.Service.SetConfigAsync("auto-save-enabled", "false", TestContext.Current.CancellationToken);
        Assert.False(conflictUpdated);
        Assert.Equal("Unsaved GUI edit conflicts with CLI write.", conflictError);

        fixture.DraftConflictValidator = null;
        fixture.NextStartupOutcome = StartupRegistrationOutcome.SchedulerUnavailable;
        (bool startupUpdated, string? startupError) = await fixture.Service.SetConfigAsync("run-at-startup", "false", TestContext.Current.CancellationToken);
        Assert.False(startupUpdated);
        Assert.Equal(CliConfigTransferOperation.IncompleteStartupDisableMessage, startupError);
    }

    [Fact]
    public async Task ImportConfig_WithRedact_RedactsValidationErrorsAndRejectsEmptyFiles()
    {
        using var fixture = new RuntimeFixture(nameof(ImportConfig_WithRedact_RedactsValidationErrorsAndRejectsEmptyFiles));
        fixture.CachedSettings = new Settings();

        // Invalid routine whose name includes a sensitive path-like token should be redacted when redactOutput: true.
        string invalidRoutinePath = Path.Combine(fixture.Workspace.Root, "invalid-routine-import.json");
        await File.WriteAllTextAsync(
            invalidRoutinePath,
            """
            {
              "Routines": {
                "Items": [
                  {
                    "Id": "bad-routine",
                    "Name": "Private C:\\Users\\SecretUser\\Routine",
                    "Enabled": true,
                    "Hotkey": "NotAValidKey"
                  }
                ]
              }
            }
            """,
            TestContext.Current.CancellationToken);

        (bool invalidSuccess, string invalidOutput) = fixture.Service.ImportConfig(invalidRoutinePath, replaceImport: false, allowAnyPath: true, jsonOutput: true, redactOutput: true);
        Assert.False(invalidSuccess);
        Assert.DoesNotContain("SecretUser", invalidOutput, StringComparison.Ordinal);
        JsonNode? invalidJson = JsonNode.Parse(invalidOutput);
        Assert.Equal("config-import-invalid-data", invalidJson?["error"]?["code"]?.GetValue<string>());

        // Whitespace-only file should fail cleanly in both sync and async import paths.
        string emptyPath = Path.Combine(fixture.Workspace.Root, "empty-import.json");
        await File.WriteAllTextAsync(emptyPath, "   \r\n  ", TestContext.Current.CancellationToken);

        (bool emptySyncSuccess, string emptySyncOutput) = fixture.Service.ImportConfig(emptyPath, replaceImport: false, allowAnyPath: true, jsonOutput: true, redactOutput: false);
        Assert.False(emptySyncSuccess);
        Assert.Contains("Imported config file is empty.", emptySyncOutput, StringComparison.Ordinal);

        (bool emptyAsyncSuccess, string emptyAsyncOutput) = await fixture.Service.ImportConfigAsync(emptyPath, replaceImport: false, allowAnyPath: true, jsonOutput: true, redactOutput: false, TestContext.Current.CancellationToken);
        Assert.False(emptyAsyncSuccess);
        Assert.Contains("Imported config file is empty.", emptyAsyncOutput, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExportDiagnosticBundleCoreAsync_CapturesConfigValidationBeforeAwaitingMediaCaptureAndHonorsCancellation()
    {
        var order = new List<string>();
        var mediaEngine = new MediaOverlayEngine(
            currentSnapshotOverride: async (_, _, cancellationToken) =>
            {
                order.Add("media-start");
                await Task.Yield();
                cancellationToken.ThrowIfCancellationRequested();
                order.Add("media-end");
                return new MediaOverlaySessionSnapshot(
                    GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                    "Track",
                    "Artist",
                    null,
                    "player.exe",
                    123);
            },
            snapshotsBySourceOverride: (_, _) => Task.FromResult(new Dictionary<string, MediaOverlaySessionSnapshot>()),
            sessionSnapshotsOverride: (_, _) => Task.FromResult(new List<MediaOverlaySessionSnapshot>()));

        using var fixture = new RuntimeFixture(
            nameof(ExportDiagnosticBundleCoreAsync_CapturesConfigValidationBeforeAwaitingMediaCaptureAndHonorsCancellation),
            new MediaOverlayCommandService(mediaEngine));
        fixture.CachedSettings = new Settings();
        fixture.DiagnosticsFactory = () =>
        {
            order.Add("config-validation");
            return new SettingsDiagnosticsResult([]);
        };

        string bundlePath = Path.Combine(fixture.Workspace.Root, "bundle.zip");
        var (success, output, export) = await fixture.Service.ExportDiagnosticBundleCoreAsync(
            bundlePath,
            allowAnyPath: true,
            CliDiagnosticsExportDetailLevel.Summary,
            includeSensitive: false,
            jsonOutput: true,
            TestContext.Current.CancellationToken);

        Assert.True(success, output);
        Assert.NotNull(export);
        int validationIndex = order.IndexOf("config-validation");
        int mediaStartIndex = order.IndexOf("media-start");
        Assert.True(validationIndex >= 0 && mediaStartIndex > validationIndex,
            $"Expected config validation before media capture, observed order: {string.Join(" -> ", order)}");

        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Service.ExportDiagnosticBundleCoreAsync(
            Path.Combine(fixture.Workspace.Root, "bundle-canceled.zip"),
            allowAnyPath: true,
            CliDiagnosticsExportDetailLevel.Summary,
            includeSensitive: false,
            jsonOutput: true,
            canceled.Token));
    }

    [Fact]
    public async Task WaitForDeviceAsync_HonorsShutdownTokenCancellation()
    {
        using var fixture = new RuntimeFixture(nameof(WaitForDeviceAsync_HonorsShutdownTokenCancellation));
        fixture.ShutdownCts.CancelAfter(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Service.WaitForDeviceAsync(
            "non-existent-device",
            timeoutMs: 10_000,
            outputOnly: true,
            inputOnly: false,
            jsonOutput: true,
            redactOutput: false,
            cancellationToken: TestContext.Current.CancellationToken));
    }
}
