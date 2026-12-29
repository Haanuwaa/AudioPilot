using AudioPilot.Constants;
using AudioPilot.Coordinators;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.ViewModels;

public sealed class SettingsEditorViewModelTests
{
    [Theory]
    [InlineData("１，５", "20s")]
    [InlineData("0:01.5", "20s")]
    [InlineData("1500ms", "20s")]
    [InlineData("2", "2")]
    [InlineData("1:", "1:")]
    public void SeekDefaultFollowsExternalChangesByValueWhilePreservingEdits(string draft, string expected)
    {
        using var fixture = new EditorFixture { CachedSettings = new Settings() };
        var previous = new Settings();
        previous.Hotkeys.Media.SeekStepSeconds = 1.5m;
        fixture.CachedSettings.Hotkeys.Media.SeekStepSeconds = 20;
        fixture.Editor.SettingsSeekStepSecondsDraft = draft;
        fixture.Editor.SyncFromCurrentState(previous);
        Assert.Equal(expected, fixture.Editor.SettingsSeekStepSecondsDraft);
    }

    [Fact]
    public void SpecificApp_EditingFromEitherEntryReusesRowAndKeepsUnsavedDrafts()
    {
        using var fixture = new EditorFixture { CachedSettings = new Settings() };
        var editor = fixture.Editor;
        editor.SyncFromCurrentState();
        Assert.Null(editor.EditSpecificApp("Music.exe"));
        var row = editor.EditSpecificApp(@"C:\Music.exe");
        Assert.NotNull(row);
        Assert.Same(row, editor.EditSpecificApp(@"c:\MUSIC.EXE"));
        Assert.Single(editor.SettingsSpecificAppsDraft);
        Assert.True(row.Up.LoadFromString("Ctrl+Alt+F20"));
        editor.SettingsForegroundMuteHotkeyDraft = "Ctrl+Alt+F20";
        Assert.True(row.Up.HasWarning);
        Assert.True(editor.SettingsForegroundMuteHotkeyHasConflict);
        editor.SyncFromCurrentState(new Settings());
        Assert.Same(row, Assert.Single(editor.SettingsSpecificAppsDraft));
        var saved = editor.BuildAppliedSettingsInput(false, false, 2, 5, 2, 2, 2);
        Assert.Equal("Ctrl+Alt+F20", Assert.Single(saved.Hotkeys.SpecificApps!).Up);
        editor.RemoveSpecificApp(row);
        Assert.Null(editor.BuildCurrentHotkeySnapshot().Hotkeys.Volume.SpecificApps);
        Assert.False(editor.SettingsForegroundMuteHotkeyHasConflict);
    }

    [Fact]
    public void SavedGroupShortcutsEditAndClearWithoutDeletingMembership()
    {
        using var fixture = new EditorFixture { CachedSettings = new Settings() };
        var editor = fixture.Editor;
        var group = new SpecificAppHotkeys("Evening", Members: [@"C:\Music.exe", "Studio.Chat_abc!Chat"]);
        fixture.CachedSettings.Hotkeys.Volume.SpecificApps = [group];
        var mix = new MixBalanceSettings("id:" + group.GroupId, @"C:\Voice.exe");
        fixture.CachedSettings.Hotkeys.Volume.MixBalance = mix;
        editor.SyncFromCurrentState();
        var row = editor.EditSpecificApp(group.Target);
        Assert.NotNull(row);
        Assert.True(row.IsGroup);
        Assert.True(row.Mute.LoadFromString("Ctrl+Alt+F20"));
        var saved = editor.BuildAppliedSettingsInput(false, false, 2, 5, 2, 2, 2);
        Assert.Equal(mix, editor.BuildCurrentHotkeySnapshot().Hotkeys.Volume.MixBalance);
        Assert.Equal(mix, AppSettingsWorkflowCoordinator.BuildAppliedSettings(fixture.CachedSettings, saved).Hotkeys.Volume.MixBalance);
        Assert.Equal(group with { Mute = "Ctrl+Alt+F20" }, Assert.Single(saved.Hotkeys.SpecificApps!));
        editor.RemoveSpecificApp(row);
        Assert.Equal(group, Assert.Single(editor.BuildCurrentHotkeySnapshot().Hotkeys.Volume.SpecificApps!));
    }

    [Fact]
    public void SeekCycleFollowsExternalSettingsUnlessEditedLocally()
    {
        using var fixture = new EditorFixture { CachedSettings = new Settings() };
        var editor = fixture.Editor;
        editor.SyncFromCurrentState();
        editor.SettingsCycleSeekStepHotkeyDraft = "Ctrl+Alt+S";
        var saved = editor.BuildCurrentHotkeySnapshot();
        Assert.Equal("Ctrl+Alt+S", saved.Hotkeys.Media.CycleSeekStep);
        fixture.CachedSettings = saved.Clone();
        fixture.CachedSettings.Hotkeys.Media.SeekCycleSteps = "10s; 20s";
        editor.SyncFromCurrentState(previous: saved);
        Assert.Equal("10s; 20s", editor.SettingsSeekCycleStepsDraft);

        editor.SettingsSeekCycleStepsDraft = "5s; 10s; 20s";
        editor.SyncFromCurrentState(previous: saved);
        Assert.Equal("5s; 10s; 20s", editor.BuildAppliedSettingsInput(false, false, 2, 5, 2, 2, 2).Hotkeys.SeekCycleSteps);
    }

