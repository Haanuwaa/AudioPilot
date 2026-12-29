using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Interop;
using AudioPilot.Cli;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.Tests.Helpers;
using AudioPilot.Tests.TestDoubles;

namespace AudioPilot.Tests.Services.Routines;

public sealed class RoutineStateRequirementTests
{
    private const string App = @"C:\Private\PrivateChat.exe";
    private static readonly RoutineDeviceReference Speaker = new() { Id = "out", Name = "Private speakers" };
    private static readonly RoutineDeviceReference Mic = new() { Playback = false, Id = "mic", Name = "Private mic" };

    [Theory]
    [InlineData(RoutineApplicationState.Running)]
    [InlineData(RoutineApplicationState.Playback)]
    [InlineData(RoutineApplicationState.Recording)]
    [InlineData(RoutineApplicationState.Foreground)]
    public void ApplicationRequirementRoundTripsWithStateNeutralNames(RoutineApplicationState state)
    {
        var requirement = new RoutineConditions { ApplicationPath = App, ApplicationState = state, ApplicationStateRequired = false };
        var json = JsonSerializer.SerializeToElement(requirement, SettingsJson.Options);
        Assert.Equal(App, json.GetProperty("ApplicationPath").GetString());
        Assert.False(json.GetProperty("ApplicationStateRequired").GetBoolean());
        Assert.Equal(requirement, json.Deserialize<RoutineConditions>(SettingsJson.ImportOptions));
        var missing = requirement with { ApplicationPath = "" };
        Assert.True(missing.HasRequirements);
        Assert.NotNull(missing.Validate());
    }

