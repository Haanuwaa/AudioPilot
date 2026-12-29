using System.Collections.ObjectModel;
using System.ComponentModel;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Services.Speech;

namespace AudioPilot.ViewModels;

internal sealed partial class RoutineEditorViewModel
{
    internal sealed class TriggerEntry(RoutineTrigger trigger) : INotifyPropertyChanged
    {
        private bool _isBeingEdited;
        internal RoutineTrigger Trigger { get; private set; } = trigger;
        public string Summary => Trigger.Summary;
        public Func<LocalizationService, string> SummaryPresentation => localization => Trigger.FormatSummary(localization);
        public string? SpeechNoticeKey { get; private set; } = GetSpeechNotice(trigger);

        private static string? GetSpeechNotice(RoutineTrigger value)
        {
            if (value.Speech is not { } settings) return null;
            return SpeechAnalysis.GetNotice(value.AppPath, settings) switch
            {
                SpeechNotice.PermissionRequired => "Routine_SpeechPending",
                SpeechNotice.Unavailable => "Routine_SpeechUnavailable",
                _ => null,
            };
        }

        internal void RefreshSpeechNotice()
        {
            string? notice = IsBeingEdited ? null : GetSpeechNotice(Trigger);
            if (notice == SpeechNoticeKey) return;
            SpeechNoticeKey = notice;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SpeechNoticeKey)));
        }

        public bool IsBeingEdited
        {
            get => _isBeingEdited;
            internal set
            {
                if (_isBeingEdited == value) return;
                _isBeingEdited = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsBeingEdited)));
                RefreshSpeechNotice();
            }
        }
        internal void Update(RoutineTrigger value)
        {
            string previousSummary = Trigger.Summary;
            bool sourceChanged = Trigger.Speech != value.Speech || (value.Speech != null && Trigger.AppPath != value.AppPath);
            Trigger = value;
            if (sourceChanged) RefreshSpeechNotice();
            if (!string.Equals(previousSummary, value.Summary, StringComparison.Ordinal))
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Summary)));
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    internal void RefreshSpeechNotices()
    {
        foreach (var entry in _triggerEntries)
            if (entry.Trigger.Speech != null) entry.RefreshSpeechNotice();
    }

    private readonly List<RoutineTrigger> _initialTriggers;
    private readonly ObservableCollection<TriggerEntry> _triggerEntries = [];
    private RoutineTriggerDraftViewModel? _activeTriggerDraft;
    private int _selectedTriggerIndex;
    private int _editingTriggerIndex = -1;
    private bool _loadingTrigger;
    private bool _triggerEntriesInitialized;
    private bool _isEditingAutomaticTrigger;

    public RoutineTriggerDraftViewModel? ActiveTriggerDraft => _activeTriggerDraft;
    internal RoutineTriggerDraftViewModel CurrentTriggerDraft => _activeTriggerDraft ?? _selectedTriggerDraft;

    public bool IsEditingAutomaticTrigger => _isEditingAutomaticTrigger;
    public bool CanSaveRoutine => !_isEditingAutomaticTrigger;
    public bool HasAutomaticTriggers => _triggerEntriesInitialized
        ? _triggerEntries.Count > 0
        : _initialTriggers.Count > 0 || !_selectedTriggerDraft.IsHotkeyTriggerSelected;
    public bool ShowTriggerEmptyState => !HasAutomaticTriggers && !_isEditingAutomaticTrigger;
    public string TriggerEditorHeading => _activeTriggerDraft?.TriggerEditorHeading ?? (_selectedTriggerIndex < 0 ? "New trigger" : "Edit trigger");
    public string TriggerEditorConfirmText => _activeTriggerDraft?.TriggerEditorConfirmText ?? (_selectedTriggerIndex < 0 ? "Add trigger" : "Save trigger");
    public string? TriggerEditorError => _activeTriggerDraft?.TriggerEditorError;
    public LocalizedText? TriggerEditorErrorText => _activeTriggerDraft?.TriggerEditorErrorText;

    public ObservableCollection<TriggerEntry> TriggerEntries
    {
        get { EnsureTriggerEntries(); return _triggerEntries; }
    }

    internal bool HasPackagedAppTrigger => _triggerEntriesInitialized
        ? _triggerEntries.Any(static entry => entry.Trigger.Kind == RoutineTriggerKind.Application && RoutineTriggerPathHelper.LooksLikePackagedAppId(entry.Trigger.AppPath))
        : _initialTriggers.Any(static trigger => trigger.Kind == RoutineTriggerKind.Application && RoutineTriggerPathHelper.LooksLikePackagedAppId(trigger.AppPath));

    private bool HasConfirmedSchedule => _triggerEntriesInitialized
        ? _triggerEntries.Any(static entry => entry.Trigger.Kind == RoutineTriggerKind.Scheduled)
        : _initialTriggers.Count > 0
            ? _initialTriggers.Exists(static trigger => trigger.Kind == RoutineTriggerKind.Scheduled)
            : _selectedTriggerDraft.IsScheduledTriggerSelected;

    private bool HasOtherStatefulTriggers => !_triggerEntriesInitialized
        ? _initialTriggers?.Skip(1).Any(static trigger => trigger.IsStateful) == true
        : _triggerEntries.Where((_, index) => index != _selectedTriggerIndex).Any(static entry => entry.Trigger.IsStateful);

    public bool CanAddAutomaticTrigger => !_isEditingAutomaticTrigger && TriggerEntries.Count < AudioRoutine.MaxAutomaticTriggers;
    public bool CanRemoveTrigger => !_isEditingAutomaticTrigger && _selectedTriggerIndex >= 0 && _selectedTriggerIndex < _triggerEntries.Count;

    public int SelectedTriggerIndex
    {
        get => _isEditingAutomaticTrigger ? _editingTriggerIndex : _selectedTriggerIndex;
        set
        {
            EnsureTriggerEntries();
            if (_loadingTrigger || _isEditingAutomaticTrigger || value < 0 || value >= _triggerEntries.Count || value == _selectedTriggerIndex) return;
            SaveSelectedTrigger();
            _selectedTriggerIndex = value;
            LoadSelectedTrigger();
            OnPropertyChanged();
        }
    }

    private void EnsureTriggerEntries()
    {
        if (_triggerEntriesInitialized) return;
        _triggerEntriesInitialized = true;
        foreach (var trigger in _initialTriggers) _triggerEntries.Add(new(trigger.Copy()));
        if (_triggerEntries.Count == 0 && !_selectedTriggerDraft.IsHotkeyTriggerSelected)
            _triggerEntries.Add(new(_selectedTriggerDraft.Capture()));
        _selectedTriggerIndex = _triggerEntries.Count > 0 ? 0 : -1;
    }

    private void SaveSelectedTrigger()
    {
        if (_loadingTrigger || _isEditingAutomaticTrigger || _selectedTriggerIndex < 0 || _triggerEntries.Count == 0) return;
        TriggerEntry entry = _triggerEntries[_selectedTriggerIndex];
        // An unrelated edit must not silently arm a malformed imported trigger.
        // Explicit trigger edits replace the row through ConfirmTriggerEdit.
        if (!RoutineTrigger.IsValidObsOption(entry.Trigger.Kind, entry.Trigger.Obs)) return;
        entry.Update(_selectedTriggerDraft.Capture(entry.Trigger.Id));
    }

    private void LoadSelectedTrigger() => LoadIntoSelectedDraft(_selectedTriggerIndex >= 0 && _selectedTriggerIndex < _triggerEntries.Count
        ? _triggerEntries[_selectedTriggerIndex].Trigger : new RoutineTrigger { Kind = RoutineTriggerKind.Hotkey, TimeZoneId = _scheduleTimeZoneId });

    private void LoadIntoSelectedDraft(RoutineTrigger trigger)
    {
        _loadingTrigger = true;
        try
        {
            _selectedTriggerDraft.Load(trigger);
            RefreshRoutineDeviceChoices();
            OnPropertyChanged(nameof(CanRemoveTrigger));
            OnPropertyChanged(nameof(IsStatefulTriggerSelected));
            RefreshLaunchRules();
            OnPropertyChanged(nameof(ScheduleTimeZoneDisplayName));
            OnPropertyChanged(nameof(ScheduleTimeZoneDetails));
        }
        finally { _loadingTrigger = false; }
    }

    private void OnSelectedTriggerDraftPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_isEditingAutomaticTrigger || _updatingNetworkChoices) return;
        if (!_loadingTrigger && IsTriggerConfigurationProperty(e.PropertyName))
        {
            SaveSelectedTrigger();
        }

        if (!_loadingTrigger && e.PropertyName is nameof(RoutineTriggerDraftViewModel.IsStateful) && !IsStatefulTriggerSelected)
        {
            RestorePreviousAudioOnDeactivate = false;
        }

        string? forwarded = e.PropertyName == nameof(RoutineTriggerDraftViewModel.IsStateful)
            ? nameof(IsStatefulTriggerSelected)
            : e.PropertyName;
        if (_loadingTrigger)
        {
            if (forwarded != null) RaiseRawPropertyChanged(forwarded);
            return;
        }

        if (forwarded == nameof(IsStatefulTriggerSelected)) RefreshLaunchRules();
        OnPropertyChanged(forwarded);
    }

    private void OnActiveTriggerDraftPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_updatingNetworkChoices) return;
        // Forward draft changes to listeners on the parent VM (such as unit tests and app-path preload)
        // without mutating committed triggers or recomputing the parent routine summary on every keystroke.
        if (e.PropertyName is nameof(RoutineTriggerDraftViewModel.TriggerEditorError) or nameof(RoutineTriggerDraftViewModel.TriggerEditorErrorText))
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(e.PropertyName));
            return;
        }

        if (e.PropertyName == nameof(RoutineTriggerDraftViewModel.IsStateful))
        {
            return;
        }

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(e.PropertyName));
    }

    private static bool IsTriggerConfigurationProperty(string? propertyName) => propertyName is
        nameof(SelectedTriggerMode)
        or nameof(TriggerAppPath)
        or nameof(ScheduleTime)
        or nameof(RoutineTriggerDraftViewModel.ScheduleEnd)
        or nameof(RoutineTriggerDraftViewModel.IsScheduleRange)
        or nameof(RoutineTriggerDraftViewModel.SelectedActivity)
        or nameof(RoutineTriggerDraftViewModel.ReleaseDelaySeconds)
        or nameof(RoutineTriggerDraftViewModel.SelectedObsActivity)
        or nameof(RoutineTriggerDraftViewModel.PowerSourceIndex)
        or nameof(RoutineTriggerDraftViewModel.ScheduleTimeZoneId)
        or nameof(TriggerNetworkName)
        or nameof(RoutineTriggerDraftViewModel.Website)
        or nameof(RoutineTriggerDraftViewModel.DetectionIndex)
        or nameof(RoutineTriggerDraftViewModel.SpeechSourceIndex)
        or nameof(RoutineTriggerDraftViewModel.SelectedSpeechMicrophone)
        or nameof(RoutineTriggerDraftViewModel.SpeechSensitivityIndex)
        or nameof(RoutineTriggerDraftViewModel.RequireAppCapture)
        or nameof(RoutineTriggerDraftViewModel.SpeechMicrophoneSensitivityIndex)
        or nameof(RoutineTriggerDraftViewModel.SpeechMicrophoneMinimum)
        or nameof(RoutineTriggerDraftViewModel.SignalThreshold)
        or nameof(RoutineTriggerDraftViewModel.SignalReleaseThreshold)
        or nameof(RoutineTriggerDraftViewModel.AutomaticRelease)
        or nameof(RoutineTriggerDraftViewModel.SignalQuiet)
        or nameof(RoutineTriggerDraftViewModel.SignalMinimum)
        or nameof(RoutineTriggerDraftViewModel.SignalCooldown)
        or nameof(SelectedApplicationTriggerMode)
        or nameof(ApplicationTriggerTitlePattern)
        or nameof(ScheduleDays)
        or nameof(NotifyBeforeScheduledRun)
        or nameof(NetworkTriggerDirection)
        or nameof(SelectedApplicationTriggerTitleMatchMode)
        or nameof(RoutineTriggerDraftViewModel.SelectedChangeTarget)
        or nameof(DeviceTransition);

    private void DetachActiveTriggerDraft()
    {
        _activeTriggerDraft?.PropertyChanged -= OnActiveTriggerDraftPropertyChanged;
        _activeTriggerDraft = null;
    }

    internal void AddAutomaticTrigger()
    {
        EnsureTriggerEntries();
        if (!CanAddAutomaticTrigger) return;
        BeginTriggerEdit(-1);
    }

    internal void EditAutomaticTrigger(TriggerEntry entry)
    {
        int index = _triggerEntries.IndexOf(entry);
        if (!_isEditingAutomaticTrigger && index >= 0) BeginTriggerEdit(index);
    }

    private void BeginTriggerEdit(int index)
    {
        SaveSelectedTrigger();
        _editingTriggerIndex = index;
        _isEditingAutomaticTrigger = true;
        UpdateEditingTriggerRowHighlights();
        string defaultZone = DefaultScheduleTimeZoneId;
        RoutineTrigger seed = index >= 0 ? _triggerEntries[index].Trigger : new RoutineTrigger { TimeZoneId = defaultZone };
        string seedTimeZoneId = NormalizeTimeZoneIdPreservingInvalid(seed.TimeZoneId, defaultZone);
        var draft = new RoutineTriggerDraftViewModel(this, seedTimeZoneId, isNewTrigger: index < 0);
        draft.Load(seed);
        draft.ScheduleTimeZoneId = seedTimeZoneId;
        draft.NotifyNetworkDiscoveryUpdated();
        _activeTriggerDraft = draft;
        RefreshRoutineDeviceChoices();
        draft.PropertyChanged += OnActiveTriggerDraftPropertyChanged;
        NotifyTriggerEditorState();
    }

    internal bool ConfirmTriggerEdit()
    {
        if (!_isEditingAutomaticTrigger || _activeTriggerDraft == null) return false;
        RoutineTrigger trigger = _activeTriggerDraft.Capture(_editingTriggerIndex >= 0 ? _triggerEntries[_editingTriggerIndex].Trigger.Id : null).Normalize();
        if (trigger.Speech?.MicrophoneMinimumActiveMilliseconds is < 0 or > PlaybackSignalSettings.MaximumActiveMilliseconds)
            _activeTriggerDraft.IsMicrophoneTuningExpanded = true;
        if (trigger.PlaybackSignal is { IsValid: false } ||
            trigger.Speech is { } speech && !PlaybackSignalSettings.IsTimingValid(speech.QuietMilliseconds, speech.MinimumActiveMilliseconds, speech.CooldownMilliseconds))
            _activeTriggerDraft.IsSignalTimingExpanded = true;
        LocalizedText? error = trigger.Speech is { IsValid: false }
            ? new("Routine_SignalInvalid") : trigger.ValidateMessage();
        if (error == null && _triggerEntries.Where((_, index) => index != _editingTriggerIndex).Any(entry => entry.Trigger.Normalize().ConfigurationKey == trigger.ConfigurationKey))
            error = new("Message_ThisTriggerIsAlreadyConfigured");
        _activeTriggerDraft.SetError(error);
        if (error != null) return false;

        bool temporarySetup = !_triggerEntries.Any(static entry => entry.Trigger.IsStateful) &&
            (trigger.Kind is RoutineTriggerKind.DeviceActivity or RoutineTriggerKind.ObsStudio || trigger.EndTime != null ||
                trigger.ApplicationMode == ApplicationTriggerMode.WebsiteActive);
        if (_editingTriggerIndex >= 0)
        {
            _triggerEntries[_editingTriggerIndex].Update(trigger);
            _selectedTriggerIndex = _editingTriggerIndex;
        }
        else
        {
            _triggerEntries.Add(new(trigger));
            _selectedTriggerIndex = _triggerEntries.Count - 1;
        }

        DetachActiveTriggerDraft();
        _isEditingAutomaticTrigger = false;
        _editingTriggerIndex = -1;
        UpdateEditingTriggerRowHighlights();
        LoadSelectedTrigger();
        RestorePreviousAudioOnDeactivate = trigger.Speech != null || temporarySetup || _restorePreviousAudioOnDeactivate;
        NotifyTriggerEditorState();
        return true;
    }

    internal void CancelTriggerEdit()
    {
        if (!_isEditingAutomaticTrigger) return;
        DetachActiveTriggerDraft();
        _isEditingAutomaticTrigger = false;
        _editingTriggerIndex = -1;
        UpdateEditingTriggerRowHighlights();
        RefreshRoutineDeviceChoices();
        NotifyTriggerEditorState();
    }

    private void UpdateEditingTriggerRowHighlights()
    {
        for (int i = 0; i < _triggerEntries.Count; i++)
        {
            _triggerEntries[i].IsBeingEdited = _isEditingAutomaticTrigger && i == _editingTriggerIndex;
        }
    }

    internal void RemoveAutomaticTrigger(TriggerEntry entry)
    {
        if (_isEditingAutomaticTrigger) return;
        int index = _triggerEntries.IndexOf(entry);
        if (index < 0) return;
        _selectedTriggerIndex = index;
        RemoveSelectedTrigger();
    }

    internal void RemoveSelectedTrigger()
    {
        EnsureTriggerEntries();
        if (!CanRemoveTrigger) return;
        _loadingTrigger = true;
        try
        {
            _triggerEntries.RemoveAt(_selectedTriggerIndex);
            _selectedTriggerIndex = Math.Min(_selectedTriggerIndex, _triggerEntries.Count - 1);
        }
        finally { _loadingTrigger = false; }
        LoadSelectedTrigger();
        if (!IsStatefulTriggerSelected) RestorePreviousAudioOnDeactivate = false;
        NotifyTriggerEditorState();
    }

    private void NotifyTriggerEditorState()
    {
        RaiseRawPropertyChanged(nameof(ActiveTriggerDraft));
        RaiseRawPropertyChanged(nameof(SelectedTriggerIndex));
        RaiseRawPropertyChanged(nameof(HasAutomaticTriggers));
        RaiseRawPropertyChanged(nameof(ShowTriggerEmptyState));
        RaiseRawPropertyChanged(nameof(CanAddAutomaticTrigger));
        RaiseRawPropertyChanged(nameof(CanRemoveTrigger));
        RaiseRawPropertyChanged(nameof(IsEditingAutomaticTrigger));
        RaiseRawPropertyChanged(nameof(CanSaveRoutine));
        RaiseRawPropertyChanged(nameof(TriggerEditorHeading));
        RaiseRawPropertyChanged(nameof(TriggerEditorConfirmText));
        RaiseRawPropertyChanged(nameof(TriggerEditorError));
        RaiseRawPropertyChanged(nameof(TriggerEditorErrorText));
        RaiseRawPropertyChanged(nameof(IsStatefulTriggerSelected));
        RefreshLaunchRules();
        OnSummaryChanged(nameof(EditorSummary));
        NotifyWorkspaceStateChanged();
    }

    private void RefreshLaunchRules()
    {
        RefreshLaunchOption();
        foreach (var item in AppAudioRules)
            if (item.Rule.RouteOnLaunch) item.RefreshDisplay();
    }

    private void RaiseRawPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public AudioRoutine BuildRoutine() => BuildRoutine(out _);

    private AudioRoutine BuildRoutine(out InvalidDraftFields invalid)
    {
        EnsureTriggerEntries();
        SaveSelectedTrigger();
        return CreateRoutineSnapshot(out invalid);
    }

    // Preview, dirty checking and saving must use the same trigger list. Reading it
    // must neither create editor controls nor include an unfinished trigger edit.
    private List<RoutineTrigger> CopyConfirmedTriggers()
    {
        if (_triggerEntriesInitialized)
        {
            var result = new List<RoutineTrigger>(_triggerEntries.Count);
            foreach (var entry in _triggerEntries)
                if (entry.Trigger.Kind != RoutineTriggerKind.Hotkey) result.Add(entry.Trigger.Copy());
            return result;
        }
        if (_initialTriggers.Count > 0) return _initialTriggers.ConvertAll(static trigger => trigger.Copy());
        return _selectedTriggerDraft.IsHotkeyTriggerSelected ? [] : [_selectedTriggerDraft.Capture()];
    }
}