    [Fact]
    public void ExternalPlayerWritesReuseExistingIdsAndRetireOldUnavailableOptions()
    {
        using var fixture = new EditorFixture { CachedSettings = new Settings() };
        var editor = fixture.Editor;
        editor.UpdatePlayerOptions([new("MSEdge", "Microsoft Edge")]);
        foreach (var id in new[] { "msedge", "MSEDGE", "offline-1", "offline-2", "msedge" })
        {
            var previous = fixture.CachedSettings;
            fixture.CachedSettings = new Settings();
            fixture.CachedSettings.Hotkeys.Media.PreferredPlayer = id;
            editor.SyncFromCurrentState(previous);
            Assert.Equal(id.StartsWith("offline", StringComparison.Ordinal) ? 3 : 2, editor.PlayerOptions.Count);
            editor.UpdatePlayerOptions([new("MSEdge", "Microsoft Edge")]);
            var selected = Assert.Single(editor.PlayerOptions, item => item.Id == editor.SettingsPreferredPlayerDraft);
            Assert.Equal(id, selected.Id, ignoreCase: true);
            Assert.Equal(id.StartsWith("offline", StringComparison.Ordinal), selected.Missing);
            Assert.DoesNotContain("Preferred player", editor.EnumerateDraftChanges(fixture.CachedSettings));
            Assert.Equal(selected.Missing ? 3 : 2, editor.PlayerOptions.Count);
        }
    }

    [Fact]
    public void PlayerRefreshPreservesOfflineSelectionAndDraftAcrossExternalChanges()
    {
        using var fixture = new EditorFixture { CachedSettings = new Settings() };
        var editor = fixture.Editor;
        var saved = fixture.CachedSettings;
        saved.Hotkeys.Media.PreferredPlayer = "MSEdge";
        editor.SyncFromCurrentState();
        Assert.True(editor.PlayerOptions.Single(item => item.Id == editor.SettingsPreferredPlayerDraft).Missing);
        editor.UpdatePlayerOptions([new("msedge", "Microsoft Edge"), new("Spotify.exe", "Spotify")]);
        Assert.Equal("Microsoft Edge", editor.PlayerOptions.Single(item => item.Id == editor.SettingsPreferredPlayerDraft).Name);
        Assert.False(editor.PlayerOptions.Single(item => item.Id == editor.SettingsPreferredPlayerDraft).Missing);
        Assert.DoesNotContain("Preferred player", editor.EnumerateDraftChanges(saved));
        editor.SettingsPreferredPlayerDraft = "Spotify.exe";
        editor.SettingsAllowPlayerFallbackDraft = true;
        editor.UpdatePlayerOptions([]);
        fixture.CachedSettings = new Settings();
        editor.SyncFromCurrentState(saved);
        Assert.Equal("Spotify.exe", editor.SettingsPreferredPlayerDraft);
        Assert.Equal("Spotify.exe", editor.BuildCurrentHotkeySnapshot().Hotkeys.Media.PreferredPlayer);
        var input = editor.BuildAppliedSettingsInput(false, false, 2, 5, 2, 2, 2);
        Assert.True(input.Hotkeys.AllowPlayerFallback);
        Assert.Equal("Spotify.exe", input.Hotkeys.PreferredPlayer);
        Assert.Contains("Preferred player", editor.EnumerateDraftChanges(fixture.CachedSettings));
        editor.SettingsPreferredPlayerDraft = "";
        Assert.False(editor.HasPreferredPlayer);
    }

    private sealed class DisposableScope : IDisposable
    {
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }

    private sealed class EditorFixture : IDisposable
    {
        public HotkeyService Hotkeys { get; } = new();
        public LocalizationService Localization { get; } = new("en");
        public List<CycleDevice> OutputDevices { get; } =
        [
            new CycleDevice { Id = "out-1", Name = "Desk Speakers", StableId = "stable-out-1" },
            new CycleDevice { Id = "out-2", Name = "Studio Headphones", StableId = "stable-out-2" },
        ];
        public HotkeyViewModel OutputHotkey { get; } = new();
        public HotkeyViewModel OutputReverseHotkey { get; } = new();
        public HotkeyViewModel InputHotkey { get; } = new();
        public HotkeyViewModel InputReverseHotkey { get; } = new();
        public Settings? CachedSettings { get; set; }
        public AppTheme LiveTheme { get; set; } = AppTheme.System;
        public bool LiveRunAtStartup { get; set; }
        public bool OutputHotkeysEnabled { get; set; } = true;
        public bool InputHotkeysEnabled { get; set; } = true;
        public List<AudioRoutine> Routines { get; } = [];
        public bool LivePreserveAudioLevels { get; set; } = true;
        public bool LiveKeepMuteStateWhenSwitching { get; set; } = true;
        public bool LiveOverlayEnabled { get; set; } = true;
        public OverlayPosition LiveOverlayPosition { get; set; } = OverlayPosition.TopRight;
        public string LiveOverlayDurationSecondsText { get; set; } = "3";
        public int LanguageChangedCount { get; private set; }
        public int FeedbackRefreshCount { get; private set; }
        public int ReportHotkeyAvailabilityCount { get; private set; }
        public List<bool> PushToTalkNotifications { get; } = [];
        public List<bool> UpdateEnabledNotifications { get; } = [];
        public SettingsEditorViewModel Editor { get; }

