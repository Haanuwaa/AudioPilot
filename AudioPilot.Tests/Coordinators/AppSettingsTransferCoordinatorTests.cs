using AudioPilot.Constants;
using AudioPilot.Coordinators;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Coordinators;

public sealed class AppSettingsTransferCoordinatorTests : IDisposable
{
    [Fact]
    public void ImportPreviewFlagsAutomaticMonitoringBeyondTheNameLimitOnlyWhenIncluded()
    {
        var current = new Settings();
        var incoming = current.Clone();
        incoming.App.Language = "es";
        for (int i = 0; i < 8; i++)
            incoming.Routines.Items.Add(new() { Name = $"Manual {i}", InputMonitoringAction = RoutineInputMonitoringAction.Enable });
        var automatic = new AudioRoutine
        {
            Name = "Ninth",
            Enabled = false,
            TriggerKind = RoutineTriggerKind.AudioPilotStartup,
            InputMonitoringAction = RoutineInputMonitoringAction.Enable,
        };
        incoming.Routines.Items.Add(automatic);
        var language = LocalizationService.English;
        string warning = language["Import_AutomaticInputMonitoring"];
        Assert.DoesNotContain(warning, AppSettingsTransferCoordinator.DescribeImport(current, incoming)(language));
        automatic.Enabled = true;
        var selection = new SettingsImportSelection();
        var preview = AppSettingsTransferCoordinator.DescribeImport(current, incoming, out _, selection: selection);
        Assert.Contains(warning, preview(language));
        Assert.Contains(language["Listen_Persistence"], preview(language));
        Assert.DoesNotContain(automatic.Name, preview(language));
        selection.SetSelected(SettingsImportGroup.Routines, false);
        Assert.DoesNotContain(warning, preview(language));
        Assert.DoesNotContain(language["Listen_Persistence"], preview(language));
        automatic.InputMonitoringAction = RoutineInputMonitoringAction.Disable;
        Assert.DoesNotContain(warning, AppSettingsTransferCoordinator.DescribeImport(current, incoming)(language));
    }

    [Fact]
    public void ShortcutImportPreviewCountsAGroupOnceAndShowsAnEmptyReplacement()
    {
        var empty = new Settings();
        var grouped = empty.Clone();
        grouped.Hotkeys.Volume.SpecificApps = [new("Studio", Members: [@"C:\Player.exe", @"C:\Chat.exe"])];
        var language = LocalizationService.English;
        Assert.Contains("app shortcuts and groups with the imported list (entries: 1)",
            AppSettingsTransferCoordinator.DescribeImport(empty, grouped)(language));
        Assert.Contains("app shortcuts and groups with the imported list (entries: 0)",
            AppSettingsTransferCoordinator.DescribeImport(grouped, empty)(language));
    }

    [Fact]
    public void MuteScopePreviewIdentifiesTheAffectedDirectionAndHonorsSelectiveImport()
    {
        var baseline = new Settings();
        var incoming = baseline.Clone();
        incoming.DeviceSwitching.Output.MuteAllDefaults = true;
        incoming.DeviceSwitching.Input.MuteAllDefaults = false;
        var selection = new SettingsImportSelection();
        var format = AppSettingsTransferCoordinator.DescribeImport(baseline, incoming, out _, selection: selection);
        Assert.Equal([SettingsImportGroup.Output, SettingsImportGroup.Input], selection.Available);
        string preview = format(LocalizationService.English);
        Assert.Contains("Output mute: Selected roles → All defaults", preview);
        Assert.Contains("Input mute: All defaults → Selected roles", preview);
        selection.SetSelected(SettingsImportGroup.Input, false);
        var selected = selection.Prepare(baseline, incoming);
        Assert.True(selected.DeviceSwitching.Output.MuteAllDefaults);
        Assert.True(selected.DeviceSwitching.Input.MuteAllDefaults);
    }

