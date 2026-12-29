using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using AudioPilot.Localization;
using AudioPilot.Models;

namespace AudioPilot.ViewModels;

internal enum MidiVolumeConflictKind
{
    None = 0,
    DuplicateVolumeControl = 1,
    ShortcutConflict = 2,
    DuplicateFeedback = 3,
}

internal enum MidiLearnStatusHint
{
    Default = 0,
    NoPortsDetected = 1,
    AllPortsFiltered = 2,
    PortsBusy = 3,
    NonContinuousInput = 4,
    Unavailable = 5,
}

/// <summary>Editable Settings draft row for a continuous MIDI fader or rotary knob volume control.</summary>
public sealed class MidiVolumeMappingDraftViewModel : INotifyPropertyChanged
{
    private readonly Action _onChanged;
    private readonly Action? _onCancelLearn;
    private readonly LocalizationService _localization;

    private readonly string _id;
    private readonly string _name;
    private int _position;
    private bool _enabled;
    private string _control;
    private bool _isLearning;
    private MidiLearnStatusHint _learnStatusHint;
    private MidiVolumeConflictKind _conflictKind;
    private MidiVolumeTargetKind _targetKind;
    private string _targetAppName;
    private MidiVolumeControlMode _mode;
    private string _minPercentText;
    private string _maxPercentText;
    private string _relativeStepPercentText;
    private bool _softTakeover;
    private string _feedbackPort;
    private string _muteNote;
    private string? _validationError;