        public EditorFixture()
        {
            var callbacks = new SettingsEditorCallbacks(
                GetCachedSettings: () => CachedSettings,
                GetLiveTheme: () => LiveTheme,
                GetLiveRunAtStartup: () => LiveRunAtStartup,
                GetOutputHotkeysEnabled: () => OutputHotkeysEnabled,
                GetInputHotkeysEnabled: () => InputHotkeysEnabled,
                GetRoutines: () => Routines,
                SuppressAutoSave: () => new DisposableScope(),
                OnLanguageChanged: () => LanguageChangedCount++,
                ReportHotkeyAvailability: () => ReportHotkeyAvailabilityCount++,
                QueueSettingsFeedbackRefresh: () => FeedbackRefreshCount++,
                NotifyPushToTalkModeChanged: enabled => PushToTalkNotifications.Add(enabled),
                SetUpdatesEnabled: enabled => UpdateEnabledNotifications.Add(enabled),
                GetLiveMirroredState: () => (
                    LivePreserveAudioLevels,
                    LiveKeepMuteStateWhenSwitching,
                    LiveOverlayEnabled,
                    LiveOverlayPosition,
                    LiveOverlayDurationSecondsText));

            Editor = new SettingsEditorViewModel(
                Hotkeys,
                Localization,
                () => OutputDevices,
                OutputHotkey,
                OutputReverseHotkey,
                InputHotkey,
                InputReverseHotkey,
                callbacks);
        }

        public void Dispose()
        {
            Editor.DetachOwnedEventHandlers();
            Hotkeys.Dispose();
        }
    }

    [Fact]
    public void TrayAndMidiExpanders_SummarizeWhileCollapsedAndKeepManualChoicesOnSave()
    {
        using var fixture = new EditorFixture();
        var editor = fixture.Editor;
        var settings = new Settings();
        fixture.CachedSettings = settings;
        editor.SyncFromCurrentState();
        Assert.False(editor.SettingsTrayClicksExpanded);
        Assert.False(editor.SettingsMidiVolumeControlsExpanded);
        Assert.False(editor.SettingsMidiPortFilterExpanded);

        settings.App.TrayMiddleClickAction = TrayLeftClickAction.QuickMixer;
        settings.Midi.VolumeControls = [new() { Enabled = false, Control = "Midi:Ch1:CC7" }];
        editor.SyncFromCurrentState();
        Assert.False(editor.SettingsTrayClicksExpanded);
        Assert.False(editor.SettingsMidiVolumeControlsExpanded);
        Assert.False(editor.SettingsMidiPortFilterExpanded);
        Assert.Equal("1 customized", editor.TrayClicksSummary);
        Assert.Equal("1 disabled", editor.MidiVolumeControlsSummary);

        editor.SettingsTrayClicksExpanded = true;
        editor.SettingsMidiVolumeControlsExpanded = true;
        editor.SyncFromCurrentState();
        Assert.True(editor.SettingsTrayClicksExpanded);
        Assert.True(editor.SettingsMidiVolumeControlsExpanded);
        editor.SettingsMidiVolumeControlsExpanded = false;

        settings.Midi.VolumeControls.Clear();
        settings.Midi.IncludedPorts = ["Desk"];
        editor.SyncFromCurrentState();
        Assert.True(editor.SettingsTrayClicksExpanded);
        Assert.False(editor.SettingsMidiVolumeControlsExpanded);
        Assert.False(editor.SettingsMidiPortFilterExpanded);
        Assert.Empty(editor.MidiVolumeControlsSummary);
        Assert.Equal("1 included", editor.MidiPortFilterSummary);
    }

    [Fact]
    public void Summaries_FollowDraftEditsAndLanguageWithoutChangingExpansion()
    {
        using var fixture = new EditorFixture();
        var editor = fixture.Editor;
        var changes = new List<string?>();
        editor.PropertyChanged += (_, args) => changes.Add(args.PropertyName);
        editor.SettingsPlayPauseHotkeyDraft = "Ctrl+Alt+P";
        Assert.Contains(nameof(editor.MediaShortcutsSummary), changes);
        Assert.Equal("1 assigned", editor.MediaShortcutsSummary);
        editor.SettingsMidiIncludedPortsDraft = "Desk, Desk, Keys";
        editor.SettingsMidiExcludedPortsDraft = "Virtual";
        Assert.Equal("2 included · 1 excluded", editor.MidiPortFilterSummary);

        editor.AddMidiVolumeControl();
        Assert.True(editor.SettingsMidiVolumeControlsExpanded);
        editor.SelectedMidiVolumeControl!.Enabled = true;
        editor.ImportMidiDrafts([new() { Control = "Midi:Ch1:CC7" }]);
        Assert.Equal("1 enabled · 1 disabled", editor.MidiVolumeControlsSummary);
        editor.SettingsMidiVolumeControlsExpanded = false;
        changes.Clear();
        editor.SettingsLanguageDraft = "es";
        Assert.Equal("1 asignado", editor.MediaShortcutsSummary);
        Assert.Equal("2 incluidos · 1 excluido", editor.MidiPortFilterSummary);
        Assert.Equal("1 habilitado · 1 deshabilitado", editor.MidiVolumeControlsSummary);
        editor.SettingsLanguageDraft = "pt-BR";
        Assert.Equal("1 atribuído", editor.MediaShortcutsSummary);
        Assert.Equal("2 incluídas · 1 excluída", editor.MidiPortFilterSummary);
        Assert.Equal("1 ativado · 1 desativado", editor.MidiVolumeControlsSummary);
        Assert.Contains(nameof(editor.MidiVolumeControlsSummary), changes);
        Assert.False(editor.SettingsMidiVolumeControlsExpanded);
        editor.SettingsPlayPauseHotkeyDraft = "";
        Assert.Empty(editor.MediaShortcutsSummary);
    }

