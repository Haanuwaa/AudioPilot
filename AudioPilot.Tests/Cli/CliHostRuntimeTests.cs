using System.Text.Json;
using System.Text.Json.Nodes;
using AudioPilot.Cli;
using AudioPilot.CliHost;
using AudioPilot.Models;
using AudioPilot.Tests.TestDoubles;

namespace AudioPilot.Tests.Cli;

public sealed class CliHostRuntimeTests
{
    [Theory]
    [InlineData("media cycle")]
    [InlineData("media unpin")]
    [InlineData("media cycle --json")]
    [InlineData("media unpin --json --require-running")]
    [InlineData("browser status --json --redact")]
    [InlineData("media play-pause --require-running")]
    [InlineData("media seek forward --require-running")]
    [InlineData("media next --require-running")]
    [InlineData("media previous --require-running")]
    [InlineData("media play --json --require-running")]
    [InlineData("mute input off --json --require-running")]
    [InlineData("mute input --require-running --json")]
    [InlineData("mute output toggle --require-running --json")]
    [InlineData("media play --require-running --json")]
    [InlineData("volume set output 50 --require-running --json")]
    [InlineData("volume get input --device-id fixture --json --require-running --redact")]
    [InlineData("mute output toggle --require-running")]
    [InlineData("mute deafen --json")]
    [InlineData("mute deafen on")]
    [InlineData("mute deafen off")]
    [InlineData("target mute input on --json --redact")]
    [InlineData("mute deafen --json --REQUIRE-RUNNING")]
    [InlineData("mute deafen on --require-running")]
    [InlineData("mute deafen off --require-running")]
    [InlineData("volume adjust input +2 --json --require-running")]
    [InlineData("volume adjust output -2 --json --require-running")]
    [InlineData("volume set input 20 --device-id fixture --json --redact --require-running")]
    [InlineData("volume get output --require-running")]
    public void SessionCommandsNeverFallBackToHeadless(string command)
    {
        foreach (bool forwarded in new[] { false, true })
        {
            var instance = new FakeCliHostSingleInstance
            {
                TryAcquireResult = !forwarded,
                LastSignalExistingSucceededValue = forwarded,
                LastSignalExitCodeValue = 0,
            };
            using var output = new StringWriter();
            using var errors = new StringWriter();
            int result = CliHostRuntime.Execute(command.Split(' '), new(() => instance,
                () => throw new InvalidOperationException("Must not launch a headless runner."), () => false, output, errors));
            Assert.Equal(forwarded ? 0 : 3, result);
            Assert.DoesNotContain("--require-running", instance.ReceivedPayload, StringComparison.OrdinalIgnoreCase);
            if (!forwarded && command.Contains("--json", StringComparison.Ordinal))
                Assert.Equal("ui-host-unavailable", JsonNode.Parse(output.ToString())!["error"]!["code"]!.GetValue<string>());
            Assert.True(instance.Disposed);
        }
    }

