using System.Text;
using System.Text.Json;
using AudioPilot.Cli;
using AudioPilot.Models;

namespace AudioPilot.Tests.Services.Routines;

public sealed class RoutineTriggerTransferTests
{
    private static AudioRoutine CreateRoutine(bool sharedSite)
    {
        var output = new RoutineDeviceReference { Id = "secret-out", Name = "Secret speakers", StableId = "secret-id" };
        var input = new RoutineDeviceReference { Id = "secret-in", Name = "Secret mic", Playback = false };
        return new()
        {
            Name = "Studio",
            MasterVolumePercent = 40,
            Triggers =
            [
                new()
                {
                    Kind = RoutineTriggerKind.DeviceAvailability, Device = output,
                    DeviceTransition = DeviceAvailabilityTransition.BecomesCommunicationsDefault,
                },
                new() { Kind = RoutineTriggerKind.DeviceActivity, Activity = new() { Device = input }, ReleaseDelaySeconds = 5 },
                new() { ApplicationMode = ApplicationTriggerMode.PlaybackActive, AppPath = @"C:\Secret\Player.exe", ReleaseDelaySeconds = 2 },
                new() { ApplicationMode = ApplicationTriggerMode.WebsiteActive, Website = "secret-player.example" },
            ],
            Conditions = new()
            {
                Device = output,
                DeviceMustBeCommunicationsDefault = true,
                DeviceMuted = false,
                SecondDevice = input,
                SecondDeviceMustBeCommunicationsDefault = true,
                SecondDeviceMuted = true,
                DefaultOutputMuted = true,
                DefaultInputMuted = false,
                Website = sharedSite ? "secret-player.example" : "secret-meeting.example",
                WebsiteAudioRequired = sharedSite,
            },
        };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PresetsRemapDeviceAndWebsiteSlotsAndKeepIndependentStateAndTiming(bool sharedSite)
    {
        var routine = CreateRoutine(sharedSite);
        byte[] bytes = new SharedPreset(1, RoutinePreset.From(routine)).Export();
        Assert.DoesNotContain("secret", Encoding.UTF8.GetString(bytes), StringComparison.OrdinalIgnoreCase);
        var preset = SharedPreset.Parse(bytes, midi: false).Routine!;
        Assert.Equal(Enumerable.Range(1, sharedSite ? 1 : 2),
            preset.Slots().Where(slot => slot.Kind == PresetSlotKind.Website).Select(slot => slot.Index));

        var mapped = preset.Create("Review",
            slot => slot.Kind == PresetSlotKind.Website ? $"Site{slot.Index}.example" : @"C:\Apps\Local.exe",
            slot => new() { Id = $"new-{slot.Kind}", Name = "Local" });
        Assert.Equal("site1.example", mapped.Triggers[3].Website);
        Assert.Equal(sharedSite ? "site1.example" : "site2.example", mapped.Conditions.Website);
        Assert.Equal(routine.Conditions with
        {
            Device = mapped.Triggers[0].Device,
            SecondDevice = mapped.Triggers[1].Activity?.Device,
            Website = mapped.Conditions.Website,
        }, mapped.Conditions);
        Assert.Equal("new-Output", mapped.Conditions.Device?.Id);
        Assert.Equal("new-Input", mapped.Conditions.SecondDevice?.Id);
        Assert.Equal(DeviceAvailabilityTransition.BecomesCommunicationsDefault, mapped.Triggers[0].DeviceTransition);
        Assert.Equal([0, 5, 2, 0], mapped.Triggers.Select(trigger => trigger.ReleaseDelaySeconds));
        Assert.False(mapped.Enabled);
    }

    [Fact]
    public void RequirementOnlySiteStillNeedsAValidLocalHost()
    {
        var routine = CreateRoutine(sharedSite: false);
        routine.Triggers = [];
        var preset = RoutinePreset.From(routine);
        Assert.Equal(preset.RequiredWebsite, Assert.Single(preset.Slots(), s => s.Kind == PresetSlotKind.Website).Index);
        Assert.Throws<InvalidDataException>(() => preset.Create("Review", _ => "https://example.org/path", _ => new() { Id = "local" }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RoutineGetRedactsBothSitesAndPreservesRoleMuteAndTiming(bool json)
    {
        var routine = CreateRoutine(sharedSite: false);
        routine.Triggers.Add(new()
        {
            Kind = RoutineTriggerKind.DeviceChange,
            DeviceChange = new(DeviceChangeScope.Input, DeviceAvailabilityTransition.Disconnected)
        });
        string safe = CliOutputFormatter.FormatRoutineDetails(routine, json, redactOutput: true);
        string raw = CliOutputFormatter.FormatRoutineDetails(routine, json);
        Assert.DoesNotContain("secret", safe, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("website[", safe, StringComparison.Ordinal);
        Assert.Contains("secret-meeting.example", raw, StringComparison.Ordinal);
        Assert.Contains("secret-player.example", raw, StringComparison.Ordinal);
        if (!json)
        {
            Assert.Contains(routine.Conditions.Summary, raw, StringComparison.Ordinal);
            Assert.Contains(routine.Triggers[1].Summary, raw, StringComparison.Ordinal);
            Assert.Contains(routine.Triggers[2].Summary, raw, StringComparison.Ordinal);
            return;
        }
        using var document = JsonDocument.Parse(safe);
        var data = document.RootElement.GetProperty("data");
        var conditions = data.GetProperty("conditions");
        Assert.True(conditions.GetProperty("deviceMustBeCommunicationsDefault").GetBoolean());
        Assert.True(conditions.GetProperty("secondDeviceMustBeCommunicationsDefault").GetBoolean());
        Assert.False(conditions.GetProperty("deviceMuted").GetBoolean());
        Assert.True(conditions.GetProperty("secondDeviceMuted").GetBoolean());
        Assert.True(conditions.GetProperty("defaultOutputMuted").GetBoolean());
        Assert.False(conditions.GetProperty("defaultInputMuted").GetBoolean());
        Assert.False(conditions.GetProperty("websiteAudioRequired").GetBoolean());
        Assert.StartsWith("website[", conditions.GetProperty("website").GetString(), StringComparison.Ordinal);
        var triggers = data.GetProperty("triggers");
        Assert.Equal("BecomesCommunicationsDefault", triggers[0].GetProperty("deviceTransition").GetString());
        Assert.Equal(5, triggers[1].GetProperty("releaseDelaySeconds").GetInt32());
        Assert.Equal(2, triggers[2].GetProperty("releaseDelaySeconds").GetInt32());
        Assert.StartsWith("website[", triggers[3].GetProperty("website").GetString(), StringComparison.Ordinal);
        var filter = triggers[4].GetProperty("deviceChange");
        Assert.Equal("Input", filter.GetProperty("scope").GetString());
        Assert.Equal("Disconnected", filter.GetProperty("transition").GetString());
    }

    [Fact]
    public void EditingOnlyTheDelayIsDetectedButDoesNotCreateASecondTriggerSource()
    {
        var routine = CreateRoutine(sharedSite: false);
        var stream = routine.Triggers[1];
        string previous = routine.TriggerFingerprint;
        routine.Triggers[1] = stream with { ReleaseDelaySeconds = 1 };
        Assert.NotEqual(previous, routine.TriggerFingerprint);
        Assert.Equal(stream.ConfigurationKey, routine.Triggers[1].ConfigurationKey);
    }
}
