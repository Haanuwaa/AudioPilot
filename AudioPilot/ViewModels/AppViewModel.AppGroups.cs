using System.Windows;
using AudioPilot.Models;

namespace AudioPilot.ViewModels;

public partial class AppViewModel
{
    private bool _openingGroups;

    internal SpecificAppHotkeys? ResolveMidiGroup(string id)
    {
        if (IsRuntimeShutdownRequested || !SpecificAppHotkeys.ValidGroupId(id) ||
            GetCachedSettingsSnapshot()?.Hotkeys.Volume.SpecificApps is not { } rows) return null;
        SpecificAppHotkeys? match = null;
        foreach (var row in rows)
        {
            if (row?.GroupId != id) continue;
            if (match != null || row.Members == null || !row.HasValidTarget()) return null;
            match = row;
        }
        return match;
    }

    internal async Task ShowAppGroupsAsync(Window owner, QuickMixerPage? page = null)
    {
        if (_openingGroups || !CanEditManagedList || page is { CanGroupApplications: false }) return;
        _openingGroups = true;
        try
        {
            HashSet<AudioSessionItem> selection = page == null ? [.. Mixer.Sessions.Where(static item => item.IsGroupSelected)]
                : [.. page.Rows.Where(static row => row.IsGroupSelected).Select(static row => row.Source)];
            var apps = await CaptureGroupAppsAsync();
            if (!owner.IsVisible || !CanEditManagedList || GetCachedSettingsSnapshot() is not { } settings) return;
            var selected = apps.Where(entry => selection.Contains(entry.Key)).Select(static entry => entry.Value)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var dialog = new AppGroupWindow(Localization, settings.Hotkeys.Volume.SpecificApps ?? [],
                apps.Values, selected, SaveGroupAsync, RecallAsync);
            DialogWindowHelper.ShowOwnedDialog(dialog, owner);
            if (dialog.EditShortcuts is { } name && !IsRuntimeShutdownRequested)
            {
                if (owner is QuickMixerWindow { IsPinned: false } quick) quick.Dismiss(restoreFocus: false);
                await EditSpecificAppShortcutsAsync(name);
            }

            async Task<bool> RecallAsync(SpecificAppHotkeys group)
            {
                // Re-check process start times after the user has reviewed the group.
                var current = await CaptureGroupAppsAsync();
                if (!owner.IsVisible || IsRuntimeShutdownRequested || !group.HasValidTarget() ||
                    GetCachedSettingsSnapshot()?.Hotkeys.Volume.SpecificApps?.Contains(group) != true) return false;
                var members = group.Members!.Value.ToHashSet(StringComparer.OrdinalIgnoreCase);
                var rows = current.Where(pair => members.Contains(pair.Value)).Select(static pair => pair.Key).ToHashSet();
                return page?.RecallGroup(rows) ?? Mixer.RecallGroup(rows);
            }
        }
        catch (OperationCanceledException) when (IsRuntimeShutdownRequested) { }
        catch (Exception ex)
        {
            _logger.Warning("AppViewModel", $"app-groups-unavailable | hresult=0x{ex.HResult:X8}");
            if (!IsRuntimeShutdownRequested) await _dialogs.ShowErrorAsync(Localization["Mixer_VerifyFailed"], Localization["Groups_Title"]);
        }
        finally { _openingGroups = false; }
    }

    private async Task<Dictionary<AudioSessionItem, string>> CaptureGroupAppsAsync()
    {
        var candidates = Mixer.Sessions.Where(item => item.IsApplication && !item.IsInputRow &&
                item.ProcessId is > 0 and <= int.MaxValue && item.ProcessStartedTicks is > 0 && Mixer.IsCurrentInteractionRow(item))
            .Select(item => (Item: item, Pid: (int)item.ProcessId!.Value, Started: item.ProcessStartedTicks!.Value)).ToArray();
        var verified = await Task.Run(() => candidates.Select(candidate =>
            (candidate.Item, candidate.Started, Target: SpecificAppTarget.MemberIdentity(
                SpecificAppTarget.ReadIdentity(candidate.Pid), candidate.Started))).ToArray(), ShutdownToken);
        return verified.Where(entry => entry.Target != null && entry.Item.ProcessStartedTicks == entry.Started &&
            Mixer.IsCurrentInteractionRow(entry.Item)).ToDictionary(static entry => entry.Item, static entry => entry.Target!);
    }

    internal async Task<string?> SaveGroupAsync(SpecificAppHotkeys? original, SpecificAppHotkeys? replacement)
    {
        if (replacement != null && (replacement.Members == null || !replacement.HasValidTarget())) return "Groups_Invalid";
        if (original != null && replacement != null && original.GroupId != replacement.GroupId) return "Groups_Invalid";
        if (original == null && replacement == null) return "Groups_Invalid";
        if (!CanEditManagedList || IsApplyingSettings || IsSaving || IsExportingSettings) return "Groups_Pending";
        using var save = BeginActiveSettingsSave();
        IsApplyingSettings = true;
        try
        {
            return await ExecuteSettingsWriteAsync(async () =>
            {
                if (GetCachedSettingsSnapshot() is not { } baseline || await HasSettingsFileChangedAsync()) return "Repair_Stale";
                if (!SettingsEditor.MatchesSpecificApps(baseline.Hotkeys.Volume.SpecificApps)) return "Groups_Pending";
                var updated = baseline.Clone();
                var rows = updated.Hotkeys.Volume.SpecificApps ??= [];
                if (original != null)
                {
                    int index = rows.IndexOf(original);
                    if (index < 0 || original.Members == null) return "Repair_Stale";
                    if (replacement == null) rows.RemoveAt(index);
                    else rows[index] = replacement;
                }
                else if (replacement != null) rows.Add(replacement);
                if (rows.Count == 0) updated.Hotkeys.Volume.SpecificApps = null;
                if (updated.Hotkeys.Volume.MixBalance is { } mix && !mix.TryResolve(rows, out _, out _))
                    return replacement == null ? "Groups_UsedByBalance" : "Mix_Invalid";
                if (ValidateSettingsForCommit(updated).HasBlockingIssues) return "Groups_Invalid";
                if (original?.Members is { } previousMembers && replacement?.Members is { } nextMembers &&
                    _audio.MixOffset != 0 && updated.Hotkeys.Volume.MixBalance is { } active &&
                    (string.Equals(active.Left, "id:" + original.GroupId, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(active.Right, "id:" + original.GroupId, StringComparison.OrdinalIgnoreCase)) &&
                    !previousMembers.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(nextMembers))
                {
                    // Restore the original sessions before replacing one side of an active pair.
                    await ApplyBalanceAsync(0, false, ShutdownToken);
                }
                await Task.Run(() => _settings.SaveSettings(updated), ShutdownToken);
                if (CommitSavedSettingsDuringShutdown(updated)) return null;
                // Only publish the specific-app rows. Leave other draft fields and audio state alone.
                using var suppression = SuppressAutoSave();
                lock (_settingsLock) _cachedSettings = updated;
                UpdateLastSettingsWriteTime();
                SettingsEditor.SyncSpecificApps(baseline, updated);
                _hotkeyRegistrationCoordinator.RefreshSpecificApps(updated);
                RefreshRegistrationWarningsForAllHotkeys(updated);
                return null;
            }, cancellationToken: ShutdownToken);
        }
        finally
        {
            IsApplyingSettings = false;
            if (!IsRuntimeShutdownRequested && IsPersistedAutoSaveEnabled() && HasPendingLocalEditsForRefresh())
                QueueAutoSave(nameof(SaveGroupAsync));
        }
    }
}
