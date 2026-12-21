using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using AudioPilot.Cli;
using AudioPilot.CliHost;
using AudioPilot.Models;
using AudioPilot.Tests.TestDoubles;
using NAudio.CoreAudioApi;

namespace AudioPilot.Tests.Cli;

public sealed class CliAppRoutingTests
{
    [Theory]
    [InlineData("get", "output", CliAction.AppRouteGetOutput)]
    [InlineData("get", "input", CliAction.AppRouteGetInput)]
    [InlineData("set", "output", CliAction.AppRouteSetOutput)]
    [InlineData("set", "input", CliAction.AppRouteSetInput)]
    [InlineData("clear", "output", CliAction.AppRouteClearOutput)]
    [InlineData("clear", "input", CliAction.AppRouteClearInput)]
    public async Task RouteCommandsRoundTripAndDispatchToRouting(string operation, string direction, CliAction action)
    {
        string[] args = ["app", "route", operation, direction, "--process", "Player.EXE", "--json", "--redact"];
        if (operation == "set") args = [.. args, "--device", "Private headphones"];
        Assert.True(CliCommand.TryParse(args, out var parsed, out string? error), error);
        Assert.True(CliCommand.TryFromPipePayload(parsed.ToPipePayload(), out var forwarded));
        Assert.Equal(action, forwarded.Action);
        Assert.Equal("name:Player", forwarded.Key);
        Assert.Equal(operation == "set" ? "[name]Private headphones" : null, forwarded.Value);
        Assert.True(forwarded.JsonOutput);
        Assert.True(forwarded.RedactOutput);
        var runtime = new FakeRuntime
        {
            AppRoutingOverride = command =>
            {
                Assert.Same(forwarded, command);
                return Task.FromResult(new CliExecutionResult(5, "routing-result"));
            },
            AppAudioOverride = _ => throw new InvalidOperationException("Routing must not collect playback sessions."),
        };
        Assert.Equal(new CliExecutionResult(5, "routing-result"), await CliCommandExecutor.ExecuteAsync(forwarded, runtime));
    }

    [Theory]
    [InlineData("app route")]
    [InlineData("app route set output --pid 1")]
    [InlineData("app route set output --pid 1 --device-id --json")]
    [InlineData("app route set output --process --device Headphones")]
    [InlineData("app route set output --pid 1 --device Headphones --device-id out")]
    [InlineData("app route get output --pid 1 --device Headphones")]
    [InlineData("app route clear input --pid 1 --device-id in")]
    [InlineData("app route get output --pid 0")]
    [InlineData("app route get output --pid 1 --process player")]
    [InlineData("app route get output --process player*")]
    [InlineData("app route get output --pid 1 --json --json")]
    [InlineData("app route get input --pid 1 --role console")]
    [InlineData("app route get input --pid 1 --explain --role")]
    [InlineData("app route get output --pid 1 --explain --role music")]
    [InlineData("app route get output --pid 1 --explain --explain")]
    [InlineData("app route get output --pid 1 --explain --role console --role multimedia")]
    [InlineData("app route set input --pid 1 --device Headphones --explain")]
    [InlineData("app route clear output --pid 1 --explain")]
    [InlineData("app route get both --pid 1")]
    [InlineData("app route reset output --pid 1")]
    public void InvalidRequestsAreRejectedWithHelp(string input)
    {
        Assert.False(CliCommand.TryParse(input.Split(' '), out _, out string? error));
        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.Equal("app", CliHostUtilities.InferHelpTopic(input.Split(' ')));
    }

    [Theory]
    [InlineData("output", null, "PreferenceMatches")]
    [InlineData("input", "communications", "PreferenceMatches")]
    [InlineData("output", "multimedia", "Matches")]
    [InlineData("input", "console", "OtherDefault")]
    public async Task ExplainRoundTripsAndComparesTheSelectedRoleWithoutTakingOwnership(string direction, string? role, string expected)
    {
        var fixture = new RoutingFixture();
        string[] args = ["app", "route", "get", direction, "--pid", "123", "--json"];
        if (role != null) args = [.. args, "--role", role];
        Assert.True(CliCommand.TryParse([.. args, "--explain"], out var parsed, out string? error), error);
        Assert.True(CliCommand.TryFromPipePayload(parsed.ToPipePayload(), out var forwarded));
        var runtime = new FakeRuntime
        {
            AppRoutingOverride = command => CliAppRoutingOperation.ExecuteAsync(command, fixture.Operations,
                TestContext.Current.CancellationToken, (_, _, _, _) => throw new InvalidOperationException("Unexpected manual override."),
                _ => fixture.Target),
        };
        var result = await CliCommandExecutor.ExecuteAsync(forwarded, runtime);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal((123u, direction == "output", (long?)42), Assert.Single(fixture.Checks));
        Assert.Empty(fixture.Reads);
        Assert.Empty(fixture.Writes);
        using var json = JsonDocument.Parse(result.Output!);
        JsonElement data = json.RootElement.GetProperty("data");
        Assert.Equal(role ?? "communications", data.GetProperty("role").GetString());
        Assert.Equal(direction, data.GetProperty("direction").GetString());
        Assert.Equal(expected, data.GetProperty("finding").GetString());
        Assert.Equal("device-private", Assert.Single(data.GetProperty("activeDevices").EnumerateArray()).GetProperty("id").GetString());
        Assert.Equal(3, data.GetProperty("roles").GetArrayLength());
        if (expected != "Matches") Assert.Contains("Discord", data.GetProperty("guidance").GetString());
    }