    internal MidiVolumeMappingDraftViewModel(
        MidiVolumeMapping source,
        LocalizationService localization,
        Action onChanged,
        Action<MidiVolumeMappingDraftViewModel> onToggleLearn,
        Action<MidiVolumeMappingDraftViewModel> onRemove,
        Action? onCancelLearn = null)
    {
        _localization = localization;
        _onChanged = onChanged;
        _onCancelLearn = onCancelLearn;
        _id = string.IsNullOrWhiteSpace(source.Id) ? Guid.NewGuid().ToString("N") : source.Id.Trim();
        _name = source.Name?.Trim() ?? string.Empty;
        _enabled = source.Enabled;
        _control = source.Control?.Trim() ?? string.Empty;
        _targetKind = source.TargetKind;
        _targetAppName = source.TargetAppName?.Trim() ?? string.Empty;
        _mode = source.Mode;
        _minPercentText = FormatNumber(source.MinPercent, 0f);
        _softTakeover = source.SoftTakeover;
        _feedbackPort = source.FeedbackPort ?? string.Empty;
        _muteNote = source.MuteNote?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        _maxPercentText = FormatNumber(source.MaxPercent, 100f);
        _relativeStepPercentText = FormatNumber(source.RelativeStepPercent, 2f);

        ToggleLearnCommand = new RelayCommand(() => onToggleLearn(this));
        RemoveCommand = new RelayCommand(() => onRemove(this));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ICommand ToggleLearnCommand { get; }
    public ICommand RemoveCommand { get; }

    public string Id => _id;

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value) return;
            _enabled = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(MappingStatus));
            _onChanged();
        }
    }

    public string Control
    {
        get => _control;
        set
        {
            string next = value ?? string.Empty;
            if (string.Equals(_control, next, StringComparison.Ordinal)) return;
            if (_isLearning)
            {
                _onCancelLearn?.Invoke();
            }

            _control = next;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ControlDisplay));
            RaiseFeedbackAvailabilityChanged();
            RaiseValidationChanged();
            _onChanged();
        }
    }

    public void NormalizeControl()
    {
        string trimmed = _control.Trim();
        string normalized = MidiContinuousControlSyntax.TryNormalize(trimmed, out string canonical)
            ? canonical
            : trimmed;
        if (string.Equals(_control, normalized, StringComparison.Ordinal))
        {
            return;
        }

        _control = normalized;
        OnPropertyChanged(nameof(Control));
        OnPropertyChanged(nameof(ControlDisplay));
        RaiseFeedbackAvailabilityChanged();
        RaiseValidationChanged();
    }

    public string ControlDisplay
    {
        get
        {
            if (_isLearning)
            {
                return _learnStatusHint switch
                {
                    MidiLearnStatusHint.Unavailable => _localization["Ui_MidiDiscoveryUnavailable"],
                    MidiLearnStatusHint.NoPortsDetected => _localization["Ui_MidiListeningNoPorts"],
                    MidiLearnStatusHint.AllPortsFiltered => _localization["Ui_MidiListeningPortsFiltered"],
                    MidiLearnStatusHint.PortsBusy => _localization["Ui_MidiListeningPortsBusy"],
                    MidiLearnStatusHint.NonContinuousInput => _localization["Ui_MidiListeningNeedContinuous"],
                    _ => _localization["Ui_MidiListening"],
                };
            }

            if (MidiContinuousControlSyntax.TryParse(_control, out MidiContinuousControl parsed))
            {
                return MidiContinuousControlSyntax.FormatDisplay(parsed);
            }

            return string.IsNullOrWhiteSpace(_control)
                ? _localization["Ui_MidiUnassigned"]
                : _control;
        }
    }

    internal int Position
    {
        get => _position;
        set
        {
            if (_position == value) return;
            _position = value;
            OnPropertyChanged(nameof(MappingSummary));
        }
    }

    public string MappingSummary
    {
        get
        {
            string target = IsApplicationTarget && !string.IsNullOrWhiteSpace(TargetAppName)
                ? (RoutineTriggerPathHelper.LooksLikeSupportedStartupTarget(TargetAppName)
                    ? RoutineTriggerPathHelper.GetTriggerDisplayName(TargetAppName, _localization) : TargetAppName.Trim())
                : SelectedGroup?.Name ?? _localization.FormatValue(TargetKind);
            string label = _name.Length == 0 ? ControlDisplay : $"{_name} · {ControlDisplay}";
            return $"{Position}. {label} · {target}";
        }
    }

    public string MappingStatus => HasValidationError ? _localization["Ui_MidiNeedsReview"]
        : Enabled ? string.Empty : _localization["Ui_Disabled"];

    public bool IsLearning
    {
        get => _isLearning;
        internal set
        {
            if (_isLearning == value) return;
            _isLearning = value;
            if (!value)
            {
                _learnStatusHint = MidiLearnStatusHint.Default;
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(ControlDisplay));
            OnPropertyChanged(nameof(LearnButtonText));
            RaiseValidationChanged(force: true);
        }
    }

    internal bool HasLearnHint => _learnStatusHint != MidiLearnStatusHint.Default;

    internal void SetLearnStatusHint(MidiLearnStatusHint hint)
    {
        if (_learnStatusHint == hint) return;
        _learnStatusHint = hint;
        if (_isLearning)
        {
            OnPropertyChanged(nameof(ControlDisplay));
        }
    }

    internal void SetConflict(MidiVolumeConflictKind conflictKind)
    {
        if (_conflictKind == conflictKind) return;
        _conflictKind = conflictKind;
        RaiseValidationChanged();
    }

    public string LearnButtonText => _isLearning
        ? _localization["Ui_MidiStopLearn"]
        : _localization["Ui_MidiLearn"];

    public MidiVolumeTargetKind TargetKind
    {
        get => _targetKind;
        set
        {
            if (_targetKind == value) return;
            bool wasGroup = IsGroupTarget;
            _targetKind = value;
            if (wasGroup || IsGroupTarget)
            {
                _targetAppName = string.Empty;
                RefreshGroupChoices();
            }
            if (IsGroupTarget && IsAbsoluteMode) Mode = MidiVolumeControlMode.RelativeTwosComplement;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsApplicationTarget));
            OnPropertyChanged(nameof(IsGroupTarget));
            OnPropertyChanged(nameof(TargetAppName));
            OnPropertyChanged(nameof(SelectedGroup));
            RaiseFeedbackAvailabilityChanged();
            RaiseValidationChanged();
            _onChanged();
        }
    }

    public bool IsApplicationTarget => _targetKind == MidiVolumeTargetKind.Application;

    public bool IsGroupTarget => _targetKind == MidiVolumeTargetKind.ApplicationGroup;

    public sealed record GroupChoice(string Id, string Name)
    {
        public override string ToString() => Name;
    }

    private IEnumerable<SpecificAppShortcutDraft>? _groupRows;
    public GroupChoice[] Groups { get; private set; } = [];

    public GroupChoice? SelectedGroup
    {
        get => IsGroupTarget ? Array.Find(Groups, choice => choice.Id == _targetAppName) : null;
        set
        {
            // Rebinding a deleted group can clear the selection. Keep its ID inert until explicitly replaced.
            if (IsGroupTarget && value != null) TargetAppName = value.Id;
        }
    }

    internal void SetGroups(IEnumerable<SpecificAppShortcutDraft> rows)
    {
        _groupRows = rows;
        if (IsGroupTarget) RefreshGroupChoices();
    }

    private void RefreshGroupChoices()
    {
        if (!IsGroupTarget || _groupRows == null)
        {
            Groups = [];
            OnPropertyChanged(nameof(Groups));
            return;
        }
        var choices = _groupRows.Where(static row => row.IsGroup && SpecificAppHotkeys.ValidGroupId(row.GroupId))
            .Select(static row => new GroupChoice(row.GroupId!, row.Target)).ToList();
        if (IsGroupTarget && SpecificAppHotkeys.ValidGroupId(_targetAppName) && choices.All(choice => choice.Id != _targetAppName))
            choices.Add(new(_targetAppName, _localization["Tray_Unavailable"]));
        Groups = [.. choices];
        OnPropertyChanged(nameof(Groups));
        OnPropertyChanged(nameof(SelectedGroup));
        OnPropertyChanged(nameof(MappingSummary));
    }

    public string TargetAppName
    {
        get => _targetAppName;
        set
        {
            string next = value ?? string.Empty;
            if (string.Equals(_targetAppName, next, StringComparison.Ordinal)) return;
            _targetAppName = next;
            OnPropertyChanged();
            if (IsGroupTarget) OnPropertyChanged(nameof(SelectedGroup));
            RaiseValidationChanged();
            _onChanged();
        }
    }

    public MidiVolumeControlMode Mode
    {
        get => _mode;
        set
        {
            if (_mode == value) return;
            _mode = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsAbsoluteMode));
            OnPropertyChanged(nameof(IsRelativeMode));
            RaiseFeedbackAvailabilityChanged();
            RaiseValidationChanged();
            _onChanged();
        }
    }

    public bool IsAbsoluteMode => _mode == MidiVolumeControlMode.Absolute;
    public bool IsRelativeMode => _mode != MidiVolumeControlMode.Absolute;

    public string MinPercentText
    {
        get => _minPercentText;
        set
        {
            string next = value ?? string.Empty;
            if (string.Equals(_minPercentText, next, StringComparison.Ordinal)) return;
            _minPercentText = next;
            OnPropertyChanged();
            RaiseValidationChanged();
            _onChanged();
        }
    }

    public string MaxPercentText
    {
        get => _maxPercentText;
        set
        {
            string next = value ?? string.Empty;
            if (string.Equals(_maxPercentText, next, StringComparison.Ordinal)) return;
            _maxPercentText = next;
            OnPropertyChanged();
            RaiseValidationChanged();
            _onChanged();
        }
    }

    public string RelativeStepPercentText
    {
        get => _relativeStepPercentText;
        set
        {
            string next = value ?? string.Empty;
            if (string.Equals(_relativeStepPercentText, next, StringComparison.Ordinal)) return;
            _relativeStepPercentText = next;
            OnPropertyChanged();
            RaiseValidationChanged();
            _onChanged();
        }
    }

    // An incompatible mode or control must never trap an existing value in a disabled field.
    private bool SupportsPickup => IsAbsoluteMode
        && _targetKind is MidiVolumeTargetKind.MainOutput or MidiVolumeTargetKind.MainInput;

    public bool ShowFeedback => SupportsPickup || _softTakeover || _feedbackPort.Length != 0 || _muteNote.Length != 0;

    public bool CanEditSoftTakeover => _softTakeover || SupportsPickup;

    public bool CanEditFeedbackPort => _feedbackPort.Length != 0
        || (SupportsPickup && MidiContinuousControlSyntax.TryParse(_control, out var control)
            && !control.IsAnyChannel
            && (control.Kind != MidiContinuousKind.ControlChange || control.Number < 120));

    public bool CanEditMuteNote => _muteNote.Length != 0
        || (!string.IsNullOrWhiteSpace(_feedbackPort) && ToModel().ValidFeedback());

    public bool SoftTakeover
    {
        get => _softTakeover;
        set
        {
            if (_softTakeover == value) return;
            _softTakeover = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowFeedback));
            OnPropertyChanged(nameof(CanEditSoftTakeover));
            RaiseValidationChanged();
            _onChanged();
        }
    }

    public string FeedbackPort
    {
        get => _feedbackPort;
        set
        {
            string next = value ?? string.Empty;
            if (string.Equals(_feedbackPort, next, StringComparison.Ordinal)) return;
            _feedbackPort = next;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowFeedback));
            OnPropertyChanged(nameof(CanEditFeedbackPort));
            OnPropertyChanged(nameof(CanEditMuteNote));
            RaiseValidationChanged();
            _onChanged();
        }
    }

    public string MuteNoteText
    {
        get => _muteNote;
        set
        {
            string next = value ?? string.Empty;
            if (string.Equals(_muteNote, next, StringComparison.Ordinal)) return;
            _muteNote = next;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowFeedback));
            OnPropertyChanged(nameof(CanEditMuteNote));
            RaiseValidationChanged();
            _onChanged();
        }
    }

    // Export-all and the visible mapping rows share the same validation result until this draft changes.
    public string ValidationError => _validationError ??= BuildValidationError();

    public bool HasValidationError => ValidationError.Length > 0;

    public bool CanExport => !IsLearning && !HasValidationError;

    public void RefreshLocalizedText()
    {
        if (IsGroupTarget) RefreshGroupChoices();
        OnPropertyChanged(nameof(ControlDisplay));
        OnPropertyChanged(nameof(LearnButtonText));
        RaiseValidationChanged(force: true);
    }

    internal int? ParsedMuteNote => string.IsNullOrWhiteSpace(_muteNote) ? null
        : int.TryParse(NumericDraft.Normalize(_muteNote), NumberStyles.None, CultureInfo.InvariantCulture, out int note) ? note : -1;

    public MidiVolumeMapping ToModel()
    {
        string trimmedControl = _control.Trim();
        string canonicalControl = MidiContinuousControlSyntax.TryNormalize(trimmedControl, out string canonical)
            ? canonical
            : trimmedControl;
        bool isAbsolute = _mode == MidiVolumeControlMode.Absolute;
        float minPercent = isAbsolute
            ? (TryParseNumber(_minPercentText, out float minParsed) ? minParsed : float.NaN)
            : (TryParseNumber(_minPercentText, out float hiddenMin) ? Math.Clamp(hiddenMin, 0f, 100f) : 0f);
        float maxPercent = isAbsolute
            ? (TryParseNumber(_maxPercentText, out float maxParsed) ? maxParsed : float.NaN)
            : (TryParseNumber(_maxPercentText, out float hiddenMax) ? Math.Clamp(hiddenMax, 0f, 100f) : 100f);
        float relativeStepPercent = !isAbsolute
            ? (TryParseNumber(_relativeStepPercentText, out float stepParsed) ? stepParsed : float.NaN)
            : (TryParseNumber(_relativeStepPercentText, out float hiddenStep) ? Math.Clamp(hiddenStep, 0.5f, 25f) : 2f);
        return new(_id)
        {
            Name = _name,
            Enabled = _enabled,
            Control = canonicalControl,
            TargetKind = _targetKind,
            TargetAppName = MidiVolumeControlService.NormalizeTarget(_targetKind, _targetAppName),
            Mode = _mode,
            MinPercent = minPercent,
            MaxPercent = maxPercent,
            SoftTakeover = _softTakeover,
            FeedbackPort = string.IsNullOrWhiteSpace(_feedbackPort) ? null : _feedbackPort.Trim(),
            MuteNote = ParsedMuteNote,
            RelativeStepPercent = relativeStepPercent,
        };
    }

    internal static bool AreEquivalent(IReadOnlyList<MidiVolumeMapping> left, IReadOnlyList<MidiVolumeMapping> right, bool includeIdentity = false)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (int i = 0; i < left.Count; i++)
        {
            if (!AreEquivalent(left[i], right[i], includeIdentity)) return false;
        }
        return true;
    }

    internal static bool AreEquivalent(MidiVolumeMapping a, MidiVolumeMapping b, bool includeIdentity)
    {
        if (includeIdentity && (a.Id != b.Id || a.Name != b.Name)) return false;
        if (a.Enabled != b.Enabled
            || !string.Equals(a.Control?.Trim() ?? string.Empty, b.Control?.Trim() ?? string.Empty, StringComparison.OrdinalIgnoreCase)
            || a.TargetKind != b.TargetKind
            || a.SoftTakeover != b.SoftTakeover || a.FeedbackPort != b.FeedbackPort || a.MuteNote != b.MuteNote
            || a.Mode != b.Mode)
        {
            return false;
        }

        if (!string.Equals(MidiVolumeControlService.NormalizeTarget(a.TargetKind, a.TargetAppName),
                MidiVolumeControlService.NormalizeTarget(b.TargetKind, b.TargetAppName), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (a.Mode == MidiVolumeControlMode.Absolute)
        {
            if (!NumbersEqual(a.MinPercent, b.MinPercent) || !NumbersEqual(a.MaxPercent, b.MaxPercent))
            {
                return false;
            }
        }
        else if (!NumbersEqual(a.RelativeStepPercent, b.RelativeStepPercent))
        {
            return false;
        }

        return true;
    }

    private string BuildValidationError()
    {
        bool validControl = MidiContinuousControlSyntax.TryParse(_control, out MidiContinuousControl parsed);
        if (!_isLearning && !validControl)
        {
            return _localization["Validation_MidiControlGuidance"];
        }

        if (_targetKind == MidiVolumeTargetKind.Application
            && string.IsNullOrWhiteSpace(MidiVolumeControlService.NormalizeAppName(_targetAppName)))
        {
            return _localization["Validation_MidiTargetAppGuidance"];
        }

        if (IsGroupTarget && (IsAbsoluteMode || !SpecificAppHotkeys.ValidGroupId(_targetAppName)))
            return _localization["Validation_MidiGroup"];

        if (!ToModel().ValidFeedback()) return _localization["Validation_MidiFeedbackHelp"];

        if (_mode == MidiVolumeControlMode.Absolute)
        {
            if (!TryParseNumber(_minPercentText, out float min)
                || !TryParseNumber(_maxPercentText, out float max)
                || min < 0f || min > 100f
                || max < 0f || max > 100f
                || Math.Abs(min - max) < 0.01f)
            {
                return _localization["Validation_MidiRangeGuidance"];
            }
        }
        else
        {
            if (validControl && parsed.Kind == MidiContinuousKind.PitchBend)
            {
                return _localization["Validation_MidiPitchBendRelativeGuidance"];
            }

            if (!TryParseNumber(_relativeStepPercentText, out float step) || step < 0.5f || step > 25f)
            {
                return _localization["Validation_MidiRelativeStepGuidance"];
            }
        }

        return _conflictKind switch
        {
            MidiVolumeConflictKind.DuplicateVolumeControl => _localization["Validation_MidiDuplicateVolumeControlGuidance"],
            MidiVolumeConflictKind.DuplicateFeedback => _localization["Validation_MidiDuplicateFeedbackGuidance"],
            MidiVolumeConflictKind.ShortcutConflict => _localization["Validation_MidiShortcutConflictGuidance"],
            _ => string.Empty,
        };
    }

    private void RaiseFeedbackAvailabilityChanged()
    {
        OnPropertyChanged(nameof(ShowFeedback));
        OnPropertyChanged(nameof(CanEditSoftTakeover));
        OnPropertyChanged(nameof(CanEditFeedbackPort));
        OnPropertyChanged(nameof(CanEditMuteNote));
    }

    private void RaiseValidationChanged(bool force = false)
    {
        string? previous = _validationError;
        _validationError = null;
        if (!force && previous != null && previous == ValidationError) return;
        OnPropertyChanged(nameof(ValidationError));
        OnPropertyChanged(nameof(HasValidationError));
        OnPropertyChanged(nameof(CanExport));
        OnPropertyChanged(nameof(MappingStatus));
    }

    private static bool NumbersEqual(float left, float right) =>
        (float.IsNaN(left) && float.IsNaN(right)) || Math.Abs(left - right) <= 0.0055f;

    private static string FormatNumber(float value, float fallback)
    {
        float safe = float.IsFinite(value) ? value : fallback;
        return safe.ToString("0.##", CultureInfo.InvariantCulture);
    }

    private static bool TryParseNumber(string? text, out float parsed)
    {
        string trimmed = NumericDraft.Normalize(text).Trim();
        if (trimmed.Length == 0)
        {
            parsed = float.NaN;
            return false;
        }

        string normalized = trimmed.Contains(',', StringComparison.Ordinal) && !trimmed.Contains('.', StringComparison.Ordinal)
            ? trimmed.Replace(',', '.')
            : trimmed;
        if (float.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed)
            && float.IsFinite(parsed))
        {
            return true;
        }

        if (float.TryParse(trimmed, NumberStyles.Float, CultureInfo.CurrentCulture, out parsed)
            && float.IsFinite(parsed))
        {
            return true;
        }

        parsed = float.NaN;
        return false;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        if (propertyName is nameof(ControlDisplay) or nameof(TargetKind) or nameof(TargetAppName))
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MappingSummary)));
    }
}
