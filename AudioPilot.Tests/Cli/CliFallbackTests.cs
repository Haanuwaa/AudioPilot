using System.Text.Json.Nodes;
using AudioPilot.Cli;
using AudioPilot.CliHost;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Cli;

public sealed class CliFallbackTests
{
    [Fact]
    public async Task HeadlessStatusReadsOnlySavedPolicy()
    {
        using var directory = new TestScopedDirectory(nameof(CliFallbackTests));
        var settings = new SettingsService(Path.Combine(directory.Root, "saved"), Path.Combine(directory.Root, "fallback"));
        var saved = new Settings();
        saved.DeviceSwitching.Fallback.Output = true;
        saved.DeviceSwitching.Output.CycleDevices.Add(new() { Id = "secret-endpoint", Name = "private-device" });
        settings.SaveSettings(saved);
        using var runner = new LocalHeadlessCommandRunner(new LocalHeadlessCommandRunner.RuntimeServiceFactories(
            CreateSettingsService: () => settings,
            CreateAudioService: () => throw new InvalidOperationException("Must not create audio."),
            CreateStartupService: () => throw new InvalidOperationException("Must not change startup.")));
        Assert.True(CliCommand.TryParse(["fallback", "status", "--redact", "--json"], out var command, out string? error), error);
        Assert.True(CliCommand.TryFromPipePayload(command.ToPipePayload(), out var forwarded));
        Assert.Equal(CliAction.FallbackStatus, forwarded.Action);
        Assert.True(forwarded.RedactOutput);
        Assert.False(CliHostRuntime.RequiresMutationLease(forwarded));
        var result = await runner.ExecuteAsync(forwarded);
        Assert.Equal(0, result.ExitCode);
        var data = JsonNode.Parse(result.Output!)!["data"]!;
        Assert.False(data["desktopRunning"]!.GetValue<bool>());
        Assert.Equal("offline", data["output"]!["state"]!.GetValue<string>());
        Assert.Equal(1, data["output"]!["configuredCount"]!.GetValue<int>());
        Assert.Null(data["output"]!["eligible"]);
        Assert.Equal("disabled", data["input"]!["state"]!.GetValue<string>());
        Assert.DoesNotContain("secret-endpoint", result.Output);
        Assert.DoesNotContain("private-device", result.Output);
    }

    [Theory]
    [InlineData("fallback")]
    [InlineData("fallback", "enable")]
    [InlineData("fallback", "status", "output")]
    [InlineData("fallback", "status", "--json", "--json")]
    [InlineData("fallback", "status", "--allow-any-path")]
    public void RejectsInvalidArguments(params string[] args)
    {
        Assert.False(CliCommand.TryParse(args, out _, out string? error));
        Assert.False(string.IsNullOrEmpty(error));
    }
}
