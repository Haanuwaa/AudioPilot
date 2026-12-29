using System.Text.Json.Nodes;
using AudioPilot.Cli;
using AudioPilot.CliHost;
using AudioPilot.Models;
using AudioPilot.Tests.TestDoubles;

namespace AudioPilot.Tests.Cli;

[Collection("RuntimeTuningConfigIsolation")]
public sealed partial class LocalHeadlessCommandRunnerTests
{
    [Theory]
    [InlineData(CliAction.MuteOutputOn, "mute-output-set-failed")]
    [InlineData(CliAction.MuteInputOn, "mute-input-set-failed")]
    public async Task ExecuteAsync_MuteReportsAudioServiceFailure(CliAction action, string expectedCode)
    {
        using var audioService = new AudioDeviceService(new FakeInputListenPropertyWriter());
        audioService.Dispose();
        using var runner = new LocalHeadlessCommandRunner(new LocalHeadlessCommandRunner.RuntimeServiceFactories(
            CreateAudioService: () => audioService));

        CliExecutionResult result = await runner.ExecuteAsync(new CliCommand { Action = action, JsonOutput = true });

        Assert.Equal(3, result.ExitCode);
        JsonObject root = JsonNode.Parse(result.Output!)!.AsObject();
        Assert.False(root["ok"]!.GetValue<bool>());
        Assert.Equal(expectedCode, root["error"]!["code"]!.GetValue<string>());
        JsonObject history = JsonNode.Parse(runner.GetDiagnosticsHistory(jsonOutput: true, limit: 1, type: null, redactOutput: true))!.AsObject();
        Assert.False(Assert.Single(history["data"]!["entries"]!.AsArray())!["success"]!.GetValue<bool>());
    }


