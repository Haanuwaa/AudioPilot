using AudioPilot.Constants;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.ViewModels;

public sealed class SettingsEditorViewModelTests
{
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
                OutputDevices,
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

        fixture.Editor.SyncFromCurrentState(resetHotkeyExpansion: true);

        Assert.True(fixture.Editor.SettingsAutoSaveEnabledDraft);
        Assert.Equal(AppTheme.Dark, fixture.Editor.SettingsThemeDraft);
        Assert.True(fixture.Editor.SettingsRunAtStartupDraft);
        Assert.Equal(AppConstants.Hotkeys.DefaultToggleAppVisibility, fixture.Editor.SettingsToggleAppVisibilityHotkeyDraft);
        Assert.Equal("Ctrl+Alt+P", fixture.Editor.SettingsPlayPauseHotkeyDraft);
        Assert.Equal("out-1", fixture.Editor.SettingsListenMonitorOutputDeviceIdDraft);
        Assert.Equal("4.5", fixture.Editor.SettingsOverlayDurationSecondsDraft);
        Assert.True(fixture.Editor.SettingsMediaShortcutsExpanded);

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

        fixture.Editor.SyncFromCurrentState(resetHotkeyExpansion: false, previous: previous);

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

        fixture.Editor.SyncFromCurrentState(resetHotkeyExpansion: false);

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
        fixture.Editor.SettingsMasterVolumeStepPercentDraft = "bad";
        Assert.DoesNotContain("Master volume step", fixture.Editor.EnumerateDraftChanges(saved));
        fixture.Editor.SettingsMasterVolumeUpHotkeyDraft = "Ctrl+Alt+F7";
        Assert.Contains("Master volume step", fixture.Editor.EnumerateDraftChanges(saved));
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
        Assert.Contains("Automatic (Windows:", autoOption.DisplayPresentation(LocalizationService.English), StringComparison.Ordinal);
        Assert.Contains("Automática (Windows:", autoOption.DisplayPresentation(new LocalizationService("es")), StringComparison.Ordinal);
        Assert.Contains(TimeZoneInfo.Local.DisplayName, autoOption.ToString(), StringComparison.Ordinal);

        var utcOption = new ScheduleTimeZoneOption("UTC", "(UTC) Coordinated Universal Time");
        Assert.Equal("(UTC) Coordinated Universal Time", utcOption.DisplayPresentation(LocalizationService.English));
        Assert.Equal("(UTC) Coordinated Universal Time", utcOption.ToString());
    }
}
