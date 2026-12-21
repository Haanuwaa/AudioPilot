using System.Text.Json.Nodes;
using AudioPilot.Cli;
using AudioPilot.CliHost;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using AudioPilot.Tests.TestDoubles;

namespace AudioPilot.Tests.Cli;

public sealed class CliMaintenanceTests
{
    [Theory]
    [InlineData("audio")]
    [InlineData("audio explain --pid 3")]
    [InlineData("audio explain --json --json")]
    [InlineData("app explain")]
    [InlineData("app explain --pid 1 --pid 2")]
    [InlineData("app explain --pid 0")]
    [InlineData("app explain --pid")]
    [InlineData("app explain --process Studio")]
    [InlineData("app explain --pid 3 --input")]
    [InlineData("references")]
    [InlineData("references repair")]
    [InlineData("references check --allow-any-path")]
    [InlineData("references check --redact --redact")]
    public void RejectInvalidQueries(string args)
    {
        Assert.False(CliCommand.TryParse(args.Split(' '), out _, out string? error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public async Task MalformedForwardedPidCannotBroadenTheScopeOfAnExplanation()
    {
        var result = await CliCommandExecutor.ExecuteAsync(new CliCommand { Action = CliAction.AppExplain, Key = "name:Studio" }, new FakeRuntime());
        Assert.Equal(2, result.ExitCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReferencesCheckReadsSavedSettingsAndRedactsUnavailableDevices(bool missing)
    {
        Assert.True(CliCommand.TryParse(["references", "check", "--redact", "--json"], out var command, out string? error), error);
        Assert.True(CliCommand.TryFromPipePayload(command.ToPipePayload(), out var forwarded));
        Assert.Equal(CliAction.ReferencesCheck, forwarded.Action);
        Assert.False(CliHostRuntime.RequiresMutationLease(forwarded));
        Assert.False(CliHostUtilities.IsUiOnlyAction(forwarded.Action));
        using var directory = new TestScopedDirectory(nameof(CliMaintenanceTests));
        var settings = new SettingsService(Path.Combine(directory.Root, "saved"), Path.Combine(directory.Root, "fallback"));
        var saved = new Settings();
        var device = new CycleDevice { Id = "private-endpoint", Name = "Private device" };
        saved.DeviceSwitching.Output.CycleDevices.Add(device);
        settings.SaveSettings(saved);
        using var runner = new LocalHeadlessCommandRunner(new LocalHeadlessCommandRunner.RuntimeServiceFactories(
            CreateSettingsService: () => settings,
            CreateAudioService: () => throw new InvalidOperationException("Must not create audio."),
            CreateStartupService: () => throw new InvalidOperationException("Must not change startup.")),
            new LocalHeadlessCommandRunner.AudioOverrides(GetActiveOutputDeviceInfos: () => missing ? [] : [device],
                GetActiveInputDeviceInfos: static () => []));
        var result = await runner.ExecuteAsync(forwarded);
        Assert.Equal(missing ? 5 : 0, result.ExitCode);
        var data = JsonNode.Parse(result.Output!)!["data"]!;
        Assert.True(data["complete"]!.GetValue<bool>());
        Assert.Equal(missing ? 1 : 0, data["references"]!.AsArray().Count);
        Assert.DoesNotContain("private", result.Output, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(device.Id, Assert.Single(settings.LoadSettingsReadOnly().DeviceSwitching.Output.CycleDevices).Id);
    }

    [Fact]
    public async Task PartialReferenceInventoryIsReportedAsIncomplete()
    {
        var settings = new Settings();
        settings.DeviceSwitching.Input.CycleDevices.Add(new() { Id = "unreadable" });
        var result = await CliReferenceCheck.RunAsync(settings, output => new AudioDeviceInventory([], output),
            jsonOutput: true, redactOutput: true, TestContext.Current.CancellationToken);
        Assert.Equal(3, result.ExitCode);
        Assert.Contains("references-incomplete", result.Output);
        Assert.Contains("unknown", result.Output);
    }
}