    [Fact]
    public void MidiSummaries_NotifyOnAddToggleAndRemovalButSkipUnrelatedEdits()
    {
        using var fixture = new EditorFixture();
        var editor = fixture.Editor;
        var summaries = new List<string>();
        editor.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(editor.MidiVolumeControlsSummary))
                summaries.Add(editor.MidiVolumeControlsSummary);
        };

        editor.AddMidiVolumeControl();
        var mapping = Assert.Single(editor.SettingsMidiVolumeControlsDraft);
        mapping.TargetAppName = "Music";
        mapping.Control = "Midi:Ch1:CC7";
        mapping.Enabled = false;
        mapping.RemoveCommand.Execute(null);
        Assert.Equal(["1 enabled", "1 disabled", ""], summaries);
    }

    [Fact]
    public void MidiIndicatorsAreStagedAndSurvivePartialSyncUntilExplicitlyCleared()
    {
        using var fixture = new EditorFixture();
        var editor = fixture.Editor;
        var previous = new Settings();
        MidiIndicator led = new("Desk", 1, 64, MidiIndicatorState.Deafen);
        previous.Midi.Indicators = [led];
        fixture.CachedSettings = previous;
        editor.SyncFromCurrentState();
        Assert.Equal(1, editor.MidiIndicatorsCount);
        editor.SettingsMidiIndicatorsDraft = [led with { Note = 65 }];
        fixture.CachedSettings = new Settings();
        editor.SyncFromCurrentState(previous: previous);
        var applied = editor.BuildAppliedSettingsInput(false, false, 2, 5, 2, 2, 2);
        Assert.Equal(65, Assert.Single(applied.Hotkeys.MidiIndicators!).Note);
        Assert.Equal(64, Assert.Single(previous.Midi.Indicators).Note);
        editor.SettingsMidiIndicatorsDraft = [];
        Assert.Empty(editor.BuildAppliedSettingsInput(false, false, 2, 5, 2, 2, 2).Hotkeys.MidiIndicators!);
    }

    [Fact]
    public void MidiPortSummary_SameCountEditsStillUpdateTheAppliedFilters()
    {
        using var fixture = new EditorFixture();
        var editor = fixture.Editor;
        editor.SettingsMidiIncludedPortsDraft = "Desk, Keys";
        editor.SettingsMidiExcludedPortsDraft = "Virtual";
        var changes = new List<string?>();
        editor.PropertyChanged += (_, args) => changes.Add(args.PropertyName);
        editor.SettingsMidiIncludedPortsDraft = "Keys, keys\r\n Stage";
        editor.SettingsMidiExcludedPortsDraft = "Loop, Loop";
        Assert.DoesNotContain(nameof(editor.MidiPortFilterSummary), changes);
        var applied = editor.BuildAppliedSettingsInput(false, false, 2, 5, 2, 2, 2);
        Assert.Equal(["Keys", "Stage"], applied.Hotkeys.MidiIncludedPorts);
        Assert.Equal(["Loop"], applied.Hotkeys.MidiExcludedPorts);
        editor.SettingsMidiIncludedPortsDraft = "";
        Assert.Contains(nameof(editor.MidiPortFilterSummary), changes);
        Assert.Equal("1 excluded", editor.MidiPortFilterSummary);
        Assert.Equal(["Keys", "Stage"], applied.Hotkeys.MidiIncludedPorts);
    }

    [Theory]
    [InlineData("２，５", "１：０５", "３．５")]
    [InlineData("٢٫٥", "١:٠٥", "٣٫٥")]
    [InlineData("۲٫۵", "۱:۰۵", "۳٫۵")]
    public void NumericEditorsAcceptLocalizedDigitsWithoutChangingTheDraft(string seconds, string seek, string volume)
    {
        using var fixture = new EditorFixture();
        var editor = fixture.Editor;
        editor.SettingsOverlayDurationSecondsDraft = seconds;
        editor.SettingsSeekStepSecondsDraft = seek;
        editor.RefreshFieldValidation();
        Assert.False(editor.HasErrors);
        Assert.True(editor.TryGetOverlayDurationSeconds(out double duration));
        Assert.Equal(2.5, duration);
        Assert.Equal(seconds, editor.SettingsOverlayDurationSecondsDraft);
        Assert.Equal(seek, editor.SettingsSeekStepSecondsDraft);
        Assert.True(SettingsEditorViewModel.TryGetVolumeStepPercent(volume, out decimal step));
        Assert.Equal(3.5m, step);
        Assert.False(VolumePercent.TryParseStep(volume, out _));
        Assert.False(SettingsEditorViewModel.TryGetVolumeStepPercent("３。５", out _));
    }

    [Fact]
    public void RevealInvalidSections_PreservesManualChoicesAndSelectsTheInvalidMapping()
    {
        using var fixture = new EditorFixture();
        var editor = fixture.Editor;
        editor.SettingsSeekForwardHotkeyDraft = "Ctrl+Right";
        editor.SettingsSeekStepSecondsDraft = "invalid";
        editor.SettingsTrayClicksExpanded = true;
        editor.AddMidiVolumeControl();
        var invalid = editor.SelectedMidiVolumeControl!;
        invalid.Enabled = true;
        invalid.Control = "";
        editor.AddMidiVolumeControl();
        editor.SelectedMidiVolumeControl!.Control = "Midi:Ch1:CC8";
        editor.SettingsMidiVolumeControlsExpanded = false;
        editor.RefreshFieldValidation();
        editor.RevealInvalidSections();
        Assert.True(editor.SettingsSeekControlsExpanded);
        Assert.True(editor.SettingsTrayClicksExpanded);
        Assert.False(editor.SettingsAppShortcutsExpanded);
        Assert.True(editor.SettingsMidiVolumeControlsExpanded);
        Assert.Same(invalid, editor.SelectedMidiVolumeControl);
    }

    [Fact]
    public void MidiReloadReplacesIdentityAndSummaryEvenWhenControlIsUnchanged()
    {
        using var fixture = new EditorFixture();
        var editor = fixture.Editor;
        var settings = new Settings();
        settings.Midi.VolumeControls = [new() { Control = "Midi:Ch1:CC7", Name = "Old" }];
        fixture.CachedSettings = settings;
        editor.SyncFromCurrentState();
        var replacement = new MidiVolumeMapping { Control = "Midi:Ch1:CC7", Name = "New" };
        settings.Midi.VolumeControls = [replacement];
        Assert.Contains("MIDI faders & knobs", editor.EnumerateDraftChanges(settings));
        editor.SyncFromCurrentState();
        Assert.DoesNotContain("MIDI faders & knobs", editor.EnumerateDraftChanges(settings));
        Assert.Equal(replacement.Id, editor.SelectedMidiVolumeControl!.Id);
        Assert.Contains("New", editor.SelectedMidiVolumeControl.MappingSummary);
    }

    [Fact]
    public void MidiEditsFlagBothFeedbackOwnersAndClearWhenResolved()
    {
        using var fixture = new EditorFixture();
        var editor = fixture.Editor;
        editor.AddMidiVolumeControl();
        editor.AddMidiVolumeControl();
        var left = editor.SettingsMidiVolumeControlsDraft[0];
        var right = editor.SettingsMidiVolumeControlsDraft[1];
        left.Control = right.Control = "Midi:Ch1:CC7";
        right.TargetKind = MidiVolumeTargetKind.MainInput;
        left.FeedbackPort = "Desk";
        right.FeedbackPort = " desk ";
        string warning = fixture.Localization["Validation_MidiDuplicateFeedbackGuidance"];
        Assert.Equal(warning, left.ValidationError);
        Assert.Equal(warning, right.ValidationError);
        Assert.False(editor.CanExportAllMidi);
        right.Control = "Midi:Ch1:CC8";
        Assert.True(editor.CanExportAllMidi);
        left.MuteNoteText = "09";
        right.MuteNoteText = "9";
        Assert.Equal(warning, left.ValidationError);
        Assert.Equal(warning, right.ValidationError);
        left.Enabled = false;
        Assert.True(editor.CanExportAllMidi);
        left.Enabled = true;
        Assert.False(editor.CanExportAllMidi);
        right.Control = "Midi:Ch2:CC8";
        Assert.True(editor.CanExportAllMidi);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MidiEditsRecheckAssignedGlobalAndRoutineShortcuts(bool routine)
    {
        using var fixture = new EditorFixture();
        var editor = fixture.Editor;
        if (routine) fixture.Routines.Add(new AudioRoutine { Enabled = true, Hotkey = "midi:Any:CC7" });
        else editor.SettingsMuteOutputHotkeyDraftCapture.LoadFromString("Midi:Any:CC7");
        editor.AddMidiVolumeControl();
        var row = Assert.Single(editor.SettingsMidiVolumeControlsDraft);
        row.Control = "Midi:Ch3:CC7";
        Assert.Equal(fixture.Localization["Validation_MidiShortcutConflictGuidance"], row.ValidationError);
        if (!routine) Assert.True(editor.SettingsMuteOutputHotkeyDraftCapture.HasWarning);
        row.Control = "Midi:Ch3:CC8";
        Assert.True(editor.CanExportAllMidi);
        Assert.False(editor.SettingsMuteOutputHotkeyDraftCapture.HasWarning);
    }

    [Fact]
    public void MidiSelectionTracksAddsImportsRemovalAndReloadById()
    {
        using var fixture = new EditorFixture();
        var editor = fixture.Editor;
        var drafts = editor.SettingsMidiVolumeControlsDraft;
        editor.AddMidiVolumeControl();
        var original = Assert.Single(drafts);
        Assert.Same(original, editor.SelectedMidiVolumeControl);
        editor.ImportMidiDrafts([new() { Control = "Midi:Ch1:CC7" }, new() { Control = "Midi:Ch2:CC8" }]);
        var imported = drafts[1];
        Assert.Same(imported, editor.SelectedMidiVolumeControl);
        Assert.False(imported.Enabled);
        original.RemoveCommand.Execute(null);
        Assert.Same(imported, editor.SelectedMidiVolumeControl);

        var settings = new Settings();
        settings.Midi.VolumeControls = [drafts[1].ToModel(), imported.ToModel()];
        fixture.CachedSettings = settings;
        editor.SyncFromCurrentState();
        Assert.NotSame(imported, editor.SelectedMidiVolumeControl);
        Assert.Same(drafts[1], editor.SelectedMidiVolumeControl);
        Assert.Equal(imported.Id, editor.SelectedMidiVolumeControl!.Id);
        drafts[1].RemoveCommand.Execute(null);
        Assert.Same(Assert.Single(drafts), editor.SelectedMidiVolumeControl);
        drafts[0].RemoveCommand.Execute(null);
        Assert.Null(editor.SelectedMidiVolumeControl);
    }

    [Fact]
    public void SyncFromCurrentState_FullSyncPopulatesAllDrafts_AndPartialCliSyncPreservesDirtyDrafts()
    {
        using var fixture = new EditorFixture();
        var initial = new Settings();
        initial.App.AutoSaveEnabled = true;
        initial.Hotkeys.App.ToggleAppVisibility = null!;
        initial.Hotkeys.Media.PlayPause = "Ctrl+Alt+P";
        initial.Hotkeys.Listen.MonitorOutputDeviceId = "out-1";
        initial.Hotkeys.Listen.MonitorOutputDeviceName = "Desk Speakers";
        initial.Hotkeys.Listen.MonitorOutputDeviceStableId = "stable-out-1";

        fixture.CachedSettings = initial;
        fixture.LiveTheme = AppTheme.Dark;
        fixture.LiveRunAtStartup = true;
        fixture.LiveOverlayDurationSecondsText = "4.5";

        fixture.Editor.SyncFromCurrentState();

        Assert.True(fixture.Editor.SettingsAutoSaveEnabledDraft);
        Assert.Equal(AppTheme.Dark, fixture.Editor.SettingsThemeDraft);
        Assert.True(fixture.Editor.SettingsRunAtStartupDraft);
        Assert.Equal(AppConstants.Hotkeys.DefaultToggleAppVisibility, fixture.Editor.SettingsToggleAppVisibilityHotkeyDraft);
        Assert.Equal("Ctrl+Alt+P", fixture.Editor.SettingsPlayPauseHotkeyDraft);
        Assert.Equal("out-1", fixture.Editor.SettingsListenMonitorOutputDeviceIdDraft);
        Assert.Equal("4.5", fixture.Editor.SettingsOverlayDurationSecondsDraft);
        Assert.False(fixture.Editor.SettingsMediaShortcutsExpanded);
        Assert.Equal("1 assigned", fixture.Editor.MediaShortcutsSummary);

        // User edits two drafts locally so they become dirty relative to initial.
        fixture.Editor.SettingsPlayPauseHotkeyDraft = "Ctrl+Alt+J";
        fixture.Editor.SettingsAutoSaveEnabledDraft = false;

        // CLI writes an update to both PlayPause (dirty locally) and NextTrack (clean locally), plus PlayAppSounds.
        Settings previous = initial.Clone();
        Settings next = initial.Clone();
        next.Hotkeys.Media.PlayPause = "Ctrl+Alt+K";
        next.Hotkeys.Media.NextTrack = "Ctrl+Alt+N";
        next.App.AutoSaveEnabled = true;
        next.App.PlayAppSounds = false;
        fixture.CachedSettings = next;

        fixture.Editor.SyncFromCurrentState(previous: previous);

        // Dirty drafts stay intact; clean drafts pick up CLI changes.
        Assert.Equal("Ctrl+Alt+J", fixture.Editor.SettingsPlayPauseHotkeyDraft);
        Assert.False(fixture.Editor.SettingsAutoSaveEnabledDraft);
        Assert.Equal("Ctrl+Alt+N", fixture.Editor.SettingsNextTrackHotkeyDraft);
        Assert.False(fixture.Editor.SettingsPlayAppSoundsDraft);
    }

    [Fact]
    public void EnumerateDraftChanges_HandlesNullDefaultToggleAppVisibilityAndOptionalValidationFields()
    {
        using var fixture = new EditorFixture();
        var saved = new Settings();
        saved.Hotkeys.App.ToggleAppVisibility = null!;
        saved.Overlay.Enabled = false;
        saved.Overlay.DurationSeconds = 3;
        fixture.CachedSettings = saved;
        fixture.LiveOverlayEnabled = false;
        fixture.LiveOverlayDurationSecondsText = "3";

        fixture.Editor.SyncFromCurrentState();

        // Default ToggleAppVisibility draft matches null persisted setting (no spurious change).
        Assert.Empty(fixture.Editor.EnumerateDraftChanges(saved));

        // Explicitly clearing ToggleAppVisibility reports a change.
        fixture.Editor.SettingsToggleAppVisibilityHotkeyDraft = string.Empty;
        Assert.Contains("Show/hide hotkey", fixture.Editor.EnumerateDraftChanges(saved));

        // While overlay is disabled, invalid overlay duration is ignored; once enabled it reports a change.
        fixture.Editor.SettingsToggleAppVisibilityHotkeyDraft = AppConstants.Hotkeys.DefaultToggleAppVisibility;
        fixture.Editor.SettingsOverlayDurationSecondsDraft = "invalid";
        Assert.DoesNotContain("Overlay duration", fixture.Editor.EnumerateDraftChanges(saved));
        fixture.Editor.SettingsOverlayEnabledDraft = true;
        Assert.Contains("Overlay duration", fixture.Editor.EnumerateDraftChanges(saved));

        // Volume step invalid text is ignored until a volume hotkey is configured.
        fixture.Editor.SettingsOutputVolumeStepPercentDraft = "bad";
        Assert.DoesNotContain("Output volume step", fixture.Editor.EnumerateDraftChanges(saved));
        fixture.Editor.SettingsOutputVolumeUpHotkeyDraft = "Ctrl+Alt+F7";
        Assert.Contains("Output volume step", fixture.Editor.EnumerateDraftChanges(saved));
    }

    [Fact]
    public void SettingsOverlayEnabledDraft_UpdatesFieldValidationBeforeRaisingPropertyChanged()
    {
        using var fixture = new EditorFixture();
        fixture.Editor.SettingsOverlayEnabledDraft = false;
        fixture.Editor.SettingsOverlayDurationSecondsDraft = "not-a-number";
        fixture.Editor.RefreshFieldValidation();
        Assert.False(fixture.Editor.HasErrors);

        bool? observedHasErrorsDuringNotification = null;
        int observedDurationErrorCount = 0;
        fixture.Editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SettingsEditorViewModel.SettingsOverlayEnabledDraft))
            {
                observedHasErrorsDuringNotification = fixture.Editor.HasErrors;
                observedDurationErrorCount = fixture.Editor.GetErrors(nameof(SettingsEditorViewModel.SettingsOverlayDurationSecondsDraft))
                    .Cast<object>()
                    .Count();
            }
        };

        fixture.Editor.SettingsOverlayEnabledDraft = true;

        Assert.True(observedHasErrorsDuringNotification);
        Assert.Equal(1, observedDurationErrorCount);

        var errorChangedProps = new List<string?>();
        fixture.Editor.ErrorsChanged += (_, e) => errorChangedProps.Add(e.PropertyName);
        fixture.Editor.SettingsLanguageDraft = "es";

        Assert.Equal("es", fixture.Localization.Language);
        Assert.Equal(1, fixture.LanguageChangedCount);
        Assert.Contains(nameof(SettingsEditorViewModel.SettingsOverlayDurationSecondsDraft), errorChangedProps);
    }

    [Fact]
    public void RefreshHotkeyDisplayLabels_DoesNotRaisePropertyChanged_AndSetHotkeyDraftNotifiesOnce()
    {
        using var fixture = new EditorFixture();
        var notifications = new List<string?>();
        fixture.Editor.PropertyChanged += (_, e) => notifications.Add(e.PropertyName);

        fixture.Editor.SettingsPlayPauseHotkeyDraft = "Ctrl+Alt+P";
        Assert.Equal(1, notifications.Count(name => name == nameof(SettingsEditorViewModel.SettingsPlayPauseHotkeyDraft)));

        notifications.Clear();
        fixture.Editor.RefreshHotkeyDisplayLabels();

        Assert.Empty(notifications);
    }

    [Fact]
    public void ConflictIndicators_AndRegistrationWarnings_TrackDuplicatesAndNullDefaultToggleAppVisibility()
    {
        using var fixture = new EditorFixture();
        fixture.Editor.SettingsPlayPauseHotkeyDraft = "Ctrl+Alt+F8";
        fixture.Editor.SettingsNextTrackHotkeyDraft = "Ctrl+Alt+F8";

        Assert.True(fixture.Editor.SettingsPlayPauseHotkeyHasConflict);
        Assert.True(fixture.Editor.SettingsNextTrackHotkeyHasConflict);

        fixture.Editor.SettingsNextTrackHotkeyDraft = string.Empty;
        Assert.False(fixture.Editor.SettingsPlayPauseHotkeyHasConflict);
        Assert.False(fixture.Editor.SettingsNextTrackHotkeyHasConflict);

        // Even when ToggleAppVisibility is null on Settings, its effective default binding still reflects registration warnings.
        var outcomesField = typeof(HotkeyService).GetField("_registrationOutcomeById", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(outcomesField);
        var outcomes = Assert.IsType<Dictionary<int, HotkeyRegistrationOutcome>>(outcomesField!.GetValue(fixture.Hotkeys));
        outcomes[AppConstants.Hotkeys.ToggleAppVisibilityHotkeyId] = new HotkeyRegistrationOutcome(HotkeyRegistrationOutcomeKind.ExternalConflict, string.Empty);

        var settings = new Settings();
        settings.Hotkeys.App.ToggleAppVisibility = null!;
        fixture.Editor.RefreshRegistrationWarningsForAllHotkeys(settings);

        Assert.True(fixture.Editor.SettingsToggleAppVisibilityHotkeyHasConflict);
        Assert.Equal(HotkeyWarningKind.ExternalConflict, fixture.Editor.SettingsToggleAppVisibilityHotkeyDraftCapture.WarningKind);
    }

    [Fact]
    public void DetachOwnedEventHandlers_StopsForwardingHotkeyDraftChanges()
    {
        using var fixture = new EditorFixture();
        var notifications = new List<string?>();
        fixture.Editor.PropertyChanged += (_, e) => notifications.Add(e.PropertyName);

        fixture.OutputHotkey.LoadFromString("Ctrl+Alt+O");
        fixture.Editor.SettingsPlayPauseHotkeyDraftCapture.LoadFromString("Ctrl+Alt+P");
        Assert.Contains(nameof(AppViewModel.Hotkey), notifications);
        Assert.Contains(nameof(SettingsEditorViewModel.SettingsPlayPauseHotkeyDraft), notifications);

        notifications.Clear();
        fixture.Editor.DetachOwnedEventHandlers();

        fixture.OutputHotkey.LoadFromString("Ctrl+Alt+1");
        fixture.Editor.SettingsPlayPauseHotkeyDraftCapture.LoadFromString("Ctrl+Alt+2");
        Assert.Empty(notifications);
    }

    [Fact]
    public void ConflictIndicators_HandleThreeWayTransitions_AndExcludeDisabledPushToTalkSlot()
    {
        using var fixture = new EditorFixture();
        fixture.Editor.SettingsPushToTalkEnabledDraft = false;
        fixture.Editor.SettingsPushToTalkHotkeyDraft = "Ctrl+Alt+F8";
        fixture.Editor.SettingsPlayPauseHotkeyDraft = "Ctrl+Alt+F8";
        fixture.Editor.SettingsNextTrackHotkeyDraft = "Ctrl+Alt+F8";

        Assert.True(fixture.Editor.SettingsPlayPauseHotkeyHasConflict);
        Assert.True(fixture.Editor.SettingsNextTrackHotkeyHasConflict);
        Assert.False(fixture.Editor.SettingsPushToTalkHotkeyHasConflict);

        var conflictNotifications = new List<string?>();
        fixture.Editor.PropertyChanged += (_, e) => conflictNotifications.Add(e.PropertyName);

        // Adding a third active hotkey sharing the same combo still raises warning notifications.
        fixture.Editor.SettingsPreviousTrackHotkeyDraft = "Ctrl+Alt+F8";
        Assert.True(fixture.Editor.SettingsPreviousTrackHotkeyHasConflict);
        Assert.Contains(nameof(SettingsEditorViewModel.SettingsPreviousTrackHotkeyHasConflict), conflictNotifications);

        // Enabling push-to-talk refreshes conflict indicators immediately.
        conflictNotifications.Clear();
        fixture.Editor.SettingsPushToTalkEnabledDraft = true;
        Assert.True(fixture.Editor.SettingsPushToTalkHotkeyHasConflict);
        Assert.Contains(nameof(SettingsEditorViewModel.SettingsPushToTalkHotkeyHasConflict), conflictNotifications);
    }

    [Fact]
    public void NormalizeScheduleTimeZoneIdForUi_DefaultsBlankAutoAndInvalidToAutomaticAndNormalizesIanaIds()
    {
        Assert.Equal(string.Empty, SettingsEditorViewModel.NormalizeScheduleTimeZoneIdForUi(""));
        Assert.Equal(string.Empty, SettingsEditorViewModel.NormalizeScheduleTimeZoneIdForUi("  "));
        Assert.Equal(string.Empty, SettingsEditorViewModel.NormalizeScheduleTimeZoneIdForUi("auto"));
        Assert.Equal("UTC", SettingsEditorViewModel.NormalizeScheduleTimeZoneIdForUi("utc"));
        Assert.Equal("UTC", SettingsEditorViewModel.NormalizeScheduleTimeZoneIdForUi("Etc/UTC"));
        Assert.Equal("Eastern Standard Time", SettingsEditorViewModel.NormalizeScheduleTimeZoneIdForUi("America/New_York"));
        Assert.Equal(string.Empty, SettingsEditorViewModel.NormalizeScheduleTimeZoneIdForUi("Mars/Olympus"));

        var autoOption = new ScheduleTimeZoneOption(string.Empty, ExplicitDisplayName: null);
        Assert.Equal("Windows default", autoOption.DisplayPresentation(LocalizationService.English));
        Assert.Equal(LocalizationService.Default["Settings_ScheduleTimeZoneAuto"], autoOption.ToString());

        var utcOption = new ScheduleTimeZoneOption("UTC", "(UTC) Coordinated Universal Time");
        Assert.Equal("(UTC) Coordinated Universal Time", utcOption.DisplayPresentation(LocalizationService.English));
        Assert.Equal("(UTC) Coordinated Universal Time", utcOption.ToString());
    }
}