    [Theory]
    [InlineData("mute input --require-running --json --require-running")]
    [InlineData("mute output off --require-running --require-running")]
    [InlineData("mute deafen toggle --redact --require-running")]
    [InlineData("volume set output 50 --device --require-running --json")]
    [InlineData("volume set output 50 --device-id --require-running fixture --json")]
    [InlineData("volume set output --require-running --json")]
    [InlineData("volume adjust input +2 --device --require-running")]
    public void InvalidGuardedCommandNeverReachesAnEndpoint(string command)
    {
        using var output = new StringWriter();
        int result = CliHostRuntime.Execute(command.Split(' '), new(
            () => throw new InvalidOperationException("Must not forward invalid commands."),
            () => throw new InvalidOperationException("Must not start a runner."), () => false, output, output));
        Assert.Equal(2, result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WindowParseErrorHonorsRedactionBeforeAnyCommandRuns(bool json)
    {
        string[] args = ["window", "set", " Office\r\nPrivateScreen ", "--redact"];
        var result = RunRuntime(json ? [.. args, "--json"] : args);
        Assert.Equal(2, result.ExitCode);
        string message = json ? JsonNode.Parse(result.StdOut)!["error"]!["message"]!.GetValue<string>() : result.StdErr;
        Assert.Contains("Unknown window option", message);
        Assert.DoesNotContain("PrivateScreen", message);
    }

    [Theory]
    [InlineData(false, false, "PrivateEndpoint-F5B31F", "--redact")]
    [InlineData(true, false, "PrivateEndpoint-F5B31F", "--redact")]
    [InlineData(false, true, "PrivateEndpoint-F5B31F", "--redact")]
    [InlineData(true, true, "PrivateEndpoint-F5B31F", "--redact")]
    [InlineData(true, true, "Private'Endpoint-F5B31F", " --ReDaCt ")]
    public void ParseErrorHonorsRedactionWithoutLosingTheReason(bool json, bool redact, string id, string redactionFlag)
    {
        List<string> args = ["cycle", "reorder", "output", id, id];
        if (json) args.Add("--json");
        if (redact) args.Add(redactionFlag);
        using var output = new StringWriter();
        using var errors = new StringWriter();
        int code = CliHostRuntime.Execute([.. args], new(
            () => throw new InvalidOperationException("Parse errors must not contact IPC."),
            () => throw new InvalidOperationException("Parse errors must not execute commands."), () => false, output, errors));
        Assert.Equal(2, code);
        if (json)
        {
            Assert.Empty(errors.ToString());
            JsonObject parsed = JsonNode.Parse(output.ToString())!.AsObject();
            Assert.False(parsed["ok"]!.GetValue<bool>());
            string message = parsed["error"]!["message"]!.GetValue<string>();
            Assert.Contains("Duplicate cycle reorder device id", message);
            if (redact) Assert.DoesNotContain(id, message, StringComparison.Ordinal);
            else Assert.Contains(id, message, StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(output.ToString());
            string message = errors.ToString();
            Assert.Contains("Duplicate cycle reorder device id", message);
            if (redact) Assert.DoesNotContain(id, message, StringComparison.Ordinal);
            else Assert.Contains(id, message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExitRequiresARunningGuiWithoutCreatingOrStoppingAHeadlessRunner(bool forwarded)
    {
        var instance = new FakeCliHostSingleInstance
        {
            TryAcquireResult = !forwarded,
            LastSignalExistingSucceededValue = forwarded,
            LastSignalExitCodeValue = 0,
            LastSignalOutputValue = CliOutputFormatter.FormatExitAccepted(true),
        };
        var output = new StringWriter();
        var errors = new StringWriter();
        int result = CliHostRuntime.Execute(["exit", "--json"], new(() => instance,
            () => throw new InvalidOperationException("Exit must never create or kill a headless runner."), () => false, output, errors));
        Assert.Equal(forwarded ? 0 : 3, result);
        Assert.Empty(errors.ToString());
        Assert.Contains(forwarded ? "shutdown-accepted" : "ui-host-unavailable", output.ToString());
        Assert.True(instance.Disposed);
    }

    [Theory]
    [InlineData("help")]
    [InlineData("--version")]
    [InlineData("completion", "powershell")]
    public void EarlyOutputFailureUsesDeliveryExitCodeWithoutStartingRuntime(params string[] args)
    {
        var error = new StringWriter();
        int code = CliHostProcessBoundary.Execute(args, error, () => CliHostRuntime.Execute(args, new(
            () => throw new InvalidOperationException("No runtime is required."),
            () => throw new InvalidOperationException("No runner is required."), () => false,
            new FailingOutputWriter(), error)));
        Assert.Equal(8, code);
        Assert.Contains("output-delivery-failed", error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("internal-error", error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, 3)]
    [InlineData(true, 3)]
    public void OutputFailurePreservesKnownExecutionOutcomeWithoutRetry(bool forwarded, int commandExitCode)
    {
        var instance = new FakeCliHostSingleInstance
        {
            TryAcquireResult = !forwarded,
            LastSignalExistingSucceededValue = forwarded,
            LastSignalExitCodeValue = commandExitCode,
            LastSignalOutputValue = "completed-result",
        };
        var runner = new FakeCliHeadlessRunner { Result = new(commandExitCode, "completed-result") };
        var error = new StringWriter();
        int exitCode = CliHostRuntime.Execute(["volume", "adjust", "output", "5", "--json"], new(
            () => instance, () => runner, () => false, new FailingOutputWriter(), error));
        Assert.Equal(8, exitCode);
        JsonObject parsed = JsonNode.Parse(error.ToString())!.AsObject();
        Assert.False(parsed["ok"]!.GetValue<bool>());
        Assert.True(parsed["data"]!["executionCompleted"]!.GetValue<bool>());
        Assert.Equal(commandExitCode, parsed["data"]!["commandExitCode"]!.GetValue<int>());
        Assert.Equal("output-delivery-failed", parsed["error"]!["code"]!.GetValue<string>());
        Assert.Equal(8, parsed["error"]!["exitCode"]!.GetValue<int>());
        Assert.Equal(!forwarded, runner.ReceivedCommand != null);
        Assert.True(instance.Disposed);
        Assert.Equal(!forwarded, runner.Disposed);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(3, false)]
    [InlineData(0, true)]
    public void CleanupFailureDoesNotReplaceACompletedResult(int commandExitCode, bool forwarded)
    {
        var instance = new FakeCliHostSingleInstance
        {
            TryAcquireResult = !forwarded,
            LastSignalExistingSucceededValue = forwarded,
            LastSignalExitCodeValue = commandExitCode,
            LastSignalOutputValue = "completed-result",
            DisposeException = new InvalidOperationException("cleanup"),
        };
        var runner = new FakeCliHeadlessRunner { Result = new(commandExitCode, "completed-result"), DisposeException = new IOException("cleanup") };
        RuntimeResult result = RunRuntime(["status", "--json"], instance, runner);
        Assert.Equal(commandExitCode, result.ExitCode);
        Assert.Contains("completed-result", result.StdOut);
        Assert.Empty(result.StdErr);
        Assert.True(instance.Disposed);
        Assert.Equal(!forwarded, runner.Disposed);
    }

    [Fact]
    public void MissingExportValueProducesJsonUsageErrorBeforeExecution()
    {
        var runner = new FakeCliHeadlessRunner();
        RuntimeResult result = RunRuntime(["config", "export", "--json"], headlessRunner: runner);
        Assert.Equal(2, result.ExitCode);
        Assert.Empty(result.StdErr);
        JsonObject parsed = JsonNode.Parse(result.StdOut)!.AsObject();
        Assert.False(parsed["ok"]!.GetValue<bool>());
        Assert.Equal("invalid-usage", parsed["error"]!["code"]!.GetValue<string>());
        Assert.Null(runner.ReceivedCommand);
    }

    [Fact]
    public void BrokenErrorStreamStillReportsDeliveryFailureThroughExitCode()
    {
        var instance = new FakeCliHostSingleInstance
        {
            TryAcquireResult = false,
            LastSignalExistingSucceededValue = true,
            LastSignalExitCodeValue = 7,
            LastSignalErrorCodeValue = "forwarded-runtime-failed",
        };
        var output = new StringWriter();
        int exitCode = CliHostRuntime.Execute(["status"], new(
            () => instance, () => throw new InvalidOperationException("Must not execute twice."), () => false, output, new FailingOutputWriter()));
        Assert.Equal(8, exitCode);
        Assert.Empty(output.ToString());
        Assert.True(instance.Disposed);
    }

    [Fact]
    public void CleanupFailurePreservesTheOriginalExecutionError()
    {
        var runner = new FakeCliHeadlessRunner
        {
            ExceptionToThrow = new UnauthorizedAccessException("execution"),
            DisposeException = new IOException("cleanup"),
        };
        var result = RunRuntime(["status", "--json"], headlessRunner: runner);
        Assert.Equal(7, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal("headless-access-denied", JsonNode.Parse(result.StdOut)!["error"]!["code"]!.GetValue<string>());
        Assert.True(runner.Disposed);
    }

    private sealed class FailingOutputWriter : StringWriter
    {
        public override void WriteLine(string? value) => throw new IOException("broken pipe");
    }

    [Fact]
    public void ProcessBoundary_UnexpectedFailure_ReturnsStablePrivacySafeTextError()
    {
        const string sensitiveDetails = @"C:\Users\ExampleUser\secret.json";
        var error = new StringWriter();
        var metadata = new List<string>();

        int exitCode = CliHostProcessBoundary.Execute(
            ["status"],
            error,
            () => throw new InvalidOperationException(sensitiveDetails),
            metadata.Add);

        Assert.Equal(CliHostProcessBoundary.UnexpectedFailureExitCode, exitCode);
        Assert.Contains("[diag-code:internal-error]", error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(sensitiveDetails, error.ToString(), StringComparison.Ordinal);
        string loggedMetadata = Assert.Single(metadata);
        Assert.Contains("exceptionType=InvalidOperationException", loggedMetadata, StringComparison.Ordinal);
        Assert.DoesNotContain(sensitiveDetails, loggedMetadata, StringComparison.Ordinal);
    }

    [Fact]
    public void ProcessBoundary_UnexpectedFailure_PassesExceptionToStructuredFailureLogger()
    {
        var error = new StringWriter();
        string? capturedMetadata = null;
        Exception? capturedException = null;

        int exitCode = CliHostProcessBoundary.Execute(
            ["status"],
            error,
            static () => throw new InvalidOperationException("boom"),
            logFailureMetadata: null,
            standardOutput: null,
            logFailure: (metadata, ex) =>
            {
                capturedMetadata = metadata;
                capturedException = ex;
            });

        Assert.Equal(CliHostProcessBoundary.UnexpectedFailureExitCode, exitCode);
        Assert.NotNull(capturedMetadata);
        Assert.Contains("exceptionType=InvalidOperationException", capturedMetadata, StringComparison.Ordinal);
        Assert.IsType<InvalidOperationException>(capturedException);
    }

    [Fact]
    public void ProcessBoundary_UnexpectedFailure_PreservesJsonErrorContract()
    {
        var output = new StringWriter();
        var error = new StringWriter();

        int exitCode = CliHostProcessBoundary.Execute(
            ["status", "--json"],
            error,
            static () => throw new FormatException("sensitive parser input"),
            standardOutput: output);

        Assert.Equal(CliHostProcessBoundary.UnexpectedFailureExitCode, exitCode);
        Assert.Empty(error.ToString());
        JsonObject parsed = JsonNode.Parse(output.ToString())!.AsObject();
        Assert.False(parsed["ok"]?.GetValue<bool>());
        Assert.Equal("internal-error", parsed["error"]?["code"]?.GetValue<string>());
        Assert.Equal(CliHostProcessBoundary.UnexpectedFailureExitCode, parsed["error"]?["exitCode"]?.GetValue<int>());
        Assert.DoesNotContain("sensitive parser input", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void CliHost_CompletionPowerShell_WritesScriptToStdOut()
    {
        var singleInstance = new FakeCliHostSingleInstance();

        RuntimeResult result = RunRuntime(["completion", "powershell"], singleInstance: singleInstance);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Register-ArgumentCompleter -Native", result.StdOut, StringComparison.Ordinal);
        Assert.True(string.IsNullOrWhiteSpace(result.StdErr));
        Assert.Null(singleInstance.ReceivedPayload);
    }

    [Fact]
    public void CliHost_CompletionBash_WritesScriptToStdOut()
    {
        RuntimeResult result = RunRuntime(["completion", "bash"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("complete -F _audiopilot_complete AudioPilot.Cli.exe audio-pilot", result.StdOut, StringComparison.Ordinal);
        Assert.True(string.IsNullOrWhiteSpace(result.StdErr));
    }

    [Theory]
    [InlineData("version")]
    [InlineData("--version")]
    public void CliHost_VersionShowsThreePartReleaseNumber(string argument)
    {
        RuntimeResult result = RunRuntime([argument]);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal($"AudioPilot {typeof(CliHostRuntime).Assembly.GetName().Version!.ToString(3)}", result.StdOut.Trim());
        Assert.True(string.IsNullOrWhiteSpace(result.StdErr));
    }

    [Fact]
    public void CliHost_HelpVersionAndCompletion_DoNotCreateHeadlessRunner()
    {
        int headlessRunnerCreations = 0;
        var dependencies = new CliHostRuntimeDependencies(
            () => new FakeCliHostSingleInstance(),
            () =>
            {
                headlessRunnerCreations++;
                return new FakeCliHeadlessRunner();
            },
            () => false,
            new StringWriter(),
            new StringWriter());

        Assert.Equal(0, CliHostRuntime.Execute(["help"], dependencies));
        Assert.Equal(0, CliHostRuntime.Execute(["version"], dependencies));
        Assert.Equal(0, CliHostRuntime.Execute(["completion", "powershell"], dependencies));
        Assert.Equal(0, headlessRunnerCreations);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CliHost_ConfigListWritesSupportedKeysWithoutContactingRuntime(bool json)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var dependencies = new CliHostRuntimeDependencies(
            () => throw new InvalidOperationException("Static config metadata does not require instance ownership."),
            () => throw new InvalidOperationException("Static config metadata does not require a headless runner."),
            () => false, stdout, stderr);

        int exit = CliHostRuntime.Execute(json ? ["config", "list", "--json"] : ["config", "list"], dependencies);

        Assert.Equal(0, exit);
        Assert.Equal(CliOutputFormatter.FormatSupportedKeyList("config", CliConfigManager.GetKnownKeys(), json) + stdout.NewLine,
            stdout.ToString());
        Assert.Empty(stderr.ToString());
    }

    [Fact]
    public void CliHost_HelpTopic_WritesTopicHelpToStdOut()
    {
        RuntimeResult result = RunRuntime(["help", "diagnostics"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("AudioPilot CLI - diagnostics", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("AudioPilot.Cli.exe diagnostics export-logs", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("AudioPilot.Cli.exe diagnostics reset-per-app-audio", result.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("AudioPilot.Cli.exe routine list", result.StdOut, StringComparison.Ordinal);
        Assert.True(string.IsNullOrWhiteSpace(result.StdErr));
    }

    [Fact]
    public void CliHost_NewHelpTopicAlias_WritesTopicHelpToStdOut()
    {
        RuntimeResult result = RunRuntime(["volume", "help"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("AudioPilot CLI - volume", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("AudioPilot.Cli.exe volume get output|input", result.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("AudioPilot.Cli.exe routine list", result.StdOut, StringComparison.Ordinal);
        Assert.True(string.IsNullOrWhiteSpace(result.StdErr));
    }

    [Fact]
    public void CliHost_SwitchHelp_WritesExactUnsupportedFlagGuidance()
    {
        RuntimeResult result = RunRuntime(["help", "switch"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Input switching supports --reverse, --dry-run, and --require-current, but not --mute-input, --mute-output, or --deafen.", string.Join(' ', result.StdOut.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), StringComparison.Ordinal);
        Assert.True(string.IsNullOrWhiteSpace(result.StdErr));
    }

    [Fact]
    public void CliHost_CycleAndWaitHelp_WritesValidationScopeNotes()
    {
        RuntimeResult cycleResult = RunRuntime(["help", "cycle"]);
        RuntimeResult waitResult = RunRuntime(["help", "wait"]);

        Assert.Equal(0, cycleResult.ExitCode);
        Assert.Contains("cycle reorder expects the full current cycle device list in the new order; the parser rejects blank or duplicate ids, and execution verifies the configured cycle membership.", string.Join(' ', cycleResult.StdOut.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), StringComparison.Ordinal);
        Assert.True(string.IsNullOrWhiteSpace(cycleResult.StdErr));

        Assert.Equal(0, waitResult.ExitCode);
        Assert.Contains("Use --output or --input to scope the wait to one device class; the parser rejects passing both flags together, and omitting both lets either class satisfy the wait.", string.Join(' ', waitResult.StdOut.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), StringComparison.Ordinal);
        Assert.True(string.IsNullOrWhiteSpace(waitResult.StdErr));
    }

    [Fact]
    public async Task CliHost_ForwardsToRunningInstance_AndReturnsForwardedExitCodeAndOutput()
    {
        var singleInstance = new FakeCliHostSingleInstance
        {
            TryAcquireResult = false,
            LastSignalExistingSucceededValue = true,
            LastSignalExitCodeValue = 5,
            LastSignalOutputValue = "forwarded-precondition",
        };

        RuntimeResult result = RunRuntime(["status"], singleInstance: singleInstance);

        Assert.Equal(5, result.ExitCode);
        Assert.True(string.IsNullOrWhiteSpace(result.StdOut));
        Assert.Contains("forwarded-precondition", result.StdErr, StringComparison.OrdinalIgnoreCase);

        string payload = Assert.IsType<string>(singleInstance.ReceivedPayload);
        Assert.StartsWith("{", payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CliHost_ForwardsRoutineRun_ToRunningInstance()
    {
        var singleInstance = new FakeCliHostSingleInstance
        {
            TryAcquireResult = false,
            LastSignalExistingSucceededValue = true,
            LastSignalExitCodeValue = 0,
            LastSignalOutputValue = "forwarded-routine-ok",
        };

        RuntimeResult result = RunRuntime(["routine", "run", "Desk", "--json"], singleInstance: singleInstance);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("forwarded-routine-ok", result.StdOut, StringComparison.OrdinalIgnoreCase);

        string payload = Assert.IsType<string>(singleInstance.ReceivedPayload);
        Assert.True(CliCommand.TryFromPipePayload(payload, out CliCommand? command));
        Assert.Equal(CliAction.RoutineRun, command.Action);
        Assert.True(command.JsonOutput);
        Assert.Equal("Desk", command.Key);
    }

    [Fact]
    public void CliHost_ForwardedInvalidPayloadMessage_IsSurfaced()
    {
        var singleInstance = new FakeCliHostSingleInstance
        {
            TryAcquireResult = false,
            LastSignalExistingSucceededValue = true,
            LastSignalExitCodeValue = 6,
            LastSignalErrorCodeValue = "forwarded-protocol-mismatch",
            LastSignalErrorMessageValue = "The running AudioPilot instance uses an incompatible CLI forwarding protocol.",
            LastSignalProtocolVersionValue = 1,
        };

        RuntimeResult result = RunRuntime(["status"], singleInstance: singleInstance);

        Assert.Equal(6, result.ExitCode);
        Assert.Contains("incompatible CLI forwarding protocol", result.StdErr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CliHost_ForwardsRoutineRunJsonPayload_ToRunningInstance()
    {
        var routine = new AudioRoutine
        {
            Id = "routine-discord",
            Name = "Discord",
            Enabled = true,
            OutputDeviceId = "out-2",
            OutputDeviceName = "Headset",
            TriggerKind = RoutineTriggerKind.SteamBigPicture,
            RestorePreviousAudioOnDeactivate = true,
            ShowInTrayMenu = true,
        };

        string forwardedJson = CliOutputFormatter.FormatRoutineRunResult(routine, "Headset", null, jsonOutput: true);
        var singleInstance = new FakeCliHostSingleInstance
        {
            TryAcquireResult = false,
            LastSignalExistingSucceededValue = true,
            LastSignalExitCodeValue = 0,
            LastSignalOutputValue = forwardedJson,
        };

        RuntimeResult result = RunRuntime(["routine", "run", "Discord", "--json"], singleInstance: singleInstance);

        Assert.Equal(0, result.ExitCode);
        Assert.False(string.IsNullOrWhiteSpace(result.StdOut));

        JsonObject parsed = JsonNode.Parse(result.StdOut)!.AsObject();
        Assert.Equal(CliOutputFormatter.JsonSchemaVersion, parsed["schemaVersion"]?.GetValue<string>());
        JsonNode data = Assert.IsType<JsonObject>(parsed["data"]);
        Assert.Equal("routine-discord", data["id"]?.GetValue<string>());
        Assert.Equal("Steam Big Picture", data["triggerMode"]?.GetValue<string>());
        Assert.False(data["usesApplicationTrigger"]?.GetValue<bool>());
        Assert.Equal(string.Empty, data["triggerAppPath"]?.GetValue<string>());
        Assert.True(data["restorePreviousAudioOnDeactivate"]?.GetValue<bool>());
        Assert.False(data["routeToApplication"]?.GetValue<bool>());
        Assert.True(data["showInTrayMenu"]?.GetValue<bool>());
        Assert.Equal("Steam Big Picture | Restore on exit | Tray menu", data["triggerSummary"]?.GetValue<string>());
        AssertRoutineTimingFieldsOmitted((JsonObject)data);
        Assert.Equal("Headset", data["appliedOutputDeviceName"]?.GetValue<string>());

        string payload = Assert.IsType<string>(singleInstance.ReceivedPayload);
        Assert.True(CliCommand.TryFromPipePayload(payload, out CliCommand? command));
        Assert.Equal(CliAction.RoutineRun, command.Action);
        Assert.True(command.JsonOutput);
        Assert.Equal("Discord", command.Key);
    }

    private static void AssertRoutineTimingFieldsOmitted(JsonObject data)
    {
        Assert.False(data.ContainsKey("executionDelayMs"));
        Assert.False(data.ContainsKey("cooldownSeconds"));
        Assert.False(data.ContainsKey("triggerAppStableForMs"));
        Assert.False(data.ContainsKey("timingPreset"));
        Assert.False(data.ContainsKey("timingSummary"));
    }

    [Fact]
    public void CliHost_ForwardsDiagnosticsHistory_ToRunningInstance()
    {
        var singleInstance = new FakeCliHostSingleInstance
        {
            TryAcquireResult = false,
            LastSignalExistingSucceededValue = true,
            LastSignalExitCodeValue = 0,
            LastSignalOutputValue = "forwarded-history-ok",
        };

        RuntimeResult result = RunRuntime(["diagnostics", "history", "--limit", "7", "--type", "switch", "--json", "--redact"], singleInstance: singleInstance);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("forwarded-history-ok", result.StdOut, StringComparison.OrdinalIgnoreCase);

        string payload = Assert.IsType<string>(singleInstance.ReceivedPayload);
        Assert.True(CliCommand.TryFromPipePayload(payload, out CliCommand? command));
        Assert.Equal(CliAction.DiagnosticsHistory, command.Action);
        Assert.True(command.JsonOutput);
        Assert.True(command.RedactOutput);
        Assert.Equal(7, command.Limit);
        Assert.Equal("switch", command.Key);
    }

    [Fact]
    public void CliHost_ForwardsDiagnosticsHistoryDetail_ToRunningInstance()
    {
        string forwardedJson = CliOutputFormatter.FormatExecutionHistoryDetail(
            new ExecutionHistoryEntry(
                OpId: "op-forwarded-1",
                TimestampUtc: new DateTimeOffset(2026, 3, 21, 12, 0, 0, TimeSpan.Zero),
                Kind: ExecutionHistoryKind.Mute,
                Source: "cli",
                Action: "mute-input-on",
                Success: true,
                Skipped: false,
                Summary: "Microphone mute enabled.",
                Target: "mic",
                Enabled: true),
            jsonOutput: true);

        var singleInstance = new FakeCliHostSingleInstance
        {
            TryAcquireResult = false,
            LastSignalExistingSucceededValue = true,
            LastSignalExitCodeValue = 0,
            LastSignalOutputValue = forwardedJson,
        };

        RuntimeResult result = RunRuntime(["diagnostics", "history-detail", "op-forwarded-1", "--json", "--redact"], singleInstance: singleInstance);

        Assert.Equal(0, result.ExitCode);
        JsonObject parsed = JsonNode.Parse(result.StdOut)!.AsObject();
        Assert.Equal(CliOutputFormatter.JsonSchemaVersion, parsed["schemaVersion"]?.GetValue<string>());
        Assert.Equal("op-forwarded-1", parsed["data"]?["opId"]?.GetValue<string>());
        Assert.Equal("mute-input-on", parsed["data"]?["action"]?.GetValue<string>());

        string payload = Assert.IsType<string>(singleInstance.ReceivedPayload);
        Assert.True(CliCommand.TryFromPipePayload(payload, out CliCommand? command));
        Assert.Equal(CliAction.DiagnosticsHistoryDetail, command.Action);
        Assert.True(command.JsonOutput);
        Assert.True(command.RedactOutput);
        Assert.Equal("op-forwarded-1", command.Key);
    }

    [Fact]
    public async Task CliHost_ShowWithoutUiHost_ReturnsUiHostUnavailableExitCode()
    {
        RuntimeResult result = RunRuntime(["show"]);

        Assert.Equal(3, result.ExitCode);
        Assert.Contains("[diag-code:ui-host-unavailable]", result.StdErr, StringComparison.Ordinal);
        Assert.Contains("No running UI host instance is available", result.StdErr, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("routine pause 30", CliAction.RoutinePause, "30", null)]
    [InlineData("routine pause", CliAction.RoutinePause, null, null)]
    [InlineData("routine resume", CliAction.RoutineResume, null, null)]
    [InlineData("audio explain", CliAction.AudioExplain, null, null)]
    [InlineData("app explain --pid 347", CliAction.AppExplain, null, "pid:347")]
    public void CommandsRequiringLiveStateForwardTheRequest(string input, CliAction action, string? value, string? key)
    {
        string[] args = (input + " --json --redact").Split(' ');
        var runner = new FakeCliHeadlessRunner();
        var unavailable = RunRuntime(args, headlessRunner: runner);
        Assert.Equal(3, unavailable.ExitCode);
        Assert.Null(runner.ReceivedCommand);
        Assert.Empty(unavailable.StdErr);
        Assert.Contains("ui-host-unavailable", unavailable.StdOut, StringComparison.Ordinal);
        var host = new FakeCliHostSingleInstance
        {
            TryAcquireResult = false,
            LastSignalExistingSucceededValue = true,
            LastSignalExitCodeValue = 0,
            LastSignalOutputValue = "state",
        };
        var result = RunRuntime(args, singleInstance: host, headlessRunner: runner);
        Assert.Equal(0, result.ExitCode);
        Assert.Null(runner.ReceivedCommand);
        Assert.True(CliCommand.TryFromPipePayload(host.ReceivedPayload!, out var command));
        Assert.Equal(action, command.Action);
        Assert.Equal(value, command.Value);
        Assert.Equal(key, command.Key);
        if (action is CliAction.AppExplain or CliAction.AudioExplain) Assert.False(CliHostRuntime.RequiresMutationLease(command));
        Assert.True(command.JsonOutput);
        Assert.True(command.RedactOutput);
    }

    [Theory]
    [InlineData("set", "hotplug-refresh-debounce-ms", CliAction.RuntimeSet)]
    [InlineData("reset", "auto-save-debounce-ms", CliAction.RuntimeReset)]
    [InlineData("reset", "all", CliAction.RuntimeReset)]
    public void CliHost_RuntimeMutation_RequiresLiveHostAndPreservesForwardedFlags(string verb, string key, CliAction action)
    {
        string[] args = verb == "set" ? ["runtime", verb, key, "400", "--json", "--redact"]
            : ["runtime", verb, key, "--json", "--redact"];
        var runner = new FakeCliHeadlessRunner();
        RuntimeResult unavailable = RunRuntime(args, headlessRunner: runner);
        Assert.Equal(3, unavailable.ExitCode);
        Assert.Null(runner.ReceivedCommand);
        Assert.Empty(unavailable.StdErr);
        JsonObject error = JsonNode.Parse(unavailable.StdOut)!.AsObject();
        Assert.False(error["ok"]?.GetValue<bool>());
        Assert.Equal("ui-host-unavailable", error["error"]?["code"]?.GetValue<string>());
        Assert.Contains("config set", unavailable.StdOut, StringComparison.Ordinal);

        var host = new FakeCliHostSingleInstance
        {
            TryAcquireResult = false,
            LastSignalExistingSucceededValue = true,
            LastSignalExitCodeValue = 0,
            LastSignalOutputValue = "forwarded-result",
        };
        RuntimeResult forwarded = RunRuntime(args, singleInstance: host, headlessRunner: runner);
        Assert.Equal(0, forwarded.ExitCode);
        Assert.Contains("forwarded-result", forwarded.StdOut, StringComparison.Ordinal);
        Assert.Null(runner.ReceivedCommand);
        Assert.True(CliCommand.TryFromPipePayload(host.ReceivedPayload!, out CliCommand? command));
        Assert.Equal(action, command.Action);
        Assert.Equal(key, command.Key);
        Assert.Equal(verb == "set" ? "400" : null, command.Value);
        Assert.True(command.JsonOutput);
        Assert.True(command.RedactOutput);
    }

    [Fact]
    public async Task CliHost_ForwardingFailure_ReturnsExitCodeFour()
    {
        var singleInstance = new FakeCliHostSingleInstance
        {
            TryAcquireResult = false,
            LastSignalExistingSucceededValue = false,
            LastSignalFailureKindValue = SingleInstanceSignalFailureKind.None,
        };

        RuntimeResult result = RunRuntime(["status"], singleInstance: singleInstance);

        Assert.Equal(4, result.ExitCode);
        Assert.Contains("[diag-code:forwarding-failed]", result.StdErr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CliHost_ForwardingFailureJson_WritesJsonErrorEnvelope()
    {
        var singleInstance = new FakeCliHostSingleInstance
        {
            TryAcquireResult = false,
            LastSignalExistingSucceededValue = false,
            LastSignalFailureKindValue = SingleInstanceSignalFailureKind.None,
        };

        RuntimeResult result = RunRuntime(["status", "--json"], singleInstance: singleInstance);

        Assert.Equal(4, result.ExitCode);
        Assert.True(string.IsNullOrWhiteSpace(result.StdErr));

        JsonObject parsed = JsonNode.Parse(result.StdOut)!.AsObject();
        Assert.False(parsed["ok"]?.GetValue<bool>());
        Assert.Equal("forwarding-failed", parsed["error"]?["code"]?.GetValue<string>());
        Assert.Equal(4, parsed["error"]?["exitCode"]?.GetValue<int>());
    }

    [Fact]
    public void CliHost_UnresponsiveUiHost_ReturnsDistinctDiagnostics()
    {
        var singleInstance = new FakeCliHostSingleInstance
        {
            TryAcquireResult = false,
            LastSignalExistingSucceededValue = false,
            LastSignalFailureKindValue = SingleInstanceSignalFailureKind.ConnectionFailed,
        };

        RuntimeResult result = RunRuntime(["status"], singleInstance: singleInstance);

        Assert.Equal(4, result.ExitCode);
        Assert.Contains("[diag-code:ui-host-unresponsive]", result.StdErr, StringComparison.Ordinal);
        Assert.Contains("not responding", result.StdErr, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CliHost_TransientConnectionFailure_RetriesAndRecovers(bool acquireOnRetry)
    {
        var singleInstance = new RetryingCliHostSingleInstance(acquireOnRetry);
        RuntimeResult result = RunRuntime(
            ["status"],
            singleInstance: singleInstance,
            connectionRetryTimeoutMs: 500,
            connectionRetryDelayMs: 5);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(2, singleInstance.Attempts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CliHost_UncertainSubmission_ReportsUnknownOutcomeWithoutHeadlessRetry(bool json)
    {
        var singleInstance = new FakeCliHostSingleInstance
        {
            TryAcquireResult = false,
            LastSignalExistingSucceededValue = false,
            LastSignalFailureKindValue = SingleInstanceSignalFailureKind.OutcomeUnknown,
        };
        var headlessRunner = new FakeCliHeadlessRunner
        {
            ExceptionToThrow = new InvalidOperationException("An uncertain submission must not be retried locally.")
        };
        RuntimeResult result = RunRuntime(json ? ["status", "--json"] : ["status"], singleInstance: singleInstance, headlessRunner: headlessRunner);

        Assert.Equal(4, result.ExitCode);
        if (json)
        {
            Assert.True(string.IsNullOrWhiteSpace(result.StdErr));
            JsonObject parsed = JsonNode.Parse(result.StdOut)!.AsObject();
            Assert.False(parsed["ok"]?.GetValue<bool>());
            Assert.Equal("ui-host-outcome-unknown", parsed["error"]?["code"]?.GetValue<string>());
        }
        else
        {
            Assert.True(string.IsNullOrWhiteSpace(result.StdOut));
            Assert.Contains("[diag-code:ui-host-outcome-unknown]", result.StdErr, StringComparison.Ordinal);
            Assert.Contains("check current state before retrying", result.StdErr, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [InlineData((int)SingleInstanceSignalFailureKind.InvalidResponse, "ui-host-invalid-response")]
    [InlineData((int)SingleInstanceSignalFailureKind.RequestTooLarge, "forwarded-request-too-large")]
    [InlineData((int)SingleInstanceSignalFailureKind.SessionVerificationFailed, "ui-host-session-unverified")]
    public void CliHost_ForwardingFailuresReturnDistinctDiagnostics(int failure, string expectedCode)
    {
        var singleInstance = new FakeCliHostSingleInstance
        {
            TryAcquireResult = false,
            LastSignalExistingSucceededValue = false,
            LastSignalFailureKindValue = (SingleInstanceSignalFailureKind)failure,
        };

        RuntimeResult result = RunRuntime(["status", "--json"], singleInstance: singleInstance);

        Assert.Equal(4, result.ExitCode);
        Assert.True(string.IsNullOrWhiteSpace(result.StdErr));
        JsonObject parsed = JsonNode.Parse(result.StdOut)!.AsObject();
        Assert.False(parsed["ok"]?.GetValue<bool>());
        Assert.Equal(expectedCode, parsed["error"]?["code"]?.GetValue<string>());
        Assert.Equal(4, parsed["error"]?["exitCode"]?.GetValue<int>());
    }

    [Fact]
    public async Task CliHost_HeadlessRuntimeFailure_ReturnsExitCodeThree()
    {
        RuntimeResult result = RunRuntime(["status"], forceHeadlessFailure: true);

        Assert.Equal(7, result.ExitCode);
        Assert.Contains("[diag-code:headless-runtime-failed]", result.StdErr, StringComparison.Ordinal);
        Assert.Contains("Headless command execution failed for 'Status'.", result.StdErr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CliHost_HeadlessRunnerExceptionJson_WritesJsonErrorEnvelope()
    {
        var headlessRunner = new FakeCliHeadlessRunner
        {
            ExceptionToThrow = new InvalidOperationException("boom")
        };

        RuntimeResult result = RunRuntime(["status", "--json"], headlessRunner: headlessRunner);

        Assert.Equal(7, result.ExitCode);
        Assert.True(string.IsNullOrWhiteSpace(result.StdErr));

        JsonObject parsed = JsonNode.Parse(result.StdOut)!.AsObject();
        Assert.False(parsed["ok"]?.GetValue<bool>());
        Assert.Equal("headless-runtime-failed", parsed["error"]?["code"]?.GetValue<string>());
        Assert.Equal(7, parsed["error"]?["exitCode"]?.GetValue<int>());
    }

    [Fact]
    public void CliHost_HeadlessRunnerIOException_UsesMappedDiagnostics()
    {
        var headlessRunner = new FakeCliHeadlessRunner
        {
            ExceptionToThrow = new IOException("disk full")
        };

        RuntimeResult result = RunRuntime(["status"], headlessRunner: headlessRunner);

        Assert.Equal(7, result.ExitCode);
        Assert.Contains("[diag-code:headless-io-failed]", result.StdErr, StringComparison.Ordinal);
        Assert.Contains("reading or writing required files", result.StdErr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CliHost_HeadlessRunnerIOExceptionJson_UsesMappedDiagnostics()
    {
        var headlessRunner = new FakeCliHeadlessRunner
        {
            ExceptionToThrow = new IOException("disk full")
        };

        RuntimeResult result = RunRuntime(["status", "--json"], headlessRunner: headlessRunner);

        Assert.Equal(7, result.ExitCode);
        Assert.True(string.IsNullOrWhiteSpace(result.StdErr));
        JsonObject parsed = JsonNode.Parse(result.StdOut)!.AsObject();
        Assert.False(parsed["ok"]?.GetValue<bool>());
        Assert.Equal("headless-io-failed", parsed["error"]?["code"]?.GetValue<string>());
        Assert.Equal(7, parsed["error"]?["exitCode"]?.GetValue<int>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CliHost_ForwardedHandlerFailure_PreservesErrorOutputContract(bool jsonOutput)
    {
        string scope = Guid.NewGuid().ToString("N");
        string mutexName = $"AudioPilot.Tests.Mutex.{scope}";
        string pipeName = $"AudioPilot.Tests.Pipe.{scope}";
        await using var owner = new SingleInstanceHelper(mutexName, pipeName);
        owner.CommandRequested += static (_, _) => throw new InvalidOperationException("handler failed");
        Assert.True(owner.TryAcquire());
        await owner.ActivationListenerReadyForTests;
        using var client = new SingleInstanceHelperAdapter(new SingleInstanceHelper(mutexName, pipeName));

        RuntimeResult result = RunRuntime(jsonOutput ? ["status", "--json"] : ["status"], singleInstance: client);

        Assert.Equal(7, result.ExitCode);
        if (jsonOutput)
        {
            Assert.True(string.IsNullOrWhiteSpace(result.StdErr));
            JsonObject error = JsonNode.Parse(result.StdOut)!.AsObject();
            Assert.False(error["ok"]?.GetValue<bool>());
            Assert.Equal("forwarded-runtime-failed", error["error"]?["code"]?.GetValue<string>());
            Assert.Equal(7, error["error"]?["exitCode"]?.GetValue<int>());
        }
        else
        {
            Assert.True(string.IsNullOrWhiteSpace(result.StdOut));
            Assert.Contains("[diag-code:forwarded-runtime-failed]", result.StdErr, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void CliHost_ForwardedRefreshFailure_ReturnsRefreshContract()
    {
        var singleInstance = new FakeCliHostSingleInstance
        {
            TryAcquireResult = false,
            LastSignalExistingSucceededValue = true,
            LastSignalExitCodeValue = 7,
            LastSignalErrorCodeValue = "refresh-failed",
            LastSignalErrorMessageValue = "Refresh command failed.",
            LastSignalProtocolVersionValue = 1,
        };

        RuntimeResult result = RunRuntime(["refresh", "--json"], singleInstance: singleInstance);

        Assert.Equal(7, result.ExitCode);
        Assert.True(string.IsNullOrWhiteSpace(result.StdErr));

        JsonObject parsed = JsonNode.Parse(result.StdOut)!.AsObject();
        Assert.False(parsed["ok"]?.GetValue<bool>());
        Assert.Equal("refresh-failed", parsed["error"]?["code"]?.GetValue<string>());
        Assert.Equal("Refresh command failed.", parsed["error"]?["message"]?.GetValue<string>());
        Assert.Equal(7, parsed["error"]?["exitCode"]?.GetValue<int>());
    }

    [Fact]
    public void CliHost_HeadlessRefreshFailure_ReturnsRefreshContract()
    {
        var headlessRunner = new FakeCliHeadlessRunner
        {
            ExceptionToThrow = new InvalidOperationException("refresh boom")
        };

        RuntimeResult result = RunRuntime(["refresh"], headlessRunner: headlessRunner);

        Assert.Equal(7, result.ExitCode);
        Assert.True(string.IsNullOrWhiteSpace(result.StdOut));
        Assert.Contains("[diag-code:refresh-failed]", result.StdErr, StringComparison.Ordinal);
        Assert.Contains("Refresh command failed.", result.StdErr, StringComparison.Ordinal);
    }

    [Fact]
    public void CliHost_HeadlessRefreshFailureJson_WritesRefreshErrorEnvelope()
    {
        var headlessRunner = new FakeCliHeadlessRunner
        {
            ExceptionToThrow = new InvalidOperationException("refresh boom")
        };

        RuntimeResult result = RunRuntime(["refresh", "--json"], headlessRunner: headlessRunner);

        Assert.Equal(7, result.ExitCode);
        Assert.True(string.IsNullOrWhiteSpace(result.StdErr));

        JsonObject parsed = JsonNode.Parse(result.StdOut)!.AsObject();
        Assert.False(parsed["ok"]?.GetValue<bool>());
        Assert.Equal("refresh-failed", parsed["error"]?["code"]?.GetValue<string>());
        Assert.Equal("Refresh command failed.", parsed["error"]?["message"]?.GetValue<string>());
        Assert.Equal(7, parsed["error"]?["exitCode"]?.GetValue<int>());
    }

    [Fact]
    public void CliHost_HeadlessRunnerResult_IsWrittenToStdOut()
    {
        var headlessRunner = new FakeCliHeadlessRunner
        {
            Result = new CliExecutionResult(0, "Desk [enabled] | Output: Speakers"),
        };

        RuntimeResult result = RunRuntime(["routine", "list"], headlessRunner: headlessRunner);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Desk [enabled]", result.StdOut, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Output: Speakers", result.StdOut, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(CliAction.RoutineList, headlessRunner.ReceivedCommand?.Action);
    }

    [Fact]
    public void CliHost_HeadlessRunnerJsonResult_IsPassedThrough()
    {
        JsonNode envelope = JsonSerializer.SerializeToNode(new
        {
            schemaVersion = CliOutputFormatter.JsonSchemaVersion,
            data = new
            {
                routines = new[]
                {
                    new
                    {
                        id = "routine-discord",
                        triggerMode = "Steam Big Picture",
                        targetSummary = "Output: Headset"
                    }
                }
            }
        })!;

        var headlessRunner = new FakeCliHeadlessRunner
        {
            Result = new CliExecutionResult(0, envelope.ToJsonString()),
        };

        RuntimeResult result = RunRuntime(["routine", "list", "--json"], headlessRunner: headlessRunner);

        Assert.Equal(0, result.ExitCode);
        Assert.False(string.IsNullOrWhiteSpace(result.StdOut));

        JsonObject parsed = JsonNode.Parse(result.StdOut)!.AsObject();
        Assert.Equal(CliOutputFormatter.JsonSchemaVersion, parsed["schemaVersion"]?.GetValue<string>());

        JsonArray routines = Assert.IsType<JsonArray>(parsed["data"]?["routines"]);
        JsonNode routine = Assert.IsType<JsonObject>(Assert.Single(routines));
        Assert.Equal("routine-discord", routine["id"]?.GetValue<string>());
        Assert.Equal("Steam Big Picture", routine["triggerMode"]?.GetValue<string>());
        Assert.Equal("Output: Headset", routine["targetSummary"]?.GetValue<string>());
    }

    [Fact]
    public void CliHost_RoutineCreateWithoutUiHost_RunsHeadless()
    {
        var headlessRunner = new FakeCliHeadlessRunner
        {
            Result = new CliExecutionResult(0, "created")
        };

        RuntimeResult result = RunRuntime(["routine", "create", "routine.json"], headlessRunner: headlessRunner);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(CliAction.RoutineCreate, headlessRunner.ReceivedCommand?.Action);
        Assert.Equal("routine.json", headlessRunner.ReceivedCommand?.Key);
    }

    [Theory]
    [InlineData("config set theme Dark --json", true)]
    [InlineData("status --json", false)]
    [InlineData("update status --json", false)]
    [InlineData("diagnostics export-logs report.zip --json", false)]
    public void HeadlessMutationAdmissionPreservesSafeControlsAndDoesNotExecuteRejectedWork(string arguments, bool guarded)
    {
        var runner = new FakeCliHeadlessRunner { Result = new CliExecutionResult(0, "safe-result") };
        int admissions = 0;
        RuntimeResult result = RunRuntime(arguments.Split(' '), headlessRunner: runner, acquireMutationLease: () =>
        {
            admissions++;
            throw new UpdateProtocol.UpdateMutationBlockedException("update-in-progress", "Wait for the current update.");
        });
        Assert.Equal(guarded ? 1 : 0, admissions);
        Assert.Equal(guarded, runner.ReceivedCommand == null);
        Assert.Equal(!guarded, runner.Disposed);
        Assert.Equal(guarded ? 3 : 0, result.ExitCode);
        Assert.Empty(result.StdErr);
        if (guarded)
        {
            JsonObject parsed = JsonNode.Parse(result.StdOut)!.AsObject();
            Assert.False(parsed["ok"]!.GetValue<bool>());
            Assert.Equal("update-in-progress", parsed["error"]!["code"]!.GetValue<string>());
        }
        else
        {
            Assert.Equal("safe-result" + Environment.NewLine, result.StdOut);
        }
        Assert.True(CliHostRuntime.RequiresMutationLease(CliAction.VolumeSetInput));
        Assert.True(CliHostRuntime.RequiresMutationLease(CliAction.RoutineRun));
        Assert.True(CliHostRuntime.RequiresMutationLease(CliAction.AppRouteSetOutput));
    }

    [Fact]
    public void HeadlessFailureReleasesItsUpdateAdmission()
    {
        var lease = new MemoryStream();
        var runner = new FakeCliHeadlessRunner { ExceptionToThrow = new IOException("failure") };
        Assert.Equal(7, RunRuntime(["config", "set", "theme", "Dark"], headlessRunner: runner, acquireMutationLease: () => lease).ExitCode);
        Assert.False(lease.CanRead);
    }

    private static RuntimeResult RunRuntime(
        string[] args,
        ICliHostSingleInstance? singleInstance = null,
        FakeCliHeadlessRunner? headlessRunner = null,
        bool forceHeadlessFailure = false,
        Func<IDisposable?>? acquireMutationLease = null,
        int connectionRetryTimeoutMs = 0,
        int connectionRetryDelayMs = 10)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        singleInstance ??= new FakeCliHostSingleInstance();
        headlessRunner ??= new FakeCliHeadlessRunner();

        int exitCode = CliHostRuntime.Execute(
            args,
            new CliHostRuntimeDependencies(
                () => singleInstance,
                () => headlessRunner,
                () => forceHeadlessFailure,
                output,
                error,
                acquireMutationLease,
                connectionRetryTimeoutMs,
                connectionRetryDelayMs));

        return new RuntimeResult(exitCode, output.ToString(), error.ToString());
    }

    private sealed class RetryingCliHostSingleInstance(bool acquireOnRetry) : ICliHostSingleInstance
    {
        public int Attempts { get; private set; }
        public bool LastSignalExistingSucceeded { get; private set; }
        public SingleInstanceSignalFailureKind LastSignalFailureKind { get; private set; }
        public int? LastSignalExitCode { get; private set; }
        public string? LastSignalOutput { get; private set; }
        public string? LastSignalErrorCode => null;
        public string? LastSignalErrorMessage => null;
        public int? LastSignalProtocolVersion => SingleInstanceHelper.ResponseProtocolVersion;

        public bool TryAcquire(string? payloadToExistingInstance = null)
        {
            if (++Attempts == 1)
            {
                LastSignalExistingSucceeded = false;
                LastSignalFailureKind = SingleInstanceSignalFailureKind.ConnectionFailed;
                return false;
            }

            if (acquireOnRetry)
            {
                LastSignalExistingSucceeded = false;
                LastSignalFailureKind = SingleInstanceSignalFailureKind.None;
                return true;
            }

            LastSignalExistingSucceeded = true;
            LastSignalFailureKind = SingleInstanceSignalFailureKind.None;
            LastSignalExitCode = 0;
            LastSignalOutput = "recovered";
            return false;
        }

        public void Dispose() { }
    }

    private readonly record struct RuntimeResult(int ExitCode, string StdOut, string StdErr);
}
