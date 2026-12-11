using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Services.Routines;

namespace AudioPilot.ViewModels;

internal sealed partial class RoutineEditorViewModel
{
    private string _newAppAudioRulePath = string.Empty;
    private string _newAppAudioRuleVolumeText = string.Empty;
    private RoutineMuteAction _newAppAudioRuleMuteAction;
    private ICommand? _addAppAudioRuleCommand;
    private ICommand? _editAppAudioRuleCommand;
    private ICommand? _cancelAppAudioRuleEditCommand;
    private ICommand? _removeAppAudioRuleCommand;
    private RoutineAppAudioRule? _editingAppAudioRule;
    private int _editingAppAudioRuleIndex = -1;

    public ObservableCollection<RoutineAppAudioRuleItem> AppAudioRules { get; } = [];

    public bool HasAppAudioRules => AppAudioRules.Count > 0;
    public bool CanAddMoreAppAudioRules => AppAudioRules.Count < AudioRoutine.MaxAppAudioRules;
    public bool IsEditingAppAudioRule => _editingAppAudioRule != null;
    public bool HasPendingAppAudioRuleDraft =>
        !string.IsNullOrWhiteSpace(_newAppAudioRulePath)
        || !string.IsNullOrWhiteSpace(_newAppAudioRuleVolumeText)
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
        RaiseRawPropertyChanged(nameof(CanResetChanges));
        RaiseRawPropertyChanged(nameof(CanAddAppAudioRule));
        RaiseRawPropertyChanged(nameof(NewAppAudioRuleValidationMessage));
        RaiseRawPropertyChanged(nameof(HasNewAppAudioRuleValidationMessage));
        (_addAppAudioRuleCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (_editAppAudioRuleCommand as RelayCommand)?.RaiseCanExecuteChanged();
        if (_hasAttemptedValidation)
        {
            NotifyWorkspaceStateChanged();
        }
    }

    internal LocalizedText? ValidateAppAudioRulesMessage()
    {
        string primaryAppKey = RouteToApplication && (!string.IsNullOrWhiteSpace(AppVolumePercentText) || AppMuteAction != RoutineMuteAction.Unchanged)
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

        if (HasPendingAppAudioRuleDraft)
        {
            return new("Routine_AppAudioRulePendingDraft");
        }

        return null;
    }

    public string ResolvedNewAppAudioRuleName => GetResolvedApplicationName(_newAppAudioRulePath);
    public bool HasResolvedNewAppAudioRule => !string.IsNullOrWhiteSpace(ResolvedNewAppAudioRuleName);

    public bool CanAddAppAudioRule => CanAddMoreAppAudioRules && TryBuildPendingAppAudioRule(out _, out _);

