using System.Text.Json;
using AudioPilot.Cli;
using AudioPilot.Models;
using AudioPilot.Tests.TestDoubles;

namespace AudioPilot.Tests.Cli;

public sealed class CliMediaSeekTests
{
    [Fact]
    public void PlayerConfigDefaultsToAutomaticAndRejectsInvalidIdentities()
    {
        var settings = new Settings();
        const string key = "media-preferred-player";
        Assert.True(CliConfigManager.TryGet(settings, key, out var value, out _));
        Assert.Equal("auto", value);
        Assert.True(CliConfigManager.TrySet(settings, key, "Player_123!App", out _));
        Assert.True(CliConfigManager.TrySet(settings, "media-player-fallback", "true", out _));
        Assert.False(CliConfigManager.TrySet(settings, key, "abc\nxyz", out _));
        Assert.False(CliConfigManager.TrySet(settings, key, new string('x', 513), out _));
        Assert.False(CliConfigManager.TrySet(settings, key, "abc;PrivateBrowsingAUMID", out _));
        var copy = HotkeysMediaSettings.Clone(settings.Hotkeys.Media);
        Assert.Equal("Player_123!App", copy.PreferredPlayer);
        Assert.True(copy.AllowPlayerFallback);
        Assert.True(CliConfigManager.TrySet(settings, key, "auto", out _));
        Assert.Empty(settings.Hotkeys.Media.PreferredPlayer);
    }

    [Theory]
    [InlineData("forward", null, false, null)]
    [InlineData("backward", "30", true, "30")]
    [InlineData("backward", "500ms", true, "0.5")]
    [InlineData("forward", "100ms", false, "0.1")]
    public async Task ParsesAndAwaitsSeekResult(string direction, string? seconds, bool backward, string? expected)
    {
        string[] args = seconds == null ? ["media", "seek", direction, "--json"] : ["media", "seek", direction, seconds, "--json"];
        Assert.True(CliCommand.TryParse(args, out CliCommand command, out string? error), error);
        var completion = new TaskCompletionSource<MediaSeekResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = new FakeRuntime
        {
            MediaSeekOverride = (reverse, step) =>
            {
                Assert.Equal(backward, reverse);
                Assert.Equal(expected == null ? null : decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), step);
                return completion.Task;
            }
        };

        Task<CliExecutionResult> pending = CliCommandExecutor.ExecuteAsync(command, runtime);
        Assert.False(pending.IsCompleted);
        completion.SetResult(new(false, "media-seek-unavailable", "Seeking unavailable"));
        CliExecutionResult result = await pending;

