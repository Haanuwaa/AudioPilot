using System.Collections.ObjectModel;
using AudioPilot.Localization;
using AudioPilot.Models;

namespace AudioPilot.ViewModels;

public sealed class SpecificAppShortcutDraft
{
    internal SpecificAppShortcutDraft(SpecificAppHotkeys row)
    {
        Target = row.Target;
        Members = row.Members;
        GroupId = row.GroupId;
        Name = Members == null ? RoutineTriggerPathHelper.GetTriggerDisplayName(Target) : Target;
        Up.LoadFromString(row.Up);
        Down.LoadFromString(row.Down);
        Mute.LoadFromString(row.Mute);
    }

    public string Target { get; }
    public string Name { get; }
    private System.Collections.Immutable.ImmutableArray<string>? Members { get; }
    public string? GroupId { get; }
    public bool IsGroup => Members != null;
    public LocalizedText RemoveLabel => new(IsGroup ? "Ui_Clear" : "Ui_Remove");
    public string Detail => Members is { } members
        ? string.Join(" • ", members.Select(static member => RoutineTriggerPathHelper.GetTriggerDisplayName(member))) : Target;
    public HotkeyViewModel Up { get; } = new();
    public HotkeyViewModel Down { get; } = new();
    public HotkeyViewModel Mute { get; } = new();

    internal SpecificAppHotkeys ToModel() => new(Target, Up.ToHotkeyString(), Down.ToHotkeyString(), Mute.ToHotkeyString(), Members, GroupId);

    internal bool Matches(SpecificAppHotkeys saved) =>
        GroupId == saved.GroupId && (IsGroup ? saved.Members is { } savedMembers && Target == saved.Target &&
            Members!.Value.AsSpan().SequenceEqual(savedMembers.AsSpan()) : saved.Members == null &&
            string.Equals(Target, saved.Target, StringComparison.OrdinalIgnoreCase)) &&
        SettingsEditorViewModel.AreHotkeyStringsEquivalent(Up.ToHotkeyString(), saved.Up) &&
        SettingsEditorViewModel.AreHotkeyStringsEquivalent(Down.ToHotkeyString(), saved.Down) &&
        SettingsEditorViewModel.AreHotkeyStringsEquivalent(Mute.ToHotkeyString(), saved.Mute);
}

public sealed partial class SettingsEditorViewModel
{
    public ObservableCollection<SpecificAppShortcutDraft> SettingsSpecificAppsDraft { get; } = [];

