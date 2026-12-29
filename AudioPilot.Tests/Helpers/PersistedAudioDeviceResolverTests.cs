using System.Collections.ObjectModel;
using System.Text.Json;
using AudioPilot.Coordinators;
using AudioPilot.Models;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.Helpers;

public sealed class PersistedAudioDeviceResolverTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("same")]
    public void SavingCycle_PreservesOfflineRowAndExactRowPoliciesWhenNamesCollide(string? staleStableId)
    {
        CycleDevice stale = new() { Id = "old", StableId = staleStableId, Name = "USB", MaxVolumePercent = 20, StereoBalancePercent = -30 };
        CycleDevice exact = new() { Id = "current", StableId = "same", Name = "USB", MaxVolumePercent = 65, StereoBalancePercent = 45 };
        CycleDevice active = new() { Id = "CURRENT", StableId = "same", Name = "USB" };
        var saved = AppViewModelDeviceCycleHelper.ReconcilePersistedCycleDevices([stale, exact], [active]);
        Assert.Equal(["old", "CURRENT"], saved.Select(device => device.Id));
        Assert.Equal(20, saved[0].MaxVolumePercent);
        Assert.Equal(-30, saved[0].StereoBalancePercent);
        Assert.Equal(65, saved[1].MaxVolumePercent);
        Assert.Equal(45, saved[1].StereoBalancePercent);
        Assert.Null(active.MaxVolumePercent);
    }

    [Fact]
    public void DeferredSwitch_IncompleteReadCannotRecoverAnUnconfiguredTargetByName()
    {
        CycleDevice active = new() { Id = "known", Name = "Headset" };
        var partial = new AudioDeviceInventory([active], isComplete: false);
        Assert.Null(AppSwitchCycleStateResolver.ResolveDeferredCycleTarget("missing", active.Name, [active], partial));
        Assert.Equal(active.Id, AppSwitchCycleStateResolver.ResolveDeferredCycleTarget(active.Id, active.Name, [active], partial)?.Id);
    }

    [Fact]
    public void DeferredSwitch_WaitsForTheConfiguredDeviceEvenWithAnIdenticallyNamedConnectedRow()
    {
        CycleDevice pending = new() { Id = "old", Name = "USB", StableId = "wanted", MaxVolumePercent = 30 };
        CycleDevice other = new() { Id = "other", Name = "USB", StableId = "other" };
        CycleDevice replacement = new() { Id = "new", Name = "Renamed USB", StableId = "wanted" };
        Assert.Null(AppSwitchCycleStateResolver.ResolveDeferredCycleTarget("old", "USB", [pending, other], [other]));
        var recovered = AppSwitchCycleStateResolver.ResolveDeferredCycleTarget("old", "USB", [pending, other], [other, replacement]);
        Assert.Equal("new", recovered?.Id);
        Assert.Equal(30, recovered?.MaxVolumePercent);
    }

    [Theory]
    [InlineData("stable", "other", false)]
    [InlineData("stable", "STABLE", false)]
    [InlineData("stable", " stable ", false)]
    [InlineData("stable", "stable", true)]
    [InlineData("stable", null, true)]
    [InlineData(null, "stable", true)]
    [InlineData(null, null, true)]
    public void SameNamedReplacement_DoesNotOverrideKnownStableIdentity(string? saved, string? current, bool allow)
    {
        var configured = new CycleDevice { Id = "old", StableId = saved, Name = "USB headphones", MaxVolumePercent = 35, StereoBalancePercent = 20 };
        var active = new CycleDevice { Id = "new", StableId = current, Name = configured.Name };
        Assert.Equal(allow, PersistedAudioDeviceResolver.TryResolveMatch(configured, [active]) != null);
        SwitchCycleSnapshotState cycle = AppSwitchCycleStateResolver.BuildCycleSnapshotState([configured], [active]);
        var picker = QuickDevicePickerItem.BuildInventory([configured], [active], true, [], _ => false);
        var connected = Assert.Single(picker, item => item.Available);
        Assert.Equal(allow, connected.Configured);
        Assert.Equal(allow ? configured.MaxVolumePercent : null, connected.MaxVolumePercent);
        Assert.Equal(allow ? configured.StereoBalancePercent : null, connected.StereoBalancePercent);
        if (allow)
        {
            Assert.Equal("new", Assert.Single(cycle.ConnectedCycle).Id);
            Assert.Empty(cycle.SkippedDevices);
        }
        else
        {
            Assert.Empty(cycle.ConnectedCycle);
            Assert.Equal("old", Assert.Single(cycle.SkippedDevices).Id);
        }
        Assert.Null(active.MaxVolumePercent);
        Assert.Null(active.StereoBalancePercent);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CycleAndPicker_ReserveExactTargetBeforeStaleAliasAndRejectDuplicateStableIds(bool duplicate)
    {
        CycleDevice exact = new() { Id = "exact", Name = "Speakers", StableId = "identity", MaxVolumePercent = 70 };
        CycleDevice stale = new() { Id = "old", Name = "USB", StableId = "identity", MaxVolumePercent = 35 };
        CycleDevice other = new() { Id = "other", Name = "USB", StableId = duplicate ? "identity" : null };
        var cycle = AppSwitchCycleStateResolver.BuildCycleSnapshotState([stale, exact], [exact, other]);
        Assert.Equal(70, Assert.Single(cycle.ConnectedCycle).MaxVolumePercent);
        Assert.Equal("old", Assert.Single(cycle.SkippedDevices).Id);
        var items = QuickDevicePickerItem.BuildInventory([stale, exact], [exact, other], true, [], _ => false);
        Assert.Equal(70, Assert.Single(items, item => item.Id == "exact").MaxVolumePercent);
        Assert.False(Assert.Single(items, item => item.Id == "other").Configured);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PartialInventory_DoesNotUsePotentiallyAmbiguousFallbackMatches(bool exactId)
    {
        var configured = new CycleDevice { Id = "old", Name = "Endpoint", StableId = "stable" };
        var available = new CycleDevice { Id = exactId ? "old" : "new", Name = configured.Name, StableId = configured.StableId };
        var inventory = new AudioDeviceInventory([available], false);
        Assert.Null(PersistedAudioDeviceResolver.TryFindByStableId(configured.StableId, inventory));
        Assert.Null(PersistedAudioDeviceResolver.TryResolveUniqueBestNameMatch(configured.Name, inventory));
        var result = PersistedAudioDeviceResolver.TryResolveMatch(configured, inventory);
        if (exactId) Assert.Same(available, result);
        else Assert.Null(result);
        var cycle = AppSwitchCycleStateResolver.BuildCycleSnapshotState([configured], inventory);
        Assert.Equal(exactId, cycle.ConnectedCycle.Count == 1);
    }

    [Fact]
    public void StableIdentity_RecoversChangedIdAndName_WithoutChoosingIdenticalPeripheral()
    {
        var configured = new CycleDevice { Id = "old-id", Name = "Headset", StableId = " Opaque-ID " };
        var intended = new CycleDevice { Id = "new-id", Name = "Renamed headset", StableId = configured.StableId };
        CycleDevice? result = PersistedAudioDeviceResolver.TryResolveMatch(configured,
            [new() { Id = "other-id", Name = "Headset", StableId = "other" }, intended]);
        Assert.Same(intended, result);
    }

    [Theory]
    [InlineData("opaque-ID")]
    [InlineData(" Opaque-ID ")]
    [InlineData(null)]
    public void StableIdentity_IsOptionalAndComparedWithoutNormalization(string? availableId)
    {
        Assert.Null(PersistedAudioDeviceResolver.TryResolveMatch(
            new CycleDevice { Id = "old", Name = "Original", StableId = "Opaque-ID" },
            [new() { Id = "new", Name = "Different", StableId = availableId }]));
    }

    [Fact]
    public void StableIdentity_RejectsDuplicateStableMatches()
    {
        Assert.Null(PersistedAudioDeviceResolver.TryResolveMatch(
            new CycleDevice { Id = "old", Name = "Original", StableId = "same" },
            [new() { Id = "a", Name = "Original", StableId = "same" }, new() { Id = "b", StableId = "same" }]));
    }

    [Fact]
    public void CycleSwitch_ReservesStableIdentityBeforeApplyingNameFallbacks()
    {
        SwitchCycleSnapshotState state = AppSwitchCycleStateResolver.BuildCycleSnapshotState(
            [new() { Id = "old-name-only", Name = "Speakers" }, new() { Id = "old-stable", Name = "Old name", StableId = "fixed" }],
            [new() { Id = "intended", Name = "Speakers", StableId = "fixed" }]);
        CycleDevice connected = Assert.Single(state.ConnectedCycle);
        Assert.Equal("intended", connected.Id);
        Assert.Equal("fixed", connected.StableId);
        Assert.Equal("old-name-only", Assert.Single(state.SkippedDevices).Id);
    }

    [Fact]
    public void StableIdentity_SurvivesSettingsNormalizationCloningAndCycleRefresh()
    {
        const string stable = " Opaque-CaSe-Sensitive ";
        var settings = new Settings();
        settings.DeviceSwitching.Output.CycleDevices = [new() { Id = "ordinary", Name = "Device", StableId = stable }];
        settings.Routines.Items = [new() { Id = "routine", Name = "Routine", OutputDeviceId = "ordinary", OutputDeviceStableId = stable }];
        Settings imported = SettingsTransferService.ParseImportedSettings(JsonSerializer.Serialize(settings, SettingsJson.Options), null, true);
        CycleDevice saved = Assert.Single(imported.DeviceSwitching.Output.CycleDevices);
        Assert.Equal(stable, saved.Clone().StableId);
        Assert.Equal(stable, Assert.Single(imported.Routines.Items).Clone().OutputDeviceStableId);
        var current = new ObservableCollection<CycleDevice> { new() { Id = saved.Id, Name = saved.Name } };
        Assert.True(AppViewModelDeviceCycleHelper.SyncCycleDevices(current, [saved]));
        Assert.Equal(stable, Assert.Single(current).StableId);
    }
}