    [Fact]
    public void ImportCannotInferRoutingTargetFromFirstTrigger()
    {
        const string json = """
            {
              "SchemaVersion": "1.0.0",
              "Routines": { "Items": [{
                "Id": "studio", "Name": "Studio", "RouteToApplication": true, "OutputDeviceId": "out",
                "Triggers": [
                  { "Id": "music", "Kind": "Application", "AppPath": "C:\\Apps\\Music.exe" },
                  { "Id": "game", "Kind": "Application", "AppPath": "C:\\Apps\\Game.exe" }
                ]
              }] }
            }
            """;
        Assert.Throws<InvalidDataException>(() => AppSettingsTransferCoordinator.PrepareImport(json, null, true));
        string explicitTarget = json.Replace("\"RouteToApplication\": true", """ "RouteToApplication": true, "TargetAppPath": "C:\\Apps\\Player.exe" """, StringComparison.Ordinal);
        var imported = AppSettingsTransferCoordinator.PrepareImport(explicitTarget, null, true);
        Assert.Equal(@"C:\Apps\Player.exe", Assert.Single(imported.Routines.Items).TargetAppPath);
    }

    [Theory]
    [InlineData("0.9.0")]
    [InlineData("2.0.0")]
    public void SelectiveImportRejectsUnsupportedSourceOrBaseline(string version)
    {
        var selection = new SettingsImportSelection();
        selection.UpdateAvailable([SettingsImportGroup.Output]);
        var other = new Settings { SchemaVersion = version };
        Assert.Throws<InvalidDataException>(() => selection.Prepare(new Settings(), other));
        Assert.Throws<InvalidDataException>(() => selection.Prepare(other, new Settings()));
        Assert.Equal(version, other.SchemaVersion);
    }