    [Fact]
    public async Task ExplainDistinguishesDuplicateNamesInTextAndKeepsOriginalNamesInJson()
    {
        var fixture = new RoutingFixture();
        fixture.Devices[0].Name = "Private headset";
        string[] args = ["app", "route", "get", "output", "--explain", "--pid", "123"];
        Assert.True(CliCommand.TryParse(args, out var command, out _));
        var result = await fixture.Execute(command);
        Assert.Contains("Active on: Private headset (2)", result.Output);
        Assert.Contains("Communications: Private headset (1)", result.Output);
        Assert.DoesNotContain("device-private", result.Output);
        Assert.True(CliCommand.TryParse([.. args, "--json"], out var json, out _));
        using var document = JsonDocument.Parse((await fixture.Execute(json)).Output!);
        var device = document.RootElement.GetProperty("data").GetProperty("activeDevices")[0];
        Assert.Equal("Private headset", device.GetProperty("name").GetString());
        Assert.Equal("device-private", device.GetProperty("id").GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExplainRedactsDevicesAndAppSpecificGuidanceEvenForPartialScans(bool json)
    {
        var fixture = new RoutingFixture { InventoryComplete = false };
        string[] args = ["app", "route", "get", "output", "--explain", "--redact", "--pid", "123"];
        if (json) args = [.. args, "--json"];
        Assert.True(CliCommand.TryParse(args, out var parsed, out _));
        Assert.True(CliCommand.TryFromPipePayload(parsed.ToPipePayload(), out var forwarded));
        var result = await fixture.Execute(forwarded);
        Assert.Equal(0, result.ExitCode);
        Assert.DoesNotContain("private", result.Output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Discord", result.Output, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(fixture.Writes);
        if (json)
        {
            using var document = JsonDocument.Parse(result.Output!);
            var data = document.RootElement.GetProperty("data");
            Assert.Equal(JsonValueKind.Null, data.GetProperty("processId").ValueKind);
            Assert.False(data.GetProperty("observationComplete").GetBoolean());
            Assert.Equal("Incomplete", data.GetProperty("finding").GetString());
        }
    }

    [Fact]
    public async Task ForgedComparisonRoleIsRejectedBeforeDiscovery()
    {
        var fixture = new RoutingFixture();
        var command = new CliCommand { Action = CliAction.AppRouteGetInput, Key = "pid:123", Value = "unknown-role" };
        Assert.True(CliCommand.TryFromPipePayload(command.ToPipePayload(), out var forwarded));
        var result = await fixture.Execute(forwarded);
        Assert.Equal(2, result.ExitCode);
        Assert.Empty(fixture.Checks);
        Assert.Empty(fixture.Reads);
        Assert.Empty(fixture.Writes);
    }

    [Theory]
    [InlineData("get", "output")]
    [InlineData("get", "input")]
    [InlineData("set", "output")]
    [InlineData("set", "input")]
    [InlineData("clear", "output")]
    [InlineData("clear", "input")]
    public async Task BothDirectionsUseIdentityChecksAndOnlyWritesAcquireManualOwnership(string operation, string direction)
    {
        var fixture = new RoutingFixture();
        CliCommand command = Command(operation, direction);
        int scopes = 0;
        Task<ApplicationRoutingChange> Scope(uint pid, bool output, Func<Task<ApplicationRoutingChange>> apply, CancellationToken token)
        {
            Assert.Equal(123u, pid);
            Assert.Equal(direction == "output", output);
            token.ThrowIfCancellationRequested();
            scopes++;
            return apply();
        }
        var result = await CliAppRoutingOperation.ExecuteAsync(command, fixture.Operations, TestContext.Current.CancellationToken, Scope, _ => fixture.Target);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal((123u, direction == "output", (long?)42), Assert.Single(fixture.Reads));
        Assert.Equal(operation == "get" ? 0 : 1, scopes);
        if (operation == "get") Assert.Empty(fixture.Writes);
        else Assert.Equal((123u, direction == "output", 42L, operation == "set" ? "device-private" : null), Assert.Single(fixture.Writes));
    }

    [Theory]
    [InlineData(true, false, null, "default", 0)]
    [InlineData(true, true, null, "mixed", 0)]
    [InlineData(false, false, null, "unknown", 3)]
    [InlineData(true, false, "disconnected-private", "device", 0)]
    public async Task ReadsDistinguishDefaultMixedUnavailableAndDisconnectedPreferences(bool available, bool mixed, string? id, string state, int exitCode)
    {
        var fixture = new RoutingFixture { Preference = new(available, mixed, id) };
        var result = await fixture.Execute(Command("get", "input"));
        Assert.Equal(exitCode, result.ExitCode);
        using var json = JsonDocument.Parse(result.Output!);
        JsonElement data = json.RootElement.GetProperty("data");
        Assert.Equal(state, data.GetProperty("preferenceState").GetString());
        Assert.Equal(id, data.GetProperty("deviceId").GetString());
        if (id != null) Assert.False(data.GetProperty("deviceAvailable").GetBoolean());
        Assert.Empty(fixture.Writes);
    }

    [Theory]
    [InlineData((int)ProcessAudioRoutingResult.Applied, true, false, "device-private", 0, "app-route-saved")]
    [InlineData((int)ProcessAudioRoutingResult.DeferredNoAudio, true, false, "device-private", 0, "app-route-saved")]
    [InlineData((int)ProcessAudioRoutingResult.Failed, true, false, "device-private", 3, "app-route-partial")]
    [InlineData((int)ProcessAudioRoutingResult.Applied, false, false, null, 3, "app-route-unconfirmed")]
    [InlineData((int)ProcessAudioRoutingResult.Applied, true, true, null, 3, "app-route-unconfirmed")]
    [InlineData((int)ProcessAudioRoutingResult.Applied, true, false, "another-device", 3, "app-route-unconfirmed")]
    public async Task WritesReportSavedPreferencesAndPartialOrUnconfirmedOutcomes(int outcome, bool available, bool mixed, string? id, int exitCode, string code)
    {
        var fixture = new RoutingFixture { Outcome = (ProcessAudioRoutingResult)outcome, WrittenPreference = new(available, mixed, id) };
        var result = await fixture.Execute(Command("set", "output"));
        Assert.Equal(exitCode, result.ExitCode);
        Assert.Contains(code, result.Output);
        Assert.Single(fixture.Writes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingOrAmbiguousTargetsDoNotWriteOrAcquireOwnership(bool ambiguous)
    {
        var fixture = new RoutingFixture();
        if (ambiguous) fixture.Devices.Add(new() { Id = "another-device", Name = "Private headphones" });
        else fixture.Devices.Clear();
        int scopes = 0;
        Task<ApplicationRoutingChange> Scope(uint _, bool __, Func<Task<ApplicationRoutingChange>> ___, CancellationToken ____) { scopes++; return Task.FromResult(default(ApplicationRoutingChange)); }
        var result = await CliAppRoutingOperation.ExecuteAsync(Command("set", "input"), fixture.Operations,
            TestContext.Current.CancellationToken, Scope, _ => fixture.Target);
        Assert.Equal(5, result.ExitCode);
        Assert.Contains(ambiguous ? "app-route-device-ambiguous" : "app-route-device-unavailable", result.Output);
        Assert.Empty(fixture.Writes);
        Assert.Equal(0, scopes);
    }

    [Fact]
    public async Task IncompleteDeviceInventoryDoesNotReportAnUnreadDeviceAsDisconnected()
    {
        var fixture = new RoutingFixture { Preference = new(true, false, "unread"), InventoryComplete = false };
        fixture.Devices.Clear();
        var read = await fixture.Execute(Command("get", "output"));
        Assert.Equal(0, read.ExitCode);
        using var json = JsonDocument.Parse(read.Output!);
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("data").GetProperty("deviceAvailable").ValueKind);

        var set = await fixture.Execute(Command("set", "output"));
        Assert.Equal(5, set.ExitCode);
        Assert.Contains("app-route-inventory-incomplete", set.Output);
        Assert.Empty(fixture.Writes);
    }

    [Fact]
    public async Task CancellationWhileWaitingForManualOwnershipDoesNotSend()
    {
        var fixture = new RoutingFixture();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Task<ApplicationRoutingChange> Scope(uint _, bool __, Func<Task<ApplicationRoutingChange>> ___, CancellationToken token) { cancellation.Cancel(); return Task.FromCanceled<ApplicationRoutingChange>(token); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CliAppRoutingOperation.ExecuteAsync(Command("clear", "output"),
            fixture.Operations, cancellation.Token, Scope, _ => fixture.Target));
        Assert.Empty(fixture.Writes);
    }

    [Fact]
    public async Task MalformedForwardedCommandIsRejectedBeforeDiscovery()
    {
        var fixture = new RoutingFixture();
        var command = new CliCommand { Action = CliAction.AppRouteClearInput, Key = "pid:123", Value = "[id]unexpected" };
        Assert.True(CliCommand.TryFromPipePayload(command.ToPipePayload(), out var forwarded));
        var result = await fixture.Execute(forwarded);
        Assert.Equal(2, result.ExitCode);
        Assert.Empty(fixture.Reads);
        Assert.Empty(fixture.Writes);
    }

    [Fact]
    public async Task FaultAfterSubmissionIsUnknownAndIsNeverRetried()
    {
        var fixture = new RoutingFixture { ChangeError = new InvalidOperationException("private error") };
        var result = await fixture.Execute(Command("clear", "input"));
        Assert.Equal(3, result.ExitCode);
        Assert.Contains("app-route-result-unknown", result.Output);
        Assert.DoesNotContain("private error", result.Output);
        Assert.Single(fixture.Writes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnavailableOrAmbiguousProcessesDoNotReadOrWrite(bool ambiguous)
    {
        var fixture = new RoutingFixture();
        var result = await CliAppRoutingOperation.ExecuteAsync(Command("get", "output"), fixture.Operations,
            TestContext.Current.CancellationToken, resolveProcess: selector => throw (ambiguous ? (Exception)new AmbiguousMatchException() : new ArgumentException("Process not found.", nameof(selector))));
        Assert.Equal(5, result.ExitCode);
        Assert.Empty(fixture.Reads);
        Assert.Empty(fixture.Writes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RedactionCoversPreferencesInTextAndJson(bool json)
    {
        var fixture = new RoutingFixture();
        string[] args = ["app", "route", "get", "output", "--pid", "123", "--redact"];
        if (json) args = [.. args, "--json"];
        Assert.True(CliCommand.TryParse(args, out var command, out _));
        var result = await fixture.Execute(command);
        Assert.Equal(0, result.ExitCode);
        Assert.DoesNotContain("private-player", result.Output);
        Assert.DoesNotContain("device-private", result.Output);
        Assert.DoesNotContain("Private headphones", result.Output);
        if (json)
        {
            using var parsed = JsonDocument.Parse(result.Output!);
            Assert.Equal(JsonValueKind.Null, parsed.RootElement.GetProperty("data").GetProperty("processId").ValueKind);
        }
    }

    [Theory]
    [InlineData("get", "output", false)]
    [InlineData("get", "input", true)]
    [InlineData("set", "input", false)]
    [InlineData("clear", "output", false)]
    public async Task HeadlessHostUsesTheSameRoutingPathWithoutCreatingMixers(string operation, string direction, bool explain)
    {
        using var process = Process.GetCurrentProcess();
        var fixture = new RoutingFixture();
        var factories = new LocalHeadlessCommandRunner.RuntimeServiceFactories(
            CreateAudioService: () => throw new InvalidOperationException("The test must not create native audio services."));
        using var runner = new LocalHeadlessCommandRunner(factories,
            new LocalHeadlessCommandRunner.AudioOverrides(ApplicationRouting: fixture.Operations));
        string[] args = ["app", "route", operation, direction, "--pid", process.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), "--json"];
        if (operation == "set") args = [.. args, "--device-id", "device-private"];
        if (explain) args = [.. args, "--explain"];
        Assert.True(CliCommand.TryParse(args, out var command, out _));
        var result = await CliCommandExecutor.ExecuteAsync(command, runner);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal((checked((uint)process.Id), direction == "output", (long?)process.StartTime.ToUniversalTime().Ticks),
            Assert.Single(explain ? fixture.Checks : fixture.Reads));
        Assert.Empty(explain ? fixture.Reads : fixture.Checks);
        Assert.Equal(operation == "get" ? 0 : 1, fixture.Writes.Count);
        runner.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => runner.ExecuteAppRoutingAsync(command));
    }

    [Fact]
    public void ResolveProcessFromCandidates_HandlesMultiProcessAppsAndRejectsDifferentExecutables()
    {
        List<CliAppRoutingOperation.ProcessCandidate> chromeProcesses =
        [
            new(new(100, "chrome", 10), "HASH_CHROME", HasMainWindow: true),
            new(new(101, "chrome", 20), "HASH_CHROME", HasMainWindow: false),
            new(new(102, "chrome", 30), "HASH_CHROME", HasMainWindow: false),
        ];

        CliAppRoutingOperation.Target activeAudio = CliAppRoutingOperation.ResolveProcessFromCandidates(chromeProcesses, new HashSet<uint> { 102u });
        Assert.Equal(102u, activeAudio.ProcessId);

        Assert.Throws<AmbiguousMatchException>(() => CliAppRoutingOperation.ResolveProcessFromCandidates(
            chromeProcesses, new HashSet<uint> { 101u, 102u }, requireOneActive: true));
        Assert.Throws<AmbiguousMatchException>(() => CliAppRoutingOperation.ResolveProcessFromCandidates(
            chromeProcesses, new HashSet<uint>(), requireOneActive: true));

        CliAppRoutingOperation.Target silentMainWindow = CliAppRoutingOperation.ResolveProcessFromCandidates(chromeProcesses, new HashSet<uint>());
        Assert.Equal(100u, silentMainWindow.ProcessId);

        List<CliAppRoutingOperation.ProcessCandidate> differentApps =
        [
            new(new(200, "player", 10), "HASH_APP_A", HasMainWindow: true),
            new(new(201, "player", 20), "HASH_APP_B", HasMainWindow: true),
        ];
        Assert.Throws<AmbiguousMatchException>(() => CliAppRoutingOperation.ResolveProcessFromCandidates(differentApps, new HashSet<uint>()));
    }

    private static CliCommand Command(string operation, string direction)
    {
        string[] args = ["app", "route", operation, direction, "--pid", "123", "--json"];
        if (operation == "set") args = [.. args, "--device", "Private headphones"];
        Assert.True(CliCommand.TryParse(args, out var command, out string? error), error);
        return command;
    }

    private sealed class RoutingFixture
    {
        internal CliAppRoutingOperation.Target Target { get; } = new(123, "private-player", 42);
        internal List<CycleDevice> Devices { get; } = [new() { Id = "device-private", Name = "Private headphones" }];
        internal bool InventoryComplete { get; init; } = true;
        internal ApplicationDevicePreference Preference { get; init; } = new(true, false, "device-private");
        internal ApplicationDevicePreference? WrittenPreference { get; init; }
        internal ProcessAudioRoutingResult Outcome { get; init; } = ProcessAudioRoutingResult.Applied;
        internal Exception? ChangeError { get; init; }
        internal List<(uint, bool, long?)> Reads { get; } = [];
        internal List<(uint, bool, long?)> Checks { get; } = [];
        internal List<(uint, bool, long, string?)> Writes { get; } = [];
        internal ApplicationRoutingOperations Operations => new((pid, output, started, token) =>
        {
            token.ThrowIfCancellationRequested();
            Reads.Add((pid, output, started));
            return Task.FromResult(new ApplicationRoutingInventory(Preference, new AudioDeviceInventory(Devices, InventoryComplete), started ?? 42));
        }, (pid, output, started, device, token) =>
        {
            token.ThrowIfCancellationRequested();
            Writes.Add((pid, output, started, device));
            return ChangeError == null ? Task.FromResult(new ApplicationRoutingChange(Outcome, WrittenPreference ?? new(true, false, device)))
                : Task.FromException<ApplicationRoutingChange>(ChangeError);
        }, (pid, output, started, token) =>
        {
            token.ThrowIfCancellationRequested();
            Checks.Add((pid, output, started));
            RoutingRole[] roles =
            [
                new(Role.Console, "call-private", new(true, false, null)),
                new(Role.Multimedia, "device-private", new(true, false, null)),
                new(Role.Communications, "call-private", Preference),
            ];
            return Task.FromResult(new ApplicationRoutingCheck(new(pid, started ?? 42, "Discord"), output,
                [.. Devices, new() { Id = "call-private", Name = "Private headset" }], roles, ["device-private"], InventoryComplete));
        });
        internal Task<CliExecutionResult> Execute(CliCommand command) => CliAppRoutingOperation.ExecuteAsync(command, Operations,
            TestContext.Current.CancellationToken, resolveProcess: _ => Target);
    }
}
