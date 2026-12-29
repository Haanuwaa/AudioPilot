using System.Text.Json.Nodes;
using AudioPilot.Cli;
using AudioPilot.Models;

namespace AudioPilot.Tests.Services.Configuration;

public sealed class ReferenceRepairTests
{
    private static CycleDevice Device(string id, string? stable = null) => new() { Id = id, Name = "USB headset", StableId = stable };

    [Fact]
    public void OneReplacementUpdatesTheEntireReviewedListAndNothingElse()
    {
        var settings = new Settings();
        settings.DeviceSwitching.Output.CycleDevices =
            [new() { Id = "old", MaxVolumePercent = 40, StereoBalancePercent = -20 }, Device("other")];
        settings.DeviceSwitching.Input.CycleDevices = [Device("old")];
        settings.Hotkeys.Listen.MonitorOutputDeviceId = "old";
        var previous = new RoutineDeviceReference { Id = "OLD", Name = "USB headset" };
        settings.Routines.Items = [new()
        {
            Name = "Home",
            OutputDeviceId = "old",
            CommunicationsOutput = previous,
            Conditions = new() { Device = previous },
            Triggers = [new() { Kind = RoutineTriggerKind.DeviceAvailability, Device = previous }],
        }];
        var scan = new ReferenceRepair([Device("new", "stable"), Device("other")], [Device("old")]);
        var item = Assert.Single(scan.Scan(settings));
        Assert.Equal(ReferenceKind.Output, item.Kind);
        Assert.Equal(6, item.Uses.Count);
        var candidate = Assert.IsType<Settings>(scan.Prepare(settings, item, "new"));
        Assert.Empty(scan.Scan(candidate));
        Assert.Equal("old", settings.DeviceSwitching.Output.CycleDevices[0].Id);
        Assert.Equal("old", settings.Routines.Items[0].OutputDeviceId);
        Assert.Equal("old", candidate.DeviceSwitching.Input.CycleDevices[0].Id);
        var repaired = candidate.DeviceSwitching.Output.CycleDevices[0];
        Assert.Equal("new", repaired.Id);
        Assert.Equal("stable", repaired.StableId);
        Assert.Equal(40, repaired.MaxVolumePercent);
        Assert.Equal(-20, repaired.StereoBalancePercent);
        Assert.Equal("other", candidate.DeviceSwitching.Output.CycleDevices[1].Id);
        Assert.Equal("new", candidate.Hotkeys.Listen.MonitorOutputDeviceId);
        Assert.Equal("stable", candidate.Hotkeys.Listen.MonitorOutputDeviceStableId);
        var routine = candidate.Routines.Items[0];
        Assert.Equal("new", routine.Conditions.Device!.Id);
        Assert.Equal("new", routine.Triggers[0].Device!.Id);
        Assert.Equal("new", routine.CommunicationsOutput!.Id);
        Assert.Equal("stable", routine.OutputDeviceStableId);
        Assert.Null(scan.Prepare(settings, item, "other"));
        Assert.Null(scan.Prepare(settings, item, "missing"));
    }

    [Fact]
    public void ExactAndUniqueStableIdsAreResolvedButAmbiguousMatchesRequireReview()
    {
        var settings = new Settings();
        settings.DeviceSwitching.Output.CycleDevices = [Device("old", "key")];
        Assert.Empty(new ReferenceRepair([Device("new", "key")], []).Scan(settings));
        var scan = new ReferenceRepair([Device("a", "key"), Device("b", "key")], []);
        var item = Assert.Single(scan.Scan(settings));
        Assert.Equal("ambiguous", item.Status);
        Assert.NotNull(scan.Prepare(settings, item, "b"));
        var incomplete = new ReferenceRepair(new AudioDeviceInventory([Device("a")], false), []);
        Assert.Equal("unknown", Assert.Single(incomplete.Scan(settings)).Status);
        Assert.Null(incomplete.Prepare(settings, item, "a"));
    }

