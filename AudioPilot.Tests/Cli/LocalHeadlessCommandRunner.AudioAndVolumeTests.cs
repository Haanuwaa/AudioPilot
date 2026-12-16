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
    [InlineData(CliAction.MuteSoundOn, "mute-sound-set-failed")]
    [InlineData(CliAction.MuteMicOn, "mute-mic-set-failed")]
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
    public async Task ExecuteAsync_MuteMicOnJson_ReturnsErrorEnvelope_WhenAudioWriteThrows()
    {
        using var scope = new HeadlessRunnerScope(
            new Settings(),
            audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
                TrySetMicrophoneMute: static _ => throw new InvalidOperationException("boom")));

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand
        {
            Action = CliAction.MuteMicOn,
            JsonOutput = true,
        });

        Assert.Equal(3, result.ExitCode);
        Assert.NotNull(result.Output);

        JsonObject parsed = JsonNode.Parse(result.Output!)!.AsObject();
        Assert.Equal("1.0.0", parsed["schemaVersion"]?.GetValue<string>());
        Assert.False(parsed["ok"]?.GetValue<bool>());
        Assert.Equal("mute-mic-set-failed", parsed["error"]?["code"]?.GetValue<string>());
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
    [InlineData(CliAction.MuteMicOn)]
    [InlineData(CliAction.MuteSoundOn)]
    [InlineData(CliAction.DeafenOn)]
    [InlineData(CliAction.MuteMicOff)]
    [InlineData(CliAction.MuteSoundOff)]
    [InlineData(CliAction.DeafenOff)]
    public async Task MuteWriteWithoutReadbackReportsUnknown(CliAction action)
    {
        using var scope = new HeadlessRunnerScope(new Settings(), audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
            TrySetMicrophoneMute: _ => true, TrySetPlaybackMute: _ => true,
            GetDefaultCaptureMute: () => null, GetDefaultPlaybackMute: () => null));
        var result = await scope.Runner.ExecuteAsync(new CliCommand { Action = action, JsonOutput = true });
        Assert.Equal(3, result.ExitCode);
        Assert.Equal("mute-state-unknown", JsonNode.Parse(result.Output!)!["error"]!["code"]!.GetValue<string>());
    }

    [Fact]
    public async Task ExecuteAsync_MuteMicOnJson_ReturnsStatusEnvelope_WhenMuteSucceeds()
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
                GetDefaultCaptureMute: () => muted));

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand
        {
            Action = CliAction.MuteMicOn,
            JsonOutput = true,
        });

        Assert.Equal(0, result.ExitCode);
        Assert.NotNull(result.Output);

        JsonObject parsed = JsonNode.Parse(result.Output!)!.AsObject();
        Assert.Equal("1.0.0", parsed["schemaVersion"]?.GetValue<string>());
        Assert.Equal("mic", parsed["data"]?["target"]?.GetValue<string>());
        Assert.True(parsed["data"]?["enabled"]?.GetValue<bool>());
        Assert.Equal("mute-mic-status", parsed["data"]?["diagCode"]?.GetValue<string>());
    }

    [Fact]
    public async Task ExecuteAsync_MuteSoundToggle_ReturnsTextError_WhenMuteLookupThrows()
    {
        using var scope = new HeadlessRunnerScope(
            new Settings(),
            audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
                GetDefaultPlaybackMute: static () => throw new InvalidOperationException("boom")));

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand
        {
            Action = CliAction.MuteSoundToggle,
        });

        Assert.Equal(3, result.ExitCode);
        Assert.Equal("[diag-code:mute-sound-toggle-failed] Failed to toggle playback mute.", result.Output);
    }

    [Fact]
    public async Task DeafenPlaybackFailureReportsPartialChangeWithoutUndoingMicrophoneMute()
    {
        List<bool> writes = [];
        using var scope = new HeadlessRunnerScope(new Settings(), audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
            TrySetMicrophoneMute: enabled => { writes.Add(enabled); return true; },
            TrySetPlaybackMute: _ => false));
        var result = await scope.Runner.ExecuteAsync(new CliCommand { Action = CliAction.DeafenOn, JsonOutput = true });
        Assert.Equal(3, result.ExitCode);
        Assert.Equal([true], writes);
        Assert.Contains("Check both before retrying", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SetDeafenAsync_StillAppliesPlaybackMute_WhenMicrophoneMuteFails()
    {
        bool soundCalled = false;
        bool soundState = false;
        using var scope = new HeadlessRunnerScope(
            new Settings(),
            audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
                TrySetMicrophoneMute: static _ => false,
                TrySetPlaybackMute: enabled =>
                {
                    soundCalled = true;
                    soundState = enabled;
                    return true;
                }));

        bool success = await scope.Runner.SetDeafenAsync(true);

        Assert.False(success);
        Assert.True(soundCalled);
        Assert.True(soundState);
    }

    [Fact]
    public async Task SetDeafenAsync_ReturnsFalseAndRecordsHistory_WhenAudioThrows()
    {
        using var scope = new HeadlessRunnerScope(
            new Settings(),
            audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
                TrySetMicrophoneMute: static _ => throw new InvalidOperationException("boom")));

        bool success = await scope.Runner.SetDeafenAsync(true);

        Assert.False(success);
        JsonObject history = JsonNode.Parse(scope.Runner.GetDiagnosticsHistory(jsonOutput: true, limit: 1, type: null, redactOutput: true))!.AsObject();
        Assert.False(Assert.Single(history["data"]!["entries"]!.AsArray())!["success"]!.GetValue<bool>());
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
        if (action == CliAction.ListenToggle)
        {
            reader.ListenEnabledResults.Enqueue((true, false, null));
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
    public async Task ExecuteAsync_VolumeGetMasterJson_ReturnsVolumeSnapshot()
    {
        using var scope = new HeadlessRunnerScope(
            new Settings(),
            audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
                GetDefaultPlaybackVolume: static () => (true, 72.2f, false)));

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand
        {
            Action = CliAction.VolumeGetMaster,
            JsonOutput = true,
        });

        Assert.Equal(0, result.ExitCode);
        JsonObject parsed = JsonNode.Parse(result.Output!)!.AsObject();
        Assert.True(parsed["data"]?["success"]?.GetValue<bool>());
        Assert.Equal("master", parsed["data"]?["kind"]?.GetValue<string>());
        Assert.Equal(72.2, parsed["data"]?["percent"]?.GetValue<double>() ?? -1, 3);
        Assert.False(parsed["data"]?["muted"]?.GetValue<bool>());
        Assert.Equal("volume-get-success", parsed["data"]?["diagCode"]?.GetValue<string>());
    }

    [Fact]
    public async Task ExecuteAsync_VolumeSetMic_ReturnsAppliedVolume()
    {
        using var scope = new HeadlessRunnerScope(
            new Settings(),
            audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
                TrySetCaptureVolume: static percent => (true, percent, percent <= 0f)));

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand
        {
            Action = CliAction.VolumeSetMic,
            Value = "15",
        });

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("[diag-code:volume-set-success] Microphone volume 15% (unmuted).", result.Output);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_VolumeGetMasterWithDeviceId_ReturnsTargetedVolumeSnapshot(bool redactOutput)
    {
        using var scope = new HeadlessRunnerScope(
            new Settings(),
            audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
                GetPlaybackVolumeByDeviceId: static deviceId => deviceId == "out-2" ? (true, 40f, true) : (false, 0f, false)));

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand
        {
            Action = CliAction.VolumeGetMaster,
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
    public async Task ExecuteAsync_VolumeSetMicWithDeviceId_ReturnsTargetedText(bool redactOutput)
    {
        using var scope = new HeadlessRunnerScope(
            new Settings(),
            audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
                TrySetCaptureVolumeByDeviceId: static (deviceId, percent) => deviceId == "in-5" ? (true, percent, false) : (false, 0f, false)));

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand
        {
            Action = CliAction.VolumeSetMic,
            Key = CliDeviceSelectorResolver.EncodeExactId("in-5"),
            Value = "22",
            RedactOutput = redactOutput,
        });

        Assert.Equal(0, result.ExitCode);
        Assert.Equal($"[diag-code:volume-set-success] Microphone volume 22% (unmuted) for device '{CliOutputFormatter.FormatDeviceId("in-5", redactOutput)}'.", result.Output);
    }

    [Fact]
    public async Task ExecuteAsync_VolumeGetMasterWithDeviceName_ResolvesExactActiveName()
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
            Action = CliAction.VolumeGetMaster,
            Key = CliDeviceSelectorResolver.EncodeExactName("Speakers"),
            JsonOutput = true,
        });

        Assert.Equal(0, result.ExitCode);
        JsonObject parsed = JsonNode.Parse(result.Output!)!.AsObject();
        Assert.Equal("out-2", parsed["data"]?["deviceId"]?.GetValue<string>());
        Assert.Equal(40, parsed["data"]?["percent"]?.GetValue<int>());
    }

    [Fact]
    public async Task ExecuteAsync_VolumeGetMasterWithAmbiguousDeviceName_ReturnsFailure()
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
            Action = CliAction.VolumeGetMaster,
            Key = CliDeviceSelectorResolver.EncodeExactName("Speakers"),
        });

        Assert.Equal(3, result.ExitCode);
        Assert.Equal("[diag-code:volume-get-failed] output device selector 'Speakers' is ambiguous. Matching IDs: out-1, out-2.", result.Output);
    }

    [Fact]
    public async Task ExecuteAsync_VolumeGetMic_ReturnsFailure_WhenDeviceIsUnavailable()
    {
        using var scope = new HeadlessRunnerScope(
            new Settings(),
            audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
                GetDefaultCaptureVolume: static () => (false, 0f, false),
                HasDefaultInputDevice: static () => false));

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand
        {
            Action = CliAction.VolumeGetMic,
        });

        Assert.Equal(3, result.ExitCode);
        Assert.Equal("[diag-code:volume-get-failed] No default recording device is available.", result.Output);
    }

    [Fact]
    public async Task ExecuteAsync_MuteMicOn_RecordsDiagnosticsHistoryAndSupportsDetailLookup()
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
                GetDefaultCaptureMute: () => muted));

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand
        {
            Action = CliAction.MuteMicOn,
            JsonOutput = true,
        });

        Assert.Equal(0, result.ExitCode);

        string historyJson = scope.Runner.GetDiagnosticsHistory(jsonOutput: true, limit: 10, type: "mute", redactOutput: false);
        JsonObject history = JsonNode.Parse(historyJson)!.AsObject();
        JsonNode entry = Assert.IsType<JsonObject>(Assert.Single(Assert.IsType<JsonArray>(history["data"]?["entries"])));

        Assert.Equal("mute", entry["kind"]?.GetValue<string>());
        Assert.Equal("mute-mic-on", entry["action"]?.GetValue<string>());
        Assert.True(entry["success"]?.GetValue<bool>());
        Assert.Equal("mic", entry["target"]?.GetValue<string>());

        string opId = entry["opId"]?.GetValue<string>() ?? throw new InvalidOperationException("Missing opId in history entry.");
        var (found, detailJson) = scope.Runner.GetDiagnosticsHistoryDetail(opId, jsonOutput: true, redactOutput: false);

        Assert.True(found);
        JsonObject detail = JsonNode.Parse(detailJson)!.AsObject();
        Assert.Equal(opId, detail["data"]?["opId"]?.GetValue<string>());
        Assert.Equal("mute-mic-on", detail["data"]?["action"]?.GetValue<string>());
        Assert.True(detail["data"]?["enabled"]?.GetValue<bool>());
    }

}
