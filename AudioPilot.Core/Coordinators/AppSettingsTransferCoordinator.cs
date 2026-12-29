using System.Text.Json;
using AudioPilot.Localization;
using AudioPilot.Models;

namespace AudioPilot.Coordinators;

internal static class AppSettingsTransferCoordinator
{
    internal static Settings PrepareImport(string json, Settings? current, bool replaceImport)
    {
        return ValidateImport(SettingsTransferService.ParseImportedSettings(json, current, replaceImport));
    }

    internal static Settings ValidateImport(Settings imported)
    {
        var validation = SettingsCommitValidator.Validate(imported);
        if (validation.HasBlockingIssues)
            throw SettingsFailure.WithPresentation(
                new InvalidDataException(DialogText.Messages.BuildInvalidSettingsBeforeSaving(validation.BlockingMessages)),
                language => language["Message_PleaseFixTheseSettingsBeforeSaving"] + "\n" + validation.MessagePresentation!(language));
        SettingsTransferService.EnsureTransferTextSizeAllowed(SettingsTransferService.SerializeSettings(imported));
        return imported;
    }

    internal static Func<LocalizationService, string> DescribeImport(Settings current, Settings imported) =>
        DescribeImport(current, imported, out _);

    internal static Func<LocalizationService, string> DescribeImport(Settings current, Settings imported, out string[] changedSections,
        bool includeDetails = true, SettingsImportSelection? selection = null)
    {
        JsonElement before = JsonSerializer.SerializeToElement(current, SettingsJson.Options);
        JsonElement after = JsonSerializer.SerializeToElement(imported, SettingsJson.Options);
        var changesBySection = before.EnumerateObject().Select(static property => property.Name)
            .Union(after.EnumerateObject().Select(static property => property.Name), StringComparer.Ordinal)
            .Where(section => !before.TryGetProperty(section, out var oldSection)
                || !after.TryGetProperty(section, out var newSection) || !JsonElement.DeepEquals(oldSection, newSection))
            .Select(static section => SettingsTransferService.IsKnownSection(section) ? section : "Other");
        changedSections = [.. changesBySection.Distinct(StringComparer.Ordinal)];
        if (changedSections.Length == 0)
        {
            selection?.UpdateAvailable([]);
            return static language => language["Message_NoSavedSettingsWillChange"];
        }
        if (!includeDetails && selection == null) return static language => language["Message_ChangesToImport"];
        var changes = new List<(SettingsImportGroup Group, string Prefix, LocalizedText Text)>();
        void Add(SettingsImportGroup group, LocalizedText text, string prefix = "• ") => changes.Add((group, prefix, text));
        // Full backups preserve enabled triggers. Keep this ahead of the truncated list of routine names.
        if (changedSections.Contains(nameof(Settings.Routines)) && imported.Routines.Items.Any(static routine => routine.Enabled
            && routine.InputMonitoringAction == RoutineInputMonitoringAction.Enable && routine.Triggers.Count > 0))
        {
            Add(SettingsImportGroup.Routines, new("Import_AutomaticInputMonitoring"));
            Add(SettingsImportGroup.Routines, new("Listen_Persistence"), "  ");
        }
        if (!JsonElement.DeepEquals(before.GetProperty("Overlay"), after.GetProperty("Overlay")))
            Add(SettingsImportGroup.Overlay, new("Message_OverlaySettingsWillChange"));
        if (current.Updates.CheckAutomatically != imported.Updates.CheckAutomatically)
            Add(SettingsImportGroup.Updates, new("Import_ValueChange", new LocalizedText("Message_UpdateChecks"),
                OnOff(current.Updates.CheckAutomatically), OnOff(imported.Updates.CheckAutomatically)));

        // Users need to see when an import will start writing identifiable information to disk.
        var oldDiagnostics = current.Diagnostics;
        var newDiagnostics = imported.Diagnostics;
        if (oldDiagnostics.RedactLogContent != newDiagnostics.RedactLogContent)
            Add(SettingsImportGroup.Diagnostics, new("Import_ValueChange", new LocalizedText("Message_LogRedaction"),
                OnOff(oldDiagnostics.RedactLogContent), OnOff(newDiagnostics.RedactLogContent)));
        if (oldDiagnostics.DeviceReferenceFileMode != newDiagnostics.DeviceReferenceFileMode)
            Add(SettingsImportGroup.Diagnostics, new("Import_ValueChange", new LocalizedText("Message_DeviceReferenceFile"),
                new LocalizedText($"Enum_DeviceReferenceFileMode_{oldDiagnostics.DeviceReferenceFileMode}"),
                new LocalizedText($"Enum_DeviceReferenceFileMode_{newDiagnostics.DeviceReferenceFileMode}")));
        if (oldDiagnostics.LogLevel != newDiagnostics.LogLevel)
            Add(SettingsImportGroup.Diagnostics, new("Import_ValueChange", new LocalizedText("Settings_LogName"),
                new LocalizedText($"Enum_LogLevel_{oldDiagnostics.LogLevel}"), new LocalizedText($"Enum_LogLevel_{newDiagnostics.LogLevel}")));

        if (!JsonElement.DeepEquals(before.GetProperty("AdvancedTuning"), after.GetProperty("AdvancedTuning")))
            Add(SettingsImportGroup.Advanced, new("Message_AdvancedOptionsWillChange"));
        if (current.App.AutoSaveEnabled != imported.App.AutoSaveEnabled || current.App.PlayAppSounds != imported.App.PlayAppSounds
            || current.App.AutoScrollToMixerOnRestore != imported.App.AutoScrollToMixerOnRestore
            || current.App.CloseButtonBehavior != imported.App.CloseButtonBehavior
            || current.App.MinimizeButtonBehavior != imported.App.MinimizeButtonBehavior
            || current.App.TrayLeftClickAction != imported.App.TrayLeftClickAction
            || current.App.TrayDoubleClickAction != imported.App.TrayDoubleClickAction
            || current.App.ShowTrayInputStatus != imported.App.ShowTrayInputStatus
            || current.App.TrayMiddleClickAction != imported.App.TrayMiddleClickAction)
            Add(SettingsImportGroup.App, new("Message_GeneralSettingsWillChange"));
        if (current.Startup.UseTaskScheduler != imported.Startup.UseTaskScheduler
            || current.Startup.StartInTray != imported.Startup.StartInTray
            || current.Startup.SuppressDeviceWarnings != imported.Startup.SuppressDeviceWarnings)
            Add(SettingsImportGroup.Startup, new("Import_StartupSettingsChange"));
        if (current.App.Theme != imported.App.Theme)
            Add(SettingsImportGroup.Appearance, new("Message_Theme01", new LocalizedText($"Enum_AppTheme_{current.App.Theme}"), new LocalizedText($"Enum_AppTheme_{imported.App.Theme}")));
        if (current.Startup.Enabled != imported.Startup.Enabled)
            Add(SettingsImportGroup.Startup, new("Message_RunAtStartup01", OnOff(current.Startup.Enabled), OnOff(imported.Startup.Enabled)));
        if (current.App.Language != imported.App.Language)
            Add(SettingsImportGroup.Appearance, new("Import_LanguageChange", LanguageLabel(current.App.Language), LanguageLabel(imported.App.Language)));

        static LocalizedText OnOff(bool value) => new(value ? "Message_On" : "Enum_DeviceReferenceFileMode_Off");
        static LocalizedText LanguageLabel(string language)
        {
            string code = LocalizationService.NormalizeLanguage(language);
            return LocalizationService.Languages.First(option => option.Code == code).Label;
        }
        static string Label(string value)
        {
            value = value.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
            return value.Length <= 64 ? value : value[..64] + "…";
        }
        static object Order(IReadOnlyList<CycleDevice> devices) => devices.Count == 0 ? new LocalizedText("Import_NoDevices")
            : string.Join(", ", devices.Take(8).Select(static device => Label(device.Name))) + (devices.Count > 8 ? "…" : "");
        JsonElement previousSwitching = before.GetProperty("DeviceSwitching");
        JsonElement nextSwitching = after.GetProperty("DeviceSwitching");
        static LocalizedText MuteScope(bool allDefaults) => new(allDefaults ? "Ui_MuteAllDefaults" : "Ui_MuteSelectedRoles");
        foreach (string flow in new[] { "Output", "Input" })
        {
            SettingsImportGroup group = flow == "Output" ? SettingsImportGroup.Output : SettingsImportGroup.Input;
            JsonElement previous = previousSwitching.GetProperty(flow);
            JsonElement next = nextSwitching.GetProperty(flow);
            if (!JsonElement.DeepEquals(previous.GetProperty("CycleDevices"), next.GetProperty("CycleDevices")))
            {
                var oldDevices = flow == "Output" ? current.DeviceSwitching.Output.CycleDevices : current.DeviceSwitching.Input.CycleDevices;
                var newDevices = flow == "Output" ? imported.DeviceSwitching.Output.CycleDevices : imported.DeviceSwitching.Input.CycleDevices;
                object oldOrder = Order(oldDevices);
                object newOrder = Order(newDevices);
                Add(group, Equals(oldOrder, newOrder)
                    ? new($"Message_{flow}DeviceReferencesWillChange0", newOrder)
                    : new($"Message_{flow}SwitchOrder01", oldOrder, newOrder));
            }
            bool previousScope = previous.GetProperty("MuteAllDefaults").GetBoolean();
            bool nextScope = next.GetProperty("MuteAllDefaults").GetBoolean();
            if (previousScope != nextScope)
                Add(group, new("Import_ValueChange", new LocalizedText($"Ui_{flow}MuteScope"), MuteScope(previousScope), MuteScope(nextScope)));
            if (next.EnumerateObject().Any(property => property.Name is not ("CycleDevices" or "SwitchHotkey" or "ReverseSwitchHotkey" or "MuteAllDefaults")
                && !JsonElement.DeepEquals(previous.GetProperty(property.Name), property.Value)))
                Add(group, new($"Message_{flow}SwitchingOptionsWillChange"));
        }
        void SwitchingOption(string key, bool previous, bool next)
        {
            if (previous != next)
                Add(SettingsImportGroup.Switching, new("Import_ValueChange", new LocalizedText(key), OnOff(previous), OnOff(next)));
        }
        var oldSwitching = current.DeviceSwitching;
        var newSwitching = imported.DeviceSwitching;
        SwitchingOption("Ui_PreserveAudioLevels", oldSwitching.PreserveAudioLevels, newSwitching.PreserveAudioLevels);
        SwitchingOption("Message_PreserveMuteState", oldSwitching.KeepMuteStateWhenSwitching, newSwitching.KeepMuteStateWhenSwitching);
        SwitchingOption("Message_BluetoothReconnect", oldSwitching.BluetoothReconnectEnabled, newSwitching.BluetoothReconnectEnabled);
        SwitchingOption("Priority_Output", oldSwitching.Fallback.Output, newSwitching.Fallback.Output);
        SwitchingOption("Priority_Input", oldSwitching.Fallback.Input, newSwitching.Fallback.Input);
        SwitchingOption("Priority_Communications", oldSwitching.Fallback.IncludeCommunications, newSwitching.Fallback.IncludeCommunications);
        SwitchingOption("Priority_Return", oldSwitching.Fallback.ReturnOnReconnect, newSwitching.Fallback.ReturnOnReconnect);
        SwitchingOption("Priority_Recording", oldSwitching.Fallback.SkipWhileRecording, newSwitching.Fallback.SkipWhileRecording);
        SwitchingOption("Import_PickerShowAllDevices", oldSwitching.PickerShowAllAvailableDevices, newSwitching.PickerShowAllAvailableDevices);
        if (!string.Equals(current.Routines.DefaultTimeZoneId?.Trim() ?? string.Empty, imported.Routines.DefaultTimeZoneId?.Trim() ?? string.Empty, StringComparison.OrdinalIgnoreCase))
        {
            static object FormatTimeZone(string? id) => string.IsNullOrWhiteSpace(id)
                ? new LocalizedText("Settings_ScheduleTimeZoneAuto")
                : Label(id);
            Add(SettingsImportGroup.Routines, new("Import_RoutineTimeZoneChange", FormatTimeZone(current.Routines.DefaultTimeZoneId), FormatTimeZone(imported.Routines.DefaultTimeZoneId)));
        }
        if (!JsonElement.DeepEquals(before.GetProperty("Routines").GetProperty(nameof(RoutinesSettings.Items)), after.GetProperty("Routines").GetProperty(nameof(RoutinesSettings.Items))))
        {
            Add(SettingsImportGroup.Routines, new("Message_Routines01Saved", current.Routines.Items.Count, imported.Routines.Items.Count));
            if (imported.Routines.Items.Count > 0)
                Add(SettingsImportGroup.Routines, new("Message_Imported0", string.Join(", ", imported.Routines.Items.Take(8).Select(static routine => Label(routine.Name)))
                    + (imported.Routines.Items.Count > 8 ? "…" : "")), "  ");
        }
        // Read the same bindings and translated labels used by the shortcut validator.
        static object Shortcut(string value) => string.IsNullOrEmpty(value) ? new LocalizedText("Import_NoShortcut") : Label(value);
        foreach (HotkeyDescriptor shortcut in HotkeyDescriptors.All)
        {
            string previous = shortcut.GetRawValue(current);
            string next = shortcut.GetRawValue(imported);
            if (previous == next) continue;
            var group = shortcut.DispatchLane switch
            {
                HotkeyDispatchLane.OutputCycle => SettingsImportGroup.Output,
                HotkeyDispatchLane.InputCycle => SettingsImportGroup.Input,
                _ => SettingsImportGroup.Shortcuts,
            };
            Add(group, new("Import_ValueChange", new LocalizedText(shortcut.ValidationUiKey), Shortcut(previous), Shortcut(next)));
        }

        var oldKeys = current.Hotkeys;
        var newKeys = imported.Hotkeys;
        void Step(string key, decimal previous, decimal next)
        {
            if (previous != next)
                Add(SettingsImportGroup.Shortcuts, new("Import_ValueChange", new LocalizedText(key), previous, next));
        }
        static object Player(string id) => string.IsNullOrEmpty(id) ? new LocalizedText("Ui_PlayerAutomatic") : Label(id);
        if (!string.Equals(oldKeys.Media.PreferredPlayer, newKeys.Media.PreferredPlayer, StringComparison.OrdinalIgnoreCase))
            Add(SettingsImportGroup.Shortcuts, new("Import_ValueChange", new LocalizedText("Ui_PreferredPlayer"),
                Player(oldKeys.Media.PreferredPlayer), Player(newKeys.Media.PreferredPlayer)));
        if (oldKeys.Media.AllowPlayerFallback != newKeys.Media.AllowPlayerFallback)
            Add(SettingsImportGroup.Shortcuts, new("Import_ValueChange", new LocalizedText("Ui_PlayerFallback"),
                OnOff(oldKeys.Media.AllowPlayerFallback), OnOff(newKeys.Media.AllowPlayerFallback)));
        Step("Message_SeekStep", oldKeys.Media.SeekStepSeconds, newKeys.Media.SeekStepSeconds);
        if (oldKeys.Media.SeekCycleSteps != newKeys.Media.SeekCycleSteps)
            Add(SettingsImportGroup.Shortcuts, new("Import_ValueChange", new LocalizedText("Ui_SeekCycleSteps"),
                Label(oldKeys.Media.SeekCycleSteps), Label(newKeys.Media.SeekCycleSteps)));
        Step("Message_OutputVolumeStep", oldKeys.Volume.OutputVolumeStepPercent, newKeys.Volume.OutputVolumeStepPercent);
        Step("Message_InputVolumeStep", oldKeys.Volume.InputVolumeStepPercent, newKeys.Volume.InputVolumeStepPercent);
        if (oldKeys.Volume.MixBalance != newKeys.Volume.MixBalance)
            Add(SettingsImportGroup.Shortcuts, new("Balance_Title"));
        if (!(oldKeys.Volume.SpecificApps ?? []).SequenceEqual(newKeys.Volume.SpecificApps ?? []))
            Add(SettingsImportGroup.Shortcuts, new("Import_SpecificApps", newKeys.Volume.SpecificApps?.Count ?? 0));
        Step("Message_ForegroundAppVolumeStep", oldKeys.Volume.ForegroundVolumeStepPercent, newKeys.Volume.ForegroundVolumeStepPercent);
        if (oldKeys.Mute.PushToTalkEnabled != newKeys.Mute.PushToTalkEnabled)
            Add(SettingsImportGroup.Shortcuts, new("Import_ValueChange", new LocalizedText("Message_PushToTalkMode"),
                OnOff(oldKeys.Mute.PushToTalkEnabled), OnOff(newKeys.Mute.PushToTalkEnabled)));
        if (oldKeys.Listen.MonitorOutputDeviceName != newKeys.Listen.MonitorOutputDeviceName
            || oldKeys.Listen.MonitorOutputDeviceId != newKeys.Listen.MonitorOutputDeviceId
            || oldKeys.Listen.MonitorOutputDeviceStableId != newKeys.Listen.MonitorOutputDeviceStableId)
            Add(SettingsImportGroup.Shortcuts, new("Import_ListenMonitorChange"));

        static object Ports(IReadOnlyList<string> ports) => ports.Count == 0 ? new LocalizedText("Import_NoDevices")
            : string.Join(", ", ports.Take(8).Select(Label)) + (ports.Count > 8 ? "…" : "");
        if (!(current.Midi.Indicators ?? []).SequenceEqual(imported.Midi.Indicators ?? []))
            Add(SettingsImportGroup.Midi, new("Hardware_Import", imported.Midi.Indicators?.Count ?? 0));
        if (!current.Midi.IncludedPorts.SequenceEqual(imported.Midi.IncludedPorts))
            Add(SettingsImportGroup.Midi, new("Import_ValueChange", new LocalizedText("Import_MidiIncludedPorts"),
                Ports(current.Midi.IncludedPorts), Ports(imported.Midi.IncludedPorts)));
        if (!current.Midi.ExcludedPorts.SequenceEqual(imported.Midi.ExcludedPorts))
            Add(SettingsImportGroup.Midi, new("Import_ValueChange", new LocalizedText("Import_MidiExcludedPorts"),
                Ports(current.Midi.ExcludedPorts), Ports(imported.Midi.ExcludedPorts)));
        static JsonElement MidiControls(JsonElement root) => root.GetProperty(nameof(Settings.Midi)).GetProperty(nameof(MidiSettings.VolumeControls));
        if (!JsonElement.DeepEquals(MidiControls(before), MidiControls(after)))
        {
            int oldCount = current.Midi.VolumeControls.Count;
            int newCount = imported.Midi.VolumeControls.Count;
            Add(SettingsImportGroup.Midi, oldCount == newCount
                ? new("Import_MidiVolumeControlsModified", newCount)
                : new("Import_ValueChange", new LocalizedText("Import_MidiVolumeControls"), oldCount, newCount));
        }
        if (imported.Hotkeys.Mute.PushToTalkEnabled && !current.Hotkeys.Mute.PushToTalkEnabled)
            Add(SettingsImportGroup.Shortcuts, new("Message_EnablingPushToTalkMutesTheDefault"), "");
        selection?.UpdateAvailable(changes.Select(static change => change.Group));
        if (!includeDetails) return static language => language["Message_ChangesToImport"];
        return changes.Count == 0 ? static language => language["Message_OtherSavedSettingsWillChange"]
            : language => selection != null && !selection.Available.Any(selection.IsSelected)
                ? language["Import_SelectAtLeastOne"]
                : language["Message_ChangesToImport"] + Environment.NewLine +
                    string.Join(Environment.NewLine, changes.Where(change => selection == null || selection.IsSelected(change.Group))
                        .Select(change => change.Prefix + language.Format(change.Text)));
    }