    [Fact]
    public void SelectiveImport_OnlyUsesCheckedGroupsAndRebasesUncheckedValues()
    {
        var baseline = new Settings();
        var incoming = baseline.Clone();
        incoming.App.Language = "es";
        incoming.App.AutoSaveEnabled = true;
        incoming.Startup.Enabled = true;
        incoming.DeviceSwitching.Output.SwitchHotkey = "Ctrl+Alt+Q";
        incoming.DeviceSwitching.Input.SwitchHotkey = "Ctrl+Alt+U";
        incoming.DeviceSwitching.PreserveAudioLevels = false;
        incoming.DeviceSwitching.Fallback.ReturnOnReconnect = true;
        incoming.Midi.IncludedPorts = ["Faders"];
        incoming.Midi.VolumeControls.Add(new MidiVolumeMapping
        {
            Id = "fader-1",
            Name = "Master Fader",
            Control = "Midi:Ch1:CC7",
            TargetKind = MidiVolumeTargetKind.MainOutput,
        });
        incoming.Hotkeys.Media.PlayPause = "Ctrl+Alt+G";
        incoming.Overlay.Enabled = false;
        incoming.Updates.CheckAutomatically = true;
        incoming.Diagnostics.RedactLogContent = false;
        incoming.Routines.DefaultTimeZoneId = "UTC";
        incoming.AdvancedTuning.AutoSaveDebounceMs += 10;

        var selection = new SettingsImportSelection();
        var format = AppSettingsTransferCoordinator.DescribeImport(baseline, incoming, out _, selection: selection);
        Assert.Equal(Enum.GetValues<SettingsImportGroup>(), selection.Available);
        string spanish = format(new LocalizationService("es"));
        Assert.Contains("Conservar niveles de audio", spanish);
        Assert.Contains("Atajo para cambiar la salida", spanish);
        Assert.Contains("Atajo para reproducir o pausar", spanish);
        foreach (var group in selection.Available)
        {
            Assert.False(string.IsNullOrWhiteSpace(new LocalizationService("es")[$"Import_Group_{group}"]));
            selection.SetSelected(group, false);
        }
        Assert.Equal("Select at least one group to import.", format(LocalizationService.English));
        Assert.Throws<InvalidOperationException>(() => selection.Prepare(baseline, incoming));
        selection.SetSelected(SettingsImportGroup.Output, true);
        selection.SetSelected(SettingsImportGroup.Midi, true);
        selection.SetSelected(SettingsImportGroup.Appearance, true);
        Assert.Contains("Faders", format(LocalizationService.English));
        Assert.DoesNotContain("startup", format(LocalizationService.English), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Ctrl+Alt+G", format(LocalizationService.English));

        var latest = baseline.Clone();
        latest.Hotkeys.Media.PlayPause = "Ctrl+Alt+Shift+F11";
        _ = AppSettingsTransferCoordinator.DescribeImport(latest, incoming, out _, selection: selection);
        var selected = selection.Prepare(latest, incoming);
        var expected = latest.Clone();
        expected.DeviceSwitching.Output.SwitchHotkey = incoming.DeviceSwitching.Output.SwitchHotkey;
        expected.App.Language = incoming.App.Language;
        expected.Midi = incoming.Midi;
        Assert.Equal(SettingsTransferService.SerializeSettings(expected), SettingsTransferService.SerializeSettings(selected));
        Assert.NotSame(incoming.Midi.VolumeControls[0], selected.Midi.VolumeControls[0]);
        Assert.NotSame(latest.Hotkeys.Media, selected.Hotkeys.Media);

        selection.SetSelected(SettingsImportGroup.Midi, false);
        selection.SetSelected(SettingsImportGroup.Shortcuts, true);
        selection.SetSelected(SettingsImportGroup.Switching, true);
        var reversed = selection.Prepare(latest, incoming);
        Assert.Empty(reversed.Midi.VolumeControls);
        Assert.Empty(reversed.Midi.IncludedPorts);
        Assert.Equal(incoming.Hotkeys.Media.PlayPause, reversed.Hotkeys.Media.PlayPause);
        Assert.True(reversed.DeviceSwitching.Fallback.ReturnOnReconnect);
        Assert.NotSame(incoming.DeviceSwitching.Fallback, reversed.DeviceSwitching.Fallback);
    }

    [Fact]
    public void SelectiveImport_RebaseRequiresOptInForNewDifferencesAndRetainsReviewedChoices()
    {
        var baseline = new Settings();
        var incoming = baseline.Clone();
        incoming.Updates.CheckAutomatically = true;
        incoming.Overlay.Enabled = false;
        var selection = new SettingsImportSelection();
        _ = AppSettingsTransferCoordinator.DescribeImport(baseline, incoming, out _, selection: selection);
        selection.SetSelected(SettingsImportGroup.Overlay, false);

        var latest = incoming.Clone();
        latest.Startup.Enabled = true;
        var preview = AppSettingsTransferCoordinator.DescribeImport(latest, incoming, out _, selection: selection);
        Assert.Equal([SettingsImportGroup.Startup], selection.Available);
        Assert.False(selection.IsSelected(SettingsImportGroup.Startup));
        Assert.Equal("Select at least one group to import.", preview(LocalizationService.English));

        latest.Updates.CheckAutomatically = false;
        latest.Overlay.Enabled = true;
        _ = AppSettingsTransferCoordinator.DescribeImport(latest, incoming, out _, selection: selection);
        var selected = selection.Prepare(latest, incoming);
        Assert.True(selected.Startup.Enabled);
        Assert.True(selected.Overlay.Enabled);
        Assert.True(selected.Updates.CheckAutomatically);
        selection.SetSelected(SettingsImportGroup.Startup, true);
        Assert.False(selection.Prepare(latest, incoming).Startup.Enabled);
    }

    [Fact]
    public void SelectiveImport_ValidatesCombinedShortcutsBeforeCommit()
    {
        var current = new Settings();
        current.DeviceSwitching.Output.SwitchHotkey = "Ctrl+Alt+Y";
        var incoming = new Settings();
        incoming.Hotkeys.Media.PlayPause = "Ctrl+Alt+Y";
        var selection = new SettingsImportSelection();
        _ = AppSettingsTransferCoordinator.DescribeImport(current, incoming, out _, selection: selection);
        selection.SetSelected(SettingsImportGroup.Output, false);
        var conflict = Assert.Throws<InvalidDataException>(() => selection.Prepare(current, incoming));
        Assert.Contains("Duplicate hotkey", conflict.Message);
        selection.SetSelected(SettingsImportGroup.Output, true);
        var corrected = selection.Prepare(current, incoming);
        Assert.Empty(corrected.DeviceSwitching.Output.SwitchHotkey);
        Assert.Equal("Ctrl+Alt+Y", corrected.Hotkeys.Media.PlayPause);
    }

    [Fact]
    public void ImportPreviewNamesCanonicalSectionsWithoutReportingUnchangedRoutineItems()
    {
        var current = new Settings();
        current.Routines.Items.Add(new() { Name = "Keep this routine", OutputVolumePercent = 40 });
        Settings imported = current.Clone();
        imported.App.AutoSaveEnabled = true;
        imported.Startup.UseTaskScheduler = true;
        imported.Updates.CheckAutomatically = true;
        imported.Diagnostics.RedactLogContent = false;
        imported.Diagnostics.DeviceReferenceFileMode = DeviceReferenceFileMode.Plaintext;
        imported.Diagnostics.LogLevel = "Trace";
        imported.Routines.DefaultTimeZoneId = current.Routines.DefaultTimeZoneId == "UTC" ? "Pacific Standard Time" : "UTC";
        var preview = AppSettingsTransferCoordinator.DescribeImport(current, imported);
        string english = preview(LocalizationService.English);
        Assert.Contains("General settings will change.", english);
        Assert.Contains("Startup options will change.", english);
        Assert.Contains("Update checks: Off → On", english);
        Assert.Contains("Log redaction: On → Off", english);
        Assert.Contains("Device reference file: Off → Plaintext", english);
        Assert.Contains("Log level: Info → Trace", english);
        Assert.Contains("Default routine time zone:", english);
        Assert.DoesNotContain("Routines:", english);
        Assert.DoesNotContain("Keep this routine", english);
        string spanish = preview(new LocalizationService("es"));
        Assert.Contains("Cambiarán las opciones de inicio.", spanish);
        Assert.Contains("Ocultación de datos en registros", spanish);
        Assert.Contains("Nivel de registro", spanish);
        Assert.DoesNotContain("Enum_", spanish);
        Assert.Contains("Zona horaria predeterminada de las rutinas:", spanish);
        Assert.Contains(imported.Routines.DefaultTimeZoneId, spanish);
        Assert.DoesNotContain("Keep this routine", spanish);
    }

    [Fact]
    public void IdenticalImport_DoesNotListUnchangedSettings_AndRealChangesAreSummarized()
    {
        var current = new Settings();
        Assert.Equal("No saved settings will change.", AppSettingsTransferCoordinator.DescribeImport(current, current.Clone())(LocalizationService.English));
        var changed = current.Clone();
        changed.Startup.Enabled = !current.Startup.Enabled;
        string description = AppSettingsTransferCoordinator.DescribeImport(current, changed)(LocalizationService.English);
        Assert.Contains("Run at startup", description);
        Assert.DoesNotContain("Input switch order", description);
        Assert.DoesNotContain("Output switch order", description);
        Assert.DoesNotContain("Push-to-talk", description);

        var trayChanged = current.Clone();
        trayChanged.Startup.StartInTray = StartupTrayBehavior.Always;
        string trayDescription = AppSettingsTransferCoordinator.DescribeImport(current, trayChanged)(LocalizationService.English);
        Assert.Contains("Startup options will change.", trayDescription);

        var closeChanged = current.Clone();
        closeChanged.App.CloseButtonBehavior = CloseButtonBehavior.HideToTray;
        Assert.Contains("General settings will change.", AppSettingsTransferCoordinator.DescribeImport(current, closeChanged)(LocalizationService.English));

        var leftClickChanged = current.Clone();
        leftClickChanged.App.TrayLeftClickAction = TrayLeftClickAction.QuickMixer;
        Assert.Contains("General settings will change.", AppSettingsTransferCoordinator.DescribeImport(current, leftClickChanged)(LocalizationService.English));

        var doubleClickChanged = current.Clone();
        doubleClickChanged.App.TrayDoubleClickAction = TrayLeftClickAction.ToggleWindow;
        Assert.Contains("General settings will change.", AppSettingsTransferCoordinator.DescribeImport(current, doubleClickChanged)(LocalizationService.English));

        var middleClickChanged = current.Clone();
        middleClickChanged.App.TrayMiddleClickAction = TrayLeftClickAction.MuteOutput;
        Assert.Contains("General settings will change.", AppSettingsTransferCoordinator.DescribeImport(current, middleClickChanged)(LocalizationService.English));

        var minimizeChanged = current.Clone();
        minimizeChanged.App.MinimizeButtonBehavior = MinimizeButtonBehavior.MinimizeToTaskbar;
        Assert.Contains("General settings will change.", AppSettingsTransferCoordinator.DescribeImport(current, minimizeChanged)(LocalizationService.English));
    }

    private readonly TestSettingsWorkspace _workspace;

    [Fact]
    public void ImportPreviewDistinguishesEmptyOrderFromADeviceActuallyNamedNone()
    {
        var current = new Settings();
        var imported = current.Clone();
        imported.App.Language = "es";
        imported.DeviceSwitching.Output.CycleDevices.Add(new CycleDevice { Id = "device", Name = "None" });
        var preview = AppSettingsTransferCoordinator.DescribeImport(current, imported);
        Assert.Contains("Output switch order: None → None", preview(LocalizationService.English));
        string spanish = preview(new LocalizationService("es"));
        Assert.Contains("Orden de salida: Ninguno → None", spanish);
        Assert.Contains("Idioma:", spanish);
    }

    public AppSettingsTransferCoordinatorTests()
    {
        _workspace = new TestSettingsWorkspace(nameof(AppSettingsTransferCoordinatorTests));
    }

    [Fact]
    public async Task PreviewDoesNotSave_AndImportAppliesExactlyTheValidatedSnapshot()
    {
        var service = CreateSettingsService();
        Settings current = BuildSettings("original");
        service.SaveSettings(current);
        string path = Path.Combine(_workspace.Root, "preview.json");
        Settings wanted = BuildSettings("previewed");
        wanted.Hotkeys.Mute.PushToTalkEnabled = true;
        wanted.Hotkeys.Mute.PushToTalk = "Ctrl+Shift+F9";
        SettingsTransferService.ExportSettings(wanted, path);
        Settings prepared = AppSettingsTransferCoordinator.PrepareImport(SettingsTransferService.ReadImportText(path), current, replaceImport: true);
        Assert.Equal("original", service.LoadSettings().DeviceSwitching.Output.CycleDevices[0].Id);
        string summary = AppSettingsTransferCoordinator.DescribeImport(current, prepared)(LocalizationService.English);
        Assert.Contains("Push-to-talk mode: Off → On", summary);
        Assert.Contains("mutes the default microphones", summary);
        File.WriteAllText(path, "invalid replacement after preview");
        using var semaphore = new SemaphoreSlim(1, 1);
        Settings? published = null;
        Assert.Null(await AppSettingsTransferCoordinator.CommitPreparedImportAsync(current, prepared, () => service.LoadSettingsReadOnly(), semaphore,
            service.SaveSettings, settings => published = settings, TestContext.Current.CancellationToken));
        Assert.Same(prepared, published);
        Assert.Equal("previewed", service.LoadSettings().DeviceSwitching.Output.CycleDevices[0].Id);
    }

    [Fact]
    public void ResolveInitialDirectory_WhenSettingsDirectoryExists_ReturnsDirectory()
    {
        string settingsDirectory = Path.Combine(_workspace.Root, "settings-home");
        Directory.CreateDirectory(settingsDirectory);

        string resolved = AppSettingsTransferCoordinator.ResolveInitialDirectory(Path.Combine(settingsDirectory, "settings.json"));

        Assert.Equal(settingsDirectory, resolved);
    }

    [Fact]
    public void ResolveInitialDirectory_WhenSettingsDirectoryMissing_ReturnsMyDocuments()
    {
        string missingSettingsPath = Path.Combine(_workspace.Root, "missing-home", "settings.json");

        string resolved = AppSettingsTransferCoordinator.ResolveInitialDirectory(missingSettingsPath);

        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), resolved);
    }

    [Fact]
    public void BuildDefaultExportFileName_UsesStableTimestampFormat()
    {
        string fileName = AppSettingsTransferCoordinator.BuildDefaultExportFileName(new DateTime(2026, 3, 12, 14, 5, 9));

        Assert.Equal("AudioPilot-settings-20260312-140509.zip", fileName);
    }

    [Fact]
    public async Task ExportAsync_WritesProvidedCurrentSettings()
    {
        var settingsService = CreateSettingsService();
        string exportPath = Path.Combine(_workspace.Root, "export.json");
        var settings = BuildSettings("export-output");

        await AppSettingsTransferCoordinator.ExportAsync(settingsService, settings, exportPath);

        Assert.True(File.Exists(exportPath));
        string text = File.ReadAllText(exportPath);
        Assert.Contains("export-output", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExportAsync_RejectsActiveFallbackDiscoveredDuringLoad()
    {
        var service = CreateSettingsService();
        string fallback = Path.Combine(_workspace.FallbackDir, "settings.json");
        SettingsTransferService.ExportSettings(BuildSettings("fallback"), fallback);
        string saved = File.ReadAllText(fallback);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            AppSettingsTransferCoordinator.ExportAsync(service, currentSettings: null, fallback));

        Assert.Equal(fallback, service.GetSettingsPath());
        Assert.Equal(saved, File.ReadAllText(fallback));
    }

    [Fact]
    public async Task ExportAsync_LoadsPersistedSettings_WhenCurrentSettingsIsNull()
    {
        var settingsService = CreateSettingsService();
        string exportPath = Path.Combine(_workspace.Root, "persisted-export.json");
        settingsService.SaveSettings(BuildSettings("persisted-output"));

        await AppSettingsTransferCoordinator.ExportAsync(settingsService, currentSettings: null, exportPath);

        Assert.True(File.Exists(exportPath));
        string text = File.ReadAllText(exportPath);
        Assert.Contains("persisted-output", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CommitPreparedImport_RequiresFreshApprovalAfterSavedSettingsChange()
    {
        var settingsService = CreateSettingsService();
        Settings baseline = BuildSettings("current-output");
        Settings prepared = BuildSettings("imported-output");
        Settings latest = baseline.Clone();
        latest.Startup.Enabled = true;
        settingsService.SaveSettings(latest);
        using var semaphore = new SemaphoreSlim(1, 1);
        var changed = await AppSettingsTransferCoordinator.CommitPreparedImportAsync(baseline, prepared, () => settingsService.LoadSettingsReadOnly(),
            semaphore, _ => Assert.Fail("Stale approval must not save."), _ => Assert.Fail("Stale approval must not publish."), TestContext.Current.CancellationToken);
        Assert.NotNull(changed);
        Assert.True(changed.Startup.Enabled);
        Assert.True(settingsService.LoadSettingsReadOnly().Startup.Enabled);
        Assert.Contains("Run at startup", AppSettingsTransferCoordinator.DescribeImport(changed, prepared)(LocalizationService.English));
        Assert.Null(await AppSettingsTransferCoordinator.CommitPreparedImportAsync(changed, prepared, () => settingsService.LoadSettingsReadOnly(),
            semaphore, settingsService.SaveSettings, _ => Assert.Equal(0, semaphore.CurrentCount), TestContext.Current.CancellationToken));
        Assert.False(settingsService.LoadSettingsReadOnly().Startup.Enabled);
    }

    [Fact]
    public async Task CommitPreparedImport_ReleasesSemaphoreWhenSaveFails()
    {
        Settings before = new();
        using var semaphore = new SemaphoreSlim(1, 1);
        await Assert.ThrowsAsync<IOException>(() => AppSettingsTransferCoordinator.CommitPreparedImportAsync(before, new Settings(), () => before,
            semaphore, _ => throw new IOException("Save failed."), _ => Assert.Fail("Failed save must not publish."), TestContext.Current.CancellationToken));

        Assert.Equal(1, semaphore.CurrentCount);
    }

    [Fact]
    public async Task CommitPreparedImport_WaitsForSemaphore_ThenSavesImportedSettings()
    {
        var settingsService = CreateSettingsService();
        Settings before = BuildSettings("current-output");
        settingsService.SaveSettings(before);
        Settings prepared = BuildSettings("serialized-imported-output");

        using var semaphore = new SemaphoreSlim(1, 1);
        await semaphore.WaitAsync(TestContext.Current.CancellationToken);

        var importTask = AppSettingsTransferCoordinator.CommitPreparedImportAsync(before, prepared, () => settingsService.LoadSettingsReadOnly(),
            semaphore, settingsService.SaveSettings, _ => Assert.Equal(0, semaphore.CurrentCount), TestContext.Current.CancellationToken);
        Assert.False(importTask.IsCompleted);
        Assert.Equal("current-output", settingsService.LoadSettingsReadOnly().DeviceSwitching.Output.CycleDevices[0].Id);
        semaphore.Release();
        Assert.Null(await importTask);
        Settings persisted = settingsService.LoadSettings();
        Assert.Equal("serialized-imported-output", persisted.DeviceSwitching.Output.CycleDevices[0].Id);
        Assert.Equal(1, semaphore.CurrentCount);
    }

    [Fact]
    public void DescribeImport_FormatsMidiControlsAndPortFiltersWithoutRawJson()
    {
        var current = new Settings();
        Settings imported = current.Clone();
        imported.Midi.VolumeControls.Add(new MidiVolumeMapping
        {
            Id = "fader-1",
            Name = "Master Fader",
            Control = "Midi:Ch1:CC7",
            TargetKind = MidiVolumeTargetKind.MainOutput,
        });
        imported.Midi.IncludedPorts = ["KORG nanoKONTROL2", "LaunchControl XL"];
        imported.Midi.ExcludedPorts = ["loopMIDI Port"];

        var preview = AppSettingsTransferCoordinator.DescribeImport(current, imported);
        string english = preview(LocalizationService.English);
        Assert.Contains("MIDI volume controls: 0 → 1", english);
        Assert.Contains("MIDI included ports: None → KORG nanoKONTROL2, LaunchControl XL", english);
        Assert.Contains("MIDI excluded ports: None → loopMIDI Port", english);
        Assert.DoesNotContain("{", english);
        Assert.DoesNotContain("[", english);

        string spanish = preview(new LocalizationService("es"));
        Assert.Contains("Controles de volumen MIDI: 0 → 1", spanish);
        Assert.Contains("Puertos MIDI incluidos: Ninguno → KORG nanoKONTROL2, LaunchControl XL", spanish);
        Assert.Contains("Puertos MIDI excluidos: Ninguno → loopMIDI Port", spanish);
        Assert.DoesNotContain("{", spanish);

        // Editing an existing MIDI volume control without changing count reports updated count instead of "1 -> 1"
        Settings edited = imported.Clone();
        edited.Midi.VolumeControls[0].Control = "Midi:Ch1:CC11";
        var editedPreview = AppSettingsTransferCoordinator.DescribeImport(imported, edited);
        Assert.Contains("MIDI volume controls: 1 updated", editedPreview(LocalizationService.English));
        Assert.Contains("Controles de volumen MIDI actualizados: 1", editedPreview(new LocalizationService("es")));
    }

    [Fact]
    public void PrepareImport_RejectsOutOfRangeMidiVolumeBoundsAndExcessiveMappingCount()
    {
        Settings outOfRange = new();
        outOfRange.Midi.VolumeControls.Add(new MidiVolumeMapping
        {
            Id = "bad-bounds",
            Control = "Midi:Ch1:CC7",
            TargetKind = MidiVolumeTargetKind.MainOutput,
            MinPercent = -10f,
            MaxPercent = 150f,
            RelativeStepPercent = 99f,
        });
        string outOfRangeJson = SettingsTransferService.SerializeSettings(outOfRange);
        var boundsError = Assert.Throws<InvalidDataException>(() =>
            AppSettingsTransferCoordinator.PrepareImport(outOfRangeJson, null, replaceImport: true));
        Assert.Contains("invalid range", boundsError.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("invalid relative step", boundsError.Message, StringComparison.OrdinalIgnoreCase);

        Settings tooMany = new();
        for (int i = 0; i <= AppConstants.Limits.MaxMidiVolumeControls; i++)
        {
            tooMany.Midi.VolumeControls.Add(new MidiVolumeMapping
            {
                Id = $"m-{i}",
                Control = $"Midi:Ch{(i / 16) + 1}:CC{(i % 16) + 1}",
                TargetKind = MidiVolumeTargetKind.MainOutput,
                Enabled = false,
            });
        }

        string tooManyJson = SettingsTransferService.SerializeSettings(tooMany);
        var limitError = Assert.Throws<InvalidDataException>(() =>
            AppSettingsTransferCoordinator.PrepareImport(tooManyJson, null, replaceImport: true));
        Assert.Contains("at most 64", limitError.Message, StringComparison.OrdinalIgnoreCase);
    }

    private SettingsService CreateSettingsService()
    {
        return new SettingsService(_workspace.PrimaryDir, _workspace.FallbackDir);
    }

    private static Settings BuildSettings(string outputDeviceId)
    {
        return new Settings
        {
            DeviceSwitching = new DeviceSwitchingSettings
            {
                Output = new DeviceSwitchingOutputSettings
                {
                    CycleDevices =
                    [
                        new CycleDevice { Id = outputDeviceId, Name = "Desk Speakers" },
                        new CycleDevice { Id = outputDeviceId + "-2", Name = "Headset" },
                    ],
                    SwitchHotkey = "Ctrl+Alt+O"
                },
                Input = new DeviceSwitchingInputSettings
                {
                    CycleDevices =
                    [
                        new CycleDevice { Id = "mic-1", Name = "Desk Mic" },
                        new CycleDevice { Id = "mic-2", Name = "Headset Mic" },
                    ],
                    SwitchHotkey = "Ctrl+Alt+I"
                }
            }
        };
    }

    public void Dispose()
    {
        _workspace.Dispose();
    }
}
