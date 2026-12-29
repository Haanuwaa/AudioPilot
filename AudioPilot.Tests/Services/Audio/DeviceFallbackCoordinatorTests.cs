using System.Text.Json.Nodes;
using AudioPilot.Cli;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using NAudio.CoreAudioApi;

namespace AudioPilot.Tests.Services.Audio;

public sealed class DeviceFallbackCoordinatorTests
{
    private static CycleDevice Device(string id, string? stableId = null) => new() { Id = id, Name = "Speakers", StableId = stableId };

    private sealed class Scenario : IDisposable
    {
        internal readonly ManualTimeProvider Clock = new();
        internal readonly DeviceFallbackCoordinator Coordinator;
        internal readonly DeviceSwitchingSettings Policy = new()
        {
            Fallback = new() { Output = true },
            Output = new() { CycleDevices = [Device("a"), Device("b")], SwitchRoles = ["Multimedia", "Communications"] },
            Input = new() { CycleDevices = [Device("m"), Device("n")], SwitchRoles = ["Console"] },
        };

        internal List<CycleDevice> Active = [Device("a"), Device("b"), Device("windows"), Device("manual")];
        internal List<CycleDevice> Inputs = [Device("m"), Device("n"), Device("windows")];
        internal readonly Dictionary<(bool Output, Role Role), string?> Defaults = new()
        {
            [(true, Role.Multimedia)] = "a",
            [(true, Role.Communications)] = "a",
            [(false, Role.Console)] = "m",
        };
        internal readonly List<(bool Output, Role Role, string Id)> Writes = [];
        internal readonly List<DeviceFallbackResult> Results = [];
        internal readonly Queue<Func<CancellationToken, Task>> Work = [];
        internal bool Complete = true, Allow = true, Recording, Confirm = true;
        internal int RecordChecks, Reads;
        internal Action? BeforeWrite;

        public Scenario()
        {
            var backend = new DeviceFallbackBackend(
                output => { Reads++; return new AudioDeviceInventory(output ? Active : Inputs, Complete); },
                (output, role) => Defaults[(output, role)],
                () => { RecordChecks++; return Recording; },
                Write);
            Coordinator = new(backend, work => { Work.Enqueue(work); return true; }, _ => Allow ? null : "audio-test", Logger.Instance, Results.Add, Clock);
        }

        private bool? Write(bool output, Role role, string expected, string target, Func<bool> current)
        {
            BeforeWrite?.Invoke();
            if (!current() || Defaults[(output, role)] != expected) return null;
            Writes.Add((output, role, target));
            Defaults[(output, role)] = target;
            Coordinator.DefaultChanged(output ? DataFlow.Render : DataFlow.Capture, role, target);
            return Confirm;
        }

        public async Task Settle()
        {
            Clock.Advance(TimeSpan.FromSeconds(2));
            Assert.Single(Work);
            await Work.Dequeue()(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.Empty(Work);
        }

        public async Task Start()
        {
            Coordinator.Configure(Policy);
            await Settle();
            Assert.Empty(Writes);
            Assert.Equal(0, RecordChecks);
        }

        public void Disconnect(bool defaultFirst = false)
        {
            Active.RemoveAll(static d => d.Id == "a");
            Defaults[(true, Role.Multimedia)] = "windows";
            if (defaultFirst) Coordinator.DefaultChanged(DataFlow.Render, Role.Multimedia, "windows");
            Coordinator.DevicesChanged();
            if (!defaultFirst) Coordinator.DefaultChanged(DataFlow.Render, Role.Multimedia, "windows");
        }

        public async Task Reconnect()
        {
            Active.Add(Device("a"));
            Coordinator.DevicesChanged();
            await Settle();
        }

        public void Dispose() => Clock.Dispose();
    }