    internal static async Task ExportAsync(SettingsService settingsService, Settings? currentSettings, string filePath)
    {
        ArgumentNullException.ThrowIfNull(settingsService);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        // Capture mutable settings before yielding. Disk reads and path resolution can block.
        Settings? snapshot = currentSettings?.Clone();
        await Task.Run(() =>
        {
            string originalPath = settingsService.GetSettingsPath();
            SettingsTransferService.EnsureNotActiveSettingsPath(filePath, originalPath);
            Settings settings = snapshot ?? settingsService.LoadSettingsReadOnly();
            // A read can select the fallback location. Protect that file as well.
            string activePath = settingsService.GetSettingsPath();
            if (!string.Equals(originalPath, activePath, StringComparison.OrdinalIgnoreCase))
                SettingsTransferService.EnsureNotActiveSettingsPath(filePath, activePath);
            SettingsTransferService.ExportSettings(settings, filePath);
        });
    }

    internal static async Task<Settings?> CommitPreparedImportAsync(Settings approvedBaseline, Settings prepared,
        Func<Settings> readBaseline, SemaphoreSlim settingsWriteSemaphore,
        Action<Settings> persistSettings, Action<Settings> publishSettings, CancellationToken cancellationToken)
    {
        await settingsWriteSemaphore.WaitAsync(cancellationToken);
        try
        {
            Settings? changedBaseline = await Task.Run(() =>
            {
                Settings latest = readBaseline();
                if (!JsonElement.DeepEquals(JsonSerializer.SerializeToElement(latest, SettingsJson.Options),
                    JsonSerializer.SerializeToElement(approvedBaseline, SettingsJson.Options))) return latest;
                cancellationToken.ThrowIfCancellationRequested();
                persistSettings(prepared);
                return null;
            }, cancellationToken);
            // The newly committed snapshot must be visible before another settings writer can read its baseline.
            if (changedBaseline == null) publishSettings(prepared);
            return changedBaseline;
        }
        finally { settingsWriteSemaphore.Release(); }
    }

    internal static string BuildDefaultExportFileName(DateTime timestamp) => $"AudioPilot-settings-{timestamp:yyyyMMdd-HHmmss}.zip";

    internal static string ResolveInitialDirectory(string settingsPath)
    {
        string settingsDirectory = Path.GetDirectoryName(settingsPath) ?? string.Empty;
        return Directory.Exists(settingsDirectory) ? settingsDirectory : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    }
}
