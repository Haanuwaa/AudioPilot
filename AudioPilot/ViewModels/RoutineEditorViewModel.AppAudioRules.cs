using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Services.Routines;

namespace AudioPilot.ViewModels;

internal sealed partial class RoutineEditorViewModel
{
    private int _ruleOutputIndex;
    private int _ruleInputIndex;

    private bool _routeOnLaunch;

    public bool CanRouteOnLaunch => IsStatefulTriggerSelected && (_ruleOutputIndex > 0 || _ruleInputIndex > 0);

    public bool NewAppAudioRuleRouteOnLaunch
    {
        get => CanRouteOnLaunch && _routeOnLaunch;
        set
        {
            if (_routeOnLaunch == value) return;
            _routeOnLaunch = value && CanRouteOnLaunch;
            OnPropertyChanged();
        }
    }

    private void RefreshLaunchOption()
    {
        RaiseRawPropertyChanged(nameof(CanRouteOnLaunch));
        RaiseRawPropertyChanged(nameof(NewAppAudioRuleRouteOnLaunch));
    }

    public int NewAppAudioRuleOutputIndex
    {
        get => _ruleOutputIndex;
        set => SetRuleDevice(ref _ruleOutputIndex, value, nameof(NewAppAudioRuleOutputIndex));
    }

    public int NewAppAudioRuleInputIndex
    {
        get => _ruleInputIndex;
        set => SetRuleDevice(ref _ruleInputIndex, value, nameof(NewAppAudioRuleInputIndex));
    }

    private void SetRuleDevice(ref int index, int value, string property)
    {
        if (value < 0 || index == value) return;
        index = value;
        if (_ruleOutputIndex == 0 && _ruleInputIndex == 0) _routeOnLaunch = false;
        RefreshLaunchOption();
        OnPropertyChanged(property);
        RefreshPendingAppAudioRuleDraftState();
    }

    private RoutineDeviceReference? RuleDevice(bool playback)
    {
        int index = playback ? _ruleOutputIndex : _ruleInputIndex;
        var items = playback ? OutputDevices : InputDevices;
        if (index <= 0 || index >= items.Count) return null;
        var device = items[index];
        return new() { Id = device.Id, Name = device.Name, StableId = device.StableId, Playback = playback };
    }

    private void RestoreRuleDevice(bool playback, RoutineDeviceReference? device)
    {
        int index = ResolveSelectedIndex(playback ? OutputDevices : InputDevices, device?.Id, device?.Name, device?.StableId);
        if (playback) _ruleOutputIndex = index;
        else _ruleInputIndex = index;
        RaiseRawPropertyChanged(playback ? nameof(NewAppAudioRuleOutputIndex) : nameof(NewAppAudioRuleInputIndex));
        RefreshLaunchOption();
    }

    private string _newAppAudioRulePath = string.Empty;
    private string _newAppAudioRuleVolumeText = string.Empty;
    private RoutineMuteAction _newAppAudioRuleMuteAction;
    private RoutineVolumeMode _newAppAudioRuleVolumeMode;
    private string _newAppAudioRuleFade = string.Empty;

    private string _newAppAudioRuleReturnFade = string.Empty;

    public string NewAppAudioRuleReturnFade
    {
        get => _newAppAudioRuleReturnFade;
        set
        {
            if (_newAppAudioRuleReturnFade == value) return;
            _newAppAudioRuleReturnFade = value ?? string.Empty;
            OnPropertyChanged();
            RefreshPendingAppAudioRuleDraftState();
        }
    }

    public bool NewAppAudioRuleDuck
    {
        get => NewAppAudioRuleVolumeMode == RoutineVolumeMode.Duck;
        set => NewAppAudioRuleVolumeMode = value ? RoutineVolumeMode.Duck : RoutineVolumeMode.Exact;
    }

    public RoutineVolumeMode NewAppAudioRuleVolumeMode
    {
        get => _newAppAudioRuleVolumeMode;
        set
        {
            if (_newAppAudioRuleVolumeMode == value) return;
            _newAppAudioRuleVolumeMode = value;
            OnPropertyChanged();
            RefreshPendingAppAudioRuleDraftState();
        }
    }