    public LocalizedText? NewAppAudioRuleValidationMessage
    {
        get
        {
            if (string.IsNullOrWhiteSpace(_newAppAudioRulePath)
                && string.IsNullOrWhiteSpace(_newAppAudioRuleVolumeText)
                && _newAppAudioRuleMuteAction == RoutineMuteAction.Unchanged)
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
    public ICommand CancelAppAudioRuleEditCommand => _cancelAppAudioRuleEditCommand ??= new RelayCommand(CancelAppAudioRuleEdit, () => IsEditingAppAudioRule);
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

        int insertAt = _editingAppAudioRuleIndex >= 0 && _editingAppAudioRuleIndex <= AppAudioRules.Count
            ? _editingAppAudioRuleIndex
            : AppAudioRules.Count;
        AppAudioRules.Insert(insertAt, CreateAppAudioRuleItem(rule!));
        _editingAppAudioRule = null;
        _editingAppAudioRuleIndex = -1;
        _newAppAudioRulePath = string.Empty;
        _newAppAudioRuleVolumeText = string.Empty;
        _newAppAudioRuleMuteAction = RoutineMuteAction.Unchanged;
        OnPropertyChanged(nameof(NewAppAudioRulePath));
        OnPropertyChanged(nameof(NewAppAudioRuleVolumeText));
        OnPropertyChanged(nameof(NewAppAudioRuleMuteAction));
        OnPropertyChanged(nameof(ResolvedNewAppAudioRuleName));
        OnPropertyChanged(nameof(HasResolvedNewAppAudioRule));
        NotifyAppAudioRulesChanged();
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

        AppAudioRules.RemoveAt(index);
        _editingAppAudioRule = item.Rule.Clone();
        _editingAppAudioRuleIndex = index;
        _newAppAudioRulePath = item.Rule.AppPath;
        _newAppAudioRuleVolumeText = item.Rule.VolumePercent is decimal level
            ? level.ToString("0.#", CultureInfo.CurrentCulture)
            : string.Empty;
        _newAppAudioRuleMuteAction = item.Rule.MuteAction;
        OnPropertyChanged(nameof(NewAppAudioRulePath));
        OnPropertyChanged(nameof(NewAppAudioRuleVolumeText));
        OnPropertyChanged(nameof(NewAppAudioRuleMuteAction));
        OnPropertyChanged(nameof(ResolvedNewAppAudioRuleName));
        OnPropertyChanged(nameof(HasResolvedNewAppAudioRule));
        NotifyAppAudioRulesChanged();
    }

    internal void CancelAppAudioRuleEdit()
    {
        if (_editingAppAudioRule == null)
        {
            return;
        }

        int insertAt = _editingAppAudioRuleIndex >= 0 && _editingAppAudioRuleIndex <= AppAudioRules.Count
            ? _editingAppAudioRuleIndex
            : AppAudioRules.Count;
        AppAudioRules.Insert(insertAt, CreateAppAudioRuleItem(_editingAppAudioRule));
        _editingAppAudioRule = null;
        _editingAppAudioRuleIndex = -1;
        _newAppAudioRulePath = string.Empty;
        _newAppAudioRuleVolumeText = string.Empty;
        _newAppAudioRuleMuteAction = RoutineMuteAction.Unchanged;
        OnPropertyChanged(nameof(NewAppAudioRulePath));
        OnPropertyChanged(nameof(NewAppAudioRuleVolumeText));
        OnPropertyChanged(nameof(NewAppAudioRuleMuteAction));
        OnPropertyChanged(nameof(ResolvedNewAppAudioRuleName));
        OnPropertyChanged(nameof(HasResolvedNewAppAudioRule));
        NotifyAppAudioRulesChanged();
    }

    internal void RemoveAppAudioRule(RoutineAppAudioRuleItem item)
    {
        if (AppAudioRules.Remove(item))
        {
            NotifyAppAudioRulesChanged();
        }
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

        if (!volumePercent.HasValue && _newAppAudioRuleMuteAction == RoutineMuteAction.Unchanged)
        {
            error = new("Routine_AppAudioRuleChooseAction");
            return false;
        }

        if (AppAudioRules.Any(existing => string.Equals(existing.Rule.NormalizedTargetKey, normalizedPath, StringComparison.OrdinalIgnoreCase))
            || (RouteToApplication && (!string.IsNullOrWhiteSpace(AppVolumePercentText) || AppMuteAction != RoutineMuteAction.Unchanged)
                && string.Equals(RoutineTriggerPathHelper.NormalizeTriggerTarget(TargetAppPath), normalizedPath, StringComparison.OrdinalIgnoreCase)))
        {
            error = new("Routine_AppAudioRuleDuplicate");
            return false;
        }

        rule = new RoutineAppAudioRule
        {
            AppPath = normalizedPath,
            VolumePercent = volumePercent,
            MuteAction = _newAppAudioRuleMuteAction,
        };
        return true;
    }

    private void LoadAppAudioRules(List<RoutineAppAudioRule>? rules)
    {
        AppAudioRules.Clear();
        _editingAppAudioRule = null;
        _editingAppAudioRuleIndex = -1;
        if (rules != null)
        {
            foreach (RoutineAppAudioRule rule in rules
                .Where(static candidate => candidate is { HasAction: true } && !string.IsNullOrWhiteSpace(candidate.AppPath))
                .Take(AudioRoutine.MaxAppAudioRules))
            {
                AppAudioRules.Add(CreateAppAudioRuleItem(rule.Clone()));
            }
        }

        _newAppAudioRulePath = string.Empty;
        _newAppAudioRuleVolumeText = string.Empty;
        _newAppAudioRuleMuteAction = RoutineMuteAction.Unchanged;
        OnPropertyChanged(nameof(NewAppAudioRulePath));
        OnPropertyChanged(nameof(NewAppAudioRuleVolumeText));
        OnPropertyChanged(nameof(NewAppAudioRuleMuteAction));
        OnPropertyChanged(nameof(ResolvedNewAppAudioRuleName));
        OnPropertyChanged(nameof(HasResolvedNewAppAudioRule));
        NotifyAppAudioRulesChanged();
    }

    private List<RoutineAppAudioRule>? BuildAppAudioRules() =>
        AppAudioRules.Count == 0
            ? null
            : [.. AppAudioRules.Select(static item => item.Rule.Clone())];

    private RoutineAppAudioRuleItem CreateAppAudioRuleItem(RoutineAppAudioRule rule) =>
        new(rule, ResolveApplicationDisplayName);

    private void RefreshAppAudioRuleDisplayNames()
    {
        foreach (RoutineAppAudioRuleItem item in AppAudioRules)
        {
            item.RefreshDisplay();
        }

        OnPropertyChanged(nameof(ResolvedNewAppAudioRuleName));
        OnPropertyChanged(nameof(HasResolvedNewAppAudioRule));
        OnPropertyChanged(nameof(VolumeTargetsSummary));
    }

    private void NotifyAppAudioRulesChanged()
    {
        OnPropertyChanged(nameof(HasAppAudioRules));
        OnPropertyChanged(nameof(IsEditingAppAudioRule));
        OnPropertyChanged(nameof(HasPendingAppAudioRuleDraft));
        OnPropertyChanged(nameof(CanAddMoreAppAudioRules));
        OnPropertyChanged(nameof(CanAddAppAudioRule));
        OnPropertyChanged(nameof(NewAppAudioRuleValidationMessage));
        OnPropertyChanged(nameof(HasNewAppAudioRuleValidationMessage));
        OnPropertyChanged(nameof(HasConfiguredVolumeTargets));
        OnPropertyChanged(nameof(VolumeTargetsSummary));
        OnPropertyChanged(nameof(EditorSummary));
        NotifyWorkspaceStateChanged();
        (_addAppAudioRuleCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (_editAppAudioRuleCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (_cancelAppAudioRuleEditCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }
}

internal sealed class RoutineAppAudioRuleItem(RoutineAppAudioRule rule, Func<string, string> resolveName) : System.ComponentModel.INotifyPropertyChanged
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
            parts.Add($"{level.ToString("0.#", CultureInfo.CurrentCulture)}%");
        }

        if (Rule.MuteAction != RoutineMuteAction.Unchanged)
        {
            parts.Add(localization.FormatValue(Rule.MuteAction));
        }

        return string.Join(" · ", parts);
    }

    public void RefreshDisplay()
    {
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(DisplayName)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ActionSummary)));
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
}