        Assert.Equal(1, result.ExitCode);
        Assert.NotNull(result.Output);
        using JsonDocument json = JsonDocument.Parse(result.Output);
        Assert.False(json.RootElement.GetProperty("data").GetProperty("success").GetBoolean());
        Assert.Equal("media-seek-unavailable", json.RootElement.GetProperty("data").GetProperty("code").GetString());
    }

    [Fact]
    public void SeekJsonIncludesBothPositionsWithoutInternalTrackMetadata()
    {
        var result = new MediaSeekResult(true, "media-seek-accepted", "Seek forward: 1:24 → 1:34", 94, 84)
        {
            Track = new("Private track title", "Private artist", "Private album", 1),
        };

        string output = CliOutputFormatter.FormatMediaSeek(result, jsonOutput: true);

        using JsonDocument json = JsonDocument.Parse(output);
        JsonElement data = json.RootElement.GetProperty("data");
        Assert.Equal(84, data.GetProperty("previousPositionSeconds").GetDouble());
        Assert.Equal(94, data.GetProperty("targetPositionSeconds").GetDouble());
        Assert.DoesNotContain("Private", output);
        Assert.False(data.TryGetProperty("positionChangeText", out _));
        Assert.False(data.TryGetProperty("track", out _));
    }

    [Fact]
    public async Task MissingPlayerTimelineHasDistinctJsonFailure()
    {
        var runtime = new FakeRuntime
        {
            MediaSeekOverride = (_, _) => Task.FromResult(new MediaSeekResult(false,
                "media-seek-timeline-unavailable", "Player timeline unavailable"))
        };
        Assert.True(CliCommand.TryParse(["media", "seek", "forward", "--json"], out CliCommand command, out _));

        CliExecutionResult result = await CliCommandExecutor.ExecuteAsync(command, runtime);

        Assert.Equal(1, result.ExitCode);
        using JsonDocument json = JsonDocument.Parse(result.Output!);
        JsonElement data = json.RootElement.GetProperty("data");
        Assert.Equal("media-seek-timeline-unavailable", data.GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, data.GetProperty("targetPositionSeconds").ValueKind);
    }

    [Theory]
    [InlineData("1.5m", "90")]
    [InlineData("1m 30s", "90")]
    [InlineData("1:30", "90")]
    [InlineData("100ms", "0.1")]
    [InlineData("500ms", "0.5")]
    [InlineData("60m", "3600")]
    [InlineData("1.5s", "1.5")]
    public void DurationInputIsCanonicalizedForIpcAndConfiguration(string input, string canonical)
    {
        Assert.True(CliCommand.TryParse(["media", "seek", "forward", input], out CliCommand command, out string? error), error);
        Assert.Equal(canonical, command.Value);
        var settings = new Settings();
        Assert.True(CliConfigManager.TrySet(settings, "media-seek-step-seconds", input, out error), error);
        Assert.Equal(decimal.Parse(canonical, System.Globalization.CultureInfo.InvariantCulture), settings.Hotkeys.Media.SeekStepSeconds);
        Assert.True(CliConfigManager.TryGet(settings, "media-seek-step-seconds", out string value, out error), error);
        Assert.Equal(canonical, value);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1.55")]
    [InlineData("99ms")]
    [InlineData("499ms")]
    [InlineData("1,5")]
    [InlineData("3600.1")]
    [InlineData("3601")]
    [InlineData("NaN")]
    [InlineData("99999999999999999")]
    public void RejectsInvalidSeconds(string value)
    {
        Assert.False(CliCommand.TryParse(["media", "seek", "forward", value], out _, out _));
    }

    [Theory]
    [InlineData("sideways")]
    [InlineData("--json")]
    public void RequiresExplicitDirection(string direction)
    {
        Assert.False(CliCommand.TryParse(["media", "seek", direction], out _, out _));
    }

    [Fact]
    public async Task ExecutorValidatesUntrustedPipeValuesBeforeCallingRuntime()
    {
        var runtime = new FakeRuntime { MediaSeekOverride = (_, _) => throw new InvalidOperationException("Must not send") };
        CliExecutionResult result = await CliCommandExecutor.ExecuteAsync(new CliCommand { Action = CliAction.MediaSeek, Value = "-10" }, runtime);
        Assert.Equal(2, result.ExitCode);
    }

    [Theory]
    [InlineData("step", SeekStepOperation.Current)]
    [InlineData("cycle", SeekStepOperation.Cycle)]
    [InlineData("reset", SeekStepOperation.Reset)]
    public async Task SessionStepCommandsRequireTheDesktopAndReturnTheEffectiveDuration(string verb, SeekStepOperation expected)
    {
        Assert.True(CliCommand.TryParse(["media", "seek", verb, "--json"], out var command, out var error), error);
        Assert.True(CliHostUtilities.IsUiOnlyAction(command.Action));
        Assert.False(CliCommand.TryParse(["media", "seek", verb, "5"], out _, out _));
        var runtime = new FakeRuntime { SeekStepOverride = operation => operation == expected ? 1.5m : null };
        var result = await CliCommandExecutor.ExecuteAsync(command, runtime);
        Assert.Equal(0, result.ExitCode);
        using var json = JsonDocument.Parse(result.Output!);
        Assert.Equal(1.5m, json.RootElement.GetProperty("data").GetProperty("seekStepSeconds").GetDecimal());
        Assert.Equal(3, (await CliCommandExecutor.ExecuteAsync(command, new FakeRuntime())).ExitCode);
    }

    [Theory]
    [InlineData("5")]
    [InlineData("0; 5")]
    [InlineData("1m; 60s")]
    [InlineData("5; 1:00; 5000ms")]
    [InlineData("1; 2; 3; 4; 5; 6; 7; 8; 9")]
    [InlineData("5;;10")]
    [InlineData("5;10;")]
    [InlineData("1,5;30")]
    [InlineData("5; 60m 1s")]
    public void InvalidCyclesLeaveTheSavedListIntact(string text)
    {
        var settings = new Settings();
        Assert.False(CliConfigManager.TrySet(settings, "media-seek-cycle-steps", text, out _));
        Assert.Equal(MediaSeekStep.DefaultCycle, settings.Hotkeys.Media.SeekCycleSteps);
    }

    [Fact]
    public void ConfigurationRoundTripsAndRejectsInvalidStep()
    {
        var settings = new Settings();
        Assert.Empty(settings.Hotkeys.Media.SeekForward);
        Assert.Empty(settings.Hotkeys.Media.SeekBackward);
        Assert.Empty(settings.Hotkeys.Media.CycleSeekStep);
        Assert.True(CliConfigManager.TrySet(settings, "cycle-seek-step-hotkey", "Ctrl+Alt+S", out _));
        Assert.True(CliConfigManager.TrySet(settings, "media-seek-cycle-steps", "500ms; 1:30; 60m", out _));
        Assert.True(CliConfigManager.TryGet(settings, "media-seek-cycle-steps", out var cycle, out _));
        Assert.Equal("0.5s; 1m 30s; 60m", cycle);
        Assert.Equal(10, settings.Hotkeys.Media.SeekStepSeconds);
        Assert.True(CliConfigManager.TrySet(settings, "seek-forward-hotkey", "Ctrl+Shift+Right", out _));
        Assert.True(CliConfigManager.TrySet(settings, "seek-backward-hotkey", "Ctrl+Shift+Left", out _));
        Assert.True(CliConfigManager.TrySet(settings, "media-seek-step-seconds", "1.5", out _));
        Assert.False(CliConfigManager.TrySet(settings, "media-seek-step-seconds", "0", out _));

        Settings imported = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(settings.Clone(), SettingsJson.Options), SettingsJson.ImportOptions)!;
        Assert.Equal("Ctrl+Shift+Right", imported.Hotkeys.Media.SeekForward);
        Assert.Equal("Ctrl+Shift+Left", imported.Hotkeys.Media.SeekBackward);
        Assert.Equal(1.5m, imported.Hotkeys.Media.SeekStepSeconds);
        Assert.Equal("Ctrl+Alt+S", imported.Hotkeys.Media.CycleSeekStep);
        Assert.Equal(cycle, imported.Hotkeys.Media.SeekCycleSteps);
    }
}
