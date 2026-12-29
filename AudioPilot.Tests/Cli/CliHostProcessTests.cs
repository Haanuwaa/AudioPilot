using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using AudioPilot.Cli;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Cli;

[Collection("CliHostProcess")]
public sealed class CliHostProcessTests
{
    [Fact]
    public async Task CliHost_InvalidUsage_ReturnsExitCodeTwo()
    {
        ProcessResult result = await RunCliAsync(["devices"]);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("[diag-code:invalid-usage] Missing devices arguments", result.StdErr, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("AudioPilot.Cli.exe help devices", result.StdErr, StringComparison.Ordinal);
        Assert.DoesNotContain("Usage:", result.StdErr, StringComparison.Ordinal);
        Assert.True(string.IsNullOrWhiteSpace(result.StdOut));
    }

    [Fact]
    public async Task CliHost_HeadlessFailure_FlushesLogBeforeExitWithoutPollutingJsonStreams()
    {
        // Force a private instance so an open desktop app cannot answer before the headless path runs.
        using var directory = new TestScopedDirectory(nameof(CliHostProcessTests));
        string session = Guid.NewGuid().ToString("N");
        string logPath = Path.Combine(directory.Root, "AudioPilot.Diagnostics", session, "AudioPilot.log");
        ProcessResult result = await RunCliAsync(["status", "--json"], new Dictionary<string, string>
        {
            [DiagnosticSession.EnvironmentVariable] = session,
            ["TMP"] = directory.Root,
            ["TEMP"] = directory.Root,
            ["AUDIOPILOT_TEST_FORCE_HEADLESS_FAILURE"] = "1",
            ["AUDIOPILOT_DISABLE_CONSOLE_LOGGING"] = "0",
        });

        Assert.Equal(7, result.ExitCode);
        Assert.True(string.IsNullOrWhiteSpace(result.StdErr));
        JsonObject parsed = JsonNode.Parse(result.StdOut)!.AsObject();
        Assert.False(parsed["ok"]?.GetValue<bool>());
        Assert.Equal("headless-runtime-failed", parsed["error"]?["code"]?.GetValue<string>());
        Assert.Contains("headless-command-failed | action=Status", File.ReadAllText(logPath), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CliHost_InvalidUsageSuggestion_IsSurfacedInTextMode()
    {
        ProcessResult result = await RunCliAsync(["help", "volum"]);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("Did you mean 'volume'", result.StdErr, StringComparison.OrdinalIgnoreCase);
        Assert.True(string.IsNullOrWhiteSpace(result.StdOut));
    }

    [Fact]
    public async Task CliHost_InvalidUsageJson_WritesJsonErrorEnvelope()
    {
        ProcessResult result = await RunCliAsync(["devices", "--json"]);

        Assert.Equal(2, result.ExitCode);
        Assert.True(string.IsNullOrWhiteSpace(result.StdErr));
        Assert.DoesNotContain("Usage:", result.StdOut, StringComparison.Ordinal);

        JsonObject parsed = JsonNode.Parse(result.StdOut)!.AsObject();
        Assert.Equal(CliOutputFormatter.JsonSchemaVersion, parsed["schemaVersion"]?.GetValue<string>());
        Assert.False(parsed["ok"]?.GetValue<bool>());
        Assert.Null(parsed["data"]);
        Assert.Equal("invalid-usage", parsed["error"]?["code"]?.GetValue<string>());
        Assert.Contains("Missing devices arguments", parsed["error"]?["message"]?.GetValue<string>(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, parsed["error"]?["exitCode"]?.GetValue<int>());
    }

    [Fact]
    public async Task CliHost_Help_WritesOverviewToStdOut()
    {
        ProcessResult result = await RunCliAsync(["help"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("AudioPilot CLI", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("Usage:", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("Topics:", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("help all", result.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("AudioPilot.Cli.exe status [--json] [--redact]", result.StdOut, StringComparison.Ordinal);
        Assert.True(string.IsNullOrWhiteSpace(result.StdErr));
    }

    [Fact]
    public async Task CliHost_RedirectedErrorPreservesUnicode()
    {
        const string invalid = "例Ошибка";
        var result = await RunCliAsync([invalid]);
        Assert.Equal(2, result.ExitCode);
        Assert.Contains(invalid, result.StdErr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CliHost_WatchUsesItsDiagnosticSessionAndRedactsTheFirstRecord()
    {
        string session = Guid.NewGuid().ToString("N");
        string name = SingleInstanceScope.Current.Qualify($"AudioPilot.Diagnostics.{session}.watch.v1");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        await using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var process = RunCliAsync(["watch", "--json", "--redact"],
            new Dictionary<string, string> { [DiagnosticSession.EnvironmentVariable] = session });
        await server.WaitForConnectionAsync(timeout.Token);
        byte[] version = new byte[1];
        await server.ReadExactlyAsync(version, timeout.Token);
        Assert.Equal(0x81, version[0]);
        var state = new WatchState(new("PrivateDesk", 37, false), null, false, ["PrivateRoutine"]);
        var masked = CliOutputFormatter.RedactWatchState(state, new byte[32]);
        // Even after a valid snapshot, a raw record must end the redacted stream without printing it.
        await server.WriteAsync(Encoding.UTF8.GetBytes($"{WatchStream.Encode(masked)}\n{WatchStream.Encode(state)}\n"), timeout.Token);
        var result = await process;
        Assert.Equal(3, result.ExitCode);
        Assert.DoesNotContain("Private", result.StdOut + result.StdErr, StringComparison.OrdinalIgnoreCase);
        var record = JsonNode.Parse(result.StdOut)!;
        Assert.Equal("snapshot", record["event"]!.GetValue<string>());
        Assert.Equal(37, record["state"]!["output"]!["volume"]!.GetValue<int>());
    }

    [Fact]
    public async Task CliHost_WatchHelpAndInvalidFilterStayLocal()
    {
        var help = await RunCliAsync(["watch", "--help"]);
        Assert.Equal(0, help.ExitCode);
        Assert.Contains("watch --json", help.StdOut, StringComparison.Ordinal);
        Assert.Contains("--redact", help.StdOut, StringComparison.Ordinal);
        foreach (string[] args in new[] { new[] { "help", "watch" }, ["WATCH", "--HELP"], ["watch", "help"] })
        {
            var alias = await RunCliAsync(args);
            Assert.Equal(0, alias.ExitCode);
            Assert.Equal(help.StdOut.Trim(), alias.StdOut.Trim());
        }
        var invalid = await RunCliAsync(["watch", "--json", "--redact", "--events", "PrivateFilter"]);
        Assert.Equal(2, invalid.ExitCode);
        Assert.Empty(invalid.StdOut);
        Assert.DoesNotContain("PrivateFilter", invalid.StdErr, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("--events", invalid.StdErr, StringComparison.Ordinal);
        Assert.Contains("--redact", invalid.StdErr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CliHost_InternalDocsSyncCheck_WritesInSyncStatus()
    {
        ProcessResult result = await RunCliAsync(["internal-docs-sync", "--check"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("docs\\CLI.md is in sync", result.StdOut, StringComparison.Ordinal);
        Assert.True(string.IsNullOrWhiteSpace(result.StdErr));
    }

    [Fact]
    public async Task CliHost_NativePipeForward_DeliversUnicodeJsonDirectlyViaCliArgv()
    {
        string session = Guid.NewGuid().ToString("N");
        string qualified = SingleInstanceScope.Current.Qualify($"AudioPilot.Diagnostics.{session}");
        string? observedPayload = null;
        string expectedOutput = "{\"device\":\"Headphones · Café 🎧\",\"ok\":true}";

        await using var peer = new SingleInstanceHelper(qualified, $"{qualified}.Activation");
        peer.CommandRequested += (payload, _) =>
        {
            observedPayload = payload;
            bool parsed = CliCommand.TryFromPipePayload(payload, out CliCommand command);
            return Task.FromResult(parsed && command.Action == CliAction.Status && command.JsonOutput
                ? new SingleInstanceCommandResult(0, expectedOutput)
                : new SingleInstanceCommandResult(2, ErrorCode: "unexpected-command"));
        };
        Assert.True(peer.TryAcquire());
        await peer.ActivationListenerReadyForTests.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        ProcessResult result = await RunCliAsync(
            ["status", "--json"],
            new Dictionary<string, string> { [DiagnosticSession.EnvironmentVariable] = session });

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expectedOutput, result.StdOut.Trim());
        Assert.True(string.IsNullOrWhiteSpace(result.StdErr));
        Assert.NotNull(observedPayload);
        Assert.Contains("\"kind\":\"cli-argv\"", observedPayload, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CliHost_NativePipeForward_FormatsStructuredErrorInJsonAndText(bool jsonMode)
    {
        string session = Guid.NewGuid().ToString("N");
        string qualified = SingleInstanceScope.Current.Qualify($"AudioPilot.Diagnostics.{session}");

        await using var peer = new SingleInstanceHelper(qualified, $"{qualified}.Activation");
        peer.CommandRequested += (_, _) => Task.FromResult(new SingleInstanceCommandResult(
            5,
            ErrorCode: "device-not-found",
            ErrorMessage: "Device \"Studio\" was not found."));
        Assert.True(peer.TryAcquire());
        await peer.ActivationListenerReadyForTests.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        string[] args = jsonMode ? ["status", "--json"] : ["status"];
        ProcessResult result = await RunCliAsync(
            args,
            new Dictionary<string, string> { [DiagnosticSession.EnvironmentVariable] = session });

        Assert.Equal(5, result.ExitCode);
        if (jsonMode)
        {
            Assert.True(string.IsNullOrWhiteSpace(result.StdErr));
            JsonObject parsed = JsonNode.Parse(result.StdOut)!.AsObject();
            Assert.False(parsed["ok"]?.GetValue<bool>());
            Assert.Equal("device-not-found", parsed["error"]?["code"]?.GetValue<string>());
            Assert.Equal("Device \"Studio\" was not found.", parsed["error"]?["message"]?.GetValue<string>());
            Assert.Equal(5, parsed["error"]?["exitCode"]?.GetValue<int>());
        }
        else
        {
            Assert.True(string.IsNullOrWhiteSpace(result.StdOut));
            Assert.Contains("[diag-code:device-not-found] Device \"Studio\" was not found.", result.StdErr, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task CliHost_NativePipeForward_UsesManagedCliOnExplicitFallback()
    {
        string session = Guid.NewGuid().ToString("N");
        string qualified = SingleInstanceScope.Current.Qualify($"AudioPilot.Diagnostics.{session}");
        var payloads = new List<string>();

        await using var peer = new SingleInstanceHelper(qualified, $"{qualified}.Activation");
        peer.CommandRequested += (payload, _) =>
        {
            payloads.Add(payload);
            if (payload.Contains("\"kind\":\"cli-argv\"", StringComparison.Ordinal))
            {
                return Task.FromResult(new SingleInstanceCommandResult(2, ErrorCode: CliCommand.CliArgvFallbackErrorCode));
            }

            return Task.FromResult(new SingleInstanceCommandResult(0, "{\"fallback\":\"managed-cli-v1\"}"));
        };
        Assert.True(peer.TryAcquire());
        await peer.ActivationListenerReadyForTests.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        ProcessResult result = await RunCliAsync(
            ["status", "--json"],
            new Dictionary<string, string> { [DiagnosticSession.EnvironmentVariable] = session });

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("{\"fallback\":\"managed-cli-v1\"}", result.StdOut.Trim());
        Assert.Equal(2, payloads.Count);
        Assert.Contains("\"kind\":\"cli-argv\"", payloads[0], StringComparison.Ordinal);
        Assert.Contains("\"kind\":\"cli-command\"", payloads[1], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(99, 0, null, "Future protocol version 99.")]
    [InlineData(SingleInstanceHelper.ResponseProtocolVersion, 2, "forwarded-protocol-mismatch", "Unsupported request envelope.")]
    public async Task CliHost_NativePipeForward_ProtocolMismatch_ReturnsExitSixWithoutRetry(
        int version, int exitCode, string? errorCode, string message)
    {
        string session = Guid.NewGuid().ToString("N");
        string qualified = SingleInstanceScope.Current.Qualify($"AudioPilot.Diagnostics.{session}");
        var payloads = new List<string>();

        await using var peer = new SingleInstanceHelper(qualified, $"{qualified}.Activation");
        peer.CommandRequested += (payload, _) =>
        {
            payloads.Add(payload);
            return Task.FromResult(new SingleInstanceCommandResult(
                exitCode, ErrorCode: errorCode, ErrorMessage: message, ProtocolVersion: version));
        };
        Assert.True(peer.TryAcquire());
        await peer.ActivationListenerReadyForTests.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        ProcessResult result = await RunCliAsync(
            ["status", "--json"],
            new Dictionary<string, string> { [DiagnosticSession.EnvironmentVariable] = session });

        Assert.Equal(6, result.ExitCode);
        Assert.Contains("\"kind\":\"cli-argv\"", Assert.Single(payloads), StringComparison.Ordinal);
        JsonObject parsed = JsonNode.Parse(result.StdOut)!.AsObject();
        Assert.Equal("forwarded-protocol-mismatch", parsed["error"]?["code"]?.GetValue<string>());
        Assert.Equal(message, parsed["error"]?["message"]?.GetValue<string>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CliHost_NativePipeForward_HeadlessOwnerBusy_ReturnsExitThreeDirectly(bool jsonMode)
    {
        string session = Guid.NewGuid().ToString("N");
        string qualified = SingleInstanceScope.Current.Qualify($"AudioPilot.Diagnostics.{session}");

        await using var headlessOwner = new SingleInstanceHelper(qualified, $"{qualified}.Activation", isHeadless: true);
        Assert.True(headlessOwner.TryAcquire());
        await headlessOwner.ActivationListenerReadyForTests.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        string[] args = jsonMode ? ["status", "--json"] : ["status"];
        ProcessResult result = await RunCliAsync(
            args,
            new Dictionary<string, string> { [DiagnosticSession.EnvironmentVariable] = session });

        Assert.Equal(3, result.ExitCode);
        if (jsonMode)
        {
            Assert.True(string.IsNullOrWhiteSpace(result.StdErr));
            JsonObject parsed = JsonNode.Parse(result.StdOut)!.AsObject();
            Assert.False(parsed["ok"]?.GetValue<bool>());
            Assert.Equal(SingleInstanceHelper.HeadlessBusyErrorCode, parsed["error"]?["code"]?.GetValue<string>());
            Assert.Equal(3, parsed["error"]?["exitCode"]?.GetValue<int>());
        }
        else
        {
            Assert.True(string.IsNullOrWhiteSpace(result.StdOut));
            Assert.Contains($"[diag-code:{SingleInstanceHelper.HeadlessBusyErrorCode}]", result.StdErr, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task LocalizedCommandsRetainUtf8JsonRedactionAndDiagnosticCodes()
    {
        var help = await RunCliAsync(["watch", "--help", "--lang", "hi"]);
        Assert.Equal(0, help.ExitCode);
        Assert.Contains("--redact", help.StdOut, StringComparison.Ordinal);
        Assert.Matches("[ऀ-ॿ]", help.StdOut);
        Assert.Empty(help.StdErr);
        var english = await RunCliAsync(["help", "watch"]);
        Assert.Equal((await RunCliAsync(["help", "watch", "--lang", "en"])).StdOut, english.StdOut);
        Assert.NotEqual(english.StdOut, help.StdOut);

        var translated = await RunCliAsync(["devices", "PrivateValue", "--redact", "--lang", "uk"]);
        Assert.Equal(2, translated.ExitCode);
        Assert.Empty(translated.StdOut);
        Assert.DoesNotContain("PrivateValue", translated.StdErr, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[diag-code:invalid-usage]", translated.StdErr, StringComparison.Ordinal);
        Assert.Contains("help devices", translated.StdErr, StringComparison.Ordinal);
        Assert.Matches("[а-я]", translated.StdErr);
        var json = await RunCliAsync(["devices", "invalid", "--json"]);
        var overrideJson = await RunCliAsync(["devices", "invalid", "--json", "--lang", "ar"]);
        Assert.Equal(json, overrideJson);
    }

    [Fact]
    public async Task ExplicitLanguageIsValidatedBeforeDispatchAndSentToTheRunningHostOnce()
    {
        string session = Guid.NewGuid().ToString("N");
        var environment = new Dictionary<string, string> { [DiagnosticSession.EnvironmentVariable] = session };
        string qualified = SingleInstanceScope.Current.Qualify($"AudioPilot.Diagnostics.{session}");
        int count = 0;
        await using var peer = new SingleInstanceHelper(qualified, $"{qualified}.Activation");
        peer.CommandRequested += (payload, _) =>
        {
            Interlocked.Increment(ref count);
            return Task.FromResult(CliCommand.TryFromPipePayload(payload, out var cmd) && cmd.Language == "uk" && cmd.Action == CliAction.Status
                ? new SingleInstanceCommandResult(0, "Перевірено")
                : new SingleInstanceCommandResult(2, ErrorCode: "unexpected-command"));
        };
        Assert.True(peer.TryAcquire());
        await peer.ActivationListenerReadyForTests.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        foreach (var args in new[]
        {
            new[] { "status", "--lang", "private-value" },
            ["status", "--lang", "hi", "--lang", "uk"],
            ["devices", "help", "--lang"],
            ["media", "help", "--lang", "private-value", "--redact", "--lang", "uk"],
        })
        {
            var invalid = await RunCliAsync(args, environment);
            Assert.Equal(2, invalid.ExitCode);
            Assert.Contains("--lang", invalid.StdErr, StringComparison.Ordinal);
            Assert.DoesNotContain("private-value", invalid.StdErr, StringComparison.Ordinal);
        }
        var misplaced = await RunCliAsync(["devices", "help", "--lang", "private-value", "--json"], environment);
        Assert.Equal(2, misplaced.ExitCode);
        Assert.Empty(misplaced.StdErr);
        Assert.DoesNotContain("private-value", misplaced.StdOut, StringComparison.Ordinal);
        Assert.Equal("invalid-usage", JsonNode.Parse(misplaced.StdOut)?["error"]?["code"]?.GetValue<string>());
        Assert.Equal(0, count);
        var result = await RunCliAsync(["status", "--lang", "UK"], environment);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("Перевірено", result.StdOut.Trim());
        Assert.Equal(1, count);
    }

    private static async Task<ProcessResult> RunCliAsync(string[] args, IReadOnlyDictionary<string, string>? environmentVariables = null)
    {
        string cliPath = ResolveCliPath();

        var startInfo = new ProcessStartInfo
        {
            FileName = cliPath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            CreateNoWindow = true,
        };

        foreach (string arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        if (environmentVariables != null)
        {
            foreach ((string key, string value) in environmentVariables)
            {
                startInfo.Environment[key] = value;
            }
        }

        using var process = new Process { StartInfo = startInfo };
        bool started = process.Start();
        Assert.True(started, "Failed to start CLI host process.");

        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch
            {
            }

            throw;
        }

        string stdout = await stdoutTask;
        string stderr = await stderrTask;

        return new ProcessResult(process.ExitCode, stdout, stderr);
    }

    private static string ResolveCliPath()
    {
        string cliPath = Path.Combine(AppContext.BaseDirectory, "AudioPilot.Cli.exe");
        Assert.True(File.Exists(cliPath), $"CLI executable not found: {cliPath}");

        return cliPath;
    }

    private readonly record struct ProcessResult(int ExitCode, string StdOut, string StdErr);
}

[CollectionDefinition("CliHostProcess", DisableParallelization = true)]
public sealed class CliHostProcessCollection
{
}