    [Fact]
    public async Task ExecuteAsync_MuteInputOnJson_ReturnsErrorEnvelope_WhenAudioWriteThrows()
    {
        using var scope = new HeadlessRunnerScope(
            new Settings(),
            audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
                TrySetMicrophoneMute: static _ => throw new InvalidOperationException("boom")));

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand
        {
            Action = CliAction.MuteInputOn,
            JsonOutput = true,
        });

        Assert.Equal(3, result.ExitCode);
        Assert.NotNull(result.Output);

        JsonObject parsed = JsonNode.Parse(result.Output!)!.AsObject();
        Assert.Equal("1.0.0", parsed["schemaVersion"]?.GetValue<string>());
        Assert.False(parsed["ok"]?.GetValue<bool>());
        Assert.Equal("mute-input-set-failed", parsed["error"]?["code"]?.GetValue<string>());
        Assert.Equal(3, parsed["error"]?["exitCode"]?.GetValue<int>());
    }

    [Theory]
    [InlineData("set-cap", "30", 30, false)]
    [InlineData("set-balance", "center", 90, true)]
    [InlineData("remove", null, null, true)]
    public async Task CycleEditAppliesCommittedPolicyBeforeCommandEnds(string action, string? value, int? expectedCap, bool center)
    {
        var settings = new Settings();
        var device = new CycleDevice { Id = "output-test", Name = "Test", MaxVolumePercent = 90, StereoBalancePercent = 20 };
        settings.DeviceSwitching.Output.CycleDevices = [device];
        decimal? cap = null;
        bool recenter = false;
        using var scope = new HeadlessRunnerScope(settings, audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
            GetActiveOutputDeviceInfos: () => [device.Clone()],
            ApplyOutputPolicy: audio =>
            {
                cap = audio.GetOutputVolumeCap(device.Id);
                recenter = audio.HasPendingStereoRecenter;
            }));
        string[] args = value == null ? ["cycle", action, "output", device.Id, "--json"] : ["cycle", action, "output", device.Id, value, "--json"];
        Assert.True(CliCommand.TryParse(args, out var command, out var error), error);
        var result = await scope.Runner.ExecuteAsync(command);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal((decimal?)expectedCap, cap);
        Assert.Equal(center, recenter);
    }

    [Theory]
    [InlineData(CliAction.MuteInputOn)]
    [InlineData(CliAction.MuteOutputOn)]
    [InlineData(CliAction.MuteInputOff)]
    [InlineData(CliAction.MuteOutputOff)]
    public async Task MuteWriteWithoutReadbackReportsUnknown(CliAction action)
    {
        using var scope = new HeadlessRunnerScope(new Settings(), audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
            TrySetMicrophoneMute: _ => true, TrySetPlaybackMute: _ => true,
            ReadScopeMute: _ => ScopeMute.Unavailable));
        var result = await scope.Runner.ExecuteAsync(new CliCommand { Action = action, JsonOutput = true });
        Assert.Equal(3, result.ExitCode);
        Assert.Equal("mute-state-unknown", JsonNode.Parse(result.Output!)!["error"]!["code"]!.GetValue<string>());
    }

    [Fact]
    public async Task ExecuteAsync_MuteInputOnJson_ReturnsStatusEnvelope_WhenMuteSucceeds()
    {
        bool muted = false;
        using var scope = new HeadlessRunnerScope(
            new Settings(),
            audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
                TrySetMicrophoneMute: enabled =>
                {
                    muted = enabled;
                    return true;
                },
                ReadScopeMute: _ => muted ? ScopeMute.Muted : ScopeMute.Unmuted));

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand
        {
            Action = CliAction.MuteInputOn,
            JsonOutput = true,
        });

        Assert.Equal(0, result.ExitCode);
        Assert.NotNull(result.Output);

        JsonObject parsed = JsonNode.Parse(result.Output!)!.AsObject();
        Assert.Equal("1.0.0", parsed["schemaVersion"]?.GetValue<string>());
        Assert.Equal("input", parsed["data"]?["target"]?.GetValue<string>());
        Assert.True(parsed["data"]?["enabled"]?.GetValue<bool>());
        Assert.Equal("mute-input-status", parsed["data"]?["diagCode"]?.GetValue<string>());
    }

    [Fact]
    public async Task ExecuteAsync_MuteOutputToggle_ReturnsTextError_WhenMuteLookupThrows()
    {
        using var scope = new HeadlessRunnerScope(
            new Settings(),
            audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
                ReadScopeMute: static _ => throw new InvalidOperationException("boom")));

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand
        {
            Action = CliAction.MuteOutputToggle,
        });

        Assert.Equal(3, result.ExitCode);
        Assert.Equal("[diag-code:mute-output-toggle-failed] Failed to toggle output mute.", result.Output);
    }

    [Theory]
    [InlineData(CliAction.DeafenOn)]
    [InlineData(CliAction.DeafenOff)]
    [InlineData(CliAction.DeafenToggle)]
    public async Task HeadlessRunnerCannotImpersonateAnOwnedDeafenSession(CliAction action)
    {
        List<bool> writes = [];
        using var scope = new HeadlessRunnerScope(new Settings(), audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
            ReadScopeMute: _ => ScopeMute.Muted,
            TrySetMicrophoneMute: enabled => { writes.Add(enabled); return true; },
            TrySetPlaybackMute: enabled => { writes.Add(enabled); return true; }));
        var result = await scope.Runner.ExecuteAsync(new CliCommand { Action = action, JsonOutput = true });
        Assert.Equal(3, result.ExitCode);
        Assert.Empty(writes);
    }

    [Theory]
    [InlineData(CliAction.MuteOutputToggle, true)]
    [InlineData(CliAction.MuteInputToggle, false)]
    public async Task MixedScopeToggleMutesFirstAndRequiresAnObservedScope(CliAction action, bool playback)
    {
        List<(bool Playback, bool Muted)> writes = [];
        var state = ScopeMute.Partial;
        bool Write(bool output, bool muted)
        {
            writes.Add((output, muted));
            state = muted ? ScopeMute.Muted : ScopeMute.Unmuted;
            return true;
        }
        using var scope = new HeadlessRunnerScope(new Settings(), audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
            ReadScopeMute: output => output == playback ? state : ScopeMute.Unavailable,
            TrySetMicrophoneMute: enabled => Write(false, enabled),
            TrySetPlaybackMute: enabled => Write(true, enabled)));
        var command = new CliCommand { Action = action, JsonOutput = true };
        foreach (bool expected in new[] { true, false })
        {
            var result = await scope.Runner.ExecuteAsync(command);
            Assert.Equal(0, result.ExitCode);
            Assert.Equal(expected, JsonNode.Parse(result.Output!)!["data"]!["enabled"]!.GetValue<bool>());
        }
        state = ScopeMute.Unavailable;
        Assert.Equal(3, (await scope.Runner.ExecuteAsync(command)).ExitCode);
        Assert.Equal([(playback, true), (playback, false)], writes);
    }

    [Fact]
    public async Task ExecuteAsync_ListenOnJson_ReturnsErrorEnvelope_WhenAudioWriteThrows()
    {
        using var scope = new HeadlessRunnerScope(
            new Settings(),
            audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
                TrySetListenToInput: static _ => throw new InvalidOperationException("boom")));

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand
        {
            Action = CliAction.ListenOn,
            JsonOutput = true,
        });

        Assert.Equal(3, result.ExitCode);
        Assert.NotNull(result.Output);

        JsonObject parsed = JsonNode.Parse(result.Output!)!.AsObject();
        Assert.Equal("1.0.0", parsed["schemaVersion"]?.GetValue<string>());
        Assert.False(parsed["ok"]?.GetValue<bool>());
        Assert.Equal("listen-set-failed", parsed["error"]?["code"]?.GetValue<string>());
        Assert.Equal(3, parsed["error"]?["exitCode"]?.GetValue<int>());
    }

    [Fact]
    public async Task ExecuteAsync_ListenToggle_ReturnsTextError_WhenAudioToggleThrows()
    {
        using var scope = new HeadlessRunnerScope(
            new Settings(),
            audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
                TryToggleListenToInput: static () => throw new InvalidOperationException("boom")));

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand
        {
            Action = CliAction.ListenToggle,
        });

        Assert.Equal(3, result.ExitCode);
        Assert.Equal("[diag-code:listen-toggle-failed] Failed to toggle input listen state.", result.Output);
    }

    [Theory]
    [InlineData(CliAction.ListenOn, false)]
    [InlineData(CliAction.ListenToggle, false)]
    [InlineData(CliAction.ListenOn, true)]
    [InlineData(CliAction.ListenToggle, true)]
    public async Task ExecuteAsync_ListenHonorsConfiguredMonitorOutputPreference(CliAction action, bool outputAvailable)
    {
        var settings = new Settings();
        settings.Hotkeys.Listen.MonitorOutputDeviceId = "preferred-headset";
        settings.Hotkeys.Listen.MonitorOutputDeviceName = "Headphones";
        settings.Hotkeys.Listen.MonitorOutputDeviceStableId = "stable-headset";

        var resolver = new FakeInputListenAudioDeviceResolver
        {
            DefaultRecordingEndpoint = new FakeAudioEndpointInfo("mic", "Microphone"),
            DefaultPlaybackEndpoint = new FakeAudioEndpointInfo("speakers", "Speakers"),
        };
        if (outputAvailable)
        {
            resolver.PlaybackEndpointsById["preferred-headset"] = new FakeAudioEndpointInfo("preferred-headset", "Headphones");
        }

        var writer = new FakeInputListenPropertyWriter();
        var reader = new QueueInputListenPropertyReader();
        if (outputAvailable || action == CliAction.ListenToggle)
        {
            reader.ListenEnabledResults.Enqueue((true, false, null));
            reader.RenderTargetResults.Enqueue((true, null, null));
        }

        if (outputAvailable)
        {
            reader.ListenEnabledResults.Enqueue((true, true, null));
            reader.RenderTargetResults.Enqueue((true, "preferred-headset", null));
            reader.ListenEnabledResults.Enqueue((true, true, null));
            reader.RenderTargetResults.Enqueue((true, "preferred-headset", null));
        }

        using var scope = new HeadlessRunnerScope(
            settings,
            audioService: new AudioDeviceService(writer, reader, resolver));

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand { Action = action });

        if (outputAvailable)
        {
            Assert.Equal(0, result.ExitCode);
            Assert.Equal("preferred-headset", writer.LastRenderDeviceId);
            Assert.Contains("listen to input: enabled", result.Output);
            Assert.Contains("listen monitor target output: Headphones", result.Output);
        }
        else
        {
            Assert.Equal(3, result.ExitCode);
            Assert.Equal(0, writer.Calls);
            Assert.Equal(0, resolver.GetDefaultPlaybackEndpointCalls);
        }
    }

    [Fact]
    public async Task ExecuteAsync_VolumeGetOutputJson_ReturnsVolumeSnapshot()
    {
        using var scope = new HeadlessRunnerScope(
            new Settings(),
            audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
                GetDefaultPlaybackVolume: static () => (true, 72.2f, false)));

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand
        {
            Action = CliAction.VolumeGetOutput,
            JsonOutput = true,
        });

        Assert.Equal(0, result.ExitCode);
        JsonObject parsed = JsonNode.Parse(result.Output!)!.AsObject();
        Assert.True(parsed["data"]?["success"]?.GetValue<bool>());
        Assert.Equal("output", parsed["data"]?["kind"]?.GetValue<string>());
        Assert.Equal(72.2, parsed["data"]?["percent"]?.GetValue<double>() ?? -1, 3);
        Assert.False(parsed["data"]?["muted"]?.GetValue<bool>());
        Assert.Equal("volume-get-success", parsed["data"]?["diagCode"]?.GetValue<string>());
    }

    [Fact]
    public async Task ExecuteAsync_VolumeSetInput_ReturnsAppliedVolume()
    {
        using var scope = new HeadlessRunnerScope(
            new Settings(),
            audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
                TrySetCaptureVolume: static percent => (true, percent, percent <= 0f)));

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand
        {
            Action = CliAction.VolumeSetInput,
            Value = "15",
        });

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("[diag-code:volume-set-success] Input volume 15% (unmuted).", result.Output);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_VolumeGetOutputWithDeviceId_ReturnsTargetedVolumeSnapshot(bool redactOutput)
    {
        using var scope = new HeadlessRunnerScope(
            new Settings(),
            audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
                GetPlaybackVolumeByDeviceId: static deviceId => deviceId == "out-2" ? (true, 40f, true) : (false, 0f, false)));

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand
        {
            Action = CliAction.VolumeGetOutput,
            Key = CliDeviceSelectorResolver.EncodeExactId("out-2"),
            JsonOutput = true,
            RedactOutput = redactOutput,
        });

        Assert.Equal(0, result.ExitCode);
        JsonObject parsed = JsonNode.Parse(result.Output!)!.AsObject();
        Assert.Equal(CliOutputFormatter.FormatDeviceId("out-2", redactOutput), parsed["data"]?["deviceId"]?.GetValue<string>());
        Assert.Equal(40, parsed["data"]?["percent"]?.GetValue<int>());
        Assert.True(parsed["data"]?["muted"]?.GetValue<bool>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_VolumeSetInputWithDeviceId_ReturnsTargetedText(bool redactOutput)
    {
        using var scope = new HeadlessRunnerScope(
            new Settings(),
            audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
                TrySetCaptureVolumeByDeviceId: static (deviceId, percent) => deviceId == "in-5" ? (true, percent, false) : (false, 0f, false)));

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand
        {
            Action = CliAction.VolumeSetInput,
            Key = CliDeviceSelectorResolver.EncodeExactId("in-5"),
            Value = "22",
            RedactOutput = redactOutput,
        });

        Assert.Equal(0, result.ExitCode);
        Assert.Equal($"[diag-code:volume-set-success] Input volume 22% (unmuted) for device '{CliOutputFormatter.FormatDeviceId("in-5", redactOutput)}'.", result.Output);
    }

    [Fact]
    public async Task ExecuteAsync_VolumeGetOutputWithDeviceName_ResolvesExactActiveName()
    {
        using var scope = new HeadlessRunnerScope(
            new Settings(),
            audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
                GetActiveOutputDeviceInfos: static () =>
                [
                    new CycleDevice { Id = "out-2", Name = "Speakers" },
                ],
                GetPlaybackVolumeByDeviceId: static deviceId => deviceId == "out-2" ? (true, 40f, false) : (false, 0f, false)));

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand
        {
            Action = CliAction.VolumeGetOutput,
            Key = CliDeviceSelectorResolver.EncodeExactName("Speakers"),
            JsonOutput = true,
        });

        Assert.Equal(0, result.ExitCode);
        JsonObject parsed = JsonNode.Parse(result.Output!)!.AsObject();
        Assert.Equal("out-2", parsed["data"]?["deviceId"]?.GetValue<string>());
        Assert.Equal(40, parsed["data"]?["percent"]?.GetValue<int>());
    }

    [Fact]
    public async Task ExecuteAsync_VolumeGetOutputWithAmbiguousDeviceName_ReturnsFailure()
    {
        using var scope = new HeadlessRunnerScope(
            new Settings(),
            audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
                GetActiveOutputDeviceInfos: static () =>
                [
                    new CycleDevice { Id = "out-1", Name = "Speakers" },
                    new CycleDevice { Id = "out-2", Name = "Speakers" },
                ]));

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand
        {
            Action = CliAction.VolumeGetOutput,
            Key = CliDeviceSelectorResolver.EncodeExactName("Speakers"),
        });

        Assert.Equal(3, result.ExitCode);
        Assert.Equal("[diag-code:volume-get-failed] output device selector 'Speakers' is ambiguous. Matching IDs: out-1, out-2.", result.Output);
    }

    [Fact]
    public async Task ExecuteAsync_VolumeGetInput_ReturnsFailure_WhenDeviceIsUnavailable()
    {
        using var scope = new HeadlessRunnerScope(
            new Settings(),
            audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
                GetDefaultCaptureVolume: static () => (false, 0f, false),
                HasDefaultInputDevice: static () => false));

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand
        {
            Action = CliAction.VolumeGetInput,
        });

        Assert.Equal(3, result.ExitCode);
        Assert.Equal("[diag-code:volume-get-failed] No default input device is available.", result.Output);
    }

    [Fact]
    public async Task ExecuteAsync_MuteInputOn_RecordsDiagnosticsHistoryAndSupportsDetailLookup()
    {
        bool muted = false;
        using var scope = new HeadlessRunnerScope(
            new Settings(),
            audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
                TrySetMicrophoneMute: enabled =>
                {
                    muted = enabled;
                    return true;
                },
                ReadScopeMute: _ => muted ? ScopeMute.Muted : ScopeMute.Unmuted));

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand
        {
            Action = CliAction.MuteInputOn,
            JsonOutput = true,
        });

        Assert.Equal(0, result.ExitCode);

        string historyJson = scope.Runner.GetDiagnosticsHistory(jsonOutput: true, limit: 10, type: "mute", redactOutput: false);
        JsonObject history = JsonNode.Parse(historyJson)!.AsObject();
        JsonNode entry = Assert.IsType<JsonObject>(Assert.Single(Assert.IsType<JsonArray>(history["data"]?["entries"])));

        Assert.Equal("mute", entry["kind"]?.GetValue<string>());
        Assert.Equal("mute-input-on", entry["action"]?.GetValue<string>());
        Assert.True(entry["success"]?.GetValue<bool>());
        Assert.Equal("input", entry["target"]?.GetValue<string>());

        string opId = entry["opId"]?.GetValue<string>() ?? throw new InvalidOperationException("Missing opId in history entry.");
        var (found, detailJson) = scope.Runner.GetDiagnosticsHistoryDetail(opId, jsonOutput: true, redactOutput: false);

        Assert.True(found);
        JsonObject detail = JsonNode.Parse(detailJson)!.AsObject();
        Assert.Equal(opId, detail["data"]?["opId"]?.GetValue<string>());
        Assert.Equal("mute-input-on", detail["data"]?["action"]?.GetValue<string>());
        Assert.True(detail["data"]?["enabled"]?.GetValue<bool>());
    }

}