    public string NewAppAudioRuleFade
    {
        get => _newAppAudioRuleFade;
        set
        {
            if (_newAppAudioRuleFade == value) return;
            _newAppAudioRuleFade = value ?? string.Empty;
            OnPropertyChanged();
            RefreshPendingAppAudioRuleDraftState();
        }
    }

    private ICommand? _addAppAudioRuleCommand;
    private ICommand? _editAppAudioRuleCommand;
    private ICommand? _cancelAppAudioRuleEditCommand;
    private ICommand? _removeAppAudioRuleCommand;
    private RoutineAppAudioRule? _editingAppAudioRule;
    private int _editingAppAudioRuleIndex = -1;

    public ObservableCollection<RoutineAppAudioRuleItem> AppAudioRules { get; } = [];

    public bool HasAppAudioRules => AppAudioRules.Count > 0;
    public bool IsAppAudioRulesExpanded { get; set; }

    // An edited rule is temporarily removed from the collection but still occupies a slot.
    public string AppAudioRuleCount => $"{AppAudioRules.Count + (IsEditingAppAudioRule ? 1 : 0)} / {AudioRoutine.MaxAppAudioRules}";
    public LocalizedText? PendingAppAudioRuleHint => HasPendingAppAudioRuleDraft
        ? new(IsEditingAppAudioRule ? "Routine_AppAudioRulePendingEdit" : "Routine_AppAudioRulePendingDraft")
        : null;

    public bool CanAddMoreAppAudioRules => AppAudioRules.Count < AudioRoutine.MaxAppAudioRules;
    public bool IsEditingAppAudioRule => _editingAppAudioRule != null;
    public LocalizedText AppAudioRuleSubmitLabel => new(IsEditingAppAudioRule ? "Routine_AppAudioRuleUpdate" : "Ui_AddText");
    public LocalizedText AppAudioRuleCancelLabel => new(IsEditingAppAudioRule ? "Ui_Cancel" : "Ui_Clear");
    // The original is held outside the list during editing. Blanking the fields must not delete it.
    public bool HasPendingAppAudioRuleDraft =>
        IsEditingAppAudioRule || _ruleOutputIndex > 0 || _ruleInputIndex > 0 || !string.IsNullOrWhiteSpace(_newAppAudioRulePath)
        || !string.IsNullOrWhiteSpace(_newAppAudioRuleVolumeText)
        || _newAppAudioRuleVolumeMode != RoutineVolumeMode.Exact || !string.IsNullOrWhiteSpace(_newAppAudioRuleFade)
        || (RestorePreviousAudioOnDeactivate && !string.IsNullOrWhiteSpace(_newAppAudioRuleReturnFade))
        || _newAppAudioRuleMuteAction != RoutineMuteAction.Unchanged;

    public string NewAppAudioRulePath
    {
        get => _newAppAudioRulePath;
        set
        {
            string normalized = value ?? string.Empty;
            if (string.Equals(_newAppAudioRulePath, normalized, StringComparison.Ordinal)) return;
            _newAppAudioRulePath = normalized;
            OnPropertyChanged();
            RefreshPendingAppAudioRuleDraftState();
        }
    }

    public string NewAppAudioRuleVolumeText
    {
        get => _newAppAudioRuleVolumeText;
        set
        {
            string normalized = value ?? string.Empty;
            if (string.Equals(_newAppAudioRuleVolumeText, normalized, StringComparison.Ordinal)) return;
            _newAppAudioRuleVolumeText = normalized;
            OnPropertyChanged();
            RefreshPendingAppAudioRuleDraftState();
        }
    }

    public RoutineMuteAction NewAppAudioRuleMuteAction
    {
        get => _newAppAudioRuleMuteAction;
        set
        {
            if (_newAppAudioRuleMuteAction == value) return;
            _newAppAudioRuleMuteAction = value;
            OnPropertyChanged();
            RefreshPendingAppAudioRuleDraftState();
        }
    }

