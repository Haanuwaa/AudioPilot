using AudioPilot.Models;

namespace AudioPilot.Coordinators;

internal enum SettingsImportGroup
{
    Output,
    Input,
    Switching,
    Shortcuts,
    Midi,
    Routines,
    Appearance,
    App,
    Overlay,
    Startup,
    Updates,
    Diagnostics,
    Advanced,
}

internal sealed class SettingsImportSelection
{
    // Select all changes in the first preview only. A concurrent save may introduce
    // a new difference (including startup registration) the user never opted to replace.
    private readonly HashSet<SettingsImportGroup> _selected = [];
    private bool _hasPreview;
    internal SortedSet<SettingsImportGroup> Available { get; } = [];

    internal void UpdateAvailable(IEnumerable<SettingsImportGroup> groups)
    {
        Available.Clear();
        Available.UnionWith(groups);
        if (!_hasPreview) _selected.UnionWith(Available);
        _hasPreview = true;
    }

    internal bool IsSelected(SettingsImportGroup group) => Available.Contains(group) && _selected.Contains(group);

    internal void SetSelected(SettingsImportGroup group, bool selected)
    {
        if (selected) _selected.Add(group);
        else _selected.Remove(group);
    }

    internal Settings Prepare(Settings baseline, Settings incoming)
    {
        if (!Available.Any(IsSelected)) throw new InvalidOperationException("Select at least one settings group.");
        SettingsMigrationService.EnsureWritableVersion(baseline.SchemaVersion);
        SettingsMigrationService.EnsureWritableVersion(incoming.SchemaVersion);

        // Source and baseline are immutable snapshots. Never let validation mutate either.
        var candidate = new Settings
        {
            App = AppSettings.Clone(IsSelected(SettingsImportGroup.App) ? incoming.App : baseline.App),
            DeviceSwitching = DeviceSwitchingSettings.Clone(IsSelected(SettingsImportGroup.Switching) ? incoming.DeviceSwitching : baseline.DeviceSwitching),
            Hotkeys = HotkeysSettings.Clone(IsSelected(SettingsImportGroup.Shortcuts) ? incoming.Hotkeys : baseline.Hotkeys),
            Midi = MidiSettings.Clone(IsSelected(SettingsImportGroup.Midi) ? incoming.Midi : baseline.Midi),
            Routines = RoutinesSettings.Clone(IsSelected(SettingsImportGroup.Routines) ? incoming.Routines : baseline.Routines),
            Startup = StartupSettings.Clone(IsSelected(SettingsImportGroup.Startup) ? incoming.Startup : baseline.Startup),
            Updates = UpdateSettings.Clone(IsSelected(SettingsImportGroup.Updates) ? incoming.Updates : baseline.Updates),
            Overlay = OverlaySettings.Clone(IsSelected(SettingsImportGroup.Overlay) ? incoming.Overlay : baseline.Overlay),
            Diagnostics = DiagnosticsSettings.Clone(IsSelected(SettingsImportGroup.Diagnostics) ? incoming.Diagnostics : baseline.Diagnostics),
            AdvancedTuning = AdvancedTuningSettings.Clone(IsSelected(SettingsImportGroup.Advanced) ? incoming.AdvancedTuning : baseline.AdvancedTuning),
            ExtensionData = baseline.ExtensionData?.ToDictionary(pair => pair.Key, pair => pair.Value.Clone()),
        };
        AppSettings appearance = IsSelected(SettingsImportGroup.Appearance) ? incoming.App : baseline.App;
        candidate.App.Language = appearance.Language;
        candidate.App.Theme = appearance.Theme;
        if (IsSelected(SettingsImportGroup.Output) != IsSelected(SettingsImportGroup.Switching))
            candidate.DeviceSwitching.Output = DeviceSwitchingOutputSettings.Clone(IsSelected(SettingsImportGroup.Output) ? incoming.DeviceSwitching.Output : baseline.DeviceSwitching.Output);
        if (IsSelected(SettingsImportGroup.Input) != IsSelected(SettingsImportGroup.Switching))
            candidate.DeviceSwitching.Input = DeviceSwitchingInputSettings.Clone(IsSelected(SettingsImportGroup.Input) ? incoming.DeviceSwitching.Input : baseline.DeviceSwitching.Input);

        // Independently valid files can produce duplicate shortcuts or invalid dependencies when combined.
        return AppSettingsTransferCoordinator.ValidateImport(candidate);
    }
}
