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
}

internal enum MidiLearnStatusHint
{
    Default = 0,
    NoPortsDetected = 1,
    AllPortsFiltered = 2,
    PortsBusy = 3,
    NonContinuousInput = 4,
}

/// <summary>Editable Settings draft row for a continuous MIDI fader or rotary knob volume control.</summary>
public sealed class MidiVolumeMappingDraftViewModel : INotifyPropertyChanged
{
    private readonly Action _onChanged;
    private readonly Action? _onCancelLearn;
    private readonly LocalizationService _localization;

    private readonly string _id;
    private readonly string _name;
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
            RaiseValidationChanged();
        }
    }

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
            _targetKind = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsApplicationTarget));
            RaiseValidationChanged();
            _onChanged();
        }
    }

    public bool IsApplicationTarget => _targetKind == MidiVolumeTargetKind.Application;

    public string TargetAppName
    {
        get => _targetAppName;
        set
        {
            string next = value ?? string.Empty;
            if (string.Equals(_targetAppName, next, StringComparison.Ordinal)) return;
            _targetAppName = next;
            OnPropertyChanged();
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

    public string ValidationError => BuildValidationError();

    public bool HasValidationError => ValidationError.Length > 0;

    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(ControlDisplay));
        OnPropertyChanged(nameof(LearnButtonText));
        RaiseValidationChanged();
    }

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
        return new()
        {
            Id = _id,
            Name = _name,
            Enabled = _enabled,
            Control = canonicalControl,
            TargetKind = _targetKind,
            TargetAppName = _targetKind == MidiVolumeTargetKind.Application
                ? MidiVolumeControlService.NormalizeAppName(_targetAppName)
                : string.Empty,
            Mode = _mode,
            MinPercent = minPercent,
            MaxPercent = maxPercent,
            RelativeStepPercent = relativeStepPercent,
        };
    }

    internal static bool AreEquivalent(IReadOnlyList<MidiVolumeMapping> left, IReadOnlyList<MidiVolumeMapping> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (int i = 0; i < left.Count; i++)
        {
            MidiVolumeMapping a = left[i];
            MidiVolumeMapping b = right[i];
            if (a.Enabled != b.Enabled
                || !string.Equals(a.Control?.Trim() ?? string.Empty, b.Control?.Trim() ?? string.Empty, StringComparison.OrdinalIgnoreCase)
                || a.TargetKind != b.TargetKind
                || a.Mode != b.Mode)
            {
                return false;
            }

            if (a.TargetKind == MidiVolumeTargetKind.Application
                && !string.Equals(MidiVolumeControlService.NormalizeAppName(a.TargetAppName), MidiVolumeControlService.NormalizeAppName(b.TargetAppName), StringComparison.OrdinalIgnoreCase))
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
            MidiVolumeConflictKind.ShortcutConflict => _localization["Validation_MidiShortcutConflictGuidance"],
            _ => string.Empty,
        };
    }

    private void RaiseValidationChanged()
    {
        OnPropertyChanged(nameof(ValidationError));
        OnPropertyChanged(nameof(HasValidationError));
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
        string trimmed = text?.Trim() ?? string.Empty;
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

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
