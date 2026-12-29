using System.Text.Json.Nodes;
using AudioPilot.Cli;
using AudioPilot.Models;

namespace AudioPilot.Tests.Cli;

public sealed class CliDevicePrivacyTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CombinedConflictWarningsRedactEveryApplicationAndNetwork(bool jsonOutput)
    {
        var routine = new AudioRoutine
        {
            Id = "one",
            OutputVolumePercent = 20,
            Triggers = [
            new() { Kind = RoutineTriggerKind.Application, AppPath = @"C:\Apps\PrivateFirst.exe" },
            new() { Kind = RoutineTriggerKind.Application, ApplicationMode = ApplicationTriggerMode.AppExit, AppPath = @"C:\Apps\Private conflicts with Owner.exe" },
            new() { Kind = RoutineTriggerKind.Network, NetworkName = "Private network" }],
        };
        var second = routine.Clone(); second.Id = "two"; second.OutputVolumePercent = 40;
        string original = CliOutputFormatter.FormatRoutineList([routine, second], jsonOutput, redactOutput: false);
        Assert.Contains("Application exit trigger", original, StringComparison.Ordinal);
        Assert.Contains("Network connect", original, StringComparison.Ordinal);
        string redacted = CliOutputFormatter.FormatRoutineList([routine, second], jsonOutput, redactOutput: true);
        Assert.DoesNotContain("Private", redacted, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Owner", redacted, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MissingHistory_RedactsSuppliedIdentifier(bool jsonOutput)
    {
        string result = CliOutputFormatter.FormatExecutionHistoryNotFound("PrivateOwner", jsonOutput, redactOutput: true);
        Assert.DoesNotContain("PrivateOwner", result, StringComparison.Ordinal);
        Assert.Contains("diagnostics-history-not-found", result, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MissingSelector_RedactsApostrophesAndPaths(bool jsonOutput)
    {
        string apostrophe = CliOutputFormatter.FormatDeviceGetError("output", "device-not-found",
            "No active output device matched 'Owner's Private Headset'.", jsonOutput, redactOutput: true);
        string path = CliOutputFormatter.FormatRoutineError(5, "routine-target-unavailable",
            @"Cannot open C:\Users\ExampleUser\Private Folder\application.exe", jsonOutput, redactOutput: true);
        Assert.DoesNotContain("Private", apostrophe, StringComparison.Ordinal);
        Assert.DoesNotContain("Private", path, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RoutineHistory_RedactsApplicationAndCommunicationsTargets(bool jsonOutput)
    {
        var entry = new ExecutionHistoryEntry("op", DateTimeOffset.UtcNow, ExecutionHistoryKind.Routine, "cli", "routine-run", true, false,
            Target: "Communications input: Private Virtual Input | App: Private App | Communications output: Private Headset | " +
                "Communications microphone: Private Mic | Output volume: 40.5% | Input volume: 12% | Input volume: Private title | " +
                "Output volume: 23%\nPrivate title | Input: Mute | Private label: 5%");
        string result = CliOutputFormatter.FormatExecutionHistoryDetail(entry, jsonOutput, redactOutput: true);
        Assert.DoesNotContain("Private", result, StringComparison.Ordinal);
        Assert.Contains("Output volume: 40.5%", result, StringComparison.Ordinal);
        Assert.Contains("Input volume: 12%", result, StringComparison.Ordinal);
        Assert.Contains("Input: Mute", result, StringComparison.Ordinal);
        Assert.Contains("Communications input:", result, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CustomRoutineIdentifiers_AreRedactedInDetailsAndHistory(bool jsonOutput)
    {
        var routine = new AudioRoutine { Id = "PrivateOwner-routine", Name = "Fixture", Triggers = [new RoutineTrigger { Id = "PrivateOwner-trigger" }] };
        string details = CliOutputFormatter.FormatRoutineDetails(routine, jsonOutput, redactOutput: true);
        var entry = new ExecutionHistoryEntry("op", DateTimeOffset.UtcNow, ExecutionHistoryKind.Routine, "cli", "routine-run", true, false, RoutineId: routine.Id);
        string history = CliOutputFormatter.FormatExecutionHistoryDetail(entry, jsonOutput, redactOutput: true);
        Assert.DoesNotContain("PrivateOwner", details, StringComparison.Ordinal);
        Assert.DoesNotContain("PrivateOwner", history, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RoutineHistory_RedactsCompleteMultilineNamesInSummaryAndReason(bool jsonOutput)
    {
        var routine = new AudioRoutine { Name = "Private-first-line\r\nPrivate-second-line's name" };
        var entry = ExecutionHistoryEntry.RoutineSkipped(routine, "manual", "fixture-skip", $"Routine '{routine.Name}' could not run.");
        string redacted = CliOutputFormatter.FormatExecutionHistory([entry], jsonOutput, redactOutput: true);
        string detail = CliOutputFormatter.FormatExecutionHistoryDetail(entry, jsonOutput, redactOutput: true);
        Assert.DoesNotContain("Private-", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("Private-", detail, StringComparison.Ordinal);
        Assert.Contains("skipped", redacted, StringComparison.Ordinal);
        Assert.Contains("could not run", detail, StringComparison.Ordinal);
        Assert.Contains("Private-second-line", CliOutputFormatter.FormatExecutionHistory([entry], jsonOutput, redactOutput: false), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void VolumeError_RedactsIdentifierAndMessage(bool jsonOutput)
    {
        string result = CliOutputFormatter.FormatVolumeError("output", "volume-get-failed",
            "Could not find device 'private-device'.", jsonOutput, "private-device", redactOutput: true);

        Assert.DoesNotContain("private-device", result, StringComparison.Ordinal);
        Assert.Contains("volume-get-failed", result, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void SwitchPreview_PreservesContractAndHonorsRedaction(bool jsonOutput, bool redactOutput)
    {
        var target = new CycleDevice { Id = "private-target-id", Name = "Private headset" };

        string result = CliOutputFormatter.FormatSwitchPreview("output", "private-current-id", target, jsonOutput, redactOutput);

        Assert.Contains("switch-dry-run", result, StringComparison.Ordinal);
        if (redactOutput)
        {
            Assert.DoesNotContain(target.Id, result, StringComparison.Ordinal);
            Assert.DoesNotContain(target.Name, result, StringComparison.Ordinal);
            Assert.DoesNotContain("private-current-id", result, StringComparison.Ordinal);
            Assert.Contains("device-id[", result, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains(target.Id, result, StringComparison.Ordinal);
            Assert.Contains(target.Name, result, StringComparison.Ordinal);
        }

        if (jsonOutput)
        {
            JsonObject data = (JsonObject)JsonNode.Parse(result)!["data"]!;
            Assert.True(data["dryRun"]!.GetValue<bool>());
            Assert.Equal("output", data["kind"]!.GetValue<string>());
            Assert.NotEqual(data["currentDeviceId"]!.GetValue<string>(), data["targetDeviceId"]!.GetValue<string>());
        }
    }

    [Fact]
    public void DevicesListMidi_ParsesAndFormatsFilterStatusAndRedaction()
    {
        Assert.True(CliCommand.TryParse(["devices", "list", "midi", "--json", "--redact"], out CliCommand command, out string? error), error);
        Assert.Equal(CliAction.DevicesListMidi, command.Action);
        Assert.True(command.JsonOutput);
        Assert.True(command.RedactOutput);

        string json = CliDeviceQueryOperation.GetMidiPortList(
            ["nanoKONTROL2", "Loopback Virtual"],
            new MidiSettings { IncludedPorts = ["nano"], ExcludedPorts = [] },
            jsonOutput: true,
            redactOutput: false);

        JsonArray ports = JsonNode.Parse(json)!["data"]!["ports"]!.AsArray();
        Assert.Equal(2, ports.Count);
        Assert.True(ports[0]!["allowed"]!.GetValue<bool>());
        Assert.False(ports[1]!["allowed"]!.GetValue<bool>());

        string redactedText = CliDeviceQueryOperation.GetMidiPortList(
            ["Secret Controller"],
            null,
            jsonOutput: false,
            redactOutput: true);
        Assert.DoesNotContain("Secret Controller", redactedText, StringComparison.Ordinal);
    }
}