    [Fact]
    public void SameTextInDifferentIdentityFieldsCannotCrossReplace()
    {
        var settings = new Settings();
        settings.DeviceSwitching.Output.CycleDevices = [Device("same")];
        settings.Hotkeys.Listen.MonitorOutputDeviceStableId = "same";
        var scan = new ReferenceRepair([Device("new")], []);
        var issues = scan.Scan(settings);
        Assert.Equal(2, issues.Count);
        var selected = Assert.Single(issues, issue => issue.Identity == ReferenceIdentity.StableId);
        var repaired = Assert.IsType<Settings>(scan.Prepare(settings, selected, "new"));
        Assert.Equal("same", repaired.DeviceSwitching.Output.CycleDevices[0].Id);
        Assert.Equal("new", repaired.Hotkeys.Listen.MonitorOutputDeviceId);
    }

    [Fact]
    public void RemoteApplicationsStayUnverifiedAndLocalAbsenceIsDistinct()
    {
        Assert.Null(ReferenceRepair.ProbeExecutable(@"\\unreachable.invalid\apps\Studio.exe"));
        Assert.Null(ReferenceRepair.ProbeExecutable(@"\\?\UNC\unreachable.invalid\apps\Studio.exe"));
        string folder = Path.GetDirectoryName(typeof(ReferenceRepairTests).Assembly.Location)!;
        Assert.True(ReferenceRepair.ProbeExecutable(typeof(ReferenceRepairTests).Assembly.Location));
        Assert.False(ReferenceRepair.ProbeExecutable(Path.Combine(folder, "Missing-" + Guid.NewGuid().ToString("N") + ".exe")));
    }

    [Fact]
    public void ApplicationsAreGroupedAndValidatedWithoutMutatingTheOriginal()
    {
        const string old = @"C:\Apps\Missing.exe";
        const string player = @"D:\Programs\Player.exe";
        const string other = "Music_123!App";
        var settings = new Settings();
        settings.Routines.Items =
        [
            new()
            {
                Name = "Game", Conditions = new() { ApplicationPath = old },
                Triggers = [new() { AppPath = old }],
                AppAudioRules = [new() { AppPath = old, VolumePercent = 40 }, new() { AppPath = other, VolumePercent = 60 }],
            },
            new() { Name = "Route", RouteToApplication = true, TargetAppPath = old, OutputDeviceId = "out" },
        ];
        int probes = 0;
        var scan = new ReferenceRepair([Device("out")], [], path => { probes++; return path == player || path == other; });
        var item = Assert.Single(scan.Scan(settings));
        Assert.Equal(2, probes);
        Assert.Equal(4, item.Uses.Count);
        Assert.Null(scan.Prepare(settings, item, "invalid"));
        Assert.Null(scan.Prepare(settings, item, other));
        var candidate = Assert.IsType<Settings>(scan.Prepare(settings, item, player));
        Assert.Empty(scan.Scan(candidate));
        Assert.Equal(old, settings.Routines.Items[0].Triggers[0].AppPath);
        Assert.Equal(player, candidate.Routines.Items[0].Conditions.ApplicationPath);
        Assert.Equal(player, candidate.Routines.Items[1].TargetAppPath);
        Assert.Equal(40, candidate.Routines.Items[0].AppAudioRules![0].VolumePercent);
    }

    [Fact]
    public void CliReportsPartialInventoriesAndNeverLeaksNamesOrPathsUnderRedaction()
    {
        var settings = new Settings();
        Assert.Equal(0, CliOutputFormatter.FormatReferenceCheck(settings, [], [], false, false).ExitCode);
        settings.Routines.Items = [new() { Name = "Private routine", OutputDeviceId = "Private id", OutputDeviceName = "Private name" }];
        var result = CliOutputFormatter.FormatReferenceCheck(settings, [], [], true, true);
        Assert.Equal(5, result.ExitCode);
        Assert.DoesNotContain("Private", result.Output);
        Assert.Equal("output", JsonNode.Parse(result.Output!)!["data"]!["references"]![0]!["kind"]!.GetValue<string>());
        settings.Routines.Items[0].Conditions = new() { ApplicationPath = @"\\Private\Server\Player.exe" };
        var partial = CliOutputFormatter.FormatReferenceCheck(settings, new AudioDeviceInventory([], false), [], false, true);
        Assert.Equal(3, partial.ExitCode);
        Assert.DoesNotContain("Private", partial.Output);
    }
}