    public bool SpecificAppsExpanded
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            OnPropertyChanged(nameof(SpecificAppsExpanded));
        }
    }

    public string SpecificAppsSummary
    {
        get
        {
            int count = 0;
            foreach (var row in SettingsSpecificAppsDraft)
            {
                if (row.Up.HasMainInput) count++;
                if (row.Down.HasMainInput) count++;
                if (row.Mute.HasMainInput) count++;
            }
            return AssignedCount(count);
        }
    }

    internal bool HasSpecificVolumeStep => SettingsSpecificAppsDraft.Any(static row => row.Up.HasMainInput || row.Down.HasMainInput);

    private List<SpecificAppHotkeys>? BuildSpecificApps() => SettingsSpecificAppsDraft.Count == 0
        ? null : [.. SettingsSpecificAppsDraft.Select(static row => row.ToModel())];

    internal bool MatchesSpecificApps(List<SpecificAppHotkeys>? saved) =>
        (saved?.Count ?? 0) == SettingsSpecificAppsDraft.Count &&
        !SettingsSpecificAppsDraft.Where((row, index) => saved![index] == null || !row.Matches(saved[index])).Any();

    internal SpecificAppShortcutDraft? EditSpecificApp(string? target)
    {
        var group = SettingsSpecificAppsDraft.FirstOrDefault(item => item.IsGroup && item.Target == target);
        if (group != null) return group;
        if (!RoutineTriggerPathHelper.TryClassifyTriggerTarget(target, out string normalized, out _)) return null;
        SpecificAppsExpanded = true;
        var row = SettingsSpecificAppsDraft.FirstOrDefault(item => string.Equals(item.Target, normalized, StringComparison.OrdinalIgnoreCase));
        if (row != null) return row;
        if (SettingsSpecificAppsDraft.Count >= SpecificAppBinding.MaxApps) return null;
        row = AddSpecificApp(new(normalized));
        OnPropertyChanged(nameof(SettingsSpecificAppsDraft));
        return row;
    }

    private SpecificAppShortcutDraft AddSpecificApp(SpecificAppHotkeys model)
    {
        var row = new SpecificAppShortcutDraft(model);
        WireHotkeyDraft(row.Up, nameof(SettingsSpecificAppsDraft));
        WireHotkeyDraft(row.Down, nameof(SettingsSpecificAppsDraft));
        WireHotkeyDraft(row.Mute, nameof(SettingsSpecificAppsDraft));
        SettingsSpecificAppsDraft.Add(row);
        return row;
    }

    private void DetachSpecificApp(SpecificAppShortcutDraft row)
    {
        _hotkeyDraftHandlers.RemoveAll(pair =>
        {
            if (pair.Draft != row.Up && pair.Draft != row.Down && pair.Draft != row.Mute) return false;
            pair.Draft.PropertyChanged -= pair.Handler;
            return true;
        });
    }

    internal void RemoveSpecificApp(SpecificAppShortcutDraft row)
    {
        if (row.IsGroup)
        {
            // Only the group editor deletes saved membership.
            row.Up.LoadFromString("");
            row.Down.LoadFromString("");
            row.Mute.LoadFromString("");
            RefreshConflictIndicators();
            return;
        }
        if (!SettingsSpecificAppsDraft.Remove(row)) return;
        DetachSpecificApp(row);
        OnPropertyChanged(nameof(SettingsSpecificAppsDraft));
        RefreshConflictIndicators();
    }

    internal void SyncSpecificApps(Settings? previous, Settings? current)
    {
        var saved = current?.Hotkeys.Volume.SpecificApps;
        if (MatchesSpecificApps(saved) || previous != null && !MatchesSpecificApps(previous.Hotkeys.Volume.SpecificApps)) return;
        foreach (var row in SettingsSpecificAppsDraft) DetachSpecificApp(row);
        SettingsSpecificAppsDraft.Clear();
        foreach (var model in saved ?? [])
            if (model != null) AddSpecificApp(model);
        foreach (var mapping in _settingsMidiVolumeControlsDraft) mapping.SetGroups(SettingsSpecificAppsDraft);
        OnPropertyChanged(nameof(SettingsSpecificAppsDraft));
        RefreshConflictIndicators();
    }

    internal void RefreshBalanceRegistrationWarning(HotkeyViewModel capture, int direction)
    {
        string key = capture.ToHotkeyString();
        ApplyRegistrationWarning(capture, new SpecificAppBinding(-1, direction, "", key).Id, !string.IsNullOrEmpty(key));
    }

    private void UpdateSpecificAppWarnings(Settings settings, bool? acknowledge)
    {
        var saved = settings.Hotkeys.Volume.SpecificApps;
        foreach (var row in SettingsSpecificAppsDraft)
        {
            int index = saved?.FindIndex(candidate => string.Equals(candidate?.Target, row.Target, StringComparison.OrdinalIgnoreCase)) ?? -1;
            var model = index >= 0 ? saved![index] : null;
            Update(row.Up, model?.Up, 1);
            Update(row.Down, model?.Down, -1);
            Update(row.Mute, model?.Mute, 0);

            void Update(HotkeyViewModel capture, string? key, int direction)
            {
                if (acknowledge.HasValue) capture.AcknowledgeSavedBinding(key, acknowledge.Value);
                else if (string.IsNullOrEmpty(key) || !AreHotkeyStringsEquivalent(key, capture.ToHotkeyString()))
                    capture.ClearRegistrationWarning();
                else ApplyRegistrationWarning(capture, new SpecificAppBinding(index, direction, row.Target, key).Id, true);
            }
        }
    }
}