    [Fact]
    public async Task StatusUsesSettledObservationsWithoutChangingOwnershipOrProbingHardware()
    {
        using var s = new Scenario();
        s.Policy.Fallback.ReturnOnReconnect = true;
        await s.Start();
        JsonNode Output() => JsonNode.Parse(CliOutputFormatter.FormatFallbackStatus(s.Policy, s.Coordinator, true, false))!["data"]!["output"]!;
        var baseline = Output();
        Assert.Equal("monitoring", baseline["state"]!.GetValue<string>());
        Assert.Equal(2, baseline["eligible"]!.AsArray().Count);
        Assert.Equal("a", baseline["preferred"]!["id"]!.GetValue<string>());
        Assert.False(Assert.Single(baseline["roles"]!.AsArray())!["owned"]!.GetValue<bool>());
        s.Disconnect();
        Assert.Equal("settling", Output()["state"]!.GetValue<string>());
        Assert.Null(Output()["preferred"]);
        await s.Settle();
        var role = Assert.Single(Output()["roles"]!.AsArray());
        Assert.Equal("b", role!["current"]!["id"]!.GetValue<string>());
        Assert.True(role["owned"]!.GetValue<bool>());
        Assert.Equal("switched", role["lastAttempt"]!.GetValue<string>());
        s.Allow = false;
        Assert.Equal("audio-test", Output()["guardReason"]!.GetValue<string>());
        Assert.Equal(2, s.Reads);
        Assert.Equal(1, s.RecordChecks);
        Assert.Single(s.Writes);
        s.Allow = true;
        await s.Reconnect();
        Assert.Equal("a", s.Writes[^1].Id);
        s.Coordinator.ExplicitSwitch(true, null);
        await s.Settle();
        Assert.False(Output()["roles"]![0]!["owned"]!.GetValue<bool>());
        s.Complete = false;
        s.Coordinator.DevicesChanged();
        await s.Settle();
        Assert.Equal("unavailable", Output()["state"]!.GetValue<string>());
        Assert.Null(Output()["eligible"]);
        s.Coordinator.SetSuspended(true);
        Assert.Equal("suspended", Output()["state"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StatusDistinguishesRecordingSkipAndRedactsNamesAndIds(bool json)
    {
        using var s = new Scenario { Recording = true };
        s.Policy.Output.CycleDevices[1].Id = "secret-usb";
        s.Active[1].Id = "secret-usb";
        await s.Start();
        s.Disconnect();
        await s.Settle();
        string result = CliOutputFormatter.FormatFallbackStatus(s.Policy, s.Coordinator, json, true);
        Assert.Contains("recording", result);
        Assert.DoesNotContain("secret-usb", result);
        Assert.DoesNotContain("Speakers", result);
        Assert.DoesNotContain("windows", result);
        Assert.Empty(s.Writes);
        Assert.Equal(1, s.RecordChecks);
    }

    [Fact]
    public async Task StatusNeverOffersAnUnrelatedDeviceWithTheSameName()
    {
        using var s = new Scenario();
        s.Active = [Device("replacement")];
        s.Defaults[(true, Role.Multimedia)] = "replacement";
        await s.Start();
        string json = CliOutputFormatter.FormatFallbackStatus(s.Policy, s.Coordinator, true, false);
        var output = JsonNode.Parse(json)!["data"]!["output"]!;
        Assert.Equal("no-match", output["state"]!.GetValue<string>());
        Assert.Empty(output["eligible"]!.AsArray());
        Assert.Null(output["preferred"]);
        Assert.Equal("replacement", output["roles"]![0]!["current"]!["id"]!.GetValue<string>());
    }

    [Fact]
    public void DisabledAndEmptyListsDoNothing()
    {
        using var s = new Scenario();
        s.Coordinator.Configure(new());
        s.Coordinator.DevicesChanged();
        s.Coordinator.DefaultChanged(DataFlow.Render, Role.Multimedia, "a");
        s.Policy.Output.CycleDevices.Clear();
        s.Coordinator.Configure(s.Policy);
        Assert.Empty(s.Work);
        Assert.Equal(0, s.Reads);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task SettlesBothEventOrdersAndReturnsOnlyWhenEnabled(bool defaultFirst, bool returnEnabled)
    {
        using var s = new Scenario();
        s.Policy.Fallback.ReturnOnReconnect = returnEnabled;
        await s.Start();
        s.Disconnect(defaultFirst);
        for (int i = 0; i < 20; i++) s.Coordinator.DevicesChanged();
        await s.Settle();
        Assert.Equal(2, s.Reads);
        Assert.Equal((true, Role.Multimedia, "b"), Assert.Single(s.Writes));
        s.Coordinator.Configure(DeviceSwitchingSettings.Clone(s.Policy));
        Assert.Empty(s.Work);
        await s.Reconnect();
        Assert.Equal(returnEnabled ? "a" : "b", s.Writes[^1].Id);
        Assert.Equal(returnEnabled ? 2 : 1, s.Writes.Count);
    }

    [Fact]
    public async Task IndependentDefaultsKeepExplicitOverridePerRole()
    {
        using var s = new Scenario();
        s.Policy.Fallback.ReturnOnReconnect = true;
        s.Policy.Output.SwitchRoles = ["Console", "Multimedia", "Communications"];
        s.Defaults[(true, Role.Console)] = "a";
        await s.Start();
        s.Disconnect(defaultFirst: true);
        s.Defaults[(true, Role.Console)] = "windows";
        s.Coordinator.DefaultChanged(DataFlow.Render, Role.Console, "windows");
        await s.Settle();
        Assert.Equal([(true, Role.Console, "b"), (true, Role.Multimedia, "b")], s.Writes);
        Assert.Equal(1, s.RecordChecks);
        // Delayed duplicate Windows callbacks cannot cancel our ownership.
        s.Coordinator.DefaultChanged(DataFlow.Render, Role.Console, "b");
        s.Coordinator.DefaultChanged(DataFlow.Render, Role.Multimedia, "b");
        Assert.Empty(s.Work);
        s.Coordinator.ExplicitSwitch(true, [Role.Console]);
        await s.Reconnect();
        Assert.Equal(3, s.Writes.Count);
        Assert.Equal((true, Role.Multimedia, "a"), s.Writes[^1]);
        Assert.Equal(new DeviceFallbackResult(true, Role.Multimedia, true, DeviceFallbackOutcome.Switched), s.Results[^1]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LinkedDefaultsUseOneFallbackWriteAndRespectManualSelectionBeforeReconnect(bool manual)
    {
        using var s = new Scenario();
        s.Policy.Output.SwitchRoles = ["Multimedia", "Console"];
        s.Policy.Fallback.ReturnOnReconnect = true;
        s.Defaults[(true, Role.Console)] = "a";
        await s.Start();
        s.Disconnect();
        s.Defaults[(true, Role.Console)] = "windows";
        s.Coordinator.DefaultChanged(DataFlow.Render, Role.Console, "windows");
        // The same write moves Console before its delayed Windows notification.
        s.BeforeWrite = () => s.Defaults[(true, Role.Console)] = "b";
        await s.Settle();
        Assert.Equal((true, Role.Multimedia, "b"), Assert.Single(s.Writes));
        s.Coordinator.DefaultChanged(DataFlow.Render, Role.Console, "b");
        Assert.Empty(s.Work);
        if (manual)
        {
            foreach (var role in new[] { Role.Console, Role.Multimedia })
            {
                s.Defaults[(true, role)] = "manual";
                s.Coordinator.DefaultChanged(DataFlow.Render, role, "manual");
            }
        }
        s.BeforeWrite = () => s.Defaults[(true, Role.Console)] = "a";
        await s.Reconnect();
        Assert.Equal(manual ? 1 : 2, s.Writes.Count);
        Assert.Equal(manual ? "manual" : "a", s.Defaults[(true, Role.Console)]);
        Assert.Equal(s.Defaults[(true, Role.Console)], s.Defaults[(true, Role.Multimedia)]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChangingInputPolicyPreservesOutputFallback(bool beforeDisconnectSettles)
    {
        using var s = new Scenario();
        s.Policy.Fallback.ReturnOnReconnect = true;
        await s.Start();
        s.Disconnect();
        if (!beforeDisconnectSettles) await s.Settle();
        s.Policy.Fallback.Input = true;
        s.Coordinator.Configure(s.Policy);
        await s.Settle();
        Assert.Equal((true, Role.Multimedia, "b"), Assert.Single(s.Writes));
        await s.Reconnect();
        Assert.Equal([(true, Role.Multimedia, "b"), (true, Role.Multimedia, "a")], s.Writes);
    }

    [Fact]
    public async Task InputAndSelectedCommunicationsAreIndependent()
    {
        using var s = new Scenario();
        s.Policy.Fallback.IncludeCommunications = s.Policy.Fallback.Input = true;
        s.Policy.Output.SwitchRoles = ["Communications"];
        await s.Start();
        s.Inputs.RemoveAt(0);
        s.Defaults[(false, Role.Console)] = "windows";
        s.Defaults[(true, Role.Communications)] = "windows";
        s.Disconnect();
        await s.Settle();
        Assert.Equal([(true, Role.Communications, "b"), (false, Role.Console, "n")], s.Writes);
    }

    [Theory]
    [InlineData("manual")]
    [InlineData("explicit")]
    [InlineData("same")]
    [InlineData("incomplete")]
    [InlineData("muted")]
    [InlineData("recording")]
    [InlineData("sleep")]
    [InlineData("reordered")]
    [InlineData("fresh-default")]
    public async Task ActionableChangesAreRecheckedBeforeWriting(string reason)
    {
        using var s = new Scenario();
        await s.Start();
        s.Disconnect();
        switch (reason)
        {
            case "manual":
                s.Defaults[(true, Role.Multimedia)] = "manual";
                s.Coordinator.DefaultChanged(DataFlow.Render, Role.Multimedia, "manual");
                break;
            case "explicit": s.Coordinator.ExplicitSwitch(true, [Role.Multimedia]); break;
            case "same":
                s.Defaults[(true, Role.Multimedia)] = "b";
                break;
            case "incomplete": s.Complete = false; break;
            case "muted": s.Allow = false; break;
            case "recording": s.Recording = true; break;
            case "sleep":
                s.Coordinator.SetSuspended(true);
                s.Coordinator.SetSuspended(false);
                break;
            case "reordered":
                s.Policy.Output.CycleDevices.Reverse();
                s.Coordinator.Configure(s.Policy);
                break;
            case "fresh-default": s.BeforeWrite = () => s.Defaults[(true, Role.Multimedia)] = "manual"; break;
        }
        await s.Settle();
        Assert.Empty(s.Writes);
        if (reason == "recording") Assert.Equal(DeviceFallbackOutcome.Recording, Assert.Single(s.Results).Outcome);
    }

    [Theory]
    [InlineData("explicit")]
    [InlineData("manual")]
    [InlineData("failed-verification")]
    [InlineData("windows-selected")]
    public async Task NeverClaimUnconfirmedOrOverriddenFallback(string reason)
    {
        using var s = new Scenario();
        s.Policy.Fallback.ReturnOnReconnect = true;
        s.Confirm = reason != "failed-verification";
        await s.Start();
        s.Disconnect();
        if (reason == "windows-selected") s.Defaults[(true, Role.Multimedia)] = "b";
        await s.Settle();
        int writes = s.Writes.Count;
        if (reason == "explicit") s.Coordinator.ExplicitSwitch(true, [Role.Multimedia]);
        if (reason == "manual")
        {
            s.Coordinator.DefaultChanged(DataFlow.Render, Role.Multimedia, "manual");
            s.Defaults[(true, Role.Multimedia)] = "manual";
        }
        await s.Reconnect();
        Assert.Equal(writes, s.Writes.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecoverUniqueStableIdAndRejectAmbiguityEvenWhenNamesMatch(bool ambiguous)
    {
        using var s = new Scenario();
        s.Policy.Output.CycleDevices[1].StableId = "stable";
        s.Policy.Fallback.SkipWhileRecording = false;
        s.Recording = true;
        s.Active[1] = Device("new", "stable");
        if (ambiguous) s.Active.Add(Device("duplicate", "stable"));
        await s.Start();
        s.Disconnect();
        await s.Settle();
        Assert.Equal(0, s.RecordChecks);
        if (ambiguous) Assert.Empty(s.Writes);
        else Assert.Equal("new", Assert.Single(s.Writes).Id);
    }

    [Fact]
    public async Task BurstRestartsSettleWindowAndShutdownCancelsPendingWork()
    {
        using var s = new Scenario();
        await s.Start();
        s.Disconnect();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Task work = s.Work.Dequeue()(cts.Token);
        await s.Clock.WaitForTimerAsync();
        s.Clock.Advance(TimeSpan.FromSeconds(1));
        s.Coordinator.DevicesChanged();
        s.Clock.Advance(TimeSpan.FromSeconds(1));
        await s.Clock.WaitForTimerAsync();
        Assert.Empty(s.Writes);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => work);
        Assert.Empty(s.Work);
    }
}
