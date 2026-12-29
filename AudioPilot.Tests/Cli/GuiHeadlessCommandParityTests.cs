using System.Reflection;
using System.Text.Json.Nodes;
using System.Windows.Threading;
using AudioPilot.Cli;
using AudioPilot.CliHost;
using AudioPilot.Coordinators;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using AudioPilot.Tests.TestDoubles;

namespace AudioPilot.Tests.Cli;

[Collection("AppDialogServiceIsolation")]
public sealed partial class GuiHeadlessCommandParityTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task GuiHide_DuringShowCooldownReportsWindowManagerResult(bool succeeded) => TestExecutionGuards.RunOnSharedStaAsync(async () =>
    {
        await using var scope = new ParityScope();
        scope.WindowManager.IsVisibleValue = true;
        scope.WindowManager.HideResult = succeeded;
        TestPrivateAccess.GetField<AppWindowStateCoordinator>(scope.Harness.ViewModel, "_windowState").MarkShown(DateTime.Now);
        CliExecutionResult result = await CliCommandExecutor.ExecuteAsync(new CliCommand { Action = CliAction.Hide }, scope.Gui);
        Assert.Equal(succeeded ? 0 : 7, result.ExitCode);
        Assert.Equal(1, scope.WindowManager.HideCalls);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task MissingDirectTargetHasSameFailureAndDoesNotChangeCycles(bool output) => TestExecutionGuards.RunOnSharedStaAsync(async () =>
    {
        await using var scope = new ParityScope();
        var command = new CliCommand
        {
            Action = output ? CliAction.SwitchOutputToDevice : CliAction.SwitchInputToDevice,
            Value = "[id]audiopilot-test-missing-40b34d52",
            JsonOutput = true,
            RedactOutput = true,
        };

        CliExecutionResult gui = await CliCommandExecutor.ExecuteAsync(command, scope.Gui);
        CliExecutionResult headless = await scope.Headless.ExecuteAsync(command);

        Assert.Equal(5, gui.ExitCode);
        Assert.Equal(headless, gui);
        Assert.Contains("device-not-found", gui.Output!);
        Assert.Empty(scope.Harness.ViewModel.OutputCycleDevices);
        Assert.Empty(scope.Harness.ViewModel.InputCycleDevices);
        Assert.Empty(scope.Harness.OverlayMessages);
    });

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public Task DeviceWaitTimeoutHasSameScopeAndResult(bool outputOnly, bool inputOnly) => TestExecutionGuards.RunOnSharedStaAsync(async () =>
    {
        await using var scope = new ParityScope();
        const string missing = "audiopilot-test-missing-40b34d52";
        (bool guiFound, string guiOutput) = await scope.Gui.WaitForDeviceAsync(missing, 0, outputOnly, inputOnly, true, true);
        (bool headlessFound, string headlessOutput) = await scope.Headless.WaitForDeviceAsync(missing, 0, outputOnly, inputOnly, true, true);

        Assert.False(guiFound);
        Assert.False(headlessFound);
        JsonObject guiData = JsonNode.Parse(guiOutput)!["data"]!.AsObject();
        JsonObject headlessData = JsonNode.Parse(headlessOutput)!["data"]!.AsObject();
        guiData.Remove("elapsedMs");
        headlessData.Remove("elapsedMs");
        Assert.True(JsonNode.DeepEquals(guiData, headlessData), $"GUI: {guiData}\nHeadless: {headlessData}");
        Assert.Equal("wait-device-timeout", guiData["diagCode"]!.GetValue<string>());
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task RoutineCheckIsReadOnlyAndReportsTheSameReadinessInBothHosts(bool all) => TestExecutionGuards.RunOnSharedStaAsync(async () =>
    {
        await using var scope = new ParityScope();
        var settings = scope.HeadlessSettings.LoadSettings();
        settings.Routines.Items.Add(new()
        {
            Id = "check",
            Name = "Private routine",
            OutputDeviceId = "audiopilot-test-missing-endpoint",
            RouteToApplication = true,
            TargetAppPath = @"C:\AudioPilotTestFixtures\AbsentExampleApp.exe",
        });
        scope.Harness.SettingsService.SaveSettings(settings);
        scope.Harness.SetCachedSettings(settings.Clone());
        scope.HeadlessSettings.SaveSettings(settings.Clone());
        byte[] guiBefore = File.ReadAllBytes(scope.GuiSettingsPath);
        byte[] headlessBefore = File.ReadAllBytes(scope.HeadlessSettingsPath);
        var command = new CliCommand { Action = CliAction.RoutineCheck, Key = all ? "--all" : "check", JsonOutput = true, RedactOutput = true };
        var gui = await CliCommandExecutor.ExecuteAsync(command, scope.Gui);
        var headless = await scope.Headless.ExecuteAsync(command);
        Assert.Equal(5, gui.ExitCode);
        Assert.Equal(gui.ExitCode, headless.ExitCode);
        JsonObject guiData = JsonNode.Parse(gui.Output!)!["data"]!.AsObject();
        JsonObject headlessData = JsonNode.Parse(headless.Output!)!["data"]!.AsObject();
        JsonObject guiCheck = all ? guiData["results"]![0]!.AsObject() : guiData;
        JsonObject headlessCheck = all ? headlessData["results"]![0]!.AsObject() : headlessData;
        guiCheck.Remove("checkedUtc");
        headlessCheck.Remove("checkedUtc");
        Assert.True(JsonNode.DeepEquals(guiData, headlessData));
        Assert.True(guiData["readOnly"]!.GetValue<bool>());
        Assert.Equal("waiting-for-app", guiCheck["routingState"]!.GetValue<string>());
        Assert.Equal(guiBefore, File.ReadAllBytes(scope.GuiSettingsPath));
        Assert.Equal(headlessBefore, File.ReadAllBytes(scope.HeadlessSettingsPath));
        Assert.Empty(scope.Harness.OverlayMessages);
        Assert.Empty(JsonNode.Parse(scope.Gui.GetDiagnosticsHistory(true, null, null, true))!["data"]!["entries"]!.AsArray());
        Assert.Empty(JsonNode.Parse(scope.Headless.GetDiagnosticsHistory(true, null, null, true))!["data"]!["entries"]!.AsArray());
    });

    [Fact]
    public Task ConfigFileValidationHasMatchingResultsAndDoesNotModifyEitherHost() => TestExecutionGuards.RunOnSharedStaAsync(async () =>
    {
        await using var scope = new ParityScope();
        byte[] guiBefore = File.ReadAllBytes(scope.GuiSettingsPath);
        byte[] headlessBefore = File.ReadAllBytes(scope.HeadlessSettingsPath);
        var command = new CliCommand { Action = CliAction.ConfigValidate, Key = scope.GuiSettingsPath, AllowAnyPath = true, JsonOutput = true, RedactOutput = true };
        var gui = await CliCommandExecutor.ExecuteAsync(command, scope.Gui);
        var headless = await scope.Headless.ExecuteAsync(command);
        Assert.Equal(0, gui.ExitCode);
        Assert.Equal(gui, headless);
        Assert.Equal(guiBefore, File.ReadAllBytes(scope.GuiSettingsPath));
        Assert.Equal(headlessBefore, File.ReadAllBytes(scope.HeadlessSettingsPath));
        Assert.Empty(scope.Harness.OverlayMessages);
    });

    [Fact]
    public Task DeviceWaitCancellationStopsBothRuntimesPromptly() => TestExecutionGuards.RunOnSharedStaAsync(async () =>
    {
        await using var scope = new ParityScope();
        Task<(bool Found, string Output)> gui = scope.Gui.WaitForDeviceAsync("audiopilot-test-missing-40b34d52", 30000, true, false, true, false);
        Task<(bool Found, string Output)> headless = scope.Headless.WaitForDeviceAsync("audiopilot-test-missing-40b34d52", 30000, true, false, true, false);
        Assert.False(gui.IsCompleted);
        Assert.False(headless.IsCompleted);

        scope.RequestCancellation.Cancel();
        scope.Headless.Dispose();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gui.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken));
        Assert.False((await headless.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken)).Found);
    });

    [Theory]
    [InlineData("preserve-audio-levels", "false", true)]
    [InlineData("preserve-audio-levels", "not-a-boolean", false)]
    [InlineData("keep-mute-state-when-switching", "false", true)]
    [InlineData("keep-mute-state-when-switching", "not-a-boolean", false)]
    [InlineData("not-a-config-key", "false", false)]
    public Task ConfigMutationMatchesAndPersistsOnlyValidChanges(string key, string value, bool expectedSuccess) => TestExecutionGuards.RunOnSharedStaAsync(async () =>
    {
        await using var scope = new ParityScope();
        string guiBefore = File.ReadAllText(scope.GuiSettingsPath);
        string headlessBefore = File.ReadAllText(scope.HeadlessSettingsPath);

        var gui = await scope.Gui.SetConfigAsync(key, value);
        var headless = await ((ICliCommandRuntime)scope.Headless).SetConfigAsync(key, value);

        Assert.Equal(expectedSuccess, gui.Updated);
        Assert.Equal(headless, gui);
        if (expectedSuccess)
        {
            Assert.True(CliConfigManager.TryGet(scope.Harness.SettingsService.LoadSettings(), key, out string savedGui, out _));
            Assert.True(CliConfigManager.TryGet(scope.HeadlessSettings.LoadSettings(), key, out string savedHeadless, out _));
            Assert.Equal("false", savedGui);
            Assert.Equal(savedGui, savedHeadless);
            Assert.False(key == "preserve-audio-levels" ? scope.Harness.ViewModel.PreserveAudioLevels : scope.Harness.ViewModel.KeepMuteStateWhenSwitching);
            Assert.Equal(scope.Headless.GetConfig(key), scope.Gui.GetConfig(key));
        }
        else
        {
            Assert.Equal(guiBefore, File.ReadAllText(scope.GuiSettingsPath));
            Assert.Equal(headlessBefore, File.ReadAllText(scope.HeadlessSettingsPath));
            Assert.True(scope.Harness.ViewModel.PreserveAudioLevels);
        }
    });

    [Fact]
    public Task CanceledGuiRequestCannotSwitchOrPersistSettings() => TestExecutionGuards.RunOnSharedStaAsync(async () =>
    {
        await using var scope = new ParityScope();
        string before = File.ReadAllText(scope.GuiSettingsPath);
        scope.RequestCancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scope.Gui.SetConfigAsync("preserve-audio-levels", "false"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scope.Gui.SwitchToDeviceAsync(new CliCommand
        {
            Action = CliAction.SwitchOutputToDevice,
            Value = "[id]audiopilot-test-missing-40b34d52",
        }));

        Assert.Equal(before, File.ReadAllText(scope.GuiSettingsPath));
        Assert.Empty(scope.Harness.OverlayMessages);
    });

    [Theory]
    [InlineData("config")]
    [InlineData("routine")]
    [InlineData("cycle")]
    public Task RequestCanceledWhileWriteIsQueuedCannotPersist(string operation) => TestExecutionGuards.RunOnSharedStaAsync(async () =>
    {
        await using var scope = new ParityScope();
        string before = File.ReadAllText(scope.GuiSettingsPath);
        SemaphoreSlim writeGate = TestPrivateAccess.GetField<SemaphoreSlim>(scope.Harness.ViewModel, "_settingsWriteSemaphore");
        await writeGate.WaitAsync(TestContext.Current.CancellationToken);
        Task pending;
        try
        {
            pending = operation switch
            {
                "config" => scope.Gui.SetConfigAsync("preserve-audio-levels", "false"),
                "routine" => scope.Gui.DeleteRoutineAsync("example", true, true),
                _ => scope.Gui.RemoveCycleDeviceAsync(true, "example", true, true),
            };
            Assert.False(pending.IsCompleted);
            scope.RequestCancellation.Cancel();
        }
        finally { writeGate.Release(); }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken));
        Assert.Equal(before, File.ReadAllText(scope.GuiSettingsPath));
        Assert.True(scope.Harness.ViewModel.PreserveAudioLevels);
    });

    [Theory]
    [InlineData("get", "output", "--device")]
    [InlineData("get", "input", "--device")]
    [InlineData("set", "output", "--device")]
    [InlineData("set", "input", "--device")]
    [InlineData("adjust", "output", "--device")]
    [InlineData("adjust", "input", "--device")]
    [InlineData("get", "output", "--device-id")]
    [InlineData("get", "input", "--device-id")]
    [InlineData("set", "output", "--device-id")]
    [InlineData("set", "input", "--device-id")]
    [InlineData("adjust", "output", "--device-id")]
    [InlineData("adjust", "input", "--device-id")]
    public Task MissingVolumeTargetHasMatchingDiagnosticsAndPrivacy(string operation, string target, string selector) => TestExecutionGuards.RunOnSharedStaAsync(async () =>
    {
        await using var scope = new ParityScope();
        const string missing = "audiopilot-test-missing-40b34d52";
        string[] arguments = operation == "get"
            ? ["volume", operation, target, selector, missing, "--json", "--redact"]
            : ["volume", operation, target, "5", selector, missing, "--json", "--redact"];
        Assert.True(CliCommand.TryParse(arguments, out CliCommand command, out string? error), error);
        string guiBefore = File.ReadAllText(scope.GuiSettingsPath);
        string headlessBefore = File.ReadAllText(scope.HeadlessSettingsPath);

        CliExecutionResult gui = await CliCommandExecutor.ExecuteAsync(command, scope.Gui);
        CliExecutionResult headless = await scope.Headless.ExecuteAsync(command);

        Assert.Equal(3, gui.ExitCode);
        Assert.Equal(headless.ExitCode, gui.ExitCode);
        JsonObject guiRoot = JsonNode.Parse(gui.Output!)!.AsObject();
        JsonObject headlessRoot = JsonNode.Parse(headless.Output!)!.AsObject();
        Assert.False(guiRoot["ok"]!.GetValue<bool>());
        Assert.False(headlessRoot["ok"]!.GetValue<bool>());
        Assert.False(string.IsNullOrWhiteSpace(guiRoot["error"]!["message"]!.GetValue<string>()));
        Assert.False(string.IsNullOrWhiteSpace(headlessRoot["error"]!["message"]!.GetValue<string>()));
        Assert.Equal($"volume-{operation}-failed", guiRoot["error"]!["code"]!.GetValue<string>());
        Assert.Equal(guiRoot["error"]!["code"]!.GetValue<string>(), headlessRoot["error"]!["code"]!.GetValue<string>());
        Assert.Equal(3, guiRoot["error"]!["exitCode"]!.GetValue<int>());
        Assert.Equal(3, headlessRoot["error"]!["exitCode"]!.GetValue<int>());
        Assert.True(JsonNode.DeepEquals(guiRoot["data"], headlessRoot["data"]), $"GUI: {guiRoot["data"]}\nHeadless: {headlessRoot["data"]}");
        Assert.DoesNotContain(missing, gui.Output!, StringComparison.Ordinal);
        Assert.DoesNotContain(missing, headless.Output!, StringComparison.Ordinal);
        Assert.Equal(guiBefore, File.ReadAllText(scope.GuiSettingsPath));
        Assert.Equal(headlessBefore, File.ReadAllText(scope.HeadlessSettingsPath));
        Assert.Empty(scope.Harness.OverlayMessages);
    });

    private sealed class ParityScope : IAsyncDisposable
    {
        private readonly LogLevel _originalLogLevel = Logger.Instance.MinimumLevel;
        private readonly Settings _originalPrivacySettings = new()
        {
            Diagnostics = new() { RedactLogContent = LogPrivacy.IsRedactionEnabled }
        };
        private readonly TestSettingsWorkspace _guiWorkspace = new(nameof(GuiHeadlessCommandParityTests) + "-gui");
        private readonly TestSettingsWorkspace _headlessWorkspace = new(nameof(GuiHeadlessCommandParityTests) + "-headless");
        public CancellationTokenSource RequestCancellation { get; } = new();
        public AppViewModelHarnessBuilder.AppViewModelInteractionHarness Harness { get; }
        public SettingsService HeadlessSettings { get; }
        public LocalHeadlessCommandRunner Headless { get; }
        public ICliCommandRuntime Gui { get; }
        public TestAppMainWindowManager WindowManager { get; } = new();
        public string GuiSettingsPath => Path.Combine(_guiWorkspace.PrimaryDir, "settings.json");
        public string HeadlessSettingsPath => Path.Combine(_headlessWorkspace.PrimaryDir, "settings.json");

        public ParityScope()
        {
            var settings = new Settings();
            settings.Hotkeys.App.ToggleAppVisibility = string.Empty;
            settings.DeviceSwitching.Output.HotkeysEnabled = false;
            settings.DeviceSwitching.Input.HotkeysEnabled = false;
            Harness = AppViewModelHarnessBuilder.CreateInteractionHarness(_guiWorkspace, Dispatcher.CurrentDispatcher,
                startupService: InMemoryStartupTaskStore.CreateStartupService(), allowBackgroundWork: true);
            Harness.SettingsService.SaveSettings(settings);
            Harness.SetCachedSettings(settings);
            HeadlessSettings = new SettingsService(_headlessWorkspace.PrimaryDir, _headlessWorkspace.FallbackDir);
            HeadlessSettings.SaveSettings(settings.Clone());
            Headless = new LocalHeadlessCommandRunner(new LocalHeadlessCommandRunner.RuntimeServiceFactories(
                CreateSettingsService: () => HeadlessSettings,
                CreateStartupService: InMemoryStartupTaskStore.CreateStartupService,
                CreateAudioService: () => new AudioDeviceService(new FakeInputListenPropertyWriter())));
            Type? runtime = typeof(App).GetNestedType("AppViewModelCliRuntime", BindingFlags.NonPublic);
            Assert.NotNull(runtime);
            Gui = (ICliCommandRuntime)Activator.CreateInstance(runtime, Harness.ViewModel, WindowManager, RequestCancellation.Token)!;
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                await Harness.ViewModel.CleanupAsync();
                Headless.Dispose();
                Harness.Dispose();
                RequestCancellation.Dispose();
                _guiWorkspace.Dispose();
                _headlessWorkspace.Dispose();
            }
            finally
            {
                LogPrivacy.ApplySettings(_originalPrivacySettings);
                Logger.Instance.MinimumLevel = _originalLogLevel;
            }
        }
    }
}