    [Fact]
    public void ValidationAndConfigurationIdentityCoverEveryCondition()
    {
        var source = new RoutineConditions
        {
            Device = Speaker,
            SecondDevice = Mic,
            SecondDeviceMustBeDefault = true,
            Activity = new() { Device = Mic },
            ActivityRequired = false,
            PowerSource = RoutinePowerSource.PluggedIn,
            ApplicationPath = App,
            ApplicationState = RoutineApplicationState.Playback,
        };
        Assert.Null(source.Validate());
        string json = JsonSerializer.Serialize(source, SettingsJson.Options);
        Assert.Equal(source, JsonSerializer.Deserialize<RoutineConditions>(json, SettingsJson.Options));
        Assert.True(source.HasRequirements);
        Assert.NotEqual(source.ConfigurationKey, (source with { ActivityRequired = true }).ConfigurationKey);
        Assert.NotEqual(source.ConfigurationKey, (source with { ApplicationState = RoutineApplicationState.Recording }).ConfigurationKey);
        Assert.NotEqual(source.ConfigurationKey, (source with { SecondDeviceMustBeDefault = false }).ConfigurationKey);
        Assert.NotEqual(source.ConfigurationKey, (source with { PowerSource = RoutinePowerSource.Battery }).ConfigurationKey);
        Assert.NotNull((source with { Device = Mic }).Validate());
        Assert.NotNull((source with { Device = null }).Validate());
        Assert.NotNull((source with { SecondDevice = new() { Playback = false } }).Validate());
        Assert.NotNull((source with { Activity = new() { Device = Speaker } }).Validate());
        Assert.NotNull((source with { Activity = new() { Device = Mic, DefaultOnly = true } }).Validate());
        Assert.NotNull((source with { ApplicationPath = "" }).Validate());
        Assert.NotNull((source with { ApplicationState = (RoutineApplicationState)99 }).Validate());
        Assert.NotNull((source with { PowerSource = (RoutinePowerSource)99 }).Validate());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EachDirectionIsRequiredEvenWhenTheOtherIsCurrent(bool playback)
    {
        var first = playback ? Speaker : Mic;
        var other = playback ? Mic : Speaker;
        var reads = new RoutineReadOperations(_ => new AudioDeviceInventory([], false))
        {
            GetDefaultDevice = output => output == playback ? new() { Id = first.Id } : null,
        };
        var requirements = new RoutineConditions { Device = first, DeviceMustBeDefault = true, SecondDevice = other, SecondDeviceAvailable = false };
        Assert.Equal("routine-condition-unavailable", Evaluate(requirements, reads));
        reads = reads with { GetActiveDevices = _ => [] };
        Assert.Null(Evaluate(requirements, reads));
        Assert.Equal("routine-condition-device-unavailable", Evaluate(requirements with { SecondDeviceAvailable = true }, reads));
        Assert.Equal("routine-condition-unavailable", Evaluate(requirements with { SecondDeviceAvailable = true, SecondDeviceMustBeDefault = true }, reads));
    }

    [Theory]
    [InlineData(null, "routine-condition-unavailable")]
    [InlineData(RoutinePowerSource.Any, "routine-condition-unavailable")]
    [InlineData(RoutinePowerSource.Battery, "routine-condition-power")]
    [InlineData(RoutinePowerSource.PluggedIn, null)]
    public void PowerSourceRequiresPositiveEvidence(RoutinePowerSource? actual, string? expected)
    {
        var reads = new RoutineReadOperations(_ => []) { GetPowerSource = () => actual };
        Assert.Equal(expected, Evaluate(new() { PowerSource = RoutinePowerSource.PluggedIn }, reads));
        Assert.Null(Evaluate(new(), reads));
    }

    [Theory]
    [InlineData(RoutineApplicationState.Foreground)]
    [InlineData(RoutineApplicationState.Playback)]
    [InlineData(RoutineApplicationState.Recording)]
    public void NegativeRequirementsRejectUnknownProcesses(RoutineApplicationState state)
    {
        var processes = new FakeRoutineProcessSnapshotProvider();
        var reads = new RoutineReadOperations(_ => [])
        {
            CreateStateReader = () => new(_ => Active(), _ => [], _ => null, processes, () => 42),
        };
        var conditions = new RoutineConditions { ApplicationState = state, ApplicationPath = App, ApplicationStateRequired = false };
        Assert.Equal("routine-condition-unavailable", Evaluate(conditions, reads));
        processes.SetTryCaptureResult(new(42, App, IdentityUnavailable: true));
        Assert.Equal("routine-condition-unavailable", Evaluate(conditions, reads));
        processes.SetTryCaptureResult(new(42, string.Empty));
        Assert.Equal("routine-condition-unavailable", Evaluate(conditions, reads));
        processes.SetTryCaptureResult(new(42, App));
        Assert.NotNull(Evaluate(conditions, reads));
        Assert.Null(Evaluate(conditions with { ApplicationStateRequired = true }, reads));
        processes.SetTryCaptureResult(new(42, @"C:\Other.exe"));
        Assert.Null(Evaluate(conditions, reads));
    }

    [Fact]
    public void OwnWindowIsKnownForConditionsButNeverSelectedForMediaControl()
    {
        SharedStaDispatcherHost.Run(() =>
        {
            using var source = new HwndSource(new HwndSourceParameters("Routine condition check") { ParentWindow = new(-3), WindowStyle = 0 });
            Assert.Equal(Environment.ProcessId, ForegroundAudioControlService.ReadConditionProcessId(source.Handle));
            Assert.Null(ForegroundAudioControlService.CaptureTargetFromWindow(source.Handle, DateTime.UtcNow.Ticks));
            Assert.Null(ForegroundAudioControlService.ReadConditionProcessId(0));
        });
    }

    [Fact]
    public void DefaultSpecificAndAnyUseTheSameActivitySample()
    {
        int scans = 0;
        var reader = new RoutineStateReader(_ => { scans++; return Active(); },
            _ => [new() { Id = "mic", StableId = "stable" }], _ => "quiet", null, () => null);
        Assert.True(reader.IsDeviceActive(new()));
        Assert.False(reader.IsDeviceActive(new() { DefaultOnly = true }));
        Assert.True(reader.IsDeviceActive(new() { Device = Mic }));
        Assert.True(reader.IsDeviceActive(new() { Device = Mic with { Id = "old", StableId = "stable" } }));
        Assert.Equal(1, scans);
    }

    [Fact]
    public void AmbiguousOrMissingEndpointsCannotSatisfyAnIdleRequirement()
    {
        var reader = new RoutineStateReader(_ => Active(), _ =>
            [new() { Id = "one", StableId = "stable" }, new() { Id = "two", StableId = "stable" }], _ => null, null, () => null);
        var ambiguous = new RoutineDeviceActivity { Device = Mic with { Id = "old", StableId = "stable" } };
        var missing = new RoutineDeviceActivity { Device = Mic with { Id = "missing" } };
        Assert.Null(reader.IsDeviceActive(ambiguous, missingIsInactive: true));
        Assert.Null(reader.IsDeviceActive(missing));
        Assert.False(reader.IsDeviceActive(missing, missingIsInactive: true));
        Assert.Null(reader.IsDeviceActive(new() { DefaultOnly = true }));
        var reads = new RoutineReadOperations(_ => []) { CreateStateReader = () => reader };
        Assert.Equal("routine-condition-unavailable", Evaluate(new() { Activity = missing, ActivityRequired = false }, reads));
    }

    [Fact]
    public void FailedEndpointIdentificationDoesNotInvalidateOtherObservations()
    {
        int inventoryReads = 0;
        var reader = new RoutineStateReader(_ => Active(),
            _ => { inventoryReads++; throw new COMException(); }, _ => throw new InvalidComObjectException(), null, () => null);
        var stale = new RoutineDeviceActivity { Device = Mic with { Id = "old", StableId = "stable" } };
        Assert.Null(reader.IsDeviceActive(stale, missingIsInactive: true));
        Assert.Null(reader.IsDeviceActive(stale));
        Assert.Equal(1, inventoryReads);
        Assert.Null(reader.IsDeviceActive(new() { DefaultOnly = true }, missingIsInactive: true));
        Assert.True(reader.IsDeviceActive(new() { Device = Mic }));
        Assert.Contains(42, reader.MonitoredProcessIds(false)!);
    }

    [Fact]
    public void DefaultTriggerMayEndAfterCompleteRemovalButAnIdleConditionStillRequiresADevice()
    {
        var reader = new RoutineStateReader(_ => new(), _ => [], _ => null, null, () => null);
        var activity = new RoutineDeviceActivity { DefaultOnly = true };
        Assert.False(reader.IsDeviceActive(activity, missingIsInactive: true));
        Assert.Null(reader.IsDeviceActive(activity));
    }

    [Fact]
    public void ActivityScansIgnoreOwnAudioButPreserveUnknownStreamIdentity()
    {
        int other = Environment.ProcessId == 42 ? 43 : 42;
        Assert.Equal(other, RoutineStateReader.ExternalProcessId((uint)other));
        Assert.Null(RoutineStateReader.ExternalProcessId((uint)Environment.ProcessId));
        Assert.Equal(0, RoutineStateReader.ExternalProcessId(0));
        Assert.Equal(0, RoutineStateReader.ExternalProcessId(uint.MaxValue));
    }

    [Fact]
    public void IncompleteActivityDoesNotImplyIdleOrEndAllKnownApplications()
    {
        var sample = new RoutineStateReader.ActivitySnapshot { Complete = false };
        sample.Devices.Add("mic", null);
        var reader = new RoutineStateReader(_ => sample, _ => [], _ => null, null, () => null);
        Assert.Null(reader.IsDeviceActive(new()));
        Assert.Null(reader.IsDeviceActive(new() { Device = Mic }));
        sample.Pids.Add(42);
        Assert.Contains(42, reader.MonitoredProcessIds(false)!);
        Assert.True(reader.IsDeviceActive(new()));
        sample.EnumerationFailed = true;
        Assert.Null(reader.MonitoredProcessIds(false));
    }

    [Fact]
    public async Task ReadinessSharesObservationsWithinOneBatchOnlyAndRedactsTargets()
    {
        int scans = 0, power = 0;
        var processes = new FakeRoutineProcessSnapshotProvider();
        processes.SetTryCaptureResult(new(42, App));
        var reads = new RoutineReadOperations(_ => [])
        {
            CreateStateReader = () => new(_ => { scans++; return Active(); }, _ => [], _ => null, processes, () => 42),
            GetPowerSource = () => { power++; return RoutinePowerSource.PluggedIn; },
        };
        var routine = new AudioRoutine
        {
            Id = "mix",
            Name = "Private routine",
            OutputDeviceId = "missing",
            Conditions = new()
            {
                Device = Speaker,
                SecondDevice = Mic,
                Activity = new() { Device = Mic },
                ActivityRequired = false,
                PowerSource = RoutinePowerSource.Battery,
                ApplicationState = RoutineApplicationState.Recording,
                ApplicationPath = App,
                ApplicationStateRequired = false,
            },
        };
        var service = new RoutineReadinessService(reads, processes);
        for (int pass = 1; pass <= 2; pass++)
        {
            var results = await service.CheckAllAsync([routine, routine.Clone()], TestContext.Current.CancellationToken);
            Assert.Equal(pass, scans);
            Assert.Equal(pass, power);
            Assert.Equal(pass, processes.TryCaptureCallCount);
            foreach (var area in new[] { "required-device", "required-second-device", "required-activity", "required-power", "required-app" })
                Assert.Contains(results[0].Result.Checks, c => c.Area == area && c.Status == "blocked");
            Assert.DoesNotContain("Private", CliOutputFormatter.FormatRoutineChecks(results, true, true));
            Assert.DoesNotContain("Private", CliOutputFormatter.FormatRoutineChecks(results, false, true));
        }
    }

    private static RoutineStateReader.ActivitySnapshot Active() => new()
    {
        Devices = { ["mic"] = true, ["quiet"] = false },
        Pids = { 42 },
    };

    private static string? Evaluate(RoutineConditions condition, RoutineReadOperations operations) =>
        RoutineConditionEvaluator.Evaluate(condition, operations, TestContext.Current.CancellationToken)?.Code;
}