    internal void RefreshPendingAppAudioRuleDraftState()
    {
        RaiseRawPropertyChanged(nameof(ResolvedNewAppAudioRuleName));
        RaiseRawPropertyChanged(nameof(HasResolvedNewAppAudioRule));
        RaiseRawPropertyChanged(nameof(HasPendingAppAudioRuleDraft));
        RaiseRawPropertyChanged(nameof(PendingAppAudioRuleHint));
        RaiseRawPropertyChanged(nameof(CanResetChanges));
        RaiseRawPropertyChanged(nameof(CanAddAppAudioRule));
        RaiseRawPropertyChanged(nameof(NewAppAudioRuleValidationMessage));
        RaiseRawPropertyChanged(nameof(HasNewAppAudioRuleValidationMessage));
        (_addAppAudioRuleCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (_editAppAudioRuleCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (_cancelAppAudioRuleEditCommand as RelayCommand)?.RaiseCanExecuteChanged();
        if (_hasAttemptedValidation) NotifyValidationChanged();
    }

    internal LocalizedText? ValidateAppAudioRulesMessage()
    {
        string primaryAppKey = RouteToApplication && (!string.IsNullOrWhiteSpace(AppVolumePercentText) || AppMuteAction != RoutineMuteAction.Unchanged
            || AppAudioRules.Any(item => item.Rule.HasRoute && string.Equals(item.Rule.NormalizedTargetKey,
                RoutineTriggerPathHelper.NormalizeTriggerTarget(TargetAppPath), StringComparison.OrdinalIgnoreCase)))
            ? RoutineTriggerPathHelper.NormalizeTriggerTarget(TargetAppPath)
            : string.Empty;
        RoutineAppAudioRulesValidationResult result = RoutineValidator.ValidateAppAudioRules(
            [.. AppAudioRules.Select(static item => item.Rule)],
            primaryAppKey);
        if (!result.IsValid)
        {
            return result.FailureKind switch
            {
                RoutineAppAudioRulesFailureKind.LimitExceeded => new("Routine_AppAudioRuleLimitReached", AudioRoutine.MaxAppAudioRules),
                RoutineAppAudioRulesFailureKind.InvalidRule => new("Routine_AppAudioRuleChooseAction"),
                RoutineAppAudioRulesFailureKind.DuplicateTarget => new("Routine_AppAudioRuleDuplicate"),
                _ => null,
            };
        }

        return PendingAppAudioRuleHint;
    }

    public string ResolvedNewAppAudioRuleName => GetResolvedApplicationName(_newAppAudioRulePath);
    public bool HasResolvedNewAppAudioRule => !string.IsNullOrWhiteSpace(ResolvedNewAppAudioRuleName);

    public bool CanAddAppAudioRule => CanAddMoreAppAudioRules && TryBuildPendingAppAudioRule(out _, out _);

    public LocalizedText? NewAppAudioRuleValidationMessage
    {
        get
        {
            if (!HasPendingAppAudioRuleDraft)
            {
                return null;
            }

            return TryBuildPendingAppAudioRule(out _, out LocalizedText? error) ? null : error;
        }
    }

    public bool HasNewAppAudioRuleValidationMessage => NewAppAudioRuleValidationMessage != null;

    public ICommand AddAppAudioRuleCommand => _addAppAudioRuleCommand ??= new RelayCommand(() => _ = AddAppAudioRule(), () => CanAddAppAudioRule);
    public ICommand EditAppAudioRuleCommand => _editAppAudioRuleCommand ??= new RelayCommand(parameter =>
    {
        if (parameter is RoutineAppAudioRuleItem item)
        {
            EditAppAudioRule(item);
        }
    }, _ => !HasPendingAppAudioRuleDraft);
    public ICommand CancelAppAudioRuleEditCommand => _cancelAppAudioRuleEditCommand ??= new RelayCommand(CancelAppAudioRuleEdit, () => HasPendingAppAudioRuleDraft);
    public ICommand RemoveAppAudioRuleCommand => _removeAppAudioRuleCommand ??= new RelayCommand(parameter =>
    {
        if (parameter is RoutineAppAudioRuleItem item)
        {
            RemoveAppAudioRule(item);
        }
    });

    internal bool AddAppAudioRule()
    {
        if (!TryBuildPendingAppAudioRule(out RoutineAppAudioRule? rule, out _))
        {
            return false;
        }

        FinishAppAudioRuleDraft(rule);
        return true;
    }

    internal void EditAppAudioRule(RoutineAppAudioRuleItem item)
    {
        if (HasPendingAppAudioRuleDraft)
        {
            return;
        }

        int index = AppAudioRules.IndexOf(item);
        if (index < 0)
        {
            return;
        }

        IsAppAudioRulesExpanded = true;
        RaiseRawPropertyChanged(nameof(IsAppAudioRulesExpanded));
        AppAudioRules.RemoveAt(index);
        _editingAppAudioRule = item.Rule.Clone();
        _editingAppAudioRuleIndex = index;
        RestoreRuleDevice(true, item.Rule.Output);
        RestoreRuleDevice(false, item.Rule.Input);
        _routeOnLaunch = item.Rule.RouteOnLaunch;
        RefreshLaunchOption();
        _newAppAudioRulePath = item.Rule.AppPath;
        _newAppAudioRuleVolumeText = item.Rule.VolumePercent is decimal level
            ? level.ToString("0.#", CultureInfo.CurrentCulture)
            : string.Empty;
        _newAppAudioRuleVolumeMode = item.Rule.Duck ? RoutineVolumeMode.Duck
            : item.Rule.LowerOnly ? RoutineVolumeMode.LowerOnly : RoutineVolumeMode.Exact;
        _newAppAudioRuleFade = item.Rule.FadeMilliseconds == 0 ? string.Empty : item.Rule.FadeMilliseconds.ToString(CultureInfo.CurrentCulture);
        _newAppAudioRuleReturnFade = item.Rule.ReturnFadeMilliseconds?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
        _newAppAudioRuleMuteAction = item.Rule.MuteAction;
        OnPropertyChanged(nameof(NewAppAudioRulePath));
        OnPropertyChanged(nameof(NewAppAudioRuleVolumeText));
        OnPropertyChanged(nameof(NewAppAudioRuleMuteAction));
        OnPropertyChanged(nameof(NewAppAudioRuleVolumeMode));
        OnPropertyChanged(nameof(NewAppAudioRuleFade));
        OnPropertyChanged(nameof(NewAppAudioRuleReturnFade));
        OnPropertyChanged(nameof(ResolvedNewAppAudioRuleName));
        OnPropertyChanged(nameof(HasResolvedNewAppAudioRule));
        NotifyAppAudioRulesChanged();
    }

    internal void CancelAppAudioRuleEdit()
    {
        if (HasPendingAppAudioRuleDraft) FinishAppAudioRuleDraft(_editingAppAudioRule);
    }

    private void FinishAppAudioRuleDraft(RoutineAppAudioRule? rule)
    {
        if (rule != null)
        {
            int insertAt = _editingAppAudioRuleIndex >= 0 && _editingAppAudioRuleIndex <= AppAudioRules.Count
                ? _editingAppAudioRuleIndex : AppAudioRules.Count;
            AppAudioRules.Insert(insertAt, CreateAppAudioRuleItem(rule));
        }
        _editingAppAudioRule = null;
        _editingAppAudioRuleIndex = -1;
        _routeOnLaunch = false;
        RestoreRuleDevice(true, null);
        RestoreRuleDevice(false, null);
        _newAppAudioRulePath = string.Empty;
        _newAppAudioRuleVolumeText = string.Empty;
        _newAppAudioRuleVolumeMode = RoutineVolumeMode.Exact;
        _newAppAudioRuleFade = string.Empty;
        _newAppAudioRuleReturnFade = string.Empty;
        _newAppAudioRuleMuteAction = RoutineMuteAction.Unchanged;
        OnPropertyChanged(nameof(NewAppAudioRulePath));
        OnPropertyChanged(nameof(NewAppAudioRuleVolumeText));
        OnPropertyChanged(nameof(NewAppAudioRuleMuteAction));
        OnPropertyChanged(nameof(NewAppAudioRuleVolumeMode));
        OnPropertyChanged(nameof(NewAppAudioRuleFade));
        OnPropertyChanged(nameof(NewAppAudioRuleReturnFade));
        OnPropertyChanged(nameof(ResolvedNewAppAudioRuleName));
        OnPropertyChanged(nameof(HasResolvedNewAppAudioRule));
        NotifyAppAudioRulesChanged();
    }

    internal void RemoveAppAudioRule(RoutineAppAudioRuleItem item)
    {
        int index = AppAudioRules.IndexOf(item);
        if (index < 0) return;
        if (index < _editingAppAudioRuleIndex) _editingAppAudioRuleIndex--;
        AppAudioRules.RemoveAt(index);
        NotifyAppAudioRulesChanged();
    }

    private bool TryBuildPendingAppAudioRule(out RoutineAppAudioRule? rule, out LocalizedText? error)
    {
        rule = null;
        error = null;
        if (!CanAddMoreAppAudioRules)
        {
            error = new("Routine_AppAudioRuleLimitReached", AudioRoutine.MaxAppAudioRules);
            return false;
        }

        string normalizedPath = RoutineTriggerPathHelper.NormalizeTriggerTarget(_newAppAudioRulePath);
        if (!RoutineTriggerPathHelper.LooksLikeSupportedStartupTarget(normalizedPath))
        {
            error = new("Routine_AppAudioRuleChooseApp");
            return false;
        }

        if (!TryParseOptionalVolumePercent(_newAppAudioRuleVolumeText, out decimal? volumePercent))
        {
            error = new("Validation_RoutineVolumeLevels");
            return false;
        }

        int fade = 0;
        int returnFade = 0;
        bool hasReturnFade = RestorePreviousAudioOnDeactivate && !string.IsNullOrWhiteSpace(_newAppAudioRuleReturnFade);
        if ((!string.IsNullOrWhiteSpace(_newAppAudioRuleFade) &&
            (!RoutineDuration.TryMilliseconds(_newAppAudioRuleFade, out fade) || fade is < 0 or > 2000))
            || (hasReturnFade && (!RoutineDuration.TryMilliseconds(_newAppAudioRuleReturnFade, out returnFade) || returnFade is < 0 or > 2000))
            || (!volumePercent.HasValue && (_newAppAudioRuleVolumeMode != RoutineVolumeMode.Exact || fade > 0 || hasReturnFade)))
        {
            error = new("Routine_InvalidTransition");
            return false;
        }

        if (!volumePercent.HasValue && _newAppAudioRuleMuteAction == RoutineMuteAction.Unchanged && _ruleOutputIndex == 0 && _ruleInputIndex == 0)
        {
            error = new("Routine_AppAudioRuleChooseAction");
            return false;
        }

        if (AppAudioRules.Any(existing => string.Equals(existing.Rule.NormalizedTargetKey, normalizedPath, StringComparison.OrdinalIgnoreCase))
            || (RouteToApplication && (_ruleOutputIndex > 0 || _ruleInputIndex > 0 || !string.IsNullOrWhiteSpace(AppVolumePercentText) || AppMuteAction != RoutineMuteAction.Unchanged)
                && string.Equals(RoutineTriggerPathHelper.NormalizeTriggerTarget(TargetAppPath), normalizedPath, StringComparison.OrdinalIgnoreCase)))
        {
            error = new("Routine_AppAudioRuleDuplicate");
            return false;
        }

        rule = new RoutineAppAudioRule
        {
            AppPath = normalizedPath,
            Output = RuleDevice(true),
            Input = RuleDevice(false),
            RouteOnLaunch = NewAppAudioRuleRouteOnLaunch,
            VolumePercent = volumePercent,
            MuteAction = _newAppAudioRuleMuteAction,
            Duck = NewAppAudioRuleDuck,
            LowerOnly = NewAppAudioRuleVolumeMode == RoutineVolumeMode.LowerOnly,
            FadeMilliseconds = fade,
            ReturnFadeMilliseconds = hasReturnFade ? returnFade : null,
        };
        return true;
    }

    private void LoadAppAudioRules(List<RoutineAppAudioRule>? rules)
    {
        AppAudioRules.Clear();
        if (rules != null)
        {
            foreach (RoutineAppAudioRule rule in rules
                .Where(static candidate => candidate is { HasAction: true } && !string.IsNullOrWhiteSpace(candidate.AppPath))
                .Take(AudioRoutine.MaxAppAudioRules))
            {
                AppAudioRules.Add(CreateAppAudioRuleItem(rule.Clone()));
            }
        }

        FinishAppAudioRuleDraft(null);
        IsAppAudioRulesExpanded = HasAppAudioRules;
        RaiseRawPropertyChanged(nameof(IsAppAudioRulesExpanded));
    }

    private List<RoutineAppAudioRule>? BuildAppAudioRules() =>
        AppAudioRules.Count == 0
            ? null
            : [.. AppAudioRules.Select(item =>
            {
                var rule = item.Rule.Clone();
                if (!RestorePreviousAudioOnDeactivate) rule.ReturnFadeMilliseconds = null;
                if (!IsStatefulTriggerSelected) rule.RouteOnLaunch = false;
                return rule;
            })];

    private RoutineAppAudioRuleItem CreateAppAudioRuleItem(RoutineAppAudioRule rule) =>
        new(rule, ResolveApplicationDisplayName, () => RestorePreviousAudioOnDeactivate, () => IsStatefulTriggerSelected);

    private void RefreshAppAudioRuleDisplayNames()
    {
        foreach (RoutineAppAudioRuleItem item in AppAudioRules)
        {
            item.RefreshDisplay();
        }

        OnPropertyChanged(nameof(ResolvedNewAppAudioRuleName));
        OnPropertyChanged(nameof(HasResolvedNewAppAudioRule));
    }

    private void NotifyAppAudioRulesChanged()
    {
        // HasAppAudioRules already refreshes the workspace, preview and conflict scan.
        OnPropertyChanged(nameof(HasAppAudioRules));
        RaiseRawPropertyChanged(nameof(IsEditingAppAudioRule));
        RaiseRawPropertyChanged(nameof(AppAudioRuleSubmitLabel));
        RaiseRawPropertyChanged(nameof(AppAudioRuleCancelLabel));
        OnPropertyChanged(nameof(HasPendingAppAudioRuleDraft));
        OnPropertyChanged(nameof(CanAddMoreAppAudioRules));
        OnPropertyChanged(nameof(CanAddAppAudioRule));
        OnPropertyChanged(nameof(NewAppAudioRuleValidationMessage));
        OnPropertyChanged(nameof(HasNewAppAudioRuleValidationMessage));
        RaiseRawPropertyChanged(nameof(AppAudioRuleCount));
        RaiseRawPropertyChanged(nameof(PendingAppAudioRuleHint));
        (_addAppAudioRuleCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (_editAppAudioRuleCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (_cancelAppAudioRuleEditCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }
}

internal sealed class RoutineAppAudioRuleItem(RoutineAppAudioRule rule, Func<string, string> resolveName, Func<bool> showReturn, Func<bool> stateful) : System.ComponentModel.INotifyPropertyChanged
{
    public RoutineAppAudioRule Rule { get; } = rule;

    public string DisplayName
    {
        get
        {
            string resolved = resolveName(Rule.AppPath);
            return string.IsNullOrWhiteSpace(resolved) ? Rule.AppPath : resolved;
        }
    }

    public Func<LocalizationService, string> ActionSummaryPresentation => FormatActions;
    public string ActionSummary => FormatActions(LocalizationService.English);

    private string FormatActions(LocalizationService localization)
    {
        List<string> parts = [];
        if (Rule.VolumePercent is decimal level)
        {
            parts.Add(Rule.FormatLevel(level, CultureInfo.CurrentCulture, showReturn()));
        }

        if (Rule.MuteAction != RoutineMuteAction.Unchanged)
        {
            parts.Add(localization.FormatValue(Rule.MuteAction));
        }

        if (Rule.Output != null) parts.Add(Rule.Output.FormatDisplayName(localization));
        if (Rule.Input != null) parts.Add(Rule.Input.FormatDisplayName(localization));
        if (Rule.RouteOnLaunch && stateful()) parts.Add(localization["Routine_RouteOnLaunchShort"]);
        return string.Join(" · ", parts);
    }

    public void RefreshDisplay()
    {
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(DisplayName)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ActionSummary)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ActionSummaryPresentation)));
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
}
